using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The heading a remote vessel steers for the one she was ordered to hold (docs/Flotilla.md, Orders): the order itself,
    /// or, when that lies too close to the wind, the nearest she can sail on that side. Round the short way, or by the
    /// stern where the Captain's policy is to wear. Angles off the wind are signed: 0 head to wind, positive with the
    /// wind to starboard.
    /// </summary>
    public sealed class RemoteCourse
    {
        /// <summary>An order this near dead upwind lies on neither side: she keeps the side she has.</summary>
        public const float DeadUpwind = 8f;
        /// <summary>She is round once this far across the wind.</summary>
        public const float AheadBand = 5f;

        /// <summary>The compass heading to steer now.</summary>
        public float Steer { get; private set; }
        /// <summary>The order lies too close to the wind, so she sails close-hauled instead.</summary>
        public bool CloseHauled { get; private set; }
        /// <summary>Her bow has the wind to cross.</summary>
        public bool Tacking { get; private set; }
        /// <summary>Running off to bring the wind across her stern.</summary>
        public bool Wearing { get; private set; }
        /// <summary>The side the wind will be on when she is there: 1 starboard, -1 port.</summary>
        public int Side { get; private set; }

        /// <summary>A new order: the side is chosen afresh.</summary>
        public void Reset()
        {
            Side = 0;
            Tacking = Wearing = CloseHauled = false;
        }

        /// <param name="ordered">The compass heading ordered.</param>
        /// <param name="heading">Her compass heading now.</param>
        /// <param name="windFrom">Where the true wind comes from (compass).</param>
        /// <param name="limit">The closest she sails to the true wind (degrees).</param>
        /// <param name="side">The side of the wind she is to sail on, where that is decided elsewhere (1 starboard, -1 port); 0: the order's.</param>
        public float Update(float ordered, float heading, float windFrom, float limit, bool wear, int side = 0)
        {
            float order = Delta(ordered, windFrom), now = Delta(heading, windFrom);
            if (side != 0)
                Side = side;
            else if (Math.Abs(order) >= DeadUpwind)
                Side = order >= 0f ? 1 : -1;
            else if (Side == 0)
                Side = (Math.Abs(now) >= AheadBand ? now : order) >= 0f ? 1 : -1;
            CloseHauled = order * Side < limit;
            float goal = CloseHauled ? Side * limit : Side * Math.Abs(order);

            Wearing = wear && Math.Abs(now) >= AheadBand
                && HeadingManoeuvres.Next(HeadingManoeuvre.Wear, Side, goal, now, AheadBand) == ManoeuvreStep.RunOff;
            Tacking = !Wearing && now * Side < AheadBand && Math.Abs(now) + Math.Abs(goal) < 180f;
            return Steer = Compass(windFrom - (Wearing ? 180f : goal));
        }

        /// <summary>Degrees from one compass heading to another, -180 to 180: positive to starboard.</summary>
        public static float Delta(float from, float to)
        {
            float d = (to - from) % 360f;
            return d > 180f ? d - 360f : d <= -180f ? d + 360f : d;
        }

        public static float Compass(float heading)
        {
            heading %= 360f;
            return heading < 0f ? heading + 360f : heading;
        }
    }
}
