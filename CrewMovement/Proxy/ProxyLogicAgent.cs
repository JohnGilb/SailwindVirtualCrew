using UnityEngine;
using UnityEngine.AI;

namespace SailwindVirtualCrew
{
    internal sealed class ProxyLogicAgent
    {
        private const string Phase = "NavAgent";
        private readonly GameObject _root;
        private readonly NavMeshAgent _agent;
        private readonly Transform _proxyRoot;
        private readonly ProxyStairways _stairways;
        private Vector3 _lastDestinationLocal;
        private Vector3 _lastDestinationWorld;
        private bool _hasDestination;
        private bool _arrivalLogged;
        private bool _pathReadyLogged;
        private bool _teleportIfUnreachable;
        private bool _pendingUnreachableTeleport;
        private string _pendingTeleportReason;
        private float _unreachableTeleportDelay;
        private float _unreachableTeleportStartTime;
        private float _unreachableTeleportAtTime;
        private float _nextProgressLogTime;
        private Vector3 _stallFrom;
        private float _stallSince;

        internal ProxyLogicAgent(Transform proxyRoot, Vector3 startWorld, string objectName = "VC_LogicAgent_Test", ProxyStairways stairways = null)
        {
            _stairways = stairways;
            _proxyRoot = proxyRoot;
            _root = new GameObject(objectName);
            _root.transform.position = startWorld;
            _root.transform.rotation = Quaternion.identity;
            _root.layer = 2;

            _agent = _root.AddComponent<NavMeshAgent>();
            _agent.radius = 0.18f;
            _agent.height = 1.7f;
            _agent.speed = 1.6f;
            _agent.acceleration = 6f;
            _agent.angularSpeed = 360f;
            _agent.stoppingDistance = 0.15f;
            _agent.autoBraking = true;
            _agent.obstacleAvoidanceType = ObstacleAvoidanceType.NoObstacleAvoidance;
            _agent.Warp(startWorld);

            CrewDebugLog.Debug(Phase, "Agent placed on navmesh=" + _agent.isOnNavMesh);
            DumpState();
        }

        internal bool IsValid => _root && _agent;

        // The NavMesh is a simplified surface that sits a few centimetres above the deck, and further off where the deck
        // curves. A foot-sized ball is dropped from this far above it to this far below to find the deck itself.
        private const float FootReach = 0.35f;
        private const float FootRadius = 0.08f;
        // How fast the feet settle to a new height (per second), so stair treads and ledges don't jerk the body.
        private const float FootSettleRate = 12f;
        // Moving further than this between frames is a teleport: the feet are put on the deck at once.
        private const float FootSnapDistance = 0.5f;

        /// <summary>Harness: leave the feet on the NavMesh, to compare.</summary>
        internal static bool FeetOnNavMesh;

        // Standing still, the deck underfoot is looked for again only this often (it changes when a hatch or part does).
        private const float FootRecheckSeconds = 0.5f;
        private const float FootStillDistance = 0.005f;

        private Vector3 _footFrom;
        private Vector3 _footCastAt;
        private float _footCastOffset;
        private float _footCastUntil = float.MinValue;
        private float _footOffset;
        private int _footFrame = -1;

        /// <summary>Where the crewman stands (boat-local), with their feet on the deck rather than on the NavMesh.</summary>
        internal Vector3 CurrentLocalPosition
        {
            get
            {
                Vector3 local = CurrentLocalPositionInternal();
                if (FeetOnNavMesh)
                    return local;

                float moved = (local - _footFrom).sqrMagnitude;
                bool first = _footFrame < 0;
                if (first || Time.frameCount != _footFrame || moved > FootSnapDistance * FootSnapDistance)
                {
                    float target = DeckOffset(local);
                    _footOffset = first || moved > FootSnapDistance * FootSnapDistance
                        ? target
                        : Mathf.Lerp(_footOffset, target, 1f - Mathf.Exp(-FootSettleRate * Time.deltaTime));
                    _footFrom = local;
                    _footFrame = Time.frameCount;
                }
                local.y += _footOffset;
                return local;
            }
        }

        private float DeckOffset(Vector3 local)
        {
            // On steps the NavMesh leaves out, the agent crosses in a straight line: stand where a body rests instead.
            if (OnStairs(local, out float stand, out _))
            {
                _footCastUntil = float.MinValue;
                return stand - local.y;
            }

            float now = Time.unscaledTime;
            if (now < _footCastUntil && (local - _footCastAt).sqrMagnitude < FootStillDistance * FootStillDistance)
                return _footCastOffset;

            _footCastAt = local;
            _footCastOffset = OnDeck(local).y - local.y;
            // Spread a little, so a crew who all stopped together don't all look in the same frame.
            _footCastUntil = now + FootRecheckSeconds * Random.Range(0.8f, 1.2f);
            return _footCastOffset;
        }

