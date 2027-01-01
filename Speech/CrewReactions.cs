using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The crew reacting to what happens on the ship (docs/AnimaleseIntegration.md phase 4, docs/CrewLinesCatalogue.md):
    /// <list type="bullet">
    /// <item>bus events: a crewman hired or fired, mooring and anchoring done, a crewman waking;</item>
    /// <item>a once-a-second check for what has no event: panic starting, the lookout identifying land, dawn and dusk,
    /// a crewman getting tired, exhausted or crashing after a panic.</item>
    /// </list>
    /// Whole-ship events go through the <see cref="ChatterDirector"/> (an opener, then replies) with a cooldown per
    /// event; a crewman's own state goes through <see cref="ChatterSystem.TrySay"/> like a bark.
    /// </summary>
    internal static class CrewReactions
    {
        private const string Phase = "Chatter";
        private const float PollSeconds = 1f;
        /// <summary>Stamina at or below which a crewman counts as tired.</summary>
        internal const float TiredStamina = 120f;

        private struct CrewState
        {
            internal bool Tired, Exhausted, Crash;
        }

        private static readonly List<QueuedReaction> _queued = new List<QueuedReaction>();
        private static readonly Dictionary<string, float> _eventLast = new Dictionary<string, float>();
        private static readonly Dictionary<string, CrewState> _crewState = new Dictionary<string, CrewState>();
        private static Dictionary<string, float> _certainty;
        private static ChatterDirector _director;
        private static float _nextPoll;
        private static bool _panicWas;
        private static double _lastPortHours = -1;
        private static int _dayPart = -1;

        private static bool Reactions => Plugin.ChatterReactions == null || Plugin.ChatterReactions.Value;

        private static ChatterDirector Director
        {
            get
            {
                if (_director == null)
                {
                    var core = CrewRuntime.Current?.Core;
                    _director = new ChatterDirector(() => CrewSpeech.Lines, CrewSpeech.Picker, core?.Random ?? new SystemRandom());
                }
                _director.Chattiness = ChatterSystem.Gate.Chattiness;
                _director.Force = ChatterSystem.ForceAll;
                return _director;
            }
        }

        // Game hours since day 0 (globalTime alone wraps at 24, which made hours_at_sea wrap every day).
        private static double GameHours => Sun.sun != null ? GameState.day * 24.0 + Sun.sun.globalTime : 0.0;

        /// <summary>Game hours since day 0.</summary>
        internal static double GameHoursNow => GameHours;

        /// <summary>Game hours since the ship last moored, anchored or left port.</summary>
        internal static double HoursAtSea => _lastPortHours < 0 ? 0 : Math.Max(0, GameHours - _lastPortHours);

        /// <summary>Runs <paramref name="a"/> on the next tick, if the crew may talk then (bus handlers use this).</summary>
        /// <remarks><paramref name="label"/> names it in the log if it is discarded (the caller, by default).</remarks>
        internal static void Queue(Action a, [CallerMemberName] string label = "") =>
            _queued.Add(new QueuedReaction { Run = a, Label = label });

        private struct QueuedReaction
        {
            internal Action Run;
            internal string Label;
        }

        /// <summary>
        /// Runs <paramref name="a"/> on the next tick the crew may talk, within <paramref name="holdSeconds"/>,
        /// whatever the Reactions setting: for alarms, which must always be called.
        /// </summary>
        internal static void QueueAlarm(Action a, float holdSeconds = AlarmHoldSeconds, [CallerMemberName] string label = "") =>
            _alarms.Add(new QueuedAlarm { Run = a, Label = label, Expires = PlayClock.Now + holdSeconds });

        private const float AlarmHoldSeconds = 15f;

        private struct QueuedAlarm
        {
            internal Action Run;
            internal string Label;
            internal float Expires;
        }

        private static readonly List<QueuedAlarm> _alarms = new List<QueuedAlarm>();

        // Important lines that wait (in game hours) for the crew to be free to talk while they are still true.
        private static readonly PendingLines _important = new PendingLines();

        /// <summary>
        /// Holds an important line until the crew may talk, for up to <paramref name="holdHours"/> of game time and only while
        /// <paramref name="stillTrue"/> holds (a storm on the horizon is not called once the ship is inside it). <paramref name="say"/>
        /// plays it and returns whether anyone spoke (<see cref="TryFire"/>); nobody free, it is tried again shortly. One per
        /// <paramref name="key"/>: queuing it again replaces it. Said at the end of this tick if the crew may talk now.
        /// </summary>
        internal static void QueueImportant(string key, Func<bool> stillTrue, Func<bool> say, double holdHours = PendingLines.DefaultHoldHours)
        {
            if (!_important.Contains(key) && !_mayTalkNow)
                CrewDebugLog.Debug(Phase, key + ": held until the crew may talk (" + ChatterSystem.MayNotTalkReason() + "), up to "
                    + holdHours.ToString("0.##") + " game hours");
            _important.Add(key, stillTrue, say, GameHours, holdHours);
        }

        /// <summary>
        /// Says a line at once if the crew may talk, ahead of anything else this tick; if they may not, or nobody is free,
        /// holds it as <see cref="QueueImportant"/> does.
        /// </summary>
        internal static void SayOrHold(string key, Func<bool> say, double holdHours = PendingLines.DefaultHoldHours)
        {
            if (Reactions && CrewSpeech.Enabled && !ChatterSystem.PlayerBusy && say())
                _important.Remove(key);
            else
                QueueImportant(key, null, say, holdHours);
        }

        /// <summary>Drops a held important line (its moment passed some other way).</summary>
        internal static void CancelImportant(string key) => _important.Remove(key);

        internal static bool ImportantPending(string key) => _important.Contains(key);

        /// <summary>Harness: the important lines waiting to be said.</summary>
        internal static string DescribeImportant() => _important.Describe(GameHours);

        private static bool _mayTalkNow;

        // ---------------------------------------------------------------- events from the bus

        internal static void Subscribe(EventBus events, List<IDisposable> into)
        {
            into.Add(events.Subscribe<CrewHired>(e => Queue(() => OnHired(e), "OnHired")));
            into.Add(events.Subscribe<CrewFired>(e => Queue(() => OnFired(e), "OnFired")));
            into.Add(events.Subscribe<TaskFinished>(e =>
            {
                if (e.Outcome != "Completed") return;
                // Look the task up now: the board prunes finished tasks.
                var task = ChatterSystem.FindTask(e.TaskId);
                if (task != null) Queue(() => OnFinished(task), "OnFinished");
            }));
            ShipWatch.Subscribe(events, into);
            RoleWatch.Subscribe(events, into);
        }

        private static void OnHired(CrewHired e)
        {
            var hire = ChatterSystem.CrewById(e.CrewId);
            // Walking aboard from the trader, they thank the Captain there themselves, before setting off (BoardTask).
            // So does one who joins the crew's shore leave from there.
            if (hire?.CurrentTask is BoardTask || hire?.CurrentTask is ShoreLeaveTask leave && leave.StartedAshore)
                return;
            // Hired for another of the Captain's ships: not here to say so.
            if (hire == null)
                return;
            Fire("react.crew_hired", new LineContext().Set("target", e.Name), opener: hire, cooldownSeconds: 10);
        }

        /// <summary>
        /// The crewman just let go at a port has a parting word (react.crew_fired.farewell, bitter or warm by charisma): said over
        /// their head as they walk to the trader.
        /// </summary>
        internal static void Farewell(Crewman c)
        {
            if (c == null || !Reactions || ChatterSystem.PlayerBusy)
                return;
            // Its own section: [react.crew_fired] would make it the crewmates' opener.
            var line = CrewSpeech.Picker.Pick("react.crew_fired.farewell", PortSituation().WithSpeaker(c, CrewSpeech.IsFemale(c)));
            if (line != null)
                PortRecruits.Farewell(c, line.Text);
        }

        private static void OnFired(CrewFired e) =>
            Fire("react.crew_fired", new LineContext().Set("target", e.Name), exclude: e.CrewId, cooldownSeconds: 10);

        private static void OnFinished(CrewTask task)
        {
            switch (task)
            {
                case MooringTask m when m.Kind == MooringRequestKind.Moor:
                    Fire("react.moored", PortSituation(), cooldownSeconds: 600);
                    _lastPortHours = GameHours;
                    break;
                case MooringTask m when m.Kind == MooringRequestKind.Unmoor:
                    ShipWatch.OnDeparting();
                    Fire("react.depart", PortSituation(), cooldownSeconds: 600);
                    _lastPortHours = GameHours;
                    break;
                case SailWorkTask w when w.Sail == null:
                    // The anchor: dropping it is anchoring; raising it is leaving.
                    bool raised = BarkKeys.SailWork(false, w.CommandName, 0f, 0f) == "bark.anchor.raise";
                    if (raised) ShipWatch.OnDeparting();
                    Fire(raised ? "react.depart" : "react.anchored", PortSituation(), cooldownSeconds: 600);
                    if (!raised) _lastPortHours = GameHours;
                    break;
                case SleepTask s:
                    if (s.Assigned.Count > 0 && s.Assigned[0] is Crewman sleeper)
                        ChatterSystem.TrySay(sleeper, "status.wake", new LineContext(), 0.3, null, 0);
                    break;
            }
        }

        // ---------------------------------------------------------------- the once-a-second check

        internal static void Tick(bool mayTalk)
        {
            // Alarms ignore the Reactions setting and wait (briefly) for the player to be free to hear them: the bell
            // that comes with them wakes a sleeping or waiting Captain, so dropping them while busy would lose them.
            if (_alarms.Count > 0)
            {
                float now = PlayClock.Now;
                _alarms.RemoveAll(a =>
                {
                    if (now <= a.Expires) return false;
                    ChatterSystem.Dropped(null, a.Label, "alarm expired unsaid: crew may not talk (" + ChatterSystem.MayNotTalkReason() + ")");
                    return true;
                });
                if (mayTalk)
                {
                    var due = _alarms.ToArray();
                    _alarms.Clear();
                    foreach (var a in due)
                        a.Run();
                }
            }

            if (_queued.Count > 0)
            {
                var batch = _queued.ToArray();
                _queued.Clear();
                if (mayTalk && Reactions)
                    foreach (var a in batch)
                        a.Run();
                else
                    foreach (var a in batch)
                        ChatterSystem.Dropped(null, a.Label, "reaction discarded: "
                            + (!mayTalk ? "crew may not talk (" + ChatterSystem.MayNotTalkReason() + ")" : "reactions are off"));
            }

            if (PlayClock.Now < _nextPoll)
                return;
            _nextPoll = PlayClock.Now + PollSeconds;
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return;
            bool talk = mayTalk && Reactions;
            _mayTalkNow = talk;
            // Every crewman gets their voice up front (it is saved): rolled on first speech instead, a line could
            // change the save at any moment, e.g. in the middle of a hot reload's before/after comparison.
            foreach (var c in mgr.Crew)
                if (c.Voice == null)
                    CrewSpeech.VoiceOf(c);
            // Start the at-sea clock only once the sun is up: just after a load GameHours reads 0, and a clock started
            // then counts the whole save as time at sea (the navigator then calls the ship lost on every load).
            if (Sun.sun == null)
                return;
            if (_lastPortHours < 0)
                _lastPortHours = GameHours;

            // Panic starting.
            bool panic = mgr.IsPanicActive;
            if (panic && !_panicWas && talk)
                Fire("react.panic", new LineContext(), cooldownSeconds: 60);
            _panicWas = panic;

            PollLand(mgr, talk);
            PollDayPart(talk);
            PollCrew(mgr, talk);
            ShipWatch.Poll(mgr, talk, GameHours, Math.Max(0, GameHours - _lastPortHours));
            RoleWatch.Poll(mgr, talk, GameHours, Math.Max(0, GameHours - _lastPortHours));
            CrewChats.Poll(mgr, talk);

            // Last, so a line the polls above just held is said this tick when the crew may talk.
            _important.Tick(GameHours, PlayClock.Now, talk,
                (key, why) => ChatterSystem.Dropped(null, key, "important line dropped: " + why));
        }

        // The lookout's certainty in each island, polled (the first look only records):
        // - from nothing to something short of sure: "maybe" (the lookout, 8-point direction);
        // - reaching "identified": the lookout's "Land ho!", then the crew's land sighted;
        // - falling back below it: lost from sight.
        private static void PollLand(VirtualCrewManager mgr, bool talk)
        {
            var now = mgr.LookoutMemory.CertaintySnapshot();
            if (_certainty != null && talk)
            {
                bool sighted = false;
                foreach (var kv in now)
                {
                    _certainty.TryGetValue(kv.Key, out float before);
                    if (before <= 0f && kv.Value > 0f && kv.Value < LookoutMemory.IdentifiedCertainty)
                        RoleWatch.LookoutMaybe(kv.Key);
                    else if (before >= LookoutMemory.IdentifiedCertainty && kv.Value < LookoutMemory.IdentifiedCertainty)
                        RoleWatch.LookoutLost(kv.Key, _islandNames.TryGetValue(kv.Key, out var lost) ? lost : null);
                    if (sighted || before >= LookoutMemory.IdentifiedCertainty || kv.Value < LookoutMemory.IdentifiedCertainty)
                        continue;
                    sighted = true;
                    mgr.LookoutMemory.TryGetName(kv.Key, out string island);
                    bool visited = RoleWatch.Visited(kv.Key);
                    RoleWatch.LookoutLand(kv.Key, island, visited);
                    var situation = new LineContext()
                        .Set("hours_at_sea", Math.Max(0, GameHours - _lastPortHours))
                        .Set("visited", visited);
                    if (!string.IsNullOrEmpty(island)) situation.Set("island", island);
                    Fire("react.land_sighted", situation, cooldownSeconds: 900);
                }
                // Islands that faded out of the memory altogether were lost too.
                foreach (var kv in _certainty)
                    if (kv.Value >= LookoutMemory.IdentifiedCertainty && !now.ContainsKey(kv.Key))
                        RoleWatch.LookoutLost(kv.Key, _islandNames.TryGetValue(kv.Key, out var lost) ? lost : null);
            }
            foreach (var kv in now)
                if (mgr.LookoutMemory.TryGetName(kv.Key, out string name) && !string.IsNullOrEmpty(name))
                    _islandNames[kv.Key] = name;
            _certainty = now;
        }

        private static readonly Dictionary<string, string> _islandNames = new Dictionary<string, string>();

        private static void PollDayPart(bool talk)
        {
            if (Sun.sun == null) return;
            float hour = Sun.sun.localTime;
            int part = hour >= MaintenanceSettings.DefaultLanternExtinguishHour && hour < MaintenanceSettings.DefaultLanternLightHour ? 1 : 0;
            if (_dayPart >= 0 && part != _dayPart && talk)
                Fire(part == 1 ? "react.dawn" : "react.dusk", new LineContext(), cooldownSeconds: 1800);
            _dayPart = part;

            // Midnight: the middle of the night watch, remarked on by whoever is up.
            if (_lastHour >= 0 && hour < _lastHour && _lastHour - hour > 12f && talk)
                Fire("react.night_watch", new LineContext().Set("time", "night"), cooldownSeconds: 1800);
            _lastHour = hour;
        }

        private static float _lastHour = -1f;

        private static void PollCrew(VirtualCrewManager mgr, bool talk)
        {
            foreach (var c in mgr.Crew)
            {
                var state = new CrewState
                {
                    Tired = c.CurrentStamina <= TiredStamina,
                    Exhausted = c.IsExhausted,
                    Crash = c.AdrenalineCrash,
                };
                // Not once they're asleep; on the way to bed (exhaustion sends them at once) they may still say so.
                bool asleep = c.CurrentTask != null && c.CurrentTask.IsRest && c.CurrentTask.Status == CrewTaskStatus.Working;
                if (_crewState.TryGetValue(c.Id, out var was) && talk && !asleep)
                {
                    if (state.Crash && !was.Crash)
                        ChatterSystem.TrySay(c, "status.crash", new LineContext(), 0.8, null, 0);
                    else if (state.Exhausted && !was.Exhausted)
                        ChatterSystem.TrySay(c, "status.exhausted", new LineContext(), 0.8, null, 0);
                    else if (state.Tired && !was.Tired)
                        ChatterSystem.TrySay(c, "status.tired", new LineContext(), 0.5, null, 0);
                }
                _crewState[c.Id] = state;
            }
        }

        // ---------------------------------------------------------------- playing a reaction

        private static LineContext PortSituation()
        {
            var ctx = new LineContext().Set("hours_at_sea", Math.Max(0, GameHours - _lastPortHours));
            string port = PortRecruits.NearbyPortName();
            if (!string.IsNullOrEmpty(port)) ctx.Set("port", port);
            return ctx;
        }

        /// <summary>
        /// Plans <paramref name="eventKey"/> with the crew who are free to talk and plays it: the opener, then each
        /// reply after its pause once the one before has finished. Returns what was planned, for logs and the harness.
        /// <paramref name="who"/> limits who takes part (crew on the lowest deck); <paramref name="facts"/> adds facts
        /// about each crewman for this event only (their payout). <paramref name="loud"/>: every line is yelled for the Captain
        /// (heard and shown wherever the Captain is), as the lookout's report from the command wheel is; with
        /// <paramref name="loudReplies"/> false, only the opener's is.
        /// </summary>
        internal static string Fire(string eventKey, LineContext situation, Crewman opener = null, string exclude = null, float cooldownSeconds = 0,
            Func<Crewman, bool> who = null, Func<Crewman, LineContext> facts = null, bool loud = false, bool loudReplies = true) =>
            Fire(eventKey, situation, out _, opener, exclude, cooldownSeconds, who, facts, loud, loudReplies);

        /// <summary><see cref="Fire(string, LineContext, Crewman, string, float, Func{Crewman, bool}, Func{Crewman, LineContext}, bool, bool)"/>, returning whether anyone spoke (for <see cref="QueueImportant"/>).</summary>
        internal static bool TryFire(string eventKey, LineContext situation, Crewman opener = null, string exclude = null, float cooldownSeconds = 0,
            Func<Crewman, bool> who = null, Func<Crewman, LineContext> facts = null, bool loud = false, bool loudReplies = true)
        {
            Fire(eventKey, situation, out bool spoke, opener, exclude, cooldownSeconds, who, facts, loud, loudReplies);
            return spoke;
        }

        private static string Fire(string eventKey, LineContext situation, out bool spoke, Crewman opener, string exclude, float cooldownSeconds,
            Func<Crewman, bool> who, Func<Crewman, LineContext> facts, bool loud, bool loudReplies)
        {
            spoke = false;
            float now = PlayClock.Now;
            if (ChatterSystem.Panicking && !SpeechRules.AllowedDuringPanic(eventKey))
            {
                ChatterSystem.Dropped(null, eventKey, "panic, only orders");
                return eventKey + ": panic, only orders";
            }
            if (cooldownSeconds > 0 && !ChatterSystem.ForceAll && _eventLast.TryGetValue(eventKey, out float last) && now - last < cooldownSeconds)
            {
                ChatterSystem.Dropped(null, eventKey, "cooling down");
                return eventKey + ": cooling down";
            }

            var candidates = new List<ReactionCandidate>();
            foreach (var c in VirtualCrewManager.Instance.Crew)
                if (ChatterSystem.CanTalk(c) && c.Id != exclude && (who == null || who(c)))
                    candidates.Add(new ReactionCandidate(c, CrewSpeech.IsFemale(c), facts?.Invoke(c)));
            var turns = Director.Plan(eventKey, candidates, situation, opener, exclude != null ? new[] { exclude } : null);
            if (turns.Count == 0)
            {
                ChatterSystem.Dropped(null, eventKey, "nobody spoke (" + candidates.Count + " free to talk)");
                return eventKey + ": nobody spoke (" + candidates.Count + " free)";
            }

            _eventLast[eventKey] = now;
            spoke = true;
            float at = 0f;
            var said = new List<string>();
            foreach (var t in turns)
            {
                at = ChatterSystem.SayParts(t.Crew, t.Line.Parts, t.Key, at + (float)t.Pause, loud && (loudReplies || t.Key == eventKey));
                said.Add(t.ToString());
            }
            CrewDebugLog.Debug(Phase, eventKey + ": " + string.Join(" | ", said.ToArray()));
            return eventKey + ": " + string.Join(" | ", said.ToArray());
        }

        /// <summary>Harness: play a reaction now with sample facts, ignoring its cooldown.</summary>
        internal static string FireNow(string eventKey)
        {
            _eventLast.Remove(eventKey);
            var situation = new LineContext().Set("hours_at_sea", 100).Set("island", "Gold Rock").Set("visited", true)
                .Set("port", "Gold Rock").Set("target", "Old Tom").Set("bearing8", "northeast").Set("wind", 18)
                .Set("heel", 28).Set("hours_becalmed", 2).Set("minutes_ashore", 90).Set("days_at_sea", 7).Set("deck", "lowest")
                .Set("profit", "57 Crowns").Set("profit_band", "good").Set("time", "night")
                .Set("supply", "water").Set("days_left", "half a day");
            return Fire(eventKey, situation, facts: c => new LineContext().Set("payout", "3 Crowns").Set("payout_band", "small"));
        }

        internal static void Shutdown()
        {
            _queued.Clear();
            _alarms.Clear();
            _important.Clear();
            _mayTalkNow = false;
            _eventLast.Clear();
            ShipWatch.Shutdown();
            CrewChats.Shutdown();
            _crewState.Clear();
            _certainty = null;
            _director = null;
            _nextPoll = 0f;
            _panicWas = false;
            _lastPortHours = -1;
            _dayPart = -1;
            _lastHour = -1f;
            _islandNames.Clear();
            RoleWatch.Shutdown();
        }
    }
}
