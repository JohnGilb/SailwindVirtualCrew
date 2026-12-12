namespace SailwindVirtualCrew.Core
{
    // Task lifecycle events, raised by the TaskBoard. Issuers learn results through TaskFinished.

    public sealed class TaskCreated : ICrewEvent
    {
        public long TaskId;
        public string Label;
        public string Issuer;
        public int Priority;
        public override string ToString() => "#" + TaskId + " " + Label + " created by " + Issuer;
    }

    public sealed class TaskAssigned : ICrewEvent
    {
        public long TaskId;
        public string Label;
        public string CrewIds;   // comma-separated
        public string CrewNames; // comma-separated
        // Why (step 9): the ranked pass ("ranked", with the priority and the lead's cost that won it) or work given
        // to someone in particular ("direct").
        public string Decision;
        public int Priority;
        public double Cost;
        public override string ToString() => "#" + TaskId + " " + Label + " -> " + CrewNames;
    }

    public sealed class TaskStatusChanged : ICrewEvent
    {
        public long TaskId;
        public string Label;
        public string From;
        public string To;
        public override string ToString() => "#" + TaskId + " " + Label + ": " + From + " -> " + To;
    }

    public sealed class TaskFinished : ICrewEvent
    {
        public long TaskId;
        public string Label;
        public string Outcome; // Completed, Failed, Cancelled, Abandoned
        public string Reason;
        public string Issuer;
        public override string ToString() => "#" + TaskId + " " + Label + " " + Outcome + (Reason != null ? " (" + Reason + ")" : "");
    }
}
