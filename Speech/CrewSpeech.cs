using System;
using System.Collections.Generic;
using System.IO;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One speaker's mouth: a 3D AudioSource with a reusable clip that each line is mixed into, so speaking
    /// allocates no clips. Lives on a VC_ object (swept at teardown); <see cref="Destroy"/> frees the clip, which
    /// isn't a GameObject.
    /// </summary>
    internal sealed class SpeechVoice
    {
        private const float MinCapacitySeconds = 6f;
        private const double StartDelay = 0.05;   // lets the clip upload before it plays

        private readonly AudioSource _source;
        private readonly float _spatialBlend;
        private AudioClip _clip;
        private int _capacity;
        private float[] _scratch;
        // The dsp time the line playing now is scheduled to end at, and when the game paused it (or negative).
        private double _scheduledEnd;
        private double _pausedAtDsp = -1;

        internal SpeechVoice(GameObject host, bool spatial)
        {
            _source = host.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.loop = false;
            _source.dopplerLevel = 0f;
            _spatialBlend = spatial ? 1f : 0f;
            _source.spatialBlend = _spatialBlend;
            _source.rolloffMode = AudioRolloffMode.Logarithmic;
            _source.minDistance = 2f;
            _source.maxDistance = 30f;
            PlayClock.PausedChanged += OnGamePaused;
        }

        // The game's menu holds time still but not the audio: the voice stops where it is and picks up again after.
        private void OnGamePaused(bool paused)
        {
            if (!_source)
                return;
            if (paused)
            {
                if (!_source.isPlaying)
                    return;
                _pausedAtDsp = AudioSettings.dspTime;
                _source.Pause();
            }
            else if (_pausedAtDsp >= 0)
            {
                _scheduledEnd += AudioSettings.dspTime - _pausedAtDsp;
                _pausedAtDsp = -1;
                _source.UnPause();
                _source.SetScheduledEndTime(_scheduledEnd);
            }
        }

        internal bool IsPlaying => _source && _source.isPlaying;

        /// <summary>
        /// Plays a mixed line; returns the time (<see cref="PlayClock.Now"/>) it starts at, for the reveal. A
        /// <paramref name="loud"/> line (yelled) plays flat, at full volume wherever the listener is.
        /// </summary>
        internal float Play(float[] samples, int sampleRate, float volume, bool loud = false)
        {
            Stop();
            if (!_source || samples == null || samples.Length == 0 || sampleRate <= 0)
                return PlayClock.Now;

            int length = samples.Length;
            if (_clip == null || _capacity < length || _clip.frequency != sampleRate)
            {
                if (_clip) UnityEngine.Object.Destroy(_clip);
                _capacity = Math.Max(length, (int)(MinCapacitySeconds * sampleRate));
                _clip = AudioClip.Create("VC_SpeechClip", _capacity, 1, sampleRate, false);
                _scratch = new float[_capacity];
            }
            // The whole clip is rewritten, so the end of a longer earlier line can't play on.
            Array.Copy(samples, _scratch, length);
            Array.Clear(_scratch, length, _capacity - length);
            _clip.SetData(_scratch, 0);

            _source.clip = _clip;
            _source.volume = volume;
            _source.spatialBlend = loud ? 0f : _spatialBlend;
            double start = AudioSettings.dspTime + StartDelay;
            _scheduledEnd = start + length / (double)sampleRate;
            _pausedAtDsp = -1;
            _source.PlayScheduled(start);
            _source.SetScheduledEndTime(_scheduledEnd);
            return PlayClock.Now + (float)StartDelay;
        }

        /// <summary>Moves the sound to the speaker's head.</summary>
        internal void Follow(Vector3 world)
        {
            if (_source) _source.transform.position = world;
        }

        internal void Stop()
        {
            _pausedAtDsp = -1;
            if (_source && _source.isPlaying)
                _source.Stop();
        }

        internal void Destroy()
        {
            PlayClock.PausedChanged -= OnGamePaused;
            Stop();
            if (_clip) UnityEngine.Object.Destroy(_clip);
            _clip = null;
            _scratch = null;
            if (_source) UnityEngine.Object.Destroy(_source);
        }
    }

    /// <summary>A line being said: when each character appears, from when.</summary>
    internal sealed class Utterance
    {
        internal string Text;
        internal double[] RevealTimes;
        internal float Start;
        internal float Duration;
        internal bool Voiced;

        /// <summary>How many characters are showing at <paramref name="now"/> (<see cref="PlayClock.Now"/>).</summary>
        internal int Revealed(float now)
        {
            if (RevealTimes == null) return Text?.Length ?? 0;
            double t = now - Start;
            int n = 0;
            while (n < RevealTimes.Length && RevealTimes[n] <= t) n++;
            return n;
        }

        internal bool Finished(float now) => now - Start >= Duration;
    }

    /// <summary>
    /// Crew speech (docs/AnimaleseIntegration.md): voices for crewmen, saying a line (schedule, mix, play, reveal
    /// times, a <see cref="CrewSpoke"/> event), and the lines files. The pieces that know about bodies and labels
    /// (port recruits now, crew aboard later) call <see cref="Say"/> and drive the reveal themselves.
    /// </summary>
    internal static class CrewSpeech
    {
        private const string Phase = "Speech";

        private static LineLibrary _lines;
        private static LinePicker _picker;
        private static bool _started;

        internal static string PluginFolder
        {
            get
            {
                // Not Assembly.Location: a hot-reloaded generation is loaded from bytes and has no location.
                string dll = Plugin.Instance != null ? Plugin.Instance.Info.Location : typeof(CrewSpeech).Assembly.Location;
                return Path.GetDirectoryName(dll) ?? ".";
            }
        }

        internal static string ShippedLinesFolder => Path.Combine(PluginFolder, "Lines");
        internal static string PlayerLinesFolder => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "SailwindVirtualCrew"), "Lines");
        internal static string TitlesFile => Path.Combine(Path.Combine(BepInEx.Paths.ConfigPath, "SailwindVirtualCrew"), "PlayerTitles.txt");
        internal const string OtherModLinesFolderName = "VirtualCrewLines";

        internal static bool Enabled => Plugin.ChatterEnabled == null || Plugin.ChatterEnabled.Value;
        internal static bool Voiced => Enabled && (Plugin.ChatterTextOnly == null || !Plugin.ChatterTextOnly.Value);
        internal static float Volume => Plugin.ChatterVolume != null ? Mathf.Clamp01(Plugin.ChatterVolume.Value) : 0.6f;

        /// <summary>The loaded lines (read on first use).</summary>
        internal static LineLibrary Lines => _lines ?? ReloadLines();

        /// <summary>Picks lines from <see cref="Lines"/>; survives a reload.</summary>
        internal static LinePicker Picker
        {
            get
            {
                if (_picker == null)
                {
                    var core = CrewRuntime.Current?.Core;
                    _picker = new LinePicker(() => Lines, core?.Random ?? new SystemRandom(), core?.Clock ?? new UnityGameClock());
                }
                return _picker;
            }
        }

        // ---------------------------------------------------------------- runtime

        internal static void Tick()
        {
            if (!_started)
            {
                _started = true;
                // The default voice loads up front, so the first line anyone says is voiced.
                if (Voiced)
                    AnimaleseBank.Request(VoiceProfile.DefaultVoice);
                ReloadLines();
            }
            AnimaleseBank.Tick();
        }

        internal static void Shutdown()
        {
            AnimaleseBank.Shutdown();
            BalloonLayer.Shutdown();
            _lines = null;
            _picker = null;
            _title = null;
            _started = false;
        }

        // ---------------------------------------------------------------- lines

        /// <summary>A mod gave the lines a new fact: those that test it were left out when they were read, so read them again when next needed.</summary>
        internal static void FactsChanged() => _lines = null;

        /// <summary>
        /// Reads the lines again: the mod's Lines folder, then any VirtualCrewLines folder in another mod, then the
        /// player's own folder under BepInEx/config. Logs a summary and every warning.
        /// </summary>
        internal static LineLibrary ReloadLines()
        {
            var lib = new LineLibrary();
            foreach (string key in Api.CrewLines.Keys)
            {
                lib.KnownConditions.Add(key);
                lib.KnownTokens.Add(key);
            }
            lib.LoadFolder(ShippedLinesFolder, "Lines");
            foreach (var folder in OtherModLineFolders())
                lib.LoadFolder(folder, Path.GetFileName(Path.GetDirectoryName(folder)) + "/" + OtherModLinesFolderName);
            EnsurePlayerFolder();
            lib.LoadFolder(PlayerLinesFolder, "config/Lines");
            lib.Titles = LoadTitles();
            _title = null;

            _lines = lib;
            _picker?.Reset();
            if (lib.Warnings.Count > 0)
                CrewDebugLog.Warn(Phase, "Lines loaded with problems: " + lib.Summary());
            else
                CrewDebugLog.Info(Phase, "Lines loaded: " + lib.Summary());
            return lib;
        }

        // What people call the player: written with the usual titles the first time. Beside the Lines folder, not in it,
        // where every .txt is read as lines.
        private static PlayerTitles LoadTitles()
        {
            try
            {
                if (!File.Exists(TitlesFile))
                    File.WriteAllText(TitlesFile, PlayerTitles.DefaultText.Replace("\n", Environment.NewLine));
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't create " + TitlesFile + ": " + e.Message);
            }
            try
            {
                var titles = PlayerTitles.Parse(File.ReadAllText(TitlesFile), Path.GetFileName(TitlesFile));
                foreach (var w in titles.Warnings)
                    CrewDebugLog.Warn(Phase, w.ToString());
                CrewDebugLog.Info(Phase, "Player titles: formal " + Listed(titles.Formal) + "; informal " + Listed(titles.Informal));
                return titles;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't read " + TitlesFile + ", so the player is \"" + PlayerTitles.Default + "\": " + e.Message);
                return new PlayerTitles();
            }
        }

        private static string Listed(IReadOnlyList<string> titles) => titles.Count == 0 ? "none" : string.Join(", ", titles);

        private static string _title;

        /// <summary>What the crew call the player in the conversation open now: the same until <see cref="NewTitle"/>, however often it is drawn.</summary>
        internal static string Title => _title ?? NewTitle();

        /// <summary>A new conversation: another title at random, kept as <see cref="Title"/>.</summary>
        internal static string NewTitle() => _title = AnyTitle();

        /// <summary>A title at random, for words said once (a notice).</summary>
        internal static string AnyTitle() => Picker.Title();

        private static IEnumerable<string> OtherModLineFolders()
        {
            var found = new List<string>();
            try
            {
                foreach (var mod in Directory.GetDirectories(BepInEx.Paths.PluginPath))
                {
                    string folder = Path.Combine(mod, OtherModLinesFolderName);
                    if (Directory.Exists(folder))
                        found.Add(folder);
                }
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't look for other mods' lines: " + e.Message);
            }
            found.Sort(StringComparer.OrdinalIgnoreCase);
            return found;
        }

        // The player's folder, with a note on what goes there, so it's easy to find.
        private static void EnsurePlayerFolder()
        {
            try
            {
                string folder = PlayerLinesFolder;
                if (Directory.Exists(folder))
                    return;
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "_your_lines.txt"),
                    "# Your own crew lines. Every .txt file here is read after the mod's own Lines folder, and mod\n" +
                    "# updates never touch this folder. Add lines to any section, e.g.\n" +
                    "#\n" +
                    "#   [bark.mooring]\n" +
                    "#   Tie her off, {side} side!\n" +
                    "#\n" +
                    "# or put @replace under a section header to drop the mod's lines for it. The format is described at\n" +
                    "# the top of BepInEx/plugins/SailwindVirtualCrew/Lines/barks.txt.\n");
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Couldn't create " + PlayerLinesFolder + ": " + e.Message);
            }
        }

        // ---------------------------------------------------------------- voices

        /// <summary>Female from their look when the Player Model mod gave them one, else from their name.</summary>
        internal static bool IsFemale(Crewman c)
        {
            if (c == null) return false;
            if (PlayerModelCrewBodies.TryGetFemale(c.Appearance, out bool female))
                return female;
            return CrewRoster.IsFemaleName(c.Name);
        }

        /// <summary>The crewman's voice, rolled (and kept, so it is saved) the first time it is needed.</summary>
        internal static VoiceProfile VoiceOf(Crewman c) => VoiceRoll.Ensure(c, IsFemale(c));

        /// <summary>
        /// Starts <paramref name="c"/> saying <paramref name="text"/>: schedules the letters, mixes and plays them on
        /// <paramref name="voice"/> (when voices are on and the samples are loaded), publishes <see cref="CrewSpoke"/>,
        /// and returns the reveal timing for the caller's label. Newlines (wrapping) are silent letter slots, so
        /// the reveal indexes the text exactly as shown.
        /// </summary>
        internal static Utterance Say(Crewman c, string text, string reason, SpeechVoice voice, bool heard = true, bool loud = false)
        {
            text = text ?? "";
            var profile = c != null ? VoiceOf(c) : new VoiceProfile();
            var u = Speak(text, profile, AnimaleseScheduler.Seed(c?.Id ?? "", text), voice, voice != null && Voiced, loud);

            CrewRuntime.Publish(new CrewSpoke
            {
                CrewId = c?.Id,
                Name = c?.Name,
                Text = text.Replace('\n', ' '),
                Reason = reason,
                Voiced = u.Voiced,
                Heard = heard,
            });
            return u;
        }

        /// <summary>
        /// Schedules <paramref name="text"/> in <paramref name="profile"/>'s voice and, when <paramref name="play"/>,
        /// mixes and plays it on <paramref name="voice"/> (if the samples are loaded). No event: <see cref="Say"/> adds
        /// that for real speech; the appearance window's preview uses this directly with an unsaved voice.
        /// </summary>
        internal static Utterance Speak(string text, VoiceProfile profile, uint seed, SpeechVoice voice, bool play, bool loud = false)
        {
            text = text ?? "";
            profile = profile ?? new VoiceProfile();
            var letters = AnimaleseScheduler.Schedule(text, profile, seed, out double[] reveal);
            var u = new Utterance
            {
                Text = text,
                RevealTimes = reveal,
                Start = PlayClock.Now,
                Duration = (float)AnimaleseScheduler.Duration(text, profile),
            };
            if (play && voice != null && AnimaleseBank.Request(profile.Voice) && AnimaleseBank.SampleRate > 0)
            {
                string set = profile.Voice;
                float[] mixed = AnimaleseMixer.Mix(letters, ch => AnimaleseBank.Sample(set, ch), AnimaleseBank.SampleRate);
                if (mixed.Length > 0)
                {
                    u.Start = voice.Play(mixed, AnimaleseBank.SampleRate, Volume, loud);
                    u.Voiced = true;
                }
            }
            return u;
        }
    }
}
