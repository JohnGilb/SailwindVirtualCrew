using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The lookout's watch: patrolling, bells and island identification run in the coordinator for this task. Started
    /// at once for the chosen lookout (TaskBoard.AssignNow) and held until stood down, the shift changes, or they are
    /// fired. Not preemptible. A board task (architecture step 4).
    /// </summary>
    public sealed class LookoutTask : CrewTask
    {
        private readonly Crewman crewman;

        public LookoutTask(Crewman crewman, bool suppressFirstLandBell = false)
        {
            this.crewman = crewman;
            SuppressFirstLandBell = suppressFirstLandBell;
        }

        public Crewman AssignedCrewman => crewman;
        /// <summary>A shift change: land the last watch had in sight is not rung for again.</summary>
        public bool SuppressFirstLandBell { get; }

        public override string Label => "On Watch";
        public override bool Preemptible => false;
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, crewman);

        protected override void OnBegin()
        {
            StartWorking();
            CrewNavigationCoordinator.Instance.BeginLookout(this);
            CrewRuntime.Publish(new PostChanged { Post = "lookout", CrewId = crewman.Id, Name = crewman.Name });
        }

        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewRuntime.Publish(new PostChanged { Post = "lookout" });
        }
    }
}
