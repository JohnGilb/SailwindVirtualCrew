using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The pilot's post at the helm (the autopilot steers through them). Started at once for the chosen pilot
    /// (TaskBoard.AssignNow) and held until stood down, the shift changes, or they are fired. Not preemptible.
    /// A board task (architecture step 4).
    /// </summary>
    public sealed class PilotTask : CrewTask
    {
        private readonly Crewman crewman;

        public PilotTask(Crewman crewman)
        {
            this.crewman = crewman;
        }

        public Crewman AssignedCrewman => crewman;

        public override string Label => "On Pilot Duty";
        public override bool Preemptible => false;
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, crewman);

        protected override void OnBegin()
        {
            StartWorking();
            CrewNavigationCoordinator.Instance.BeginPilot(this);
            CrewRuntime.Publish(new PostChanged { Post = "pilot", CrewId = crewman.Id, Name = crewman.Name });
        }

        // However the post ended (stood down, shift, fired), the helm is free.
        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewRuntime.Publish(new PostChanged { Post = "pilot" });
        }
    }
}
