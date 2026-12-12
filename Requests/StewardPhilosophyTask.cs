using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The steward sits with the player and talks philosophy while time passes (PlayerWaitingState). Ends when the
    /// player stops waiting. A board task (architecture step 4); replaces StewardPhilosophyRequest.
    /// </summary>
    public sealed class StewardPhilosophyTask : CrewTask
    {
        private const float PositioningGraceSeconds = 6f;

        private float positioningStartTime;
        private float positioningTimeTotal;

        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override string Label => "Talk philosophy";
        public override bool CanBeDoneBy(ICrewMember member) => member is Crewman c && c.Role == ShipRole.Steward;
        public override string StatusText => Status == CrewTaskStatus.Working ? "talking" : null;

        protected override void OnBegin()
        {
            positioningTimeTotal = Mathf.Max(1f, 7f - AssignedCrewman.Dexterity);
            positioningStartTime = Time.time;

            if (!StewardRequestNavigation.TryBeginNearPlayer(this, AssignedCrewman, "steward philosophy player"))
                Fail("could not reach the player");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Positioning)
            {
                if (CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                    || Time.time >= positioningStartTime + positioningTimeTotal + PositioningGraceSeconds)
                    BeginDiscussion();
            }
            else if (Status == CrewTaskStatus.Working && !PlayerWaitingState.IsOwner(this))
            {
                Complete();
            }
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (Status == CrewTaskStatus.Working)
                StewardRequestNavigation.FacePlayer(this);
        }

        protected override void OnFinished()
        {
            PlayerWaitingState.End(this);
            CrewNavigationCoordinator.Instance.Complete(this);
        }

        private void BeginDiscussion()
        {
            CrewNavigationCoordinator.Instance.TryStopOwnerMotion(this);
            StartWorking();
            if (!PlayerWaitingState.Begin(this))
                Fail("the player cannot sit down now");
        }
    }
}
