using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>"Keep them coming until my wake-up call": the steward's drinks to a sleeping Captain (docs/Galley.md).</summary>
    [TestFixture]
    public class WakeUpCallRulesTests
    {
        private const int RumLiquid = 2, WineLiquid = 3, CiderLiquid = 8;
        private const float Rum = 18f, Wine = 12f, Cider = 6f;

        private static List<WakeUpCallRules.Stock> Rums(int units) =>
            new List<WakeUpCallRules.Stock> { new WakeUpCallRules.Stock(RumLiquid, Rum, units) };

        [Test]
        public void HoursUntilWrapsPastMidnight()
        {
            Assert.That(WakeUpCallRules.HoursUntil(22f, 6f), Is.EqualTo(8f).Within(1e-4));
            Assert.That(WakeUpCallRules.HoursUntil(2f, 6f), Is.EqualTo(4f).Within(1e-4));
            Assert.That(WakeUpCallRules.HoursUntil(6.5f, 6f), Is.EqualTo(23.5f).Within(1e-4));
        }

        [Test]
        public void NothingBelowTheHold()
        {
            var pour = WakeUpCallRules.Plan(89f, 100f, 0f, 6f, Rums(20));
            Assert.That(pour.Units, Is.EqualTo(0));
        }

        [Test]
        public void NothingWhenTheyWouldSleepToTheAlarmAnyway()
        {
            // 91 + 8/h reaches 99 in an hour: half an hour to go (and the walk) is short of that.
            Assert.That(WakeUpCallRules.Plan(91f, 100f, 0f, 0.5f, Rums(20)).Units, Is.EqualTo(0));
            // Sleep debt owed: the bar gains a fifth as fast.
            Assert.That(WakeUpCallRules.Plan(91f, 0f, 0f, 3f, Rums(20)).Units, Is.EqualTo(0));
        }

        [Test]
        public void HeldForAnAlarmADayAway()
        {
            Assert.That(WakeUpCallRules.Plan(95f, 100f, 0f, 23f, Rums(20)).Units, Is.GreaterThan(0));
        }

        [Test]
        public void NothingWithNoDrinkAboard()
        {
            Assert.That(WakeUpCallRules.Plan(95f, 100f, 0f, 4f, Rums(0)).Units, Is.EqualTo(0));
            Assert.That(WakeUpCallRules.Plan(95f, 100f, 0f, 4f, new List<WakeUpCallRules.Stock>()).Units, Is.EqualTo(0));
        }

        [Test]
        public void TheFinalDoseIsTheFewestThatReachTheAlarm()
        {
            var pour = WakeUpCallRules.Plan(92f, 100f, 0f, 1.5f, Rums(20));
            Assert.That(pour.Final, Is.True);
            Assert.That(pour.Units, Is.GreaterThan(0));
            float a = pour.Units * Rum;
            Assert.That(WakeUpCallRules.SleepsToAlarm(92f, 100f, a, 1.5f), Is.True);
            Assert.That(WakeUpCallRules.SleepsToAlarm(92f, 100f, a - Rum, 1.5f), Is.False);
        }

        [Test]
        public void NeverPastTheAlcoholCap()
        {
            int units = WakeUpCallRules.UnitsFor(95f, 100f, 95f, 11f, Rum, 20, out _);
            Assert.That(units, Is.LessThanOrEqualTo(1));
        }

        [Test]
        public void TheDrinkWithTheLeastAlcoholForTheJob()
        {
            var stocks = new List<WakeUpCallRules.Stock>
            {
                new WakeUpCallRules.Stock(RumLiquid, Rum, 20),
                new WakeUpCallRules.Stock(WineLiquid, Wine, 20),
                new WakeUpCallRules.Stock(CiderLiquid, Cider, 40),
            };
            var pour = WakeUpCallRules.Plan(91f, 100f, 0f, 6f, stocks);
            Assert.That(pour.Units, Is.GreaterThan(0));
            float poured = pour.Units * (pour.Liquid == RumLiquid ? Rum : pour.Liquid == WineLiquid ? Wine : Cider);
            foreach (var s in stocks)
            {
                int u = WakeUpCallRules.UnitsFor(91f, 100f, 0f, 6f, s.AlcoholPerUnit, s.Units, out _);
                if (u > 0)
                    Assert.That(poured, Is.LessThanOrEqualTo(u * s.AlcoholPerUnit + 0.001f), "liquid " + s.Liquid);
            }
        }

        // A night, closed loop: the steward looks every 0.1 h and the bars are stepped as the game steps them.
        [TestCase(40f, 100f, 10f, RumLiquid, Rum)]
        [TestCase(70f, 100f, 9f, RumLiquid, Rum)]
        [TestCase(20f, 100f, 11.5f, WineLiquid, Wine)]
        [TestCase(85f, 100f, 6f, CiderLiquid, Cider)]
        [TestCase(60f, 40f, 11f, RumLiquid, Rum)]
        [TestCase(50f, 100f, 23.5f, RumLiquid, Rum)]
        public void ANightWakesRestedAtTheAlarm(float sleep, float debt, float hoursToAlarm, int liquid, float perUnit) =>
            Night(sleep, debt, hoursToAlarm, liquid, perUnit);

        [Test]
        public void NightsOfEveryKindWakeRestedAtTheAlarm()
        {
            var drinks = new[] { (RumLiquid, Rum), (WineLiquid, Wine), (CiderLiquid, Cider) };
            var short_ = new System.Collections.Generic.List<string>();
            int nights = 0;
            float lowest = 100f, lowestHeld = 100f;
            foreach (var (liquid, perUnit) in drinks)
                for (float sleep = 0f; sleep <= 95f; sleep += 5f)
                    foreach (float debt in new[] { 100f, 80f, 30f })
                        for (float hours = 1f; hours <= 24f; hours += 0.5f)
                        {
                            float end = Night(sleep, debt, hours, liquid, perUnit, out bool needed, out string night, assertEnd: false, out float low);
                            if (!needed)
                                continue;
                            nights++;
                            lowest = System.Math.Min(lowest, end);
                            lowestHeld = System.Math.Min(lowestHeld, low);
                            if (end < 94.5f || low <= 85f)
                                short_.Add(night + " -> " + end.ToString("0.0") + " at the alarm, low " + low.ToString("0.0"));
                        }
            TestContext.WriteLine($"{nights} nights needing drink; lowest at the alarm {lowest:0.0}; lowest held {lowestHeld:0.0}; {short_.Count} short");
            foreach (var line in short_)
                TestContext.WriteLine(line);
            Assert.That(short_, Is.Empty);
        }

        private static void Night(float sleep, float debt, float hoursToAlarm, int liquid, float perUnit) =>
            Night(sleep, debt, hoursToAlarm, liquid, perUnit, out _, out _, assertEnd: true, out _);

        private static float Night(float sleep, float debt, float hoursToAlarm, int liquid, float perUnit,
                                   out bool needed, out string nightName, bool assertEnd, out float low)
        {
            string night = $"from {sleep} (debt {debt}) {hoursToAlarm} h to the alarm, liquid {liquid}";
            nightName = night;
            float s = sleep, d = debt, a = 0f;
            int stock = 200, poured = 0;
            float t = 0f, lowAfterHold = 100f;
            bool reachedHold = false;
            while (t < hoursToAlarm)
            {
                var pour = WakeUpCallRules.Plan(s, d, a, hoursToAlarm - t,
                    new List<WakeUpCallRules.Stock> { new WakeUpCallRules.Stock(liquid, perUnit, stock) });
                if (pour.Units > 0)
                {
                    a = System.Math.Min(100f, a + pour.Units * perUnit);
                    stock -= pour.Units;
                    poured += pour.Units;
                }
                for (int i = 0; i < 10 && t < hoursToAlarm; i++, t += DrunkenSleepRules.StepHours)
                {
                    DrunkenSleepRules.StepAsleep(ref s, ref d, ref a);
                    Assert.That(s, Is.LessThan(DrunkenSleepRules.Rested), $"{night}: woke early at {t:0.00} h ({poured} units)");
                    if (s >= WakeUpCallRules.Hold)
                        reachedHold = true;
                    if (reachedHold && s < lowAfterHold)
                        lowAfterHold = s;
                }
            }

            // Only a Captain who would have woken before the alarm undosed can be brought to it rested.
            needed = !WakeUpCallRules.SleepsToAlarm(sleep, debt, 0f, hoursToAlarm);
            if (needed && assertEnd)
            {
                Assert.That(s, Is.InRange(95f, 100f), $"{night}: energy at the alarm ({poured} units)");
                Assert.That(lowAfterHold, Is.GreaterThan(80f), $"{night}: kept near the hold, not drained");
            }
            low = reachedHold ? lowAfterHold : 100f;
            return s;
        }
    }
}
