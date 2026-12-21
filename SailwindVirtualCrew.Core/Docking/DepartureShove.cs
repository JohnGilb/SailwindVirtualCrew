using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// How the hands shove her off when the crew take her out of harbour (docs/Departure.md): bodily sideways, or with her bow
    /// first, so that she lies better to the wind and to the way out. Swung, her stern goes in toward the quay, so she
    /// has to be well off before she is far round: the swing is let on only as fast as she gains room for it. No Unity in it.
    /// </summary>
    public static class DepartureShove
    {
        /// <summary>Metres she is pushed off when she isn't swung: what Shove Off gains.</summary>
        public const float Bodily = 4f;
        /// <summary>Swung, the end that stays is this much further off the quay than it was: at first, and at last.</summary>
        private const float FirstGap = 0.8f, LastGap = 2.5f;
        /// <summary>The fastest she is swung (degrees a second), and how hard (degrees a second, each second).</summary>
        public const float MostTurning = 25f, TurnPush = 40f;
        /// <summary>However far she has got, the hands let go after this many seconds.</summary>
        public const float LongestSeconds = 9f;
        /// <summary>Round and off enough to let go.</summary>
        private const float NearlyRound = 3f, NearlyOff = 0.3f;
        private const float Rad = (float)(Math.PI / 180);

        /// <summary>Degrees her bow may be pushed out. (Pushing the stern out gave no way out that these don't, on the desktop.)</summary>
        private static readonly float[] BowOut = { 30f, 60f, 90f };
        /// <summary>What a swing costs against a plain shove, in seconds: a little, and more the further.</summary>
        private const float SwingCost = 10f, SwingCostEach = 0.2f;

        /// <summary>
        /// Metres she must be off before she may be swung this far, so that the corner of her that swings in gets no nearer the
        /// quay than it was. <paramref name="end"/> is the length from her middle to the end that stays.
        /// </summary>
        public static float RoomFor(float degrees, float end, float halfBeam)
        {
            // The corner reaches out furthest when it lies square to the quay.
            float widest = (float)Math.Atan2(end, halfBeam), a = Math.Min(Math.Abs(degrees) * Rad, widest);
            return end * (float)Math.Sin(a) - halfBeam * (1f - (float)Math.Cos(a));
        }

        /// <summary>Metres to push her off in all for a swing of so many degrees.</summary>
        public static float Distance(float degrees, float end, float halfBeam) =>
            Math.Abs(degrees) < 0.5f ? Bodily : LastGap + RoomFor(degrees, end, halfBeam);

        /// <summary>How far round she may be, having gained so many metres, on the way to <paramref name="degrees"/>.</summary>
        public static float MaySwing(float degrees, float gained, float end, float halfBeam)
        {
            float most = Math.Abs(degrees);
            if (gained >= FirstGap + RoomFor(most, end, halfBeam)) return degrees;
            float low = 0f, high = Math.Min(most, (float)Math.Atan2(end, halfBeam) / Rad);
            for (int i = 0; i < 12; i++)
            {
                float middle = (low + high) / 2f;
                if (gained >= FirstGap + RoomFor(middle, end, halfBeam)) low = middle;
                else high = middle;
            }
            return Math.Sign(degrees) * low;
        }

        /// <summary>
        /// The push on her turning (degrees a second, each second) to bring her round to <paramref name="wanted"/> degrees and
        /// stop her there. It works against whatever else turns her, so it can also hold her back.
        /// </summary>
        public static float Turn(float wanted, float now, float turning, float step)
        {
            if (step <= 0f) return 0f;
            float speed = Math.Max(-MostTurning, Math.Min(MostTurning, (wanted - now) * 2f));
            return Math.Max(-TurnPush, Math.Min(TurnPush, (speed - turning) / step));
        }

        /// <summary>The hands may let go.</summary>
        public static bool Over(float elapsed, float gained, float distance, float swung, float swing) =>
            elapsed >= LongestSeconds || gained >= distance - NearlyOff && Math.Abs(swing - swung) < NearlyRound;

        /// <summary>Degrees between the headings she may be turned to on the spot, cast off already.</summary>
        public const float TurnedEvery = 30f;

        /// <summary>
        /// Cast off already, among the quays: as she lies, and turned on the spot by the help to every <see cref="TurnedEvery"/> degrees
        /// she has room to turn to, either way round. Head to wind she can't make sail, but turned she may. The cost is the time the
        /// turn takes (as a swing).
        /// </summary>
        public static List<DepartureStart> Turned(DockingHarbour harbour, DepartureStart lying)
        {
            var all = new List<DepartureStart> { lying };
            float least = Math.Min(1f, harbour.HullClearance(lying.X, lying.Z, lying.Heading * Rad)) - 0.3f;
            foreach (float way in new[] { 1f, -1f })
                for (float turn = TurnedEvery; turn <= 180f - (way < 0f ? TurnedEvery : 0f); turn += TurnedEvery)
                {
                    bool room = true;
                    for (float a = 5f; a <= turn && room; a += 5f)
                        room = harbour.HullClearance(lying.X, lying.Z, (lying.Heading + way * a) * Rad) >= least;
                    // Further round the same way is no better off.
                    if (!room) break;
                    var at = lying;
                    at.Heading = lying.Heading + way * turn;
                    at.Swing = way * turn;
                    at.Cost = lying.Cost + turn * SwingCostEach;
                    all.Add(at);
                }
            return all;
        }

        /// <summary>
        /// Where the hands may leave her: shoved bodily, or swung with her bow out, as long as she comes no nearer anything
        /// on the way than she lies now. <paramref name="quayToStarboard"/> says which side she lies to.
        /// </summary>
        public static List<DepartureStart> Starts(DockingHarbour harbour, DockingShip ship, DepartureStart lying, bool quayToStarboard)
        {
            var all = new List<DepartureStart>();
            float away = quayToStarboard ? -1f : 1f;
            Add(0f, Bodily);
            // In a narrow slip that takes her too near the other side.
            Add(0f, Bodily / 2f);
            foreach (float a in BowOut) Add(away * a, Distance(away * a, ship.Stern, ship.HalfBeam));
            return all;

            void Add(float swing, float distance)
            {
                float end = ship.Stern;
                float least = Math.Min(0.3f, harbour.HullClearance(lying.X, lying.Z, lying.Heading * Rad)) - 0.3f;
                DepartureStart at = lying;
                for (float off = 0.5f; ; off += 0.5f)
                {
                    off = Math.Min(off, distance);
                    at = lying.Shoved(away * off);
                    at.Heading = lying.Heading + (off >= distance ? swing : MaySwing(swing, off, end, ship.HalfBeam));
                    if (harbour.HullClearance(at.X, at.Z, at.Heading * Rad) < least) return;
                    if (off >= distance) break;
                }
                at.Swing = swing;
                at.Off = distance;
                at.Cost = lying.Cost + (swing == 0f ? Bodily - distance : SwingCost + Math.Abs(swing) * SwingCostEach);
                all.Add(at);
            }
        }
    }
}
