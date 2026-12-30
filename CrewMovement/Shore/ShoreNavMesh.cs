using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A NavMesh over the port the boat is moored at, so deckhands walk around buildings on the way to the trader
    /// and to dock cargo instead of straight through them.
    ///
    /// Baked in the background once the boat is moored or anchored within reach of a trader: the island's colliders are collected,
    /// the scenery meshes the builder can't read are rebuilt from raycasts a few per frame
    /// (<see cref="ColliderStandInBuilder"/>), then the NavMesh is built asynchronously. It's held relative to the port,
    /// and moved with it when the floating origin shifts the world; it's dropped once the boat sails well away. Anything asking for a walk before it's ready, or
    /// where it has no path, gets a straight line as before.
    ///
    /// Two more cases for shore leave (docs/ShoreLeave.md): while leave is wanted the baked area also covers
    /// <see cref="LeaveRadius"/> around the boat, and anchored close to land with no trader in reach (an island with
    /// no settlement) the area around the boat is baked anyway ("wild"), held relative to an anchor object in the
    /// shifting world.
    /// </summary>
    internal static class ShoreNavMesh
    {
        private const string Phase = "ShoreNav";
        private const float CheckInterval = 1f;
        private const float HorizontalMargin = 40f;
        // Fits loose cargo in reach on both sides of the boat (CargoLoadService.MaxLoadDistance), the margins and some slack.
        private const float MaxHorizontalSize = 420f;
        private const float BelowMargin = 15f;
        private const float AboveMargin = 60f;
        private const float LeaveAboveMargin = 100f;
        // The boat may move this close to the edge of the baked area before it's baked again around it.
        private const float RebakeEdgeMargin = 20f;
        // The NavMesh is dropped once the boat is this far outside the baked area.
        private const float DiscardDistance = 300f;
        private const float StandInBudgetMilliseconds = 4f;
        // Both ends search as far: a trader behind a counter sits in a gap in the bake, and a walk back from them
        // starts where the haul there ended (a 3 m start radius missed it and sent the crewman flying straight home).
        private const float StartSampleRadius = 5f;
        private const float EndSampleRadius = 5f;
        // TryNearest searches this much further each time it finds nothing.
        private const float SampleRadiusStep = 0.5f;
        // A path that stops this close to where it was meant to go counts; the last stretch is walked straight.
        private const float ReachedDistance = 2.5f;
        // Walks are cut into pieces this long, each set on the ground, so the walk follows the terrain.
        private const float PieceLength = 1.25f;
        private const float GroundSnapRadius = 1f;
        // The sea is at world y = 0 (floating origin shifts only x and z). The terrain carries on under it, so
        // everything below this is marked unwalkable: walks and landings stay out of the water.
        private const float WaterlineY = 0.4f;
        // The NavMesh "Not Walkable" area.
        private const int NotWalkableArea = 1;
        // Looking for a landing: probes this far apart, each searching this far for the NavMesh.
        private const float LandingProbeSpacing = 3f;
        private const float LandingProbeRadius = 6f;
        // Shore leave: the bake covers this far around the boat (the leave's walking limit plus the way ashore).
        internal const float LeaveRadius = Core.ShoreLeaveRules.MaxWalkMetres + 25f;
        // Wild bakes (no trader): only when anchored with ground this close to the boat.
        private const float WildLandRadius = 60f;
        // A wild bake that failed isn't tried again until the boat has moved this far.
        private const float WildRetryDistance = 30f;
        // Boat hulls as the player meets them ("OnlyPlayerCol+Paintable") and the boats' own capsules: never shore.
        private static readonly int HullLayer = LayerMask.NameToLayer("OnlyPlayerCol+Paintable");
        private static readonly int BoatCapsuleLayer = LayerMask.NameToLayer("BoatCapsule");

        private enum State
        {
            None,
            StandIns,
            Building,
            Ready,
            Failed
        }

        private static State _state;
        private static PortDude _dude;
        private static Transform _frame;
        private static Vector3 _anchoredAt;
        private static Bounds _localBounds;
        private static List<NavMeshBuildSource> _sources;
        private static ColliderStandInBuilder _standIns;
        private static NavMeshBuildSettings _settings;
        private static NavMeshData _data;
        private static NavMeshDataInstance _instance;
        private static AsyncOperation _build;
        private static Stopwatch _buildTimer;
        private static float _nextCheckTime;
        private static bool _forceBake;
        private static PortDude _failedDude;
        // Shore leave asks for a bigger area; set once a bake covered it.
        private static bool _leaveWanted;
        private static bool _bakedForLeave;
        // Wild bakes: the anchor object the NavMesh is held relative to (ours), and where a wild bake last failed.
        private static GameObject _wildAnchor;
        private static Vector3 _wildFailedLocal;
        private static bool _wildFailed;
        private static string _label;

        internal static bool IsReady => _state == State.Ready && _instance.valid;
        internal static string StatusLabel => _state == State.Ready && _label != null ? "ready at " + _label : _state.ToString();
        /// <summary>The bake is around a shore with no trader (an island with no settlement).</summary>
        internal static bool IsWild => _state != State.None && _wildAnchor && _frame == _wildAnchor.transform;
        /// <summary>The port the NavMesh is baked around, or null (none, or a wild bake).</summary>
        internal static PortDude Dude => _dude;
        /// <summary>Ready, and baked with the bigger area shore leave asked for.</summary>
        internal static bool CoversLeave => IsReady && _bakedForLeave;

        /// <summary>
        /// Shore leave wants (or no longer wants) the area around the boat baked; the next check bakes again if the
        /// current NavMesh doesn't cover it.
        /// </summary>
        internal static void SetLeaveWanted(bool wanted)
        {
            if (_leaveWanted == wanted)
                return;
            _leaveWanted = wanted;
            if (wanted && _state == State.Ready && !_bakedForLeave)
                _nextCheckTime = 0f;
        }
        // Scavenging (IslandScavengeService): the food the crew are sent for; the bake takes it in, up to a bigger area.
        private const float ScavengeMaxHorizontalSize = 560f;
        private static readonly List<ShipItem> _scavengeTargets = new List<ShipItem>();

        /// <summary>
        /// The food the crew are about to fetch from an island (or null when done): the bake should take it in. The
        /// next check bakes again if the current NavMesh doesn't.
        /// </summary>
        internal static void SetScavengeTargets(IEnumerable<ShipItem> items)
        {
            _scavengeTargets.Clear();
            _bakedForScavenge = false;
            if (items != null)
                _scavengeTargets.AddRange(items.Where(i => i));
            if (_scavengeTargets.Count > 0)
                _nextCheckTime = 0f;
        }

        // The port whose streets citizens walk (Citizens): baked while the player is about, boat held or not.
        private static PortDude _townDude;
        private static bool _bakedForTown;
        private const float TownBakeRadius = 125f;
        // A boat this close to the trader when the town is baked is taken in too, so mooring needn't bake again.
        private const float TownBoatRadius = 160f;

        /// <summary>
        /// The town to have baked (null: none), once its scenery is there. A bake made before then (just after a load)
        /// misses the buildings, so this one replaces it.
        /// </summary>
        internal static void SetTownWanted(PortDude dude)
        {
            if (_townDude == dude)
                return;
            _townDude = dude;
            if (dude)
                _nextCheckTime = 0f;
        }

        /// <summary>Ready, and taking in the streets around <paramref name="dude"/>.</summary>
        internal static bool CoversTown(PortDude dude) => IsReady && _bakedForTown && dude && _dude == dude;

        // Set once a bake has taken in the scavenging targets: food beyond what one bake can cover isn't baked for again.
        private static bool _bakedForScavenge;

        private static bool ScavengeSettled() => _bakedForScavenge || CoversScavenge();

        /// <summary>A bake is under way.</summary>
        internal static bool IsSurveying => _state == State.StandIns || _state == State.Building;

        // The scavenging targets still ashore.
        private static IEnumerable<Vector3> ScavengePoints() =>
            _scavengeTargets.Where(i => i && !i.currentActualBoat && !i.held).Select(i => i.transform.position);

        // Whether the baked area takes in every scavenging target (or there are none).
        private static bool CoversScavenge()
        {
            if (!_frame)
                return false;
            foreach (var p in ScavengePoints())
            {
                Vector3 local = p - _frame.position;
                local.y = _localBounds.center.y;
                if (!_localBounds.Contains(local))
                    return false;
            }
            return true;
        }

        /// <summary>Bumped whenever a bake finishes or is discarded.</summary>
        internal static int Version { get; private set; }
        internal static Transform Frame => _frame;
        internal static Bounds LocalBounds => _localBounds;
        internal static ColliderStandInBuilder StandIns => _standIns;
        internal static List<string> Report { get; } = new List<string>();

        /// <summary>Bakes again around the nearest trader, even if the boat isn't moored.</summary>
        internal static void Rebake()
        {
            Discard();
            _failedDude = null;
            _forceBake = true;
            _nextCheckTime = 0f;
        }

        internal static void Tick()
        {
            FollowPort();

            switch (_state)
            {
                case State.StandIns:
                    if (_standIns.Step(StandInBudgetMilliseconds))
                        StartBuild();
                    break;
                case State.Building:
                    if (_build.isDone)
                        FinishBuild();
                    break;
            }

            if (Time.unscaledTime >= _nextCheckTime)
            {
                _nextCheckTime = Time.unscaledTime + CheckInterval;
                CheckWanted();
            }
        }

        /// <summary>
        /// Points to walk from <paramref name="from"/> to <paramref name="to"/> around obstacles, set on the ground
        /// and raised by <paramref name="lift"/>; the ends are exactly from and to. False when there's no NavMesh or
        /// no way there, and the caller walks straight.
        /// </summary>
        internal static bool TryBuildWalk(Vector3 from, Vector3 to, float lift, out List<Vector3> points)
        {
            return TryBuildWalk(from, to, lift, out points, out _);
        }

        internal static bool TryBuildWalk(Vector3 from, Vector3 to, float lift, out List<Vector3> points, out string detail)
        {
            points = null;
            if (!IsReady)
            {
                detail = "no NavMesh (" + _state + ")";
                return false;
            }

            if (!TryNearest(from, StartSampleRadius, out var startHit))
            {
                detail = "start is off the NavMesh";
                return false;
            }
            if (!TryNearest(to, EndSampleRadius, out var endHit))
            {
                detail = "end is off the NavMesh";
                return false;
            }

            var path = new NavMeshPath();
            NavMesh.CalculatePath(startHit.position, endHit.position, NavMesh.AllAreas, path);
            var corners = path.corners;
            if (path.status == NavMeshPathStatus.PathInvalid || corners.Length == 0)
            {
                detail = "no path";
                return false;
            }

            float gap = Flat(corners[corners.Length - 1] - to).magnitude;
            if (path.status != NavMeshPathStatus.PathComplete && gap > ReachedDistance)
            {
                detail = "path stops " + gap.ToString("0.0") + "m short";
                return false;
            }

            points = new List<Vector3> { from };
            AddPoint(points, corners[0] + Vector3.up * lift);
            for (int i = 1; i < corners.Length; i++)
            {
                Vector3 a = corners[i - 1], b = corners[i];
                int pieces = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(a, b) / PieceLength));
                for (int p = 1; p <= pieces; p++)
                {
                    Vector3 point = Vector3.Lerp(a, b, (float)p / pieces);
                    if (p < pieces && NavMesh.SamplePosition(point, out var ground, GroundSnapRadius, NavMesh.AllAreas))
                        point.y = ground.position.y;
                    AddPoint(points, point + Vector3.up * lift);
                }
            }
            AddPoint(points, to);

            detail = path.status + ", " + corners.Length + " corners, " + points.Count + " points";
            return points.Count >= 2;
        }

        /// <summary>
        /// Where deckhands from a boat anchored at <paramref name="boatWorld"/> can land: the nearest walkable point,
        /// within <paramref name="maxDistance"/>, that has a way to <paramref name="targetWorld"/>.
        /// </summary>
        internal static bool TryFindLanding(Vector3 boatWorld, Vector3 targetWorld, float maxDistance, out Vector3 landing) =>
            TryFindLanding(boatWorld, (Vector3?)targetWorld, maxDistance, out landing);

        /// <summary>
        /// The nearest walkable ground within <paramref name="maxDistance"/> of <paramref name="boatWorld"/>, with no
        /// destination in mind: a landing on an island with no trader, or where stranded crew are put ashore.
        /// </summary>
        internal static bool TryFindGroundNear(Vector3 boatWorld, float maxDistance, out Vector3 ground) =>
            TryFindLanding(boatWorld, null, maxDistance, out ground);

        /// <summary>
        /// Every landing within <paramref name="radius"/> of <paramref name="centreWorld"/> as <see cref="TryFindLanding(Vector3, Vector3, float, out Vector3)"/>
        /// finds them (walkable just above the water, with a way to <paramref name="targetWorld"/>), probed only where
        /// <paramref name="probeHere"/> says: for a trading anchorage (docs/flotilla/trading-anchorage.md). Empty when the
        /// NavMesh isn't ready.
        /// </summary>
        internal static List<Vector3> LandingsNear(Vector3 centreWorld, float radius, Vector3 targetWorld, System.Func<Vector3, bool> probeHere)
        {
            var found = new List<Vector3>();
            if (!IsReady || !TryNearest(targetWorld, EndSampleRadius, out var targetHit))
                return found;
            var path = new NavMeshPath();
            var tried = new HashSet<long>();
            for (float dz = -radius; dz <= radius; dz += LandingProbeRadius)
                for (float dx = -radius; dx <= radius; dx += LandingProbeRadius)
                {
                    if (dx * dx + dz * dz > radius * radius)
                        continue;
                    var probe = new Vector3(centreWorld.x + dx, WaterlineY + 1f, centreWorld.z + dz);
                    if (!probeHere(probe) || !NavMesh.SamplePosition(probe, out var hit, LandingProbeRadius, NavMesh.AllAreas))
                        continue;
                    // Probes 6 m apart find the same spot over and over: its path is worked out once.
                    long key = ((long)Mathf.RoundToInt(hit.position.x / 2f) << 32) ^ (uint)Mathf.RoundToInt(hit.position.z / 2f);
                    if (!tried.Add(key))
                        continue;
                    if (Reaches(hit.position, targetHit.position, targetWorld, path))
                        found.Add(hit.position);
                }
            return found;
        }

        private static bool TryFindLanding(Vector3 boatWorld, Vector3? target, float maxDistance, out Vector3 landing)
        {
            landing = Vector3.zero;
            NavMeshHit targetHit = default;
            if (!IsReady || (target.HasValue && !TryNearest(target.Value, EndSampleRadius, out targetHit)))
                return false;
            Vector3 targetWorld = target ?? boatWorld;

            // Probe just above the water: at the boat, then out towards the trader, then all around the boat.
            var probes = new List<Vector3> { boatWorld };
            Vector3 toTarget = Flat(targetWorld - boatWorld);
            Vector3 towards = toTarget.sqrMagnitude > 0.01f ? toTarget.normalized : Vector3.forward;
            for (float d = LandingProbeSpacing; d <= maxDistance; d += LandingProbeSpacing)
                probes.Add(boatWorld + towards * d);
            // Rings no further apart than a probe reaches, so the nearest ground isn't skipped for one further out; and probes
            // close enough round a ring that no landing lies between two of them (Gold Rock from 37 m off, 2026-12-28).
            for (float ring = LandingProbeRadius; ring <= maxDistance; ring += LandingProbeRadius)
            {
                int around = Mathf.Max(12, Mathf.CeilToInt(2f * Mathf.PI * ring / (1.3f * LandingProbeRadius)));
                for (int i = 0; i < around; i++)
                    probes.Add(boatWorld + Quaternion.Euler(0f, i * 360f / around, 0f) * Vector3.forward * ring);
            }

            float best = float.MaxValue;
            var path = new NavMeshPath();
            foreach (var probe in probes)
            {
                var p = new Vector3(probe.x, WaterlineY + 1f, probe.z);
                if (!NavMesh.SamplePosition(p, out var hit, LandingProbeRadius, NavMesh.AllAreas))
                    continue;

                float distance = Flat(hit.position - boatWorld).magnitude;
                if (distance > maxDistance || distance >= best)
                    continue;

                if (target.HasValue && !Reaches(hit.position, targetHit.position, targetWorld, path))
                    continue;

                best = distance;
                landing = hit.position;
            }
            return best < float.MaxValue;
        }

        // A complete path, or one that stops as close to the target as a walk may (TryBuildWalk): at Sanctuary the trader stands on
        // a patch of NavMesh cut off from the town, 1.9 m from where every path ends (2026-12-28). Height counts here, so a path
        // ending on the floor below doesn't pass.
        private static bool Reaches(Vector3 from, Vector3 targetOnMesh, Vector3 target, NavMeshPath path)
        {
            if (!NavMesh.CalculatePath(from, targetOnMesh, NavMesh.AllAreas, path))
                return false;
            if (path.status == NavMeshPathStatus.PathComplete)
                return true;
            var corners = path.corners;
            return corners.Length > 0 && Vector3.Distance(corners[corners.Length - 1], target) <= ReachedDistance;
        }

        // The nearest point on the NavMesh, searching outwards. One wide NavMesh.SamplePosition doesn't always return the
        // nearest: at Gold Rock City, 5 m around the trader (indoors) found the roof 2.6 m up, not the floor underfoot,
        // and the roof has no way down.
        private static bool TryNearest(Vector3 point, float maxRadius, out NavMeshHit hit)
        {
            for (float radius = Mathf.Min(SampleRadiusStep, maxRadius); ; radius = Mathf.Min(radius + SampleRadiusStep, maxRadius))
            {
                if (NavMesh.SamplePosition(point, out hit, radius, NavMesh.AllAreas))
                    return true;
                if (radius >= maxRadius)
                    return false;
            }
        }

        /// <summary>The nearest point on the NavMesh within <paramref name="radius"/> of <paramref name="point"/>.</summary>
        internal static bool TrySnap(Vector3 point, float radius, out Vector3 snapped)
        {
            snapped = point;
            if (!IsReady || !TryNearest(point, radius, out var hit))
                return false;
            snapped = hit.position;
            return true;
        }

        /// <summary>The walking distance along the NavMesh from <paramref name="from"/> to <paramref name="to"/>; false with no complete path.</summary>
        internal static bool TryPathLength(Vector3 from, Vector3 to, out float length)
        {
            length = 0f;
            if (!IsReady
                || !TryNearest(from, StartSampleRadius, out var a)
                || !TryNearest(to, EndSampleRadius, out var b))
                return false;
            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
                return false;
            var corners = path.corners;
            for (int i = 1; i < corners.Length; i++)
                length += Vector3.Distance(corners[i - 1], corners[i]);
            return true;
        }

        /// <summary>
        /// A walkable point as near <paramref name="target"/> as can be reached from <paramref name="origin"/> within
        /// <paramref name="maxPath"/> m of walking: the NavMesh right there, else points around it further and
        /// further out (a shop inside a building that isn't on the NavMesh: its door). Roofs and the tops of stand-in
        /// boxes have no path, so they never count.
        /// </summary>
        internal static bool TryFindReachableNear(Vector3 target, Vector3 origin, float maxPath, float maxRadius, out Vector3 point, out float pathLength)
        {
            point = Vector3.zero;
            pathLength = 0f;
            if (!IsReady)
                return false;
            for (float radius = 1f; radius <= maxRadius; radius *= 2f)
            {
                int around = radius <= 1f ? 1 : 8;
                for (int i = 0; i < around; i++)
                {
                    Vector3 probe = around == 1 ? target : target + Quaternion.Euler(0f, i * 360f / around, 0f) * Vector3.forward * radius;
                    if (!NavMesh.SamplePosition(probe, out var hit, Mathf.Max(1.5f, radius * 0.5f), NavMesh.AllAreas))
                        continue;
                    if (!TryPathLength(origin, hit.position, out float length) || length > maxPath)
                        continue;
                    point = hit.position;
                    pathLength = length;
                    return true;
                }
            }
            return false;
        }

        /// <summary>A walkable point at random within <paramref name="radius"/> of <paramref name="centre"/> (straight line), or false.</summary>
        internal static bool TrySampleRandom(Vector3 centre, float radius, System.Random random, out Vector3 point)
        {
            point = Vector3.zero;
            if (!IsReady)
                return false;
            double angle = random.NextDouble() * Mathf.PI * 2f;
            float distance = radius * Mathf.Sqrt((float)random.NextDouble());
            var probe = centre + new Vector3(Mathf.Cos((float)angle), 0f, Mathf.Sin((float)angle)) * distance;
            // Search from high up so hilltops are found too; SamplePosition takes the nearest point to the probe.
            probe.y = centre.y + (float)random.NextDouble() * 40f;
            if (!NavMesh.SamplePosition(probe, out var hit, 20f, NavMesh.AllAreas))
                return false;
            point = hit.position;
            return true;
        }

        /// <summary>
        /// A walkable point at random about <paramref name="centre"/> and roughly level with it, so the streets rather
        /// than the roofs and hilltops <see cref="TrySampleRandom"/> also finds; not necessarily reachable.
        /// </summary>
        internal static bool TrySampleNear(Vector3 centre, float radius, System.Random random, out Vector3 point)
        {
            point = Vector3.zero;
            if (!IsReady)
                return false;
            float angle = (float)random.NextDouble() * Mathf.PI * 2f;
            float distance = radius * Mathf.Sqrt((float)random.NextDouble());
            if (!NavMesh.SamplePosition(centre + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance, out var hit, 6f, NavMesh.AllAreas))
                return false;
            point = hit.position;
            return true;
        }

        /// <summary>The nearest edge of the walkable ground, where a wall, a step or a drop begins.</summary>
        internal static bool TryFindEdge(Vector3 near, out Vector3 edge)
        {
            edge = near;
            if (!IsReady || !NavMesh.FindClosestEdge(near, out var hit, NavMesh.AllAreas))
                return false;
            edge = hit.position;
            return true;
        }

        private static void AddPoint(List<Vector3> points, Vector3 point)
        {
            if ((points[points.Count - 1] - point).sqrMagnitude > 0.0025f)
                points.Add(point);
        }

        // ---------------------------------------------------------------- when to bake

        private static void CheckWanted()
        {
            if (_state == State.StandIns || _state == State.Building)
                return;

            // Sailed away: drop it. Past about a kilometre the game starts sinking the island with distance, so
            // keeping it would mean moving the NavMesh after the port every frame for a shore nobody can reach.
            // Not while moored or anchored, or a boat held far out would bake and discard over and over.
            if (_state == State.Ready && !ShoreRoute.IsBoatHeld() && BoatFarOutside() && !CoversTown(_townDude))
            {
                CrewDebugLog.Debug(Phase, "Boat left the port; discarding the shore NavMesh.");
                Discard();
            }

            if (_townDude && !_forceBake && (!ShoreRoute.IsBoatHeld() || IsShipElsewhere()))
            {
                // Nobody aboard needs it, but the player is in town.
                if (_townDude != _failedDude && !CoversTown(_townDude))
                    BeginBake(_townDude);
                return;
            }

            if (!ShoreRoute.IsBoatHeld() && !_forceBake)
                return; // Keep what's baked: moored or anchored again at the same port, it's still good.

            if (!SupercargoTradeService.TryFindNearestPortDude(out var dude))
            {
                CheckWantedWild();
                return;
            }

            if (!_forceBake && dude == _failedDude)
                return;

            if (_state == State.Ready && dude == _dude && BoatWellInside() && (!_leaveWanted || _bakedForLeave) && ScavengeSettled()
                && (_townDude != dude || _bakedForTown))
                return;

            _forceBake = false;
            BeginBake(dude);
        }

        // The ship lies at some other port than the town the player is in (they came in another boat), and her crew have
        // nothing to do ashore.
        private static bool IsShipElsewhere() =>
            !_leaveWanted && !IsShipAt(_townDude) && !ScavengePoints().Any();

        private static bool IsShipAt(PortDude dude) => SupercargoTradeService.TryFindNearestPortDude(out var nearest) && nearest == dude;

        // Anchored off land with no trader in reach: bake around the boat so the crew can go ashore on leave.
        private static void CheckWantedWild()
        {
            if (!_forceBake && !MooringLocator.IsCurrentBoatAnchoredFast())
                return;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat)
                return;

            if (_state == State.Ready && IsWild && BoatWellInside() && (!_leaveWanted || _bakedForLeave) && ScavengeSettled())
                return;

            Transform shifting = Refs.shiftingWorld;
            Vector3 boatLocal = shifting ? shifting.InverseTransformPoint(boat.position) : boat.position;
            if (!_forceBake && _wildFailed && Flat(boatLocal - _wildFailedLocal).magnitude < WildRetryDistance)
                return;

            if (!_forceBake && !ShoreProximity.IsNearLand(boat.position, WildLandRadius, out _))
                return;

            _forceBake = false;
            BeginBake(null);
        }

        private static bool BoatWellInside()
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat || !_frame)
                return false;

            var inner = _localBounds;
            inner.Expand(new Vector3(-2f * RebakeEdgeMargin, 0f, -2f * RebakeEdgeMargin));
            Vector3 local = boat.position - _frame.position;
            local.y = inner.center.y;
            return inner.Contains(local);
        }

        private static bool BoatFarOutside()
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat || !_frame)
                return false;

            var outer = _localBounds;
            outer.Expand(new Vector3(2f * DiscardDistance, 0f, 2f * DiscardDistance));
            Vector3 local = boat.position - _frame.position;
            local.y = outer.center.y;
            return !outer.Contains(local);
        }

        // The NavMesh doesn't move with the world, so follow the port when the floating origin shifts it.
        private static void FollowPort()
        {
            if (_state == State.None)
                return;

            if (!_frame)
            {
                CrewDebugLog.Debug(Phase, "Port unloaded; discarding the shore NavMesh.");
                Discard();
                return;
            }

            if (!_instance.valid || (_frame.position - _anchoredAt).sqrMagnitude < 0.0001f)
                return;

            _anchoredAt = _frame.position;
            _instance.Remove();
            _instance = NavMesh.AddNavMeshData(_data, _anchoredAt, Quaternion.identity);
            CrewDebugLog.Debug(Phase, "World shifted; moved the shore NavMesh with the port, valid=" + _instance.valid);
        }

        // ---------------------------------------------------------------- baking

        private static void BeginBake(PortDude dude)
        {
            Discard();
            Report.Clear();

            var context = CrewBoatContextResolver.Resolve();
            if (context == null && (!dude || dude != _townDude))
                return;

            _dude = dude;
            _bakedForTown = dude && dude == _townDude;
            _bakedForLeave = _leaveWanted && context != null;
            _bakedForScavenge = ScavengePoints().Any();
            if (dude)
            {
                // Only the port's position is used: shifts only translate the world, and terrain sources can't be rotated.
                _frame = dude.GetPort() ? dude.GetPort().transform : dude.transform;
                _label = dude.GetPort() ? dude.GetPort().GetPortName() : dude.name;
            }
            else
            {
                // No port to hold it by: an object of our own in the shifting world, which the floating origin moves.
                if (!_wildAnchor)
                    _wildAnchor = new GameObject("VC_ShoreNavAnchor");
                _wildAnchor.transform.SetParent(Refs.shiftingWorld, true);
                _wildAnchor.transform.position = context.WorldBoat.position;
                _wildAnchor.transform.rotation = Quaternion.identity;
                _frame = _wildAnchor.transform;
                _label = "the shore near the boat";
            }

            var worldBounds = BuildWorldBounds(dude, context);
            _localBounds = new Bounds(worldBounds.center - _frame.position, worldBounds.size);

            var collectTimer = Stopwatch.StartNew();
            var collected = new List<NavMeshBuildSource>();
            NavMeshBuilder.CollectSources(worldBounds, ~0, NavMeshCollectGeometry.PhysicsColliders, 0,
                new List<NavMeshBuildMarkup>(), collected);
            _sources = FilterSources(collected, context, out var unreadable);
            collectTimer.Stop();

            Matrix4x4 toFrame = Matrix4x4.Translate(-_frame.position);
            for (int i = 0; i < _sources.Count; i++)
            {
                var source = _sources[i];
                source.transform = toFrame * source.transform;
                _sources[i] = source;
            }
            AddWaterlineModifier(worldBounds);

            AddReport("Baking " + worldBounds.size.x.ToString("0") + "x" + worldBounds.size.z.ToString("0") + "m around "
                + _label + (_bakedForLeave ? " (shore leave)" : "") + (_bakedForTown ? " (town)" : "") + ": " + _sources.Count + " of " + collected.Count + " colliders used, "
                + unreadable.Count + " to stand in for, collected in " + collectTimer.ElapsedMilliseconds + " ms.");

            _standIns = new ColliderStandInBuilder(unreadable, _frame, _localBounds);
            _state = State.StandIns;
        }

        private static void StartBuild()
        {
            if (!_frame)
            {
                Discard();
                return;
            }

            _sources.AddRange(_standIns.Sources);
            AddReport(_standIns.ColliderCount + " scenery colliders stood in for by " + _standIns.Sources.Count + " boxes ("
                + _standIns.Cells + " columns, " + _standIns.Rays + " rays, " + _standIns.ElapsedMilliseconds + " ms spread over frames).");

            _settings = NavMesh.GetSettingsByID(0);
            _settings.agentRadius = 0.3f;
            _settings.agentHeight = 1.8f;
            _settings.agentClimb = 0.5f;
            _settings.agentSlope = 45f;
            _settings.minRegionArea = 2f;
            _settings.overrideVoxelSize = true;
            _settings.voxelSize = 0.1f;
            _settings.overrideTileSize = true;
            _settings.tileSize = 256;

            AddReport("Building the NavMesh from " + _sources.Count + " sources in the background.");
            _data = new NavMeshData(_settings.agentTypeID);
            _buildTimer = Stopwatch.StartNew();
            _build = NavMeshBuilder.UpdateNavMeshDataAsync(_data, _settings, _sources, _localBounds);
            _state = State.Building;
        }

        private static void FinishBuild()
        {
            _buildTimer.Stop();
            _build = null;
            if (!_frame)
            {
                Discard();
                return;
            }

            _anchoredAt = _frame.position;
            _instance = NavMesh.AddNavMeshData(_data, _anchoredAt, Quaternion.identity);
            if (!_instance.valid)
            {
                AddReport("The NavMesh couldn't be added; walking straight at " + _label + ".");
                MarkFailed();
                _state = State.Failed;
                return;
            }

            _state = State.Ready;
            _failedDude = null;
            _wildFailed = false;
            Version++;
            AddReport("NavMesh built in " + _buildTimer.ElapsedMilliseconds + " ms (in the background).");
        }

        // Don't try the same shore again until something changes: the same port, or a wild bake from about here.
        private static void MarkFailed()
        {
            if (_dude)
            {
                _failedDude = _dude;
                return;
            }
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            Transform shifting = Refs.shiftingWorld;
            _wildFailed = true;
            _wildFailedLocal = boat ? (shifting ? shifting.InverseTransformPoint(boat.position) : boat.position) : Vector3.zero;
        }

        private static void Discard()
        {
            if (_instance.valid)
                _instance.Remove();
            _instance = new NavMeshDataInstance();
            FreeData();
            _sources = null;
            _standIns = null;
            _dude = null;
            _frame = null;
            _label = null;
            _bakedForLeave = false;
            _bakedForTown = false;
            if (_state != State.None)
                Version++;
            _state = State.None;
        }

        // A NavMeshData lives until it's destroyed, dropped or not: about 7 MB for a shore leave bake.
        private static void FreeData()
        {
            var data = _data;
            var build = _build;
            _data = null;
            _build = null;
            if (!data)
                return;
            if (build == null || build.isDone)
            {
                Object.Destroy(data);
                return;
            }
            // Still being written to in the background: freed once that has ended.
            CrewDebugLog.Info(Phase, "NavMesh build dropped before it finished.");
            build.completed += _ =>
            {
                if (data)
                    Object.Destroy(data);
            };
        }

        // Everything in the baked area below the waterline is unwalkable.
        private static void AddWaterlineModifier(Bounds worldBounds)
        {
            float bottom = worldBounds.min.y - 1f;
            if (WaterlineY <= bottom)
                return;

            var center = new Vector3(worldBounds.center.x, (bottom + WaterlineY) * 0.5f, worldBounds.center.z);
            _sources.Add(new NavMeshBuildSource
            {
                shape = NavMeshBuildSourceShape.ModifierBox,
                size = new Vector3(worldBounds.size.x + 2f, WaterlineY - bottom, worldBounds.size.z + 2f),
                transform = Matrix4x4.Translate(center - _frame.position),
                area = NotWalkableArea
            });
        }

        private static Bounds BuildWorldBounds(PortDude dude, CrewBoatContext context)
        {
            bool held = ShoreRoute.IsBoatHeld() && (!_bakedForTown || IsShipAt(dude));
            Vector3 boat = context != null ? context.WorldBoat.position : dude.transform.position;
            // In town with the boat out of the way: only the town counts.
            if (_bakedForTown && !held && Vector3.Distance(boat, dude.transform.position) > TownBoatRadius)
                boat = dude.transform.position;
            var bounds = new Bounds(dude ? dude.transform.position : boat, Vector3.zero);
            bounds.Encapsulate(boat);
            if (_bakedForTown)
            {
                foreach (var shop in Object.FindObjectsOfType<ShopArea>())
                    if (shop && Flat(shop.transform.position - dude.transform.position).magnitude <= TownBakeRadius)
                        bounds.Encapsulate(shop.transform.position);
            }
            if ((held || _forceBake || !_bakedForTown) && MooringLocator.TryFindActiveRoute(boat, out var route))
                bounds.Encapsulate(route.DockWorld);

            var market = dude ? dude.GetPort()?.GetComponent<IslandMarket>() : null;
            var warehouse = market ? market.GetWarehouseArea() : null;
            if (warehouse)
            {
                var col = warehouse.GetComponent<Collider>();
                bounds.Encapsulate(col ? col.bounds.center : warehouse.transform.position);
            }

            // The player's loose cargo the deckhands could be sent to load (it's offered out to MaxLoadDistance).
            // Bought goods usually sit by the trader or warehouse, but cargo set down elsewhere would otherwise be
            // walked to in a straight line.
            if (dude)
            {
                foreach (var item in Object.FindObjectsOfType<ShipItem>())
                {
                    if (!item.sold || item.held || item.nailed || item.currentActualBoat)
                        continue;
                    Vector3 p = item.transform.position;
                    if (Vector3.Distance(boat, p) <= CargoLoadService.MaxLoadDistance)
                        bounds.Encapsulate(p);
                }
            }

            // Shore leave (and every wild bake, which is only for it): the crew's walking limit around the boat.
            // The margin below is added on top, so leave it out of this part.
            if (_bakedForLeave || !dude)
            {
                float r = LeaveRadius - HorizontalMargin;
                bounds.Encapsulate(boat + new Vector3(r, 0f, r));
                bounds.Encapsulate(boat - new Vector3(r, 0f, r));
            }

            // Scavenging: the food the crew are sent for, which may lie across the island.
            bool scavenging = false;
            foreach (var p in ScavengePoints())
            {
                bounds.Encapsulate(p);
                scavenging = true;
            }

            Vector3 size = bounds.size;
            float maxSize = scavenging ? ScavengeMaxHorizontalSize : MaxHorizontalSize;
            size.x = Mathf.Min(size.x + HorizontalMargin * 2f, maxSize);
            size.z = Mathf.Min(size.z + HorizontalMargin * 2f, maxSize);
            float bottom = bounds.min.y - BelowMargin;
            // Leave: crew may climb to a view, so take in higher ground.
            float top = bounds.max.y + (_bakedForLeave || !dude ? LeaveAboveMargin : AboveMargin);
            size.y = top - bottom;
            return new Bounds(new Vector3(bounds.center.x, (top + bottom) * 0.5f, bounds.center.z), size);
        }

        private static List<NavMeshBuildSource> FilterSources(List<NavMeshBuildSource> sources, CrewBoatContext context, out List<MeshCollider> unreadable)
        {
            var kept = new List<NavMeshBuildSource>();
            var skipped = new Dictionary<string, int>();
            unreadable = new List<MeshCollider>();

            foreach (var source in sources)
            {
                string skip = GetSkipReason(source, context);
                if (skip != null)
                {
                    skipped.TryGetValue(skip, out int count);
                    skipped[skip] = count + 1;
                    continue;
                }

                // The builder would skip it with a warning; the stand-in builder covers it instead.
                if (source.component is MeshCollider meshCollider && meshCollider.sharedMesh && !meshCollider.sharedMesh.isReadable)
                {
                    unreadable.Add(meshCollider);
                    continue;
                }

                kept.Add(source);
            }

            CrewDebugLog.Debug(Phase, "Skipped colliders: " + (skipped.Count == 0
                ? "none"
                : string.Join(", ", skipped.OrderByDescending(p => p.Value).Select(p => p.Key + "=" + p.Value).ToArray())));
            return kept;
        }

        private static string GetSkipReason(NavMeshBuildSource source, CrewBoatContext context)
        {
            var collider = source.component as Collider;
            if (!collider)
                return null; // Terrain sources reference the Terrain; keep anything that isn't a plain collider.

            if (collider.isTrigger)
                return "trigger";
            if (collider is CharacterController)
                return "character";
            if (collider.GetComponent<RecruitPointer>())
                return "recruit";
            var t = collider.transform;
            if (context != null && (t.IsChildOf(context.TopBoat) || t.IsChildOf(context.WorldBoat)))
                return "own boat";
            if (collider.GetComponentInParent<ShipItem>() || collider.GetComponentInParent<ItemRigidbody>())
                return "item";
            if (collider.attachedRigidbody && !collider.attachedRigidbody.isKinematic)
                return "dynamic body";
            if (collider.GetComponentInParent<BoatRefs>())
                return "other boat";
            if (collider.CompareTag("OceanBottom"))
                return "ocean bottom";
            // A boat's hull, as the player and the boat capsules collide with it: kept apart from the boat (its own
            // root, "hull player collider"), so the checks above miss it. Walked on, the crew would "go ashore" on deck.
            int layer = collider.gameObject.layer;
            if (layer == HullLayer || layer == BoatCapsuleLayer)
                return "boat hull";
            return null;
        }

        private static void AddReport(string message)
        {
            Report.Add(message);
            // Info, so a player's Player.log shows whether a bake that was started ever ended.
            CrewDebugLog.Info(Phase, message);
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }
    }
}
