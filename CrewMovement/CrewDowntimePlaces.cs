using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Downtime places and mods' activities on the crewman's side (docs/DowntimeApi.md): choosing a place, walking to
    /// it, the last step onto it, checking it while there, getting up, and carrying out a mod's plan.
    /// </summary>
    internal sealed partial class CrewNavigationCoordinator
    {
        /// <summary>What <paramref name="crewId"/> is doing in downtime (Api.CrewDowntime.ActivityOf).</summary>
        internal static string DowntimeActivityOf(string crewId)
        {
            return DowntimeActivityOf(ChatterSystem.CrewById(crewId));
        }

        /// <summary>The same for a crewman in hand: the (activity=...) fact of their lines.</summary>
        internal static string DowntimeActivityOf(Crewman c)
        {
            var nav = Instance;
            return nav != null && c != null && nav._actorsByCrew.TryGetValue(c, out var actor) && actor.IsValid ? actor.CurrentDowntimeActivity : null;
        }

        /// <summary>Harness: every downtime place aboard, "key posture group=… usable|why held=…", one per line.</summary>
        internal static string DowntimePlacesReport() => DowntimeItems.PlacesReport();

        /// <summary>
        /// Harness: for each crewman seated or lying in downtime, where the body's hips are against where they should
        /// be: "Name: place|deck posture err=0.031 dy=0.004". At a place, the place's hips; on the deck, the root's.
        /// </summary>
        internal static string DowntimeHips()
        {
            var nav = Instance;
            if (nav == null)
                return "";
            var lines = new List<string>();
            foreach (var actor in nav._actorsByCrew.Values)
                if (actor.IsValid && actor.HipsReport() is string line)
                    lines.Add(line);
            return string.Join("\n", lines.ToArray());
        }

        // Crew at places on the same item or group, both settled and neither already with a partner: company for
        // chatter, though neither walked over to the other.
        private void AddPlaceCompany(List<KeyValuePair<Crewman, Crewman>> pairs)
        {
            var settled = _actorsByCrew.Values.Where(a => a.IsValid && a.PlaceGroupTogether != null && a.SocialPartnerTogether == null && !a.HasSocialPartner)
                .OrderBy(a => a.Crew.Id, StringComparer.Ordinal).ToList();
            var taken = new HashSet<Crewman>(pairs.SelectMany(p => new[] { p.Key, p.Value }));
            for (int i = 0; i < settled.Count; i++)
            {
                if (taken.Contains(settled[i].Crew))
                    continue;
                for (int j = i + 1; j < settled.Count; j++)
                {
                    if (taken.Contains(settled[j].Crew) || settled[j].PlaceGroupTogether != settled[i].PlaceGroupTogether)
                        continue;
                    pairs.Add(new KeyValuePair<Crewman, Crewman>(settled[i].Crew, settled[j].Crew));
                    taken.Add(settled[i].Crew);
                    taken.Add(settled[j].Crew);
                    break;
                }
            }
        }

        private sealed partial class RuntimeActor
        {
            // The place held (walking to it or at it), and how the stay goes.
            private DowntimeItems.LivePlace _place;
            private bool _atPlace;
            // The place is on something that moves by itself (Api.CrewRestFrame).
            private Api.CrewRestFrame _placeFrame;
            private RestingPose _placeMoving;
            // Just arrived: a remark on the thing is due if they came to browse.
            private bool _remarkDue;
            private float _placeUntil;
            private float _placeSeconds;
            private float _placeNextCheck;
            private Vector3 _placeAnchorLocal;
            // Boat-local: where the head turns (a place's LookAt, or a mod's LookAt).
            private Vector3? _downtimeLookLocal;
            private bool _nodRequested;

            // A mod's activity under way: its plan, whether it has begun, when a plan off any place ends.
            private Api.DowntimeActivity _modActivity;
            private DowntimePlan _modPlan;
            private bool _modBegun;
            private float _modUntil;
            private bool _modFinish;
            private DowntimeCrewHandle _handle;

            // A place counts as moved once its anchor has shifted this far since it was taken.
            private const float PlaceMovedTolerance = 0.3f;
            private const float PlaceCheckSeconds = 0.5f;

            private Transform Boat => _context?.WorldBoat;

            internal bool HasSocialPartner => _socialPartner != null;

            internal string CurrentDowntimeActivity => _idleClockRunning && IsDowntimeEligible ? _downtimeActivity : null;

            internal string PlaceGroupTogether => _place != null && _atPlace && !_downtimeWalking ? _place.Item.Group : null;

            // ------------------------------------------------------------------ the activity under way

            // The activity under way changes: crew log and the API event (Ended for the old, Began for the new).
            private void SetActivity(string id, string why)
            {
                string old = _downtimeActivity;
                if (old == id)
                    return;
                _downtimeActivity = id;
                if (old != null)
                    CrewRuntime.Publish(new Core.DowntimeChanged { CrewId = Crew.Id, ActivityId = old, How = "ended", Why = why });
                if (id != null)
                    CrewRuntime.Publish(new Core.DowntimeChanged { CrewId = Crew.Id, ActivityId = id, PlaceKey = _place?.Key, How = "began", Why = why });
            }

            // Ends whatever is under way (a place, a mod's activity) before something else: they stand where they are.
            private void EndCurrentDowntime(DowntimeEnd why)
            {
                EndModActivity(why);
                LeavePlace(why);
            }

            // ------------------------------------------------------------------ choosing a place

            private readonly Dictionary<string, List<KeyValuePair<DowntimeItems.LivePlace, float>>> _rollPlaces =
                new Dictionary<string, List<KeyValuePair<DowntimeItems.LivePlace, float>>>();

            // Usable places serving the activity within the wander radius, with their distance from here; worked out
            // once a roll.
            private List<KeyValuePair<DowntimeItems.LivePlace, float>> UsablePlaces(string activityId, DowntimeContext ctx = null)
            {
                if (_rollPlaces.TryGetValue(activityId, out var cached))
                    return cached;
                var list = new List<KeyValuePair<DowntimeItems.LivePlace, float>>();
                _rollPlaces[activityId] = list;
                var boat = Boat;
                var nav = CrewNavigationCoordinator.Instance;
                if (!boat || nav == null)
                    return list;
                float cap = Crew.WanderRadius;
                Vector3 here = _logicAgent.CurrentLocalPosition;
                bool animated = HasAnimatedBody;
                foreach (var item in DowntimeItems.Items(boat))
                {
                    if (!item.Serves(activityId) || !Allowed(item, ctx, activityId))
                        continue;
                    foreach (var p in item.Places)
                    {
                        if (!DowntimeItems.Usable(p, boat, nav, Crew.Id, animated, out _))
                            continue;
                        Vector3 approach = boat.InverseTransformPoint(p.ApproachWorld(boat));
                        if (!DowntimeRules.WithinRadius(cap, Vector3.Distance(approach, _restStandLocalPosition)))
                            continue;
                        list.Add(new KeyValuePair<DowntimeItems.LivePlace, float>(p, Vector3.Distance(approach, here)));
                    }
                }
                list.Sort((a, b) => DowntimeScores.Score(b.Key.Item.Spec.Appeal, b.Value).CompareTo(DowntimeScores.Score(a.Key.Item.Spec.Appeal, a.Value)));
                return list;
            }

            private bool Allowed(DowntimeItems.LivePlace place) => Allowed(place.Item, null, null);

            private bool Allowed(DowntimeItems.LiveItem item, DowntimeContext ctx, string activityId)
            {
                if (item.Spec.Allow == null)
                    return true;
                try
                {
                    return item.Spec.Allow(ctx ?? BuildContext(activityId ?? DowntimeRules.Relax, withPlaces: false));
                }
                catch (Exception e)
                {
                    DowntimeItems.Disable(item, e);
                    return false;
                }
            }

            // Draws a place by score and takes it; one that turns out out of reach (by path, or past the wander radius
            // round a corner) drops out and the draw is made again.
            private bool TryTakeAPlace(string activityId, float seconds = 0f)
            {
                var options = new List<KeyValuePair<DowntimeItems.LivePlace, float>>(UsablePlaces(activityId));
                var boat = Boat;
                while (options.Count > 0)
                {
                    var weights = options.Select(o => (double)DowntimeScores.Score(o.Key.Item.Spec.Appeal, o.Value)).ToList();
                    int i = DowntimeRules.PickWeighted(weights, DowntimeRandom.NextDouble());
                    if (i < 0)
                        return false;
                    var place = options[i].Key;
                    options.RemoveAt(i);
                    if (TakePlace(place, seconds))
                        return true;
                }
                return false;
            }

            private bool CanReachPlace(DowntimeItems.LivePlace place, Transform boat, out Vector3 approachLocal)
            {
                approachLocal = boat.InverseTransformPoint(place.ApproachWorld(boat));
                if (LocalHorizontalDistance(approachLocal, _logicAgent.CurrentLocalPosition) < RoomTolerance)
                    return true;
                if (!DowntimeRules.MayWalk(Crew.WanderRadius))
                    return false;
                return CanWalkTo(approachLocal) && IsWithinWander(approachLocal);
            }

            private static CrewSeatPose SeatFor(DowntimePosture posture)
            {
                switch (posture)
                {
                    case DowntimePosture.SitRaised: return CrewSeatPose.FeetDown;
                    case DowntimePosture.SitEdge: return CrewSeatPose.Dangle;
                    case DowntimePosture.SitAstride: return CrewSeatPose.Straddle;
                    default: return SeatPoses[DowntimeRandom.Next(SeatPoses.Length)];
                }
            }

            private static DowntimePose PoseFor(DowntimePosture posture) =>
                posture == DowntimePosture.Lie ? DowntimePose.Lying
                : posture == DowntimePosture.Stand || posture == DowntimePosture.Lean ? DowntimePose.Standing
                : DowntimePose.Sitting;

            // Claims the place and walks to it (or takes it at once when already there).
            private bool TakePlace(DowntimeItems.LivePlace place, float seconds)
            {
                var boat = Boat;
                if (!boat || !CanReachPlace(place, boat, out var approachLocal))
                    return false;
                if (_place != place)
                    LeavePlace(DowntimeEnd.Finished);
                if (!DowntimeItems.Claim(place, Crew.Id))
                    return false;
                _place = place;
                _atPlace = false;
                _placeSeconds = seconds;
                Vector3 facingLocal = boat.InverseTransformDirection(place.FacingWorld(boat));
                Quaternion facing = Quaternion.LookRotation(new Vector3(facingLocal.x, 0f, facingLocal.z), Vector3.up);
                DowntimePose pose = PoseFor(place.Posture);
                CrewSeatPose seat = SeatFor(place.Posture);
                // Long enough to get there; the stay is set on arrival.
                _nextDowntimeAction = Now + WanderWalkTimeout + PoseTransitionSeconds + 1f;
                if (LocalHorizontalDistance(approachLocal, _logicAgent.CurrentLocalPosition) < RoomTolerance)
                {
                    _pendingPose = pose;
                    _pendingSeatPose = seat;
                    _downtimeArrivalFacing = facing;
                    ArriveAtPlace();
                    return _place == place;
                }
                if (!WalkTo(approachLocal, facing, pose, seat))
                {
                    LeavePlace(DowntimeEnd.Failed);
                    return false;
                }
                CrewDebugLog.Debug(Phase, "Downtime place crew='" + Crew.Name + "' going to=" + place.Key + " posture=" + place.Posture);
                return true;
            }

            // The last step: onto the seat, the carpet, the spot at the desk.
            private void ArriveAtPlace()
            {
                var boat = Boat;
                var place = _place;
                if (!boat || place == null)
                    return;
                if (!DowntimeItems.Usable(place, boat, CrewNavigationCoordinator.Instance, Crew.Id, HasAnimatedBody, out var why))
                {
                    CrewDebugLog.Debug(Phase, "Downtime place lost on arrival crew='" + Crew.Name + "' place=" + place.Key + " why=" + why);
                    LeavePlace(DowntimeEnd.PlaceLost);
                    _nextDowntimeAction = Now;
                    return;
                }
                Quaternion facing = _downtimeArrivalFacing ?? GetVisualLocalRotation();
                _poseSync.SetPoseOverride(_logicAgent.CurrentLocalPosition, facing);
                ChangeDowntimePose(_pendingPose, _pendingSeatPose);
                _atPlace = true;
                _placeFrame = Api.CrewRestFrame.Of(place.Item.Anchor);
                if (_placeFrame)
                {
                    _placeMoving = new RestingPose(_placeFrame, place.BodyWorld(boat), place.FacingWorld(boat));
                    _placeFrame.Enter(Crew.Id);
                }
                _remarkDue = true;
                _placeAnchorLocal = boat.InverseTransformPoint(place.Item.Anchor.position);
                float min = Mathf.Max(1f, place.Def.MinSeconds), max = Mathf.Max(min, place.Def.MaxSeconds);
                _placeUntil = Now + (_placeSeconds > 0f ? _placeSeconds : DowntimeRange(min, max));
                _nextDowntimeAction = _placeUntil;
                _placeNextCheck = Now + PlaceCheckSeconds;
                var look = place.LookWorld(boat);
                _downtimeLookLocal = look.HasValue ? boat.InverseTransformPoint(look.Value) : (Vector3?)null;
                CrewDebugLog.Debug(Phase, "Downtime at place crew='" + Crew.Name + "' place=" + place.Key + " posture=" + place.Posture
                    + " for=" + (_placeUntil - Now).ToString("0") + "s");
            }

            /// <summary>Each frame in downtime while holding a place: checks it, and ends the stay when time is up.</summary>
            private void TickPlace()
            {
                if (_place == null || !_atPlace || _downtimeWalking)
                    return;
                if (_remarkDue)
                {
                    _remarkDue = false;
                    if (_downtimeActivity == DowntimeRules.Browse)
                        DowntimeSights.Remark(Crew, _place.Item);
                }
                if (Now >= _placeNextCheck)
                {
                    _placeNextCheck = Now + PlaceCheckSeconds;
                    var boat = Boat;
                    string why = null;
                    bool ok = boat && DowntimeItems.Usable(_place, boat, CrewNavigationCoordinator.Instance, Crew.Id, HasAnimatedBody, out why);
                    if (ok && Vector3.Distance(boat.InverseTransformPoint(_place.Item.Anchor.position), _placeAnchorLocal) > PlaceMovedTolerance)
                    {
                        ok = false;
                        why = "moved";
                    }
                    if (!ok)
                    {
                        CrewDebugLog.Debug(Phase, "Downtime place lost crew='" + Crew.Name + "' place=" + _place.Key + " why=" + why);
                        LeavePlace(DowntimeEnd.PlaceLost);
                        _nextDowntimeAction = Now;
                        return;
                    }
                }
                if (Now >= _placeUntil && _socialPartner == null)
                {
                    LeavePlace(DowntimeEnd.Finished);
                    _nextDowntimeAction = Now;
                }
            }

            // Gives the place up: they stand where they are (the body gets up once the seat calls stop).
            private void LeavePlace(DowntimeEnd why)
            {
                var place = _place;
                if (place == null)
                    return;
                DowntimeItems.Release(place.Key, Crew.Id);
                bool wasAt = _atPlace;
                _place = null;
                _atPlace = false;
                if (_placeFrame)
                    _placeFrame.Leave(Crew.Id);
                _placeFrame = null;
                _placeMoving = null;
                _downtimeLookLocal = null;
                if (wasAt)
                    ChangeDowntimePose(DowntimePose.Standing, _downtimeSeatPose);
                CrewDebugLog.Debug(Phase, "Downtime left place crew='" + Crew.Name + "' place=" + place.Key + " why=" + why);
                if (_modActivity != null && _modPlan != null && _modPlan.Kind == DowntimePlan.PlanKind.Place)
                    EndModActivity(why);
                SetActivity(null, why.ToString().ToLowerInvariant());
            }

            // Joining a crewman at a place: a free place on the same item or group (the next seat on the bench), the
            // nearest to them first.
            private bool TryJoinAtPlace(RuntimeActor partner)
            {
                var boat = Boat;
                var nav = CrewNavigationCoordinator.Instance;
                string group = partner._place.Item.Group;
                Vector3 partnerAt = boat.InverseTransformPoint(partner._place.ApproachWorld(boat));
                float cap = Crew.WanderRadius;
                var free = new List<KeyValuePair<DowntimeItems.LivePlace, float>>();
                foreach (var item in DowntimeItems.Items(boat))
                {
                    if (item.Group != group)
                        continue;
                    foreach (var p in item.Places)
                    {
                        if (p == partner._place || !Allowed(p) || !DowntimeItems.Usable(p, boat, nav, Crew.Id, HasAnimatedBody, out _))
                            continue;
                        Vector3 approach = boat.InverseTransformPoint(p.ApproachWorld(boat));
                        if (DowntimeRules.WithinRadius(cap, Vector3.Distance(approach, _restStandLocalPosition)))
                            free.Add(new KeyValuePair<DowntimeItems.LivePlace, float>(p, Vector3.Distance(approach, partnerAt)));
                    }
                }
                foreach (var option in free.OrderBy(f => f.Value))
                    if (TakePlace(option.Key, 0f))
                        return true;
                return false;
            }

            // ------------------------------------------------------------------ the pose at a place

            // Seated or lying at a place: the hips or head where the place says, every frame. True when it posed them.
            private bool ApplyPlacePose(ICrewBodyAnimator body)
            {
                if (_place == null || !_atPlace || _downtimeWalking || !_place.Item.Anchor)
                    return false;
                var boat = Boat;
                bool moving = _placeMoving != null && _placeMoving.Exists;
                Vector3 face = moving ? _placeMoving.Along : _place.FacingWorld(boat);
                Vector3 seat = moving ? _placeMoving.Point : _place.BodyWorld(boat);
                Vector3 up = moving ? _placeMoving.Up : boat.up;
                switch (_place.Posture)
                {
                    case DowntimePosture.SitRaised:
                    case DowntimePosture.SitEdge:
                    case DowntimePosture.SitAstride:
                        body.SetSeat(seat, face, _downtimeSeatPose, _visualAgent.VisualRoot.transform.position.y);
                        break;
                    case DowntimePosture.SitFloor:
                        body.SetSeat(seat + up * SeatedHipsAboveDeck, face, _downtimeSeatPose, seat.y);
                        break;
                    case DowntimePosture.Lie:
                        body.SetLying(seat + up * LyingHeadAboveDeck, face, up);
                        break;
                }
                return true;
            }

            // Where the head turns in downtime (a place's LookAt, a mod's), and a nod when asked.
            private void ApplyDowntimeLook(ICrewBodyAnimator body)
            {
                var boat = Boat;
                if (_downtimeLookLocal.HasValue && boat && !_downtimeWalking)
                {
                    Vector3 look = boat.TransformPoint(_downtimeLookLocal.Value);
                    body.SetLookTarget(look);
                    body.SetHeadLook(look);
                }
                if (_nodRequested)
                {
                    _nodRequested = false;
                    body.Nod();
                }
            }

            internal string HipsReport()
            {
                var body = _visualAgent?.Body;
                var boat = Boat;
                if (body == null || !boat || _downtimeWalking || !IsDowntimeEligible || _downtimePose != DowntimePose.Sitting)
                    return null;
                var skeleton = new Vector3[CrewLookTargeting.SkeletonPoints];
                if (!body.TryGetSkeleton(skeleton))
                    return null;
                Vector3 expected;
                string where;
                if (_place != null && _atPlace)
                {
                    expected = _place.BodyWorld(boat) + (_place.Posture == DowntimePosture.SitFloor ? boat.up * SeatedHipsAboveDeck : Vector3.zero);
                    where = _place.Key;
                }
                else
                {
                    Transform root = _visualAgent.VisualRoot.transform;
                    expected = root.position + root.up * SeatedHipsAboveDeck;
                    where = "deck";
                }
                Vector3 d = skeleton[CrewLookTargeting.Hips] - expected;
                float dy = Vector3.Dot(d, boat.up);
                return Crew.Name + ": " + where + " " + _downtimeSeatPose + " err=" + F(d.magnitude) + " flat=" + F(Vector3.ProjectOnPlane(d, boat.up).magnitude) + " dy=" + F(dy);
            }

            private static string F(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);

            // ------------------------------------------------------------------ mods' activities

            private DowntimeContext BuildContext(string activityId, bool withPlaces = true)
            {
                var boat = Boat;
                var nav = CrewNavigationCoordinator.Instance;
                var places = new List<DowntimePlaceInfo>();
                var idle = new List<DowntimeCompanion>();
                var ctx = new DowntimeContext(Crew.Id, Crew.RoleId, Crew.WanderRadius, Sun.sun != null ? Sun.sun.globalTime : 12f,
                    activityId, idle, places, DowntimeRandom.NextDouble);
                if (nav != null)
                    foreach (var other in nav._actorsByCrew.Values)
                        if (other != this && other.IsValid && other.IsDowntimeEligible && other._idleClockRunning && other.Companion() is DowntimeCompanion c)
                            idle.Add(c);
                if (withPlaces && boat)
                    foreach (var p in UsablePlaces(activityId, ctx))
                        places.Add(DowntimeItems.Info(p.Key, boat, nav, Crew.Id, HasAnimatedBody, p.Value));
                return ctx;
            }

            private DowntimeCompanion Companion()
            {
                var boat = Boat;
                if (!boat)
                    return null;
                return new DowntimeCompanion(Crew.Id, _downtimeActivity, _place?.Key, _place?.Item.Group,
                    boat.TransformPoint(GetVisualLocalPosition()), boat.TransformDirection(GetVisualLocalRotation() * Vector3.forward),
                    IsAvailableForSocial);
            }

            private bool StartModActivity(Api.DowntimeActivity activity, DowntimeContext ctx)
            {
                DowntimePlan plan;
                try { plan = activity.Plan(ctx); }
                catch (Exception e)
                {
                    WarnActivity(activity, "Plan", e);
                    return false;
                }
                return plan != null && ExecutePlan(activity, plan);
            }

            private bool ExecutePlan(Api.DowntimeActivity activity, DowntimePlan plan)
            {
                var boat = Boat;
                if (!boat)
                    return false;
                EndModActivity(DowntimeEnd.Finished);
                bool started;
                switch (plan.Kind)
                {
                    case DowntimePlan.PlanKind.Place:
                        var place = DowntimeItems.FindPlace(boat, plan.PlaceKey);
                        _modActivity = activity;
                        _modPlan = plan;
                        started = place != null && DowntimeItems.Usable(place, boat, CrewNavigationCoordinator.Instance, Crew.Id, HasAnimatedBody, out _)
                            && TakePlace(place, plan.Seconds);
                        break;
                    case DowntimePlan.PlanKind.Here:
                        LeavePlace(DowntimeEnd.Finished);
                        _modActivity = activity;
                        _modPlan = plan;
                        TakeDeckPosture(PoseFor(plan.Posture), SeatFor(plan.Posture));
                        started = true;
                        break;
                    default:
                        LeavePlace(DowntimeEnd.Finished);
                        _modActivity = activity;
                        _modPlan = plan;
                        started = WalkNear(plan);
                        break;
                }
                if (!started)
                {
                    _modActivity = null;
                    _modPlan = null;
                    return false;
                }
                _modBegun = false;
                _modFinish = false;
                _nextDowntimeAction = Now + WanderWalkTimeout + PoseTransitionSeconds + plan.Seconds + 1f;
                return true;
            }

            private bool WalkNear(DowntimePlan plan)
            {
                var boat = Boat;
                Vector3 local = boat.InverseTransformPoint(plan.Point);
                if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(local, NavMeshSnap, out var world))
                    return false;
                local = _navMeshProvider.WorldToProxyLocal(world);
                Quaternion? facing = null;
                if (plan.FaceToward.HasValue)
                {
                    Vector3 d = boat.InverseTransformPoint(plan.FaceToward.Value) - local;
                    d.y = 0f;
                    if (d.sqrMagnitude > 1e-4f)
                        facing = Quaternion.LookRotation(d, Vector3.up);
                }
                if (LocalHorizontalDistance(local, _logicAgent.CurrentLocalPosition) < RoomTolerance)
                {
                    if (facing.HasValue)
                        _poseSync.SetPoseOverride(_logicAgent.CurrentLocalPosition, facing.Value);
                    TakeDeckPosture(PoseFor(plan.Posture), SeatFor(plan.Posture));
                    return true;
                }
                if (!DowntimeRules.MayWalk(Crew.WanderRadius) || !CanWalkTo(local) || !IsWithinWander(local))
                    return false;
                return WalkTo(local, facing, PoseFor(plan.Posture), SeatFor(plan.Posture));
            }

            /// <summary>Each frame in downtime: begins a mod's activity once they are in place, runs it, and ends it.</summary>
            private void TickModActivity()
            {
                var activity = _modActivity;
                if (activity == null)
                    return;
                if (!_modBegun)
                {
                    bool ready = !_downtimeWalking && !_walkPending
                        && (_modPlan.Kind != DowntimePlan.PlanKind.Place || (_place != null && _atPlace));
                    if (!ready)
                    {
                        // The walk gave up, or the place went before they got there.
                        if (!_downtimeWalking && _modPlan.Kind == DowntimePlan.PlanKind.Place && _place == null)
                            EndModActivity(DowntimeEnd.Failed);
                        return;
                    }
                    _modBegun = true;
                    _modUntil = _modPlan.Kind == DowntimePlan.PlanKind.Place ? _placeUntil : Now + _modPlan.Seconds;
                    _nextDowntimeAction = _modUntil;
                    try { activity.OnBegin(Handle); }
                    catch (Exception e) { WarnActivity(activity, "OnBegin", e); }
                    ChatterSystem.DowntimeBegan(Crew, DowntimeItems.SafeId(activity));
                }
                try { activity.OnFrame(Handle, Time.deltaTime); }
                catch (Exception e)
                {
                    WarnActivity(activity, "OnFrame", e);
                    _modFinish = true;
                }
                if (_modFinish || (_modPlan.Kind != DowntimePlan.PlanKind.Place && Now >= _modUntil))
                {
                    EndModActivity(DowntimeEnd.Finished);
                    _nextDowntimeAction = Now;
                }
            }

            private void EndModActivity(DowntimeEnd why)
            {
                var activity = _modActivity;
                if (activity == null)
                    return;
                var plan = _modPlan;
                bool begun = _modBegun;
                _modActivity = null;
                _modPlan = null;
                _modBegun = false;
                _modFinish = false;
                _downtimeLookLocal = null;
                if (begun)
                {
                    try { activity.OnEnd(Handle, why); }
                    catch (Exception e) { WarnActivity(activity, "OnEnd", e); }
                }
                if (plan != null && plan.Kind == DowntimePlan.PlanKind.Place)
                    LeavePlace(why);
                else if (_downtimePose != DowntimePose.Standing)
                    ChangeDowntimePose(DowntimePose.Standing, _downtimeSeatPose);
                if (_downtimeActivity == DowntimeItems.SafeId(activity))
                    SetActivity(null, why.ToString().ToLowerInvariant());
            }

            private static void WarnActivity(Api.DowntimeActivity activity, string what, Exception e)
            {
                string id = DowntimeItems.SafeId(activity);
                CrewDebugLog.WarnKeyed("Api", "downtime-activity-" + what + ":" + id, "Downtime activity '" + id + "' " + what + " threw " + e.GetType().Name + ": " + e.Message);
            }

            private DowntimeCrewHandle Handle => _handle ?? (_handle = new DowntimeCrewHandle(this));

            private sealed class DowntimeCrewHandle : IDowntimeCrew
            {
                private readonly RuntimeActor _actor;
                internal DowntimeCrewHandle(RuntimeActor actor) { _actor = actor; }
                public string CrewId => _actor.Crew.Id;
                public Transform Figure => _actor._visualAgent?.VisualRoot ? _actor._visualAgent.VisualRoot.transform : null;
                public string PlaceKey => _actor._place?.Key;
                public void LookAt(Vector3? worldPoint)
                {
                    var boat = _actor.Boat;
                    _actor._downtimeLookLocal = worldPoint.HasValue && boat ? boat.InverseTransformPoint(worldPoint.Value) : (Vector3?)null;
                }
                public void Nod() => _actor._nodRequested = true;
                public bool Say(string section, IDictionary<string, string> tokens = null)
                {
                    if (string.IsNullOrEmpty(section)) throw new ArgumentException("give the lines' section", nameof(section));
                    return OperationLines.SayFor(_actor.Crew, section, tokens);
                }
                public void Finish() => _actor._modFinish = true;
            }
        }
    }
}
