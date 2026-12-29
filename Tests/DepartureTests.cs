using System;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// The departure planner (docs/Departure.md) at the docking tests' island: a straight quay along z = 0 facing north, land
    /// behind it, deep water in front. She lies on the quay heading east and is shoved 4 m off.
    /// </summary>
    [TestFixture]
    public class DepartureTests
    {
        private static readonly DockingShip Ship = new DockingShip();
        private static readonly ShipModel Model = ShipFiguresTests.LargeDhow();
        private static readonly DepartureStart Lying = new DepartureStart { X = 0f, Z = 3.5f, Heading = 90f };
        private static readonly DepartureStart Shoved = Lying.Shoved(-4f);

        private static DockingHarbour Harbour(float seabed = -10f, params MooredVessel[] vessels)
        {
            var input = new HarbourInput { Survey = DockingTests.Island(seabed) };
            input.Vessels.AddRange(vessels);
            return new DockingHarbour(input, Ship);
        }

        private static MooredVessel Vessel(float x, float z, float heading) =>
            new MooredVessel { X = x, Z = z, Heading = heading, HalfLength = 12f, HalfWidth = 3f };

        private static DockingWind Wind(float from, bool wear = false) => DockingWind.Under(Ship, from, 8f, 0, wear);

        private static DepartureRoute Plan(DockingHarbour harbour, DockingWind wind, out DepartureRefusal refusal, float bearing = float.NaN) =>
            DeparturePlanner.Plan(harbour, Ship, Model, wind, new[] { Shoved }, out refusal, bearing);

        [Test]
        public void AShoveMovesHerSideways()
        {
            Assert.That(Shoved.X, Is.EqualTo(0f).Within(0.01f));
            Assert.That(Shoved.Z, Is.EqualTo(7.5f).Within(0.01f), "port is north when she heads east");
        }

        [Test]
        public void CastOffHeadToWindSheIsTurnedOnTheSpotAndSailsOut()
        {
            // Brigador at the Fort (2026-12-20): crept off the quay pointing 13 degrees off the wind, she had one start, and no way out.
            var harbour = Harbour();
            var lying = new DepartureStart { X = 0f, Z = 40f, Heading = 0f };
            var wind = Wind(10f);
            Assert.That(DeparturePlanner.Plan(harbour, Ship, Model, wind, new[] { lying }, out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DepartureRefusal.HeadToWind));
            var starts = DepartureShove.Turned(harbour, lying);
            Assert.That(starts.Count, Is.EqualTo(12), "as she lies, and every 30 degrees round");
            Assert.That(starts.Select(s => s.Swing).Distinct().Count(), Is.EqualTo(12));
            Assert.That(starts.All(s => s.X == lying.X && s.Z == lying.Z && s.Off == 0f), Is.True, "turned where she is");
            var route = DeparturePlanner.Plan(harbour, Ship, Model, wind, starts, out refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(Math.Abs(route.Start.Swing), Is.GreaterThanOrEqualTo(30f));
            Assert.That(route.LeastClearance, Is.GreaterThan(0.4f));
        }

        [Test]
        public void SheIsTurnedOnlyAsFarAsSheHasRoomFor()
        {
            // Bow to the quay, 2 m clear of it: turning either way swings her bow into it.
            var harbour = Harbour();
            float z = 2f + Ship.Bow;
            for (; harbour.HullClearance(0f, z, (float)Math.PI) > 2f; z -= 0.25f) { }
            var starts = DepartureShove.Turned(harbour, new DepartureStart { X = 0f, Z = z, Heading = 180f });
            Assert.That(starts.Count, Is.LessThan(12));
            foreach (var s in starts)
                for (float a = 0f; a <= Math.Abs(s.Swing); a += 5f)
                    Assert.That(harbour.HullClearance(0f, z, (180f + Math.Sign(s.Swing) * a) * (float)(Math.PI / 180)), Is.GreaterThanOrEqualTo(0.7f), "swing " + s.Swing);
        }

        [Test]
        public void SheGetsOutToOpenWaterWithoutTouching()
        {
            var harbour = Harbour();
            foreach (float from in new[] { 0f, 180f, 225f, 270f })
            {
                var route = Plan(harbour, Wind(from), out var refusal);
                Assert.That(route, Is.Not.Null, "wind " + from + ": " + refusal);
                Assert.That(refusal, Is.EqualTo(DepartureRefusal.None));
                Assert.That(route.LeastClearance, Is.GreaterThan(0.4f), "wind " + from);
                Assert.That(route.Points[0].X, Is.EqualTo(Shoved.X).Within(0.1f));
                Assert.That(route.Points[0].Z, Is.EqualTo(Shoved.Z).Within(0.1f));
                var end = route.Points.Last();
                Assert.That(harbour.Clearance(end.X, end.Z), Is.GreaterThanOrEqualTo(DeparturePlanner.OpenWater), "wind " + from);
                Assert.That(route.Opening[0].At, Is.Zero);
            }
        }

        [Test]
        public void StowedSailsSheetedInDoNotKeepHerInWhenTheyWillBeTrimmedFirst()
        {
            // 2026-12-28: open water ahead, wind abeam, but the stowed lateens were sheeted hard in and drove her astern in the
            // model. The crew called her hemmed in.
            var sheetedIn = Model.WithRudder(1f);
            sheetedIn.AsSheeted = new SailPush();
            for (int i = 0; i < SailPush.Count; i++) sheetedIn.AsSheeted.Forward[i] = -Math.Abs(Model.Sails.Forward[i]) * 0.3f;
            var harbour = Harbour();
            var wind = Wind(180f);
            Assert.That(DeparturePlanner.Plan(harbour, Ship, sheetedIn, wind, new[] { Shoved }, out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DepartureRefusal.NoOpening), "cast off like that she would only drift astern");
            var route = DeparturePlanner.Plan(harbour, Ship, sheetedIn.Trimmed(), wind, new[] { Shoved }, out refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(route.LeastClearance, Is.GreaterThan(0.4f));
            Assert.That(sheetedIn.AsSheeted, Is.Not.Null, "the check before casting off still goes by her sheets");
        }

        [Test]
        public void WithAVesselCloseAheadTheHelmGoesOverBeforeSheHasWayOn()
        {
            // Holding on along the quay to gather way first would put her into it.
            var harbour = Harbour(-10f, Vessel(38f, 6f, 90f), Vessel(-38f, 6f, 90f));
            Assert.That(harbour.HullClearance(Shoved.X + 20f, Shoved.Z, (float)Math.PI / 2), Is.LessThan(0f));
            var route = Plan(harbour, Wind(225f), out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(DockingHelm.Delta(Shoved.Heading, route.Opening[0].Heading), Is.LessThan(-20f), "to port, off the quay, at once");
            Assert.That(route.LeastClearance, Is.GreaterThan(0.4f));
        }

        [Test]
        public void AnOpeningKeepsAShipThatAnswersBadlyClearToo()
        {
            var harbour = Harbour(-10f, Vessel(38f, 6f, 90f));
            var route = Plan(harbour, Wind(225f), out _);
            var sluggish = Model.WithRudder(0.8f);
            Assert.That(sluggish.RudderPower, Is.EqualTo(Model.RudderPower * 0.8f));
            var s = new ShipModel.State { X = Shoved.X - Model.SideDragAhead, Z = Shoved.Z, Heading = Shoved.Heading };
            for (int i = 0; i < route.OpeningSeconds * 10f; i++)
            {
                sluggish.Pilot(ref s, route.Opening.Last(o => o.At <= i * 0.1f + 0.01f).Heading, 0.1f);
                sluggish.Step(ref s, 0.1f, 225f, 8f, sluggish.Sails);
                double a = s.Heading * Math.PI / 180;
                Assert.That(harbour.HullClearance(s.X + (float)Math.Sin(a) * Model.SideDragAhead, s.Z + (float)Math.Cos(a) * Model.SideDragAhead, (float)a),
                    Is.GreaterThanOrEqualTo(0f), "after " + i * 0.1f + " s");
            }
        }

        // Sails a route in the model as the pilot would, by the departure helm's orders.
        private static DepartureHelm Sail(DepartureRoute route, float from, float rudder, out float least)
        {
            var helm = new DepartureHelm(route);
            var model = Model.WithRudder(rudder);
            double h = route.Start.Heading * Math.PI / 180;
            var s = new ShipModel.State
            {
                X = route.Start.X - (float)Math.Sin(h) * model.SideDragAhead, Z = route.Start.Z - (float)Math.Cos(h) * model.SideDragAhead,
                Heading = route.Start.Heading, Ahead = route.Start.Ahead,
            };
            least = 99f;
            for (int i = 0; i < 20000 && !helm.Out && helm.Failure == DockingFailure.None; i++)
            {
                double a = s.Heading * Math.PI / 180;
                float x = s.X + (float)Math.Sin(a) * model.SideDragAhead, z = s.Z + (float)Math.Cos(a) * model.SideDragAhead;
                least = Math.Min(least, route.Harbour.HullClearance(x, z, (float)a));
                helm.Step(i * 0.1f, x, z, s.Heading, s.Ahead);
                model.Pilot(ref s, helm.Order, 0.1f);
                model.Step(ref s, 0.1f, from, 8f, model.Sails);
            }
            return helm;
        }

        [Test]
        public void TheHelmTakesHerOutClearOfEverything()
        {
            foreach (float rudder in new[] { 1f, 0.8f })
                foreach (float from in new[] { 0f, 135f, 180f, 225f, 270f })
                {
                    var route = Plan(Harbour(-10f, Vessel(45f, 6f, 90f)), Wind(from), out var refusal);
                    Assert.That(route, Is.Not.Null, "wind " + from + ": " + refusal);
                    var helm = Sail(route, from, rudder, out float least);
                    Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None), "wind " + from);
                    Assert.That(helm.Out, Is.True, "wind " + from);
                    Assert.That(helm.Opening, Is.False);
                    Assert.That(least, Is.GreaterThan(0f), "wind " + from);
                    Assert.That(helm.Route.Struck, Is.False, "nobody strikes sail at sea");
                }
        }

        [Test]
        public void AHelpedShipFollowsTheOpeningAsALine()
        {
            var harbour = Harbour(-10f, Vessel(38f, 6f, 90f), Vessel(-38f, 6f, 90f));
            var route = Plan(harbour, Wind(225f), out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            var helm = DockingHelm.Outward(route);
            float x = route.Points[0].X, z = route.Points[0].Z, yaw = route.Points[0].Heading, least = 99f, speed = 0f;
            const float dt = 0.1f;
            bool started = false;
            for (float t = 0f; t < 1500f && helm.Failure == DockingFailure.None; t += dt)
            {
                speed = Math.Min(1.5f, speed + 0.05f * dt);
                helm.Step(t, x, z, yaw, speed);
                if (!started)
                    Assert.That(helm.Remaining, Is.GreaterThan(route.Length * 0.8f), "the opening is still to go");
                started = true;
                least = Math.Min(least, harbour.HullClearance(x, z, (float)(yaw * Math.PI / 180)));
                if (harbour.Clearance(x, z) >= DeparturePlanner.OpenWater && helm.Remaining < 150f) break;
                yaw += AssistRules.TurnWanted(DockingHelm.Delta(yaw, helm.Order)) * dt;
                double a = yaw * Math.PI / 180, leg = helm.LegHeading * Math.PI / 180;
                float aside = AssistRules.SpeedToward(-helm.Side);
                x += (float)(Math.Sin(a) * speed + Math.Cos(leg) * aside) * dt;
                z += (float)(Math.Cos(a) * speed - Math.Sin(leg) * aside) * dt;
            }
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None));
            Assert.That(harbour.Clearance(x, z), Is.GreaterThanOrEqualTo(DeparturePlanner.OpenWater));
            Assert.That(least, Is.GreaterThan(0f));
        }

        [Test]
        public void AShipThatNeverGathersWayIsGivenUp()
        {
            var route = Plan(Harbour(), Wind(225f), out _);
            var helm = new DepartureHelm(route);
            for (float t = 0f; t < 200f && helm.Failure == DockingFailure.None; t += 0.5f)
                helm.Step(t, route.Start.X, route.Start.Z, route.Start.Heading, 0f);
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.StoppedShort));
            Assert.That(helm.Opening, Is.True);
        }

        [Test]
        public void UnderWayAlreadySheIsPlannedForFromHerSpeed()
        {
            var start = new DepartureStart { X = 0f, Z = 40f, Heading = 45f, Ahead = 2.5f };
            var route = DeparturePlanner.Plan(Harbour(), Ship, Model, Wind(225f), new[] { start }, out _);
            Assert.That(route, Is.Not.Null);
            Assert.That(route.OpeningSeconds, Is.LessThan(10f));
            Assert.That(Sail(route, 225f, 1f, out float least).Out, Is.True);
            Assert.That(least, Is.GreaterThan(0f));
        }

        [Test]
        public void UnderWayAlreadyTheOpeningIsOneHeadingSteeredAtOnce()
        {
            // Fort Aestrin, 2026-12-20: replanned under way, openings like "125 for 18 s, then 290" had her weaving.
            foreach (float from in new[] { 0f, 62f, 135f, 225f, 300f })
                foreach (float heading in new[] { 0f, 45f, 330f })
                {
                    var start = new DepartureStart { X = 0f, Z = 60f, Heading = heading, Ahead = 3.5f };
                    var route = DeparturePlanner.Plan(Harbour(), Ship, Model, Wind(from), new[] { start }, out _);
                    if (route == null) continue;
                    Assert.That(route.Opening.Count, Is.EqualTo(1), "wind " + from + ", heading " + heading);
                    Assert.That(route.Opening[0].At, Is.EqualTo(0f));
                }
        }

        [Test]
        public void LeavingFortAestrinUnderWaySheStopsWeavingAndGetsOut()
        {
            // The Captain's medium dhow out of Fort Aestrin, 2026-12-20, wind from 62-66 at 18 m/s: every replan gave her a fresh
            // two-order opening, so she swung between about 314 and 344 for two minutes and never counted herself out.
            var ship = new DockingShip
            {
                HalfBeam = 2.65f, Bow = 12.95f, Stern = 14.28f, Draft = 2.83f, TurnRadius = 117f, TackRadius = 110f, TackSpeed = 2.2f, CanTack = true,
                CloseHauled = 45f, Drag = 0.0089f, TurnDrag = 0.0163f, WindDrag = 0.0015f, BoxAhead = 9.6f, BoxAstern = 11f, BoxHalfWidth = 2.52f,
            };
            var input = DockingTests.FortAestrin(-1.45f);
            input.Vessels.Clear();
            input.Vessels.Add(new MooredVessel { X = -74, Z = 60, Heading = 90, HalfLength = 14, HalfWidth = 4 });
            var harbour = new DockingHarbour(input, ship);
            var wind = new DockingWind { From = 64f, Speed = 17.8f, Limit = 45f, MayTack = true };
            // Where the log has her as some of those plans were made. (Nearer the quay this chart, made for docking, has her on the
            // shoal's edge.)
            var logged = new[]
            {
                new DepartureStart { X = -173, Z = 212, Heading = 333, Ahead = 4.3f },
                new DepartureStart { X = -192, Z = 268, Heading = 336, Ahead = 4.1f },
                new DepartureStart { X = -216, Z = 367, Heading = 320, Ahead = 3.5f },
            };
            foreach (var start in logged)
            {
                var r = DeparturePlanner.Plan(harbour, ship, Model, wind, new[] { start }, out var refusal);
                Assert.That(r, Is.Not.Null, "from " + start.X + ", " + start.Z + ": " + refusal);
                Assert.That(r.Opening.Count, Is.EqualTo(1), "from " + start.X + ", " + start.Z);
                TestContext.Progress.WriteLine("from " + start.X + ", " + start.Z + " heading " + start.Heading + ": steer " + r.Opening[0].Heading
                    + " for " + r.OpeningSeconds.ToString("0.0") + " s, way out " + r.Length.ToString("0") + " m, " + r.Tacks + " tacks");
            }

            // Sail the first of them in the model, by the departure helm.
            var route = DeparturePlanner.Plan(harbour, ship, Model, wind, new[] { logged[0] }, out _);
            var helm = new DepartureHelm(route);
            helm.SetWind(wind);
            double h0 = route.Start.Heading * Math.PI / 180;
            var s = new ShipModel.State
            {
                X = route.Start.X - (float)Math.Sin(h0) * Model.SideDragAhead, Z = route.Start.Z - (float)Math.Cos(h0) * Model.SideDragAhead,
                Heading = route.Start.Heading, Ahead = route.Start.Ahead,
            };
            float least = 99f, openingEnded = float.NaN, t = 0f;
            for (int i = 0; i < 6000 && !helm.Out && helm.Failure == DockingFailure.None; i++)
            {
                t = i * 0.1f;
                double a = s.Heading * Math.PI / 180;
                float x = s.X + (float)Math.Sin(a) * Model.SideDragAhead, z = s.Z + (float)Math.Cos(a) * Model.SideDragAhead;
                least = Math.Min(least, harbour.HullClearance(x, z, (float)a));
                helm.Step(t, x, z, s.Heading, s.Ahead);
                if (!helm.Opening && float.IsNaN(openingEnded)) openingEnded = t;
                Model.Pilot(ref s, helm.Order, 0.1f);
                Model.Step(ref s, 0.1f, wind.From, wind.Speed, Model.Sails);
            }
            TestContext.Progress.WriteLine("opening over at " + openingEnded + " s, out at " + t.ToString("0") + " s, least clearance " + least.ToString("0.0") + " m");
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None));
            Assert.That(helm.Out, Is.True);
            Assert.That(openingEnded, Is.LessThan(15f));
            Assert.That(least, Is.GreaterThan(0f));
        }

        [Test]
        public void TheOpeningEndsOnceSheIsOnItsLastHeadingWithWayOn()
        {
            var route = Plan(Harbour(), Wind(225f), out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            var last = route.Opening[route.Opening.Count - 1];
            // The model has her slower round than she is: the clock still runs after she is on the heading.
            route.OpeningSeconds = last.At + 30f;
            var helm = new DepartureHelm(route);
            var p = route.Points[0];
            helm.Step(last.At, p.X, p.Z, last.Heading + 20f, 2f);
            Assert.That(helm.Opening, Is.True, "not yet on the heading");
            helm.Step(last.At + 0.5f, p.X, p.Z, last.Heading + 3f, 2f);
            Assert.That(helm.Opening, Is.False);
        }

        [Test]
        public void WellOutSheIsOutEvenWhileTheOpeningLasts()
        {
            var route = Plan(Harbour(), Wind(225f), out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            var helm = new DepartureHelm(route);
            helm.Step(1f, 5000f, 5000f, route.Opening[0].Heading + 90f, 0.5f);
            Assert.That(helm.Out, Is.True);
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None));
        }

        [Test]
        public void SwungOffTheCornerThatStaysNeverNearsTheQuay()
        {
            foreach (float swing in new[] { 30f, 60f, 90f })
            {
                float distance = DepartureShove.Distance(swing, Ship.Stern, Ship.HalfBeam), last = 0f;
                for (float off = 0f; off <= distance; off += 0.25f)
                {
                    float may = DepartureShove.MaySwing(swing, off, Ship.Stern, Ship.HalfBeam);
                    Assert.That(may, Is.GreaterThanOrEqualTo(last - 0.1f).And.LessThanOrEqualTo(swing));
                    double a = may * Math.PI / 180;
                    double corner = off - Ship.Stern * Math.Sin(a) - Ship.HalfBeam * Math.Cos(a) + Ship.HalfBeam;
                    Assert.That(corner, Is.GreaterThan(-0.05), "swing " + swing + ", " + off + " m off, " + may + " degrees round");
                    last = may;
                }
                Assert.That(last, Is.EqualTo(swing).Within(0.1f));
            }
            Assert.That(DepartureShove.MaySwing(-60f, 99f, Ship.Stern, Ship.HalfBeam), Is.EqualTo(-60f));
            Assert.That(DepartureShove.Distance(0f, Ship.Stern, Ship.HalfBeam), Is.EqualTo(DepartureShove.Bodily));
        }

        [Test]
        public void TheSwingStopsWhereItShould()
        {
            const float step = 0.02f;
            float angle = 0f, turning = 0f, fastest = 0f;
            for (float t = 0f; t < 6f; t += step)
            {
                // The water's drag on it, and the wind trying to turn her back.
                turning += (DepartureShove.Turn(60f, angle, turning, step) - 1.5f * turning - 5f) * step;
                angle += turning * step;
                fastest = Math.Max(fastest, turning);
            }
            Assert.That(angle, Is.EqualTo(60f).Within(1f));
            Assert.That(fastest, Is.LessThanOrEqualTo(DepartureShove.MostTurning + 0.1f));
        }

        [Test]
        public void SheIsSwungAwayFromTheQuayAndNotIntoAVessel()
        {
            var open = DepartureShove.Starts(Harbour(), Ship, Lying, quayToStarboard: true);
            Assert.That(open.Select(s => s.Swing), Is.EquivalentTo(new[] { 0f, 0f, -30f, -60f, -90f }), "bow out is to port here");
            foreach (var s in open)
            {
                Assert.That(s.Z, Is.EqualTo(Lying.Z + s.Off).Within(0.01f));
                Assert.That(s.Off, Is.GreaterThanOrEqualTo(s.Swing == 0f ? DepartureShove.Bodily / 2f : DepartureShove.Bodily));
            }
            Assert.That(open.Single(s => s.Swing == 0f && s.Off == DepartureShove.Bodily).Cost, Is.Zero);
            Assert.That(open.Single(s => s.Swing == 0f && s.Off < DepartureShove.Bodily).Cost, Is.Positive, "only where there is no room for a whole one");
            // Another lies alongside, outside her: no room to swing.
            var shut = DepartureShove.Starts(Harbour(-10f, Vessel(0f, 17f, 90f)), Ship, Lying, quayToStarboard: true);
            Assert.That(shut.Select(s => s.Swing), Has.No.Member(-90f));
        }

        [Test]
        public void HeadToWindASwingGetsHerAway()
        {
            var starts = DepartureShove.Starts(Harbour(), Ship, Lying, quayToStarboard: true);
            var route = DeparturePlanner.Plan(Harbour(), Ship, Model, Wind(90f), starts, out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(route.Start.Swing, Is.LessThan(0f), "her bow pushed out");
            Assert.That(Sail(route, 90f, 1f, out float least).Out, Is.True);
            Assert.That(least, Is.GreaterThan(0f));
        }

        [Test]
        public void WithNoCleanWayOutSheMayRubAlongTheQuayWhileSlow()
        {
            var harbour = Harbour();
            // So close that the chart has her touching.
            var start = Lying;
            float Clear(float x, float z, float heading) => harbour.HullClearance(x, z, heading * (float)(Math.PI / 180));
            while (Clear(start.X, start.Z, start.Heading) > -0.2f) start.Z -= 0.1f;
            Assert.That(Clear(start.X, start.Z, start.Heading), Is.GreaterThan(-0.75f), "only just");
            Assert.That(DeparturePlanner.Plan(harbour, Ship, Model, Wind(225f), new[] { start }, out _), Is.Null);
            var route = DeparturePlanner.Plan(harbour, Ship, Model, Wind(225f), new[] { start }, out var refusal, mayRub: true);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            foreach (var p in route.Points.Skip(route.OpeningPoints))
                Assert.That(Clear(p.X, p.Z, p.Heading), Is.GreaterThan(0f), "clear of it once she steers");
        }

        [Test]
        public void SheDoesNotRubWhereThereIsACleanWay()
        {
            var clean = DeparturePlanner.Plan(Harbour(), Ship, Model, Wind(225f), new[] { Shoved }, out _);
            var may = DeparturePlanner.Plan(Harbour(), Ship, Model, Wind(225f), new[] { Shoved }, out _, mayRub: true);
            Assert.That(may.LeastClearance, Is.EqualTo(clean.LeastClearance));
            Assert.That(may.LeastClearance, Is.GreaterThan(0f));
        }

        [Test]
        public void TheCrewSayWhatKeepsHerIn()
        {
            DepartureTrouble Why(DockingHarbour harbour, DockingWind wind)
            {
                Assert.That(Plan(harbour, wind, out var refusal), Is.Null);
                return DepartureDiagnosis.Explain(harbour, Ship, Model, wind, new[] { Shoved }, refusal);
            }
            Assert.That(Why(Harbour(), Wind(90f)), Is.EqualTo(DepartureTrouble.HeadToWind));
            Assert.That(Why(Harbour(-1.5f), Wind(270f)), Is.EqualTo(DepartureTrouble.Shallow));
            // The wind blows onto the quay, and she is kept so far off it that only courses back to the land are left.
            var strict = Wind(0f);
            strict.Limit = 120f;
            Assert.That(Why(Harbour(), strict), Is.EqualTo(DepartureTrouble.Policies));
        }

        [Test]
        public void EveryTroubleHasItsLines()
        {
            var dir = new System.IO.DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "Lines", "barks.txt"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Lines/barks.txt");
            string lines = System.IO.File.ReadAllText(System.IO.Path.Combine(dir.FullName, "Lines", "barks.txt"));
            foreach (DepartureTrouble trouble in Enum.GetValues(typeof(DepartureTrouble)))
            {
                Assert.That(lines, Does.Contain("[" + DepartureDiagnosis.LineKey(trouble) + "]"), trouble.ToString());
                Assert.That(DepartureDiagnosis.Notice(trouble), Is.Not.Empty);
            }
        }

        [Test]
        public void HeadToWindSheCannotLeave()
        {
            Assert.That(Plan(Harbour(), Wind(90f), out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DepartureRefusal.HeadToWind));
        }

        [Test]
        public void WithNoWaterUnderHerSheStays()
        {
            Assert.That(Plan(Harbour(-1.5f), Wind(270f), out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DepartureRefusal.NoRoom));
        }

        [Test]
        public void HemmedInSheCannotGetUnderWay()
        {
            var harbour = Harbour(-10f, Vessel(17.5f, 8f, 0f), Vessel(-20f, 8f, 0f), Vessel(0f, 18f, 90f), Vessel(20f, 18f, 90f), Vessel(-20f, 18f, 90f));
            Assert.That(Plan(harbour, Wind(270f), out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DepartureRefusal.NoOpening));
        }

        [Test]
        public void SheKeepsOffTheWindAndDoesNotTackUnlessSheMust()
        {
            var wind = Wind(0f);
            var route = Plan(Harbour(), wind, out _);
            Assert.That(route.Tacks, Is.Zero);
            foreach (var p in route.Points.Skip(route.OpeningPoints))
                Assert.That(Math.Abs(DockingHelm.Delta(wind.From, p.Heading)), Is.GreaterThanOrEqualTo(wind.Limit - 0.1f));
        }

        [Test]
        public void OneOfTheCaptainsOtherShipsTacksOutWhenThatIsQuicker()
        {
            // Bound up into the wind, with the Captain's policy to wear: she wears, unless the help turns her, and then she takes
            // the quicker way, which tacks.
            var alone = Plan(Harbour(), DockingWind.Under(Ship, 0f, 8f, 0, true), out var refusal, 0f);
            Assert.That(alone, Is.Not.Null, refusal.ToString());
            Assert.That(alone.Tacks, Is.Zero);
            var helped = Plan(Harbour(), DockingWind.Under(Ship, 0f, 8f, 0, true, assisted: true), out refusal, 0f);
            Assert.That(helped, Is.Not.Null, refusal.ToString());
            Assert.That(helped.Cost, Is.LessThanOrEqualTo(alone.Cost), helped.Tacks + " tacks");
        }

        [Test]
        public void SheComesOutOnTheSideOfHerDestination()
        {
            var harbour = Harbour();
            var wind = Wind(180f);
            var east = Plan(harbour, wind, out _, 80f).Points.Last();
            var west = Plan(harbour, wind, out _, 280f).Points.Last();
            Assert.That(east.X, Is.GreaterThan(west.X + 100f));
        }
    }
}
