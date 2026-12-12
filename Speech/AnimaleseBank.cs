using System;
using System.Collections.Generic;
using System.IO;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Animalese letter samples (Sounds/Animalese/&lt;voice&gt;/&lt;char&gt;.ogg, CC BY 4.0, see LICENSE.txt there),
    /// decoded once into float arrays for <see cref="AnimaleseMixer"/>. A voice's 36 files load in the background the
    /// first time it is asked for (a few at a time, polled from <see cref="Tick"/>), so nothing blocks a frame.
    /// </summary>
    internal static class AnimaleseBank
    {
        private const string Phase = "Voice";
        private const int MaxInFlight = 8;
        private static readonly string Characters = "abcdefghijklmnopqrstuvwxyz0123456789";

        private sealed class Voice
        {
            internal string Name;
            internal readonly Dictionary<string, float[]> Samples = new Dictionary<string, float[]>();
            internal readonly Queue<string> ToLoad = new Queue<string>();
            internal int Failed;
            internal bool Done => ToLoad.Count == 0 && InFlightFor(this) == 0;
        }

        private sealed class Pending
        {
            internal Voice Voice;
            internal string Character;
            internal UnityWebRequest Request;
        }

        private static readonly Dictionary<string, Voice> _voices = new Dictionary<string, Voice>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<Pending> _pending = new List<Pending>();
        private static int _sampleRate;
        private static string _folder;

        /// <summary>Sample rate of the loaded samples (the pack is 44.1 kHz); 0 before any has loaded.</summary>
        internal static int SampleRate => _sampleRate;

        internal static string Folder
        {
            get
            {
                if (_folder == null)
                {
                    // Not Assembly.Location: a hot-reloaded generation is loaded from bytes and has no location.
                    string dll = Plugin.Instance != null ? Plugin.Instance.Info.Location : typeof(AnimaleseBank).Assembly.Location;
                    _folder = Path.Combine(Path.Combine(Path.GetDirectoryName(dll) ?? ".", "Sounds"), "Animalese");
                }
                return _folder;
            }
        }

        /// <summary>Starts loading a voice if it isn't loaded or loading; true once all its samples are in.</summary>
        internal static bool Request(string voice)
        {
            if (string.IsNullOrEmpty(voice))
                voice = VoiceProfile.DefaultVoice;
            if (_voices.TryGetValue(voice, out var v))
                return v.Done;

            v = new Voice { Name = voice };
            _voices[voice] = v;
            string dir = Path.Combine(Folder, voice);
            if (!Directory.Exists(dir))
            {
                CrewDebugLog.Warn(Phase, "No voice samples at " + dir + "; crew will speak in text only.");
                return true;
            }
            foreach (char c in Characters)
                v.ToLoad.Enqueue(c.ToString());
            return false;
        }

        internal static bool IsReady(string voice) =>
            _voices.TryGetValue(string.IsNullOrEmpty(voice) ? VoiceProfile.DefaultVoice : voice, out var v) && v.Done;

        /// <summary>A letter's samples, or null when not loaded (or missing from the set).</summary>
        internal static float[] Sample(string voice, string character) =>
            _voices.TryGetValue(voice ?? VoiceProfile.DefaultVoice, out var v) && v.Samples.TryGetValue(character, out var s) ? s : null;

        /// <summary>"light 36/36, deep loading 12/36" for the developer window and the harness.</summary>
        internal static string Status()
        {
            if (_voices.Count == 0)
                return "no voices loaded";
            var parts = new List<string>();
            foreach (var kv in _voices)
                parts.Add(kv.Key + " " + (kv.Value.Done ? "" : "loading ") + kv.Value.Samples.Count + "/" + Characters.Length
                          + (kv.Value.Failed > 0 ? " (" + kv.Value.Failed + " failed)" : ""));
            return string.Join(", ", parts.ToArray());
        }

        internal static void Tick()
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var p = _pending[i];
                if (!p.Request.isDone)
                    continue;
                _pending.RemoveAt(i);
                Finish(p);
            }

            foreach (var v in _voices.Values)
            {
                while (_pending.Count < MaxInFlight && v.ToLoad.Count > 0)
                    Start(v, v.ToLoad.Dequeue());
                if (_pending.Count >= MaxInFlight)
                    break;
            }
        }

        private static void Start(Voice v, string character)
        {
            string dir = Path.Combine(Folder, v.Name);
            string path = Path.Combine(dir, character + ".ogg");
            if (!File.Exists(path))
                path = Path.Combine(dir, character + ".wav");
            AudioType type = File.Exists(path) ? Sniff(path) : AudioType.UNKNOWN;
            if (type == AudioType.UNKNOWN)
            {
                v.Failed++;
                CrewDebugLog.Warn(Phase, "No usable sample for '" + character + "' in " + dir);
                return;
            }
            var request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type);
            if (request.downloadHandler is DownloadHandlerAudioClip handler)
            {
                handler.compressed = false;   // decode now; GetData needs PCM
                handler.streamAudio = false;
            }
            request.SendWebRequest();
            _pending.Add(new Pending { Voice = v, Character = character, Request = request });
        }

        // By content, not extension: the pack's light/s is a WAV, and a player may swap in their own samples.
        private static AudioType Sniff(string path)
        {
            try
            {
                var head = new byte[4];
                using (var f = File.OpenRead(path))
                    if (f.Read(head, 0, 4) < 4) return AudioType.UNKNOWN;
                string magic = System.Text.Encoding.ASCII.GetString(head);
                if (magic == "OggS") return AudioType.OGGVORBIS;
                if (magic == "RIFF") return AudioType.WAV;
            }
            catch (IOException) { }
            return AudioType.UNKNOWN;
        }

        private static void Finish(Pending p)
        {
            AudioClip clip = null;
            try
            {
                if (p.Request.isNetworkError || p.Request.isHttpError)
                    throw new Exception(p.Request.error);
                clip = DownloadHandlerAudioClip.GetContent(p.Request);
                if (clip == null || clip.samples == 0)
                    throw new Exception("empty clip");
                var data = new float[clip.samples * clip.channels];
                if (!clip.GetData(data, 0))
                    throw new Exception("GetData failed (load state " + clip.loadState + ")");
                p.Voice.Samples[p.Character] = ToMono(data, clip.channels);
                if (_sampleRate == 0)
                    _sampleRate = clip.frequency;
                else if (clip.frequency != _sampleRate)
                    CrewDebugLog.Warn(Phase, "Sample " + p.Character + " is " + clip.frequency + " Hz, not " + _sampleRate + "; it will play off pitch.");
                if (p.Voice.Done)
                    CrewDebugLog.Info(Phase, "Voice samples loaded: " + Status());
            }
            catch (Exception e)
            {
                p.Voice.Failed++;
                CrewDebugLog.Warn(Phase, "Couldn't load voice sample '" + p.Character + "': " + e.Message);
            }
            finally
            {
                if (clip) UnityEngine.Object.Destroy(clip);
                p.Request.Dispose();
            }
        }

        private static float[] ToMono(float[] data, int channels)
        {
            if (channels <= 1)
                return data;
            var mono = new float[data.Length / channels];
            for (int i = 0; i < mono.Length; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                    sum += data[i * channels + c];
                mono[i] = sum / channels;
            }
            return mono;
        }

        private static int InFlightFor(Voice v)
        {
            int n = 0;
            foreach (var p in _pending)
                if (p.Voice == v) n++;
            return n;
        }

        /// <summary>Teardown: abandons loads in flight and drops the samples (statics survive a hot reload).</summary>
        internal static void Shutdown()
        {
            foreach (var p in _pending)
            {
                p.Request.Abort();
                p.Request.Dispose();
            }
            _pending.Clear();
            _voices.Clear();
            _sampleRate = 0;
            _folder = null;
        }
    }
}
