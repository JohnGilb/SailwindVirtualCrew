using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One sheet position of a square sail: its name and where it puts the two sheets (0 hauled in, 1 let out).</summary>
    public sealed class SquareStep
    {
        public string Label;
        public float Port;
        public float Starboard;
    }

    /// <summary>
    /// What the windows' sail pictures show, with no Unity in it: which positions a square sail offers, how far its
    /// yard really turns at each, and when a row of pictures has room for one line.
    /// </summary>
    public static class SailPictures
    {
        /// <summary>A yard that turns no further than this either way from square gets five positions, not nine.</summary>
        public const float FewStepsSwing = 45f;

        /// <summary>The narrowest a picture gets before its row splits.</summary>
        public const float LeastWidth = 38f;

        private static readonly string[] Fractions = { "1/4", "1/2", "3/4", "Full" };

        /// <summary>Whether a yard that swings between these hinge angles has room for nine positions worth telling apart.</summary>
        public static bool NineSteps(float minAngle, float maxAngle) => Math.Max(Math.Abs(minAngle), Math.Abs(maxAngle)) > FewStepsSwing + 0.01f;

        /// <summary>A square sail's positions from full port, through ahead, to full starboard.</summary>
        public static List<SquareStep> SquareSteps(bool nine)
        {
            var steps = new List<SquareStep>();
            int by = nine ? 1 : 2;
            for (int step = 4; step >= 1; step -= by)
                steps.Add(Step(false, step));
            steps.Add(new SquareStep { Label = "Ahead", Port = 0.5f, Starboard = 0.5f });
            for (int step = by; step <= 4; step += by)
                steps.Add(Step(true, step));
            return steps;
        }

        private static SquareStep Step(bool starboard, int step)
        {
            CommandWheel.DualTargets(WheelSailKind.Square, starboard, step / 4f, out float port, out float stbd);
            return new SquareStep { Label = Fractions[step - 1] + (starboard ? " Stbd" : " Port"), Port = port, Starboard = stbd };
        }

        /// <summary>The name of the position these sheets make, or null when they make none.</summary>
        public static string SquareLabel(float port, float starboard)
        {
            foreach (var step in SquareSteps(true))
                if (Math.Abs(step.Port - port) <= 0.01f && Math.Abs(step.Starboard - starboard) <= 0.01f)
                    return step.Label;
            return null;
        }

        /// <summary>
        /// The hinge angle a square sail's sheets hold it at. The port sheet sets the upper limit and the starboard one
        /// the lower, each running the whole swing, so with the two opposed (they add up to 1) both land here.
        /// </summary>
        public static float SquareAngle(float port, float starboard, float minAngle, float maxAngle)
        {
            float upper = minAngle + (maxAngle - minAngle) * port;
            float lower = maxAngle + (minAngle - maxAngle) * starboard;
            return (upper + lower) / 2f;
        }

        // A position's sheets run evenly from full port (0 and 1) through Ahead (half each) to full starboard, whatever the
        // yard's swing. The lengths that brace it there do so only when it swings as far each way; otherwise each side is
        // stretched to fit, so that Ahead is square to the hull and 1/2 Port half way from there to full port.

        /// <summary>The port sheet's length with the yard square to the hull, or as near as its swing allows.</summary>
        private static float SquareLength(float minAngle, float maxAngle)
        {
            float swing = maxAngle - minAngle;
            return Math.Abs(swing) < 0.01f ? 0.5f : Math.Max(0f, Math.Min(1f, -minAngle / swing));
        }

        /// <summary>How long the port sheet is at a position that asks <paramref name="port"/> of it.</summary>
        public static float PortLength(float port, float minAngle, float maxAngle)
        {
            float square = SquareLength(minAngle, maxAngle);
            return port <= 0.5f ? port * 2f * square : square + (port - 0.5f) * 2f * (1f - square);
        }

        /// <summary>How long the starboard sheet is at a position that asks <paramref name="starboard"/> of it.</summary>
        public static float StarboardLength(float starboard, float minAngle, float maxAngle) =>
            1f - PortLength(1f - starboard, minAngle, maxAngle);

        /// <summary><see cref="PortLength"/> the other way.</summary>
        public static float PortPosition(float length, float minAngle, float maxAngle)
        {
            float square = SquareLength(minAngle, maxAngle);
            if (Math.Abs(length - square) < 0.0001f) return 0.5f;
            return length < square ? length / square / 2f : 0.5f + (length - square) / (1f - square) / 2f;
        }

        /// <summary><see cref="StarboardLength"/> the other way.</summary>
        public static float StarboardPosition(float length, float minAngle, float maxAngle) =>
            1f - PortPosition(1f - length, minAngle, maxAngle);

        /// <summary>The angle a yard with this swing is braced to at a position.</summary>
        public static float StepAngle(SquareStep step, float minAngle, float maxAngle) =>
            SquareAngle(PortLength(step.Port, minAngle, maxAngle), StarboardLength(step.Starboard, minAngle, maxAngle), minAngle, maxAngle);

        /// <summary>Whether this many pictures fit side by side.</summary>
        public static bool OneLine(int count, float width, float spacing) =>
            count * LeastWidth + (count - 1) * spacing <= width + 0.01f;
    }
}
