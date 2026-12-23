using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// What the docking planner and the docking rules assume about a ship (docs/AutoDocking.md, section 2). Metres,
    /// seconds and degrees. The defaults are the large dhow's, as measured; <see cref="ShipFigures"/> works them out for any ship.
    /// </summary>
    public sealed class DockingShip
    {
        /// <summary>The hull: half its width, and how far it reaches ahead and astern of her position.</summary>
        public float HalfBeam = 2.65f, Bow = 11.9f, Stern = 14.3f;
        /// <summary>Water to her deepest solid part, as loaded.</summary>
        public float Draft = 1.8f;
        /// <summary>What the game goes by for where she lies (<see cref="DockingArea"/>): a plain box, shorter than the hull.</summary>
        public float BoxHalfWidth = 2.5f, BoxAhead = 9f, BoxAstern = 11f;

        /// <summary>Radius of the turns drawn on a route: wider than she needs, so she keeps to them with way to spare.</summary>
        public float TurnRadius = 80f;
        /// <summary>Radius of a tack.</summary>
        public float TackRadius = 42f;
        /// <summary>Her speed through a tack, and whether she gets through one at all.</summary>
        public float TackSpeed = 1.9f;
        public bool CanTack = true;
        /// <summary>The closest she sails to the true wind.</summary>
        public float CloseHauled = 50f;

        /// <summary>
        /// Way lost with the sails struck: each metre multiplies her speed v by exp(-k), where k = Drag + TurnDrag × (degrees
        /// turned in that metre) + WindDrag × (wind / 8)² × cos(angle off the wind) / v².
        /// </summary>
        public float Drag = 0.0085f, TurnDrag = 0.0118f, WindDrag = 0.0045f;

        /// <summary>Steady speed by wind speed (rows, <see cref="Winds"/>) and angle off the true wind (columns, <see cref="Angles"/>).</summary>
        public float[][] Speeds = LargeDhow;

        internal static readonly float[] Angles = { 0, 30, 40, 50, 60, 75, 90, 105, 120, 135, 150, 165, 180 };
        internal static readonly float[] Winds = { 0, 4, 5, 8, 12, 16 };
        // Measured at 4 to 12 m/s; guesses outside.
        private static readonly float[][] LargeDhow =
        {
            new float[13],
            new[] { 0, 0, .9f, 1.4f, 1.64f, 2.4f, 2.5f, 2.7f, 2.6f, 1.9f, 1.4f, 1.2f, 1.1f },
            new[] { 0, 0, 2.2f, 3.2f, 3.4f, 3.5f, 3.5f, 3.3f, 3.0f, 2.6f, 2.3f, 2.1f, 1.9f },
            new[] { 0, 0, 3.2f, 3.9f, 4.0f, 4.1f, 4.0f, 3.7f, 3.4f, 3.25f, 2.95f, 2.8f, 2.6f },
            new[] { 0, 0, 3.5f, 4.2f, 4.35f, 4.35f, 4.45f, 4.2f, 3.8f, 3.6f, 3.5f, 3.4f, 3.3f },
            new[] { 0, 0, 3.6f, 4.3f, 4.45f, 4.5f, 4.6f, 4.4f, 4.0f, 3.8f, 3.7f, 3.6f, 3.5f },
        };

        /// <summary>Her steady speed this many degrees off the true wind.</summary>
        public float SteadySpeed(float offWind, float windSpeed)
        {
            int r = Cell(Winds, windSpeed, out float tr), c = Cell(Angles, Math.Abs(offWind), out float tc);
            float low = Speeds[r][c] + (Speeds[r][c + 1] - Speeds[r][c]) * tc;
            float high = Speeds[r + 1][c] + (Speeds[r + 1][c + 1] - Speeds[r + 1][c]) * tc;
            return low + (high - low) * tr;
        }

        /// <summary>Her figures in short, for the log; speeds in 8 m/s of wind.</summary>
        public override string ToString() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "turns {0:0} m, tacks {1:0} m at {2:0.0} m/s{3}, closest {4:0} deg, speed {5:0.0} close, {6:0.0} abeam, {7:0.0} quarter, {8:0.0} astern; coasting {9:0.0000} + {10:0.0000}/deg + wind {11:0.0000}",
            TurnRadius, TackRadius, TackSpeed, CanTack ? "" : " (can't)", CloseHauled, SteadySpeed(CloseHauled, 8f), SteadySpeed(90f, 8f),
            SteadySpeed(135f, 8f), SteadySpeed(180f, 8f), Drag, TurnDrag, WindDrag);

        private static int Cell(float[] xs, float x, out float t)
        {
            int i = 0;
            while (i < xs.Length - 2 && x > xs[i + 1]) i++;
            t = Math.Max(0f, Math.Min(1f, (x - xs[i]) / (xs[i + 1] - xs[i])));
            return i;
        }

        /// <summary>The share of her best speed she is reckoned to make at least, close to the wind where the Captain says she holds her course.</summary>
        private const float OnTheCaptainsWord = 0.5f;

        /// <summary>
        /// The speed the planner reckons with, in this wind: what matters there is how one point of sailing compares with another,
        /// so the fastest always counts as much. 0 closer to the wind than <paramref name="limit"/>, or where she makes no way.
        /// <paramref name="captainsLimit"/>: the Captain set that limit, so she sails there whatever her figures say
        /// (<see cref="DockingWind.CaptainsLimit"/>).
        /// </summary>
        public float PlanningSpeed(float offWind, float limit, float windSpeed, bool captainsLimit)
        {
            if (offWind < limit - 0.01f) return 0f;
            if (!ReferenceEquals(Speeds, LargeDhow))
            {
                float best = 0f;
                foreach (float a in Angles) best = Math.Max(best, SteadySpeed(a, windSpeed));
                float share = best > 0f ? SteadySpeed(offWind, windSpeed) / best : 0f;
                if (captainsLimit && best > 0f && offWind <= 90f) share = Math.Max(share, OnTheCaptainsWord);
                return share < 0.15f ? 0f : 3.9f * share;
            }
            if (offWind < 90f) return 3.9f;
            if (offWind < 120f) return 3.9f - 0.6f * (offWind - 90f) / 30f;
            if (offWind < 150f) return 3.25f;
            return 3.25f - 0.6f * (offWind - 150f) / 30f;
        }
    }

    /// <summary>
    /// A place she has to lie in, or partly in, such as the one the shipyard takes ships from: a box on the water, its middle in
    /// metres from the island (x east, z north) and its heading in compass degrees.
    /// </summary>
    public sealed class DockingArea
    {
        public float X, Z, Heading, HalfLength, HalfWidth;
        /// <summary>She must reach this far into it, to count however the lines leave her.</summary>
        private const float Into = 3f;

        /// <summary>Would the game find her in it, lying at x, z on this heading (degrees)?</summary>
        public bool Holds(DockingShip ship, float x, float z, float heading)
        {
            float a = (float)(Heading * Math.PI / 180), b = (float)(heading * Math.PI / 180);
            float sin = (float)Math.Sin(b), cos = (float)Math.Cos(b), middle = (ship.BoxAhead - ship.BoxAstern) / 2f;
            float dx = x + sin * middle - X, dz = z + cos * middle - Z;
            float halfLength = (ship.BoxAhead + ship.BoxAstern) / 2f, length = HalfLength - Into, width = HalfWidth - Into;
            if (length <= 0f || width <= 0f) return false;
            // Two boxes are apart when they are along one of their sides.
            float along = (float)Math.Abs(Math.Cos(a - b)), across = (float)Math.Abs(Math.Sin(a - b));
            float asin = (float)Math.Sin(a), acos = (float)Math.Cos(a);
            return Math.Abs(dx * asin + dz * acos) <= length + halfLength * along + ship.BoxHalfWidth * across
                && Math.Abs(dx * acos - dz * asin) <= width + halfLength * across + ship.BoxHalfWidth * along
                && Math.Abs(dx * sin + dz * cos) <= halfLength + length * along + width * across
                && Math.Abs(dx * cos - dz * sin) <= ship.BoxHalfWidth + length * across + width * along;
        }
    }

    /// <summary>The wind and the Captain's standing limits on how she may be sailed in it.</summary>
    public struct DockingWind
    {
        /// <summary>The bearing the true wind blows from, and its speed (m/s).</summary>
        public float From, Speed;
        /// <summary>No leg under sail lies closer to the true wind than this.</summary>
        public float Limit;
        /// <summary>The limit is the Captain's word for how close she holds her course, not worked out from her sails.</summary>
        public bool CaptainsLimit;
        /// <summary>May she turn through the wind? False when the Captain's policy is to wear.</summary>
        public bool MayTack;
        /// <summary>
        /// Turned through the wind by the help (one of the Captain's other ships): tacking is no risk to her, so a way with tacks is
        /// taken when it is quicker, not only when there is no other.
        /// </summary>
        public bool Assisted;

        /// <summary>
        /// The limits in force: the First Officer's Changing Tack policy and the Pilot's Wind Response
        /// (<paramref name="closestPoints"/>, <see cref="PilotSettings.ClosestWindPoints"/>). That counts points off the apparent
        /// wind, so it is taken as the true-wind angle of that course at her speed on it. The Captain knows how close she holds
        /// her course: it goes before the ship's own figure, closer or not. Hers counts only with 0 points.
        /// <paramref name="assisted"/>: one of the Captain's other ships, pushed round by the help (docs/Flotilla.md), which can't
        /// hang in irons: she may always tack, whatever the policy or her rig, at the speed and room her figures give a tack.
        /// </summary>
        public static DockingWind Under(DockingShip ship, float from, float speed, int closestPoints, bool wear,
            bool assisted = false)
        {
            float apparent = closestPoints * FirstOfficerSettings.DegreesPerPoint;
            // Her speed depends on the angle and the angle on her speed: a few rounds settle it.
            float limit = apparent;
            for (int i = 0; i < 6; i++)
                limit = DestinationSteering.TrueWindLimit(apparent, ship.SteadySpeed(limit, speed), speed);
            return new DockingWind { From = from, Speed = speed, Limit = apparent > 0f ? limit : ship.CloseHauled, CaptainsLimit = apparent > 0f, MayTack = assisted || !wear && ship.CanTack, Assisted = assisted };
        }
    }
}
