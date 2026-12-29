using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What a job sounds like: the lines-file section and tokens for a task that has just started work
    /// (docs/CrewLinesCatalogue.md, section 4 onwards). A switch on the task's type, so task classes stay unaware of
    /// speech; the pure decisions are in <see cref="BarkKeys"/>.
    /// </summary>
    internal static class BarkCatalog
    {
        /// <summary>The section key for <paramref name="task"/> starting work, with its tokens; null for silence.</summary>
        internal static string For(CrewTask task, LineContext ctx)
        {
            switch (task)
            {
                case SailWorkTask w:
                    var first = w.Targets != null && w.Targets.Length > 0 ? w.Targets[0] : null;
                    if (w.Sail != null) ctx.Set("sail", BarkKeys.SpokenName(w.Sail.getSailName()));
                    return BarkKeys.SailWork(w.Sail != null, w.CommandName, first?.StartLength ?? 0f, first?.TargetLength ?? 0f);
                case SailStorageTask s:
                    if (s.Sail != null) ctx.Set("sail", BarkKeys.SpokenName(s.Sail.getSailName()));
                    return s.Kind == SailStorageRequestKind.Store ? "bark.sail.stow" : "bark.sail.restore";
                case MooringTask m:
                    ctx.Set("side", m.Side == MooringSide.Port ? "port" : "starboard");
                    return m.Kind == MooringRequestKind.Moor ? "bark.mooring" : "bark.unmooring";
                case KedgeSwimTask _:
                case KedgeHaulTask _:
                    return null; // the kedge says its own lines (KedgeOperation)
                case BailTask b:
                    if (b.UsesPump)
                        return "bark.bail.pump";
                    ctx.Set("tool", b.ToolName);
                    return "bark.bail";
                case SkullingTask k:
                    return k.Command == SkullingCommand.Stop ? null : "bark.skull";
                case LanternTask l:
                    return l.CommandName.StartsWith("Light") ? "bark.lantern.light" : "bark.lantern.douse";
                case LanternRefillTask _:
                    return "bark.qm.lantern_refill";
                case BoardTask _:
                    return null; // a new hire's thanks (react.crew_hired) says it all
                case OverboardLineTask _:
                    return null; // the rescue says its own lines (bark.rescue.*), loud, when they happen

                case SwabDecksTask _:
                    return "bark.swab";
                case HaulLoadTask h:
                    ctx.Set("cargo", BarkKeys.SpokenName(h.ItemName));
                    return "bark.cargo.load";
                case HaulSellTask h:
                    ctx.Set("cargo", BarkKeys.SpokenName(h.ItemName));
                    return "bark.cargo.sell";
                case JibTrimTask j:
                    if (j.Sail != null) ctx.Set("sail", BarkKeys.SpokenName(j.Sail.getSailName()));
                    return "bark.trim.jib";
                case SquareTrimTask q:
                    if (q.Sail != null) ctx.Set("sail", BarkKeys.SpokenName(q.Sail.getSailName()));
                    return "bark.trim.square";
                case LateenWorkTask lt:
                    if (lt.Sail != null) ctx.Set("sail", BarkKeys.SpokenName(lt.Sail.getSailName()));
                    return "bark.trim.sail";
                case TrimTask t:
                    if (t.Sail != null) ctx.Set("sail", BarkKeys.SpokenName(t.Sail.getSailName()));
                    return "bark.trim.sail";
                case PilotTask _:
                    return "bark.helm.take";
                case LookoutTask _:
                    return "bark.lookout.post";
                case NavigateTask n:
                    // The quadrant reads the stars (its window is the night); the others read the sun.
                    ctx.Set("time", RoleWatch.TimeOfDay());
                    if (n.Instrument == Instruments.ChipLog) return "bark.nav.heave_log";
                    if (!n.Instrument.IsOurs)
                    {
                        ctx.Set("instrument", n.Instrument.Label);
                        if (n.Measuring != null) ctx.Set("measured", n.Measuring);
                        Api.CrewLines.AddTo(ctx);
                        string own = BarkKeys.TakeSight(n.Instrument.Id);
                        return CrewSpeech.Lines.Section(own) != null ? own
                            : WatchClock.IsHourInWindow(Sun.sun != null ? Sun.sun.localTime : 12f, 18f, 6f) ? "bark.nav.star_sight" : "bark.nav.noon_sight";
                    }
                    return n.Instrument == Instruments.Quadrant ? "bark.nav.star_sight" : "bark.nav.noon_sight";
                case SleepTask _:
                    return "status.sleep";
                case StewardWaterTask _:
                    return "bark.steward.water";
                case StewardFoodTask f:
                    ctx.Set("food", BarkKeys.SpokenName(f.SourceName));
                    return "bark.steward.food";
                case StewardTuckInTask _:
                    return "bark.steward.tuck_in";
                case StewardRouseTask _:
                    return null; // says its own line at the bedside (bark.steward.rouse), once the Captain is awake
                case GalleyTask g:
                    ctx.Set("drink", g.DrinkName).Set("dish", g.DishKind).Set("oblivion", g.OblivionHours > 0 ? "yes" : "no");
                    return g.BarkKey; // the serving says its own lines, loud
                case null:
                    return null;
                default:
                    // A job from another mod: its own section if the lines have one, else a generic line.
                    ctx.Set("task", task.Label);
                    return "bark.task";
            }
        }

        /// <summary>Automatic work repeats; its barks share a family with a long cooldown so they stay rare.</summary>
        internal static double FamilyCooldownSeconds(CommandSource issuer)
        {
            switch (issuer.Kind)
            {
                case CommandSourceKind.Player:
                case CommandSourceKind.Harness:
                    return 0;
                case CommandSourceKind.Crew:
                    return 60;
                default:
                    return 300;
            }
        }
    }

    /// <summary>
    /// One crewman's voice and speech aboard: a <see cref="SpeechBalloon"/> on screen whose tail points at their head,
    /// holding a <see cref="SpeechStack"/> of lines, and a <see cref="SpeechVoice"/> at their head. Multi-part lines
    /// ("+" continuations) are queued and said one after another.
    /// </summary>
    internal sealed class CrewSpeaker
    {
        private const float HeadHeight = 1.6f;
        // Where the balloon's tail points: the top of the head.
        private const float HeadTop = 1.85f;
        // A standing body's eyes, above its feet: with a posed eye to go by, mouth and balloon are placed from it.
        private const float EyeHeight = 1.65f;
        private const float PartPause = 0.35f;
        private const int Wrap = 30;

        private struct Queued
        {
            internal string Text;
            internal string Reason;
            internal float At;
            internal bool Loud;
        }

        internal readonly Crewman Crew;
        private readonly SpeechBalloon _balloon;
        private readonly GameObject _mouth;
        private readonly SpeechStack _stack;
        private readonly SpeechVoice _voice;
        private readonly List<Queued> _queue = new List<Queued>();
        // A yelled line is in the balloon: it shows wherever the speaker is (see BalloonLayer).
        private bool _loud;
        // When the last line queued so far should end (PlayClock.Now).
        private float _quietAt;

        internal CrewSpeaker(Crewman crew, Transform parent)
        {
            Crew = crew;
            _balloon = SpeechBalloon.Create("VC_Speech_" + crew.Name);
            _mouth = new GameObject("VC_Voice_" + crew.Name);
            _mouth.transform.SetParent(parent, false);
            _stack = new SpeechStack(_balloon);
            _voice = new SpeechVoice(_mouth, spatial: true);
        }

        internal bool Busy => _stack.Revealing || _queue.Count > 0;
        internal SpeechStack Stack => _stack;

        /// <summary>Seconds until everything queued has been said; 0 when quiet.</summary>
        internal float QuietIn => Mathf.Max(0f, _quietAt - PlayClock.Now);

        /// <summary>
        /// Says each part in turn, the first after <paramref name="delay"/> seconds; returns when the last should end.
        /// <paramref name="loud"/>: yelled for the Captain, so it is heard and shown wherever the Captain is.
        /// </summary>
        internal float Say(IReadOnlyList<string> parts, string reason, float delay = 0f, bool loud = false)
        {
            float at = PlayClock.Now + delay;
            foreach (var part in parts)
            {
                _queue.Add(new Queued { Text = RecruitPitch.Wrap(part, Wrap), Reason = reason, At = at, Loud = loud });
                at += (float)AnimaleseScheduler.Duration(part, CrewSpeech.VoiceOf(Crew)) + PartPause;
            }
            _quietAt = Mathf.Max(_quietAt, at);
            return at - PlayClock.Now;
        }

        internal void Tick(bool havePose, Vector3 feet, Vector3 up, bool haveEye, Vector3 eye, Vector3 camera, float now, float dt)
        {
            // The drawn body, not its root: at the helm the body is slid ~0.6 m toward the wheel.
            if (havePose && haveEye)
                feet = eye - up * EyeHeight;

            for (int i = 0; i < _queue.Count; i++)
            {
                if (_queue[i].At > now) continue;
                var q = _queue[i];
                _queue.RemoveAt(i--);
                // Another deck: the line is said (and traced) but the player neither sees nor hears it, unless it is
                // yelled, which carries anywhere.
                if (q.Loud)
                {
                    _loud = true;
                    _stack.Add(CrewSpeech.Say(Crew, q.Text, q.Reason, _voice, loud: true));
                }
                else if (ChatterSystem.Heard(Crew))
                    _stack.Add(CrewSpeech.Say(Crew, q.Text, q.Reason, havePose ? _voice : null));
                else
                {
                    CrewSpeech.Say(Crew, q.Text, q.Reason, null, heard: false);
                    ChatterSystem.Dropped(Crew.Name, q.Reason, "said out of earshot (another deck, or far off ashore): " + q.Text.Replace('\n', ' '));
                }
            }

            if (havePose)
            {
                _balloon.Place(feet + up * HeadTop);
                _mouth.transform.position = feet + up * HeadHeight;
            }
            if (_stack.Count == 0 && !_queue.Exists(q => q.Loud))
                _loud = false;
            _balloon.Loud = _loud;
            _balloon.Active = havePose && _stack.Count > 0;
            _stack.Tick(now, dt);
        }

        /// <summary>An alarm cuts in: what is queued is dropped and the voice stops.</summary>
        internal void Interrupt()
        {
            foreach (var q in _queue)
                ChatterSystem.Dropped(Crew.Name, q.Reason, "cut off by an alarm: " + q.Text.Replace('\n', ' '));
            _queue.Clear();
            _quietAt = 0f;
            _voice.Stop();
        }

        internal void Destroy()
        {
            _stack.Clear();
            _voice.Destroy();
            _balloon.Destroy();
            if (_mouth) UnityEngine.Object.Destroy(_mouth);
        }
    }

    /// <summary>
    /// Crew speech aboard (docs/AnimaleseIntegration.md, phase 3): a speaker for each crewman, and job barks.
    /// When a task starts work (<see cref="TaskStatusChanged"/> to Working) its first crewman may say a line from
    /// the task's section; a player's order may get an acknowledgement when it is assigned. The
    /// <see cref="ChatterGate"/> keeps it from turning into noise. Events are queued and handled in <see cref="Tick"/>,
    /// after the crew have moved, so text is placed over where they are this frame.
    /// </summary>
    internal static class ChatterSystem
    {
        private const string Phase = "Chatter";
        private const double DefaultBarkChance = 0.5;
        private const double DefaultAckChance = 0.3;
        // A pastime comes round again and again: its start is remarked on as rarely as automatic work's.
        private const double DowntimeBarkCooldownSeconds = 300;

        private struct Pending
        {
            internal long TaskId;
            internal bool Ack;
            // Not a task: a crewman began a mod's downtime activity or stopped to look at something; its section.
            internal Crewman Idler;
            internal string DowntimeKey;
            // What their lines may use (the thing they are looking at); null for nothing.
            internal LineContext Facts;
            // Shared by every section of a kind, so one cooldown covers them all; null for the section's own.
            internal string Family;
        }

        private static readonly Dictionary<string, CrewSpeaker> _speakers = new Dictionary<string, CrewSpeaker>();
        private static readonly List<Pending> _pending = new List<Pending>();
        private static readonly List<IDisposable> _subscriptions = new List<IDisposable>();
        private static ChatterGate _gate;
        private static GameObject _root;
        private static System.Random _random;
        private static object _subscribedTo;

        /// <summary>Harness: ignore @chance (every bark that passes the gate is said).</summary>
        internal static bool AlwaysBark;

        /// <summary>
        /// Every bark and acknowledgement is said (no @chance roll, no shared cooldown for automatic work): the
        /// harness flag or the temporary Chatter.ForceAllBarks setting. A sailor still waits between lines and only
        /// so many talk at once, so the bubbles stay readable.
        /// </summary>
        internal static bool ForceAll => AlwaysBark || (Plugin.ChatterForceAllBarks != null && Plugin.ChatterForceAllBarks.Value);

        /// <summary>
        /// Skip the game-hour cooldowns on standing warnings (fuel, supplies, no fix, nutrition, storms, calm): only
        /// the harness flag. The ForceAllBarks setting leaves them alone, or a warning that stays true repeats on
        /// every check.
        /// </summary>
        internal static bool SkipGameCooldowns => AlwaysBark;

        internal static ChatterGate Gate => _gate ?? (_gate = new ChatterGate(() => PlayClock.Now));

        private static bool ActionBarks => Plugin.ChatterActionBarks == null || Plugin.ChatterActionBarks.Value;

        internal static void Tick()
        {
            var runtime = CrewRuntime.Current;
            if (runtime == null)
                return;
            if (!ReferenceEquals(_subscribedTo, runtime))
                Subscribe(runtime);

            var gate = Gate;
            gate.Chattiness = Plugin.ChatterChattiness != null ? Plugin.ChatterChattiness.Value : 1f;
            gate.MaxSpeakers = Plugin.ChatterMaxSpeakers != null ? Math.Max(1, Plugin.ChatterMaxSpeakers.Value) : 2;

            bool mayTalk = CrewSpeech.Enabled && !PlayerBusy;
            if (_pending.Count > 0)
            {
                var batch = _pending.ToArray();
                _pending.Clear();
                if (mayTalk && ActionBarks)
                    foreach (var p in batch)
                        Handle(p);
                else
                    foreach (var p in batch)
                        Dropped(p.Idler?.Name, p.DowntimeKey ?? (p.Ack ? "ack" : "bark"), (p.Idler != null ? "downtime" : "task " + p.TaskId) + " discarded: "
                            + (!mayTalk ? "crew may not talk (" + MayNotTalkReason() + ")" : "job barks are off"));
            }

            if (mayTalk && ActionBarks)
                SightNarration.Tick();
            CrewReactions.Tick(mayTalk);
            CrewChats.TickLook(mayTalk);
            CrewAnnounce.Tick();
            TickSpeakers();
        }

        /// <summary>
        /// The player can't take speech in (docs/CrewLinesCatalogue.md section 15): asleep, waiting, loading, or in a
        /// game menu or shop that takes the mouse (the mod's own windows don't count: the Captain gives orders there).
        /// Lines that come up meanwhile are dropped.
        /// </summary>
        /// <summary>Why the crew may not talk now, for the log.</summary>
        internal static string MayNotTalkReason()
        {
            if (!CrewSpeech.Enabled) return "speech off";
            if (GameState.sleeping) return "Captain asleep";
            if (PlayerWaitingState.IsActive) return "Captain waiting";
            if (GameState.currentlyLoading) return "loading";
            if (GameState.inCursorMenu && !FreeMouseMode.IsActive) return "menu open";
            if (EconomyUI.instance != null && EconomyUI.instance.uiActive) return "trade screen open";
            return "unknown";
        }

        internal static bool PlayerBusy =>
            GameState.sleeping || PlayerWaitingState.IsActive || GameState.currentlyLoading
            || (GameState.inCursorMenu && !FreeMouseMode.IsActive)
            || (EconomyUI.instance != null && EconomyUI.instance.uiActive);

        /// <summary>A panic (All Hands on Deck) is on: only alarms, orders and acknowledgements are said.</summary>
        internal static bool Panicking => VirtualCrewManager.Instance != null && VirtualCrewManager.Instance.IsPanicActive;

        /// <summary>
        /// Whether the player takes in what <paramref name="c"/> says now: a speaker below decks is silent to a player
        /// on deck, and the reverse.
        /// </summary>
        internal static bool Heard(Crewman c)
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null || c == null) return true;
            bool? player = nav.IsPlayerOnLowestDeck();
            // Ashore on leave: in the open air, heard within earshot (straight line, from the camera) by a player on
            // deck or ashore, not one below decks. Checked before the deck test, which can't tell where an off-boat
            // player is and would let them hear the whole island.
            if (c.CurrentTask is ShoreLeaveTask leave && leave.IsAshore)
                return player != true && WithinEarshot(nav, c);
            if (!player.HasValue) return true;
            return SpeechRules.SameDeck(nav.IsOnLowestDeck(c), player);
        }

        /// <summary>How far a crewman ashore carries, straight line: as far as their voice (CrewSpeech's maxDistance).</summary>
        private const float ShoreEarshot = 30f;

        private static bool WithinEarshot(CrewNavigationCoordinator nav, Crewman c)
        {
            var cam = Camera.main;
            if (!cam || !nav.TryGetCrewWorldPose(c, out var feet, out _)) return false;
            return (feet - cam.transform.position).sqrMagnitude < ShoreEarshot * ShoreEarshot;
        }

        /// <summary>
        /// An alarm (a collision course): every line in progress stops and <paramref name="crew"/> calls it out, past
        /// every limit, yelled (loud) so the Captain hears it wherever they are. Returns what was said.
        /// </summary>
        internal static string Alarm(Crewman crew, string key, LineContext ctx)
        {
            if (crew == null || CrewSpeech.Lines.Section(key) == null)
            {
                Dropped(crew?.Name, key, crew == null ? "alarm with nobody to call it" : "alarm with no section");
                return "no alarm";
            }
            foreach (var s in _speakers.Values)
                s.Interrupt();
            return TrySay(crew, key, ctx, 1, null, 0, force: true, loud: true);
        }

        private static void Subscribe(CrewRuntime runtime)
        {
            Unsubscribe();
            var events = runtime.Core.Events;
            _subscriptions.Add(events.Subscribe<TaskStatusChanged>(e =>
            {
                if (e.To == "Working") _pending.Add(new Pending { TaskId = e.TaskId });
            }));
            _subscriptions.Add(events.Subscribe<TaskAssigned>(e => _pending.Add(new Pending { TaskId = e.TaskId, Ack = true })));
            CrewReactions.Subscribe(events, _subscriptions);
            CrewAnnounce.Subscribe(events, _subscriptions);
            _subscribedTo = runtime;
        }

        private static void Unsubscribe()
        {
            foreach (var s in _subscriptions) s.Dispose();
            _subscriptions.Clear();
            _subscribedTo = null;
        }

        /// <summary>
        /// The navigator goes on to another sight of the same turn: they may say so, if the mod's instrument has lines of
        /// its own (they can name what is measured; the general ones only announce a turn), or if they talk this turn through.
        /// </summary>
        internal static void SightBegan(NavigateTask task)
        {
            string key = BarkKeys.TakeSight(task.Instrument.Id);
            if (task.Navigator != null && (SightNarration.Telling(task) || CrewSpeech.Lines?.Section(key) != null))
                _pending.Add(new Pending { TaskId = task.Id });
        }

        /// <summary>
        /// <paramref name="crew"/> began a mod's downtime activity: they may say its bark.downtime.&lt;id&gt; line, if the
        /// lines have that section.
        /// </summary>
        internal static void DowntimeBegan(Crewman crew, string activityId)
        {
            string key = TaskBarks.Downtime(activityId);
            if (crew != null && CrewSpeech.Lines?.Section(key) != null)
                _pending.Add(new Pending { Idler = crew, DowntimeKey = key });
        }

        /// <summary>
        /// <paramref name="crew"/> has stopped to look something over: they may remark on it, by its class
        /// (bark.browse.art) or, without lines for that, by its price (bark.browse).
        /// </summary>
        internal static void BrowseBegan(Crewman crew, string itemName, string itemClass, int value)
        {
            string key = crew != null && CrewSpeech.Lines != null
                ? BrowseBarks.Sections(itemClass).FirstOrDefault(k => CrewSpeech.Lines.Section(k) != null) : null;
            if (key == null)
                return;
            var facts = new LineContext();
            if (!string.IsNullOrEmpty(itemName)) facts.Set("item", itemName.ToLowerInvariant());
            string band = BrowseBarks.PriceBand(value);
            if (band != null) facts.Set("price_band", band);
            _pending.Add(new Pending { Idler = crew, DowntimeKey = key, Facts = facts, Family = BrowseBarks.General });
        }

        private static void Handle(Pending p)
        {
            if (p.Idler != null)
            {
                TrySay(p.Idler, p.DowntimeKey, p.Facts ?? new LineContext(), DefaultBarkChance, p.Family ?? p.DowntimeKey, DowntimeBarkCooldownSeconds);
                return;
            }

            var task = Find(p.TaskId);
            var crew = task != null && task.Assigned.Count > 0 ? task.Assigned[0] as Crewman : null;
            if (crew == null)
            {
                Dropped(null, p.Ack ? "ack" : "bark", "task " + p.TaskId + (task == null ? " gone" : " has no crewman"));
                return;
            }

            if (p.Ack)
            {
                // Only the player's own orders are acknowledged; the rest is routine.
                if (task.Issuer.Kind == CommandSourceKind.Player)
                    TrySay(crew, "ack", new LineContext(), DefaultAckChance, null, 0);
                return;
            }

            if (task is NavigateTask reading && SightNarration.Begin(reading, crew))
                return;

            var ctx = new LineContext();
            string key = BarkCatalog.For(task, ctx);
            if (key == null)
                return;
            if (key == TaskBarks.General)
                key = TaskBarks.Sections(task.Label, task.GetType().Name).FirstOrDefault(k => CrewSpeech.Lines.Section(k) != null) ?? key;
            double cooldown = BarkCatalog.FamilyCooldownSeconds(task.Issuer);
            TrySay(crew, key, ctx, DefaultBarkChance, cooldown > 0 ? key : null, cooldown);
        }

        /// <summary>
        /// Says a line from <paramref name="key"/> if the gate and the chance allow; returns what was said or why not.
        /// </summary>
        /// <remarks><paramref name="loud"/>: yelled for the Captain, heard and shown wherever the Captain is.</remarks>
        internal static string TrySay(Crewman crew, string key, LineContext ctx, double defaultChance, string family, double familyCooldown, bool force = false, bool loud = false)
        {
            string result = TrySayCore(crew, key, ctx, defaultChance, family, familyCooldown, force, loud);
            if (!result.StartsWith("said"))
                Dropped(crew?.Name, key, result);
            return result;
        }

        /// <summary>
        /// Logs a line that was meant to be said but wasn't (a chance missed, the gate, a queue discarded while the
        /// player was busy...), so "why didn't they say anything?" can be answered from the log. Debug level: always in
        /// the Report Issue buffer, in the log with the Verbose setting. Every such line starts "dropped [".
        /// </summary>
        internal static void Dropped(string who, string key, string why) =>
            CrewDebugLog.Debug(Phase, "dropped [" + (key ?? "?") + "]" + (string.IsNullOrEmpty(who) ? "" : " by " + who) + ": " + why);

        private static string TrySayCore(Crewman crew, string key, LineContext ctx, double defaultChance, string family, double familyCooldown, bool force, bool loud)
        {
            if (Dockhands.Is(crew))
                return "a dockhand, not one of the crew";
            var section = CrewSpeech.Lines.Section(key);
            if (section == null)
                return "no section [" + key + "]";
            if (Panicking && !SpeechRules.AllowedDuringPanic(key))
                return "panic: only orders";
            var gate = Gate;
            if (!force)
            {
                string blocked = gate.Blocked(crew.Id, family, ForceAll ? 0 : familyCooldown);
                if (blocked != null)
                    return "blocked: " + blocked;
                double chance = gate.Chance(section.Chance(defaultChance), crew.BaseCharisma);
                _random = _random ?? new System.Random();
                if (!ForceAll && _random.NextDouble() >= chance)
                    return "chance " + chance.ToString("F2") + " missed";
            }

            var facts = ctx.WithSpeaker(crew, CrewSpeech.IsFemale(crew));   // a copy
            string doing = facts.Has("activity") ? null : CrewNavigationCoordinator.DowntimeActivityOf(crew);
            if (doing != null) facts.Set("activity", doing);
            var line = CrewSpeech.Picker.Pick(key, facts);
            if (line == null)
                return "no line in [" + key + "] fits";
            var speaker = SpeakerFor(crew);
            float seconds = speaker.Say(line.Parts, key, loud: loud);
            gate.Spoke(crew.Id, seconds, family);
            return "said: " + line.Text;
        }

        /// <summary>Harness: makes <paramref name="crewId"/> say a line from <paramref name="key"/> now, ignoring chance and the gate.</summary>
        internal static string SayNow(string crewId, string key)
        {
            var crew = Crew(crewId);
            if (crew == null)
                return "no crewman " + crewId;
            return TrySay(crew, key, new LineContext().Set("sail", "Main").Set("side", "port").Set("cargo", "rum").Set("tool", "bucket"),
                1, null, 0, force: true);
        }

        /// <summary>Harness: ignore @chance from now on (the gate still applies).</summary>
        internal static void SetAlwaysBark(bool on) => AlwaysBark = on;

        /// <summary>Harness: forget who spoke when (speaker gaps, family cooldowns), so a scenario starts clean.</summary>
        internal static void ResetGate() => Gate.Reset();

        /// <summary>Harness: the bubbles over a crewman's head, oldest first, with their state and height.</summary>
        internal static string Balloon(string crewId) =>
            crewId != null && _speakers.TryGetValue(crewId, out var s) ? s.Stack.Balloon.Describe() : "none";

        /// <summary>Harness: every balloon on screen ("name: x,y w×h head … tip …").</summary>
        internal static List<string> Balloons() => BalloonLayer.DescribeAll();

        internal static List<string> Bubbles(string crewId) =>
            crewId != null && _speakers.TryGetValue(crewId, out var s) ? s.Stack.Describe() : new List<string>();

        /// <summary>
        /// Free to join in: aboard with a body (so their words have somewhere to appear), not asleep, and not already
        /// mid-line.
        /// </summary>
        internal static bool CanTalk(Crewman c)
        {
            if (c == null || (c.CurrentTask?.IsRest ?? false))
                return false;
            if (_speakers.TryGetValue(c.Id, out var s) && s.Busy)
                return false;
            var nav = CrewNavigationCoordinator.Instance;
            return nav != null && nav.TryGetCrewWorldPose(c, out _, out _);
        }

        /// <summary>Says the parts of a line, the first after <paramref name="delay"/> s; returns when the last ends (s from now). <paramref name="loud"/>: yelled for the Captain.</summary>
        internal static float SayParts(Crewman c, IReadOnlyList<string> parts, string reason, float delay, bool loud = false)
        {
            float end = SpeakerFor(c).Say(parts, reason, delay, loud);
            Gate.Spoke(c.Id, end);
            return end;
        }

        /// <summary>Seconds until <paramref name="c"/> has said all they have queued; 0 when quiet.</summary>
        internal static float QuietIn(Crewman c) => _speakers.TryGetValue(c.Id, out var s) ? s.QuietIn : 0f;

        internal static Crewman CrewById(string crewId) => Crew(crewId);

        internal static CrewTask FindTask(long id) => Find(id);

        private static Crewman Crew(string crewId)
        {
            foreach (var c in VirtualCrewManager.Instance.Crew)
                if (c.Id == crewId || c.Name == crewId) return c;
            return null;
        }

        private static CrewTask Find(long id)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null) return null;
            foreach (var t in board.Tasks)
                if (t.Id == id) return t;
            return null;
        }

        private static CrewSpeaker SpeakerFor(Crewman crew)
        {
            if (_speakers.TryGetValue(crew.Id, out var s))
                return s;
            if (!_root)
                _root = new GameObject("VC_CrewSpeech");
            s = new CrewSpeaker(crew, _root.transform);
            _speakers[crew.Id] = s;
            return s;
        }

        private static readonly List<string> _gone = new List<string>();

        private static void TickSpeakers()
        {
            if (_speakers.Count == 0)
                return;
            var mgr = VirtualCrewManager.Instance;
            var nav = CrewNavigationCoordinator.Instance;
            var cam = Camera.main;
            Vector3 camera = cam ? cam.transform.position : Vector3.zero;
            float now = PlayClock.Now, dt = PlayClock.DeltaTime;

            _gone.Clear();
            foreach (var kv in _speakers)
            {
                var s = kv.Value;
                if (!RemoteCrew.IsAbout(s.Crew))
                {
                    _gone.Add(kv.Key);
                    continue;
                }
                Vector3 feet = Vector3.zero;
                Quaternion rotation = Quaternion.identity;
                bool havePose = nav != null && nav.TryGetCrewWorldPose(s.Crew, out feet, out rotation);
                Vector3 eye = Vector3.zero;
                bool haveEye = havePose && nav.TryGetCrewBody(s.Crew) is ICrewBodyAnimator body && body.TryGetEye(out eye);
                s.Tick(havePose, feet, rotation * Vector3.up, haveEye, eye, camera, now, dt);
            }
            foreach (var id in _gone)
            {
                _speakers[id].Destroy();
                _speakers.Remove(id);
            }
        }

        /// <summary>Teardown: unsubscribes, stops every voice, removes every bubble and clears static state.</summary>
        internal static void Shutdown()
        {
            Unsubscribe();
            CrewReactions.Shutdown();
            CrewAnnounce.Shutdown();
            foreach (var s in _speakers.Values)
                s.Destroy();
            _speakers.Clear();
            _pending.Clear();
            if (_root) UnityEngine.Object.Destroy(_root);
            _root = null;
            _gate = null;
            _random = null;
            AlwaysBark = false;
        }
    }
}