        private bool OnStairs(Vector3 local, out float height, out Vector3 direction)
        {
            height = 0f;
            direction = Vector3.zero;
            return _stairways != null && IsValid && _agent.isOnOffMeshLink && _stairways.TryStand(local, out height, out direction);
        }

        /// <summary>A NavMesh position moved up or down onto the deck; unchanged where no deck is within reach.</summary>
        internal Vector3 OnDeck(Vector3 local)
        {
            if (!_proxyRoot || FeetOnNavMesh)
                return local;

            Vector3 origin = _proxyRoot.TransformPoint(local) + Vector3.up * (FootReach + FootRadius);
            if (Physics.SphereCast(origin, FootRadius, Vector3.down, out var hit, FootReach * 2f,
                    1 << _proxyRoot.gameObject.layer, QueryTriggerInteraction.Ignore))
                local.y += FootReach - hit.distance;
            return local;
        }

        // How far inside the NavMesh's edge a destination is kept.
        private const float EdgeInset = 0.06f;
        // A path that ends further than this from the destination leads somewhere else, such as the deck below.
        private const float WrongEndDistance = 0.5f;
        // Moving less than StallDistance in StallSeconds, short of the destination, is a walk that will never finish.
        private const float StallSeconds = 3f;
        private const float StallDistance = 0.05f;

        /// <summary>
        /// Moves a point right on the NavMesh's edge slightly inside it. Work spots are projected onto the NavMesh, which
        /// often leaves them a hair outside its edge, and the agent could then take the deck underneath as its destination.
        /// </summary>
        private static Vector3 InsideEdge(Vector3 world)
        {
            Vector3 inward = Vector3.zero;
            bool atEdge = false;
            for (int i = 0; i < 8; i++)
            {
                Vector3 step = Quaternion.Euler(0f, 45f * i, 0f) * Vector3.forward * EdgeInset;
                if (OnSurface(world + step, out _))
                    inward += step;
                else
                    atEdge = true;
            }

            if (!atEdge || inward.sqrMagnitude < 1e-6f)
                return world;

            return OnSurface(world + inward.normalized * EdgeInset, out var inside) ? inside : world;
        }

        // Whether the NavMesh is directly above or below the point, on the same deck.
        private static bool OnSurface(Vector3 point, out Vector3 surface)
        {
            bool found = NavMesh.SamplePosition(point, out var hit, 0.1f, NavMesh.AllAreas);
            surface = hit.position;
            float dx = surface.x - point.x, dz = surface.z - point.z;
            return found && dx * dx + dz * dz < 0.005f * 0.005f;
        }

        internal bool HasArrived => _hasDestination && _arrivalLogged;
        internal bool HasDestination => _hasDestination;
        internal bool HasActiveDestination => _hasDestination && !_arrivalLogged;
        internal Vector3 LastDestinationLocal => _lastDestinationLocal;
        internal bool HasPendingUnreachableTeleport => _pendingUnreachableTeleport;

        internal Quaternion CurrentLocalRotation
        {
            get
            {
                Vector3 localForward = _proxyRoot ? _proxyRoot.InverseTransformDirection(_root.transform.forward) : _root.transform.forward;
                if (_agent.velocity.sqrMagnitude > 0.01f)
                    localForward = _proxyRoot ? _proxyRoot.InverseTransformDirection(_agent.velocity.normalized) : _agent.velocity.normalized;

                if (OnStairs(CurrentLocalPositionInternal(), out _, out var steps))
                {
                    // The link's end is the one being walked to, whichever way it was laid.
                    Vector3 ahead = _agent.currentOffMeshLinkData.endPos - _root.transform.position;
                    bool forward = Vector3.Dot(_proxyRoot.InverseTransformDirection(ahead), steps) >= 0f;
                    localForward = forward ? steps : -steps;
                }

                localForward.y = 0f;
                if (localForward.sqrMagnitude < 0.001f)
                    localForward = Vector3.forward;

                return Quaternion.LookRotation(localForward.normalized, Vector3.up);
            }
        }

