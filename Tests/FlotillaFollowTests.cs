using System;
using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Follow me, and keeping clear of ships and shoals (docs/Flotilla.md).</summary>
    [TestFixture]
    public class FlotillaFollowTests
    {
        private const float Half = 11f, Limit = 50f;
        private static readonly SeaShip[] Nobody = new SeaShip[0];

        private static SeaShip Ship(float x, float z, float heading, float speed, bool mate = false) => new SeaShip
        {
            X = x, Z = z, Heading = heading, HalfLength = Half, Mate = mate,
            VelocityX = speed * (float)Math.Sin(heading * Math.PI / 180), VelocityZ = speed * (float)Math.Cos(heading * Math.PI / 180),
        };

        // ------------------------------------------------------------------ the track

        [Test]
        public void TheTrackKeepsItsLastStretch()
        {
            var track = new FollowTrack();
            for (int i = 0; i <= 4000; i++) track.Add(0f, i);
            Assert.That(track.Sailed, Is.EqualTo(4000f));
            Assert.That(track.Count, Is.InRange(300, 302));
            track.At(3900f, 0f, out _, out float z);
            Assert.That(z, Is.EqualTo(3900f));
            track.At(4010f, 90f, out float x, out z);
            Assert.That(x, Is.EqualTo(10f).Within(0.01));
            track.At(0f, 0f, out _, out z);
            Assert.That(z, Is.EqualTo(2500f), "before its start, its start");
        }

        [Test]
        public void OnATrackThatDoublesBackSheStaysOnHerOwnLeg()
        {
            var track = new FollowTrack();
            for (int z = 0; z <= 400; z += 5) track.Add(0f, z);
            for (int z = 400; z >= 0; z -= 5) track.Add(30f, z);
            var rules = new FollowRules();
            rules.Update(Ship(0f, 180f, 0f, 3f), Ship(30f, 0f, 180f, 3f), 3f, track, 1, 600f, false, 90f, 1f);
            Assert.That(rules.Along, Is.EqualTo(180f));
            rules.Update(Ship(25f, 183f, 0f, 3f), Ship(30f, 0f, 180f, 3f), 3f, track, 1, 600f, false, 90f, 1f);
            Assert.That(rules.Along, Is.EqualTo(185f).Within(5f), "though the way back is nearer");
        }

        // ------------------------------------------------------------------ station

        private static FollowTrack North(float length)
        {
            var track = new FollowTrack();
            for (float z = 0; z <= length; z += 5) track.Add(0f, z);
            return track;
        }

        [Test]
        public void ForwardOfHerStationSheNeverTurnsBack()
        {
            var rules = new FollowRules();
            rules.Update(Ship(60f, 480f, 0f, 3f), Ship(0f, 500f, 0f, 3f), 3f, North(500), 1, 100f, false, 90f, 1f);
            Assert.That(rules.State, Is.EqualTo(FollowState.Ahead));
            Assert.That(rules.Steer, Is.Zero);
            Assert.That(rules.Speed, Is.EqualTo(2f));
        }

        [Test]
        public void SheLiesToAbeamOnHerOwnSideAndFollowsAgain()
        {
            var rules = new FollowRules();
            var track = North(500);
            for (int i = 0; i < 20; i++)
                rules.Update(Ship(-20f, 400f, 0f, 1f), Ship(0f, 500f, 0f, 0f), 0f, track, 1, 100f, false, 0f, 1f);
            Assert.That(rules.State, Is.EqualTo(FollowState.Stopped));
            Assert.That(rules.StationX, Is.EqualTo(-122f).Within(0.1));
            Assert.That(rules.StationZ, Is.EqualTo(500f).Within(0.1));
            rules.Update(Ship(20f, 400f, 0f, 1f), Ship(0f, 500f, 0f, 0f), 0f, track, 1, 100f, false, 0f, 1f);
            Assert.That(rules.StationX, Is.LessThan(0f), "20 m over is not enough to change sides");
            rules.Update(Ship(20f, 400f, 0f, 1f), Ship(0f, 500f, 0f, 0f), 0f, track, 1, 100f, false, 0f, 1f, (x, z) => x > 0f);
            Assert.That(rules.StationX, Is.GreaterThan(0f), "shoal water is");
            for (int i = 0; i < 6; i++)
                rules.Update(Ship(-100f, 420f, 0f, 1f), Ship(0f, 500f, 0f, 2f), 2f, track, 1, 100f, false, 0f, 1f);
            Assert.That(rules.State, Is.Not.EqualTo(FollowState.Stopped));
        }

        // ------------------------------------------------------------------ the sails

        [Test]
        public void HalfTheSpeedTakesASixthOfTheDrive()
        {
            var keeper = new SpeedKeeper(0f, 0.005f, 0f);
            Assert.That(keeper.DriveFor(2f, 2f), Is.Null);
            keeper.Learn(1000, 4f, 0f, 0f);
            Assert.That(keeper.DriveFor(4f, 4f).Value, Is.EqualTo(1000).Within(0.1));
            Assert.That(keeper.DriveFor(2f, 2f).Value, Is.EqualTo(1000 / 6.0).Within(0.1));
            Assert.That(keeper.DriveFor(2f, 4f).Value, Is.LessThan(60), "and less until she has slowed");
        }

        [Test]
        public void EasingTakesSailOffAndCanKeepTheLast()
        {
            var p = new SailPlanProblem();
            for (int i = 0; i < 3; i++)
            {
                var sail = new SailPlanSail { Name = "s" + i, HeelArm = 5, YawArm = 5 - 5 * i, CurrentStep = 4, CurrentOption = 0, MinStep = 4 };
                sail.Options.Add(new SailPlanOption { Name = "max", Forward = 100, Side = 50 });
                p.Sails.Add(sail);
            }
            var full = SailPlanner.Present(p);
            Assert.That(full.Forward, Is.EqualTo(300).Within(1e-6));
            var half = SailPlanner.Ease(p, full, 150, true);
            Assert.That(half.Forward, Is.EqualTo(150).Within(13));
            Assert.That(Math.Abs(half.Yaw / half.Forward), Is.LessThan(1), "the helm stays balanced");
            Assert.That(SailPlanner.Ease(p, full, 0, true).Forward, Is.EqualTo(25).Within(1e-6));
            Assert.That(SailPlanner.Ease(p, full, 0, false).Forward, Is.Zero);
            Assert.That(SailPlanner.Ease(p, half, 500, true), Is.SameAs(half));
        }

        // ------------------------------------------------------------------ ships

        private static float Choose(SeaShip me, float wanted, SeaShip[] others, out bool clear, Func<float, float> run = null, float windFrom = 180f)
        {
            int side = 0;
            return SeaRules.Choose(me, wanted, others, windFrom, Limit, run, 300f, ref side, out clear);
        }

        [Test]
        public void AClearHeadingIsLeftAlone()
        {
            Assert.That(Choose(Ship(0, 0, 0, 3), 0f, new[] { Ship(150, 0, 0, 3), Ship(0, -90, 0, 3, mate: true) }, out bool clear), Is.Zero);
            Assert.That(clear);
        }

        [TestCase(0f, 180f)]
        [TestCase(200f, 270f)]
        [TestCase(0f, 0f)]
        public void SheTurnsAsideForAShipInHerWay(float x, float heading)
        {
            var me = Ship(0, 0, 0, 4);
            var other = Ship(x, 200, heading, heading == 0f ? 0f : 3f);
            float steer = Choose(me, 0f, new[] { other }, out bool clear);
            Assert.That(clear);
            Assert.That(steer, Is.Not.Zero);
            Assert.That(SeaRules.Closest(me, steer, 4f, other, 60f), Is.GreaterThanOrEqualTo(SeaRules.ActUnder - 0.01f));
        }

        [Test]
        public void ShipsAlreadyNearOnlyHaveToGetNoNearer()
        {
            Choose(Ship(0, 0, 0, 3), 0f, new[] { Ship(60, 0, 0, 3) }, out bool clear);
            Assert.That(clear);
            float steer = Choose(Ship(0, 0, 0, 3), 45f, new[] { Ship(60, 60, 0, 0) }, out clear);
            Assert.That(clear);
            Assert.That(steer, Is.Not.EqualTo(45f));
        }

        [Test]
        public void SheStandsOnForOneWhoGivesWay()
        {
            var other = Ship(0, 300, 180, 3);
            other.GivesWay = true;
            Assert.That(Choose(Ship(0, 0, 0, 3), 0f, new[] { other }, out _), Is.Zero);
            other = Ship(0, 130, 180, 3);
            other.GivesWay = true;
            Assert.That(Choose(Ship(0, 0, 0, 3), 0f, new[] { other }, out _), Is.Not.Zero, "up to a point");
        }

        // ------------------------------------------------------------------ land

        [Test]
        public void SheBearsOffFromAShoalOnTheSideThatIsClear()
        {
            // Foul from 60 left of north to 25 right of it.
            float Run(float h) { float d = RemoteCourse.Delta(0f, h); return d > -60f && d < 25f ? 150f : 500f; }
            Assert.That(Choose(Ship(0, 0, 0, 3), 0f, Nobody, out bool clear, Run), Is.EqualTo(30f));
            Assert.That(clear);
            // And with a ship lying there, the other way.
            float steer = Choose(Ship(0, 0, 0, 3), 0f, new[] { Ship(100, 160, 0, 0) }, out clear, Run);
            Assert.That(clear);
            Assert.That(RemoteCourse.Delta(0f, steer), Is.LessThanOrEqualTo(-60f).Or.GreaterThanOrEqualTo(60f));
        }

        [Test]
        public void ShutInSheTakesTheLongestWayAndSaysSo()
        {
            float steer = Choose(Ship(0, 0, 0, 3), 0f, Nobody, out bool clear, h => Math.Abs(RemoteCourse.Delta(90f, h)) < 5f ? 200f : 50f);
            Assert.That(clear, Is.False);
            Assert.That(steer, Is.EqualTo(90f));
        }

        [Test]
        public void SheIsNeverSentTooNearTheWind()
        {
            float steer = Choose(Ship(0, 0, 90, 3), 90f, Nobody, out _, h => Math.Abs(RemoteCourse.Delta(90f, h)) < 45f ? 100f : 500f, windFrom: 0f);
            Assert.That(Math.Abs(RemoteCourse.Delta(steer, 0f)), Is.GreaterThanOrEqualTo(Limit));
        }

        [Test]
        public void ASideDecidedElsewhereIsKept()
        {
            var course = new RemoteCourse();
            course.Update(20f, 300f, 0f, 45f, false, side: 1);
            Assert.That(course.Steer, Is.EqualTo(315f).Within(1e-3));
            Assert.That(course.CloseHauled);
            course.Update(100f, 100f, 0f, 45f, false, side: -1);
            Assert.That(course.Steer, Is.EqualTo(100f).Within(1e-3));
        }

        // ------------------------------------------------------------------ the two of them sailing

        private sealed class Sailer
        {
            private const float Hull = 0.005f;
            internal float X, Z, Heading, Speed, Top, Sail = 1f, SailWanted = 1f, Steer;
            private readonly SpeedKeeper _keeper = new SpeedKeeper(0f, Hull, 0f);
            private float _before;

            internal SeaShip AsShip(bool mate) => Ship(X, Z, Heading, Speed, mate);

            private float Push => _keeper.Drag(Top) * Sail * (Math.Abs(RemoteCourse.Delta(Heading, WindFrom)) < 40f ? 0f : 1f);

            internal void PlanFor(float speed)
            {
                _keeper.Learn(Push, Speed, (Speed - _before) / 10f, 0f);
                _before = Speed;
                double? drive = float.IsInfinity(speed) ? null : _keeper.DriveFor(speed, Speed);
                // Quarters of two sails.
                SailWanted = drive == null ? 1f : (float)Math.Max(0.125, Math.Min(1, Math.Round(drive.Value / _keeper.Drag(Top) * 8) / 8));
            }

            internal void Step(float dt)
            {
                Sail += Math.Max(-0.04f * dt, Math.Min(0.04f * dt, SailWanted - Sail));
                Speed += (Push - _keeper.Drag(Speed)) * dt;
                float helped = AssistRules.TurnHelp(Speed) * AssistRules.TurnRate;
                if (Speed < AssistRules.Speed && SailWanted > 0f) Speed += 0.05f * dt;
                float rate = Math.Max(helped, Speed / 50f * 57.3f);
                float off = RemoteCourse.Delta(Heading, Steer), turn = Math.Max(-rate * dt, Math.Min(rate * dt, off));
                Heading = RemoteCourse.Compass(Heading + turn);
                Speed -= Speed * Math.Abs(turn) * 0.002f;
                X += Speed * dt * (float)Math.Sin(Heading * Math.PI / 180);
                Z += Speed * dt * (float)Math.Cos(Heading * Math.PI / 180);
            }
        }

        private const float WindFrom = 270f;

        // Follower ordered from well astern; the flagship does as told by time. Returns the least water between the hulls.
        private static float Sail(float top, float followerTop, Action<float, Sailer> flagshipDoes, out FollowRules rules, out float behindAtEnd, float seconds = 900f)
        {
            var flag = new Sailer { Top = top, Speed = top };
            var me = new Sailer { Top = followerTop, Z = -250f, X = 60f, Speed = 1f };
            var track = new FollowTrack();
            rules = new FollowRules();
            float least = float.MaxValue, smooth = top, held = 0f;
            int side = 0, goalSide = 0;
            for (int t = 0; t < seconds; t++)
            {
                flagshipDoes(t, flag);
                smooth += (flag.Speed - smooth) / 5f;
                track.Add(flag.X, flag.Z);
                var mine = me.AsShip(false);
                var his = flag.AsShip(true);
                rules.Update(mine, his, smooth, track, 1, FollowRules.Spacing(smooth, 22f), false, WindFrom, 1f);
                float angle = RemoteCourse.Delta(rules.Steer, WindFrom), now = RemoteCourse.Delta(me.Heading, WindFrom);
                DestinationSteering.Decide(angle, now, Limit, 11f, false, 5f, out goalSide);
                var course = new RemoteCourse();
                float steer = course.Update(rules.Steer, me.Heading, WindFrom, Limit, false, goalSide);
                if (rules.State == FollowState.Stopped && rules.Speed < 0.6f)
                {
                    me.SailWanted = 0f;
                    me.Steer = me.Heading;
                }
                else
                {
                    if (rules.State == FollowState.Sheer || t >= held || SeaRules.Fault(mine, me.Steer, new[] { his }, null, 0f) > 0f)
                    {
                        me.Steer = rules.State == FollowState.Sheer ? steer
                            : SeaRules.Choose(mine, steer, new[] { his }, WindFrom, Limit, null, 0f, ref side, out _);
                        held = me.Steer == steer ? 0 : t + 10;
                    }
                    if (t % 10 == 0) me.PlanFor(rules.Speed);
                }
                for (int i = 0; i < 5; i++) { flag.Step(0.2f); me.Step(0.2f); }
                least = Math.Min(least, SeaRules.Between(me.AsShip(false), flag.AsShip(false)));
            }
            behindAtEnd = rules.Behind;
            return least;
        }

        [TestCase(2f, 4f)]
        [TestCase(3f, 4.2f)]
        [TestCase(4f, 5f)]
        public void SheTakesStationAndKeepsIt(float top, float follower)
        {
            float least = Sail(top, follower, (t, f) => f.Steer = 0f, out var rules, out float behind);
            Assert.That(rules.State, Is.EqualTo(FollowState.Track));
            Assert.That(behind, Is.InRange(-15f, 15f));
            Assert.That(least, Is.GreaterThan(55f));
        }

        [Test]
        public void SheNeverComesWithinFortyMetres(
            [Values(2f, 3f, 4f, 5f)] float top,
            [Values("turn", "back to port", "back to starboard", "strikes sail", "stops dead", "tacks")] string what)
        {
            float follower = Math.Max(4.2f, top + 1f);
            float least = Sail(top, follower, (t, f) =>
            {
                bool then = t > 450f;
                switch (what)
                {
                    case "turn": f.Steer = then ? 90f : 0f; break;
                    case "back to port": f.Steer = !then ? 0f : t < 460f ? 270f : 180f; break;
                    case "back to starboard": f.Steer = !then ? 0f : t < 460f ? 90f : 180f; break;
                    case "strikes sail": f.Steer = 0f; f.SailWanted = then ? 0f : 1f; break;
                    case "stops dead": f.Steer = 0f; if (then) { f.SailWanted = f.Sail = 0f; f.Speed *= 0.5f; } break;
                    case "tacks": f.Steer = t < 450f ? 325f : t < 600f ? 215f : t < 750f ? 325f : 215f; break;
                }
            }, out _, out _);
            Assert.That(least, Is.GreaterThan(40f), top + " m/s, " + what);
        }
    }
}
