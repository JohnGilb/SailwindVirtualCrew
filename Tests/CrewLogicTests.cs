using System;
using System.Linq;
using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class CrewmanTests
    {
        [Test]
        public void RandomCrewHaveStatsInRangeAndAdvertiseNearTheTruth()
        {
            var rng = new Random(1234);
            for (int i = 0; i < 500; i++)
            {
                var c = new Crewman("C" + i, ShipRole.Deckhand, rng);
                var d = c.ToSaveData();
                foreach (var (trueStat, adv) in new[] { (d.strength, d.advStrength), (d.dexterity, d.advDexterity), (d.constitution, d.advConstitution),
                                                         (d.intelligence, d.advIntelligence), (d.wisdom, d.advWisdom), (d.charisma, d.advCharisma) })
                {
                    Assert.That(trueStat, Is.InRange(1, 5));
                    Assert.That(adv, Is.InRange(Math.Max(1, trueStat - 1), trueStat + 3), "advertised is true -1..+3, at least 1");
                }
                Assert.That(c.ModelIndex, Is.InRange(0, 63));
                Assert.That(c.CurrentStamina, Is.EqualTo(c.MaxStamina), "new hires start rested");
            }
        }

        [TestCase(1, 720)]
        [TestCase(3, 960)]
        [TestCase(5, 1200)]
        public void MaxStaminaScalesWithConstitution(int constitution, int expected)
        {
            var c = new Crewman("X", ShipRole.Pilot, 3, 3, constitution, 3, 3, 3, 3, 3, 3, 3, 3, 3);
            Assert.That(c.MaxStamina, Is.EqualTo(expected));
        }

        [Test]
        public void StaminaClampsAndExhaustion()
        {
            var c = new Crewman("X", ShipRole.Deckhand, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3);
            c.DrainStamina(5000f);
            Assert.That(c.CurrentStamina, Is.EqualTo(0f));
            Assert.That(c.IsExhausted, Is.True);
            Assert.That(c.FatigueTag, Is.EqualTo("Exhausted"));
            c.RestoreStamina(5000f);
            Assert.That(c.CurrentStamina, Is.EqualTo(c.MaxStamina));
            Assert.That(c.IsExhausted, Is.False);
            Assert.That(c.FatigueTag, Is.EqualTo("Fresh"));
        }

        [Test]
        public void AdrenalineCrashLastsUntilFullyRested()
        {
            var c = new Crewman("X", ShipRole.Deckhand, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, currentStamina: 500f);
            c.AdrenalineCrash = true;
            Assert.That(c.IsExhausted, Is.True, "a crash keeps them exhausted whatever their energy");
            c.RestoreStamina(100f);
            Assert.That(c.AdrenalineCrash, Is.True, "partial rest does not clear it");
            c.RestoreStamina(10000f);
            Assert.That(c.AdrenalineCrash, Is.False);
            c.AdrenalineCrash = true;
            c.SetStaminaToMax();
            Assert.That(c.AdrenalineCrash, Is.False);
        }

        [TestCase(700f, "Fresh")]
        [TestCase(600f, "Well")]
        [TestCase(360f, "Flagging")]
        [TestCase(120f, "Tired")]
        [TestCase(0f, "Exhausted")]
        public void FatigueTagThresholds(float stamina, string tag)
        {
            var c = new Crewman("X", ShipRole.Deckhand, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, currentStamina: stamina);
            Assert.That(c.FatigueTag, Is.EqualTo(tag));
        }

        [Test]
        public void EveryRoleHasAnAdvertisedStatLine()
        {
            foreach (ShipRole role in Enum.GetValues(typeof(ShipRole)))
            {
                var c = new Crewman("X", role, 1, 2, 3, 4, 5, 1, 1, 2, 3, 4, 5, 1);
                const string line = @"^(Str|Dex|Con|Int|Wis|Cha): \d+    (Str|Dex|Con|Int|Wis|Cha): \d+$";
                Assert.That(c.AdvertisedStatLine(), Does.Match(line), role.ToString());
                Assert.That(c.TrueStatLine(), Does.Match(line), role.ToString());
            }
        }

        [Test]
        public void FirstOfficerDisplayName()
        {
            Assert.That(ShipRole.ChiefOfficer.DisplayName(), Is.EqualTo("First Officer"));
            Assert.That(ShipRole.Deckhand.DisplayName(), Is.EqualTo("Deckhand"));
        }
    }

    [TestFixture]
    public class LegendaryCrewCatalogTests
    {
        [Test]
        public void IdsNamesAndModelsAreUnique()
        {
            var all = LegendaryCrewCatalog.All;
            Assert.That(all.Select(d => d.Id), Is.Unique);
            Assert.That(all.Select(d => d.Name), Is.Unique);
            Assert.That(all.Select(d => d.ModelIndex), Is.Unique);
            Assert.That(all.All(d => !string.IsNullOrWhiteSpace(d.HomePort)));
        }

        [TestCase("Sen'na", "Sen na")]
        [TestCase("Al'Nilem", "alnilem")]
        [TestCase("Aestra Abbey", "AestraAbbey")]
        public void PortNamesMatchIgnoringPunctuationSpacesAndCase(string expected, string actual)
        {
            Assert.That(LegendaryCrewCatalog.IsPortMatch(expected, actual), Is.True);
        }

        [Test]
        public void ForPortFindsTheirHomePort()
        {
            foreach (var d in LegendaryCrewCatalog.All)
                Assert.That(LegendaryCrewCatalog.ForPort(d.HomePort.ToUpperInvariant()), Has.Member(d));
            Assert.That(LegendaryCrewCatalog.ForPort("Nowhere"), Is.Empty);
        }

        [Test]
        public void CreatedLegendsAreMaxedAndKeepTheirId()
        {
            foreach (var d in LegendaryCrewCatalog.All)
            {
                Crewman c = LegendaryCrewCatalog.Create(d);
                Assert.That(c.Id, Is.EqualTo(d.Id));
                Assert.That(c.Role, Is.EqualTo(d.Role));
                var s = c.ToSaveData();
                Assert.That(new[] { s.strength, s.dexterity, s.constitution, s.intelligence, s.wisdom, s.charisma }, Is.All.EqualTo(5));
                Assert.That(LegendaryCrewCatalog.IsLegendaryId(c.Id.ToUpperInvariant()), Is.True);
            }
        }
    }

    [TestFixture]
    public class PilotDrowsinessTests
    {
        // Every draw is the same value: exponential draws land at the mean (u = 1 - e^-1), uniforms in the middle.
        private sealed class FixedRandom : SailwindVirtualCrew.Core.IRandom
        {
            private readonly double _v;
            public FixedRandom(double v) { _v = v; }
            public double NextDouble() => _v;
            public int Next(int minInclusive, int maxExclusive) => minInclusive;
        }

        private static PilotDrowsiness Make(double v = 0.3) => new PilotDrowsiness(new FixedRandom(v));

        // Ticks in 0.1 s steps until an event other than None, or the time runs out.
        private static DrowseEvent RunUntilEvent(PilotDrowsiness d, float seconds, bool smallHours = false, float command = 0f)
        {
            for (float t = 0f; t < seconds; t += 0.1f)
            {
                var ev = d.Tick(0.1f, true, smallHours, command);
                if (ev != DrowseEvent.None) return ev;
            }
            return DrowseEvent.None;
        }

        [Test]
        public void InactiveUntilAnExhaustedPilotSteers()
        {
            var d = Make();
            Assert.That(d.Tick(1f, false, false, 0.2f), Is.EqualTo(DrowseEvent.None));
            Assert.That(d.Active, Is.False);
            Assert.That(d.GainScaleP, Is.EqualTo(1f));
            d.Tick(0.1f, true, false, 0f);
            Assert.That(d.State, Is.EqualTo(PilotDrowsiness.Phase.Alert));
            Assert.That(d.NextSleepIn, Is.GreaterThanOrEqualTo(PilotDrowsiness.MinIntervalSeconds));
        }

        [Test]
        public void WarnsThenSleepsThenJoltsThenSteadies()
        {
            var d = Make(0.3); // 0.3 < WarnChance: this one is warned of
            d.Tick(0.1f, true, false, 0f);
            float due = d.NextSleepIn;
            Assert.That(RunUntilEvent(d, due + 1f), Is.EqualTo(DrowseEvent.Warn));
            Assert.That(d.NextSleepIn, Is.LessThanOrEqualTo(PilotDrowsiness.WarnLeadSeconds).And.GreaterThan(PilotDrowsiness.WarnLeadSeconds - 0.2f));
            Assert.That(RunUntilEvent(d, 20f, command: 0.1f), Is.EqualTo(DrowseEvent.FellAsleep));
            Assert.That(d.Asleep, Is.True);
            Assert.That(Math.Abs(d.Slump), Is.InRange(PilotDrowsiness.SlumpMin, PilotDrowsiness.SlumpMax));
            Assert.That(RunUntilEvent(d, 30f, command: 0.1f), Is.EqualTo(DrowseEvent.Jolted));
            Assert.That(d.GainScaleP, Is.GreaterThan(2f), "jolted awake: over-correcting");
            Assert.That(d.GainScaleD, Is.LessThan(0.5f), "and barely damping");
            Assert.That(RunUntilEvent(d, PilotDrowsiness.GroggySeconds + 1f), Is.EqualTo(DrowseEvent.Steadied));
            Assert.That(d.GainScaleP, Is.EqualTo(1f));
            Assert.That(d.State, Is.EqualTo(PilotDrowsiness.Phase.Alert));
        }

        [Test]
        public void TheSlackWheelSagsFromTheLastCommandTowardTheSlump()
        {
            var d = Make();
            d.Tick(0.1f, true, false, 0.05f);
            d.ForceSleep(0.05f);
            Assert.That(d.Command, Is.EqualTo(0.05f));
            for (int i = 0; i < 20; i++) d.Tick(0.1f, true, false, 0.9f);
            Assert.That(Math.Abs(d.Command - d.Slump), Is.LessThan(Math.Abs(0.05f - d.Slump) * 0.5f), "two seconds in: most of the way to the slump");
            Assert.That(d.Command, Is.Not.EqualTo(0.9f), "the controller's command is ignored while asleep");
        }

        [Test]
        public void APokeEndsSleepAndGrogginessAndHoldsOffForAMinute()
        {
            var d = Make();
            d.Tick(0.1f, true, false, 0f);
            d.ForceSleep(0f);
            Assert.That(d.Poke(false), Is.EqualTo(PilotDrowsiness.Phase.Asleep));
            Assert.That(d.State, Is.EqualTo(PilotDrowsiness.Phase.Alert));
            Assert.That(d.NextSleepIn, Is.GreaterThanOrEqualTo(PilotDrowsiness.PokeAlertSeconds));
            Assert.That(RunUntilEvent(d, PilotDrowsiness.PokeAlertSeconds - PilotDrowsiness.WarnLeadSeconds - 0.5f), Is.EqualTo(DrowseEvent.None));

            var g = Make();
            g.Tick(0.1f, true, false, 0f);
            g.ForceSleep(0f);
            RunUntilEvent(g, 30f); // Jolted
            Assert.That(g.State, Is.EqualTo(PilotDrowsiness.Phase.Groggy));
            Assert.That(g.Poke(false), Is.EqualTo(PilotDrowsiness.Phase.Groggy));
            Assert.That(g.GainScaleP, Is.EqualTo(1f), "the over-correction is cleared");

            Assert.That(Make().Poke(false), Is.EqualTo(PilotDrowsiness.Phase.Inactive), "nothing to poke without a drowsy pilot");
        }

        [Test]
        public void MicrosleepsComeSoonerTheLongerExhaustedAndInTheSmallHours()
        {
            var d = Make();
            d.Tick(0.1f, true, false, 0f);
            float fresh = d.MeanInterval(false);
            Assert.That(d.MeanInterval(true), Is.EqualTo(fresh * PilotDrowsiness.SmallHoursFactor).Within(1e-3f));
            d.Poke(false); // keep it awake while the hours pass
            for (int i = 0; i < 100; i++)
            {
                d.Tick(PilotDrowsiness.WornAfterSeconds / 100f, true, false, 0f);
                if (d.Asleep || d.State == PilotDrowsiness.Phase.Groggy) d.Poke(false);
            }
            Assert.That(d.Wear, Is.EqualTo(1f));
            Assert.That(d.MeanInterval(false), Is.EqualTo(PilotDrowsiness.MeanIntervalWorn).Within(1e-3f));
        }

        [Test]
        public void StoppingResetsEverything()
        {
            var d = Make();
            d.Tick(0.1f, true, false, 0f);
            d.ForceSleep(0f);
            d.Tick(0.1f, false, false, 0f);
            Assert.That(d.State, Is.EqualTo(PilotDrowsiness.Phase.Inactive));
            Assert.That(d.ExhaustedFor, Is.EqualTo(0f));
            Assert.That(d.GainScaleP, Is.EqualTo(1f));
        }
    }

    [TestFixture]
    public class PilotControllerTests
    {
        [TestCase(0f, 0f)]
        [TestCase(360f, 0f)]
        [TestCase(-10f, 350f)]
        [TestCase(725f, 5f)]
        public void NormalizeWrapsToZeroThroughThreeSixty(float input, float expected)
        {
            Assert.That(PilotController.Normalize(input), Is.EqualTo(expected).Within(1e-4f));
        }

        [Test]
        public void GainScalesMultiplyTheProportionalAndDerivativeTerms()
        {
            var p = new PilotController { Kp = 0.1f, Kd = 0.05f, GainScaleP = 2.5f, GainScaleD = 0.3f };
            p.SetTarget(90f);
            Assert.That(p.Tick(100f, 0.1f, 2f), Is.EqualTo(0.1f * 2.5f * 10f + 0.05f * 0.3f * 2f).Within(1e-5f));
        }

        [Test]
        public void NoTargetMeansNoOutput()
        {
            var p = new PilotController();
            Assert.That(p.Tick(123f, 0.1f), Is.EqualTo(0f));
        }

        [Test]
        public void SteersPortWhenClockwiseOfTarget()
        {
            var p = new PilotController { Kd = 0f };
            p.SetTarget(90f);
            Assert.That(p.Tick(100f, 0.1f), Is.GreaterThan(0f), "current clockwise of target -> positive (port)");
            var q = new PilotController { Kd = 0f };
            q.SetTarget(90f);
            Assert.That(q.Tick(80f, 0.1f), Is.LessThan(0f), "anticlockwise -> negative (starboard)");
        }

        [Test]
        public void TakesTheShortWayAcrossNorth()
        {
            var p = new PilotController { Kd = 0f };
            p.SetTarget(359f);
            float output = p.Tick(1f, 0.1f);
            Assert.That(output, Is.EqualTo(p.Kp * 2f).Within(1e-3f), "1 deg is 2 deg clockwise of 359, not 358 anticlockwise");
        }

        [Test]
        public void OppositeHeadingDoesNotFlipFlop()
        {
            // Around 180 deg off target the shortest-turn sign flips with tiny heading noise; the controller
            // should commit to one direction instead of alternating.
            var p = new PilotController { Kd = 0f };
            p.SetTarget(0f);
            float first = Math.Sign(p.Tick(179.5f, 0.1f));
            foreach (float h in new[] { 180.5f, 179.8f, 180.2f, 181f, 179f })
                Assert.That(Math.Sign(p.Tick(h, 0.1f)), Is.EqualTo(first), "heading " + h);
        }

        [Test]
        public void AsternTheHelmIsReversed()
        {
            var p = new PilotController { Kd = 0.05f };
            p.SetTarget(90f);
            float ahead = p.Tick(100f, 0.1f, 2f);
            Assert.That(p.UpdateSternway(-1f), Is.True, "making sternway");
            Assert.That(p.Astern, Is.True);
            Assert.That(p.Tick(100f, 0.1f, 2f), Is.EqualTo(-ahead).Within(1e-5f), "same error and turn -> opposite wheel");
        }

        [Test]
        public void SternwayHasHysteresis()
        {
            var p = new PilotController();
            Assert.That(p.UpdateSternway(-0.05f), Is.False, "barely drifting back is not yet sternway");
            Assert.That(p.UpdateSternway(-0.2f), Is.True);
            Assert.That(p.UpdateSternway(0.05f), Is.False, "dead in the water stays astern");
            Assert.That(p.Astern, Is.True);
            Assert.That(p.UpdateSternway(0.2f), Is.True, "headway again");
            Assert.That(p.Astern, Is.False);
        }

        [Test]
        public void MeasuredHeadingRateReplacesTheDifferencedDerivative()
        {
            // On target, heading steady between ticks: only the measured rate can produce a derivative term.
            var p = new PilotController { Kp = 0f, Kd = 0.05f };
            p.SetTarget(90f);
            p.Tick(90f, 0.1f, 0f);
            Assert.That(p.Tick(90f, 0.1f, 2f), Is.EqualTo(0.1f).Within(1e-5f), "turning clockwise -> port, Kd * rate");
            Assert.That(p.Tick(90f, 0.1f), Is.EqualTo(0f).Within(1e-5f), "without a rate it differences the error");
        }

        [Test]
        public void HistoryIsSampledAtTheInterval()
        {
            var p = new PilotController();
            p.SetTarget(10f);
            for (int i = 0; i < 25; i++) p.Tick(20f, 0.05f); // 1.25 s
            Assert.That(p.SampleCount, Is.InRange(11, 13));
            Assert.That(p.GoalHistory[0], Is.EqualTo(10f));
        }

        [Test]
        public void AdjustAndClearTarget()
        {
            var p = new PilotController();
            p.AdjustTarget(5f);
            Assert.That(p.TargetHeading, Is.Null, "adjusting with no target does nothing");
            p.SetTarget(355f);
            p.AdjustTarget(10f);
            Assert.That(p.TargetHeading, Is.EqualTo(5f).Within(1e-4f));
            p.ClearTarget();
            Assert.That(p.TargetHeading, Is.Null);
        }
    }

    [TestFixture]
    public class DiagJsonTests
    {
        private static object Parse(string json) => new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json);

        [Test]
        public void RecordsAreValidJsonWithKindAndTimeFirst()
        {
            string s = DiagJson.Record("o", 12.345678).Str("txt", "quote \" backslash \\ newline \n tab \t").Int("id", 7).Bool("ok", true).Null("x").ToString();
            StringAssert.StartsWith("{\"k\":\"o\",\"g\":12.3457", s);
            var d = (System.Collections.Generic.Dictionary<string, object>)Parse(s);
            Assert.That(d["txt"], Is.EqualTo("quote \" backslash \\ newline \n tab \t"));
            Assert.That(d["id"], Is.EqualTo(7));
            Assert.That(d["ok"], Is.EqualTo(true));
            Assert.That(d["x"], Is.Null);
        }

        [Test]
        public void NumbersUseInvariantCultureAndDecimals()
        {
            var prev = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                string s = DiagJson.Object().Num("v", 1.25, 1).Num("w", 3.0).ToString();
                var d = (System.Collections.Generic.Dictionary<string, object>)Parse(s);
                Assert.That(Convert.ToDouble(d["v"]), Is.EqualTo(1.2).Or.EqualTo(1.3), "one decimal, '.' separator");
                Assert.That(Convert.ToDouble(d["w"]), Is.EqualTo(3.0));
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = prev; }
        }

        [Test]
        public void NestedRawJson()
        {
            string inner = DiagJson.Object().Int("a", 1).ToString();
            string s = DiagJson.Object().Raw("in", inner).ToString();
            var d = (System.Collections.Generic.Dictionary<string, object>)Parse(s);
            Assert.That(((System.Collections.Generic.Dictionary<string, object>)d["in"])["a"], Is.EqualTo(1));
        }
    }
}