        internal void SetDestination(Vector3 destinationWorld, Vector3 destinationLocal, bool teleportIfUnreachable = false, float unreachableTeleportDelay = 0f)
        {
            if (!IsValid)
            {
                CrewDebugLog.Debug(Phase, "Logic agent does not exist.");
                return;
            }

            destinationWorld = InsideEdge(destinationWorld);
            _stallFrom = _root.transform.position;
            _stallSince = Time.time;
            _lastDestinationLocal = destinationLocal;
            _lastDestinationWorld = destinationWorld;
            _hasDestination = true;
            _arrivalLogged = false;
            _pathReadyLogged = false;
            _teleportIfUnreachable = teleportIfUnreachable;
            _pendingUnreachableTeleport = false;
            _pendingTeleportReason = null;
            _unreachableTeleportDelay = Mathf.Max(0f, unreachableTeleportDelay);
            _unreachableTeleportStartTime = 0f;
            _unreachableTeleportAtTime = 0f;
            _nextProgressLogTime = Time.time + 2f;

            bool destinationSet = _agent.SetDestination(destinationWorld);
            CrewDebugLog.Debug(Phase,
                "Destination set local=" + Format(destinationLocal)
                + " success=" + destinationSet
                + " teleportIfUnreachable=" + teleportIfUnreachable
                + " unreachableTeleportDelay=" + _unreachableTeleportDelay.ToString("0.000"));
            if (!destinationSet && _teleportIfUnreachable)
                ScheduleUnreachableTeleport("SetDestination failed");
            DumpState();
        }

        // Steps the NavMesh leaves out are a steep link that the agent would cross at its full speed, twice what a walk down them
        // covers over the ground: the body then plunges, which Sailwind Player Model shows as a fall, arms out.
        private const float StairsSpeedShare = 0.5f;
        private float _speed;

        private void ApplySpeed()
        {
            if (!IsValid || _speed <= 0f)
                return;
            float speed = _agent.isOnOffMeshLink ? _speed * StairsSpeedShare : _speed;
            if (_agent.speed != speed)
                _agent.speed = speed;
        }

        internal void Tick()
        {
            ApplySpeed();
            if (!IsValid || !_hasDestination || _arrivalLogged)
                return;

            if (_pendingUnreachableTeleport)
            {
                if (Time.time >= _unreachableTeleportAtTime)
                    TeleportToDestination(_pendingTeleportReason);
                else if (Time.time >= _nextProgressLogTime)
                {
                    _nextProgressLogTime = Time.time + 3f;
                    CrewDebugLog.Debug(Phase,
                        "Waiting to teleport unreachable agent; remaining="
                        + Mathf.Max(0f, _unreachableTeleportAtTime - Time.time).ToString("0.000")
                        + " local=" + Format(CurrentLocalPosition));
                }
                return;
            }

            float directDistance = Vector3.Distance(_root.transform.position, _lastDestinationWorld);

            if (!_agent.pathPending && !_pathReadyLogged)
            {
                _pathReadyLogged = true;
                CrewDebugLog.Debug(Phase,
                    "Agent path ready; status=" + _agent.pathStatus
                    + " hasPath=" + _agent.hasPath
                    + " directDistance=" + directDistance.ToString("0.000")
                    + " local=" + Format(CurrentLocalPosition));

                if (_teleportIfUnreachable && _agent.pathStatus != NavMeshPathStatus.PathComplete)
                {
                    ScheduleUnreachableTeleport("pathStatus=" + _agent.pathStatus + " hasPath=" + _agent.hasPath);
                    return;
                }

                if (_teleportIfUnreachable && _agent.hasPath
                    && Vector3.Distance(_agent.pathEndPosition, _lastDestinationWorld) > WrongEndDistance)
                {
                    ScheduleUnreachableTeleport("path ends off target");
                    return;
                }
            }

            if (!_agent.pathPending && directDistance <= _agent.stoppingDistance + 0.12f)
            {
                _arrivalLogged = true;
                CrewDebugLog.Debug(Phase,
                    "Agent arrived; final local=" + Format(CurrentLocalPosition)
                    + " directDistance=" + directDistance.ToString("0.000"));
                return;
            }

            if (_agent.pathPending || Vector3.Distance(_root.transform.position, _stallFrom) > StallDistance)
            {
                _stallFrom = _root.transform.position;
                _stallSince = Time.time;
            }
            else if (_teleportIfUnreachable && Time.time - _stallSince > StallSeconds)
            {
                ScheduleUnreachableTeleport("stalled");
                return;
            }

            if (!_agent.pathPending && Time.time >= _nextProgressLogTime)
            {
                _nextProgressLogTime = Time.time + 3f;
                CrewDebugLog.Debug(Phase,
                    "Agent moving; directDistance=" + directDistance.ToString("0.000")
                    + " velocity=" + Format(_agent.velocity)
                    + " local=" + Format(CurrentLocalPosition));
            }
        }

