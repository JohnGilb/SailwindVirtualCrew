using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>How the navigator can put an island's whereabouts from the port the ship lies at (the Island Log).</summary>
    public enum IslandGuessKind
    {
        /// <summary>The island asked about is the one we lie at.</summary>
        Here,
        /// <summary>Its constraints can't all be met, or it could be anywhere: "I can't fix the island at all".</summary>
        CantSolve,
        /// <summary>Only a distance beyond anything the navigator can sketch.</summary>
        OffSheet,
        /// <summary>Nothing known of it from here.</summary>
        Nothing,
        /// <summary>The navigator can't place the port we lie at.</summary>
        HereUnknown,
        /// <summary>Shape known, but north isn't: a distance and no direction.</summary>
        NoNorth,
        /// <summary>A distance only (a ring, or every direction possible).</summary>
        DistanceOnly,
        /// <summary>One direction ("to the south-southeast").</summary>
        Toward,
        /// <summary>One of two directions (a twin, or the chart's mirror image).</summary>
        Either,
        /// <summary>A sector ("between southeast and south-southwest").</summary>
        Between,
        /// <summary>A direction with no useful distance (heading-only boards).</summary>
        TowardFar,
        /// <summary>A sector with no useful distance.</summary>
        BetweenFar,
    }

    /// <summary>What the solver (or the sights) say about island X from the port H we lie at, in miles east and north of H.</summary>
    public sealed class IslandGuessInput
    {
        public bool Same;
        public bool CantSolve;
        public bool OffSheet;
        public bool HereUnknown;
        /// <summary>The distance a trader's board gives between H and X, when one does.</summary>
        public double? BoardMiles;
        /// <summary>Every place X could be, as (east, north) miles from H. Empty: nothing known.</summary>
        public IList<KeyValuePair<double, double>> Offsets = new List<KeyValuePair<double, double>>();
        /// <summary>X is a point, an estimate or a twin (not a zone).</summary>
        public bool Compact;
        public bool NorthKnown = true;
        public bool HandednessKnown = true;
        /// <summary>The mirror line's direction (east, north), when north is known but handedness isn't.</summary>
        public KeyValuePair<double, double>? MirrorAxis;
        /// <summary>Absolute fixes in the group (for "until I've a fix or two" against "a second island").</summary>
        public int Fixes;
    }

    public sealed class IslandGuess
    {
        public IslandGuessKind Kind;
        /// <summary>"175 miles", "about 70 miles", "between 60 and 90 miles"; null when nothing is known.</summary>
        public string Distance;
        public string Direction;
        public string Direction2;
        public string LineKey => "nav.log.port." + Kind.ToString().ToLowerInvariant();

        /// <summary>Fills the line tokens: {distance} {direction} {direction2} {fixes_needed}.</summary>
        public void Fill(LineContext ctx, IslandGuessInput input)
        {
            if (Distance != null) ctx.Set("distance", Distance);
            if (Direction != null) ctx.Set("direction", Direction);
            if (Direction2 != null) ctx.Set("direction2", Direction2);
            ctx.Set("fixes_needed", input != null && input.Fixes > 0 ? "fixed a second island" : "a fix or two");
            ctx.Set("has_board", input != null && input.BoardMiles.HasValue ? "yes" : "no");
        }
    }

    /// <summary>
    /// Turns the places an island could be into the navigator's words (docs/ScrambledSeasCharting.md 9, "Guessing
    /// from port"): a distance (the board's when there is one) and the 16-point directions it could lie in, grouped
    /// into runs of neighbouring points. With north known and handedness not, every place is mirrored across the
    /// fixes' line too, since the whole chart might be its mirror image.
    /// </summary>
    public static class IslandGuessRules
    {
        /// <summary>Bearings closer than this are loose (cell tolerance); read further out when the region allows.</summary>
        public const double NearMiles = 40, NearMilesSmall = 15;

        public static readonly string[] Points16 =
        {
            "north", "north-northeast", "northeast", "east-northeast", "east", "east-southeast", "southeast", "south-southeast",
            "south", "south-southwest", "southwest", "west-southwest", "west", "west-northwest", "northwest", "north-northwest",
        };

        public static IslandGuess Describe(IslandGuessInput input)
        {
            if (input == null) return new IslandGuess { Kind = IslandGuessKind.Nothing };
            string board = input.BoardMiles.HasValue ? Miles(input.BoardMiles.Value) : null;
            if (input.Same) return new IslandGuess { Kind = IslandGuessKind.Here };
            if (input.CantSolve) return new IslandGuess { Kind = IslandGuessKind.CantSolve, Distance = board };
            if (input.OffSheet) return new IslandGuess { Kind = input.BoardMiles.HasValue ? IslandGuessKind.OffSheet : IslandGuessKind.Nothing, Distance = board };
            var offsets = input.Offsets ?? new List<KeyValuePair<double, double>>();
            if (offsets.Count == 0) return new IslandGuess { Kind = IslandGuessKind.Nothing, Distance = board };
            if (input.HereUnknown) return new IslandGuess { Kind = IslandGuessKind.HereUnknown, Distance = board };

            var vs = new List<KeyValuePair<double, double>>(offsets);
            if (input.NorthKnown && !input.HandednessKnown && input.MirrorAxis.HasValue)
            {
                var u = input.MirrorAxis.Value;
                double len = Math.Sqrt(u.Key * u.Key + u.Value * u.Value);
                if (len > 1e-9)
                {
                    double ux = u.Key / len, uy = u.Value / len;
                    foreach (var v in offsets)
                    {
                        double d = v.Key * ux + v.Value * uy;
                        vs.Add(new KeyValuePair<double, double>(2 * d * ux - v.Key, 2 * d * uy - v.Value));
                    }
                }
            }
            var ds = vs.Select(v => Math.Sqrt(v.Key * v.Key + v.Value * v.Value)).ToList();
            double lo = ds.Min(), hi = ds.Max();
            string distance = board ?? (hi - lo <= 20 ? "about " + Round5((lo + hi) / 2) + " miles" : "between " + Round5(lo) + " and " + Round5(hi) + " miles");
            if (!input.NorthKnown)
                return new IslandGuess { Kind = input.Compact ? IslandGuessKind.NoNorth : IslandGuessKind.DistanceOnly, Distance = distance };

            double near = hi > 60 ? NearMiles : NearMilesSmall;
            var on = new bool[16];
            bool any = false;
            for (int i = 0; i < vs.Count; i++)
            {
                if (ds[i] <= near) continue;
                on[Sector(vs[i].Key, vs[i].Value)] = true;
                any = true;
            }
            if (!any)
                for (int i = 0; i < vs.Count; i++) if (ds[i] > 1) { on[Sector(vs[i].Key, vs[i].Value)] = true; any = true; }
            if (!any)
                return new IslandGuess { Kind = IslandGuessKind.DistanceOnly, Distance = distance };
            var runs = Runs(on);
            bool vague = !input.BoardMiles.HasValue && hi - lo > Math.Max(40, hi * 0.5);
            if (runs.Count == 1 && runs[0].Value <= 3)
                return new IslandGuess { Kind = vague ? IslandGuessKind.TowardFar : IslandGuessKind.Toward, Distance = distance, Direction = Mid(runs[0]) };
            if (runs.Count == 2 && runs.All(r => r.Value <= 3) && !vague)
                return new IslandGuess { Kind = IslandGuessKind.Either, Distance = distance, Direction = Mid(runs[0]), Direction2 = Mid(runs[1]) };
            if (runs.Count == 1 && runs[0].Value <= 8)
                return new IslandGuess
                {
                    Kind = vague ? IslandGuessKind.BetweenFar : IslandGuessKind.Between, Distance = distance,
                    Direction = Points16[runs[0].Key], Direction2 = Points16[(runs[0].Key + runs[0].Value - 1) % 16],
                };
            return new IslandGuess { Kind = IslandGuessKind.DistanceOnly, Distance = distance };
        }

        /// <summary>The 16-point sector (0 north) of an offset east and north.</summary>
        public static int Sector(double east, double north)
        {
            double b = Math.Atan2(east, north) * 180.0 / Math.PI;
            if (b < 0) b += 360;
            return (int)Math.Floor((b + 11.25) / 22.5) % 16;
        }

        /// <summary>Runs of neighbouring sectors, as (start, length), clockwise from the first gap.</summary>
        public static List<KeyValuePair<int, int>> Runs(bool[] on)
        {
            var runs = new List<KeyValuePair<int, int>>();
            int n = on.Count(b => b);
            if (n == 0) return runs;
            if (n == 16) { runs.Add(new KeyValuePair<int, int>(0, 16)); return runs; }
            int gap = Array.IndexOf(on, false);
            for (int k = 1; k <= 16; k++)
            {
                int i = (gap + k) % 16;
                if (!on[i]) continue;
                if (runs.Count > 0 && (runs[runs.Count - 1].Key + runs[runs.Count - 1].Value) % 16 == i)
                    runs[runs.Count - 1] = new KeyValuePair<int, int>(runs[runs.Count - 1].Key, runs[runs.Count - 1].Value + 1);
                else
                    runs.Add(new KeyValuePair<int, int>(i, 1));
            }
            return runs;
        }

        private static string Mid(KeyValuePair<int, int> run) => Points16[(run.Key + (run.Value - 1) / 2) % 16];

        public static string Miles(double miles) => Math.Round(miles).ToString("#,0", CultureInfo.InvariantCulture) + " miles";

        private static string Round5(double v) => (Math.Round(v / 5) * 5).ToString("#,0", CultureInfo.InvariantCulture);

        /// <summary>"one" .. "twelve", then digits.</summary>
        public static string Count(int n)
        {
            string[] words = { "no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve" };
            return n >= 0 && n < words.Length ? words[n] : n.ToString(CultureInfo.InvariantCulture);
        }
    }
}
