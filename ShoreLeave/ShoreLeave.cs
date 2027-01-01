using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>What a save keeps of a shore leave under way: that it is, and each crewman's game minutes ashore so far.</summary>
    [Serializable]
    public class ShoreLeaveSaveData
    {
        public bool active;
        public Dictionary<string, float> minutesAshore;
    }

    /// <summary>
    /// Shore leave (docs/ShoreLeave.md): the Captain gives the crew leave from the command wheel while the boat is
    /// moored or anchored where they can land, and every crewman goes ashore (<see cref="ShoreLeaveTask"/>) until
    /// All Hands Return. Time ashore rests them and, long enough, leaves them refreshed: a bonus to every stat for
    /// some game days (<see cref="ShoreLeaveRules"/>). If the boat stops being held, the crew are put back aboard at
    /// once and the leave ends. A save keeps the leave and the minutes ashore; after a load the crew go ashore again.
    /// </summary>
    internal static class ShoreLeave
    {
        private const string Phase = "ShoreLeave";
        // The crew leave and come aboard one at a time, this far apart.
        private const float DisembarkGapSeconds = 1.5f;
        // After a load, give up waiting to resume the leave (the shore NavMesh, the boat held) after this long.
        private const float ResumeGiveUpSeconds = 120f;
        // Stranded crew are put ashore within this of the boat (the longest anchored landing).
        private const float StrandRadius = 25f;
        private const float StrandSpread = 1.2f;

        private struct PendingLine
        {
            public Crewman Crew;
            public string Key;
            public string Banner;
            public float Due;
        }

        private static readonly Dictionary<string, float> MinutesAshore = new Dictionary<string, float>();
        private static readonly HashSet<string> Party = new HashSet<string>();
        private static readonly Dictionary<Crewman, ShoreLeaveTask> Tasks = new Dictionary<Crewman, ShoreLeaveTask>();
        private static readonly HashSet<CrewTask> CancelAsked = new HashSet<CrewTask>();
        private static readonly List<Action> AfterReturn = new List<Action>();
        private static readonly List<PendingLine> Lines = new List<PendingLine>();
        private static readonly System.Random Random = new System.Random();

        private static Transform _boat;
        private static float _nextRelease;
        private static float _nextTick;
        private static bool _resumePending;
        private static float _resumeSince;
        private static Transform _frame;
        private static Vector3 _frameAt;
        private static Vector3 _landingGround;
        private static bool _landingSnapped;
        private static bool _strandBarked;
        private static bool _nowhereLogged;

        /// <summary>Leave is under way (the crew going, ashore, or coming back).</summary>
        internal static bool Active { get; private set; }

        /// <summary>All hands have been called back (or stranded): nobody else goes ashore.</summary>
        internal static bool Recalling { get; private set; }

        internal static bool Stranded { get; private set; }

        /// <summary>The way ashore when leave was given: the crew leave and come back by it.</summary>
        internal static ShoreRoute Route { get; private set; }

        /// <summary>Waiting to go ashore again after a load.</summary>
        internal static bool ResumePending => _resumePending;

        /// <summary>Where the crew land, on the shore NavMesh once there is one (the start of every walking distance).</summary>
        internal static Vector3 LandingGround
        {
            get
            {
                if (Route == null)
                    return Vector3.zero;
                if (!_landingSnapped && ShoreNavMesh.TrySnap(Route.DockWorld, 5f, out var ground))
                {
                    _landingGround = ground;
                    _landingSnapped = true;
                }
                return _landingSnapped ? _landingGround : Route.DockWorld;
            }
        }

        internal static IEnumerable<ShoreLeaveTask> LiveTasks => Tasks.Values.Where(t => t.Status != CrewTaskStatus.Finished);

        /// <summary>Is this crewman on leave (any step of it)?</summary>
        internal static bool IsOnLeave(Crewman c) => c?.CurrentTask is ShoreLeaveTask;

        internal static bool IsAshore(Crewman c) => c?.CurrentTask is ShoreLeaveTask task && task.IsAshore;

        /// <summary>A crewman fired, removed or left off the vessel: their leave ends at once. A cancelled one would walk back first.</summary>
        internal static void LeftCrew(Crewman c, string reason)
        {
            if (c == null)
                return;
            (c.CurrentTask as ShoreLeaveTask)?.LeftCrew(reason);
            Tasks.Remove(c);
        }

        // ------------------------------------------------------------------ giving and ending leave

        /// <summary>
        /// Whether leave can be given now: crew aboard, the boat moored or anchored where they can land, nothing
        /// else under way that needs them (a heave, a kedge, a panic). Quiet: nobody says why not.
        /// </summary>
        internal static bool CanGive()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Active || mgr == null || mgr.Crew.Count == 0 || mgr.IsAlerted || HeaveInOperation.Current != null || KedgeOperation.Current != null)
                return false;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            return boat && ShoreRoute.IsBoatHeld()
                && ShoreRoute.TryFind(boat.position, out _, null, forLeave: true, quiet: true);
        }

        /// <summary>The Captain gives the crew shore leave. False (with the crew saying why) when they can't go.</summary>
        internal static bool Give()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Active || mgr == null || mgr.Crew.Count == 0)
                return false;
            if (_resumePending)
                return Resume();
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            var speaker = mgr.Crew.FirstOrDefault();
            if (!boat || !ShoreRoute.IsBoatHeld() || !ShoreRoute.TryFind(boat.position, out var route, speaker, forLeave: true, quiet: false))
            {
                CrewDebugLog.Debug(Phase, "No shore leave: no way ashore");
                return false;
            }
            MinutesAshore.Clear();
            Begin(route, boat);
            var opener = mgr.Crew.Where(c => !c.IsExhausted).OrderByDescending(c => c.BaseCharisma).FirstOrDefault() ?? speaker;
            Say(opener, "bark.shore.leave", "The crew go ashore on leave.", 0f);
            return true;
        }

        private static void Begin(ShoreRoute route, Transform boat)
        {
            var mgr = VirtualCrewManager.Instance;
            Active = true;
            Recalling = false;
            Stranded = false;
            _strandBarked = false;
            _nowhereLogged = false;
            _resumePending = false;
            Route = route;
            _boat = boat;
            _landingSnapped = false;
            _frame = null;
            Party.Clear();
            foreach (var c in mgr.Crew)
                Party.Add(c.Id);
            Tasks.Clear();
            CancelAsked.Clear();
            AfterReturn.Clear();
            ShoreLeaveSpots.Reset();
            _nextRelease = Time.unscaledTime;
            _nextTick = 0f;
            ShoreNavMesh.SetLeaveWanted(true);
            CrewDebugLog.Info(Phase, "Shore leave for " + Party.Count + " crew via " + route.Label
                + (route.IsAnchored ? " (anchored)" : " (moored)"));
        }

        /// <summary>All Hands Return: everyone stops and comes back aboard.</summary>
        internal static void Recall(string why = "ordered")
        {
            if (_resumePending)
            {
                // Not ashore yet after a load: the leave ends here with the time already spent.
                _resumePending = false;
                ShoreNavMesh.SetLeaveWanted(false);
                ApplyRefreshment(barks: true);
                return;
            }
            if (!Active || Recalling)
                return;
            Recalling = true;
            foreach (var task in LiveTasks.ToList())
                task.Recall();
            CrewDebugLog.Info(Phase, "All hands return (" + why + ")");
            var caller = LiveTasks.Where(t => t.HasLeft).Select(t => t.AssignedCrewman).FirstOrDefault();
            if (caller != null)
                Say(caller, "bark.shore.return", null, 0.5f);
        }

        /// <summary>
        /// An order that needs the crew aboard (unmoor, the anchor): all hands return first, then it is carried out.
        /// Without leave under way it runs now.
        /// </summary>
        internal static void RecallThen(Action order, string label)
        {
            if (!Active && !_resumePending)
            {
                order?.Invoke();
                return;
            }
            if (order != null)
                AfterReturn.Add(order);
            CrewDebugLog.Debug(Phase, "'" + label + "' waits for the crew to come back aboard");
            Recall(label);
            if (!Active)
                RunAfterReturn();
        }

        // The boat isn't held any more: everyone ashore is put on the ground by the ship and leaps aboard.
        private static void Strand()
        {
            Stranded = true;
            Recalling = true;
            Vector3? ground = null;
            if (_boat && ShoreNavMesh.TryFindGroundNear(_boat.position, StrandRadius, out var g))
                ground = g;
            int i = 0;
            Crewman first = null;
            foreach (var task in LiveTasks.ToList())
            {
                bool left = task.HasLeft;
                Vector3? spot = ground;
                if (ground.HasValue)
                {
                    // Side by side along the shore, so they don't all leap from one point.
                    Vector3 offset = Quaternion.Euler(0f, i * 47f, 0f) * Vector3.forward * (StrandSpread * ((i + 1) / 2));
                    if (ShoreNavMesh.TrySnap(ground.Value + offset, 2f, out var p))
                        spot = p;
                }
                task.Strand(spot);
                if (left && first == null)
                    first = task.AssignedCrewman;
                i++;
            }
            CrewDebugLog.Info(Phase, "The boat is no longer held: " + i + " crew put back aboard"
                + (ground.HasValue ? " from the shore by the ship" : " directly"));
            if (first != null && !_strandBarked)
            {
                _strandBarked = true;
                Say(first, "bark.shore.stranded", "Don't forget about us, " + CrewSpeech.AnyTitle() + "!", 0.3f, loud: true);
            }
        }

        private static void End()
        {
            CrewDebugLog.Info(Phase, "Shore leave over" + (Stranded ? " (stranded)" : ""));
            Active = false;
            Recalling = false;
            Route = null;
            _boat = null;
            Tasks.Clear();
            CancelAsked.Clear();
            ShoreLeaveSpots.Reset();
            ShoreNavMesh.SetLeaveWanted(false);
            ApplyRefreshment(barks: true, delay: Stranded ? 3f : 1.5f);
            Stranded = false;
            RunAfterReturn();
        }

        private static void RunAfterReturn()
        {
            var orders = AfterReturn.ToList();
            AfterReturn.Clear();
            foreach (var order in orders)
            {
                try { order(); }
                catch (Exception e) { CrewDebugLog.Error(Phase, "Order after the return failed: " + e); }
            }
        }

        // ------------------------------------------------------------------ refreshment

        /// <summary>The game day now, with the time of day as its fraction (refreshments end on it).</summary>
        internal static double NowDay => GameState.day + (Sun.sun != null ? Sun.sun.globalTime / 24.0 : 0.0);

        internal static void AddMinutesAshore(Crewman c, float minutes)
        {
            if (c == null || minutes <= 0f)
                return;
            MinutesAshore.TryGetValue(c.Id, out float had);
            MinutesAshore[c.Id] = had + minutes;
        }

        internal static float MinutesAshoreOf(Crewman c) =>
            c != null && MinutesAshore.TryGetValue(c.Id, out float m) ? m : 0f;

        // Each crewman's leave earns its tier; one or two of the crew say how they feel.
        private static void ApplyRefreshment(bool barks, float delay = 1.5f)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
            {
                MinutesAshore.Clear();
                return;
            }
            double now = NowDay;
            var byTier = new Dictionary<int, List<Crewman>>();
            foreach (var entry in MinutesAshore)
            {
                var c = mgr.Roster.All.FirstOrDefault(x => x.Id == entry.Key);
                if (c == null)
                    continue;
                var r = ShoreLeaveRules.Apply(c, entry.Value, now);
                CrewDebugLog.Debug(Phase, c.Name + " ashore " + (entry.Value / 60f).ToString("0.0") + " h: " + r
                    + (c.RefreshBonus > 0 ? " (now +" + c.RefreshBonus + " until day " + c.RefreshUntilDay.ToString("0.00") + ")" : ""));
                if (r.Tier == 0)
                    continue;
                if (!byTier.TryGetValue(r.Tier, out var list))
                    byTier[r.Tier] = list = new List<Crewman>();
                list.Add(c);
            }
            MinutesAshore.Clear();
            if (!barks || byTier.Count == 0)
                return;

            // The tier most of the crew reached (the higher on a tie) is what gets said.
            var main = byTier.OrderByDescending(kv => kv.Value.Count).ThenByDescending(kv => kv.Key).First();
            var speakers = main.Value.OrderBy(_ => Random.Next()).Take(main.Value.Count > 2 ? 2 : main.Value.Count).ToList();
            string key = "bark.shore.refreshed." + main.Key;
            for (int i = 0; i < speakers.Count; i++)
                Say(speakers[i], key, null, delay + i * 2.5f);
            // Someone who did better or worse than the rest may still say their own piece.
            foreach (var other in byTier.Where(kv => kv.Key != main.Key))
            {
                var c = other.Value[Random.Next(other.Value.Count)];
                if (Random.NextDouble() < 0.5)
                    Say(c, "bark.shore.refreshed." + other.Key, null, delay + speakers.Count * 2.5f + 1f);
            }
        }

        // Once a second: refreshments that have run out are dropped (and sometimes remarked on).
        private static void ExpireRefreshments()
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return;
            double now = NowDay;
            foreach (var c in mgr.Roster.All)
            {
                if (!c.ExpireRefreshment(now))
                    continue;
                CrewDebugLog.Debug(Phase, c.Name + "'s shore leave refreshment has worn off");
                if (mgr.Crew.Contains(c) && Random.NextDouble() < 0.5)
                    ChatterSystem.TrySay(c, "bark.shore.refresh_ended", new LineContext(), 1, null, 0);
            }
        }

        // ------------------------------------------------------------------ every frame

        internal static void Tick()
        {
            TickLines();
            if (Time.unscaledTime >= _nextTick)
            {
                _nextTick = Time.unscaledTime + 1f;
                ExpireRefreshments();
                if (_resumePending)
                    TickResume();
                if (Active)
                    TickSecond();
            }
            if (Active)
            {
                FollowWorldShift();
                // Every frame, not once a second: a crewman whose post is cancelled is free only until the board's
                // next tick hands it straight back.
                var mgr = VirtualCrewManager.Instance;
                if (!Recalling && mgr?.Tasks != null && _boat && CrewBoatContextResolver.GetActiveWorldBoat() == _boat)
                    SendPartyAshore(mgr);
            }
        }

        private static void TickSecond()
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null || mgr.Tasks == null)
                return;

            // The Captain took another boat: the crew stay with this one (their tasks end on their own).
            if (!_boat || CrewBoatContextResolver.GetActiveWorldBoat() != _boat)
            {
                if (!LiveTasks.Any())
                    End();
                return;
            }

            if (!Stranded && !ShoreRoute.IsBoatHeld())
                Strand();
            else if (!Recalling && mgr.IsAlerted)
                Recall(mgr.IsPanicActive ? "all hands on deck" : "battle stations");

            foreach (var done in Tasks.Where(kv => kv.Value.Status == CrewTaskStatus.Finished).Select(kv => kv.Key).ToList())
                Tasks.Remove(done);

            // One hired as all hands return is on the way too, and an order waiting for the crew waits for them.
            if (Recalling && Tasks.Count == 0 && (Stranded || !mgr.Crew.Any(c => c.CurrentTask is BoardTask)))
                End();
        }

        // Everyone who was aboard when leave was given, or hired since, goes as soon as they're free: their work is
        // cancelled first.
        private static void SendPartyAshore(VirtualCrewManager mgr)
        {
            foreach (var c in mgr.Crew)
            {
                if (!Party.Contains(c.Id) || (Tasks.TryGetValue(c, out var existing) && existing.Status != CrewTaskStatus.Finished))
                    continue;
                var current = c.CurrentTask;
                if (current is ShoreLeaveTask)
                    continue;
                if (current != null)
                {
                    // A new hire walking aboard finishes that first; anything else is put down.
                    if (current is BoardTask || CancelAsked.Contains(current))
                        continue;
                    CancelAsked.Add(current);
                    mgr.Tasks.Cancel(current, "shore leave");
                    // Submit the leave at once while they're free: a standing post (lookout, helm) is otherwise
                    // handed straight back to them by the next board tick, and they never get away.
                    if (c.CurrentTask != null)
                        continue;
                }
                float release = Mathf.Max(Time.unscaledTime, _nextRelease);
                _nextRelease = release + DisembarkGapSeconds;
                StartLeave(mgr, new ShoreLeaveTask(c, release, Random.Next()));
            }
        }

        private static void StartLeave(VirtualCrewManager mgr, ShoreLeaveTask task)
        {
            var c = task.AssignedCrewman;
            mgr.Tasks.Submit(task, CommandSource.System("shore_leave"));
            if (mgr.Tasks.AssignNow(task, c))
                Tasks[c] = task;
            else
                mgr.Tasks.Cancel(task, c.Name + " is busy");
        }

        /// <summary>
        /// A crewman just hired for the ship whose crew are ashore joins them: from <paramref name="hiredAt"/>, where they
        /// stood by the trader, or over the side like the rest when nobody saw them hired (null). False when there is no
        /// leave to join, or all hands are on their way back: they come aboard as usual.
        /// </summary>
        internal static bool TryJoin(Crewman c, Pose? hiredAt)
        {
            var mgr = VirtualCrewManager.Instance;
            if (!Active || Recalling || c == null || mgr?.Tasks == null || !_boat || CrewBoatContextResolver.GetActiveWorldBoat() != _boat)
                return false;
            Party.Add(c.Id);
            // Anchored off, the shore surveyed can end short of the trader. With no way from there they'd walk straight through
            // the hills to everywhere they go, so they start from the ship with the others.
            bool cutOff = hiredAt.HasValue && ShoreNavMesh.CoversLeave && !ShoreNavMesh.TryPathLength(hiredAt.Value.position, LandingGround, out _);
            CrewDebugLog.Info(Phase, c.Name + ", just hired, joins the shore leave" + (cutOff ? " from the ship: no way from the trader to the landing" : ""));
            if (hiredAt.HasValue && !cutOff)
                StartLeave(mgr, new ShoreLeaveTask(c, Time.unscaledTime, Random.Next(), hiredAt));
            return true;
        }

        private static void FollowWorldShift()
        {
            var current = ShoreNavMesh.Frame;
            if (current != _frame)
            {
                _frame = current;
                _frameAt = _frame ? _frame.position : Vector3.zero;
                return;
            }
            if (!_frame)
                return;
            Vector3 delta = _frame.position - _frameAt;
            if (delta.sqrMagnitude < 1e-6f)
                return;
            _frameAt = _frame.position;
            _landingGround += delta;
            ShoreLeaveSpots.Translate(delta);
        }

        /// <summary>
        /// A crewman ashore found nowhere to go. Once the shore is surveyed that means the landing is cut off from the rest
        /// of it, and they all stand where they landed: worth a line in a player's log, once a leave.
        /// </summary>
        internal static void NoteNowhereToGo(Crewman c)
        {
            if (_nowhereLogged || !ShoreNavMesh.CoversLeave)
                return;
            _nowhereLogged = true;
            CrewDebugLog.Info(Phase, c.Name + " finds nowhere to go from the landing at " + LandingGround.ToString("F1") + " ("
                + Route?.Label + "; " + ShoreLeaveSpots.Shops.Count + " shops and " + ShoreLeaveSpots.Taverns.Count
                + " taverns within reach): it may be cut off from the rest of the shore");
        }

        // ------------------------------------------------------------------ others ashore

        /// <summary>Another crewman already at the same stall or bar as <paramref name="task"/>, to talk to.</summary>
        internal static Crewman CompanionAt(ShoreLeaveTask task, ShoreLeaveSpot spot)
        {
            if (spot == null)
                return null;
            foreach (var other in LiveTasks)
            {
                if (other == task)
                    continue;
                var at = other.Spot;
                if (at == null || at.Activity != spot.Activity)
                    continue;
                if ((spot.Activity == ShoreLeaveActivity.Shop && at.Shop == spot.Shop)
                    || (spot.Activity == ShoreLeaveActivity.Tavern && at.Tavern == spot.Tavern))
                    return other.AssignedCrewman;
            }
            return null;
        }

        // ------------------------------------------------------------------ speech

        private static void Say(Crewman c, string key, string banner, float delay, bool loud = false)
        {
            Lines.Add(new PendingLine { Crew = c, Key = key, Banner = banner, Due = Time.unscaledTime + delay });
            _loudKeys[key] = loud;
        }

        private static readonly Dictionary<string, bool> _loudKeys = new Dictionary<string, bool>();

        private static void TickLines()
        {
            if (Lines.Count == 0)
                return;
            float now = Time.unscaledTime;
            for (int i = Lines.Count - 1; i >= 0; i--)
            {
                var line = Lines[i];
                if (now < line.Due)
                    continue;
                Lines.RemoveAt(i);
                if (line.Crew == null)
                    continue;
                _loudKeys.TryGetValue(line.Key, out bool loud);
                string said = ChatterSystem.TrySay(line.Crew, line.Key, new LineContext(), 1, null, 0, force: true, loud: loud);
                CrewDebugLog.Debug(Phase, line.Crew.Name + " [" + line.Key + "]: " + said);
                if (!said.StartsWith("said") && line.Banner != null)
                    CrewAnnounce.Banner(line.Banner);
            }
        }

        // ------------------------------------------------------------------ save and load

        internal static ShoreLeaveSaveData CaptureSave()
        {
            if (!Active && !_resumePending)
                return null;
            return new ShoreLeaveSaveData
            {
                active = true,
                minutesAshore = MinutesAshore.Count > 0 ? new Dictionary<string, float>(MinutesAshore) : null,
            };
        }

        /// <summary>After a load: crew are aboard; a leave under way when saved resumes once they can go ashore again.</summary>
        internal static void RestoreSave(ShoreLeaveSaveData data)
        {
            ResetState();
            if (data == null || !data.active)
                return;
            if (data.minutesAshore != null)
                foreach (var kv in data.minutesAshore)
                    MinutesAshore[kv.Key] = kv.Value;
            _resumePending = true;
            _resumeSince = Time.unscaledTime;
            ShoreNavMesh.SetLeaveWanted(true);
            CrewDebugLog.Info(Phase, "Loaded with shore leave under way; the crew go ashore again once they can");
        }

        private static void TickResume()
        {
            if (CanGiveForResume())
            {
                Resume();
                return;
            }
            if (Time.unscaledTime - _resumeSince < ResumeGiveUpSeconds)
                return;
            CrewDebugLog.Info(Phase, "Couldn't resume shore leave after the load; it ends with the time already spent");
            _resumePending = false;
            ShoreNavMesh.SetLeaveWanted(false);
            ApplyRefreshment(barks: false);
        }

        private static bool CanGiveForResume()
        {
            var mgr = VirtualCrewManager.Instance;
            return mgr != null && mgr.Crew.Count > 0 && CrewNavigationCoordinator.Instance != null && CanGive();
        }

        private static bool Resume()
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat || !ShoreRoute.TryFind(boat.position, out var route, null, forLeave: true, quiet: true))
                return false;
            Begin(route, boat);   // keeps the minutes already spent ashore
            CrewDebugLog.Info(Phase, "Shore leave resumed after the load");
            return true;
        }

        // ------------------------------------------------------------------ teardown

        private static void ResetState()
        {
            Active = false;
            Recalling = false;
            Stranded = false;
            Route = null;
            _boat = null;
            _resumePending = false;
            MinutesAshore.Clear();
            Party.Clear();
            Tasks.Clear();
            CancelAsked.Clear();
            AfterReturn.Clear();
            Lines.Clear();
            ShoreLeaveSpots.Reset();
            ShoreNavMesh.SetLeaveWanted(false);
        }

        internal static void Shutdown() => ResetState();

        // ------------------------------------------------------------------ harness

        internal static object Describe() => new Dictionary<string, object>
        {
            { "active", Active },
            { "recalling", Recalling },
            { "stranded", Stranded },
            { "resumePending", _resumePending },
            { "route", Route?.Label },
            { "landing", Route != null ? LandingGround.ToString("F1") : null },
            { "navmesh", ShoreNavMesh.StatusLabel + (ShoreNavMesh.CoversLeave ? " (leave area)" : "") + (ShoreNavMesh.IsWild ? " (wild)" : "") },
            { "canGive", !Active && CanGive() },
            { "crew", LiveTasks.Select(t => t.AssignedCrewman.Name + ": " + t.StatusText
                + (t.Spot != null ? " @ " + t.Spot : "")
                + " " + (MinutesAshoreOf(t.AssignedCrewman) / 60f).ToString("0.00") + " h").ToList() },
            { "minutesAshore", MinutesAshore.ToDictionary(kv => kv.Key, kv => kv.Value) },
        };
    }
}
