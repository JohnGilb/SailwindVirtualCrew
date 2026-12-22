using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>The pilot's order as it stands (<see cref="CrewPilot.Order"/>).</summary>
    public sealed class PilotOrder
    {
        internal PilotOrder(PilotOrderMode mode, bool engaged, string pilotId, string pilotName, double headingDegrees,
            double windAngleDegrees, double? courseDegrees, string destinationKey, string destinationName, bool lookoutMark,
            bool hasDestinationPosition, double destinationLatitude, double destinationLongitude)
        {
            Mode = mode; Engaged = engaged; PilotId = pilotId; PilotName = pilotName;
            HeadingDegrees = headingDegrees; WindAngleDegrees = windAngleDegrees; CourseDegrees = courseDegrees;
            DestinationKey = destinationKey; DestinationName = destinationName; LookoutMark = lookoutMark;
            HasDestinationPosition = hasDestinationPosition; DestinationLatitude = destinationLatitude; DestinationLongitude = destinationLongitude;
        }

        public PilotOrderMode Mode { get; }
        /// <summary>A crew pilot has the helm and is steering to the order.</summary>
        public bool Engaged { get; }
        /// <summary>The pilot at the helm, else null.</summary>
        public string PilotId { get; }
        public string PilotName { get; }
        /// <summary>The compass heading ordered (<see cref="PilotOrderMode.Heading"/>), else 0.</summary>
        public double HeadingDegrees { get; }
        /// <summary>The apparent wind angle ordered (<see cref="PilotOrderMode.WindAngle"/>), negative to port, else 0.</summary>
        public double WindAngleDegrees { get; }
        /// <summary>
        /// The compass course the order comes to now, whatever the mode: the heading, what the wind angle or the
        /// destination works out to (beating, tacking, keeping off land), or a bear-away from the wind. The line to draw
        /// ahead of the ship. Not the course she makes good: the pilot steers it as well as they can. Null with no order.
        /// </summary>
        /// <remarks>It moves without an event while she beats or the wind shifts; big changes raise <see cref="CrewPilotCourseChanged"/>.
        /// Read it at most once a second if you follow it.</remarks>
        public double? CourseDegrees { get; }
        /// <summary>The island steered for (<see cref="PilotOrderMode.Destination"/>, or after a departure), else null.</summary>
        public string DestinationKey { get; }
        public string DestinationName { get; }
        /// <summary>The destination is the land the lookout is tracking, steered for by sight: it has no charted position.</summary>
        public bool LookoutMark { get; }
        /// <summary>The destination's position as charted when it was ordered (<c>CrewNavigator.Island</c> has the chart as it is now).</summary>
        public bool HasDestinationPosition { get; }
        public double DestinationLatitude { get; }
        public double DestinationLongitude { get; }
    }

    /// <summary>
    /// The pilot's orders, for other mods: what they have been told to steer, and where to. Follow
    /// <see cref="CrewPilotOrderChanged"/>, <see cref="CrewPilotCourseChanged"/> and <see cref="CrewPilotArrived"/> to know
    /// when it changes.
    /// </summary>
    public static class CrewPilot
    {
        /// <summary>The order as it stands; null when Virtual Crew isn't running a game.</summary>
        public static PilotOrder Order()
        {
            var ap = Autopilot.Instance;
            var mgr = VirtualCrewManager.Instance;
            if (ap == null || mgr == null)
                return null;
            var mode = ModeOf(ap.OrderMode);
            bool hasDestination = ap.holdDestination;
            var pilot = mgr.Pilot;
            return new PilotOrder(mode, ap.autopilotEngaged, pilot?.Id, pilot?.Name,
                mode == PilotOrderMode.Heading ? PilotController.Normalize(ap.playerSelectedHeading + 90f) : 0,
                mode == PilotOrderMode.WindAngle ? ap.playerSelectedWindAngle : 0,
                ap.IntendedCourse,
                hasDestination ? ap.destinationKey : null, hasDestination ? ap.destinationName : null,
                hasDestination && ap.destinationIsMark,
                hasDestination && !ap.destinationIsMark,
                hasDestination && !ap.destinationIsMark ? ap.destinationLatitude : 0,
                hasDestination && !ap.destinationIsMark ? ap.destinationLongitude : 0);
        }

        private static PilotOrderMode ModeOf(string mode)
        {
            switch (mode)
            {
                case "heading": return PilotOrderMode.Heading;
                case "wind": return PilotOrderMode.WindAngle;
                case "destination": return PilotOrderMode.Destination;
                case "departure": return PilotOrderMode.Departure;
                default: return PilotOrderMode.None;
            }
        }
    }
}
