using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a moored line does while the crew heave the vessel in to the dock.</summary>
    public enum HeaveLineRole
    {
        /// <summary>Leads toward the dock: hauled in until its end of the hull is alongside.</summary>
        Haul,
        /// <summary>Leads along the dock (a spring): slack taken up, but paid out rather than fought.</summary>
        Hold,
        /// <summary>Leads away from the dock (to the far side, or crossed under the hull): kept slack.</summary>
        Ease,
        /// <summary>
        /// Leads along the dock while she lies off it with nothing leading in: hauled to bring her back along the dock
        /// to her cleats, until its lead swings in toward the dock and it is hauled like any other.
        /// </summary>
        Warp,
    }

    /// <summary>Which way the dock lies from the hull, in the vessel's own frame.</summary>
    public struct DockFacing
    {
        /// <summary>True when the dock is off the beam (alongside); false when it is ahead or astern (moored end-on).</summary>
        public bool Beam;
        /// <summary>+1 or -1: the sign of the beam (or along-ship) axis the dock lies toward.</summary>
        public int Sign;
    }

    /// <summary>
    /// The rules of Heave In and of tending the lines afterwards, with no Unity in them. A moored line in Sailwind
    /// is a one-sided spring from the dock cleat to a fixed point on the hull (its fairlead): it pulls only once
    /// the distance between them exceeds the line's length, and passes through anything in between (hull, other
    /// lines, the dock), so crossed lines matter only for the direction they pull. Lengths and distances are metres.
    /// </summary>
    public static class MooringHeaveRules
    {
        /// <summary>Gap between hull and dock to heave in to: close enough to step across.</summary>
        public const float DefaultTargetGap = 0.6f;

        /// <summary>A line pulling at least this much toward the dock (cosine of its lead) is hauled.</summary>
        public const float HaulLeadMin = 0.15f;

        /// <summary>A line pulling at least this much away from the dock is eased.</summary>
        public const float EaseLeadMin = 0.25f;

        /// <summary>
        /// Stretch (distance / length) a hauled line may reach before the crew stop and let it work: the pull grows with
        /// the stretch, and dragging a hull sideways through the water takes a good one. The game refuses to shorten a
        /// line past about 1.16 (its squared length times 1.35).
        /// </summary>
        public const float HaulStretchMax = 1.12f;

        /// <summary>Stretch at which a held line (a spring) is paid out, to <see cref="HoldTaut"/>.</summary>
        public const float HoldStretchMax = 1.06f;

        /// <summary>Stretch a held line is paid out to when it strains.</summary>
        public const float HoldTaut = 1.03f;

        /// <summary>
        /// Seconds a hand holds a line at full strain before going to another line nobody is on (one deckhand working
        /// bow and stern lines in turn).
        /// </summary>
        public const float SwapAfterStrainSeconds = 6f;

        /// <summary>Seconds a line handed off waits before a hand is called back to it.</summary>
        public const float SwapRestSeconds = 15f;

        /// <summary>Slack kept in an eased line.</summary>
        public const float EaseSlack = 0.15f;

        /// <summary>Slack longer than this is taken up quickly, before the slow haul begins.</summary>
        public const float SlackThreshold = 0.25f;

        /// <summary>How fast loose slack is taken up (m/s).</summary>
        public const float SlackTakeUpRate = 1.5f;

        /// <summary>Spare length a line keeps over the height between fairlead and cleat, so the hull never hangs.</summary>
        public const float VerticalSpare = 0.4f;

        /// <summary>The game's own limit: a line cannot be paid out past about 30.4 m (sqrt(900 + 25)).</summary>
        public const float GameMaxLength = 30.4f;

        /// <summary>The vessel may surge this far along the dock before lines pulling it further are paused.</summary>
        public const float DriftAllowance = 0.6f;

        /// <summary>A line leading along the dock at least this much counts as pulling the vessel along it.</summary>
        public const float DriftLeadMin = 0.3f;

        /// <summary>Slack a tended line keeps over the length its reach and height need.</summary>
        public const float TendSlack = 0.1f;

        /// <summary>The tender only changes a line when it is off by more than this (no fiddling).</summary>
        public const float TendDeadband = 0.06f;

        /// <summary>
        /// Which way the dock lies, from the cleats in use: each one as (beam, along) in the vessel's frame, measured
        /// from the middle of the hull. Alongside unless the cleats lie clearly ahead or astern (Mediterranean
        /// mooring); the side is where most cleats are, the larger total offset breaking a tie.
        /// </summary>
        public static DockFacing ChooseFacing(IList<(float beam, float along)> cleats, float halfBeam, float halfLength)
        {
            if (cleats == null || cleats.Count == 0)
                return new DockFacing { Beam = true, Sign = 1 };

            // How far outside the hull each cleat is, across and along: alongside cleats sit off the beam, end-on
            // ones off the bow or stern.
            float beamOut = 0f, alongOut = 0f;
            foreach (var c in cleats)
            {
                beamOut += Math.Max(0f, Math.Abs(c.beam) - halfBeam);
                alongOut += Math.Max(0f, Math.Abs(c.along) - halfLength);
            }
            bool beam = !(alongOut > beamOut * 1.5f + 0.5f);
            return Facing(cleats, beam);
        }

        /// <summary>
        /// The dock's side on the given axis (alongside when <paramref name="beam"/>, else ahead or astern): where most
        /// cleats are, the larger total offset breaking a tie. For trying the other axis when the first guess shows no dock.
        /// </summary>
        public static DockFacing Facing(IList<(float beam, float along)> cleats, bool beam)
        {
            if (cleats == null || cleats.Count == 0)
                return new DockFacing { Beam = beam, Sign = 1 };

            int plus = 0, minus = 0;
            float plusSum = 0f, minusSum = 0f;
            foreach (var c in cleats)
            {
                float v = beam ? c.beam : c.along;
                if (v >= 0f) { plus++; plusSum += v; }
                else { minus++; minusSum -= v; }
            }
            int sign = plus != minus ? (plus > minus ? 1 : -1) : (plusSum >= minusSum ? 1 : -1);
            return new DockFacing { Beam = beam, Sign = sign };
        }

        /// <summary>
        /// Which cleat each line on one side goes to, chosen once when the call to moor is given, so that no two lines
        /// cross however the vessel moves along the dock before they are thrown. Lines and cleats are given by their
        /// position along the hull (the same fore-and-aft axis for both); the plan keeps their order (the line further
        /// forward always goes to the cleat further forward), ties as many lines as there are cleats for, and among
        /// those plans takes the one with the least total <paramref name="cost"/>(line, cleat). Returns, per line, the
        /// index of its cleat, or -1 for a line left untied.
        /// </summary>
        public static int[] PlanUncrossedLines(IList<float> lineAlong, IList<float> cleatAlong, Func<int, int, float> cost)
        {
            int n = lineAlong?.Count ?? 0, m = cleatAlong?.Count ?? 0;
            var plan = new int[n];
            for (int i = 0; i < n; i++)
                plan[i] = -1;
            if (n == 0 || m == 0 || cost == null)
                return plan;

            var lines = new int[n];
            var cleats = new int[m];
            for (int i = 0; i < n; i++) lines[i] = i;
            for (int j = 0; j < m; j++) cleats[j] = j;
            Array.Sort(lines, (a, b) => lineAlong[a] != lineAlong[b] ? lineAlong[a].CompareTo(lineAlong[b]) : a.CompareTo(b));
            Array.Sort(cleats, (a, b) => cleatAlong[a] != cleatAlong[b] ? cleatAlong[a].CompareTo(cleatAlong[b]) : a.CompareTo(b));

            // Order-preserving matching (as in edit distance): most pairs first, then least cost.
            var pairs = new int[n + 1, m + 1];
            var total = new float[n + 1, m + 1];
            var step = new byte[n + 1, m + 1]; // 0 skip line, 1 skip cleat, 2 tie them
            for (int i = 0; i <= n; i++)
            {
                for (int j = 0; j <= m; j++)
                {
                    if (i == 0 || j == 0)
                    {
                        step[i, j] = (byte)(i == 0 ? 1 : 0);
                        continue;
                    }

                    int bestPairs = pairs[i - 1, j];
                    float bestTotal = total[i - 1, j];
                    byte bestStep = 0;
                    if (Better(pairs[i, j - 1], total[i, j - 1], bestPairs, bestTotal))
                    {
                        bestPairs = pairs[i, j - 1];
                        bestTotal = total[i, j - 1];
                        bestStep = 1;
                    }
                    int tiedPairs = pairs[i - 1, j - 1] + 1;
                    float tiedTotal = total[i - 1, j - 1] + cost(lines[i - 1], cleats[j - 1]);
                    if (Better(tiedPairs, tiedTotal, bestPairs, bestTotal))
                    {
                        bestPairs = tiedPairs;
                        bestTotal = tiedTotal;
                        bestStep = 2;
                    }
                    pairs[i, j] = bestPairs;
                    total[i, j] = bestTotal;
                    step[i, j] = bestStep;
                }
            }

            for (int i = n, j = m; i > 0 && j > 0;)
            {
                switch (step[i, j])
                {
                    case 0: i--; break;
                    case 1: j--; break;
                    default:
                        plan[lines[i - 1]] = cleats[j - 1];
                        i--;
                        j--;
                        break;
                }
            }
            return plan;
        }

        private static bool Better(int pairs, float total, int bestPairs, float bestTotal) =>
            pairs != bestPairs ? pairs > bestPairs : total < bestTotal - 1e-5f;

        /// <summary>
        /// A line's role from its lead: <paramref name="towardDock"/> is the cosine between the line's horizontal pull
        /// (fairlead to cleat) and the direction of the dock.
        /// </summary>
        public static HeaveLineRole Classify(float towardDock)
        {
            if (towardDock >= HaulLeadMin)
                return HeaveLineRole.Haul;
            if (towardDock <= -EaseLeadMin)
                return HeaveLineRole.Ease;
            return HeaveLineRole.Hold;
        }

        /// <summary>Whether a line of this role is hauled in by a hand (as opposed to held or eased).</summary>
        public static bool IsHauled(HeaveLineRole role) => role == HeaveLineRole.Haul || role == HeaveLineRole.Warp;

        /// <summary>
        /// Which way along the dock to warp her when no line leads toward it: the way the most line length leads, given
        /// each held line as (cosine of its pull along the dock, its run). Lines barely leading along don't count. The
        /// longest runs go to the cleats she has surged furthest from, so that is the way back. 0 when none leads along.
        /// </summary>
        public static int WarpDirection(IList<(float along, float run)> lines)
        {
            float sum = 0f;
            if (lines != null)
                foreach (var l in lines)
                    if (Math.Abs(l.along) >= DriftLeadMin)
                        sum += Math.Sign(l.along) * l.run;
            return sum > 0f ? 1 : sum < 0f ? -1 : 0;
        }

        /// <summary>Whether a held line is warped in <paramref name="direction"/> (from <see cref="WarpDirection"/>).</summary>
        public static bool Warps(float along, int direction) =>
            direction != 0 && Math.Abs(along) >= DriftLeadMin && Math.Sign(along) == direction;

        /// <summary>
        /// A line snugged for a stable berth: loose slack taken out to just over its run, never shorter than the height it
        /// spans. A line already near taut is left alone.
        /// </summary>
        public static float SnugLength(float length, float distance, float minLength)
        {
            float snug = Math.Max(minLength, distance + TendSlack);
            return length > snug + SlackThreshold ? snug : length;
        }

        /// <summary>Hauling speed for a deckhand (m/s): stronger hands haul faster.</summary>
        public static float HaulRate(int strength)
        {
            return 0.12f + 0.04f * Clamp(strength, 0, 8);
        }

        /// <summary>The shortest a line may be: the height between fairlead and cleat, with some to spare.</summary>
        public static float MinLength(float heightDifference)
        {
            return Math.Abs(heightDifference) + VerticalSpare;
        }

        /// <summary>
        /// A hauled line's next length. Loose slack is taken up quickly (never shorter than the line's run), then the
        /// line is hauled in at <paramref name="haulRate"/> while it is no more than just taut; stretched further, the
        /// crew hold it and let the vessel come. Paused (the vessel surging along the dock), only slack is taken up.
        /// </summary>
        public static float NextHaulLength(float length, float distance, float minLength, float haulRate, float dt, bool paused)
        {
            if (length <= 0f || dt <= 0f)
                return length;

            float next = length;
            if (distance < length - SlackThreshold)
                next = Math.Max(distance, length - SlackTakeUpRate * dt);
            else if (!paused && distance <= length * HaulStretchMax)
                next = length - haulRate * dt;

            return Math.Max(Math.Min(next, length), Math.Min(length, minLength));
        }

        /// <summary>A held line (a spring) is left alone unless it strains, when it is paid out to just taut.</summary>
        public static float HoldLength(float length, float distance)
        {
            if (distance > length * HoldStretchMax)
                return Math.Min(GameMaxLength, distance / HoldTaut);
            return length;
        }

        /// <summary>An eased line is kept with a little slack, never pulling against the haul.</summary>
        public static float EaseLength(float length, float distance)
        {
            float wanted = distance + EaseSlack;
            return wanted > length ? Math.Min(GameMaxLength, wanted) : length;
        }

        /// <summary>
        /// Whether a hauled line waits because the vessel has surged along the dock: <paramref name="drift"/> is the
        /// vessel's movement along the dock since the heave began, <paramref name="along"/> the cosine of the line's
        /// pull along the same axis. Lines pulling the vessel further that way wait; the others carry on and bring it back.
        /// <paramref name="heldBack"/> says whether any hauled line leads the other way along the dock: with none (every
        /// line leading aft, say) nothing could bring her back, so the surge is accepted and the hauling goes on.
        /// </summary>
        public static bool PausedForDrift(float drift, float along, bool heldBack = true)
        {
            if (!heldBack || Math.Abs(drift) <= DriftAllowance || Math.Abs(along) < DriftLeadMin)
                return false;
            return Math.Sign(drift) == Math.Sign(along);
        }

        /// <summary>
        /// Whether a cleat's offset toward the dock can stand in for the gap at its line's end of the hull: only when the
        /// cleat lies about abeam of it. One well ahead or astern can be level with the hull's side while she lies clear of
        /// the dock altogether.
        /// </summary>
        public static bool CleatShowsGap(float cleatAlong, float fairleadAlong, float halfSpan) =>
            Math.Abs(cleatAlong - fairleadAlong) <= halfSpan / 2;

        /// <summary>
        /// The value to give the game's <c>ChangeRopeLength</c> to go from one length to another: it adds
        /// change * |change| to the squared length.
        /// </summary>
        public static float ChangeFor(float fromLength, float toLength)
        {
            float delta = toLength * toLength - fromLength * fromLength;
            return Math.Sign(delta) * (float)Math.Sqrt(Math.Abs(delta));
        }

        // ------------------------------------------------------------------ tending

        /// <summary>
        /// A tended line's horizontal reach (fairlead to cleat, across the water) from its length and the height
        /// between its ends, less the tending slack: what the tender keeps constant as the water rises and falls.
        /// </summary>
        public static float ReachFromLength(float length, float heightDifference)
        {
            float l = Math.Max(0f, length - TendSlack);
            float h = Math.Abs(heightDifference);
            return l > h ? (float)Math.Sqrt(l * l - h * h) : 0f;
        }

        /// <summary>
        /// The length a tended line should have: its reach, the height between its ends (smoothed over the swell) plus
        /// the swell's own rise and fall, and a little slack. Keeping the reach keeps the vessel where it was heaved to,
        /// whatever the tide does; the swell allowance keeps it from snubbing on every wave.
        /// </summary>
        public static float TendLength(float reach, float smoothedHeight, float heaveAmplitude)
        {
            float h = Math.Abs(smoothedHeight) + Math.Max(0f, heaveAmplitude);
            float length = (float)Math.Sqrt(reach * reach + h * h) + TendSlack;
            return Math.Max(MinLength(h), Math.Min(GameMaxLength, length));
        }

        /// <summary>Whether the tender should change a line from <paramref name="length"/> to <paramref name="wanted"/>.</summary>
        public static bool ShouldTend(float length, float wanted)
        {
            return Math.Abs(wanted - length) > TendDeadband;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;
    }

    /// <summary>
    /// Watches whether the heave is still getting anywhere: the gap must shrink by <see cref="MinProgress"/> within
    /// <see cref="Window"/> seconds of hauling, or the crew give up (a line fighting another, the anchor holding,
    /// the wind holding her off, or a hull that sits on something below the waterline).
    /// </summary>
    public sealed class HeaveProgress
    {
        public const float Window = 10f;
        public const float MinProgress = 0.05f;

        private float _bestGap = float.MaxValue;
        private float _bestAt;
        private bool _started;

        /// <summary>Records the gap at a time (seconds of hauling); true once it has stalled.</summary>
        public bool Record(float seconds, float gap)
        {
            if (!_started || gap < _bestGap - MinProgress)
            {
                _started = true;
                _bestGap = gap;
                _bestAt = seconds;
                return false;
            }
            return seconds - _bestAt >= Window;
        }

        /// <summary>Hauling paused (no crew at the line): the window starts again when it resumes.</summary>
        public void Pause(float seconds)
        {
            _bestAt = seconds;
        }
    }
}
