using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class FlotillaFarTests
    {
        private static SpeedTable Table(float factor = 1f, float share = 1f)
        {
            // 6 winds by 13 angles: nothing inside 30 degrees, 4 m/s from 50 on, less in light winds.
            float[] winds = { 0f, 4f, 5f, 8f, 12f, 16f };
            var t = new SpeedTable();
            t.Load(winds.SelectMany(w => Enumerable.Range(0, 13).Select(a => a < 2 ? 0f : share * Math.Min(1f, w / 8f) * (a == 2 ? 3f : 4f))).ToArray(), factor);
            return t;
        }

        // ------------------------------------------------------------------ freezing and sight

        [Test]
        public void SheIsFrozenFarOffOrAsleepAndHeldBeforeSheIsLetGo()
        {
            Assert.That(WakeRules.Next(RemoteMode.Live, 990, false), Is.EqualTo(RemoteMode.Live));
            Assert.That(WakeRules.Next(RemoteMode.Live, 1001, false), Is.EqualTo(RemoteMode.Reckoned));
            Assert.That(WakeRules.Next(RemoteMode.Reckoned, 950, false), Is.EqualTo(RemoteMode.Reckoned));
            Assert.That(WakeRules.Next(RemoteMode.Reckoned, 899, false), Is.EqualTo(RemoteMode.Held));
            Assert.That(WakeRules.Next(RemoteMode.Held, 950, false), Is.EqualTo(RemoteMode.Held));
            Assert.That(WakeRules.Next(RemoteMode.Live, 100, true), Is.EqualTo(RemoteMode.Reckoned));
            Assert.That(WakeRules.Next(RemoteMode.Held, 100, true), Is.EqualTo(RemoteMode.Reckoned));
        }

        // Brigador at Turtle Island, 2026-12-28: switched off at 3,340 m as the origin moved, she slid sideways at 14 m/s.
        [Test]
        public void AMarkTheGameLeftOnHerIsTakenOffBeforeSheIsLetGo()
        {
            var watch = new LeftMarkWatch();
            int steps = 1;
            while (!watch.Step(true, false)) steps++;
            Assert.That(steps, Is.GreaterThan(24), "the game's own time to take it off");
            Assert.That(steps, Is.LessThan(WakeRules.HeldAtLeast / 0.02f));
            Assert.That(watch.Step(true, false), Is.False, "the game takes its 24 steps again");
        }

        [Test]
        public void AMarkIsLeftAloneWhileSheIsBeingMovedOrOnceItIsOff()
        {
            var watch = new LeftMarkWatch();
            for (int i = 0; i < 200; i++) Assert.That(watch.Step(true, true), Is.False);
            for (int i = 0; i < 200; i++) Assert.That(watch.Step(i % 30 != 0, false), Is.False);
        }

        [Test]
        public void SightDoesNotWaverAtTheEdge()
        {
            Assert.That(SightRules.InSight(true, 2200), Is.True);
            Assert.That(SightRules.InSight(false, 2200), Is.False);
            Assert.That(SightRules.InSight(true, 2301), Is.False);
            Assert.That(SightRules.InSight(false, 1999), Is.True);
        }

        // Brigador at Firefly Grotto, 2026-12-23: 1,331 m off she was frozen but in sight, and stayed moored all night.
        [TestCase(true, 1331, false, true, ExpectedResult = true)]
        [TestCase(true, 1487, true, true, ExpectedResult = true)]
        [TestCase(true, 4848, true, true, ExpectedResult = true)]
        [TestCase(true, 300, true, true, ExpectedResult = true)]
        [TestCase(true, 8165, false, false, ExpectedResult = true)]
        [TestCase(false, 300, false, true, ExpectedResult = false)]
        [TestCase(true, 900, false, true, ExpectedResult = false)]
        [TestCase(false, 1100, false, true, ExpectedResult = false)]
        public bool OrderedAwaySheSlipsHerLinesFrozenOrAsleep(bool frozen, double metres, bool asleep, bool seen) =>
            CastOffRules.Slips(frozen, metres, asleep, false, seen);

        [TestCase(300, true, true, ExpectedResult = false)]
        [TestCase(3000, true, true, ExpectedResult = false)]
        [TestCase(1500, false, true, ExpectedResult = false)]
        [TestCase(3000, false, false, ExpectedResult = true)]
        public bool ComingAlongsideSheKeepsHerLines(double metres, bool asleep, bool seen) =>
            CastOffRules.Slips(true, metres, asleep, true, seen);

        // ------------------------------------------------------------------ the clock

        [TestCase(60 * 125)]
        [TestCase(60 * 8)]
        [TestCase(52)]
        public void AnHourIsAsLongASailHoweverFastItPasses(int looks)
        {
            var clock = new SailingClock();
            clock.Start(1000);
            double sailed = 0;
            for (int i = 1; i <= looks; i++)
                sailed += clock.Take(1000 + (double)i / looks);
            Assert.That(sailed, Is.EqualTo(125).Within(0.01));
        }

        [TestCase(-24.0)]
        [TestCase(24.0)]
        public void ADayThatTurnsOverAMomentOffCostsNothing(double off)
        {
            var clock = new SailingClock();
            clock.Start(47.99);
            double sailed = clock.Take(48.0 + off) + clock.Take(48.0 + off) + clock.Take(48.01);
            Assert.That(sailed, Is.EqualTo(0.02 * 125).Within(0.01));
        }

        [Test]
        public void ALeapThatStandsIsSailedButNoMoreThanADay()
        {
            var clock = new SailingClock();
            clock.Start(10);
            double sailed = 0;
            for (int i = 0; i < 20; i++) sailed += clock.Take(18);
            Assert.That(sailed, Is.EqualTo(8 * 125).Within(0.01));
            for (int i = 0; i < 20; i++) sailed += clock.Take(500);
            Assert.That(sailed, Is.EqualTo(32 * 125).Within(0.01));
            for (int i = 0; i < 20; i++) sailed += clock.Take(100);
            Assert.That(sailed + clock.Take(100.5), Is.EqualTo(32.5 * 125).Within(0.01), "a clock set back goes on from there");
        }

        // ------------------------------------------------------------------ her speed

        [Test]
        public void SpeedsComeFromHerFiguresAndNeverFallUnderTheHelp()
        {
            var t = Table(1f);
            Assert.That(t.At(90, 8), Is.EqualTo(4f).Within(0.01));
            Assert.That(t.At(-90, 4), Is.EqualTo(2f).Within(0.01));
            Assert.That(t.At(0, 8), Is.EqualTo(AssistRules.Speed));
            Assert.That(new SpeedTable().At(90, 8), Is.EqualTo(SpeedTable.Unknown));
        }

        [Test]
        public void WhatSheIsSeenToMakeCorrectsThem()
        {
            var t = Table(1f);
            for (int i = 0; i < 600; i++) t.Measure(3f, 90, 8, 1f);
            Assert.That(t.At(90, 8), Is.EqualTo(3f).Within(0.02));
            for (int i = 0; i < 600; i++) t.Measure(0.1f, 90, 8, 1f);
            Assert.That(t.Factor, Is.EqualTo(SpeedTable.LeastFactor).Within(0.01));
            var again = new SpeedTable();
            again.Load(t.Save(), t.Factor);
            Assert.That(again.At(90, 8), Is.EqualTo(t.At(90, 8)).Within(0.001));
        }

        [Test]
        public void AShipFasterThanHerFiguresIsBelieved()
        {
            var t = Table(1f);
            for (int i = 0; i < 600; i++) t.Measure(5.2f, 90, 8, 1f);
            Assert.That(t.At(90, 8), Is.EqualTo(5.2f).Within(0.02));
            Assert.That(t.At(90, 8, 1.3f), Is.EqualTo(4f * SpeedTable.MostFactor).Within(0.02), "with the flagship's boost no more than the most");
        }

        [Test]
        public void NeverMeasuredSheMakesHerFiguresAlsoFromAnOlderSave()
        {
            Assert.That(Table(0f).At(90, 8), Is.EqualTo(4f).Within(0.01));
            Assert.That(Table(0.85f).At(90, 8), Is.EqualTo(4f).Within(0.01));
            Assert.That(Table(0.8f).At(90, 8), Is.EqualTo(3.2f).Within(0.01));
        }

        [Test]
        public void BoardedOnlyHowSheSailsIsKept()
        {
            var state = new FlotillaStateSaveData { speed = 4f, speeds = Table().Save(), speedFactor = 1.3f, lostAtHours = 5, seenAtHours = 4, news = "news" };
            var kept = state.Boarded();
            Assert.That(kept.speeds, Is.EqualTo(state.speeds));
            Assert.That(kept.speedFactor, Is.EqualTo(1.3f));
            Assert.That(kept.speed + kept.lostAtHours + kept.seenAtHours, Is.Zero);
            Assert.That(kept.news, Is.Null);
        }

        [Test]
        public void ATableOfAnotherShapeIsNotTaken()
        {
            var t = new SpeedTable();
            t.Load(new float[5], 1f);
            t.Load(null, 1f);
            Assert.That(t.Known, Is.False);
        }

        [Test]
        public void SheTurnsGathersWayAndCoasts()
        {
            var r = new Reckoning { Heading = 90f };
            r.Step(1f, 180f, float.PositiveInfinity, 0f, 8f, Table());
            Assert.That(r.Heading, Is.EqualTo(95f).Within(0.01));
            for (int i = 0; i < 200; i++) r.Step(1f, 90f, float.PositiveInfinity, 0f, 8f, Table());
            Assert.That(r.Speed, Is.EqualTo(4f).Within(0.02));
            for (int i = 0; i < 200; i++) r.Step(1f, 90f, 2f, 0f, 8f, Table());
            Assert.That(r.Speed, Is.EqualTo(2f).Within(0.02));
            for (int i = 0; i < 200; i++) r.Step(1f, 90f, 0f, 0f, 8f, Table());
            Assert.That(r.Speed, Is.LessThan(0.01f));
        }

        // ------------------------------------------------------------------ a night under way

        private sealed class Night
        {
            internal float Least = float.MaxValue, Apart, Behind;
            internal FollowState State;
        }

        /// <summary>The flagship sails on; the follower is reckoned with the same rules she follows by when live.</summary>
        private static Night Sleep(float seconds, float flagshipSpeed, float followerShare, float course = 90f, float turnAt = -1f, float turnTo = 0f, int stall = 1)
        {
            const float windFrom = 0f, wind = 8f, limit = 50f;
            var track = new FollowTrack();
            var flagship = new SeaShip { Heading = course, HalfLength = 15f, Mate = true };
            float back = -130f;
            for (float d = -400f; d <= 0f; d += 5f) track.Add(d * S(course), d * C(course));
            var me = new Reckoning { X = back * S(course), Z = back * C(course), Heading = course, Speed = flagshipSpeed };
            var follow = new FollowRules();
            var steer = new RemoteCourse();
            var speeds = Table(1f, followerShare);
            var night = new Night();
            int side = 0, avoid = 0;
            float owed = 0f;
            for (float t = 0; t < seconds; t += 1f)
            {
                if (turnAt >= 0f && t > turnAt)
                    flagship.Heading = RemoteCourse.Compass(flagship.Heading + Math.Max(-4f, Math.Min(4f, RemoteCourse.Delta(flagship.Heading, turnTo))));
                flagship.VelocityX = flagshipSpeed * S(flagship.Heading);
                flagship.VelocityZ = flagshipSpeed * C(flagship.Heading);
                flagship.X += flagship.VelocityX;
                flagship.Z += flagship.VelocityZ;
                // Every so often nothing can be measured for a while, and then it is all made up.
                owed += 1f;
                if (stall > 1 && (int)t % 200 >= 100 && (int)t % 200 < 100 + stall)
                    continue;
                track.Add(flagship.X, flagship.Z);
                for (; owed > 0f;)
                {
                owed -= 1f;
                var then = Hindsight.Of(flagship, owed);
                var ship = new SeaShip { X = (float)me.X, Z = (float)me.Z, Heading = me.Heading, HalfLength = 12f, Mate = true, VelocityX = me.Speed * S(me.Heading), VelocityZ = me.Speed * C(me.Heading) };
                follow.Update(ship, then, flagshipSpeed, track, 1, Hindsight.Spacing(FollowRules.Spacing(flagshipSpeed, 30f), 1, flagshipSpeed, owed), false, windFrom, 1f);
                DestinationSteering.Decide(RemoteCourse.Delta(follow.Steer, windFrom), RemoteCourse.Delta(me.Heading, windFrom), limit, 11.25f, false, RemoteCourse.AheadBand, out side, 0);
                steer.Update(follow.Steer, me.Heading, windFrom, limit, false, side);
                float heading = SeaRules.Choose(ship, steer.Steer, new List<SeaShip> { then }, windFrom, limit, null, 200f, ref avoid, out _);
                me.Step(1f, heading, follow.Speed, windFrom, wind, speeds);
                ship.X = (float)me.X;
                ship.Z = (float)me.Z;
                night.Least = Math.Min(night.Least, SeaRules.Between(ship, then));
                }
                var now = new SeaShip { X = (float)me.X, Z = (float)me.Z };
                night.Apart = SeaRules.Far(now.X - flagship.X, now.Z - flagship.Z);
            }
            night.Behind = follow.Behind;
            night.State = follow.State;
            return night;
        }

        private static float S(float d) => (float)Math.Sin(d * Math.PI / 180);
        private static float C(float d) => (float)Math.Cos(d * Math.PI / 180);

        [TestCase(90f)]
        [TestCase(180f)]
        public void AFollowerAsFastIsOnStationInTheMorning(float course)
        {
            var night = Sleep(562f, 3f, 1f, course);
            Assert.That(Math.Abs(night.Behind), Is.LessThan(35f), "behind " + night.Behind + ", " + night.State);
            Assert.That(night.Least, Is.GreaterThan(40f));
        }

        [TestCase(135f)]
        [TestCase(90f)]
        public void TimeMadeUpAllAtOnceDoesNotPutHerOut(float course)
        {
            var night = Sleep(950f, 2.5f, 1f, course, stall: 30);
            Assert.That(Math.Abs(night.Behind), Is.LessThan(35f), "behind " + night.Behind + ", " + night.State);
            Assert.That(night.Least, Is.GreaterThan(40f));
        }

        [Test]
        public void AlmostOnStationSheNeverTurnsBackForIt()
        {
            // A kink in the track makes it longer than the way she has to go; she is a little past her station.
            var track = new FollowTrack();
            for (float z = 0f; z <= 300f; z += 5f) track.Add(0f, z);
            for (float x = 5f; x <= 30f; x += 5f) track.Add(x, 300f);
            for (float x = 25f; x >= 0f; x -= 5f) track.Add(x, 305f);
            for (float z = 310f; z <= 380f; z += 5f) track.Add(0f, z);
            var rules = new FollowRules();
            track.At(track.Sailed - 100f, 0f, out float sx, out float sz);
            rules.Update(new SeaShip { X = 0f, Z = 285f, HalfLength = 12f, VelocityZ = 2.5f }, new SeaShip { X = 0f, Z = 380f, HalfLength = 15f, VelocityZ = 2.5f }, 2.5f, track, 1, 100f, false, 45f, 1f);
            Assert.That(Math.Abs(RemoteCourse.Delta(rules.Steer, 0f)), Is.LessThan(45f), rules.State + " to " + rules.Steer + ", station " + sx + ", " + sz);
        }

        [TestCase(180f)]
        [TestCase(270f)]
        [TestCase(60f)]
        public void SoIsOneWhoseFlagshipAltersCourseInTheNight(float to)
        {
            var night = Sleep(700f, 2.5f, 1f, 90f, 200f, to);
            Assert.That(Math.Abs(night.Behind), Is.LessThan(60f), "behind " + night.Behind + ", " + night.State);
            Assert.That(night.Least, Is.GreaterThan(40f));
        }

        [Test]
        public void ASlowOneFallsAsternByTheGroundSheLoses()
        {
            // 2 m/s against 3: a metre a second for 562 seconds.
            var night = Sleep(562f, 3f, 0.5f);
            Assert.That(night.Apart, Is.EqualTo(130f + 562f).Within(60f));
        }

        // ------------------------------------------------------------------ losing the flagship

        [Test]
        public void LostSheSailsTheTrackToWhereItWasLastSeen()
        {
            // North, then east: round a headland she must not cut.
            var track = new FollowTrack();
            for (float z = 0f; z <= 1000f; z += 5f) track.Add(0f, z);
            for (float x = 5f; x <= 1000f; x += 5f) track.Add(x, 1000f);
            var lost = new LostTrail(track);
            for (float x = 1005f; x < 2000f; x += 5f) track.Add(x, 1000f);
            Assert.That(lost.X, Is.EqualTo(1000f).Within(0.1));
            var me = new SeaShip { X = 5f, Z = 100f };
            float worst = 0f;
            int steps = 0;
            for (; !lost.Arrived && steps < 2000; steps++)
            {
                lost.Update(me);
                me.VelocityX = 3f * S(lost.Steer);
                me.VelocityZ = 3f * C(lost.Steer);
                me.X += me.VelocityX;
                me.Z += me.VelocityZ;
                track.Nearest(me.X, me.Z, 0f, float.MaxValue, out float off);
                worst = Math.Max(worst, off);
            }
            Assert.That(lost.Arrived, Is.True);
            Assert.That(SeaRules.Far(me.X - 1000f, me.Z - 1000f), Is.LessThan(70f));
            Assert.That(worst, Is.LessThan(30f));
        }

        [Test]
        public void LostByAFlagshipThatCameBackSheDoesNotSailTheWayOut()
        {
            var track = new FollowTrack();
            for (float x = 0f; x <= 1000f; x += 5f) track.Add(x, 0f);
            for (float x = 1000f; x >= 0f; x -= 5f) track.Add(x, 60f);
            var lost = new LostTrail(track);
            lost.Update(new SeaShip { X = 500f, Z = 10f });
            Assert.That(Math.Abs(RemoteCourse.Delta(lost.Steer, 270f)), Is.LessThan(60f));
        }

        [Test]
        public void WithNoTrackSheGoesStraightThere()
        {
            var lost = new LostTrail(300f, 300f);
            lost.Update(new SeaShip());
            Assert.That(lost.Steer, Is.EqualTo(45f).Within(0.1));
            Assert.That(lost.Arrived, Is.False);
            lost.Update(new SeaShip { X = 280f, Z = 280f });
            Assert.That(lost.Arrived, Is.True);
        }

        // ------------------------------------------------------------------ the flagship's gauge

        [Test]
        public void AFlagshipBeatingHerFiguresSpeedsFollowersUpButNoMore()
        {
            var g = new FlagshipGauge();
            for (int i = 0; i < 600; i++)
                g.Update(5.5f, 5f, 1f);
            Assert.That(g.Boost, Is.EqualTo(1.1f).Within(0.01f));
            for (int i = 0; i < 600; i++)
                g.Update(20f, 5f, 1f);
            Assert.That(g.Boost, Is.EqualTo(FlagshipGauge.MostBoost).Within(0.01f));
        }

        [Test]
        public void AFlagshipFallingShortNeverSlowsFollowers()
        {
            var g = new FlagshipGauge();
            for (int i = 0; i < 600; i++)
                g.Update(2f, 5f, 1f);
            Assert.That(g.Boost, Is.EqualTo(1f));
            var t = Table();
            Assert.That(t.At(90f, 8f, 0.5f), Is.EqualTo(t.At(90f, 8f)));
            Assert.That(t.At(90f, 8f, 1.2f), Is.EqualTo(t.At(90f, 8f) * 1.2f).Within(1e-4f));
        }

        [Test]
        public void WhatTheGaugeSawIsLetGoWhenSheCantBeMeasured()
        {
            var g = new FlagshipGauge();
            for (int i = 0; i < 600; i++)
                g.Update(6f, 5f, 1f);
            Assert.That(g.Boost, Is.GreaterThan(1.15f));
            g.Update(0f, 0f, 60f);
            Assert.That(g.Boost, Is.GreaterThan(1.05f), "not dropped at once");
            g.Update(0f, 0f, 600f);
            Assert.That(g.Boost, Is.EqualTo(1f).Within(0.01f));
        }

        [Test]
        public void AFrozenFollowerIsCarriedFasterByTheBoost()
        {
            var t = Table();
            var plain = new Reckoning { Heading = 90f };
            var boosted = new Reckoning { Heading = 90f };
            for (int i = 0; i < 300; i++)
            {
                plain.Step(1f, 90f, float.PositiveInfinity, 0f, 8f, t);
                boosted.Step(1f, 90f, float.PositiveInfinity, 0f, 8f, t, 1.25f);
            }
            Assert.That(boosted.Speed, Is.EqualTo(plain.Speed * 1.25f).Within(0.05f));
            Assert.That(boosted.X, Is.GreaterThan(plain.X * 1.2));
        }

        [Test]
        public void TheFlagshipsFiguresAreMeasuredAsSheWasSeenToSail()
        {
            Assert.That(new SpeedTable().Expected(90f, 8f), Is.EqualTo(0f));
            Assert.That(Table(0.8f).Expected(90f, 8f), Is.EqualTo(0.8f * 4f).Within(1e-4f));
            Assert.That(Table(1f).Expected(90f, 30f), Is.EqualTo(Table(1f).Expected(90f, SpeedTable.ReefedFrom)));
        }
    }
}
