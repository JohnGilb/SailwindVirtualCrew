namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A crewman (or a recruit waiting for hire) started saying something over their head. In the trace and crew
    /// reports, and what harness scenarios assert on instead of screenshots.
    /// </summary>
    public sealed class CrewSpoke : ICrewEvent
    {
        public string CrewId;
        public string Name;
        public string Text;
        /// <summary>Why they spoke: the line key ("recruit.pitch", "bark.mooring", ...).</summary>
        public string Reason;
        /// <summary>Whether a voice played (false when text only, muted or the samples aren't loaded).</summary>
        public bool Voiced;
        /// <summary>False when the speaker is on another deck from the player: no bubble and no voice.</summary>
        public bool Heard = true;
        public override string ToString() => Name + ": \"" + Text + "\" (" + Reason + (Voiced ? "" : ", silent") + (Heard ? "" : ", another deck") + ")";
    }
}
