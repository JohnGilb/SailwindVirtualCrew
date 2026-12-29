using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    public enum RigSailShape { Staysail, Square, Gaff, Lateen, Lug }

    /// <summary>A sail as the whole-boat picture draws it, in metres: z towards the bow, y up.</summary>
    public sealed class RigSail
    {
        public RigSailShape Shape;
        /// <summary>The top and bottom of the edge along its mast or stay.</summary>
        public float HeadZ, HeadY, FootZ, FootY;
        /// <summary>How far it reaches: aft of its mast or stay, or from yardarm to yardarm.</summary>
        public float Chord;
        /// <summary>The share of the chord that stands before the mast (a lateen's yard, a lug's).</summary>
        public float Front;
        /// <summary>Squares with the same number (not 0) are braced by the same sheets.</summary>
        public int Braces;

        /// <summary>Where it is fixed fore and aft, seen from above: a square at its yard, any other at its tack.</summary>
        public float AnchorZ => Shape == RigSailShape.Square ? HeadZ : FootZ;
        public float AnchorY => Shape == RigSailShape.Square ? HeadY : FootY;
    }

    /// <summary>What an order does to a sail, or how the sail is now. Null: left alone.</summary>
    public sealed class RigSailState
    {
        /// <summary>0 reefed, 1 fully set.</summary>
        public float? Set;
        /// <summary>Degrees: a yard's clockwise from above; any other sail's out to starboard.</summary>
        public float? Angle;
        public bool Trim;

        public bool Reefed => Set.HasValue && StandingOrderTargets.IsReefed(Set.Value);
        public bool Ordered => Set.HasValue || Angle.HasValue || Trim;
    }

    /// <summary>One line of the view from above: a sail, or several that would lie on top of each other.</summary>
    public sealed class RigMark
    {
        public readonly List<int> Sails = new List<int>();
        public RigSailShape Shape;
        public float Z, Length, Front;
        public float? Angle;
        public bool Trim, Reefed;
        /// <summary>How many independently sheeted sails the line stands for; more than 1 is written beside it.</summary>
        public int Count = 1;
    }

    /// <summary>
    /// The rules of the whole-boat sail picture (<c>KitRigPicture</c>), with no Unity in it: a sail's size from its area
    /// and height, and which sails share a line from above.
    /// </summary>
    public static class RigPicture
    {
        /// <summary>Stacked sails within this many degrees of each other share a line.</summary>
        public const float SameAngle = 6f;
        /// <summary>Staysails tacked closer together than this are drawn this far apart, in metres.</summary>
        public const float LeastTackGap = 1.8f;
        private const float SameMast = 1.2f;

        /// <summary>
        /// A balanced lug (More Sailwind Sails): the game files it under other cuts, so it is known by its name.
        /// </summary>
        public static bool IsLug(string sailName) =>
            sailName != null && sailName.IndexOf("lug", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>How far a sail of this area and height reaches.</summary>
        public static float Chord(RigSailShape shape, float area, float height)
        {
            if (height < 0.1f)
                return 0f;
            bool triangle = shape == RigSailShape.Staysail || shape == RigSailShape.Lateen;
            float chord = Math.Max(0f, area) / height * (triangle ? 2f : 1f);
            // A lug is wider than it is tall, its yard peaking far above where it hangs.
            if (shape == RigSailShape.Lug)
                return Math.Min(chord, height * 1.7f);
            // Some modded cuts hang well above and below their fitting, so their height says too little.
            return shape == RigSailShape.Square ? Math.Min(chord, height * 3f) : Math.Min(chord, height);
        }

        /// <summary>
        /// The lines of the view from above. Squares on the same braces are one yard. Other sails hinged at one mast
        /// share a line while they are ordered alike, and part when they aren't.
        /// </summary>
        public static List<RigMark> Marks(IList<RigSail> sails, IList<RigSailState> states)
        {
            var marks = new List<RigMark>();
            for (int i = 0; i < sails.Count; i++)
            {
                var sail = sails[i];
                var state = states[i] ?? new RigSailState();
                var yard = sail.Braces == 0 ? null : marks.FirstOrDefault(m => sails[m.Sails[0]].Braces == sail.Braces);
                if (yard != null)
                {
                    // The last order on the shared sheets is the one that stands.
                    yard.Sails.Add(i);
                    yard.Length = Math.Max(yard.Length, sail.Chord);
                    if (state.Angle.HasValue) { yard.Angle = state.Angle; yard.Trim = false; }
                    if (state.Trim) { yard.Trim = true; yard.Angle = null; }
                    yard.Reefed &= state.Reefed;
                    continue;
                }
                marks.Add(new RigMark
                {
                    Shape = sail.Shape, Z = sail.AnchorZ, Length = sail.Chord, Front = sail.Front,
                    Angle = state.Angle, Trim = state.Trim, Reefed = state.Reefed, Sails = { i },
                });
            }

            for (int i = 0; i < marks.Count; i++)
                for (int k = marks.Count - 1; k > i; k--)
                    if (Alike(marks[i], marks[k]))
                    {
                        marks[i].Sails.AddRange(marks[k].Sails);
                        marks[i].Count += marks[k].Count;
                        marks[i].Length = Math.Max(marks[i].Length, marks[k].Length);
                        marks[i].Front = Math.Max(marks[i].Front, marks[k].Front);
                        marks.RemoveAt(k);
                    }

            float last = float.PositiveInfinity;
            foreach (var mark in marks.Where(m => m.Shape == RigSailShape.Staysail).OrderByDescending(m => m.Z))
            {
                mark.Z = Math.Min(mark.Z, last - LeastTackGap);
                last = mark.Z;
            }
            return marks;
        }

        private static bool Alike(RigMark a, RigMark b)
        {
            if (a.Shape == RigSailShape.Staysail || b.Shape == RigSailShape.Staysail
                || (a.Shape == RigSailShape.Square) != (b.Shape == RigSailShape.Square)
                || Math.Abs(a.Z - b.Z) > SameMast || a.Trim != b.Trim || a.Reefed != b.Reefed || a.Angle.HasValue != b.Angle.HasValue)
                return false;
            return !a.Angle.HasValue || Math.Abs(a.Angle.Value - b.Angle.Value) <= SameAngle;
        }

        /// <summary>How far out a jib's sheets hold it, positive to starboard: evenly spaced, as its pictures are.</summary>
        public static float JibAngle(float port, float starboard, int lee) =>
            Math.Abs(port - starboard) < 0.01f ? SheetAngle(Math.Min(port, starboard), lee)
            : port < starboard ? -(12f + 84f * port) : 12f + 84f * starboard;

        /// <summary>How far out a single sheet lets a sail, on the side it is blown to.</summary>
        public static float SheetAngle(float sheet, int lee) => (4f + 85f * sheet) * (lee < 0 ? -1f : 1f);

        /// <summary>The side sails are blown to in a wind state: 1 starboard, -1 port, 0 when the state doesn't say.</summary>
        public static int LeeSide(StandingOrderWindState state)
        {
            string name = state.ToString();
            return name.StartsWith("Port", StringComparison.Ordinal) ? 1 : name.StartsWith("Stbd", StringComparison.Ordinal) ? -1 : 0;
        }

        /// <summary>
        /// Where the wind comes from in a wind state, in degrees off the bow (positive from starboard): about the middle
        /// of what <see cref="StandingOrderStates.Classify"/> takes for it. Null for a state that isn't the wind's.
        /// </summary>
        public static float? WindFrom(StandingOrderWindState state)
        {
            switch (state)
            {
                case StandingOrderWindState.PortClose: case StandingOrderWindState.PortPreTack: return -35f;
                case StandingOrderWindState.StbdClose: case StandingOrderWindState.StbdPreTack: return 35f;
                case StandingOrderWindState.PortPostTack: return -15f; // just through the wind
                case StandingOrderWindState.StbdPostTack: return 15f;
                case StandingOrderWindState.PortInIrons: return -5f; // all but dead ahead
                case StandingOrderWindState.StbdInIrons: return 5f;
                case StandingOrderWindState.PortBeam: return -90f;
                case StandingOrderWindState.StbdBeam: return 90f;
                case StandingOrderWindState.PortBroad: return -135f;
                case StandingOrderWindState.StbdBroad: return 135f;
                case StandingOrderWindState.PortRun: return -170f;
                case StandingOrderWindState.StbdRun: return 170f;
                default: return null;
            }
        }

        /// <summary>
        /// A later order on a sail given with earlier ones: it replaces them rope by rope, and a trim and a sheet order
        /// replace each other.
        /// </summary>
        public static void Supersede(StandingOrderTargets standing, StandingOrderTargets later)
        {
            if (later.HasSimpleSheet || later.HasPortSheet || later.HasStarboardSheet)
                standing.HasTrim = false;
            standing.Add(later);
            if (later.HasTrim)
                standing.HasSimpleSheet = standing.HasPortSheet = standing.HasStarboardSheet = false;
        }
    }
}