        internal void DumpState()
        {
            if (!IsValid)
            {
                CrewDebugLog.Debug(Phase, "Logic agent does not exist.");
                return;
            }

            CrewDebugLog.Debug(Phase,
                "Agent state isOnNavMesh=" + _agent.isOnNavMesh
                + " hasPath=" + _agent.hasPath
                + " pathPending=" + _agent.pathPending
                + " status=" + _agent.pathStatus
                + " remainingDistance=" + _agent.remainingDistance.ToString("0.000")
                + " directDistance=" + GetDirectDistanceText()
                + " velocity=" + Format(_agent.velocity)
                + " local=" + Format(CurrentLocalPositionInternal())
                + (_pendingUnreachableTeleport ? " pendingTeleportRemaining=" + Mathf.Max(0f, _unreachableTeleportAtTime - Time.time).ToString("0.000") : "")
                + (_hasDestination ? " destinationLocal=" + Format(_lastDestinationLocal) : ""));
        }

        internal float GetPendingUnreachableTeleportProgress()
        {
            if (!_pendingUnreachableTeleport)
                return 0f;

            if (_unreachableTeleportDelay <= 0f)
                return 0f;

            return Mathf.Clamp01(1f - (Time.time - _unreachableTeleportStartTime) / _unreachableTeleportDelay) * 100f;
        }

        internal void SetSpeed(float speed)
        {
            _speed = speed;
            ApplySpeed();
        }

        internal void Stop()
        {
            if (!IsValid)
                return;

            _agent.ResetPath();
            _hasDestination = false;
            _arrivalLogged = false;
            _pathReadyLogged = false;
            _teleportIfUnreachable = false;
            _pendingUnreachableTeleport = false;
            _pendingTeleportReason = null;
            CrewDebugLog.Debug(Phase, "Agent stopped.");
        }

        internal void WarpToLocal(Vector3 localPosition, Quaternion localRotation)
        {
            if (!IsValid || !_proxyRoot)
                return;

            Vector3 worldPosition = _proxyRoot.TransformPoint(localPosition);
            _agent.Warp(worldPosition);
            _root.transform.rotation = _proxyRoot.rotation * localRotation;
            _hasDestination = false;
            _arrivalLogged = false;
            _pathReadyLogged = false;
            _teleportIfUnreachable = false;
            _pendingUnreachableTeleport = false;
            _pendingTeleportReason = null;
        }

        internal void Destroy()
        {
            if (_root)
                Object.Destroy(_root);
        }

        private Vector3 CurrentLocalPositionInternal()
        {
            return _proxyRoot ? _proxyRoot.InverseTransformPoint(_root.transform.position) : _root.transform.position;
        }

        private void ScheduleUnreachableTeleport(string reason)
        {
            _agent.ResetPath();
            _pendingUnreachableTeleport = true;
            _pendingTeleportReason = reason;
            _unreachableTeleportStartTime = Time.time;
            _unreachableTeleportAtTime = Time.time + _unreachableTeleportDelay;
            _pathReadyLogged = true;

            CrewDebugLog.Debug(Phase,
                "Scheduled teleport to unreachable destination reason='" + reason
                + "' delay=" + _unreachableTeleportDelay.ToString("0.000")
                + " destinationLocal=" + Format(_lastDestinationLocal));

            if (_unreachableTeleportDelay <= 0f)
                TeleportToDestination(reason);
        }

        private void TeleportToDestination(string reason)
        {
            if (!IsValid)
                return;

            _agent.ResetPath();
            _agent.Warp(_lastDestinationWorld);
            _hasDestination = true;
            _arrivalLogged = true;
            _pathReadyLogged = true;
            _teleportIfUnreachable = false;
            _pendingUnreachableTeleport = false;
            _pendingTeleportReason = null;
            CrewDebugLog.Debug(Phase,
                "Teleported agent to unreachable destination reason='" + reason
                + "' destinationLocal=" + Format(_lastDestinationLocal)
                + " finalLocal=" + Format(CurrentLocalPositionInternal()));
        }

        private string GetDirectDistanceText()
        {
            if (!_hasDestination)
                return "n/a";

            return Vector3.Distance(_root.transform.position, _lastDestinationWorld).ToString("0.000");
        }

        private static string Format(Vector3 value)
        {
            return "(" + value.x.ToString("0.000") + ", " + value.y.ToString("0.000") + ", " + value.z.ToString("0.000") + ")";
        }
    }
}
