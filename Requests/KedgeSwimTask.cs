using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The deckhand who takes the anchor out (docs/Kedging.md, section 5): to the bow, the anchor into their hands, over the
    /// side, out to the spot, the anchor let go, and back aboard by a mooring cleat. They let go when
    /// <see cref="KedgeOperation"/> says the spot or the rope's end is reached, and swim back with the anchor when it is
    /// called off. Once they have the anchor no other work takes them: they always come back aboard first.
    /// </summary>
    public sealed class KedgeSwimTask : CrewTask
    {
        internal enum Step { ToBow, Taking, OverSide, Out, Back, Climbing }

        private const float LongestWalkSeconds = 30f;
        private const float TakeSeconds = 0.8f;
        private const float LeapSeconds = 0.9f, LeapArc = 0.8f;
        private const float ClimbSeconds = 1.1f, ClimbArc = 1.2f;
        /// <summary>Feet this far below the surface: head and shoulders out.</summary>
        private const float SwimmingDepth = 1.35f;
        /// <summary>After this long swimming back, any cleat on either side will do.</summary>
        private const float AnyCleatAfter = 60f;
        // Nobody swims for ever: they let go where they are, and later are simply back aboard.
        private const float LongestOut = 240f, LongestBack = 240f;
        private const float TurnRate = 4f;

        private readonly KedgeOperation _operation;
        private readonly WaveSampler _waves = new WaveSampler();
        private bool _concretePositioning;
        private float _positioningStart, _stepStart;
        private Vector3 _standLocal, _climbFromLocal;
        // In the shifting world's own space, so a shift of the origin carries it along.
        private Vector3 _swimmer;
        private Quaternion _facing = Quaternion.identity;
        private Vector3 _velocity;
        private KedgeSurvey.Landing? _landing;
        private bool _anyCleat, _climbed;
        private CrewTaskResult? _ending;

        internal KedgeSwimTask(KedgeOperation operation)
        {
            _operation = operation;
        }

        internal Step At { get; private set; }
        internal bool InWater => At == Step.Out || At == Step.Back;
        internal Vector3 SwimmerWorld => KedgeOperation.FromShifting(_swimmer);
        public Crewman AssignedCrewman => Assigned.Count > 0 ? Assigned[0] as Crewman : null;
        private KedgeSurvey Survey => _operation.Survey;

        public override string Label => "Kedge the Anchor Out";
        public override int Priority => SailWorkTask.PrioritySailWork;
        public override bool Preemptible => At == Step.ToBow;
        /// <summary>The winch and the rope are theirs until the anchor has been let go.</summary>
        public override IEnumerable<object> Claims => _operation.AnchorIsOut || !Survey.Winch ? base.Claims : new object[] { Survey.Winch };
        public override IEnumerable<object> Dimensions => _operation.AnchorIsOut ? base.Dimensions : SailDimension.Of(Survey.Winch);
        public override bool Replaceable => At == Step.ToBow;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && !Dockhands.Is(c) && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && Survey.Winch ? CrewNavigationCoordinator.Instance.EstimateDistanceToWinch(c, Survey.Winch) : float.MaxValue;

        public override string StatusText
        {
            get
            {
                if (Status == CrewTaskStatus.Open)
                    return null;
                switch (At)
                {
                    case Step.ToBow: return "going to the bow";
                    case Step.Taking: return "taking the anchor";
                    case Step.OverSide: return "over the side";
                    case Step.Out: return "swimming out (" + KedgeSurvey.Flat(SwimmerWorld, _operation.SpotWorld).ToString("0") + " m to go)";
                    case Step.Back: return _operation.Carrying ? "bringing the anchor back" : "swimming back";
                    default: return "climbing aboard";
                }
            }
        }

        private float SwimSpeed => 1f + 0.06f * (AssignedCrewman != null ? AssignedCrewman.Dexterity : 3);

        // ------------------------------------------------------------------ to the bow

        protected override void OnBegin()
        {
            _positioningStart = Time.time;
            _operation.SwimmerSent(AssignedCrewman);
            Survey.TryFindBowStand(out _standLocal);
            Vector3 outboard = Survey.WorldBoat.InverseTransformPoint(Survey.StowPoint) - _standLocal;
            outboard.y = 0f;
            _concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(this, AssignedCrewman, _standLocal,
                outboard.sqrMagnitude > 0.01f ? Quaternion.LookRotation(outboard.normalized, Vector3.up) : Quaternion.identity, "fetching the anchor");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Positioning)
                return;
            var navigation = CrewNavigationCoordinator.Instance;
            float waited = Time.time - _positioningStart;
            bool arrived = _concretePositioning ? navigation.IsPositioningComplete(this) || waited >= LongestWalkSeconds : waited >= 6f;
            if (!arrived)
                return;
            if (!_concretePositioning || !navigation.TryGetOwnerWorldPose(this, out var at, out var rotation))
            {
                // No body to send: the anchor is out there after a while, as other work gets done without one.
                _operation.PutOut(AssignedCrewman);
                Finish(new CrewTaskResult(CrewTaskOutcome.Completed, "no body to swim it out"));
                return;
            }
            _standLocal = Survey.WorldBoat.InverseTransformPoint(at);
            _facing = KedgeOperation.Level(rotation);
            StartWorking();
            Enter(Step.Taking);
            _operation.TakeAnchor();
        }

        private void Enter(Step step)
        {
            At = step;
            _stepStart = Time.time;
            _velocity = Vector3.zero;
            CrewDebugLog.Debug(KedgeOperation.LogPhase, (AssignedCrewman != null ? AssignedCrewman.Name : "?") + ": " + step);
        }

        // ------------------------------------------------------------------ every frame

        protected override void OnFrame(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Working)
                return;
            if (!Survey.Valid || CrewBoatContextResolver.GetActiveTopBoat() != Survey.TopBoat)
            {
                Abort("the vessel is gone");
                return;
            }
            float dt = (float)dtSeconds, t = Time.time - _stepStart;
            switch (At)
            {
                case Step.Taking: TickTaking(t); break;
                case Step.OverSide: TickOverSide(t, dt); break;
                case Step.Out: TickOut(t, dt); break;
                case Step.Back: TickBack(t, dt); break;
                case Step.Climbing: TickClimbing(t, dt); break;
            }
        }

        private void TickTaking(float t)
        {
            float reach = Mathf.SmoothStep(0f, 1f, (t - 0.1f) / TakeSeconds);
            _operation.Carry(Arc(Survey.StowPoint, InHands(Survey.WorldBoat.TransformPoint(_standLocal)), reach, 0.4f), reach >= 1f ? this : null);
            if (_operation.CalledOff)
            {
                _operation.StowAnchor();
                Done("called off");
            }
            else if (t > TakeSeconds + 0.4f)
                Enter(Step.OverSide);
        }

        private void TickOverSide(float t, float dt)
        {
            Vector3 from = Survey.WorldBoat.TransformPoint(_standLocal), to = Survey.WaterEntry(_operation.SpotWorld);
            to.y = _waves.Height(to) - SwimmingDepth;
            Face(to - from, dt);
            Vector3 feet = Arc(from, to, t / LeapSeconds, LeapArc);
            Pose(feet, false);
            _operation.Carry(InHands(feet), this);
            if (t < LeapSeconds)
                return;
            _swimmer = KedgeOperation.ToShifting(to);
            Enter(Step.Out);
        }

        private void TickOut(float t, float dt)
        {
            // Let go already when All Stop or a man overboard had them drop it where they were.
            if (!_operation.CalledOff && _operation.InHand)
            {
                bool there = Swim(_operation.SpotWorld, dt);
                Pose(SwimmerWorld, true);
                _operation.Carry(UnderSwimmer(), null);
                if (!there && t <= LongestOut && !_operation.OutOfRope(SwimmerWorld))
                    return;
                // Out of rope too near to haul on, the operation calls it off instead and they bring the anchor back.
                _operation.ReachedSpot(SwimmerWorld, AssignedCrewman);
            }
            Enter(Step.Back);
        }

        private void TickBack(float t, float dt)
        {
            if (_operation.Carrying)
            {
                bool home = Swim(Survey.WaterEntry(SwimmerWorld), dt);
                _operation.Carry(UnderSwimmer(), null);
                if (home || t > LongestBack)
                {
                    _operation.StowAnchor();
                    Enter(Step.Back);
                }
                Pose(SwimmerWorld, true);
                return;
            }

            if (!_landing.HasValue || (!_anyCleat && t > AnyCleatAfter))
            {
                _anyCleat = t > AnyCleatAfter;
                if (Survey.TryFindLanding(SwimmerWorld, _anyCleat, out var found))
                    _landing = found;
            }
            if (!_landing.HasValue || t > LongestBack)
            {
                Done("back aboard (no way up the side)");
                return;
            }
            if (Swim(Survey.WorldBoat.TransformPoint(_landing.Value.Water), dt))
                BeginClimb();
            else
                Pose(SwimmerWorld, true);
        }

        // Their walking agent has waited at the bow: it goes to where they come aboard, and they walk on from there.
        private void BeginClimb()
        {
            var navigation = CrewNavigationCoordinator.Instance;
            Vector3 from = SwimmerWorld;
            _climbFromLocal = Survey.WorldBoat.InverseTransformPoint(from);
            Vector3 inboard = _landing.Value.Deck - _climbFromLocal;
            inboard.y = 0f;
            navigation.Complete(this);
            if (!navigation.TryBeginBoarding(this, AssignedCrewman, _landing.Value.Deck,
                    Quaternion.LookRotation(inboard.normalized, Vector3.up), from, _facing))
            {
                Done("back aboard");
                return;
            }
            Enter(Step.Climbing);
        }

        private void TickClimbing(float t, float dt)
        {
            Vector3 from = Survey.WorldBoat.TransformPoint(_climbFromLocal), to = Survey.WorldBoat.TransformPoint(_landing.Value.Deck);
            Face(to - from, dt);
            Pose(Arc(from, to, t / ClimbSeconds, ClimbArc), false);
            if (t < ClimbSeconds)
                return;
            _climbed = true;
            Done("back aboard");
        }

        /// <summary>One frame's swim toward a spot, round the hull if she is in the way. True when there.</summary>
        private bool Swim(Vector3 goalWorld, float dt)
        {
            var boat = Survey.WorldBoat;
            Vector3 at = boat.InverseTransformPoint(SwimmerWorld), goal = boat.InverseTransformPoint(goalWorld);
            var box = Survey.Hull.Grown(KedgeSurvey.HullMargin);
            float x = at.x, z = at.z;
            // She may have come up on them.
            SwimCourse.KeepOut(box, ref x, ref z);
            SwimCourse.Aim(box, x, z, goal.x, goal.z, out float aimX, out float aimZ);
            Vector3 here = boat.TransformPoint(new Vector3(x, at.y, z)), aim = boat.TransformPoint(new Vector3(aimX, at.y, aimZ));
            Vector3 way = aim - here;
            way.y = 0f;
            Vector3 next = here + Vector3.ClampMagnitude(way, SwimSpeed * dt);
            next.y = _waves.Height(next) - SwimmingDepth;
            _velocity = way.sqrMagnitude > 0.01f ? way.normalized * SwimSpeed : Vector3.zero;
            Face(way, dt);
            _swimmer = KedgeOperation.ToShifting(next);
            return KedgeSurvey.Flat(next, goalWorld) < 0.35f;
        }

        private void Face(Vector3 way, float dt)
        {
            way.y = 0f;
            if (way.sqrMagnitude > 0.01f)
                _facing = Quaternion.Slerp(_facing, Quaternion.LookRotation(way.normalized, Vector3.up), 1f - Mathf.Exp(-TurnRate * dt));
        }

        // Feet at a spot, upright. Swimming, the animated body lies along its way itself; a body that can't is laid prone.
        private void Pose(Vector3 feet, bool swimming)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            Quaternion rotation = _facing;
            if (swimming)
            {
                var body = navigation.TryGetCrewBody(AssignedCrewman);
                if (body == null || !body.SetSwimming(_velocity))
                {
                    Vector3 ahead = _facing * Vector3.forward;
                    feet += Vector3.up * (SwimmingDepth - 0.25f + 0.05f * Mathf.Sin(Time.time * 2.5f)) - ahead * 1.4f;
                    rotation = Quaternion.LookRotation(Vector3.down, ahead);
                }
            }
            navigation.TrySetPoseOverrideWorld(this, feet, rotation);
        }

        private Vector3 InHands(Vector3 feet) => feet + _facing * new Vector3(0f, 1f, 0.5f);

        private Vector3 UnderSwimmer() => SwimmerWorld + _facing * Vector3.forward * 0.2f + Vector3.up * (SwimmingDepth - 0.9f);

        private static Vector3 Arc(Vector3 from, Vector3 to, float t, float height)
        {
            t = Mathf.Clamp01(t);
            return Vector3.Lerp(from, to, t) + Vector3.up * (Mathf.Sin(t * Mathf.PI) * height);
        }

        // ------------------------------------------------------------------ ending

        private void Done(string how) => Finish(_ending ?? new CrewTaskResult(CrewTaskOutcome.Completed, how));

        // The order withdrawn: from the water they still have to come back. Fired or gone, the task ends where it is.
        protected override void OnCancel(CrewTaskResult why)
        {
            if (why.Outcome != CrewTaskOutcome.Cancelled || Status != CrewTaskStatus.Working)
            {
                Finish(why);
                return;
            }
            _ending = why;
            // With the anchor down they are on their way back already, and the haul goes on.
            if (!_operation.AnchorIsOut)
                _operation.Stop(why.Reason ?? "called off");
        }

        /// <summary>The kedge is ended outright (another vessel, loading): aboard at once, wherever they were.</summary>
        internal void Abort(string reason) => Finish(CrewTaskResult.Abandoned(reason));

        protected override void OnFinished()
        {
            var navigation = CrewNavigationCoordinator.Instance;
            // Landed: released where they stand, they walk on to their rest spot. Cut short: back to their agent on deck.
            if (_climbed)
                navigation.Complete(this);
            else
                navigation.Cancel(this);
            _concretePositioning = false;
            _operation.SwimmerGone(this);
        }
    }
}
