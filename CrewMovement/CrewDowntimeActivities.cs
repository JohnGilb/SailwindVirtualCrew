using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Downtime activities (docs/DowntimeApi.md): what a long-idle crewman rolls between. Relax (a place serving it,
    /// else the deck), Join (another idle crewman, matching what they are doing), Browse (look a desk or a cabinet
    /// over: places only) and the activities mods register (Api.CrewDowntime.RegisterActivity).
    /// </summary>
    internal sealed partial class CrewNavigationCoordinator
    {
        /// <summary>Harness and developer: each crewman in downtime, "Name: activity, pose[, walking][, with X]", one per line.</summary>
        internal static string DowntimeStates()
        {
            var nav = Instance;
            if (nav == null)
                return "";
            var lines = new List<string>();
            foreach (var actor in nav._actorsByCrew.Values)
                if (actor.IsValid)
                    lines.Add(actor.DowntimeState());
            return string.Join("\n", lines.ToArray());
        }

        /// <summary>
        /// The player changed how far <paramref name="crewman"/> may wander: one in downtime beyond the new radius goes
        /// back to their rest location (and starts idling afresh there).
        /// </summary>
        internal void OnWanderRadiusChanged(Crewman crewman)
        {
            if (crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsValid)
                actor.OnWanderRadiusChanged();
        }

        /// <summary>Harness: makes <paramref name="crewId"/> (id or name) start <paramref name="activityId"/> now, as if just rolled. False when they can't.</summary>
        internal static bool ForceDowntimeActivity(string crewId, string activityId)
        {
            var nav = Instance;
            var c = ChatterSystem.CrewById(crewId);
            return nav != null && c != null && nav._actorsByCrew.TryGetValue(c, out var actor) && actor.IsValid && actor.ForceActivity(activityId);
        }

        /// <summary>Harness: sets a crewman's wander radius (metres; negative for no limit), as the roster's button does.</summary>
        internal static float SetWanderRadius(string crewId, float metres)
        {
            var c = ChatterSystem.CrewById(crewId);
            if (c == null)
                return float.NaN;
            c.SetWanderRadius(metres);
            Instance?.OnWanderRadiusChanged(c);
            return c.WanderRadius;
        }

        /// <summary>Harness: how far each crewman stands from their rest stand point now, "Name: 1.23", one per line.</summary>
        internal static string DistancesFromRest()
        {
            var nav = Instance;
            if (nav == null)
                return "";
            var lines = new List<string>();
            foreach (var actor in nav._actorsByCrew.Values)
                if (actor.IsValid && actor.HasRest)
                    lines.Add(actor.Crew.Name + ": " + actor.DistanceFromRest.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            return string.Join("\n", lines.ToArray());
        }

        /// <summary>Harness: every idle crewman with a rest location rolls a major action now, a little apart. How many.</summary>
        internal static int ForceMajorDowntime(float staggerSeconds) =>
            Instance?.ForceDowntime(CrewDowntimeLevel.MajorWander, staggerSeconds) ?? 0;

        private sealed partial class RuntimeActor
        {
            private abstract class BuiltInActivity
            {
                internal abstract string Id { get; }
                internal abstract double Weight { get; }
                /// <summary>Others may walk over and join a crewman doing this.</summary>
                internal virtual bool Joinable => false;
                /// <summary>Whether it is worth rolling for this crewman now (cheap: once a major action).</summary>
                internal virtual bool CanStart(RuntimeActor actor) => true;
                /// <summary>Starts it: false when it turns out it can't be done here and now.</summary>
                internal abstract bool TryStart(RuntimeActor actor);
            }

            private sealed class RelaxActivity : BuiltInActivity
            {
                internal override string Id => DowntimeRules.Relax;
                internal override double Weight => DowntimeRules.RelaxWeight;
                internal override bool Joinable => true;
                internal override bool TryStart(RuntimeActor actor) => actor.StartRelax();
            }

            private sealed class JoinActivity : BuiltInActivity
            {
                internal override string Id => DowntimeRules.Join;
                internal override double Weight => DowntimeRules.JoinWeight;
                internal override bool CanStart(RuntimeActor actor) => CrewNavigationCoordinator.Instance.SocialCandidates(actor).Count > 0;
                internal override bool TryStart(RuntimeActor actor) => actor.TryStartSocial();
            }

            // Look a desk, a cabinet or a shelf over: only where there is such a place, never on the bare deck.
            private sealed class BrowseActivity : BuiltInActivity
            {
                internal override string Id => DowntimeRules.Browse;
                internal override double Weight => DowntimeRules.BrowseWeight;
                internal override bool CanStart(RuntimeActor actor) => actor.UsablePlaces(DowntimeRules.Browse).Count > 0;
                internal override bool TryStart(RuntimeActor actor) => actor.TryTakeAPlace(DowntimeRules.Browse);
            }

            private static readonly BuiltInActivity[] Activities = { new RelaxActivity(), new JoinActivity(), new BrowseActivity() };

            private static BuiltInActivity FindActivity(string id)
            {
                foreach (var a in Activities)
                    if (a.Id == id)
                        return a;
                return null;
            }

            // The activity under way, or null: none rolled since the crewman went idle (standing about at rest).
            private string _downtimeActivity;

            // A crewman standing about with nothing rolled yet counts as relaxing on the deck: joinable, as before.
            private bool IsInJoinableActivity
            {
                get
                {
                    if (_downtimeActivity == null)
                        return true;
                    var builtIn = FindActivity(_downtimeActivity);
                    if (builtIn != null)
                        return builtIn.Joinable;
                    var mod = _modActivity;
                    if (mod == null || DowntimeItems.SafeId(mod) != _downtimeActivity)
                        return false;
                    try { return mod.Joinable; }
                    catch { return false; }
                }
            }

            private void StartMajorAction()
            {
                EndCurrentDowntime(Api.DowntimeEnd.Finished);
                _nextDowntimeAction = Now + DowntimeRange(MajorMinDelay, MajorMaxDelay);
                _rollPlaces.Clear();

                var options = new List<KeyValuePair<string, double>>();
                foreach (var a in Activities)
                    if (a.CanStart(this))
                        options.Add(new KeyValuePair<string, double>(a.Id, a.Weight));
                // Mods' activities, each asked with what this crewman knows now.
                var contexts = new Dictionary<string, Api.DowntimeContext>();
                foreach (var mod in DowntimeItems.Activities.ToList())
                {
                    string id = DowntimeItems.SafeId(mod);
                    if (id == null)
                        continue;
                    try
                    {
                        var ctx = BuildContext(id);
                        if (!mod.CanStart(ctx))
                            continue;
                        double weight = mod.Weight(ctx);
                        if (weight > 0 && !double.IsNaN(weight) && !double.IsInfinity(weight))
                        {
                            contexts[id] = ctx;
                            options.Add(new KeyValuePair<string, double>(id, weight));
                        }
                    }
                    catch (System.Exception e)
                    {
                        WarnActivity(mod, "Weight/CanStart", e);
                    }
                }

                string started = DowntimeRules.Roll(options, DowntimeRandom.NextDouble, id => TryStartActivity(id, contexts));
                SetActivity(started, "rolled");
                CrewDebugLog.Debug(Phase, "Downtime activity crew='" + Crew.Name + "' rolled=" + (started ?? "none")
                    + " from=" + options.Count + (_place != null ? " place=" + _place.Key : ""));
            }

            private bool TryStartActivity(string id, Dictionary<string, Api.DowntimeContext> contexts)
            {
                var builtIn = FindActivity(id);
                if (builtIn != null)
                    return builtIn.TryStart(this);
                var mod = DowntimeItems.FindModActivity(id);
                if (mod == null)
                    return false;
                if (contexts == null || !contexts.TryGetValue(id, out var ctx))
                    ctx = BuildContext(id);
                return StartModActivity(mod, ctx);
            }

            // Relax: a place serving it when there is one in reach; the deck only when there is none (a crewman never
            // sits on the floor next to a free chair).
            private bool StartRelax()
            {
                if (TryTakeAPlace(DowntimeRules.Relax))
                    return true;
                return StartDeckRelax();
            }

            // Relax with no place to rest: walk somewhere near rest, then stand, sit or lie on the deck there. Always
            // starts: with nowhere to walk, the posture is taken where they are.
            private bool StartDeckRelax()
            {
                var posture = DowntimeRules.PickDeckPosture(DowntimeRandom.NextDouble());
                if (!HasAnimatedBody)
                    posture = DowntimeRules.DeckPosture.Stand;
                DowntimePose pose = posture == DowntimeRules.DeckPosture.Lie ? DowntimePose.Lying
                    : posture == DowntimeRules.DeckPosture.Sit ? DowntimePose.Sitting
                    : DowntimePose.Standing;
                CrewSeatPose seat = SeatPoses[DowntimeRandom.Next(SeatPoses.Length)];

                // Somewhere within their wander radius (anywhere aboard with no limit); at 0 m, right here.
                float cap = Crew.WanderRadius;
                Vector3 spot = _logicAgent.CurrentLocalPosition;
                bool picked = DowntimeRules.MayWalk(cap)
                    && (DowntimeRules.IsLimited(cap) ? TryPickSpotNearRest(cap, out spot) : TryPickSpotOnDeck(out spot));
                if (picked && WalkTo(spot, null, pose, seat))
                {
                    CrewDebugLog.Debug(Phase, "Downtime relax crew='" + Crew.Name + "' walk to=" + spot + " then=" + pose);
                    return true;
                }

                TakeDeckPosture(pose, seat);
                CrewDebugLog.Debug(Phase, "Downtime relax crew='" + Crew.Name + "' here pose=" + _downtimePose);
                return true;
            }

            // On the deck where they stand: lying needs room for the whole body, else they sit; sitting and lying need
            // an animated body, else they stand.
            private void TakeDeckPosture(DowntimePose pose, CrewSeatPose seat)
            {
                if (pose == DowntimePose.Lying && TryLieDownHere())
                    return;
                if (pose != DowntimePose.Standing && TrySitDownHere(seat))
                    return;
                ChangeDowntimePose(DowntimePose.Standing, _downtimeSeatPose);
            }

            internal bool HasRest => _hasRestLocation;
            internal float DistanceFromRest => Vector3.Distance(_logicAgent.CurrentLocalPosition, _restStandLocalPosition);

            internal bool ForceActivity(string id)
            {
                var activity = FindActivity(id);
                var mod = activity == null ? DowntimeItems.FindModActivity(id) : null;
                if (activity == null && mod == null || !IsDowntimeEligible)
                    return false;
                EndSocial();
                EndCurrentDowntime(Api.DowntimeEnd.Finished);
                _rollPlaces.Clear();
                if (_downtimeWalking)
                    _logicAgent.Stop();
                _downtimeWalking = false;
                _walkPending = false;
                _idleSince = Now - MajorWanderAfterSeconds - 1f;
                _idleClockRunning = true;
                _nextDowntimeAction = Now + DowntimeRange(MajorMinDelay, MajorMaxDelay);
                if (activity != null ? !activity.CanStart(this) || !activity.TryStart(this) : !TryStartActivity(id, null))
                    return false;
                SetActivity(id, "forced");
                CrewDebugLog.Debug(Phase, "Downtime activity forced crew='" + Crew.Name + "' activity=" + id);
                return true;
            }

            internal void OnWanderRadiusChanged()
            {
                if (_idleClockRunning && _hasRestLocation && !DowntimeRules.WithinRadius(Crew.WanderRadius, DistanceFromRest))
                {
                    CrewDebugLog.Debug(Phase, "Downtime outside the new wander radius crew='" + Crew.Name + "' distance="
                        + DistanceFromRest.ToString("0.0") + " radius=" + DowntimeRules.WanderLabel(Crew.WanderRadius));
                    ResetDowntime();
                }
            }

            private readonly List<Vector3> _wanderPath = new List<Vector3>();

            // Whether a downtime destination keeps within the crewman's wander radius: straight-line from the rest stand
            // point, and every corner of the walk there (a little slack for doorways and masts).
            private bool IsWithinWander(Vector3 localTarget)
            {
                float cap = Crew.WanderRadius;
                if (!DowntimeRules.IsLimited(cap))
                    return true;
                if (!DowntimeRules.WithinRadius(cap, Vector3.Distance(localTarget, _restStandLocalPosition)))
                    return false;
                if (!_navMeshProvider.TryCalculatePathLocal(_logicAgent.CurrentLocalPosition, localTarget, NavMeshSnap, _wanderPath, out bool complete)
                    || !complete)
                    return false;
                foreach (var corner in _wanderPath)
                    if (!DowntimeRules.PathWithinRadius(cap, Vector3.Distance(corner, _restStandLocalPosition)))
                        return false;
                return true;
            }

            // No limit: a random reachable spot anywhere on the crew's decks (probes dropped through the boat's bounds,
            // each snapped to the nearest walkable floor).
            private bool TryPickSpotOnDeck(out Vector3 spot)
            {
                spot = _logicAgent.CurrentLocalPosition;
                var proxy = _navMeshProvider.Proxy;
                if (proxy == null || !proxy.IsValid)
                    return false;
                Bounds bounds = proxy.Bounds;
                Transform root = proxy.Root.transform;
                float top = Mathf.Min(bounds.max.y, bounds.min.y + DeckProbeHeight);
                for (int attempt = 0; attempt < 12; attempt++)
                {
                    var world = new Vector3(
                        Mathf.Lerp(bounds.min.x, bounds.max.x, (float)DowntimeRandom.NextDouble()),
                        Mathf.Lerp(bounds.min.y, top, (float)DowntimeRandom.NextDouble()),
                        Mathf.Lerp(bounds.min.z, bounds.max.z, (float)DowntimeRandom.NextDouble()));
                    if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(root.InverseTransformPoint(world), DeckProbeSnap, out var onDeck))
                        continue;
                    Vector3 local = _navMeshProvider.WorldToProxyLocal(onDeck);
                    if (Api.CrewDeck.IsReservedLocal(local, 0.4f) || !CanWalkTo(local))
                        continue;
                    spot = local;
                    return true;
                }
                CrewDebugLog.Debug(Phase, "Downtime found no deck to walk to crew='" + Crew.Name + "'");
                return false;
            }

            // Deck probes for a spot anywhere aboard: up to this far above the bottom of the boat, snapped this far.
            private const float DeckProbeHeight = 6f;
            private const float DeckProbeSnap = 4f;

            internal string DowntimeState()
            {
                string state = Crew.Name + ": " + (_downtimeActivity ?? (_idleClockRunning ? "idle" : "none"))
                    + ", " + _downtimePose.ToString().ToLowerInvariant()
                    + (_downtimePose == DowntimePose.Sitting ? " (" + _downtimeSeatPose + ")" : "");
                if (_place != null) state += (_atPlace ? ", at " : ", going to ") + _place.Key;
                if (_modActivity != null) state += _modBegun ? ", begun" : ", not begun";
                if (_downtimeWalking) state += ", walking";
                if (_socialPartner != null) state += ", with " + _socialPartner.Crew.Name;
                return state + ", level " + DowntimeLevel + ", wander " + DowntimeRules.WanderLabel(Crew.WanderRadius);
            }
        }
    }
}
