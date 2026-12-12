using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A speech balloon to place: the speaker's head on screen and the balloon's size (screen units, y up).</summary>
    public struct BalloonItem
    {
        public float AnchorX, AnchorY;
        public float Width, Height;

        public BalloonItem(float anchorX, float anchorY, float width, float height)
        {
            AnchorX = anchorX;
            AnchorY = anchorY;
            Width = width;
            Height = height;
        }
    }

    /// <summary>Where a balloon goes: its centre x and bottom y on screen.</summary>
    public struct BalloonSpot
    {
        public float X, Y;

        public BalloonSpot(float x, float y)
        {
            X = x;
            Y = y;
        }

        public override string ToString() => X.ToString("0") + "," + Y.ToString("0");
    }

    /// <summary>
    /// Lays out the crew's speech balloons on screen (comic style): each wants to sit centred just above its
    /// speaker's head; where balloons would overlap they slide apart sideways, or the higher one moves up when they are
    /// stacked more than side by side, and none leaves the screen. Pure, so it is unit tested; the plugin eases each
    /// balloon towards its spot so the reflow is smooth, and draws the tail back to the head wherever it ends up.
    /// </summary>
    public static class BalloonLayout
    {
        /// <summary>Space between a balloon's bottom and the head (room for the tail).</summary>
        public const float TailGap = 26f;
        /// <summary>Space kept between balloons, and from the screen edge.</summary>
        public const float Spacing = 8f;

        /// <summary>Spots for <paramref name="items"/> on a screen <paramref name="screenWidth"/> × <paramref name="screenHeight"/>.</summary>
        public static BalloonSpot[] Solve(IReadOnlyList<BalloonItem> items, float screenWidth, float screenHeight,
            float tailGap = TailGap, float spacing = Spacing, int iterations = 40)
        {
            int n = items?.Count ?? 0;
            var spots = new BalloonSpot[n];
            for (int i = 0; i < n; i++)
                spots[i] = Clamp(new BalloonSpot(items[i].AnchorX, items[i].AnchorY + tailGap), items[i], screenWidth, screenHeight, spacing);

            for (int it = 0; it < iterations; it++)
            {
                bool moved = false;
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                    {
                        var a = items[i];
                        var b = items[j];
                        float ox = Math.Min(spots[i].X + a.Width / 2, spots[j].X + b.Width / 2)
                                   - Math.Max(spots[i].X - a.Width / 2, spots[j].X - b.Width / 2) + spacing;
                        float oy = Math.Min(spots[i].Y + a.Height, spots[j].Y + b.Height) - Math.Max(spots[i].Y, spots[j].Y) + spacing;
                        if (ox <= 0.01f || oy <= 0.01f)
                            continue;
                        moved = true;
                        // Stacked more than side by side, the higher one moves up, unless the top of the screen leaves
                        // it no room: then they slide apart sideways after all.
                        bool iHigher = spots[i].Y > spots[j].Y || spots[i].Y == spots[j].Y && (a.AnchorY > b.AnchorY || a.AnchorY == b.AnchorY && i > j);
                        var high = iHigher ? a : b;
                        float highY = iHigher ? spots[i].Y : spots[j].Y;
                        bool roomAbove = highY + oy <= screenHeight - high.Height - spacing;
                        if (ox <= oy || !roomAbove)
                        {
                            // Side by side: each slides half the overlap away, keeping their speakers' order.
                            bool iLeft = spots[i].X < spots[j].X || spots[i].X == spots[j].X && (a.AnchorX < b.AnchorX || a.AnchorX == b.AnchorX && i < j);
                            float half = ox / 2f;
                            spots[i].X += iLeft ? -half : half;
                            spots[j].X += iLeft ? half : -half;
                        }
                        else
                        {
                            // Stacked: the higher one moves up clear (never down over a head).
                            if (iHigher) spots[i].Y += oy;
                            else spots[j].Y += oy;
                        }
                        spots[i] = Clamp(spots[i], a, screenWidth, screenHeight, spacing);
                        spots[j] = Clamp(spots[j], b, screenWidth, screenHeight, spacing);
                    }
                if (!moved)
                    break;
            }
            return spots;
        }

        private static BalloonSpot Clamp(BalloonSpot s, BalloonItem item, float width, float height, float margin)
        {
            float minX = item.Width / 2 + margin, maxX = width - item.Width / 2 - margin;
            float minY = margin, maxY = height - item.Height - margin;
            s.X = maxX < minX ? width / 2 : Math.Max(minX, Math.Min(maxX, s.X));
            s.Y = maxY < minY ? margin : Math.Max(minY, Math.Min(maxY, s.Y));
            return s;
        }

        /// <summary>
        /// Where the tail leaves a balloon (local to its bottom-left corner, y up) for a head at
        /// (<paramref name="headX"/>, <paramref name="headY"/>), also local: on the edge facing the head, kept clear of
        /// the rounded corners. <paramref name="edge"/> is 0 bottom, 1 top, 2 left, 3 right.
        /// </summary>
        public static void TailBase(float width, float height, float headX, float headY, float inset,
            out float baseX, out float baseY, out int edge)
        {
            float cx = Math.Max(inset, Math.Min(width - inset, headX));
            float cy = Math.Max(inset, Math.Min(height - inset, headY));
            if (headY <= 0) { edge = 0; baseX = cx; baseY = 0; }
            else if (headY >= height) { edge = 1; baseX = cx; baseY = height; }
            else if (headX <= width / 2) { edge = 2; baseX = 0; baseY = cy; }
            else { edge = 3; baseX = width; baseY = cy; }
        }

        /// <summary>Whether two placed balloons overlap (for tests and the harness).</summary>
        public static bool Overlap(BalloonSpot a, BalloonItem ai, BalloonSpot b, BalloonItem bi) =>
            Math.Min(a.X + ai.Width / 2, b.X + bi.Width / 2) > Math.Max(a.X - ai.Width / 2, b.X - bi.Width / 2)
            && Math.Min(a.Y + ai.Height, b.Y + bi.Height) > Math.Max(a.Y, b.Y);
    }
}
