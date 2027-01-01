using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew
{
    internal sealed partial class CrewNavigationCoordinator
    {
        private const string Phase = "RuntimeNav";
        private static readonly CrewNavigationCoordinator _instance = new CrewNavigationCoordinator();

        internal static CrewNavigationCoordinator Instance => _instance;

        private CrewBoatContext _context;
        private ProxyBoat _proxyBoat;
        private ProxyNavMeshNavigationProvider _navMeshProvider;
        // A bake that failed is tried again after this long, not every frame (architecture step 12, pulled forward).
        private const float BakeRetrySeconds = 5f;
        private float _nextBakeAttemptRealtime;
        private List<CrewStation> _stations = new List<CrewStation>();
        private readonly Dictionary<Crewman, RuntimeActor> _actorsByCrew = new Dictionary<Crewman, RuntimeActor>();
        private readonly Dictionary<object, RuntimeActor> _actorsByOwner = new Dictionary<object, RuntimeActor>();
        private readonly List<GameObject> _diagnosticMarkers = new List<GameObject>();
        private readonly System.Random _random = new System.Random();

        private float _lastBellRealTime      = float.MinValue;
        private float _lastBellSound         = float.MinValue;
        private float _lastLookoutStopReal   = float.MinValue;
        private const float ShiftChangeWindow = 5f;
        private const float CrowsNestVerticalThreshold = 3f;
        // How far the deck spot at the foot of the rigging may be from where the rigging meets the rail.
        private const float MaxRiggingFootDistance = 3f;

        private CrewNavigationCoordinator()
        {
        }

        private bool TryRingLookoutBell()
        {
            if (UnityEngine.Time.realtimeSinceStartup - _lastBellRealTime < 60f) return false;
            RingLookoutBell();
            return true;
        }

        internal void ForceRingLookoutBell()
        {
            _lastBellRealTime = float.MinValue;
            RingLookoutBell();
        }

        internal void ResetLookoutBellCooldown()
        {
            _lastBellRealTime = float.MinValue;
        }

        internal IReadOnlyList<CrewStation> GetWorkstations()
        {
            EnsureRuntimeReady();
            return _stations.AsReadOnly();
        }

        /// <summary>
        /// What the vessel blueprint reads: the active boat, its proxy and NavMesh, and the work spots. Tries to
        /// get them ready first; any of them can be null when that failed (which is often what a report is about).
        /// </summary>
        internal void GetBlueprintInputs(bool prepare, out CrewBoatContext context, out ProxyBoat proxy,
            out ProxyNavMeshNavigationProvider navMesh, out IReadOnlyList<CrewStation> stations)
        {
            if (prepare)
                EnsureRuntimeReady();
            var active = CrewBoatContextResolver.Resolve();
            // Without preparing, what the runtime holds may be another boat's: then only the active boat itself.
            if (!prepare && (active == null || _context == null || _context.TopBoat != active.TopBoat || _context.WalkCol != active.WalkCol))
            {
                context = active;
                proxy = null;
                navMesh = null;
                stations = null;
                return;
            }
            context = _context ?? active;
            proxy = _proxyBoat != null && _proxyBoat.IsValid ? _proxyBoat : null;
            navMesh = _navMeshProvider != null && _navMeshProvider.IsBaked ? _navMeshProvider : null;
            stations = _stations?.AsReadOnly();
        }

        /// <summary>True when the runtime has baked the active boat's NavMesh and scanned its work spots.</summary>
        internal bool IsReadyFor(Transform topBoat) =>
            topBoat && _context != null && _context.TopBoat == topBoat
            && _navMeshProvider != null && _navMeshProvider.IsBaked && _stations != null && _stations.Count > 0;

        /// <summary>
        /// A station on the active boat by its stable key (a mod's, or a built-in "helm|path"): boat-local stand point
        /// and facing for team slot <paramref name="slot"/>. <paramref name="gone"/>: the list is built and the
        /// station isn't in it, or its anchor was destroyed. False with gone false: not ready yet, try later.
        /// </summary>
        internal bool TryResolveKeyedStation(string key, int slot, out Vector3 standLocal, out Quaternion rotationLocal, out Transform anchor, out bool gone)
        {
            standLocal = Vector3.zero;
            rotationLocal = Quaternion.identity;
            anchor = null;
            gone = false;
            if (string.IsNullOrEmpty(key) || !EnsureRuntimeReady())
                return false;
            CrewStation station = null;
            foreach (var s in _stations)
                if (s.StableKey == key) { station = s; break; }
            if (station == null || (station.HadAnchor && !station.Anchor))
            {
                gone = true;
                return false;
            }
            anchor = station.Anchor ? station.Anchor : station.Control ? station.Control.transform : null;
            return Api.ModStations.Resolve(station, slot, _context, _navMeshProvider, out standLocal, out rotationLocal);
        }

        /// <summary>
        /// A keyed station's team places: names and optional flags (null names: numbered stand offsets, one per entry).
        /// False when the station isn't in the list (yet).
        /// </summary>
        internal bool TryGetKeyedStationPlaces(string key, out string[] names, out bool[] optional, out int count)
        {
            names = null;
            optional = null;
            count = 1;
            if (string.IsNullOrEmpty(key) || !EnsureRuntimeReady())
                return false;
            foreach (var s in _stations)
            {
                if (s.StableKey != key)
                    continue;
                names = s.PlaceNames;
                optional = s.PlaceOptional;
                count = s.StandOffsets != null && s.StandOffsets.Length > 0 ? s.StandOffsets.Length : 1;
                return true;
            }
            return false;
        }

        /// <summary>The crew's boat as the deck queries use it (boat-local = NavMesh-local); null when not ready.</summary>
        internal Transform DeckBoat => EnsureRuntimeReady() && _context != null ? _context.WorldBoat : null;

        /// <summary>The same boat's walk collider, in whose space its solid parts and the items aboard have their physics.</summary>
        internal Transform DeckWalkCol => EnsureRuntimeReady() && _context != null ? _context.WalkCol : null;

        internal bool TryDeckRouteLocal(Vector3 fromLocal, Vector3 toLocal, List<Vector3> cornersLocal, out bool complete)
        {
            complete = false;
            return EnsureRuntimeReady() && _navMeshProvider.TryCalculatePathLocal(fromLocal, toLocal, 2f, cornersLocal, out complete);
        }

        /// <summary>Boat-local places crew stand or rest at now (their walking agents and rest spots).</summary>
        internal void CollectCrewSpotsLocal(List<Vector3> into)
        {
            foreach (var actor in _actorsByCrew.Values)
                if (actor.IsValid)
                    into.Add(actor.CurrentLocalPosition);
            var mgr = VirtualCrewManager.Instance;
            if (mgr != null)
                foreach (var c in mgr.Crew)
                    if (mgr.TryGetCrewRestLocation(c, out var spot, out _))
                        into.Add(spot);
        }

        internal void RebuildWorkstations()
        {
            _stations = new List<CrewStation>();
            EnsureRuntimeReady();
        }

        internal void RefreshActorsForCurrentVessel()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!mgr.HasAnyRestLocationOnCurrentVessel())
            {
                foreach (var actor in _actorsByCrew.Values.ToList())
                    actor.Destroy();

                _actorsByCrew.Clear();
                _actorsByOwner.Clear();
                return;
            }

            EnsureRestActors();
        }

        internal void ApplyCustomWorkstationLocation(CrewStation station, Vector3 localPosition, Quaternion localRotation)
        {
            if (station == null || string.IsNullOrEmpty(station.StableKey))
                return;

            if (EnsureRuntimeReady() && _navMeshProvider.TryGetWorldOnNavMeshQuiet(localPosition, 1.5f, out var navWorld))
                localPosition = _navMeshProvider.WorldToProxyLocal(navWorld);
            else
                CrewDebugLog.Warn(Phase, "Custom workstation location could not be sampled onto the NavMesh key='" + station.StableKey + "'.");

            VirtualCrewManager.Instance.SetCustomWorkstationLocation(station.StableKey, localPosition, localRotation);
            foreach (var cached in _stations.Where(s => s.StableKey == station.StableKey))
                ApplyCustomWorkstationLocation(cached, localPosition, localRotation, true);
        }

        internal void ClearCustomWorkstationLocation(CrewStation station)
        {
            if (station == null || string.IsNullOrEmpty(station.StableKey))
                return;

            VirtualCrewManager.Instance.ClearCustomWorkstationLocation(station.StableKey);
            RebuildWorkstations();
        }

        internal bool SetLookoutStationAtPlayer()
        {
            if (!EnsureRuntimeReady() || Refs.observerMirror == null)
                return false;

            Transform player = Refs.observerMirror.transform;
            Vector3 localPosition = _context.WorldBoat.InverseTransformPoint(player.position);
            Vector3 localForward = _context.WorldBoat.InverseTransformDirection(player.forward);
            localForward.y = 0f;
            if (localForward.sqrMagnitude < 0.001f)
                localForward = Vector3.forward;

            Quaternion localRotation = Quaternion.LookRotation(localForward.normalized, Vector3.up);
            if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(localPosition, GetNavMeshSearchDistance(), out var approachWorld))
            {
                CrewDebugLog.Warn(Phase, "Could not project lookout station to navmesh.");
                return false;
            }

            Vector3 approachLocal = _navMeshProvider.WorldToProxyLocal(approachWorld);
            bool isCrowsNest = localPosition.y - approachLocal.y >= CrowsNestVerticalThreshold;
            // The nest floor is on the navmesh too, so the nearest navmesh point is often the nest itself. Rigging
            // that leads up to the spot marks it as a crow's nest, reached from the rigging's foot.
            if (TryGetRiggingRoute(localPosition, out var footLocal, out var climb))
            {
                isCrowsNest = true;
                approachLocal = footLocal;
                CrewDebugLog.Debug(Phase, "Lookout station is reached by rigging '" + climb.Name + "'.");
            }
            Vector3 stationLocal = isCrowsNest ? localPosition : approachLocal;
            VirtualCrewManager.Instance.SetLookoutStation(stationLocal, localRotation, isCrowsNest, approachLocal);
            CrewDebugLog.Debug(Phase,
                "Set lookout station local=" + Format(stationLocal)
                + " approach=" + Format(approachLocal)
                + " crowsNest=" + isCrowsNest);
            return true;
        }

        internal void ClearLookoutStation()
        {
            VirtualCrewManager.Instance.ClearLookoutStation();
        }

        /// <summary>How a lookout gets up to a crow's nest station: walk to ApproachLocal, then climb the rigging
        /// if there is some, or else rise straight up.</summary>
        internal sealed class CrowsNestRoute
        {
            internal Vector3 ApproachLocal;
            internal bool HasRigging;
            internal RiggingClimb Climb;
        }

        // Rigging leading up to the station, and the deck spot at its foot.
        private bool TryGetRiggingRoute(Vector3 stationLocal, out Vector3 footLocal, out RiggingClimb climb)
        {
            footLocal = Vector3.zero;
            if (_context == null || !_context.WalkCol || !CrowsNestRigging.TryFind(_context.WalkCol, stationLocal, out climb))
            {
                climb = default(RiggingClimb);
                return false;
            }

            if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(climb.BottomLocal, GetNavMeshSearchDistance(), out var footWorld))
                return false;

            footLocal = _navMeshProvider.WorldToProxyLocal(footWorld);
            return Vector3.Distance(footLocal, climb.BottomLocal) <= MaxRiggingFootDistance
                && stationLocal.y - footLocal.y >= CrowsNestVerticalThreshold;
        }

        // Stations saved before rigging was looked for may be marked as on deck although they are up a mast; the
        // rigging is looked for again each time.
        private CrowsNestRoute ResolveCrowsNestRoute(LookoutStationSaveData station)
        {
            if (station == null || station.localPosition == null)
                return null;

            Vector3 stationLocal = ToVector3(station.localPosition);
            if (TryGetRiggingRoute(stationLocal, out var footLocal, out var climb))
                return new CrowsNestRoute { ApproachLocal = footLocal, HasRigging = true, Climb = climb };

            if (station.isCrowsNest && station.approachLocalPosition != null)
                return new CrowsNestRoute { ApproachLocal = ToVector3(station.approachLocalPosition) };

            return null;
        }

        private void RingLookoutBell()
        {
            _lastBellRealTime = UnityEngine.Time.realtimeSinceStartup;
            PlayLookoutBell();
            PlayerWaitingState.Interrupt("lookout bell");
        }

        /// <summary>
        /// The same bell for a ship sighted (<see cref="LookoutShips"/> spaces these). It leaves the land bell's own
        /// spacing alone, so a ship never silences a landfall.
        /// </summary>
        internal void RingLookoutShipBell()
        {
            PlayLookoutBell();
            PlayerWaitingState.Interrupt("lookout ship bell");
        }

        /// <summary>The bell for a sleeping Captain (the heel standing orders' Wake Captain); no lookout needed.</summary>
        internal void RingWakeCaptainBell(string reason)
        {
            PlayLookoutBell();
            PlayerWaitingState.Interrupt(reason);
        }

        // Land and a ship sighted together are one ringing.
        private void PlayLookoutBell()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _lastBellSound < 3f) return;
            _lastBellSound = now;
            CrewSoundPlayer.Instance?.Play("shipbell");
        }

        internal void RingLookoutGroundingBell()
        {
            CrewSoundPlayer.Instance?.Play("fourbells");
            PlayerWaitingState.Interrupt("lookout grounding bell");
        }

        internal void Tick()
        {
            if (Time.unscaledTime >= _nextPostCheck)
            {
                _nextPostCheck = Time.unscaledTime + PostCheckInterval;
                using (PerformanceInstrumentation.Measure("CrewNavigationCoordinator.Tick.Posts"))
                {
                    CheckForRefit();
                    _navMeshProvider?.Stairways.Refresh();
                    ResumeOrphanedPosts();
                    LaySleepersDown();
                }
            }
            using (PerformanceInstrumentation.Measure("CrewNavigationCoordinator.Tick.EnsureRestActors"))
                EnsureRestActors();
            using (PerformanceInstrumentation.Measure("CrewNavigationCoordinator.Tick.Actors"))
            {
                _ticking.Clear();
                _ticking.AddRange(_actorsByCrew.Values);
                foreach (var actor in _ticking)
                    actor.Tick();
                _ticking.Clear();
            }
        }

        private readonly List<RuntimeActor> _ticking = new List<RuntimeActor>();

        // ------------------------------------------------------------------ refits and posts
        /// <summary>How often a body near the Captain is posed while it is out of view, its shadow drawn or not.</summary>
        internal const float UnseenPoseSeconds = 0.1f;

        private const float PostCheckInterval = 1f;
        private float _nextPostCheck;
        private Transform _fitBoat;
        private string _fitSignature;
        private List<Vector3> _fitPlaces;
        private bool _inYard;
        private const float FitPlaceTolerance = 0.05f;

        /// <summary>
        /// A shipyard refit swaps part options in place (the brig's helm moves between the main deck and the
        /// quarterdeck, bilge pumps and masts come and go), switching their controls and walk colliders on or off.
        /// Ship Builder moves masts, helms and pumps without changing an option, so after a stay in the yard their places
        /// are compared too. The deck map and work spots were built from the old fit, so they are rebuilt as on a change
        /// of boat.
        /// </summary>
        private void CheckForRefit()
        {
            if (GameState.currentShipyard)
                _inYard = true;
            if (_context == null || !_context.TopBoat || GameState.currentShipyard)
                return;

            var parts = _context.TopBoat.GetComponent<BoatCustomParts>();
            if (!parts || parts.availableParts == null)
                return;

            string signature = string.Join(",", parts.availableParts.Select(p => p.activeOption.ToString()).ToArray());
            bool sameBoat = _fitBoat == _context.TopBoat;
            string previous = _fitSignature;
            _fitBoat = _context.TopBoat;
            _fitSignature = signature;

            bool moved = false;
            if (_inYard || !sameBoat || _fitPlaces == null)
            {
                List<Vector3> places = FittingPlaces(_context.WorldBoat);
                moved = sameBoat && _fitPlaces != null && !SamePlaces(_fitPlaces, places);
                _fitPlaces = places;
                _inYard = false;
            }

            if (!sameBoat || previous == null || previous == signature && !moved)
                return;

            CrewDebugLog.Debug(Phase, "Boat refitted (" + previous + " -> " + signature + (moved ? ", masts or fittings moved" : "") + "); rebuilding deck map and work spots.");
            ResetForNewDeck();
        }

        /// <summary>Where the helms, pumps and masts stand, in the boat's frame, fitted at present or not.</summary>
        private static List<Vector3> FittingPlaces(Transform worldBoat)
        {
            var places = new List<Vector3>();
            foreach (var wheel in worldBoat.GetComponentsInChildren<GPButtonSteeringWheel>(true))
                places.Add(worldBoat.InverseTransformPoint(wheel.transform.position));
            foreach (var pump in worldBoat.GetComponentsInChildren<BilgePump>(true))
                places.Add(worldBoat.InverseTransformPoint(pump.transform.position));
            foreach (var mast in worldBoat.GetComponentsInChildren<Mast>(true))
            {
                places.Add(worldBoat.InverseTransformPoint(mast.transform.position));
                places.Add(worldBoat.InverseTransformPoint(mast.transform.TransformPoint(Vector3.one))); // its lean, turn and size
            }
            return places;
        }

        private static bool SamePlaces(List<Vector3> a, List<Vector3> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
                if ((a[i] - b[i]).sqrMagnitude > FitPlaceTolerance * FitPlaceTolerance)
                    return false;
            return true;
        }

        /// <summary>
        /// The pilot and lookout hold their posts until stood down, so when the crew's movement is reset under them
        /// (a change of boat, a refit) nothing else would send them back to the helm or the watch.
        /// </summary>
        private void ResumeOrphanedPosts()
        {
            var mgr = VirtualCrewManager.Instance;
            var pilot = mgr.ActivePilotTask;
            if (IsOrphanedPost(pilot))
            {
                BeginPilot(pilot);
                if (_actorsByOwner.ContainsKey(pilot))
                    CrewDebugLog.Debug(Phase, "Resumed pilot post crew='" + pilot.AssignedCrewman?.Name + "'.");
            }

            var lookout = mgr.ActiveLookoutTask;
            if (IsOrphanedPost(lookout))
            {
                BeginLookout(lookout);
                if (_actorsByOwner.ContainsKey(lookout))
                    CrewDebugLog.Debug(Phase, "Resumed lookout post crew='" + lookout.AssignedCrewman?.Name + "'.");
            }
        }

        /// <summary>
        /// Crew asleep whose body was made anew under them (a change of boat, a refit) are put back in their beds at once:
        /// the new body stands at the rest spot, and the sleep itself only sees to the walk there.
        /// </summary>
        private void LaySleepersDown()
        {
            foreach (var sleep in VirtualCrewManager.Instance.SleepTasks.ToList())
            {
                var crewman = sleep.AssignedCrewman;
                if (!sleep.Asleep || sleep.Cancelling || !sleep.AssignedBed || _actorsByOwner.ContainsKey(sleep)
                    || !LocatorUtils.IsBedStillOnBoat(sleep.AssignedBed))
                    continue;
                if (_actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsValid && (actor.LaidFor == sleep || actor.ActiveOwner != null))
                    continue;
                if (!BeginSleep(sleep, crewman, sleep.AssignedBed))
                    continue;
                _actorsByOwner[sleep].ArriveAtOnce();
                Complete(sleep);
                CrewDebugLog.Debug(Phase, "Put back to bed crew='" + crewman.Name + "'.");
            }
        }

        private bool IsOrphanedPost(SailwindVirtualCrew.Core.CrewTask task) =>
            task != null && task.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working && !_actorsByOwner.ContainsKey(task);

        internal void OnRestLocationChanged(Crewman crewman)
        {
            if (crewman == null || !EnsureRuntimeReady())
                return;

            var actor = GetOrCreateActor(crewman);
            actor?.RefreshRestLocation();
        }

        internal void OnSleepCompleted(Crewman crewman)
        {
            if (crewman == null || !EnsureRuntimeReady())
                return;

            var actor = GetOrCreateActor(crewman);
            actor?.StartReturnToRest();
        }

        internal bool TryProjectLocalToNavMesh(Vector3 localPosition, out Vector3 projectedLocal)
        {
            projectedLocal = localPosition;
            if (!EnsureRuntimeReady())
                return false;

            if (!_navMeshProvider.TryGetWorldOnNavMesh(localPosition, GetNavMeshSearchDistance(), out var worldPosition))
            {
                _navMeshProvider.DumpSampleDiagnostics(localPosition, GetNavMeshSearchDistance(), "project-local");
                return false;
            }

            projectedLocal = _navMeshProvider.WorldToProxyLocal(worldPosition);
            return true;
        }

        internal bool TryProjectLocalToNavMeshQuiet(Vector3 localPosition, float maxDistance, out Vector3 projectedLocal)
        {
            projectedLocal = localPosition;
            if (!EnsureRuntimeReady())
                return false;

            if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(localPosition, maxDistance, out var worldPosition))
                return false;

            projectedLocal = _navMeshProvider.WorldToProxyLocal(worldPosition);
            return true;
        }

        internal void DumpNavDiagnosticsAtPlayer()
        {
            if (!TryGetPlayerLocalPosition(out var localPosition))
                return;

            DumpRuntimeContext("player");
            ProxyBoatBuilder.LogProxy(_proxyBoat);
            ProxyBoatBuilder.LogProxyColliderDiagnostics(_proxyBoat, localPosition);
            ProxyBoatBuilder.LogMeshNormalDiagnostics(_proxyBoat, localPosition);
            _navMeshProvider.DumpSampleDiagnostics(localPosition, GetNavMeshSearchDistance(), "player");
        }

        internal void ShowNavDiagnosticsAtPlayer()
        {
            ClearNavDiagnostics();
            if (!TryGetPlayerLocalPosition(out var localPosition))
                return;

            CreateDiagnosticMarker("VC_RuntimeNav_PlayerLocal", localPosition, Color.red, 0.45f);

            if (_navMeshProvider.TryGetWorldOnNavMeshQuiet(localPosition, GetNavMeshSearchDistance(), out var hitWorld))
            {
                Vector3 hitLocal = _navMeshProvider.WorldToProxyLocal(hitWorld);
                CreateDiagnosticMarker("VC_RuntimeNav_SampledNavMesh", hitLocal, Color.green, 0.35f);
                CrewDebugLog.Debug(Phase, "Created nav diagnostic markers at player local and sampled NavMesh local.");
            }
            else if (_navMeshProvider.TryGetNearestNavMeshVertexLocal(localPosition, out var nearestLocal, out var distance))
            {
                CreateDiagnosticMarker("VC_RuntimeNav_NearestVertex", nearestLocal, Color.yellow, 0.35f);
                CrewDebugLog.Debug(Phase,
                    "Created nav diagnostic markers; SamplePosition failed, nearest vertex distance="
                    + distance.ToString("0.000"));
            }
            else
            {
                if (ProxyBoatBuilder.TryFindNearestColliderTop(_proxyBoat, localPosition, out var colliderTopLocal, out var description))
                {
                    CreateDiagnosticMarker("VC_RuntimeNav_NearestColliderTop", colliderTopLocal, Color.cyan, 0.35f);
                    CrewDebugLog.Debug(Phase, "Created player and nearest collider-top markers; " + description);
                }
                else
                {
                    CrewDebugLog.Debug(Phase, "Created player marker only; no proxy NavMesh vertices or collider tops found.");
                }
            }
        }

        internal void ClearNavDiagnostics()
        {
            foreach (var marker in _diagnosticMarkers)
                if (marker)
                    Object.Destroy(marker);

            _diagnosticMarkers.Clear();
        }

        internal bool TryBeginWinchPositioning(object owner, Crewman crewman, GPButtonRopeWinch winch, Transform lookTarget = null)
        {
            if (owner == null || crewman == null || !winch)
                return false;

            if (_actorsByOwner.ContainsKey(owner))
                return true;

            if (!EnsureRuntimeReady())
                return false;

            var actor = GetOrCreateActor(crewman);
            if (actor == null)
            {
                CrewDebugLog.Warn(Phase, "No concrete actor available; falling back to simulated positioning.");
                return false;
            }

            if (actor.ActiveOwner != null)
            {
                CrewDebugLog.Debug(Phase, "Concrete actor is busy for crew='" + crewman.Name + "'; falling back to simulated positioning.");
                return false;
            }

            var station = FindStationForWinch(winch, actor);
            if (station == null)
            {
                CrewDebugLog.Warn(Phase, "No projected station found for winch='" + winch.name + "'; falling back to simulated positioning.");
                return false;
            }

            actor.Begin(owner, station, winch, lookTarget);
            _actorsByOwner[owner] = actor;
            return true;
        }

        /// <summary>
        /// Walks <paramref name="crewman"/> to the station of a crank-worked control that is not a rope winch (a
        /// bilge pump) and has them work it with the crank pose. False falls back to simulated positioning.
        /// </summary>
        internal bool TryBeginControlPositioning(object owner, Crewman crewman, Component control)
        {
            if (owner == null || crewman == null || !control)
                return false;

            if (_actorsByOwner.ContainsKey(owner))
                return true;

            if (!EnsureRuntimeReady())
                return false;

            var actor = GetOrCreateActor(crewman);
            if (actor == null || actor.ActiveOwner != null)
            {
                CrewDebugLog.Debug(Phase, "No free concrete actor for crew='" + crewman.Name + "'; falling back to simulated positioning.");
                return false;
            }

            var station = _stations
                .Where(s => s.Projected && s.Control == control)
                .OrderBy(s => Vector3.Distance(actor.CurrentLocalPosition, s.ProjectedLocalStand))
                .FirstOrDefault();
            if (station == null)
            {
                CrewDebugLog.Warn(Phase, "No projected station found for control='" + control.name + "'; falling back to simulated positioning.");
                return false;
            }

            actor.Begin(owner, station, control);
            _actorsByOwner[owner] = actor;
            return true;
        }

        internal void BeginPilot(PilotTask task)
        {
            if (task == null || task.AssignedCrewman == null || !EnsureRuntimeReady())
                return;

            var actor = GetOrCreateActor(task.AssignedCrewman);
            if (actor == null || actor.ActiveOwner != null)
                return;

            if (_pilotStandingAside == task)
                _pilotStandingAside = null; // back at the helm (e.g. a post resumed after a refit)

            var station = FindClosestStation("helm", actor.CurrentLocalPosition);
            if (station == null)
            {
                CrewDebugLog.Warn(Phase, "No helm station found for pilot crew='" + task.AssignedCrewman.Name + "'.");
                return;
            }

            if (actor.BeginRole(task, station.ProjectedLocalStand, GetBowRotation(), "pilot helm='" + station.Id + "'"))
            {
                _actorsByOwner[task] = actor;
                // Their hands go on it once they steer (SetPilotHandsOnWheel).
                _pilotWheel = station.Control ? station.Control.transform : null;
            }
        }

        // The wheel the pilot stands at.
        private Transform _pilotWheel;

        /// <summary>
        /// The pilot at the helm holds the wheel only while they steer; else they stand by it with their hands at their
        /// sides. Called every frame by the autopilot.
        /// </summary>
        internal void SetPilotHandsOnWheel(PilotTask task, bool steering)
        {
            if (task == null || _pilotStandingAside == task || !_actorsByOwner.TryGetValue(task, out var actor))
                return;
            actor.KeepBodyAction(steering ? CrewBodyAction.Helm : CrewBodyAction.None, _pilotWheel);
        }

        // The pilot post whose body has stepped back from the wheel to their rest spot while the Captain steers.
        private PilotTask _pilotStandingAside;
        // The pilot post that could not stand aside (no reachable rest spot) this time the Captain took the helm.
        private PilotTask _pilotStandAsideFailed;

        /// <summary>
        /// While the Captain has the helm the pilot steps back from the wheel to their rest spot, still on duty; once
        /// the helm is theirs again they go back to it. Called every frame by the autopilot.
        /// </summary>
        internal void SetPilotStandAside(PilotTask task, bool standAside)
        {
            if (task == null)
                return;

            if (_pilotStandingAside != null && _pilotStandingAside != task)
                _pilotStandingAside = null; // a new pilot's post began at the helm

            if (!standAside)
                _pilotStandAsideFailed = null;

            if (standAside == (_pilotStandingAside == task) || _pilotStandAsideFailed == task || !EnsureRuntimeReady())
                return;

            if (!_actorsByOwner.TryGetValue(task, out var actor))
                return; // not on the deck yet; ResumeOrphanedPosts puts them at the helm

            if (standAside)
            {
                actor.Cancel();
                if (actor.BeginStandAside(task))
                {
                    _pilotStandingAside = task;
                    CrewDebugLog.Debug(Phase, "Pilot stands aside for the Captain crew='" + task.AssignedCrewman?.Name + "'.");
                }
                else
                {
                    // No rest spot to go to: stay at the helm, and don't try again until the Captain lets go.
                    _pilotStandAsideFailed = task;
                    _actorsByOwner.Remove(task);
                    BeginPilot(task);
                }
            }
            else
            {
                _pilotStandingAside = null;
                actor.Cancel();
                _actorsByOwner.Remove(task);
                BeginPilot(task);
                CrewDebugLog.Debug(Phase, "Pilot returns to the helm crew='" + task.AssignedCrewman?.Name + "'.");
            }
        }

        internal void BeginLookout(LookoutTask task)
        {
            if (task == null || task.AssignedCrewman == null || !EnsureRuntimeReady())
                return;

            var actor = GetOrCreateActor(task.AssignedCrewman);
            if (actor == null || actor.ActiveOwner != null)
                return;

            Vector3 startLocal;
            Quaternion startRotation;
            LookoutStationSaveData lookoutStation = null;
            if (!VirtualCrewManager.Instance.TryGetCrewRestLocation(task.AssignedCrewman, out startLocal, out startRotation))
            {
                startLocal = actor.CurrentLocalPosition;
                startRotation = actor.CurrentLocalRotation;
            }
            else if (TryProjectLocalToNavMesh(startLocal, out var projectedStartLocal))
            {
                startLocal = projectedStartLocal;
            }

            CrowsNestRoute crowsNestRoute = null;
            if (VirtualCrewManager.Instance.TryGetLookoutStation(out var savedStation))
            {
                lookoutStation = savedStation;
                crowsNestRoute = ResolveCrowsNestRoute(savedStation);
                startLocal = crowsNestRoute != null ? crowsNestRoute.ApproachLocal : ToVector3(savedStation.localPosition);
                startRotation = ToQuaternion(savedStation.localEulerAngles);
            }

            if (actor.BeginLookout(task, startLocal, startRotation, _random, lookoutStation, crowsNestRoute))
            {
                _actorsByOwner[task] = actor;
                var spyglass = LocatorUtils.FindBestSpyglassOnCurrentVessel();
                if (spyglass)
                    actor.SetLookoutSpyglass(task, CrewTemporaryItems.PrefabFor(spyglass));
                bool isShiftChange = (UnityEngine.Time.realtimeSinceStartup - _lastLookoutStopReal) < ShiftChangeWindow;
                actor.SetLandAtHandover(task.SuppressFirstLandBell || isShiftChange
                    ? new Core.LandAtHandover(VirtualCrewManager.Instance.LookoutMemory) : null);
            }
        }

        internal bool TryBeginRolePositioning(object owner, Crewman crewman, Vector3 destinationLocal, Quaternion arrivalRotation, string label)
        {
            if (owner == null || crewman == null)
                return false;

            if (_actorsByOwner.ContainsKey(owner))
                return true;

            if (!EnsureRuntimeReady())
                return false;

            var actor = GetOrCreateActor(crewman);
            if (actor == null || actor.ActiveOwner != null)
            {
                CrewDebugLog.Warn(Phase, "Could not start role positioning crew='" + crewman.Name + "' label='" + label + "'");
                return false;
            }

            if (!actor.BeginRole(owner, destinationLocal, arrivalRotation, label))
                return false;

            _actorsByOwner[owner] = actor;
            return true;
        }

        /// <summary>
        /// A new hire coming aboard from ashore (<see cref="BoardTask"/>): the crewman's body is placed where
        /// <paramref name="owner"/> poses it (<see cref="TrySetPoseOverrideWorld"/>) while their logic agent already
        /// waits at <paramref name="anchorLocal"/>, where they land on deck. Once <see cref="Complete"/> releases them they
        /// walk on from there to their rest spot.
        /// </summary>
        internal bool TryBeginBoarding(object owner, Crewman crewman, Vector3 anchorLocal, Quaternion arrivalLocalRotation, Vector3 startWorld, Quaternion startWorldRotation)
        {
            if (owner == null || crewman == null || !EnsureRuntimeReady())
                return false;

            var actor = GetOrCreateActor(crewman);
            if (actor == null || actor.ActiveOwner != null)
            {
                CrewDebugLog.Warn(Phase, "Could not start boarding crew='" + crewman.Name + "'");
                return false;
            }

            if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(anchorLocal, 4f, out var anchorWorld))
            {
                CrewDebugLog.Warn(Phase, "Could not project the boarding spot crew='" + crewman.Name + "' anchor=" + anchorLocal);
                return false;
            }

            actor.BeginBoarding(owner, _navMeshProvider.WorldToProxyLocal(anchorWorld), arrivalLocalRotation, startWorld, startWorldRotation);
            _actorsByOwner[owner] = actor;
            return true;
        }

        /// <summary>
        /// A spot somewhere on the active vessel's decks for <paramref name="crewman"/> to rest, at least
        /// <paramref name="minSpacing"/> from everyone else's, facing inboard (boat-local). False without a vessel.
        /// </summary>
        internal bool TryPickRandomRestSpot(Crewman crewman, System.Random random, float minSpacing, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = GetBowRotation();
            if (random == null || !EnsureRuntimeReady() || _proxyBoat == null || !_proxyBoat.IsValid)
                return false;

            var mgr = VirtualCrewManager.Instance;
            var taken = new List<Vector3>();
            foreach (var other in mgr.Crew)
                if (other != crewman && mgr.TryGetCrewRestLocation(other, out var spot, out _))
                    taken.Add(spot);

            Bounds bounds = _proxyBoat.Bounds;
            Transform proxyRoot = _proxyBoat.Root.transform;
            Vector3 centerLocal = proxyRoot.InverseTransformPoint(bounds.center);

            // Points spread by area over every deck, kept to the deck the helm is on when it has any: a cabin roof
            // or a raised stern with no way up is somewhere the player put a ladder, not where crew loaf. (Probing
            // down from the middle of the bounds, as before, found the highest surface: on a junk, the roof.)
            var points = _navMeshProvider.RandomPointsByArea(random, 24);
            CrewStation helm = FindClosestStation("helm", centerLocal);
            if (helm != null)
            {
                var onHelmDeck = points.Where(p => _navMeshProvider.HasCompletePathQuiet(helm.ProjectedLocalStand, p, 1f)).ToList();
                if (onHelmDeck.Count > 0)
                    points = onHelmDeck;
            }

            bool found = false;
            float bestClearance = -1f;
            foreach (var hitWorld in points)
            {
                Vector3 local = _navMeshProvider.WorldToProxyLocal(hitWorld);
                if (Api.CrewDeck.IsReservedLocal(local, 0.4f))
                    continue;   // a mod keeps it clear (docs/CrewApi.md, Deck spots and routes)
                float clearance = float.MaxValue;
                foreach (var spot in taken)
                    clearance = Mathf.Min(clearance, Vector3.Distance(spot, local));
                if (clearance > bestClearance)
                {
                    bestClearance = clearance;
                    localPosition = local;
                    found = true;
                }
                if (clearance >= minSpacing)
                    break;
            }

            if (!found)
                return false;

            Vector3 inboard = centerLocal - localPosition;
            inboard.y = 0f;
            if (inboard.sqrMagnitude > 0.25f)
                localRotation = Quaternion.LookRotation(inboard.normalized, Vector3.up);
            return true;
        }

        /// <summary>
        /// Walk the crewman to a random spot on deck (2 m or more away). With <paramref name="lowestDeck"/> the spot
        /// is on the boat's lowest floor (see TryGetRandomLowestDeckLocal); false when they should stay where they are.
        /// </summary>
        internal bool TryBeginRandomDeckMovement(object owner, Crewman crewman, string label, bool lowestDeck = false)
        {
            if (owner == null || crewman == null)
                return false;

            if (!EnsureRuntimeReady())
                return false;

            var actor = GetOrCreateActor(crewman);
            if (actor == null || (actor.ActiveOwner != null && actor.ActiveOwner != owner))
            {
                CrewDebugLog.Warn(Phase, "Could not start random deck movement crew='" + crewman.Name + "' label='" + label + "'");
                return false;
            }

            if (!actor.BeginRandomDeckRole(owner, _random, label, lowestDeck))
                return false;

            _actorsByOwner[owner] = actor;
            return true;
        }

        internal bool TryRetargetRolePositioning(object owner, Vector3 destinationLocal, Quaternion arrivalRotation, string label)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;

            return actor.BeginRole(owner, destinationLocal, arrivalRotation, label);
        }

        internal bool BeginSleep(SleepTask request, Crewman crewman, Component bed)
        {
            if (request == null || crewman == null || !bed || !EnsureRuntimeReady())
                return false;

            if (_actorsByOwner.ContainsKey(request))
                return true;

            var actor = GetOrCreateActor(crewman);
            if (actor == null || actor.ActiveOwner != null)
            {
                CrewDebugLog.Warn(Phase, "Could not start sleep positioning crew='" + crewman.Name + "' bed='" + bed.name + "'");
                return false;
            }

            Transform boat = _context.WorldBoat;
            GetBedSleepPose(bed, boat.up, out Vector3 feetWorld, out Vector3 walkToWorld, out Quaternion bodyWorldRotation,
                out Vector3 eyesWorld, out Vector3 headDirection);
            // A hammock's sleep view floats well above its sagging cloth: lie in the cloth instead.
            HammockProfile hammock = HammockProfile.TryBuild(bed, boat.up, headDirection);
            if (hammock != null)
            {
                CrewDebugLog.Debug(Phase, "Hammock bed='" + bed.name + "' mesh='" + hammock.MeshName + "' clothLength=" + hammock.Length.ToString("F2"));
                if (!actor.HasAnimatedBody)
                {
                    // A rigid body lies straight from the cloth under its eyes to the cloth under its feet, centred.
                    Vector3 eyesOnCloth = hammock.PointAt(HammockRigidEyesS, HammockRigidLift);
                    Vector3 feetOnCloth = hammock.PointAt(HammockRigidEyesS - SleeperFeetToEyes, HammockRigidLift);
                    Vector3 headward = (eyesOnCloth - feetOnCloth).normalized;
                    Vector3 upPerp = Vector3.ProjectOnPlane(boat.up, headward).normalized;
                    bodyWorldRotation = Quaternion.LookRotation(upPerp, headward);
                    feetWorld = feetOnCloth;
                }
            }

            Vector3 feetLocal = boat.InverseTransformPoint(feetWorld);
            Vector3 walkToLocal = boat.InverseTransformPoint(walkToWorld);
            // The bedside is on the floor under the bed. Projected straight to the NavMesh, a hammock slung under a
            // cabin roof finds the roof instead (nearer its sleep view than the floor), and the crewman sleeps and
            // wakes up there.
            if (_navMeshProvider.TryGetFloorBelowLocal(walkToLocal, 0.2f, 3.5f, 1.5f, out var floorLocal))
                walkToLocal = floorLocal;
            Quaternion bodyLocalRotation = Quaternion.Inverse(boat.rotation) * bodyWorldRotation;
            string label = "sleep bed='" + bed.name + "'";

            if (actor.HasAnimatedBody)
            {
                // An animated body lies in the bed on its own, so the actor just walks to the bedside and stands
                // there, facing up the bed, while the body is laid down; it gets up where it stands.
                Vector3 alongLocal = boat.InverseTransformDirection(-headDirection);
                Vector3 headWorld = hammock != null
                    ? hammock.PointAt(HammockHeadS, HammockHeadAbove)
                    : eyesWorld - boat.up * SleeperHeadBelowEyes + headDirection * SleeperHeadBehindEyes;
                Vector3 headLocal = boat.InverseTransformPoint(headWorld);
                Quaternion standLocalRotation = Quaternion.LookRotation(boat.InverseTransformDirection(headDirection), Vector3.up);
                if (!actor.BeginRole(request, walkToLocal, standLocalRotation, label, 1.5f))
                {
                    CrewDebugLog.Debug(Phase, "Bed off NavMesh, teleporting crew='" + crewman.Name + "' to bed='" + bed.name + "'");
                    actor.TeleportToRole(request, walkToLocal, standLocalRotation, Vector3.zero);
                }
                var frame = Api.CrewRestFrame.Of(bed);
                actor.SetBodyLying(headLocal, alongLocal, Vector3.up, hammock,
                    frame ? new RestingPose(frame, headWorld, -headDirection) : null);
                actor.LaidFor = request;
                _actorsByOwner[request] = actor;
                return true;
            }

            // Walk to the bedside, then lie in the bed itself.
            if (!actor.BeginRole(request, walkToLocal, bodyLocalRotation, label, 1.5f,
                    exactArrivalLocalPosition: feetLocal))
            {
                CrewDebugLog.Debug(Phase, "Bed off NavMesh, teleporting crew='" + crewman.Name + "' to bed='" + bed.name + "'");
                actor.TeleportToRole(request, feetLocal, bodyLocalRotation, Vector3.zero);
            }
            actor.LaidFor = request;
            _actorsByOwner[request] = actor;
            return true;
        }

        // Distance from the soles of the feet to the eyes, and from the eyes down to the back of the
        // head, for the NPC model (feet pivot, scale 1) lying on its back.
        private const float SleeperFeetToEyes = 1.55f;
        private const float SleeperEyesAboveBack = 0.12f;
        // Where the head bone sits relative to the eyes of a face turned to the sky (as the Player Model mod
        // places the player in a bed).
        private const float SleeperHeadBelowEyes = 0.08f;
        private const float SleeperHeadBehindEyes = 0.03f;
        // In a hammock (arc length from the middle of the cloth, toward the head): where an animated body's head
        // starts before it is bent to the cloth, and how far off the cloth. The body then centres itself.
        private const float HammockHeadS = 0.65f;
        private const float HammockHeadAbove = 0.10f;
        // Where a rigid body's eyes lie, centring its 1.7 m along the cloth, and how far its back is lifted off the
        // cloth at both ends (its middle then rides a little above the sag).
        private const float HammockRigidEyesS = 0.75f;
        private const float HammockRigidLift = 0.03f;

        // Every bed the player can use has a sleep-view transform as its first child: Sleep.Update puts the
        // player's view there (position and rotation) while in bed. That tells us where a sleeper's head is
        // and which way their body runs, regardless of how the bed model itself is oriented.
        private static void GetBedSleepPose(Component bed, Vector3 boatUp,
            out Vector3 feetWorld, out Vector3 walkToWorld, out Quaternion bodyWorldRotation,
            out Vector3 eyes, out Vector3 headDirection)
        {
            Transform view = GetBedSleepView(bed);
            eyes = view.position;

            // Lying on your back looking up, the view's up vector points toward the top of your head; looking
            // down the bed toward your feet, the head is behind the view. Summing the two flattened vectors
            // gives the head direction for any view pitch between those.
            headDirection = Vector3.ProjectOnPlane(view.up, boatUp) - Vector3.ProjectOnPlane(view.forward, boatUp);
            if (headDirection.sqrMagnitude < 0.0001f)
                headDirection = Vector3.ProjectOnPlane(bed.transform.forward, boatUp);
            if (headDirection.sqrMagnitude < 0.0001f)
                headDirection = Vector3.ProjectOnPlane(bed.transform.right, boatUp);
            headDirection.Normalize();

            // Face toward the sky, head toward the pillow; the model's origin is at its feet.
            bodyWorldRotation = Quaternion.LookRotation(boatUp, headDirection);
            feetWorld = eyes - headDirection * SleeperFeetToEyes - boatUp * SleeperEyesAboveBack;
            walkToWorld = eyes - headDirection * (SleeperFeetToEyes * 0.5f);

            if (DeveloperMode.IsEnabled)
                CrewDebugLog.Debug(Phase, "Bed sleep pose bed='" + bed.name + "' view='" + view.name
                    + "' viewEuler=" + view.eulerAngles + " bedEuler=" + bed.transform.eulerAngles
                    + " headDirection=" + headDirection);
        }

        // Where someone tending a bed stands: halfway along the sleeper's body, facing up the bed.
        internal static void GetBedsideWorldPose(Component bed, Vector3 boatUp, out Vector3 standWorld, out Quaternion standWorldRotation)
        {
            GetBedSleepPose(bed, boatUp, out _, out standWorld, out _, out _, out Vector3 headDirection);
            standWorldRotation = Quaternion.LookRotation(headDirection, boatUp);
        }

        private static Transform GetBedSleepView(Component bed)
        {
            // Sleep.Update uses the first child, not the sleepPos field, so match it.
            if (bed.transform.childCount > 0)
                return bed.transform.GetChild(0);
            if (bed is ShipItemBed shipBed && shipBed.sleepPos)
                return shipBed.sleepPos;
            if (bed is GPButtonBed buttonBed && buttonBed.sleepPos)
                return buttonBed.sleepPos;
            return bed.transform;
        }

        internal bool IsPositioningComplete(object owner)
        {
            return owner != null
                && _actorsByOwner.TryGetValue(owner, out var actor)
                && actor.IsPositioningComplete;
        }

        /// <summary>
        /// Whether a crewman is still walking for <paramref name="owner"/>. False once their movement was reset under
        /// them (a refit, a change of boat): they will never arrive, so the owner falls back to simulated positioning.
        /// </summary>
        internal bool IsTracking(object owner) => owner != null && _actorsByOwner.ContainsKey(owner);

        internal float GetPositioningProgress(object owner)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return 100f;

            return actor.GetPositioningProgress();
        }

        internal bool TryGetLookoutEyeWorldPosition(Crewman crewman, out Vector3 eyeWorldPosition)
        {
            eyeWorldPosition = Vector3.zero;
            if (crewman == null)
                return false;

            return _actorsByCrew.TryGetValue(crewman, out var actor)
                && actor.IsValid
                && actor.TryGetLookoutEyeWorldPosition(out eyeWorldPosition);
        }

        internal float EstimateDistanceToWinch(Crewman crewman, GPButtonRopeWinch winch)
        {
            if (crewman == null || !winch || !EnsureRuntimeReady())
                return float.MaxValue;

            Vector3 fromLocal = GetCrewReferenceLocal(crewman);

            var station = _stations
                .Where(s => IsStationForWinch(s, winch))
                .OrderBy(s => Vector3.Distance(fromLocal, s.ProjectedLocalStand))
                .FirstOrDefault();

            return station == null ? float.MaxValue : Vector3.Distance(fromLocal, station.ProjectedLocalStand);
        }

        /// <summary>
        /// Walking distance to the station of a non-winch control (a bilge pump); 0 when it has no station yet, so a
        /// task at it is still handed out (it then falls back to simulated positioning).
        /// </summary>
        internal float EstimateDistanceToControl(Crewman crewman, Component control)
        {
            if (crewman == null || !control || !EnsureRuntimeReady())
                return 0f;

            var station = _stations.FirstOrDefault(s => s.Projected && s.Control == control);
            return station == null ? 0f : Vector3.Distance(GetCrewReferenceLocal(crewman), station.ProjectedLocalStand);
        }

        internal float EstimateDistanceToLocalPosition(Crewman crewman, Vector3 destinationLocal, float maxNavMeshDistance = 4f)
        {
            if (crewman == null || !EnsureRuntimeReady())
                return float.MaxValue;

            Vector3 fromLocal = GetCrewReferenceLocal(crewman);
            if (_navMeshProvider.TryGetWorldOnNavMeshQuiet(destinationLocal, maxNavMeshDistance, out var destinationWorld))
                destinationLocal = _navMeshProvider.WorldToProxyLocal(destinationWorld);

            return Vector3.Distance(fromLocal, destinationLocal);
        }

        /// <summary>
        /// Where a halyard's crewman looks while hauling: the middle of the sail it raises. Null for any other
        /// winch, or a sail with nothing to look at.
        /// </summary>
        internal static Transform GetHalyardLookTarget(ICommonSailActions sail, GPButtonRopeWinch winch)
        {
            if (sail == null || !winch || sail.getHalyardWinch() != winch)
                return null;

            var realSail = sail.getRealSail();
            if (!realSail)
                return null;

            return realSail.windcenter ? realSail.windcenter : realSail.transform;
        }

        /// <summary>
        /// Show the crewman positioned for <paramref name="owner"/> carrying a real item this frame. Call every frame
        /// the item is carried, after placing it; an animated body then draws it in the hands.
        /// </summary>
        internal void HoldItemThisFrame(object owner, ShipItem item)
        {
            if (item)
                HoldItemThisFrame(owner, item.transform, item.big);
        }

        /// <summary>As above, for something carried that is no ship item: the anchor.</summary>
        internal void HoldItemThisFrame(object owner, Transform item, bool big)
        {
            if (owner != null && item && _actorsByOwner.TryGetValue(owner, out var actor))
                actor.HoldItemThisFrame(item, big);
        }

        /// <summary>
        /// The crewman positioned for <paramref name="owner"/> let go of what they carried this frame: the body must
        /// not pose it into their hands after all (it has just been put somewhere, such as a stove's fire, that the
        /// game sets only once).
        /// </summary>
        internal void ReleaseHeldItemThisFrame(object owner)
        {
            if (owner != null && _actorsByOwner.TryGetValue(owner, out var actor))
                actor.ReleaseHeldItemThisFrame();
        }

        /// <summary>
        /// Give a crewman a temporary copy of <paramref name="prefab"/> to hold while they are on
        /// <paramref name="task"/>. Only animated bodies hold one; the copy is destroyed when the task ends.
        /// </summary>
        internal bool HoldTemporaryItem(Crewman crewman, object task, GameObject prefab, string label)
        {
            if (crewman == null || task == null || !prefab)
                return false;

            if (!_actorsByCrew.TryGetValue(crewman, out var actor) || !actor.IsValid)
                return false;

            return actor.HoldTemporaryItem(task, prefab, label);
        }

        /// <summary>Raise (1) or lower (0) the cup or bottle a crewman holds for <paramref name="task"/>: a drink.</summary>
        internal void SetHeldSip(Crewman crewman, object task, float sip)
        {
            if (crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor))
                actor.SetHeldSip(task, sip);
        }

        /// <summary>
        /// Move the oar a crewman holds for <paramref name="task"/>: the way its blade goes through the water (zero: hold
        /// it upright) and where it is in the stroke. See <see cref="CrewHeldProp.SetOarStroke"/>.
        /// </summary>
        internal void SetOarStroke(Crewman crewman, object task, Vector3 travelWorld, float sweep, float lift)
        {
            if (crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor))
                actor.SetOarStroke(task, travelWorld, sweep, lift);
        }

        /// <summary>Whether the crewman holds a temporary item made for <paramref name="task"/>.</summary>
        internal bool IsHoldingTemporaryItem(Crewman crewman, object task) =>
            crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsHolding(task);

        /// <summary>The crewman's animated body, if they are aboard and have one.</summary>
        internal ICrewBodyAnimator TryGetCrewBody(Crewman crewman)
        {
            return crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsValid
                ? actor.Body
                : RemoteCrew.BodyOf(crewman);
        }

        /// <summary>
        /// Like <see cref="TryGetCrewWorldPose"/>, but with the feet slid across the deck to sit under the posed
        /// head: an animated body can be drawn well off its root (at the helm it is slid ~0.6 m toward the wheel).
        /// </summary>
        internal bool TryGetCrewDrawnFeet(Crewman crewman, out Vector3 feet, out Quaternion worldRotation)
        {
            if (!TryGetCrewWorldPose(crewman, out feet, out worldRotation))
                return false;
            var body = TryGetCrewBody(crewman);
            if (body != null && body.TryGetEye(out var eye))
                feet += Vector3.ProjectOnPlane(eye - feet, worldRotation * Vector3.up);
            return true;
        }

        /// <summary>They have a body of their own aboard the ship the Captain is with, not one that is only shown aboard another.</summary>
        internal bool HasBodyAboard(Crewman crewman) =>
            crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsValid;

        /// <summary>Where the crewman's body stands, if they have one: aboard, or on another of the Captain's ships.</summary>
        internal bool TryGetCrewWorldPose(Crewman crewman, out Vector3 worldPosition, out Quaternion worldRotation)
        {
            worldPosition = Vector3.zero;
            worldRotation = Quaternion.identity;
            if (crewman == null || !_actorsByCrew.TryGetValue(crewman, out var actor) || !actor.IsValid)
                return RemoteCrew.TryGetPose(crewman, out worldPosition, out worldRotation);

            // Where the body is drawn, not where its navigation agent is: a task posing the body itself (walking
            // aboard from the trader, hauling cargo ashore) leaves the agent waiting elsewhere on deck, and speech
            // placed there would come from the wrong spot.
            actor.GetDrawnWorldPose(out worldPosition, out worldRotation);
            return true;
        }

        /// <summary>
        /// Whether the crewman stands on the boat's lowest deck: no walkable floor under their feet further down
        /// (probed at 1.2, 1.8 and 2.4 m below them). False without a body aboard.
        /// </summary>
        internal bool IsOnLowestDeck(Crewman crewman)
        {
            if (crewman == null || !_actorsByCrew.TryGetValue(crewman, out var actor) || !actor.IsValid || !EnsureRuntimeReady())
                return false;
            return IsLowestDeckAt(actor.CurrentLocalPosition);
        }

        /// <summary>
        /// Whether the player stands on the lowest deck of the crew's ship (same test as the crew's); null when they
        /// aren't aboard it or there is no deck reading.
        /// </summary>
        internal bool? IsPlayerOnLowestDeck()
        {
            var cam = Camera.main;
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            if (!cam || !top || GameState.currentBoat == null || !GameState.currentBoat.IsChildOf(top) || !EnsureRuntimeReady())
                return null;
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return null;
            Vector3 feet = new CrewSpaceMapper(context).WorldBoatLocalFromWorld(cam.transform.position - Vector3.up * PlayerEyeHeight);
            return IsLowestDeckAt(feet);
        }

        private const float PlayerEyeHeight = 1.5f;

        private bool IsLowestDeckAt(Vector3 feet)
        {
            foreach (float depth in LowerDeckProbeDepths)
            {
                Vector3 probe = feet - Vector3.up * depth;
                if (_navMeshProvider.TryGetWorldOnNavMeshQuiet(probe, LowerDeckProbeRadius, out var world)
                    && _navMeshProvider.WorldToProxyLocal(world).y < feet.y - LowerDeckMinDrop)
                    return false;
            }
            return true;
        }

        private static readonly float[] LowerDeckProbeDepths = { 1.2f, 1.8f, 2.4f };
        private const float LowerDeckProbeRadius = 0.5f;
        private const float LowerDeckMinDrop = 0.8f;

        internal void ReleaseTemporaryItem(Crewman crewman, object task)
        {
            if (crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor))
                actor.ReleaseTemporaryItem(task);
        }

        /// <summary>
        /// The pose <paramref name="owner"/>'s crewman takes once they arrive (and keeps while it stays their owner):
        /// hands on <paramref name="target"/>. False when the owner isn't moving anyone.
        /// </summary>
        internal bool TrySetBodyAction(object owner, CrewBodyAction action, Transform target)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;

            actor.SetBodyAction(action, target);
            return true;
        }

        /// <summary>A mod's pose for the crewman working for <paramref name="owner"/> (null: none), until his task ends.</summary>
        internal bool TrySetCustomPose(object owner, CustomPoseRequest pose)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;
            actor.SetCustomPose(pose);
            return true;
        }

        /// <summary>Where the head of the crewman working for <paramref name="owner"/> turns, asked every frame (null: nowhere).</summary>
        internal bool TrySetLookAt(object owner, System.Func<Vector3?> lookAt)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;
            actor.SetLookAt(lookAt);
            return true;
        }

        /// <summary>
        /// Lays the crewman flat on the deck where he stands, falling backward, for <paramref name="owner"/> (a
        /// knock-down) until it completes or is cancelled; he gets up where his feet were. False when he has no body
        /// aboard or is already held by other work.
        /// </summary>
        internal bool TryKnockDown(object owner, Crewman crewman)
        {
            if (owner == null || crewman == null || !EnsureRuntimeReady())
                return false;
            if (_actorsByOwner.ContainsKey(owner))
                return true;
            var actor = GetOrCreateActor(crewman);
            if (actor == null || actor.ActiveOwner != null)
                return false;
            actor.GetLocalPose(out var here, out var rotation);
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            var facing = Quaternion.LookRotation(forward, Vector3.up);
            actor.TeleportToRole(owner, here, facing, Vector3.zero);
            actor.SettleAt(here, facing);   // stops his walk where he fell
            // Flat on his back, head about a body's length from where he stood (behind him if the deck runs on there,
            // else the first clear way round), feet toward where he stood.
            Vector3 fall = ClearFallDirection(here, forward);
            actor.SetBodyLying(here + fall * 1.45f + Vector3.up * 0.12f, -fall, Vector3.up);
            _actorsByOwner[owner] = actor;
            return true;
        }

        private static readonly float[] FallAngles = { 180f, 135f, -135f, 90f, -90f, 45f, -45f, 0f };

        // Which way (boat-local, level) he falls: the first whose length has deck under it at his height. A mast or a
        // hatch is a hole in the NavMesh, so this keeps his head out of the mast. Behind him when none is clear.
        private Vector3 ClearFallDirection(Vector3 here, Vector3 forward)
        {
            foreach (float angle in FallAngles)
            {
                Vector3 dir = Quaternion.AngleAxis(angle, Vector3.up) * forward;
                bool clear = true;
                for (int i = 1; i <= 3 && clear; i++)
                {
                    Vector3 point = here + dir * (0.5f * i);
                    clear = TryProjectLocalToNavMeshQuiet(point, 0.3f, out var onDeck)
                        && new Vector2(onDeck.x - point.x, onDeck.z - point.z).magnitude < 0.15f
                        && Mathf.Abs(onDeck.y - here.y) < 0.25f;
                }
                if (clear)
                    return dir;
            }
            return -forward;
        }

        /// <summary>The temporary item the crewman holds for <paramref name="task"/>, or null.</summary>
        internal Transform HeldItemOf(Crewman crewman, object task) =>
            crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor) ? actor.HeldItemFor(task) : null;

        /// <summary>The figure of the crewman with this id aboard the crew's boat; null when he has none here or is a dockhand.</summary>
        internal CrewAgent FigureOf(string crewId)
        {
            if (string.IsNullOrEmpty(crewId))
                return null;
            foreach (var pair in _actorsByCrew)
                if (pair.Key != null && pair.Key.Id == crewId && !Dockhands.Is(pair.Key))
                    return pair.Value.Figure;
            return null;
        }

        /// <summary>Every crewman with a figure aboard the crew's boat (dockhands left out), with it.</summary>
        internal IEnumerable<KeyValuePair<Crewman, CrewAgent>> Figures()
        {
            foreach (var pair in _actorsByCrew)
                if (pair.Key != null && !Dockhands.Is(pair.Key) && pair.Value.Figure != null)
                    yield return new KeyValuePair<Crewman, CrewAgent>(pair.Key, pair.Value.Figure);
        }

        internal void Complete(object owner)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return;

            CrewDebugLog.Debug(Phase,
                "Concrete positioning complete crew='" + actor.Crew.Name
                + "' destination='" + (actor.ActiveStation != null ? actor.ActiveStation.Id : "role") + "'");
            actor.Complete();
            _actorsByOwner.Remove(owner);
        }

        /// <summary>
        /// Puts a crewman who ran out of time getting there into their arrival pose as if they had arrived, so a
        /// pose that needs arrival (lying in a bed) is kept when the owner then completes positioning.
        /// </summary>
        internal void ForceArrival(object owner)
        {
            if (owner != null && _actorsByOwner.TryGetValue(owner, out var actor))
                actor.ForceArrival();
        }

        internal void Cancel(object owner)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return;

            if (owner is LookoutTask)
            {
                _lastLookoutStopReal = UnityEngine.Time.realtimeSinceStartup;
            }

            actor.Cancel();
            actor.ReleaseTemporaryItem(owner);
            _actorsByOwner.Remove(owner);
        }

        internal bool TrySetPoseOverrideWorld(object owner, Vector3 worldPosition, Quaternion worldRotation)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;

            actor.SetPoseOverrideWorld(worldPosition, worldRotation);
            return true;
        }

        /// <summary>
        /// Faces <paramref name="owner"/>'s crewman this way (boat-local) while he walks, rather than the way he walks:
        /// a step or two back from a gun without turning his back on it. Arrival sets the arrival facing as usual.
        /// </summary>
        internal bool TrySetWalkFacing(object owner, Quaternion localRotation)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;
            actor.SetWalkFacing(localRotation);
            return true;
        }

        /// <summary>
        /// Where <paramref name="owner"/>'s crewman is drawn, boat-local: his pose override if he has one (he keeps
        /// his place at a moving gun), else his walking agent.
        /// </summary>
        internal bool TryGetOwnerLocalPose(object owner, out Vector3 localPosition, out Quaternion localRotation)
        {
            localPosition = Vector3.zero;
            localRotation = Quaternion.identity;
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor) || !actor.IsValid)
                return false;
            actor.GetLocalPose(out localPosition, out localRotation);
            return true;
        }

        /// <summary>Draws <paramref name="owner"/>'s crewman here (boat-local) this frame on, without walking: no log line.</summary>
        internal bool TrySetFollowPose(object owner, Vector3 localPosition, Quaternion localRotation)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;
            actor.SetFollowPose(localPosition, localRotation);
            return true;
        }

        /// <summary>
        /// Moves <paramref name="owner"/>'s walking agent to where his body is drawn (boat-local), so he doesn't jump
        /// back when he next walks or the pose is cleared. He counts as arrived there.
        /// </summary>
        internal bool TrySettleAt(object owner, Vector3 localPosition, Quaternion localRotation)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;
            actor.SettleAt(localPosition, localRotation);
            return true;
        }

        internal bool TryGetOwnerWorldPose(object owner, out Vector3 worldPosition, out Quaternion worldRotation)
        {
            worldPosition = Vector3.zero;
            worldRotation = Quaternion.identity;
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;

            actor.GetWorldPose(out worldPosition, out worldRotation);
            return true;
        }

        internal bool TryStopOwnerMotion(object owner)
        {
            if (owner == null || !_actorsByOwner.TryGetValue(owner, out var actor))
                return false;

            actor.StopMotion();
            return true;
        }

        /// <summary>Where the crewman's walking agent is on deck (world); the drawn body may be elsewhere (<see cref="TryGetCrewWorldPose"/>).</summary>
        internal bool TryGetCrewAgentPosition(Crewman crewman, out Vector3 world)
        {
            world = Vector3.zero;
            if (crewman == null || !_actorsByCrew.TryGetValue(crewman, out var actor) || !actor.IsValid)
                return false;
            actor.GetWorldPose(out world, out _);
            return true;
        }

        /// <summary>Takes away the crewman's body aboard, and whatever it was doing (a dockhand stepping ashore).</summary>
        internal void DropActor(Crewman crewman)
        {
            if (crewman == null || !_actorsByCrew.TryGetValue(crewman, out var actor))
                return;
            foreach (var owner in _actorsByOwner.Where(p => p.Value == actor).Select(p => p.Key).ToList())
                _actorsByOwner.Remove(owner);
            _actorsByCrew.Remove(crewman);
            actor.Destroy();
        }

        internal void CancelAllActiveTasks()
        {
            foreach (object owner in _actorsByOwner.Keys.ToList())
                Cancel(owner);

            foreach (var actor in _actorsByCrew.Values.Where(a => a.ActiveOwner != null).ToList())
                actor.Cancel();

            _actorsByOwner.Clear();
        }

        /// <summary>
        /// The deck map, the work spots and the bodies are the active ship's, also while the cargo code works for another
        /// (<see cref="CrewBoatContextResolver.For"/>): following it there would take every body down and build them anew.
        /// </summary>
        private bool EnsureRuntimeReady()
        {
            if (CrewBoatContextResolver.Scope == null)
                return PrepareRuntime();
            using (CrewBoatContextResolver.For(null))
                return PrepareRuntime();
        }

        private bool PrepareRuntime()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
                return false;

            if (_context != null
                && (_context.TopBoat != context.TopBoat || _context.WorldBoat != context.WorldBoat || _context.WalkCol != context.WalkCol))
                ResetForNewDeck();

            _context = context;

            if (_proxyBoat == null || !_proxyBoat.IsValid)
            {
                ReleaseProxy();
                _proxyBoat = ProxyBoatBuilder.Create(_context);
            }

            if (_navMeshProvider == null || !_navMeshProvider.IsBaked)
            {
                if (Time.realtimeSinceStartup < _nextBakeAttemptRealtime)
                    return false;
                _navMeshProvider?.Clear();
                _navMeshProvider = new ProxyNavMeshNavigationProvider(_proxyBoat);
                if (!_navMeshProvider.Bake())
                {
                    _nextBakeAttemptRealtime = Time.realtimeSinceStartup + BakeRetrySeconds;
                    CrewDebugLog.Warn(Phase, "Proxy NavMesh bake failed; retrying in " + BakeRetrySeconds + " s.");
                    return false;
                }
                _nextBakeAttemptRealtime = 0f;
            }

            if (_stations == null || _stations.Count == 0)
            {
                _stations = new CrewStationScanner(_context, _navMeshProvider).Scan();
                Api.ModStations.AddTo(_stations, _context, _navMeshProvider);
            }

            return true;
        }

        /// <summary>
        /// Drops every crew body's movement, the proxy boat, its NavMesh and the work spots, to be rebuilt for the
        /// deck as it is now. Posts (pilot, lookout) are picked up again by <see cref="ResumeOrphanedPosts"/>,
        /// and sleepers put back in their beds by <see cref="LaySleepersDown"/>.
        /// </summary>
        private void ResetForNewDeck()
        {
            CancelAllActiveTasks();
            foreach (var actor in _actorsByCrew.Values.ToList())
                actor.Destroy();
            _actorsByCrew.Clear();
            _actorsByOwner.Clear();
            // The old proxy and NavMesh go with it (they used to stay behind, one set per boat change).
            ReleaseProxy();
            _stations = new List<CrewStation>();
            // Check the posts on the next tick rather than in a second.
            _nextPostCheck = 0f;
        }

        private void ReleaseProxy()
        {
            _navMeshProvider?.Clear();
            _navMeshProvider = null;
            if (_proxyBoat != null && _proxyBoat.Root)
                UnityEngine.Object.Destroy(_proxyBoat.Root);
            _proxyBoat = null;
            _nextBakeAttemptRealtime = 0f;
        }

        /// <summary>
        /// The runtime is going away (hot reload, mod teardown): stop every crew body and remove the proxy boat and
        /// its NavMesh, which destroying the mod's objects alone would leave registered with Unity.
        /// </summary>
        internal void Shutdown()
        {
            CancelAllActiveTasks();
            foreach (var actor in _actorsByCrew.Values.ToList())
                actor.Destroy();
            _actorsByCrew.Clear();
            _actorsByOwner.Clear();
            ReleaseProxy();
            _stations = new List<CrewStation>();
            _context = null;
        }

        private bool TryGetPlayerLocalPosition(out Vector3 localPosition)
        {
            localPosition = Vector3.zero;
            if (!EnsureRuntimeReady())
                return false;

            if (Refs.observerMirror == null)
            {
                CrewDebugLog.Debug(Phase, "Cannot diagnose player NavMesh position; Refs.observerMirror is null.");
                return false;
            }

            localPosition = _context.WorldBoat.InverseTransformPoint(Refs.observerMirror.transform.position);
            return true;
        }

        private void DumpRuntimeContext(string label)
        {
            CrewDebugLog.Debug(Phase,
                "Runtime context label='" + label
                + "' worldBoat='" + GetPath(_context.WorldBoat)
                + "' walkCol='" + GetPath(_context.WalkCol)
                + "' playerControllerParent='" + GetPath(Refs.charController ? Refs.charController.transform.parent : null)
                + "' observerParent='" + GetPath(Refs.observerMirror ? Refs.observerMirror.transform.parent : null)
                + "' proxyRoot='" + (_proxyBoat != null && _proxyBoat.Root ? _proxyBoat.Root.name : "none") + "'");
        }

        private void CreateDiagnosticMarker(string name, Vector3 localPosition, Color color, float size)
        {
            if (_context == null || !_context.WorldBoat)
                return;

            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = name;
            marker.transform.SetParent(_context.WorldBoat, false);
            marker.transform.localPosition = localPosition;
            marker.transform.localRotation = Quaternion.identity;
            marker.transform.localScale = Vector3.one * size;

            var collider = marker.GetComponent<Collider>();
            if (collider)
                Object.Destroy(collider);

            var renderer = marker.GetComponent<Renderer>();
            if (renderer)
                renderer.material.color = color;

            _diagnosticMarkers.Add(marker);
        }

        private static string GetPath(Transform transform)
        {
            if (!transform)
                return "null";

            string path = transform.name;
            var current = transform.parent;
            while (current)
            {
                path = current.name + "/" + path;
                current = current.parent;
            }

            return path;
        }

        private static void ApplyCustomWorkstationLocation(CrewStation station, Vector3 localPosition, Quaternion localRotation, bool hasCustomLocation)
        {
            station.ProjectedLocalStand = localPosition;
            station.LocalRotation = localRotation;
            station.Projected = true;
            station.HasCustomLocation = hasCustomLocation;
        }

        private RuntimeActor GetOrCreateActor(Crewman crewman)
        {
            if (_actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsValid)
                return actor;

            Vector3 startLocal = VirtualCrewManager.Instance.TryGetCrewRestLocation(crewman, out var restPosition, out _)
                ? restPosition
                : GetDefaultStartLocal();
            if (!_navMeshProvider.TryGetWorldOnNavMesh(startLocal, GetNavMeshSearchDistance(), out var startWorld))
                return null;

            actor = new RuntimeActor(crewman, _context, _navMeshProvider, startWorld);
            _actorsByCrew[crewman] = actor;
            CrewDebugLog.Debug(Phase, "Created concrete actor crew='" + crewman.Name + "' actors=" + _actorsByCrew.Count);
            if (!Dockhands.Is(crewman))
                Api.CrewFigures.Changed(crewman.Id, Api.FigureChange.Built);
            return actor;
        }

        private void EnsureRestActors()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Time.unscaledTime < _nextRestCheck && mgr.Crew.Count == _restCrew && _actorsByCrew.Count == _restActors)
                return;
            _nextRestCheck = Time.unscaledTime + RestCheckSeconds;
            FitRestActors(mgr);
            _restCrew = mgr.Crew.Count;
            _restActors = _actorsByCrew.Count;
        }

        private const float RestCheckSeconds = 0.25f;
        private float _nextRestCheck;
        private int _restCrew, _restActors;

        private void FitRestActors(VirtualCrewManager mgr)
        {
            // Crew who left (fired, removed) lose their body aboard, even when nobody aboard has a rest spot.
            if (_actorsByCrew.Count > 0)
            {
                List<Crewman> gone = null;
                foreach (var pair in _actorsByCrew)
                    if (!mgr.Crew.Contains(pair.Key) && !Dockhands.Is(pair.Key))
                        (gone ?? (gone = new List<Crewman>())).Add(pair.Key);
                if (gone != null)
                    foreach (var crewman in gone)
                    {
                        _actorsByCrew[crewman].Destroy();
                        _actorsByCrew.Remove(crewman);
                    }
            }

            bool anyRestCrew = false;
            foreach (var crewman in mgr.Crew)
            {
                if (mgr.TryGetCrewRestLocation(crewman, out _, out _))
                {
                    anyRestCrew = true;
                    break;
                }
            }

            if (!anyRestCrew)
                return;

            if (!EnsureRuntimeReady())
                return;

            foreach (var crewman in mgr.Crew)
            {
                if (mgr.TryGetCrewRestLocation(crewman, out _, out _))
                {
                    if (!_actorsByCrew.ContainsKey(crewman))
                        GetOrCreateActor(crewman);
                }
            }
        }

        // The nearest winch on the rope with nobody at it, or a place beside the hand already there: a lateen's pitch and
        // ease are worked at the same winches as its halyard and sheet, at the same time.
        private CrewStation FindStationForWinch(GPButtonRopeWinch winch, RuntimeActor actor)
        {
            var stations = _stations
                .Where(s => IsStationForWinch(s, winch))
                .OrderBy(s => Vector3.Distance(actor.CurrentLocalPosition, s.ProjectedLocalStand))
                .ToList();
            if (stations.Count == 0)
                return null;

            var others = _actorsByCrew.Values.Where(a => a != actor && a.IsValid).ToList();
            var atThisWinch = others.Select(a => a.StandAt(winch)).Where(p => p.HasValue).Select(p => p.Value).ToList();
            if (atThisWinch.Count == 0)
                return stations[0];

            var free = stations.FirstOrDefault(s => IsClearOf(s.ProjectedLocalStand, atThisWinch));
            if (free != null)
                return free;

            var taken = others.Select(a => a.StandAt(null)).Where(p => p.HasValue).Select(p => p.Value).ToList();
            foreach (var station in stations)
            {
                var beside = PlaceBeside(station, taken);
                if (beside != null)
                    return beside;
            }

            CrewDebugLog.Debug(Phase, "No room beside winch='" + winch.name + "'; sharing its station.");
            return stations[0];
        }

        // Hands at one winch stand this far apart, and never nearer than the least.
        private const float BesideSpacing = 0.7f;
        private const float BesideMinSpacing = 0.45f;
        private const float BesideMaxStep = 0.35f;

        private static bool IsClearOf(Vector3 local, List<Vector3> taken) =>
            taken.All(p => Vector3.Distance(p, local) >= BesideMinSpacing);

        // A place round the winch from its own station, on the same deck, facing the winch; null when there is no room.
        private CrewStation PlaceBeside(CrewStation station, List<Vector3> taken)
        {
            if (!station.Control || _context == null || !_context.WorldBoat)
                return null;

            Vector3 stand = station.ProjectedLocalStand;
            Vector3 control = _context.WorldBoat.InverseTransformPoint(station.Control.transform.position);
            Vector3 outward = stand - control;
            outward.y = 0f;
            float radius = Mathf.Max(outward.magnitude, 0.6f);
            outward = outward.sqrMagnitude > 0.001f ? outward.normalized : -(station.LocalRotation * Vector3.forward);
            float step = 2f * Mathf.Asin(Mathf.Min(1f, BesideSpacing * 0.5f / radius)) * Mathf.Rad2Deg;

            foreach (float turn in new[] { step, -step, step * 1.5f, -step * 1.5f })
            {
                Vector3 wanted = control + Quaternion.Euler(0f, turn, 0f) * outward * radius;
                wanted.y = stand.y;
                if (!_navMeshProvider.TryGetWorldOnNavMeshQuiet(wanted, 0.4f, out var world))
                    continue;
                Vector3 local = _navMeshProvider.WorldToProxyLocal(world);
                if (Mathf.Abs(local.y - stand.y) > BesideMaxStep
                    || Vector3.Distance(local, stand) < BesideMinSpacing
                    || !IsClearOf(local, taken)
                    || Api.CrewDeck.IsReservedLocal(local, 0.2f)
                    || !_navMeshProvider.HasCompletePathQuiet(stand, world, 0.5f))
                    continue;

                Vector3 facing = control - local;
                facing.y = 0f;
                return new CrewStation
                {
                    Id = station.Id + "-beside",
                    StableKey = station.StableKey,
                    TypeName = station.TypeName,
                    TransformPath = station.TransformPath,
                    RequestedLocalStand = wanted,
                    ProjectedLocalStand = local,
                    LocalRotation = facing.sqrMagnitude > 0.001f ? Quaternion.LookRotation(facing.normalized, Vector3.up) : station.LocalRotation,
                    Projected = true,
                    Control = station.Control,
                };
            }
            return null;
        }

        private CrewStation FindClosestStation(string typeName, Vector3 fromLocal)
        {
            return _stations
                .Where(s => s.Projected && s.TypeName == typeName)
                .OrderBy(s => Vector3.Distance(fromLocal, s.ProjectedLocalStand))
                .FirstOrDefault();
        }

        internal static Quaternion GetBowRotation()
        {
            return Quaternion.LookRotation(Vector3.right, Vector3.up);
        }

        private static bool IsStationForWinch(CrewStation station, GPButtonRopeWinch winch)
        {
            if (station == null || !station.Projected || !winch)
                return false;

            if (station.Control == winch)
                return true;

            var stationWinch = station.Control as GPButtonRopeWinch;
            return stationWinch && stationWinch.rope == winch.rope;
        }

        private Vector3 GetDefaultStartLocal()
        {
            if (_proxyBoat != null && _proxyBoat.IsValid)
                return _proxyBoat.Root.transform.InverseTransformPoint(_proxyBoat.Bounds.center);

            return Vector3.zero;
        }

        private Vector3 GetCrewReferenceLocal(Crewman crewman)
        {
            if (crewman != null && _actorsByCrew.TryGetValue(crewman, out var actor) && actor.IsValid)
                return actor.CurrentLocalPosition;

            if (crewman != null && VirtualCrewManager.Instance.TryGetCrewRestLocation(crewman, out var restLocal, out _))
            {
                if (_navMeshProvider != null && _navMeshProvider.TryGetWorldOnNavMeshQuiet(restLocal, GetNavMeshSearchDistance(), out var restWorld))
                    return _navMeshProvider.WorldToProxyLocal(restWorld);

                return restLocal;
            }

            return GetDefaultStartLocal();
        }

        private float GetNavMeshSearchDistance()
        {
            if (_proxyBoat == null || !_proxyBoat.IsValid)
                return 12f;

            return Mathf.Max(12f, _proxyBoat.Bounds.size.y + 2f);
        }

        private const float PanicSpeedMultiplier = 2f;

        private static float DexterityToSpeed(int dexterity)
        {
            return 1.6f + (dexterity - 3) * 0.3f;
        }

        private static float CrewMoveSpeed(Crewman crew)
        {
            float speed = DexterityToSpeed(crew.Dexterity);
            return VirtualCrewManager.Instance.IsPanicBoosted(crew) ? speed * PanicSpeedMultiplier : speed;
        }

        private static Vector3 ToVector3(float[] values)
        {
            return values != null && values.Length >= 3
                ? new Vector3(values[0], values[1], values[2])
                : Vector3.zero;
        }

        private static Quaternion ToQuaternion(float[] euler)
        {
            return euler != null && euler.Length >= 3
                ? Quaternion.Euler(euler[0], euler[1], euler[2])
                : Quaternion.identity;
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.000") + ", " + value.y.ToString("0.000") + ", " + value.z.ToString("0.000") + ")";
        }

        private static string SafeName(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "crew";

            var chars = value.Where(char.IsLetterOrDigit).ToArray();
            return chars.Length == 0 ? "crew" : new string(chars);
        }

        private sealed partial class RuntimeActor
        {
            private readonly ProxyNavMeshNavigationProvider _navMeshProvider;
            private readonly CrewBoatContext _context;
            private readonly ProxyLogicAgent _logicAgent;
            private readonly CrewAgent _visualAgent;
            private readonly ProxyToBoatPoseSync _poseSync;
            private float _initialDistance;
            private bool _workingLogged;
            private bool _isTeleported;
            private string _activeLabel;
            private Quaternion _activeArrivalRotation;
            private bool _hasActiveArrivalRotation;
            private Vector3 _arrivalWorldOffset;
            // When set, the visual snaps to this exact pose on arrival instead of the agent's stopping point
            // (e.g. lying in a bed, which is usually off the walkable navmesh).
            private bool _hasExactArrivalPosition;
            private Vector3 _exactArrivalLocalPosition;
            private bool _lookoutActive;
            private Vector3 _lookoutStartLocal;
            private Quaternion _lookoutStartRotation;
            private System.Random _lookoutRandom;
            private float _nextLookoutDecisionTime;
            private bool _lookoutHasStation;
            private bool _lookoutStationIsCrowsNest;
            private bool _lookoutAtCrowsNest;
            private Vector3 _lookoutStationLocal;
            private Vector3 _lookoutStationApproachLocal;
            private Quaternion _lookoutStationRotation;
            private float _nextLookoutStationScanTurnTime;
            private bool _hasLookoutScanRotation;
            private Quaternion _lookoutScanRotation;
            private Quaternion _lookoutScanTargetRotation;
            private bool _crowsNestAscentActive;
            private bool _crowsNestDescentActive;
            private CrowsNestRoute _crowsNestRoute;
            // The way up from the approach spot (first) to the station (last); the way down runs it backward.
            private readonly List<ClimbWaypoint> _crowsNestAscentWaypoints = new List<ClimbWaypoint>();
            // The transition under way: moving from _crowsNestPath[_crowsNestSegment] to the next waypoint.
            private readonly List<ClimbWaypoint> _crowsNestPath = new List<ClimbWaypoint>();
            private int _crowsNestSegment;
            private float _crowsNestSegmentStartTime;
            private float _crowsNestSegmentDuration;
            private GameObject _climbGrip;
            // The lookout's spyglass, taken out only once in position and put away to walk or climb.
            private object _lookoutSpyglassTask;
            private GameObject _lookoutSpyglassPrefab;
            private bool _returningToRest;
            private Vector3 _restLocalPosition;
            private Vector3 _restStandLocalPosition;
            private Quaternion _restLocalRotation;
            private bool _hasRestLocation;
            private float _lastAppliedSpeed       = -1f;
            private float _unposed, _unmeasured;
            private ICrewBodyAnimator _posed; // a new body is posed before it is first drawn
            private bool _lookoutSawLand;
            // Land the last watch already had in sight, until this one's first sighting; null when there is none to pass on.
            private Core.LandAtHandover _landAtHandover;
            // Player Model body animation. The pose (hands on a control, where the head looks, lying in a bed) is
            // shown once the actor arrives; work that runs on after positioning completes keeps it for as long as
            // _bodyActionTask stays the crewman's task.
            private CrewBodyAction _bodyAction;
            private Transform _bodyActionTarget;
            private Transform _bodyLookTarget;
            private bool _bodyLying;
            private Vector3 _bodyLieHeadLocal;
            private Vector3 _bodyLieAlongLocal;
            private Vector3 _bodyLieUpLocal;
            private HammockProfile _bodyLieHammock;
            // On a bed that moves by itself: used in place of the three above while it lasts.
            private RestingPose _bodyLieMoving;
            private object _bodyActionTask;
            // A mod's pose and where the head turns, for the stage under way (Api.CrewFigures, WorkStage.LookAt).
            private CustomPoseRequest _customPose;
            private System.Func<Vector3?> _lookAt;
            // A real item a request is carrying this frame, or a temporary one held for a task.
            private Transform _frameHeldItem;
            private bool _frameHeldItemBig;
            private int _frameHeldItemFrame = -1;
            private int _frameReleasedItemFrame = -1;
            private CrewHeldProp _heldProp;
            private Vector3 _lastBodyLocalPosition;
            private bool _hasLastBodyLocalPosition;
            private float _nextBodyUpgradeTime;
            private int _bodyUpgradeAttempts;
            private float _lastLookoutCertaintyGameHour;
            private bool _hasLastLookoutCertaintyGameHour;

            internal void SetLandAtHandover(Core.LandAtHandover land) { _landAtHandover = land; }

            internal RuntimeActor(Crewman crew, CrewBoatContext context, ProxyNavMeshNavigationProvider navMeshProvider, Vector3 startWorld)
            {
                Crew = crew;
                _navMeshProvider = navMeshProvider;
                _context = context;

                string id = SafeName(crew.Name);
                _logicAgent = new ProxyLogicAgent(navMeshProvider.Proxy.Root.transform, startWorld, "VC_LogicAgent_" + id, navMeshProvider.Stairways);
                _logicAgent.SetSpeed(CrewMoveSpeed(crew));
                _visualAgent = CrewVisualFactory.SpawnTestCrewVisual(context, _logicAgent.CurrentLocalPosition, _logicAgent.CurrentLocalRotation, id, crew.ModelIndex, crew);
                _poseSync = new ProxyToBoatPoseSync(_visualAgent, _logicAgent, context);
                RefreshRestLocation();
            }

            internal Crewman Crew { get; }
            internal object ActiveOwner { get; private set; }
            /// <summary>The sleep this body was put to bed for, until that is called off; null: none.</summary>
            internal SleepTask LaidFor { get; set; }
            internal CrewStation ActiveStation { get; private set; }
            internal bool IsValid => _logicAgent != null && _logicAgent.IsValid && _visualAgent != null && _visualAgent.VisualRoot;
            internal bool IsPositioningComplete => _isTeleported || (ActiveOwner != null && _logicAgent.HasArrived);
            internal Vector3 CurrentLocalPosition => _logicAgent.CurrentLocalPosition;
            internal Quaternion CurrentLocalRotation => _logicAgent.CurrentLocalRotation;

            // The station they stand at, kept after positioning completes for as long as they stay at that task.
            private CrewStation _standStation;
            private object _standTask;

            /// <summary>
            /// Where they stand, or are walking to stand, to work this winch (or any other on its rope); any station
            /// when null. Null when they are not at one.
            /// </summary>
            internal Vector3? StandAt(GPButtonRopeWinch winch)
            {
                var station = ActiveOwner != null ? ActiveStation
                    : _standTask != null && ReferenceEquals(Crew.CurrentTask, _standTask) ? _standStation : null;
                if (station == null || (winch && !IsStationForWinch(station, winch)))
                    return null;
                return station.ProjectedLocalStand;
            }

            internal void Begin(object owner, CrewStation station, Component winch, Transform lookTarget = null)
            {
                ActiveOwner = owner;
                ActiveStation = station;
                _workingLogged = false;
                _activeLabel = "station='" + station.Id + "'";
                _activeArrivalRotation = station.LocalRotation;
                _hasActiveArrivalRotation = true;
                _hasExactArrivalPosition = false;
                _lookoutActive = false;
                _returningToRest = false;
                _poseSync.ClearPoseOverride();
                _poseSync.ClearRotationOverride();
                SetBodyAction(CrewBodyAction.Crank, winch.transform);
                _bodyLookTarget = lookTarget;

                var destinationWorld = _navMeshProvider.Proxy.Root.transform.TransformPoint(station.ProjectedLocalStand);
                _initialDistance = Mathf.Max(0.01f, Vector3.Distance(_logicAgent.CurrentLocalPosition, station.ProjectedLocalStand));

                CrewDebugLog.Debug(Phase,
                    "Concrete positioning started crew='" + Crew.Name
                    + "' station='" + station.Id
                    + "' winch='" + winch.name + "'");
                _logicAgent.SetDestination(destinationWorld, station.ProjectedLocalStand, teleportIfUnreachable: true, unreachableTeleportDelay: GetPositioningDelay());
            }

            internal bool BeginRole(object owner, Vector3 destinationLocal, Quaternion arrivalRotation, string label, float maxNavMeshDistance = 4f, Vector3 arrivalWorldOffset = default, Vector3? exactArrivalLocalPosition = null)
            {
                if (!_navMeshProvider.TryGetWorldOnNavMesh(destinationLocal, maxNavMeshDistance, out var destinationWorld))
                {
                    CrewDebugLog.Warn(Phase, "Could not project role destination crew='" + Crew.Name + "' " + label);
                    return false;
                }

                Vector3 projectedLocal = _navMeshProvider.WorldToProxyLocal(destinationWorld);
                // A walk now, even if they were put in place until then (a dockhand who came aboard at the rail).
                _isTeleported = false;
                ActiveOwner = owner;
                ActiveStation = null;
                _workingLogged = false;
                _activeLabel = label;
                _activeArrivalRotation = arrivalRotation;
                _hasActiveArrivalRotation = true;
                _arrivalWorldOffset = arrivalWorldOffset;
                _hasExactArrivalPosition = exactArrivalLocalPosition.HasValue;
                _exactArrivalLocalPosition = exactArrivalLocalPosition ?? Vector3.zero;
                _lookoutActive = false;
                _returningToRest = false;
                _poseSync.ClearPoseOverride();
                _poseSync.ClearRotationOverride();
                ClearBodyAction();
                _initialDistance = Mathf.Max(0.01f, Vector3.Distance(_logicAgent.CurrentLocalPosition, projectedLocal));
                CrewDebugLog.Debug(Phase, "Role positioning started crew='" + Crew.Name + "' " + label);
                _logicAgent.SetDestination(destinationWorld, projectedLocal, teleportIfUnreachable: true, unreachableTeleportDelay: GetPositioningDelay());
                return true;
            }

            internal void TeleportToRole(object owner, Vector3 destinationLocal, Quaternion arrivalRotation, Vector3 arrivalWorldOffset)
            {
                ActiveOwner = owner;
                ActiveStation = null;
                _isTeleported = true;
                _workingLogged = true;
                _activeLabel = "teleport";
                _hasActiveArrivalRotation = true;
                _activeArrivalRotation = arrivalRotation;
                _arrivalWorldOffset = arrivalWorldOffset;
                _hasExactArrivalPosition = false;
                _lookoutActive = false;
                _returningToRest = false;
                _poseSync.ClearPoseOverride();
                _poseSync.ClearRotationOverride();
                ClearBodyAction();
                Vector3 localOffset = _context.WorldBoat.InverseTransformDirection(arrivalWorldOffset);
                _poseSync.SetPoseOverride(destinationLocal + localOffset, arrivalRotation);
                CrewDebugLog.Debug(Phase, "Teleported to role crew='" + Crew.Name + "' dest=" + destinationLocal);
            }

            // Stops the walk and places the visual where arrival would have put it (see the arrival block in
            // TickMotion), marking arrival so Complete keeps the body pose.
            internal void ForceArrival()
            {
                if (ActiveOwner == null || _workingLogged || _isTeleported)
                    return;

                Vector3 stuckAt = _logicAgent.CurrentLocalPosition;
                Vector3 destination = _logicAgent.HasDestination ? _logicAgent.OnDeck(_logicAgent.LastDestinationLocal) : stuckAt;
                Quaternion rotation = _hasActiveArrivalRotation ? _activeArrivalRotation : _logicAgent.CurrentLocalRotation;
                _logicAgent.Stop();
                if (_hasExactArrivalPosition)
                {
                    _poseSync.SetPoseOverride(_exactArrivalLocalPosition, rotation);
                }
                else
                {
                    Vector3 localOffset = _context.WorldBoat.InverseTransformDirection(_arrivalWorldOffset);
                    _poseSync.SetPoseOverride(destination + localOffset, rotation);
                }
                _workingLogged = true;
                CrewDebugLog.Debug(Phase, "Arrival forced crew='" + Crew.Name + "' " + _activeLabel
                    + " stuck " + LocalHorizontalDistance(stuckAt, destination).ToString("F2") + " m short");
            }

            // As ForceArrival, with no walk before it: the agent goes there too, so they get up from the bedside.
            internal void ArriveAtOnce()
            {
                if (ActiveOwner == null || _workingLogged || _isTeleported)
                    return;
                Vector3 destination = _logicAgent.HasDestination ? _logicAgent.LastDestinationLocal : _logicAgent.CurrentLocalPosition;
                ForceArrival();
                _logicAgent.WarpToLocal(destination, _logicAgent.CurrentLocalRotation);
            }

            internal void BeginBoarding(object owner, Vector3 anchorLocal, Quaternion arrivalLocalRotation, Vector3 startWorld, Quaternion startWorldRotation)
            {
                ActiveOwner = owner;
                ActiveStation = null;
                // Already "there": the owner walks the body aboard itself and the agent waits on deck where it lands.
                _isTeleported = true;
                _workingLogged = true;
                _activeLabel = "boarding";
                _hasActiveArrivalRotation = true;
                _activeArrivalRotation = arrivalLocalRotation;
                _arrivalWorldOffset = Vector3.zero;
                _hasExactArrivalPosition = false;
                _lookoutActive = false;
                _returningToRest = false;
                ResetDowntime();
                _poseSync.ClearRotationOverride();
                ClearBodyAction();
                _logicAgent.Stop();
                _logicAgent.WarpToLocal(anchorLocal, arrivalLocalRotation);
                SetPoseOverrideWorld(startWorld, startWorldRotation);
                // Placed now, not at the next tick: the body was just made at the rest spot.
                _poseSync.Tick();
                CrewDebugLog.Debug(Phase, "Boarding crew='" + Crew.Name + "' anchor=" + anchorLocal);
            }

            internal void SetPoseOverrideWorld(Vector3 worldPosition, Quaternion worldRotation)
            {
                Vector3 localPosition = _context.WorldBoat.InverseTransformPoint(worldPosition);
                Quaternion localRotation = Quaternion.Inverse(_context.WorldBoat.rotation) * worldRotation;
                _poseSync.SetPoseOverride(localPosition, localRotation);
            }

            internal void SetWalkFacing(Quaternion localRotation) => _poseSync.SetRotationOverride(localRotation, quiet: true);

            internal void SetFollowPose(Vector3 localPosition, Quaternion localRotation) =>
                _poseSync.SetPoseOverride(localPosition, localRotation, quiet: true);

            internal void GetLocalPose(out Vector3 localPosition, out Quaternion localRotation)
            {
                localPosition = _poseSync.HasPoseOverride ? _poseSync.PositionOverride : _logicAgent.CurrentLocalPosition;
                localRotation = _hasActiveArrivalRotation && _workingLogged ? _activeArrivalRotation : _logicAgent.CurrentLocalRotation;
            }

            internal void SettleAt(Vector3 localPosition, Quaternion localRotation)
            {
                _logicAgent.Stop();
                _logicAgent.WarpToLocal(localPosition, localRotation);
                _isTeleported = true;
                _workingLogged = true;
                _hasActiveArrivalRotation = true;
                _activeArrivalRotation = localRotation;
                _poseSync.SetPoseOverride(localPosition, localRotation);
            }

            internal void GetWorldPose(out Vector3 worldPosition, out Quaternion worldRotation)
            {
                worldPosition = _context.WorldBoat.TransformPoint(_logicAgent.CurrentLocalPosition);
                worldRotation = _context.WorldBoat.rotation * _logicAgent.CurrentLocalRotation;
            }

            // The visual root's pose (what the player sees); the agent's when there is no visual.
            internal void GetDrawnWorldPose(out Vector3 worldPosition, out Quaternion worldRotation)
            {
                if (_visualAgent != null && _visualAgent.VisualRoot)
                {
                    var t = _visualAgent.VisualRoot.transform;
                    worldPosition = t.position;
                    worldRotation = t.rotation;
                    return;
                }
                GetWorldPose(out worldPosition, out worldRotation);
            }

            internal void StopMotion()
            {
                _logicAgent.Stop();
            }

            internal bool BeginLookout(object owner, Vector3 startLocal, Quaternion startRotation, System.Random random, LookoutStationSaveData station, CrowsNestRoute crowsNestRoute)
            {
                _lookoutStartLocal = startLocal;
                _lookoutStartRotation = startRotation;
                _lookoutRandom = random;
                ConfigureLookoutStation(station, crowsNestRoute);
                if (!BeginRole(owner, startLocal, startRotation, "lookout start"))
                    return false;

                _lookoutActive = true;
                _nextLookoutDecisionTime = 0f;
                _nextLookoutStationScanTurnTime = 0f;
                _hasLookoutScanRotation = false;
                _lastLookoutCertaintyGameHour = GetCurrentGameHour();
                _hasLastLookoutCertaintyGameHour = true;
                return true;
            }

            internal bool BeginRandomDeckRole(object owner, System.Random random, string label, bool lowestDeck = false)
            {
                Vector3 randomLocal;
                if (lowestDeck ? !TryGetRandomLowestDeckLocal(random, out randomLocal)
                               : !TryGetRandomDeckLocal(random, _logicAgent.CurrentLocalPosition, out randomLocal))
                    return false;

                return BeginRole(owner, randomLocal, _logicAgent.CurrentLocalRotation, label);
            }

            internal void Tick()
            {
                TickMotion();
                TickBody();
            }

            internal bool HasAnimatedBody => _visualAgent != null && _visualAgent.Body != null;
            internal ICrewBodyAnimator Body => _visualAgent != null ? _visualAgent.Body : null;

            internal void SetBodyAction(CrewBodyAction action, Transform target)
            {
                _bodyAction = target ? action : CrewBodyAction.None;
                _bodyActionTarget = target;
                _bodyActionTask = null;
            }

            /// <summary>As <see cref="SetBodyAction"/>, for calling every frame.</summary>
            internal void KeepBodyAction(CrewBodyAction action, Transform target)
            {
                if (_bodyAction != (target ? action : CrewBodyAction.None) || _bodyActionTarget != target)
                    SetBodyAction(action, target);
            }

            internal void SetCustomPose(CustomPoseRequest pose) => _customPose = pose;
            internal void SetLookAt(System.Func<Vector3?> lookAt) => _lookAt = lookAt;
            internal CrewAgent Figure => _visualAgent;

            // Boat-local, so the pose rides with the boat.
            internal void SetBodyLying(Vector3 headLocal, Vector3 alongLocal, Vector3 upLocal, HammockProfile hammock = null, RestingPose moving = null)
            {
                _bodyLying = true;
                _bodyLieMoving = moving;
                _bodyLieHammock = hammock;
                _bodyLieHeadLocal = headLocal;
                _bodyLieAlongLocal = alongLocal;
                _bodyLieUpLocal = upLocal;
                _bodyActionTask = null;
            }

            private void ClearBodyAction()
            {
                _bodyAction = CrewBodyAction.None;
                _bodyActionTarget = null;
                _bodyLookTarget = null;
                _bodyLying = false;
                _bodyLieHammock = null;
                _bodyLieMoving = null;
                _bodyActionTask = null;
                _customPose = null;
                _lookAt = null;
            }

            private bool HasBodyPose => _bodyAction != CrewBodyAction.None || _bodyLying || _bodyLookTarget != null
                || _customPose != null || _lookAt != null;

            internal void HoldItemThisFrame(Transform item, bool big)
            {
                _frameHeldItem = item;
                _frameHeldItemBig = big;
                _frameHeldItemFrame = Time.frameCount;
            }

            internal void ReleaseHeldItemThisFrame()
            {
                _frameHeldItem = null;
                _frameHeldItemFrame = -1;
                _frameReleasedItemFrame = Time.frameCount;
            }

            internal bool HoldTemporaryItem(object task, GameObject prefab, string label)
            {
                if (!HasAnimatedBody || !prefab || task == null)
                    return false;

                ReleaseTemporaryItem(null);
                Transform root = _visualAgent.VisualRoot.transform;
                _heldProp = CrewHeldProp.Create(prefab, task, root,
                    root.position + root.forward * 0.45f + root.up * 1f, root.rotation, label + "_" + SafeName(Crew.Name));
                if (_heldProp == null)
                    return false;

                CrewDebugLog.Debug(Phase, "Crew='" + Crew.Name + "' holding temporary " + label + " from '" + prefab.name + "'");
                return true;
            }

            internal void SetHeldSip(object task, float sip)
            {
                if (_heldProp != null && _heldProp.Task == task)
                    _heldProp.Sip = sip;
            }

            internal void SetOarStroke(object task, Vector3 travelWorld, float sweep, float lift)
            {
                if (_heldProp != null && _heldProp.Task == task)
                    _heldProp.SetOarStroke(travelWorld, sweep, lift);
            }

            internal bool IsHolding(object task) => _heldProp != null && _heldProp.Task == task && _heldProp.Object;

            internal void SetLookoutSpyglass(object task, GameObject prefab)
            {
                _lookoutSpyglassTask = task;
                _lookoutSpyglassPrefab = prefab;
            }

            private void TickLookoutSpyglass()
            {
                if (_lookoutSpyglassTask == null)
                    return;

                if (!_lookoutActive || ActiveOwner != _lookoutSpyglassTask || !_lookoutSpyglassPrefab)
                {
                    ReleaseTemporaryItem(_lookoutSpyglassTask);
                    _lookoutSpyglassTask = null;
                    _lookoutSpyglassPrefab = null;
                    return;
                }

                bool inPosition = _workingLogged
                    && !_logicAgent.HasActiveDestination
                    && !_crowsNestAscentActive
                    && !_crowsNestDescentActive
                    && (!_lookoutStationIsCrowsNest || _lookoutAtCrowsNest);
                bool holding = _heldProp != null && _heldProp.Task == _lookoutSpyglassTask;
                if (inPosition && !holding)
                    HoldTemporaryItem(_lookoutSpyglassTask, _lookoutSpyglassPrefab, "spyglass");
                else if (!inPosition && holding)
                    ReleaseTemporaryItem(_lookoutSpyglassTask);
            }

            // Null releases whatever is held; otherwise only a prop made for that task.
            internal void ReleaseTemporaryItem(object task)
            {
                if (_heldProp == null || (task != null && _heldProp.Task != task))
                    return;

                _heldProp.Destroy();
                _heldProp = null;
            }

            private bool IsBodyPoseActive()
            {
                if (!HasBodyPose)
                    return false;

                if (ActiveOwner != null)
                    return _workingLogged;

                if (_bodyActionTask != null && Crew.CurrentTask == _bodyActionTask && !_logicAgent.HasActiveDestination)
                    return true;

                ClearBodyAction();
                return false;
            }

            private float _nextSpeedLook;

            private void TickMotion()
            {
                if (Time.unscaledTime >= _nextSpeedLook)
                {
                    _nextSpeedLook = Time.unscaledTime + 0.25f;
                    float speed = CrewMoveSpeed(Crew);
                    if (speed != _lastAppliedSpeed)
                    {
                        _logicAgent.SetSpeed(speed);
                        _lastAppliedSpeed = speed;
                    }
                }

                _logicAgent.Tick();

                if (ActiveOwner != null && _logicAgent.HasArrived && !_workingLogged)
                {
                    if (_hasActiveArrivalRotation)
                    {
                        if (_hasExactArrivalPosition)
                        {
                            _poseSync.SetPoseOverride(_exactArrivalLocalPosition, _activeArrivalRotation);
                        }
                        else if (_arrivalWorldOffset != Vector3.zero)
                        {
                            Vector3 localOffset = _context.WorldBoat.InverseTransformDirection(_arrivalWorldOffset);
                            _poseSync.SetPoseOverride(_logicAgent.CurrentLocalPosition + localOffset, _activeArrivalRotation);
                        }
                        else
                        {
                            _poseSync.SetRotationOverride(_activeArrivalRotation);
                        }
                    }
                    _workingLogged = true;
                    CrewDebugLog.Debug(Phase,
                        "Arrived crew='" + Crew.Name
                        + "' " + _activeLabel);
                }

                TickLookoutSpyglass();

                if (TickCrowsNestTransition())
                {
                    _poseSync.Tick();
                    return;
                }

                if (_lookoutActive && ActiveOwner != null)
                    TickLookout();

                bool standingWatch = IsStandingWatch;
                // Their watch began while they were wandering, sitting or lying about: back to their post.
                if (standingWatch && _idleClockRunning)
                    RefreshRestLocation();

                if (!standingWatch && !IsDowntimeEligible)
                {
                    ResetDowntime();
                }
                else if (!standingWatch && TickDowntime())
                {
                    // Wandering, sitting or lying about; see CrewDowntime.
                }
                else
                {
                    if (_returningToRest && _logicAgent.HasArrived)
                    {
                        _returningToRest = false;
                        _logicAgent.Stop();
                        _poseSync.SetPoseOverride(_logicAgent.CurrentLocalPosition, _restLocalRotation);
                    }
                    else if (!_returningToRest && LocalHorizontalDistance(_logicAgent.CurrentLocalPosition, _restStandLocalPosition) > 0.35f)
                    {
                        MoveToRest();
                    }
                }

                _poseSync.Tick();
            }

            // Runs after the pose sync has placed the visual root, so the body is posed where it is drawn.
            private void TickBody()
            {
                if (_visualAgent == null || !_visualAgent.VisualRoot)
                    return;

                var body = _visualAgent.Body;
                if (body == null)
                {
                    TryUpgradeBody();
                    return;
                }

                if (_heldProp != null && (!_heldProp.Object || Crew.CurrentTask != _heldProp.Task))
                    ReleaseTemporaryItem(null);

                float deltaTime = Time.deltaTime;
                // Before the body is posed, so the hands close on the oar where it is drawn this frame.
                if (_heldProp != null && _heldProp.IsOar)
                    _heldProp.TickOar(_visualAgent.VisualRoot.transform, deltaTime);

                // Paused, the body holds its pose. The Player Model mod runs its blends on at least a tiny step
                // even when given no time, so ticking it behind the menu crept every pose change along in slow motion.
                bool running = !PlayClock.Paused;
                _unmeasured += deltaTime;
                if (running)
                {
                    // Out of view, with nothing in hand to keep in step, they are posed less often, and nothing is asked
                    // of the body in between.
                    _unposed += ScaleBodyDeltaForDowntime(deltaTime);
                    bool holding = _heldProp != null || _frameHeldItemFrame == Time.frameCount || _frameReleasedItemFrame == Time.frameCount
                        || (_customPose != null && _customPose.EveryFrame);
                    if (_unposed < UnseenPoseSeconds && !holding && _posed == body
                        && !CrewSight.Sees(_visualAgent.VisualRoot.transform, body))
                        return;
                }
                float speed = MeasureDeckSpeed(_visualAgent.VisualRoot.transform.localPosition, _unmeasured);
                _unmeasured = 0f;
                body.SpeedMps = speed;
                if (IsBodyPoseActive())
                {
                    if (_bodyAction != CrewBodyAction.None)
                        body.SetAction(_bodyAction, _bodyActionTarget);
                    if (_bodyLookTarget)
                        body.SetLookTarget(_bodyLookTarget.position);
                    if (_bodyLying && _bodyLieMoving != null && _bodyLieMoving.Exists)
                        body.SetLying(_bodyLieMoving.Point, _bodyLieMoving.Along, _bodyLieMoving.Up);
                    else if (_bodyLying)
                        body.SetLying(
                            _context.WorldBoat.TransformPoint(_bodyLieHeadLocal),
                            _context.WorldBoat.TransformDirection(_bodyLieAlongLocal),
                            _context.WorldBoat.TransformDirection(_bodyLieUpLocal));
                    if (_bodyLying && _bodyLieHammock != null)
                        body.SetLyingCurve(_bodyLieHammock);
                    if (_customPose != null)
                        body.SetCustomPose(_customPose);
                    if (_lookAt != null)
                        LookWhereAsked(body);
                }
                if (TryGetClimbGripWorld(out var gripWorld))
                    body.SetAction(CrewBodyAction.Rope, GetClimbGrip(gripWorld));
                ApplyDowntimePose(body);

                bool propPlaced = false;
                // Aiming (an aiming stage's pose): the weapon is placed along the aim below, not by the body.
                bool aiming = _heldProp != null && _customPose != null && _customPose.EveryFrame && !_customPose.Failed;
                if (_frameHeldItemFrame == Time.frameCount && _frameHeldItem)
                    body.SetHeldItem(_frameHeldItem, _frameHeldItemBig);
                else if (_heldProp != null && !aiming)
                    propPlaced = body.SetHeldItem(_heldProp.Transform, false, _heldProp.Sip);
                else if (_frameReleasedItemFrame == Time.frameCount)
                    body.ClearHeldItem(); // or the body poses last frame's item once more, moving it from where it was put

                if (running)
                {
                    _posed = body;
                    body.Tick(_unposed);
                    _unposed = 0f;
                }

                if (_heldProp != null)
                {
                    if (aiming)
                        PlaceAlongAim(body);
                    // With the Player Model mod's held items off, keep the prop in front of the chest.
                    else if (!propPlaced && !_heldProp.IsOar)
                    {
                        Transform root = _visualAgent.VisualRoot.transform;
                        float sip = Mathf.Clamp01(_heldProp.Sip);
                        _heldProp.Transform.SetPositionAndRotation(
                            root.position + root.forward * Mathf.Lerp(0.45f, 0.2f, sip) + root.up * Mathf.Lerp(1f, 1.55f, sip), root.rotation);
                    }
                    _heldProp.KeepCollidersOff();
                    _heldProp.TickSweep(speed, deltaTime);
                }
            }

            // Horizontal speed across the deck. The root lives in boat space, so the boat's own motion never
            // shows up as walking. Snaps (teleports, pose overrides) read as standing still, not a sprint.
            private float MeasureDeckSpeed(Vector3 localPosition, float deltaTime)
            {
                Vector3 delta = localPosition - _lastBodyLocalPosition;
                bool hadLast = _hasLastBodyLocalPosition;
                _lastBodyLocalPosition = localPosition;
                _hasLastBodyLocalPosition = true;
                if (!hadLast || deltaTime <= 0f)
                    return 0f;

                delta.y = 0f;
                float speed = _context.WorldBoat.TransformVector(delta).magnitude / deltaTime;
                return speed > MaxBodyGaitSpeed ? 0f : speed;
            }

            // The held weapon in the right hand, its +z along the aim (straight ahead while the target is lost).
            private void PlaceAlongAim(ICrewBodyAnimator body)
            {
                Transform root = _visualAgent.VisualRoot.transform;
                Transform hand = body.GetBone("Hand_R");
                Vector3 at = hand ? hand.position : root.position + root.up * 1.35f + root.forward * 0.4f + root.right * 0.15f;
                Vector3? aim = _customPose.Frame.AimAt;
                Vector3 along = aim.HasValue && (aim.Value - at).sqrMagnitude > 1e-4f ? (aim.Value - at).normalized : root.forward;
                _heldProp.Transform.SetPositionAndRotation(at, Quaternion.LookRotation(along, root.up));
            }

            internal Transform HeldItemFor(object task) =>
                _heldProp != null && _heldProp.Object && (task == null || _heldProp.Task == task) ? _heldProp.Transform : null;

            // A mod's LookAt, asked every frame: one that throws is dropped for the rest of the stage.
            private void LookWhereAsked(ICrewBodyAnimator body)
            {
                Vector3? point;
                try { point = _lookAt(); }
                catch (System.Exception e)
                {
                    _lookAt = null;
                    CrewDebugLog.WarnKeyed("Api", "lookat:" + Crew.Name, "A stage's LookAt threw and was dropped: " + e);
                    return;
                }
                if (!point.HasValue)
                    return;
                body.SetLookTarget(point.Value);
                body.SetHeadLook(point.Value);
            }

            private void TryUpgradeBody()
            {
                if (_bodyUpgradeAttempts >= MaxBodyUpgradeAttempts || Time.time < _nextBodyUpgradeTime)
                    return;

                _nextBodyUpgradeTime = Time.time + BodyUpgradeRetrySeconds;
                if (!PlayerModelCrewBodies.IsEnabled)
                    return;

                _bodyUpgradeAttempts++;
                if (CrewVisualFactory.TryUpgradeToAnimatedBody(_visualAgent, Crew) && !Dockhands.Is(Crew))
                    Api.CrewFigures.Changed(Crew.Id, Api.FigureChange.Remade);
            }

            private const float MaxBodyGaitSpeed = 8f;
            private const float BodyUpgradeRetrySeconds = 2f;
            private const int MaxBodyUpgradeAttempts = 15;

            internal float GetPositioningProgress()
            {
                if (ActiveOwner == null)
                    return 0f;

                if (_logicAgent.HasPendingUnreachableTeleport)
                    return _logicAgent.GetPendingUnreachableTeleportProgress();

                float distance = _logicAgent.HasDestination
                    ? Vector3.Distance(_logicAgent.CurrentLocalPosition, _logicAgent.LastDestinationLocal)
                    : 0f;
                return Mathf.Clamp01(distance / _initialDistance) * 100f;
            }

            internal void Complete()
            {
                // The trim, halyard, sail storage and sleep requests complete positioning on arrival and then carry
                // on with the work themselves; keep the pose until the crewman's task changes.
                if (HasBodyPose && _workingLogged && Crew.CurrentTask != null)
                    _bodyActionTask = Crew.CurrentTask;
                else
                    ClearBodyAction();
                _standStation = ActiveStation;
                _standTask = ActiveStation != null ? Crew.CurrentTask : null;
                ActiveOwner = null;
                ActiveStation = null;
                _initialDistance = 0f;
                _workingLogged = false;
                _isTeleported = false;
                _activeLabel = null;
                _hasActiveArrivalRotation = false;
                _arrivalWorldOffset = Vector3.zero;
                _hasExactArrivalPosition = false;
                _lookoutActive = false;
                _lookoutSawLand = false;
                _landAtHandover = null;
                bool shouldDescendFromCrowsNest = _lookoutStationIsCrowsNest
                    && (_lookoutAtCrowsNest || _crowsNestAscentActive)
                    && _visualAgent != null
                    && _visualAgent.VisualRoot;
                if (shouldDescendFromCrowsNest)
                    BeginCrowsNestDescent();
                else
                    ResetLookoutStationState();
                _hasLastLookoutCertaintyGameHour = false;
            }

            internal void Cancel()
            {
                _logicAgent.Stop();
                _poseSync.ClearPoseOverride();
                _poseSync.ClearRotationOverride();
                CrewDebugLog.Debug(Phase, "Concrete positioning cancelled crew='" + Crew.Name + "'");
                LaidFor = null;
                Complete();
                ClearBodyAction();
            }

            private void TickLookout()
            {
                if (Time.time < _nextLookoutDecisionTime)
                    return;

                _nextLookoutDecisionTime = Time.time + 4f;

                bool landVisible = TryGetVisibleLand(out var islandPosition, out var sightedIsland);

                if (landVisible && !_lookoutSawLand)
                {
                    string sightedKey = LookoutVisibility.GetIslandKey(sightedIsland);
                    bool oldNews = _landAtHandover != null && _landAtHandover.Includes(sightedKey);
                    _landAtHandover = null;
                    if (oldNews)
                        CrewDebugLog.Debug(Phase, "lookout land bell skipped: " + sightedKey + " was in sight at the handover");
                    // Moored in port: the land in sight is the port itself, not a landfall. It still counts as seen,
                    // so casting off with it in view doesn't call it either.
                    else if (MooringLocator.IsCurrentBoatMooredFast())
                        CrewDebugLog.Debug(Phase, "lookout land bell skipped: moored");
                    else if (CrewNavigationCoordinator.Instance.TryRingLookoutBell())
                        RoleWatch.LookoutLandBell(sightedKey);
                }
                else if (!landVisible)
                    _landAtHandover?.DropFaded();
                _lookoutSawLand = landVisible;

                if (landVisible)
                {
                    Quaternion facing = GetLocalLookRotationTowardWorld(islandPosition);
                    _activeArrivalRotation = facing;
                    _hasActiveArrivalRotation = true;

                    if (_lookoutHasStation)
                    {
                        ApplyStationLookRotation(facing);
                        return;
                    }

                    if (LocalHorizontalDistance(_logicAgent.CurrentLocalPosition, _lookoutStartLocal) > 0.5f
                        && (!_logicAgent.HasActiveDestination || LocalHorizontalDistance(_logicAgent.LastDestinationLocal, _lookoutStartLocal) > 0.35f))
                    {
                        _workingLogged = false;
                        if (BeginRole(ActiveOwner, _lookoutStartLocal, facing, "lookout visible land"))
                            _lookoutActive = true;
                    }
                    else if (!_logicAgent.HasActiveDestination)
                    {
                        _poseSync.SetRotationOverride(facing);
                    }

                    return;
                }

                if (_logicAgent.HasActiveDestination)
                    return;

                if (_lookoutHasStation)
                {
                    TickStationScanTurn();
                    return;
                }

                if (TryGetRandomDeckLocal(_lookoutRandom, _lookoutStartLocal, out var randomLocal))
                {
                    _workingLogged = false;
                    if (BeginRole(ActiveOwner, randomLocal, _logicAgent.CurrentLocalRotation, "lookout patrol"))
                        _lookoutActive = true;
                }
            }

            private void ConfigureLookoutStation(LookoutStationSaveData station, CrowsNestRoute crowsNestRoute)
            {
                ResetLookoutStationState();
                if (station == null)
                    return;

                _lookoutHasStation = true;
                _lookoutStationIsCrowsNest = crowsNestRoute != null;
                _crowsNestRoute = crowsNestRoute;
                _lookoutStationLocal = ToVector3(station.localPosition);
                _lookoutStationApproachLocal = crowsNestRoute != null
                    ? crowsNestRoute.ApproachLocal
                    : _lookoutStationLocal;
                _lookoutStationRotation = ToQuaternion(station.localEulerAngles);
                _lookoutStartLocal = _lookoutStationApproachLocal;
                _lookoutStartRotation = _lookoutStationRotation;
                _activeArrivalRotation = _lookoutStationRotation;
                _hasActiveArrivalRotation = true;
            }

            private void ResetLookoutStationState()
            {
                _lookoutHasStation = false;
                _lookoutStationIsCrowsNest = false;
                _lookoutAtCrowsNest = false;
                _crowsNestAscentActive = false;
                _crowsNestDescentActive = false;
                _crowsNestRoute = null;
                _crowsNestAscentWaypoints.Clear();
                _crowsNestPath.Clear();
                _hasLookoutScanRotation = false;
                _nextLookoutStationScanTurnTime = 0f;
            }

            private bool TickCrowsNestTransition()
            {
                if (_crowsNestDescentActive)
                {
                    UpdateCrowsNestLerp();
                    return true;
                }

                if (!_lookoutActive || !_lookoutStationIsCrowsNest || ActiveOwner == null)
                    return false;

                if (!_lookoutAtCrowsNest && !_crowsNestAscentActive && _logicAgent.HasArrived)
                    BeginCrowsNestAscent();

                if (_crowsNestAscentActive)
                {
                    UpdateCrowsNestLerp();
                    return true;
                }

                return false;
            }

            // How a crewman gets to a waypoint from the one before: onto or off the rigging, up or down it, or
            // jumping between the top of the rigging and the nest.
            private enum ClimbMove { Step, Climb, Jump }

            private struct ClimbWaypoint
            {
                internal Vector3 Local;
                internal Quaternion Rotation;
                internal ClimbMove MoveIn;
            }

            private const float ClimbStepUpHeight = 0.5f;
            private const float ClimbStepSeconds = 0.6f;
            private const float ClimbJumpSeconds = 0.8f;
            // How high the jump rises above the higher of its two ends.
            private const float ClimbJumpClearance = 0.9f;
            // Where the climb stops, below the nest floor, for the jump up and in.
            private const float ClimbStopBelowStation = 1.0f;
            // The hands reach for the rigging this far above the feet.
            private const float ClimbGripHeight = 1.7f;

            private void BuildCrowsNestAscentWaypoints()
            {
                _crowsNestAscentWaypoints.Clear();
                var route = _crowsNestRoute;
                if (route != null && route.HasRigging)
                {
                    var climb = route.Climb;
                    Quaternion facing = climb.FacingLocal;
                    float mount = climb.AlongAtHeight(_lookoutStationApproachLocal.y + ClimbStepUpHeight);
                    float stop = Mathf.Max(mount, climb.AlongAtHeight(_lookoutStationLocal.y - ClimbStopBelowStation));
                    AddAscentWaypoint(_lookoutStationApproachLocal, facing, ClimbMove.Step);
                    AddAscentWaypoint(climb.FeetAt(mount), facing, ClimbMove.Step);
                    AddAscentWaypoint(climb.FeetAt(stop), facing, ClimbMove.Climb);
                    AddAscentWaypoint(_lookoutStationLocal, _lookoutStationRotation, ClimbMove.Jump);
                    return;
                }

                // No rigging found: rise straight up from the approach spot.
                AddAscentWaypoint(_lookoutStationApproachLocal, _lookoutStationRotation, ClimbMove.Step);
                AddAscentWaypoint(_lookoutStationLocal, _lookoutStationRotation, ClimbMove.Climb);
            }

            private void AddAscentWaypoint(Vector3 local, Quaternion rotation, ClimbMove moveIn)
            {
                _crowsNestAscentWaypoints.Add(new ClimbWaypoint { Local = local, Rotation = rotation, MoveIn = moveIn });
            }

            private void BeginCrowsNestAscent()
            {
                BuildCrowsNestAscentWaypoints();
                _crowsNestPath.Clear();
                _crowsNestPath.AddRange(_crowsNestAscentWaypoints);
                // Set off from where the body is drawn, not where it was meant to stop.
                var start = _crowsNestPath[0];
                start.Local = GetVisualLocalPosition();
                start.Rotation = GetVisualLocalRotation();
                _crowsNestPath[0] = start;
                BeginCrowsNestPath(ascending: true);
                CrewDebugLog.Debug(Phase, "Crew='" + Crew.Name + "' climbing to the crow's nest"
                    + (_crowsNestRoute != null && _crowsNestRoute.HasRigging ? " by '" + _crowsNestRoute.Climb.Name + "'" : ""));
            }

            // Back the way up: from wherever the climber is, through the waypoints already passed.
            private void BeginCrowsNestDescent()
            {
                if (_crowsNestAscentWaypoints.Count < 2)
                    BuildCrowsNestAscentWaypoints();

                int last = _crowsNestAscentWaypoints.Count - 1;
                int from = _crowsNestAscentActive ? Mathf.Clamp(_crowsNestSegment, 0, last - 1) : last - 1;
                _crowsNestPath.Clear();
                _crowsNestPath.Add(new ClimbWaypoint { Local = GetVisualLocalPosition(), Rotation = GetVisualLocalRotation() });
                for (int i = from; i >= 0; i--)
                {
                    var waypoint = _crowsNestAscentWaypoints[i];
                    // Going down a stretch is the same kind of move as coming up it.
                    waypoint.MoveIn = _crowsNestAscentWaypoints[i + 1].MoveIn;
                    _crowsNestPath.Add(waypoint);
                }
                BeginCrowsNestPath(ascending: false);
            }

            private void BeginCrowsNestPath(bool ascending)
            {
                _logicAgent.Stop();
                _crowsNestAscentActive = ascending;
                _crowsNestDescentActive = !ascending;
                StartCrowsNestSegment(0);
            }

            private void StartCrowsNestSegment(int segment)
            {
                _crowsNestSegment = segment;
                _crowsNestSegmentStartTime = Time.time;
                var from = _crowsNestPath[segment];
                var to = _crowsNestPath[segment + 1];
                switch (to.MoveIn)
                {
                    case ClimbMove.Jump:
                        _crowsNestSegmentDuration = ClimbJumpSeconds;
                        break;
                    case ClimbMove.Climb:
                        _crowsNestSegmentDuration = Mathf.Max(0.1f, Vector3.Distance(from.Local, to.Local) / GetCrowsNestClimbSpeed());
                        break;
                    default:
                        _crowsNestSegmentDuration = Mathf.Max(0.1f, Mathf.Min(ClimbStepSeconds, Vector3.Distance(from.Local, to.Local) / 0.5f));
                        break;
                }
            }

            private void UpdateCrowsNestLerp()
            {
                if (_crowsNestPath.Count < 2)
                {
                    FinishCrowsNestPath();
                    return;
                }

                float t = Mathf.Clamp01((Time.time - _crowsNestSegmentStartTime) / _crowsNestSegmentDuration);
                var from = _crowsNestPath[_crowsNestSegment];
                var to = _crowsNestPath[_crowsNestSegment + 1];
                Vector3 localPosition;
                if (to.MoveIn == ClimbMove.Jump)
                {
                    // Steady across, up and over in an arc.
                    float peak = Mathf.Max(from.Local.y, to.Local.y) + ClimbJumpClearance - (from.Local.y + to.Local.y) * 0.5f;
                    localPosition = Vector3.Lerp(from.Local, to.Local, t) + Vector3.up * (4f * peak * t * (1f - t));
                }
                else
                {
                    float eased = to.MoveIn == ClimbMove.Step ? t * t * (3f - 2f * t) : t;
                    localPosition = Vector3.Lerp(from.Local, to.Local, eased);
                }
                Quaternion localRotation = Quaternion.Slerp(from.Rotation, to.Rotation, t);
                _poseSync.SetPoseOverride(localPosition, localRotation);

                if (t < 1f)
                    return;

                if (_crowsNestSegment + 2 < _crowsNestPath.Count)
                {
                    StartCrowsNestSegment(_crowsNestSegment + 1);
                    return;
                }

                FinishCrowsNestPath();
            }

            // Hands on the rigging while stepping onto it or climbing it.
            private bool TryGetClimbGripWorld(out Vector3 gripWorld)
            {
                gripWorld = Vector3.zero;
                if (!(_crowsNestAscentActive || _crowsNestDescentActive) || _crowsNestRoute == null || !_crowsNestRoute.HasRigging
                    || _crowsNestSegment + 1 >= _crowsNestPath.Count || _crowsNestPath[_crowsNestSegment + 1].MoveIn == ClimbMove.Jump)
                    return false;

                var climb = _crowsNestRoute.Climb;
                Vector3 feet = GetVisualLocalPosition();
                // Only once the feet are up off the deck.
                if (feet.y < climb.BottomLocal.y - 0.2f)
                    return false;

                float along = climb.AlongAtHeight(feet.y + ClimbGripHeight);
                gripWorld = _context.WorldBoat.TransformPoint(Vector3.Lerp(climb.BottomLocal, climb.TopLocal, along));
                return true;
            }

            private Transform GetClimbGrip(Vector3 world)
            {
                if (!_climbGrip)
                    _climbGrip = new GameObject("VC_ClimbGrip_" + SafeName(Crew.Name));
                _climbGrip.transform.SetPositionAndRotation(world, _context.WorldBoat.rotation);
                return _climbGrip.transform;
            }

            private void FinishCrowsNestPath()
            {
                if (_crowsNestAscentActive)
                {
                    _lookoutAtCrowsNest = true;
                    _hasLookoutScanRotation = false;
                }
                else
                {
                    _lookoutAtCrowsNest = false;
                    _poseSync.ClearPoseOverride();
                    _poseSync.ClearRotationOverride();
                }

                _crowsNestAscentActive = false;
                _crowsNestDescentActive = false;
            }

            private void TickStationScanTurn()
            {
                if (!_hasLookoutScanRotation)
                {
                    _lookoutScanRotation = GetVisualLocalRotation();
                    _lookoutScanTargetRotation = _lookoutScanRotation;
                    _hasLookoutScanRotation = true;
                }

                if (Time.time >= _nextLookoutStationScanTurnTime)
                {
                    _nextLookoutStationScanTurnTime = Time.time + 10f;
                    float yaw = (float)_lookoutRandom.NextDouble() * 360f;
                    _lookoutScanTargetRotation = Quaternion.Euler(0f, yaw, 0f);
                }

                _lookoutScanRotation = Quaternion.Slerp(_lookoutScanRotation, _lookoutScanTargetRotation, Time.deltaTime * 1.5f);
                ApplyStationLookRotation(_lookoutScanRotation);
            }

            private void ApplyStationLookRotation(Quaternion localRotation)
            {
                _activeArrivalRotation = localRotation;
                _hasActiveArrivalRotation = true;

                if (_lookoutStationIsCrowsNest && _lookoutAtCrowsNest)
                    _poseSync.SetPoseOverride(_lookoutStationLocal, localRotation);
                else
                    _poseSync.SetRotationOverride(localRotation);
            }

            private Vector3 GetVisualLocalPosition()
            {
                return _visualAgent != null && _visualAgent.VisualRoot
                    ? _visualAgent.VisualRoot.transform.localPosition
                    : _logicAgent.CurrentLocalPosition;
            }

            private Quaternion GetVisualLocalRotation()
            {
                return _visualAgent != null && _visualAgent.VisualRoot
                    ? _visualAgent.VisualRoot.transform.localRotation
                    : _logicAgent.CurrentLocalRotation;
            }

            private float GetCrowsNestClimbSpeed()
            {
                return Mathf.Max(0.8f, DexterityToSpeed(Crew.Dexterity) * 0.65f);
            }

            private bool TryGetVisibleLand(out Vector3 islandPosition, out IslandHorizon sightedIsland)
            {
                islandPosition = Vector3.zero;
                sightedIsland = null;
                var tracker = IslandDistanceTracker.instance;
                if (tracker == null || tracker.islands == null || tracker.islands.Count == 0)
                    return false;

                Vector3 from = GetLookoutEyeWorldPosition();
                float deltaGameHours = GetLookoutDeltaGameHours();
                float zoom = VirtualCrewManager.Instance.GetLookoutSpyglassZoom();

                var nearby = tracker.islands
                    .Where(i => i != null)
                    .Select(i => new { Island = i, Distance = Vector3.Distance(ScatteredLand.PositionOf(i, from), from) })
                    .OrderBy(x => x.Distance)
                    .Take(8)
                    .ToList();

                foreach (var item in nearby)
                {
                    bool clearView = TryGetClearView(item.Island, item.Distance, from, zoom, out var visibility);
                    UpdateLookoutCertainty(item.Island, clearView, visibility, deltaGameHours);
                }
                FadeIslandsOutOfScan(nearby.Select(x => x.Island), deltaGameHours);

                // Face (and ring for) the same land the report calls: ignored islands are skipped there too.
                var manager = VirtualCrewManager.Instance;
                foreach (var item in nearby)
                {
                    if (GetLookoutCertainty(item.Island) >= 1f && !manager.IsLookoutIgnored(item.Island))
                    {
                        islandPosition = ScatteredLand.PositionOf(item.Island, from);
                        sightedIsland = item.Island;
                        return true;
                    }
                }

                return false;
            }

            private bool IsLandVisible(IslandHorizon island, float distance)
            {
                if (island == null || distance <= 0f)
                    return false;

                float zoom = VirtualCrewManager.Instance.GetLookoutSpyglassZoom();
                return LookoutVisibility.TryEvaluate(island, GetLookoutEyeWorldPosition(), Crew, zoom, out var result)
                    && result.IsVisible;
            }

            private bool TryGetClearView(IslandHorizon island, float distance, Vector3 observerWorld, float zoom,
                out LookoutVisibilityResult result)
            {
                result = default;
                if (island == null || distance <= 0f)
                    return false;

                return LookoutVisibility.TryEvaluate(island, observerWorld, Crew, zoom, out result)
                    && result.IsVisible;
            }

            internal float GetLookoutCertainty(IslandHorizon island)
            {
                return VirtualCrewManager.Instance.GetLookoutCertainty(island);
            }

            // A clear view gains at Dexterity / 3 per game hour, sped up (up to 200x) the more the island's apparent
            // height exceeds the smallest angle the lookout can see: land right beside the boat is named in seconds.
            private void UpdateLookoutCertainty(IslandHorizon island, bool clearView, LookoutVisibilityResult visibility,
                float deltaGameHours)
            {
                if (island == null || deltaGameHours <= 0f)
                    return;

                float certainty = VirtualCrewManager.Instance.GetLookoutCertainty(island);
                float delta = clearView
                    ? deltaGameHours * Core.LookoutMemory.CertaintyGainPerHour(
                        Crew.Dexterity, visibility.AngleDeg, visibility.ThresholdDeg)
                    : -deltaGameHours;

                VirtualCrewManager.Instance.SetLookoutCertainty(island, certainty + delta);
            }

            // Remembered land outside the scanned (nearest) islands fades as if looked for and not seen. Without this,
            // land that drops out of the nearest few (a long passage, a crowded archipelago, a teleport) kept its
            // certainty for as long as the watch was kept, and the lookout went on reporting it from 100 km away:
            // LookoutMemory.Fade only runs with nobody on watch.
            private static void FadeIslandsOutOfScan(IEnumerable<IslandHorizon> scanned, float deltaGameHours)
            {
                if (deltaGameHours <= 0f)
                    return;
                var memory = VirtualCrewManager.Instance.LookoutMemory;
                var scannedKeys = new HashSet<string>(scanned.Where(i => i != null).Select(LookoutVisibility.GetIslandKey));
                foreach (var kv in memory.CertaintySnapshot())
                    if (!scannedKeys.Contains(kv.Key))
                        memory.SetCertainty(kv.Key, kv.Value - deltaGameHours);
            }

            private float GetLookoutDeltaGameHours()
            {
                float now = GetCurrentGameHour();
                if (!_hasLastLookoutCertaintyGameHour)
                {
                    _lastLookoutCertaintyGameHour = now;
                    _hasLastLookoutCertaintyGameHour = true;
                    return 0f;
                }

                float delta = now - _lastLookoutCertaintyGameHour;
                if (delta < 0f)
                    delta += 24f;

                _lastLookoutCertaintyGameHour = now;
                return Mathf.Clamp(delta, 0f, 24f);
            }

            private static float GetCurrentGameHour()
            {
                return Sun.sun != null
                    ? Sun.sun.globalTime
                    : Time.time / 3600f;
            }

            private Vector3 GetLookoutEyeWorldPosition()
            {
                if (TryGetLookoutEyeWorldPosition(out var eyeWorldPosition))
                    return eyeWorldPosition;

                return _context.WorldBoat.TransformPoint(_lookoutStartLocal + Vector3.up * 1.7f);
            }

            internal bool TryGetLookoutEyeWorldPosition(out Vector3 eyeWorldPosition)
            {
                eyeWorldPosition = Vector3.zero;
                if (_visualAgent == null || !_visualAgent.VisualRoot)
                    return false;

                Transform root = _visualAgent.VisualRoot.transform;
                float topY = root.position.y + 1.7f;
                foreach (var renderer in _visualAgent.VisualRoot.GetComponentsInChildren<Renderer>())
                    if (renderer != null && renderer.bounds.max.y > topY)
                        topY = renderer.bounds.max.y;

                eyeWorldPosition = new Vector3(root.position.x, topY, root.position.z);
                return true;
            }

            private Quaternion GetLocalLookRotationTowardWorld(Vector3 worldPosition)
            {
                Vector3 localTarget = _context.WorldBoat.InverseTransformPoint(worldPosition);
                Vector3 direction = localTarget - _logicAgent.CurrentLocalPosition;
                direction.y = 0f;
                if (direction.sqrMagnitude < 0.001f)
                    direction = Vector3.left;

                return Quaternion.LookRotation(direction.normalized, Vector3.up);
            }

            private bool TryGetRandomDeckLocal(System.Random random, Vector3 fallbackLocal, out Vector3 localPosition)
            {
                localPosition = fallbackLocal;
                if (random == null)
                    return false;

                Bounds bounds = _navMeshProvider.Proxy.Bounds;
                Transform proxyRoot = _navMeshProvider.Proxy.Root.transform;

                for (int i = 0; i < 12; i++)
                {
                    float x = Mathf.Lerp(bounds.min.x, bounds.max.x, (float)random.NextDouble());
                    float z = Mathf.Lerp(bounds.min.z, bounds.max.z, (float)random.NextDouble());
                    Vector3 world = new Vector3(x, bounds.center.y, z);
                    Vector3 candidateLocal = proxyRoot.InverseTransformPoint(world);

                    if (_navMeshProvider.TryGetWorldOnNavMeshQuiet(candidateLocal, 20f, out var hitWorld))
                    {
                        localPosition = _navMeshProvider.WorldToProxyLocal(hitWorld);
                        if (LocalHorizontalDistance(localPosition, _logicAgent.CurrentLocalPosition) > 2f
                            && !Api.CrewDeck.IsReservedLocal(localPosition, 0.4f))
                            return true;
                    }
                }

                return false;
            }

            private const int LowestDeckProbes = 24;
            /// <summary>Floors within this height of the lowest one found count as the lowest deck (a sloping hold).</summary>
            private const float LowestDeckBand = 0.6f;
            /// <summary>
            /// Chance that a crewman already on the lowest deck, with no spot there they can walk to, is moved to
            /// another part of it (a bulkhead the NavMesh doesn't cross) rather than staying put.
            /// </summary>
            private const double LowestDeckHopChance = 0.25;

            /// <summary>
            /// A random spot 2 m or more away on the boat's lowest floor: probes are dropped from the bottom of the
            /// boat, so each finds the lowest floor under it, and only those near the lowest of all are kept (a raised
            /// stern deck has no floor under it, but isn't the lowest deck). Spots the crewman can walk to win. With
            /// none, a crewman on another deck is moved down; one already on the lowest deck (in a compartment the
            /// NavMesh doesn't leave) usually stays put (false), now and then moving to another part of it.
            /// </summary>
            private bool TryGetRandomLowestDeckLocal(System.Random random, out Vector3 localPosition)
            {
                localPosition = _logicAgent.CurrentLocalPosition;
                if (random == null)
                    return false;

                Bounds bounds = _navMeshProvider.Proxy.Bounds;
                Transform proxyRoot = _navMeshProvider.Proxy.Root.transform;
                var candidates = new List<KeyValuePair<Vector3, Vector3>>(); // local, world
                for (int i = 0; i < LowestDeckProbes; i++)
                {
                    float x = Mathf.Lerp(bounds.min.x, bounds.max.x, (float)random.NextDouble());
                    float z = Mathf.Lerp(bounds.min.z, bounds.max.z, (float)random.NextDouble());
                    Vector3 candidateLocal = proxyRoot.InverseTransformPoint(new Vector3(x, bounds.min.y, z));
                    if (_navMeshProvider.TryGetWorldOnNavMeshQuiet(candidateLocal, 20f, out var hitWorld)
                        && !Api.CrewDeck.IsReservedLocal(_navMeshProvider.WorldToProxyLocal(hitWorld), 0.4f))
                        candidates.Add(new KeyValuePair<Vector3, Vector3>(_navMeshProvider.WorldToProxyLocal(hitWorld), hitWorld));
                }
                if (candidates.Count == 0)
                    return false;

                float lowest = candidates.Min(c => c.Key.y);
                Vector3 here = _logicAgent.CurrentLocalPosition;
                var low = candidates
                    .Where(c => c.Key.y <= lowest + LowestDeckBand && LocalHorizontalDistance(c.Key, here) > 2f)
                    .ToList();
                if (low.Count == 0)
                    return false;

                var walkable = low.Where(c => _navMeshProvider.HasCompletePathQuiet(here, c.Value, 1f)).ToList();
                if (walkable.Count == 0 && here.y <= lowest + LowestDeckBand && random.NextDouble() >= LowestDeckHopChance)
                    return false;
                var pool = walkable.Count > 0 ? walkable : low;
                localPosition = pool[random.Next(pool.Count)].Key;
                return true;
            }

            internal void RefreshRestLocation()
            {
                // A new rest location is an order: back to it, and the idle clock starts again.
                ResetDowntime();
                _hasRestLocation = VirtualCrewManager.Instance.TryGetCrewRestLocation(Crew, out _restLocalPosition, out _restLocalRotation);
                if (!_hasRestLocation)
                    return;

                _restStandLocalPosition = GetRestStandLocalPosition();

                if (ActiveOwner == null && !Crew.IsOccupied)
                {
                    if (LocalHorizontalDistance(_logicAgent.CurrentLocalPosition, _restStandLocalPosition) <= 0.35f)
                    {
                        _logicAgent.Stop();
                        _poseSync.SetPoseOverride(_logicAgent.CurrentLocalPosition, _restLocalRotation);
                    }
                    else
                        MoveToRest();
                }
            }

            /// <summary>Walk to the rest spot under <paramref name="owner"/>, staying on that post (the pilot standing aside).</summary>
            internal bool BeginStandAside(object owner)
            {
                RefreshRestLocation();
                return _hasRestLocation
                    && BeginRole(owner, _restStandLocalPosition, _restLocalRotation, "stand aside from the helm");
            }

            internal void StartReturnToRest()
            {
                RefreshRestLocation();
                if (!_hasRestLocation || ActiveOwner != null || Crew.IsOccupied)
                    return;

                _returningToRest = false;
                if (LocalHorizontalDistance(_logicAgent.CurrentLocalPosition, _restStandLocalPosition) <= 0.35f)
                {
                    _logicAgent.Stop();
                    _poseSync.SetPoseOverride(_logicAgent.CurrentLocalPosition, _restLocalRotation);
                }
                else
                {
                    MoveToRest();
                }
            }

            internal void Destroy()
            {
                ReleaseTemporaryItem(null);
                if (_climbGrip)
                    Object.Destroy(_climbGrip);
                _logicAgent.Destroy();
                _visualAgent.Destroy();
                if (!Dockhands.Is(Crew))
                    Api.CrewFigures.Changed(Crew.Id, Api.FigureChange.Removed);
            }

            private void MoveToRest()
            {
                if (!_hasRestLocation || !_navMeshProvider.TryGetWorldOnNavMesh(_restLocalPosition, GetNavMeshSearchDistance(), out var restWorld))
                    return;

                _restStandLocalPosition = _navMeshProvider.WorldToProxyLocal(restWorld);
                _returningToRest = true;
                _poseSync.ClearPoseOverride();
                _poseSync.ClearRotationOverride();
                _logicAgent.SetDestination(restWorld, _restStandLocalPosition, teleportIfUnreachable: true, unreachableTeleportDelay: GetPositioningDelay());
                CrewDebugLog.Debug(Phase, "Returning crew='" + Crew.Name + "' to rest location.");
            }

            private Vector3 GetRestStandLocalPosition()
            {
                if (_navMeshProvider.TryGetWorldOnNavMeshQuiet(_restLocalPosition, GetNavMeshSearchDistance(), out var restWorld))
                    return _navMeshProvider.WorldToProxyLocal(restWorld);

                return _restLocalPosition;
            }

            private float GetNavMeshSearchDistance()
            {
                var proxy = _navMeshProvider.Proxy;
                if (proxy == null || !proxy.IsValid)
                    return 12f;

                return Mathf.Max(12f, proxy.Bounds.size.y + 2f);
            }

            private float GetPositioningDelay()
            {
                return Mathf.Max(0f, 7f - Crew.Dexterity);
            }

            private static float LocalHorizontalDistance(Vector3 a, Vector3 b)
            {
                a.y = 0f;
                b.y = 0f;
                return Vector3.Distance(a, b);
            }
        }
    }
}
