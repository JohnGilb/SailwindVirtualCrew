using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A deckhand on the man-overboard line: walk to its cleat, then throw, pay out and haul in for
    /// <see cref="ManOverboardRescue"/>, which owns the line itself. Ends when the rescue releases it (the Captain is
    /// aboard, or the lone deckhand is needed to stop the ship). Ranks above all other deck work.
    /// </summary>
    public sealed class OverboardLineTask : CrewTask
    {
        internal const int PriorityRescueLine = 110;
        private const float PositioningGraceSeconds = 6f;

        public PickupableBoatMooringRope Rope { get; }
        public MooringSide Side { get; }
        public Crewman AssignedCrewman => Assigned.Count > 0 ? Assigned[0] as Crewman : null;

        public override string Label => "Rescue line (" + Side + ")";
        public override int Priority => PriorityRescueLine;
        public override System.Collections.Generic.IEnumerable<object> Claims => new object[] { Rope };
        public override string StatusText => ManOverboardRescue.StatusText();

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override double EstimateCost(ICrewMember member)
        {
            if (!(member is Crewman c) || !TryGetCleatLocal(out var local))
                return float.MaxValue;
            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(c, local);
        }

        private bool concretePositioning;
        private float positioningStartTime;
        private float positioningTimeTotal;

        public OverboardLineTask(PickupableBoatMooringRope rope, MooringSide side)
        {
            Rope = rope;
            Side = side;
        }

        private bool TryGetCleatLocal(out Vector3 local)
        {
            local = Vector3.zero;
            if (!MooringLocator.TryFindRope(Rope, out var info))
                return false;
            local = info.AnchorLocal;
            return true;
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            positioningStartTime = Time.time;
            positioningTimeTotal = Mathf.Max(0f, 7f - crewman.Dexterity);
            if (!TryGetCleatLocal(out var local))
            {
                Fail("rescue line not found");
                return;
            }
            concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                this, crewman, local, OutboardRotation(local), "tending the rescue line");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status != CrewTaskStatus.Positioning)
                return;
            bool arrived = concretePositioning
                ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                : Time.time >= positioningStartTime + positioningTimeTotal;
            if (arrived || Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds)
                StartWorking();
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Working)
                ManOverboardRescue.Tend(this, AssignedCrewman, (float)dtSeconds);
        }

        /// <summary>The rescue is done with this deckhand (or needs them elsewhere).</summary>
        internal void Release(string reason) => Finish(new CrewTaskResult(CrewTaskOutcome.Completed, reason));

        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance.Complete(this);
            concretePositioning = false;
        }

        // Facing out over the side, toward the water.
        private static Quaternion OutboardRotation(Vector3 cleatLocal)
        {
            Vector3 outward = new Vector3(cleatLocal.x, 0f, cleatLocal.z);
            if (MooringLocator.TryScan(out var scan) && scan.SideMap != null)
            {
                float v = scan.SideMap.AxisValue(cleatLocal);
                outward = scan.SideMap.Axis == MooringBeamAxis.LocalX
                    ? new Vector3(Mathf.Sign(v), 0f, 0f)
                    : new Vector3(0f, 0f, Mathf.Sign(v));
            }
            return outward.sqrMagnitude > 0.0001f
                ? Quaternion.LookRotation(outward.normalized, Vector3.up)
                : Quaternion.identity;
        }
    }
}
