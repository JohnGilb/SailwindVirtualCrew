using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>How the ships that follow arrange themselves (docs/Formations.md). Saved as a number: keep the values.</summary>
    public enum FlotillaFormation
    {
        /// <summary>One after another along the water the flagship sailed.</summary>
        Line = 0,
        /// <summary>A wedge astern of the flagship, laid out from her place along a slow axis.</summary>
        Wedge = 1,
    }

    /// <summary>The Captain's choices for the flotilla as a whole, whichever ship they are aboard.</summary>
    public sealed class FlotillaSettings
    {
        public FlotillaFormation Formation { get; set; } = FlotillaFormation.Line;
        /// <summary>The First Officer's Followers policy: auto-trim eases the flagship's sail so stragglers can catch up (<see cref="FlotillaPace"/>).</summary>
        public bool KeepTogether { get; set; }
    }

    /// <summary>Where each place of the wedge lies (docs/Formations.md, section 3).</summary>
    public static class FormationRules
    {
        /// <summary>The sideways step between columns, as a share of the spacing between ranks.</summary>
        public const float ColumnShare = 0.75f;
        /// <summary>How fast the axis may move the outermost place (m/s).</summary>
        public const float PivotSpeed = 1f;
        /// <summary>How far ahead of the flagship the water is looked over for the wedge (metres).</summary>
        public const float FoldLook = 1000f;
        /// <summary>Clear water for this long before the wedge spreads out again (seconds).</summary>
        public const float ClearSeconds = 60f;
        /// <summary>The most a ship slows under the flagship's speed to fall back into line (m/s).</summary>
        public const float FoldSlowing = 3f;

        public static readonly FlotillaFormation[] All = { FlotillaFormation.Line, FlotillaFormation.Wedge };

        public static string Name(FlotillaFormation formation) => formation == FlotillaFormation.Wedge ? "Wedge" : "Line";

        public static FlotillaFormation FromSaved(int saved) =>
            Enum.IsDefined(typeof(FlotillaFormation), saved) ? (FlotillaFormation)saved : FlotillaFormation.Line;

        /// <summary>
        /// The rank (1 nearest the flagship) and column (negative to port, in steps of <see cref="ColumnShare"/> of the
        /// spacing) of a place. Rank r holds r + 1 ships, filled from the middle outwards, port before starboard.
        /// </summary>
        public static void Slot(int place, out int rank, out int column)
        {
            place = Math.Max(1, place);
            rank = 1;
            int first = 1;
            while (place >= first + rank + 1)
            {
                first += rank + 1;
                rank++;
            }
            int i = place - first;
            if (rank % 2 == 0)
                column = i == 0 ? 0 : ((i % 2 == 1) ? -2 : 2) * ((i + 1) / 2);
            else
                column = ((i % 2 == 0) ? -1 : 1) * (2 * (i / 2) + 1);
        }

        /// <summary>Metres astern of the flagship and to starboard of the axis.</summary>
        public static void Offset(int place, float spacing, out float back, out float right)
        {
            Slot(place, out int rank, out int column);
            back = rank * spacing;
            right = column * ColumnShare * spacing;
        }

        /// <summary>The place in the world, from the flagship's place and the axis (compass degrees).</summary>
        public static void Station(float flagshipX, float flagshipZ, float axis, int place, float spacing, out float x, out float z)
        {
            Offset(place, spacing, out float back, out float right);
            float sin = SeaRules.Sin(axis), cos = SeaRules.Cos(axis);
            x = flagshipX - back * sin + right * cos;
            z = flagshipZ - back * cos - right * sin;
        }

        /// <summary>How far the furthest of the first <paramref name="ships"/> places lies from the flagship.</summary>
        public static float Reach(int ships, float spacing)
        {
            float most = 0f;
            for (int place = 1; place <= ships; place++)
            {
                Offset(place, spacing, out float back, out float right);
                most = Math.Max(most, SeaRules.Far(back, right));
            }
            return most;
        }

        /// <summary>How wide the wedge of so many ships is, hull to hull at the outside (metres).</summary>
        public static float Width(int ships, float spacing)
        {
            float most = 0f;
            for (int place = 1; place <= ships; place++)
            {
                Offset(place, spacing, out _, out float right);
                most = Math.Max(most, Math.Abs(right));
            }
            return 2f * most;
        }

        /// <summary>Up to this many ships every way of placing them is tried; beyond it, nearest first.</summary>
        private const int TriedAll = 6;

        /// <summary>
        /// Places for ships where they are now: whatever puts the least sailing between them and their places (the sum
        /// of the squares), so that none has to cross the wedge. Used when the wedge is taken up, after it comes round
        /// at once, and when a ship joins or leaves. Returns each ship's place, 1 for the first.
        /// </summary>
        public static int[] Assign(IList<float> x, IList<float> z, float flagshipX, float flagshipZ, float axis, float spacing) =>
            Assign(x, z, (int place, out float px, out float pz) => Station(flagshipX, flagshipZ, axis, place, spacing, out px, out pz));

        public delegate void PlaceAt(int place, out float x, out float z);

        /// <summary>The same for places anywhere: the line's, along the flagship's track.</summary>
        public static int[] Assign(IList<float> x, IList<float> z, PlaceAt station)
        {
            int n = x.Count;
            var cost = new float[n, n];
            for (int p = 0; p < n; p++)
            {
                station(p + 1, out float px, out float pz);
                for (int s = 0; s < n; s++)
                    cost[s, p] = (px - x[s]) * (px - x[s]) + (pz - z[s]) * (pz - z[s]);
            }
            var best = new int[n];
            if (n <= TriedAll)
            {
                var places = new int[n];
                for (int i = 0; i < n; i++) places[i] = i;
                float least = float.MaxValue;
                Permute(places, 0, cost, ref least, best);
            }
            else
            {
                // Nearest pairs first.
                var taken = new bool[n];
                var placed = new bool[n];
                for (int k = 0; k < n; k++)
                {
                    int bs = -1, bp = -1;
                    for (int s = 0; s < n; s++)
                        for (int p = 0; p < n; p++)
                            if (!placed[s] && !taken[p] && (bs < 0 || cost[s, p] < cost[bs, bp]))
                            {
                                bs = s;
                                bp = p;
                            }
                    placed[bs] = taken[bp] = true;
                    best[bs] = bp;
                }
            }
            var result = new int[n];
            for (int s = 0; s < n; s++) result[s] = best[s] + 1;
            return result;
        }

        /// <summary>
        /// Places given out again only if that saves a good deal of sailing: a ship held up behind another on her way to her
        /// place. Null: keep them as they are.
        /// </summary>
        /// <param name="places">Each ship's place now, 1 for the first.</param>
        public static int[] Better(IList<float> x, IList<float> z, IList<int> places, PlaceAt station)
        {
            var best = Assign(x, z, station);
            float now = 0f, then = 0f;
            for (int s = 0; s < x.Count; s++)
            {
                station(places[s], out float px, out float pz);
                now += (px - x[s]) * (px - x[s]) + (pz - z[s]) * (pz - z[s]);
                station(best[s], out px, out pz);
                then += (px - x[s]) * (px - x[s]) + (pz - z[s]) * (pz - z[s]);
            }
            return then < BetterShare * now && now - then > BetterBy * BetterBy ? best : null;
        }

        /// <summary>What new places must save to be worth it: this share of the sailing (squared), and at least this (metres).</summary>
        private const float BetterShare = 0.6f, BetterBy = 100f;

        private static void Permute(int[] places, int from, float[,] cost, ref float least, int[] best)
        {
            if (from == places.Length)
            {
                float sum = 0f;
                for (int s = 0; s < places.Length; s++) sum += cost[s, places[s]];
                if (sum < least)
                {
                    least = sum;
                    Array.Copy(places, best, places.Length);
                }
                return;
            }
            for (int i = from; i < places.Length; i++)
            {
                int t = places[from]; places[from] = places[i]; places[i] = t;
                Permute(places, from + 1, cost, ref least, best);
                t = places[from]; places[from] = places[i]; places[i] = t;
            }
        }

        /// <summary>A place in words, for the Flotilla window ("on the port wing").</summary>
        public static string Where(int place)
        {
            Slot(place, out _, out int column);
            return column < 0 ? "on the port wing" : column > 0 ? "on the starboard wing" : "astern";
        }
    }

    /// <summary>
    /// The line the wedge is laid out along: it follows the flagship's course made good, averaged over a few minutes so
    /// that tacks cancel out, but no faster than lets the outermost place move at <see cref="FormationRules.PivotSpeed"/>.
    /// Turned right round from that course, it comes round at once.
    /// </summary>
    public sealed class FormationAxis
    {
        /// <summary>Slower than this the flagship has no course to follow (m/s).</summary>
        public const float Moving = 0.8f;
        /// <summary>A course this far from the axis, held this long, is a turn back: the axis is set on it at once.</summary>
        public const float TurnedBack = 120f, TurnedBackSeconds = 20f;
        /// <summary>How long the course made good is averaged over (seconds).</summary>
        public const float MadeGoodSeconds = 180f;


        private float _turnedBack, _goodX, _goodZ;

        /// <summary>The course made good, averaged (compass).</summary>
        public float MadeGood => SeaRules.Bearing(_goodX, _goodZ);

        public float Heading { get; private set; }
        public bool Set { get; private set; }
        /// <summary>Counts the times it was set afresh: the places are to be given out again.</summary>
        public int Turns { get; private set; }

        public void Reset()
        {
            Set = false;
            _turnedBack = 0f;
        }

        public void Start(float heading)
        {
            Heading = RemoteCourse.Compass(heading);
            Set = true;
            _turnedBack = 0f;
            _goodX = SeaRules.Sin(heading);
            _goodZ = SeaRules.Cos(heading);
            Turns++;
        }

        /// <param name="course">The flagship's course (compass).</param>
        /// <param name="speed">Her speed (m/s).</param>
        /// <param name="reach">How far the outermost place lies from her (metres).</param>
        public void Update(float course, float speed, float reach, float dt)
        {
            if (!Set)
            {
                Start(course);
                return;
            }
            if (speed < Moving)
                return;
            float share = 1f - (float)Math.Exp(-dt / MadeGoodSeconds);
            _goodX += (SeaRules.Sin(course) - _goodX) * share;
            _goodZ += (SeaRules.Cos(course) - _goodZ) * share;
            bool back = Math.Abs(RemoteCourse.Delta(MadeGood, course)) > TurnedBack && Math.Abs(RemoteCourse.Delta(Heading, course)) > TurnedBack;
            _turnedBack = back ? _turnedBack + dt : 0f;
            if (_turnedBack >= TurnedBackSeconds)
            {
                Start(course);
                return;
            }
            // Beating dead to windward the average may come to nothing: the axis stays where it is.
            if (SeaRules.Far(_goodX, _goodZ) < 0.1f)
                return;
            float most = FormationRules.PivotSpeed / Math.Max(50f, reach) * (float)(180.0 / Math.PI) * dt;
            Heading = RemoteCourse.Compass(Heading + Math.Max(-most, Math.Min(most, RemoteCourse.Delta(Heading, MadeGood))));
        }
    }

    /// <summary>Whether the wedge sails as a line just now: at once when land is ahead, and spread out again only after a while clear.</summary>
    public sealed class FormationFold
    {
        private float _clear = float.MaxValue;

        public bool Folded { get; private set; }

        public void Reset()
        {
            Folded = false;
            _clear = float.MaxValue;
        }

        public void Update(bool landAhead, float dt)
        {
            if (landAhead)
            {
                Folded = true;
                _clear = 0f;
                return;
            }
            _clear += dt;
            if (Folded && _clear >= FormationRules.ClearSeconds)
                Folded = false;
        }
    }
}
