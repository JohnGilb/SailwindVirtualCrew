namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The Captain's hands on the wheel while a pilot is on duty: when they have it, and when they have let it go for good
    /// (the Pilot's Captain Response policy, <see cref="PilotSettings.TakesHelmBack"/>). Times are seconds.
    /// </summary>
    public sealed class CaptainAtHelm
    {
        /// <summary>
        /// How long the Captain must have let go of the wheel before the pilot comes back to it, so a brief release
        /// (re-gripping, a glance at a chart) doesn't send them walking back and forth.
        /// </summary>
        public const double ReleaseDelay = 4;

        private double _lastHeld = double.NegativeInfinity;

        /// <summary>
        /// The Captain has taken the wheel, and hasn't been away from it for <see cref="ReleaseDelay"/> yet, or left it locked.
        /// </summary>
        public bool Steering { get; private set; }

        /// <summary>The Captain gave the pilot an order since taking the wheel: that is what they want steered.</summary>
        public bool Ordered { get; private set; }

        /// <summary>
        /// Every frame. True once, when the Captain has let go of the wheel and stayed off it. A wheel they
        /// <paramref name="locked"/> (right click) is still theirs, to hold a turn.
        /// </summary>
        public bool Tick(bool holding, bool locked, double now)
        {
            if (holding)
            {
                if (!Steering)
                    Ordered = false;
                Steering = true;
                _lastHeld = now;
                return false;
            }
            if (Steering && locked)
                _lastHeld = now;
            if (!Steering || now - _lastHeld < ReleaseDelay)
                return false;
            Steering = false;
            return true;
        }

        public void NoteOrder()
        {
            if (Steering)
                Ordered = true;
        }

        /// <summary>Nobody is to take over from the Captain: no pilot, or the autopilot was ordered off.</summary>
        public void Forget()
        {
            Steering = false;
            Ordered = false;
        }
    }
}
