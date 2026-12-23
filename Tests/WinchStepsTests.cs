using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crewed winches at the speed time runs while the Captain sleeps.</summary>
    [TestFixture]
    public class WinchStepsTests
    {
        private const float RotationSpeed = 10f;

        // The game's winch for one step: turn, then read the turn back within half a turn either way.
        private static float Step(float length, float target, float maxPower, float seconds, int steps, float gear)
        {
            for (int i = 0; i < steps; i++)
            {
                float input = WinchSteps.Power(length - target, maxPower);
                if (input > 1f) input = Math.Max(input, 9.44f);
                input = WinchSteps.Land(input, length - target, seconds / steps, RotationSpeed, gear);
                float turn = WinchSteps.TurnDegrees(input / steps, seconds, RotationSpeed);
                while (turn > 180f) turn -= 360f;
                while (turn < -180f) turn += 360f;
                length = Math.Max(0f, Math.Min(1f, length - turn / 360f / gear));
            }
            return length;
        }

        [Test]
        public void OrdinaryFramesAreTakenWhole()
        {
            Assert.That(WinchSteps.For(1f / 60f, RotationSpeed), Is.EqualTo(1));
            Assert.That(WinchSteps.For(1f / 20f, RotationSpeed), Is.EqualTo(1));
            Assert.That(WinchSteps.For(0f, RotationSpeed), Is.EqualTo(1));
        }

        [Test]
        public void NoStepReachesHalfATurn()
        {
            foreach (float speed in new[] { 8f, 10f, 40f })
                for (float dt = 0.01f; dt < 6f; dt += 0.01f)
                {
                    float turn = WinchSteps.TurnDegrees(WinchSteps.MaxInput / WinchSteps.For(dt, speed), dt, speed);
                    Assert.That(turn, Is.LessThan(180f), "dt " + dt + " speed " + speed);
                }
        }

        // Seen in play 2026-12-14: asleep, sheets ordered from 0 to 25% stayed under 8% until the Captain woke.
        [Test]
        public void TakenWholeASleepingFrameHaulsInASheetBeingEased()
        {
            Assert.That(Step(0.1f, 0.5f, 25f, 16f * 0.045f, 1, 8f), Is.LessThan(0.1f));
        }

        [Test]
        public void RopesReachTheirTargetAsleep()
        {
            foreach (float frame in new[] { 0.017f, 0.045f, 0.074f, 0.15f })
                foreach (int strength in new[] { 1, 3, 5, 7 })
                    foreach (float gear in new[] { 3f, 8f, 24f })
                        foreach (var move in new[] { new[] { 0f, 0.25f }, new[] { 0.24f, 0.5f }, new[] { 0.5f, 0f }, new[] { 0f, 1f } })
                        {
                            float dt = 16f * frame, length = move[0];
                            for (float t = 0f; t < 240f; t += dt)
                                length = Step(length, move[1], strength * 5f, dt, WinchSteps.For(dt, RotationSpeed), gear);
                            Assert.That(length, Is.EqualTo(move[1]).Within(0.0005f),
                                "frame " + frame + " strength " + strength + " gear " + gear + " to " + move[1]);
                        }
        }

        [Test]
        public void RopesLandOnTheirTargetWithoutPassingIt()
        {
            foreach (float dt in new[] { 1f / 144f, 1f / 60f, 0.1f, 0.33f, 1.2f })
                foreach (int strength in new[] { 1, 5, 7 })
                    foreach (float gear in new[] { 3f, 8f, 24f })
                        foreach (var move in new[] { new[] { 0.2f, 0.5f }, new[] { 0.5f, 0.2f }, new[] { 0.5f, 0.498f }, new[] { 0.498f, 0.5f } })
                        {
                            string label = "dt " + dt + " strength " + strength + " gear " + gear + " " + move[0] + " to " + move[1];
                            float length = move[0], side = Math.Sign(move[0] - move[1]);
                            for (float t = 0f; t < 60f; t += dt)
                            {
                                length = Step(length, move[1], strength * 5f, dt, WinchSteps.For(dt, RotationSpeed), gear);
                                Assert.That((length - move[1]) * side, Is.GreaterThan(-1e-5f), "passed it: " + label);
                            }
                            Assert.That(length, Is.EqualTo(move[1]).Within(1e-5f), label);
                        }
        }

        [Test]
        public void TheLastStretchDoesNotCrawl()
        {
            // The heaviest gearing and the weakest hand, over the last 1.5% (which used to be left undone).
            float length = 0.485f, t = 0f;
            for (; Math.Abs(length - 0.5f) > 0.0005f && t < 60f; t += 1f / 60f)
                length = Step(length, 0.5f, 5f, 1f / 60f, 1, 24f);
            Assert.That(t, Is.LessThan(3f));
        }

        [Test]
        public void AWinchIsNeverTurnedAwayFromItsTarget()
        {
            // The game's quick release (the Captain running) while a hauled rope is held.
            Assert.That(WinchSteps.Land(-100f, 0.2f, 0.02f, RotationSpeed, 8f), Is.Zero);
            Assert.That(WinchSteps.Land(-100f, 0f, 0.02f, RotationSpeed, 8f), Is.Zero);
        }
    }
}
