using System;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// The docking planner and rules (docs/AutoDocking.md) on a made-up island: a straight quay along z = 0 facing north,
    /// land behind it, deep water in front.
    /// </summary>
    [TestFixture]
    public class DockingTests
    {
        private const float Cell = 5f;
        private static readonly DockingShip Ship = new DockingShip();
        // Drawing the water is the slow part here, so the plain harbour is drawn once.
        private static readonly HarbourInput Plain = Harbour();
        private static HarbourInput _drawnFor;
        private static DockingHarbour _drawn;

        internal static IslandSurvey Island(float seabed = -10f)
        {
            // Land south of z = -5, sea north of it, 600 m each way; a quay 120 m long and 12 m deep with its face on z = 0.
            int n = 241;
            var s = new IslandSurvey { X0 = -600, Z0 = -600, Nx = n, Nz = n, Heights = new float[n * n] };
            s.Meta.cell = Cell;
            s.Meta.seabed_floor = -20f;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float x = s.X0 + i * Cell, z = s.Z0 + j * Cell;
                    s.Heights[j * n + i] = z < -5f && Math.Abs(x) < 250f ? 4f : seabed;
                }
            s.TownRes = 2f;
            s.TownX0 = -60f;
            s.TownZ1 = 0f;
            s.TownW = 240;
            s.TownH = 24;
            s.Town = Enumerable.Repeat((byte)1, s.TownW * s.TownH).ToArray();
            return s;
        }

        private static HarbourInput Harbour(float seabed = -10f)
        {
            var h = new HarbourInput { Survey = Island(seabed) };
            foreach (float x in new[] { -30f, -10f, 10f, 30f }) h.Bollards.Add(new[] { x, -1f });
            return h;
        }

        private static DockingWind Wind(float from, int points = 3, bool wear = false, float speed = 8f) =>
            DockingWind.Under(new DockingShip(), from, speed, points, wear);

        private static DockingRoute Plan(HarbourInput h, DockingWind wind, float bearing, out DockingRefusal refusal)
        {
            var ship = Ship;
            if (!ReferenceEquals(h, _drawnFor))
            {
                _drawn = new DockingHarbour(h, ship);
                _drawnFor = h;
            }
            float x = 800f * (float)Math.Sin(bearing * Math.PI / 180), z = 800f * (float)Math.Cos(bearing * Math.PI / 180);
            return DockingPlanner.Plan(_drawn, ship, wind, x, z, 0f, -20f, out refusal, out _);
        }

        [Test]
        public void SheSailsOnWhileTheCrewPlan()
        {
            // Straight on.
            float x = 0f, z = 0f, heading = 90f;
            PlanningDrift.Ahead(ref x, ref z, ref heading, 90f, 200f, 150f);
            Assert.That(x, Is.EqualTo(200f).Within(0.1f));
            Assert.That(z, Is.EqualTo(0f).Within(0.1f));

            // A quarter turn through north on her circle, then straight on.
            x = z = 0f;
            heading = 315f;
            float quarter = 150f * (float)Math.PI / 2f;
            PlanningDrift.Ahead(ref x, ref z, ref heading, 45f, quarter + 100f, 150f);
            float side = (float)Math.Sqrt(0.5) * 100f;
            Assert.That(x, Is.EqualTo(side).Within(1f));
            Assert.That(z, Is.EqualTo(150f * (float)Math.Sqrt(2) + side).Within(1f));
            Assert.That(heading, Is.EqualTo(45f).Within(0.1f));
        }

        [Test]
        public void SheIsNotReckonedOntoTheLand()
        {
            var harbour = new DockingHarbour(Plain, Ship);
            float x = 0f, z = 300f, heading = 180f;
            PlanningDrift.Ahead(ref x, ref z, ref heading, 180f, 600f, 150f, harbour.HullClearance);
            Assert.That(z, Is.InRange(5f, 60f));
            Assert.That(harbour.HullClearance(x, z, (float)Math.PI), Is.GreaterThanOrEqualTo(5f));
        }

        [Test]
        public void TheWayInStartsOffNearHerHeading()
        {
            // Off the quay with the wind abeam, she can stand off either way first: the one she is pointing suits her best.
            var wind = Wind(270);
            var harbour = new DockingHarbour(Plain, Ship);
            foreach (float heading in new[] { 0f, 90f, 180f })
            {
                var route = DockingPlanner.Plan(harbour, Ship, wind, 0, 700, 0, 0, out _, out _, heading);
                Assert.That(route, Is.Not.Null);
                Assert.That(Math.Abs(DockingHelm.Delta(heading, route.Points[0].Heading)), Is.LessThanOrEqualTo(60f), "heading " + heading);
            }
        }

        [Test]
        public void ShoalsOfNeighbouringLandCountToo()
        {
            // A bank off to the north-east that the island's own survey knows nothing of, beyond its edge.
            var h = Harbour();
            h.Around = new IslandSurvey { X0 = -1000, Z0 = -1000, Nx = 401, Nz = 401, Heights = Enumerable.Repeat(float.NaN, 401 * 401).ToArray() };
            h.Around.Meta.cell = Cell;
            h.Around.Meta.seabed_floor = -50f;
            for (int j = 340; j <= 360; j++)
                for (int i = 340; i <= 360; i++)
                    h.Around.Heights[j * 401 + i] = -1f;
            var harbour = new DockingHarbour(h, Ship);
            Assert.That(harbour.Clearance(750, 750), Is.EqualTo(0f));
            Assert.That(harbour.Clearance(750, 600), Is.InRange(80f, 105f));
            Assert.That(new DockingHarbour(Plain, Ship).Clearance(750, 750), Is.GreaterThan(100f));
        }

        // The quay's town with a bridge all round it, 100 m off and 10 m wide, which every way in passes under.
        private static HarbourInput BehindBridge(float under)
        {
            var h = Harbour();
            var s = h.Survey;
            s.TownX0 = -160f;
            s.TownZ1 = 110f;
            s.TownW = 640;
            s.TownH = 440;
            s.Town = new byte[s.TownW * s.TownH];
            s.TownUnder = Enumerable.Repeat(float.PositiveInfinity, s.Town.Length).ToArray();
            for (int r = 0; r < s.TownH; r++)
                for (int c = 0; c < s.TownW; c++)
                {
                    float x = s.TownX0 + (c + 0.5f) / 2f, z = s.TownZ1 - (r + 0.5f) / 2f;
                    bool quay = Math.Abs(x) < 60f && z < 0f && z > -12f, bridge = Math.Abs(x) > 150f || z > 100f;
                    if (!quay && !bridge) continue;
                    s.Town[r * s.TownW + c] = (byte)(quay ? 1 : 2);
                    s.TownUnder[r * s.TownW + c] = quay ? -3f : under;
                }
            return h;
        }

        [Test]
        public void PassesUnderABridgeThatClearsHerMasts()
        {
            var h = BehindBridge(40f);
            h.MastHeight = 25f;
            var harbour = new DockingHarbour(h, Ship);
            Assert.That(harbour.Clearance(0f, 105f), Is.GreaterThan(5f), "under the bridge");
            Assert.That(harbour.Clearance(0f, -5f), Is.EqualTo(0f), "the quay stays");
            Assert.That(h.Survey.TownAt(0f, 105f), Is.EqualTo(2), "the chart keeps its bridge");
            var route = Plan(h, Wind(90f), 0f, out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
        }

        [Test]
        public void ABridgeTooLowForHerIsSolid()
        {
            var h = BehindBridge(40f);
            h.MastHeight = 39.5f;
            Assert.That(new DockingHarbour(h, Ship).Clearance(0f, 105f), Is.EqualTo(0f), "her masts");
            Assert.That(Plan(h, Wind(90f), 0f, out _), Is.Null);
            h.MastHeight = 36f;
            Assert.That(new DockingHarbour(h, Ship).Clearance(0f, 105f), Is.GreaterThan(0f));
            h.HighWater = 3f;
            Assert.That(new DockingHarbour(h, Ship).Clearance(0f, 105f), Is.EqualTo(0f), "at high water");
            h = BehindBridge(40f);
            h.MastHeight = 25f;
            h.Survey.TownUnder = null;
            Assert.That(new DockingHarbour(h, Ship).Clearance(0f, 105f), Is.EqualTo(0f), "nobody looked how high it is");
        }

        [Test]
        public void ABridgesPiersStaySolid()
        {
            var h = BehindBridge(40f);
            h.MastHeight = 25f;
            var s = h.Survey;
            for (int r = 0; r < 20; r++)
                for (int c = 316; c < 324; c++) s.TownUnder[r * s.TownW + c] = 0.4f;
            var harbour = new DockingHarbour(h, Ship);
            Assert.That(harbour.Clearance(0f, 105f), Is.EqualTo(0f));
            Assert.That(harbour.Clearance(30f, 105f), Is.GreaterThan(5f));
        }

        [Test]
        public void FindsAWayAlongsideInEveryWind()
        {
            for (int from = 0; from < 360; from += 45)
                foreach (float bearing in new[] { -45f, 0f, 45f })
                {
                    var route = Plan(Plain, Wind(from), bearing, out var refusal);
                    string at = "wind " + from + ", from " + bearing;
                    Assert.That(route, Is.Not.Null, at + ": " + refusal);
                    Assert.That(route.LeastClearance, Is.GreaterThanOrEqualTo(2.4f), at);
                    Assert.That(route.Berth.LieZ, Is.InRange(1f, 8f), at + ": she lies off the quay's face");
                    var last = route.Points.Last();
                    Assert.That(last.X, Is.EqualTo(route.Berth.ArriveX).Within(0.1f), at);
                    Assert.That(last.Z, Is.EqualTo(route.Berth.ArriveZ).Within(0.1f), at);
                }
        }

        [Test]
        public void TheQuaySideFollowsFromHerHeading()
        {
            var route = Plan(Plain, Wind(0), 0f, out _);
            // The quay lies south of her: to starboard when she heads east.
            bool east = Math.Sin(route.Berth.LieHeading * Math.PI / 180) > 0;
            Assert.That(route.Berth.Starboard, Is.EqualTo(east));
        }

        /// <summary>Two legs of 300 m, 50 degrees either side of a north wind, with a tack between them.</summary>
        private static DockingRoute RouteWithATack()
        {
            var r = new DockingRoute { Ship = Ship, Wind = Wind(0), Tacks = 1 };
            float x = 0, z = 0;
            void Leg(float heading, float metres, bool tack)
            {
                x += metres * (float)Math.Sin(heading * Math.PI / 180);
                z += metres * (float)Math.Cos(heading * Math.PI / 180);
                r.Points.Add(new RoutePoint { X = x, Z = z, Heading = heading, Tack = tack });
            }
            for (int i = 0; i < 60; i++) Leg(50f, 5f, false);
            for (int h = 40; h >= -40; h -= 10) Leg(h, 7f, true);
            for (int i = 0; i < 120; i++) Leg(-50f, 5f, false);
            r.Berth = new DockingBerth { ArriveX = x, ArriveZ = z, ArriveHeading = -50f };
            return r;
        }

        [Test]
        public void TheNextTackIsSeenComing()
        {
            var helm = new DockingHelm(RouteWithATack());
            float x = 0, z = 0, yaw = 50f, warned = float.NaN, last = float.PositiveInfinity, begun = float.NaN;
            const float speed = 3.5f, dt = 0.1f;
            bool after = false;
            for (float t = 0; t < 150f && helm.Failure == DockingFailure.None; t += dt)
            {
                helm.Step(t, x, z, yaw, speed);
                if (float.IsNaN(begun) && !helm.Tacking && !float.IsPositiveInfinity(helm.ToTack))
                {
                    Assert.That(helm.ToTack, Is.LessThanOrEqualTo(last + 0.5f), "it only comes nearer");
                    last = helm.ToTack;
                    Assert.That(helm.TackSide, Is.EqualTo(1), "onto -50 the wind is to starboard");
                    if (float.IsNaN(warned) && helm.ToTack < speed * 20f) warned = t;
                }
                if (helm.Tacking)
                {
                    if (float.IsNaN(begun)) begun = t;
                    Assert.That(float.IsPositiveInfinity(helm.ToTack), Is.True, "no other to come");
                }
                else if (!float.IsNaN(begun))
                {
                    after = true;
                    Assert.That(float.IsPositiveInfinity(helm.ToTack), Is.True, "the one just made isn't announced again");
                }
                float turn = DockingHelm.Delta(yaw, helm.Order);
                yaw += Math.Max(-4f * dt, Math.Min(4f * dt, turn));
                x += speed * dt * (float)Math.Sin(yaw * Math.PI / 180);
                z += speed * dt * (float)Math.Cos(yaw * Math.PI / 180);
            }
            Assert.That(helm.Tacks, Is.EqualTo(1));
            Assert.That(after, Is.True, "she came through");
            Assert.That(last, Is.LessThan(1f), "the warning runs down to the helm going over");
            Assert.That(begun - warned, Is.EqualTo(20f).Within(1.5f), "twenty seconds' warning is twenty seconds");
        }

        [Test]
        public void WearingMeansNeverTurningThroughTheWind()
        {
            for (int from = 0; from < 360; from += 30)
                foreach (float bearing in new[] { -45f, 0f, 45f })
                {
                    var route = Plan(Plain, Wind(from, wear: true), bearing, out _);
                    if (route == null) continue;
                    Assert.That(route.Tacks, Is.Zero);
                    for (int i = 1; i < route.Points.Count; i++)
                    {
                        float a = DockingHelm.Delta(route.Points[i - 1].Heading, from), b = DockingHelm.Delta(route.Points[i].Heading, from);
                        Assert.That(a * b < -0.1f && Math.Abs(a) + Math.Abs(b) < 90f, Is.False, "wind " + from + ": crosses the wind's eye at point " + i);
                    }
                }
        }

        [Test]
        public void UnderSailShePointsNoCloserThanTheCaptainAllows()
        {
            foreach (int points in new[] { 3, 5, 6 })
                for (int from = 0; from < 360; from += 45)
                {
                    var wind = Wind(from, points);
                    var route = Plan(Plain, wind, 0f, out _);
                    if (route == null || route.Tacks > 0) continue;
                    foreach (var p in route.Points)
                    {
                        float dx = p.X - route.Berth.ArriveX, dz = p.Z - route.Berth.ArriveZ;
                        if (dx * dx + dz * dz < 180 * 180) continue; // coasting in, sails struck
                        Assert.That(Math.Abs(DockingHelm.Delta(p.Heading, from)), Is.GreaterThanOrEqualTo(wind.Limit - 0.1f), points + " points, wind " + from);
                    }
                }
        }

        [Test]
        public void TheCaptainsPointsAreTakenAsTrueWind()
        {
            Assert.That(Wind(0, 3).Limit, Is.EqualTo(50f).Within(1f), "the default policy is about what she can sail anyway");
            Assert.That(Wind(0, 1).Limit, Is.LessThan(30f), "the Captain's word goes before her figures");
            Assert.That(Wind(0, 0).Limit, Is.EqualTo(50f), "with no policy, her own figure");
            Assert.That(Wind(0, 5).Limit, Is.GreaterThan(5 * 11.25f), "the true wind lies further aft than the apparent");
            Assert.That(Wind(0, 5).MayTack, Is.True);
            Assert.That(Wind(0, wear: true).MayTack, Is.False);
        }

        [Test]
        public void RefusesWhereThereIsNoBerth()
        {
            var none = Harbour();
            none.Bollards.Clear();
            Assert.That(Plan(none, Wind(0), 0f, out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DockingRefusal.NoBerth));

            Assert.That(Plan(Harbour(seabed: -2f), Wind(0), 0f, out refusal), Is.Null, "too shallow for her");
            Assert.That(refusal, Is.EqualTo(DockingRefusal.NoBerth));

            var taken = Harbour();
            taken.Vessels.Add(new MooredVessel { X = 0, Z = 5, Heading = 90, HalfLength = 40, HalfWidth = 4 });
            Assert.That(Plan(taken, Wind(0), 0f, out refusal), Is.Null, "another vessel fills the quay");
            Assert.That(refusal, Is.EqualTo(DockingRefusal.NoBerth));
        }

        // ---- a remote ship, helped along (docs/Flotilla.md)

        // She goes ahead and turns as the quiet help has her, and drifts to leeward unless it holds her on the line.
        private static void Helped(DockingHelm helm, float x, float z, float yaw, float speed, float leeway, bool held, Func<float, float, float, bool> done)
        {
            const float dt = 0.1f;
            for (float t = 0f; t < 1500f && helm.Failure == DockingFailure.None; t += dt)
            {
                helm.Step(t, x, z, yaw, speed);
                if (done(x, z, yaw)) return;
                yaw += AssistRules.TurnWanted(DockingHelm.Delta(yaw, helm.Order)) * dt;
                double a = yaw * Math.PI / 180, leg = helm.LegHeading * Math.PI / 180;
                float aside = held ? AssistRules.SpeedToward(-helm.Side) : 0f;
                x += (float)(Math.Sin(a) * speed + Math.Cos(leg) * aside) * dt + leeway * dt;
                z += (float)(Math.Cos(a) * speed - Math.Sin(leg) * aside) * dt;
            }
        }

        [Test]
        public void TheHelmKnowsWhichSideOfTheRouteSheIs()
        {
            var route = Plan(Plain, Wind(180), 0f, out _);
            var helm = new DockingHelm(route);
            RoutePoint a = route.Points[0], b = route.Points[1];
            double h = Math.Atan2(b.X - a.X, b.Z - a.Z);
            foreach (float side in new[] { 6f, -6f })
            {
                helm = new DockingHelm(route);
                helm.Step(0f, a.X + (b.X - a.X) * 0.5f + (float)Math.Cos(h) * side, a.Z + (b.Z - a.Z) * 0.5f - (float)Math.Sin(h) * side, a.Heading, 2f);
                Assert.That(helm.Side, Is.EqualTo(side).Within(1f));
                Assert.That(Math.Abs(DockingHelm.Delta(helm.LegHeading, (float)(h * 180 / Math.PI))), Is.LessThan(10f));
            }
        }

        [Test]
        public void AHelpedShipComesInOnHerRouteHoweverTheWindSetsHer()
        {
            foreach (float from in new[] { 0f, 90f, 180f, 270f })
            {
                var route = Plan(Plain, Wind(from), 0f, out var refusal);
                Assert.That(route, Is.Not.Null, "wind " + from + ": " + refusal);
                var helm = new DockingHelm(route);
                var p = route.Points[0];
                float least = 99f;
                Helped(helm, p.X, p.Z, p.Heading, 2f, 0.2f, true, (x, z, yaw) =>
                {
                    least = Math.Min(least, _drawn.HullClearance(x, z, (float)(yaw * Math.PI / 180)));
                    return PassageRules.TakesOver(helm.Remaining, false, 2f);
                });
                Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None), "wind " + from);
                Assert.That(helm.Remaining, Is.LessThan(PassageRules.TakeOverWithin), "wind " + from);
                Assert.That(least, Is.GreaterThan(0f), "wind " + from);
            }
        }

        /// <summary>Carried along by <see cref="HarbourRails"/> to the end of the route; her place there. Stops early when told to.</summary>
        private static CreepPoint OnRails(DockingHelm helm, CreepPoint at, float speed, float wanted, float dt, Action<CreepPoint, float> look, Func<bool> stop, ref float time)
        {
            helm.Step(time, at.X, at.Z, at.Heading, speed);
            var rails = new HarbourRails(helm, at.X, at.Z);
            for (int i = 0; i < 40000 && helm.Failure == DockingFailure.None && helm.Remaining > 0.5f && !stop(); i++)
            {
                at = rails.Step(dt, at.Heading, wanted, PassageRules.Fastest(helm.Remaining), ref speed);
                time += dt;
                helm.Step(time, at.X, at.Z, at.Heading, speed);
                look(at, speed);
            }
            return at;
        }

        [TestCase(0.05f)]
        [TestCase(HarbourRails.LongestStep)]
        public void AFrozenShipIsCarriedInToHerBerth(float dt)
        {
            foreach (float from in new[] { 0f, 90f, 180f, 270f })
            {
                var route = Plan(Plain, Wind(from), 0f, out var refusal);
                Assert.That(route, Is.Not.Null, "wind " + from + ": " + refusal);
                var helm = new DockingHelm(route);
                var p = route.Points[0];
                float least = 99f, last = 0f, time = 0f;
                var end = OnRails(helm, new CreepPoint { X = p.X, Z = p.Z, Heading = p.Heading }, 2f, 3f, dt, (at, speed) =>
                {
                    least = Math.Min(least, _drawn.HullClearance(at.X, at.Z, (float)(at.Heading * Math.PI / 180)));
                    last = speed;
                }, () => false, ref time);
                Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None), "wind " + from);
                Assert.That(helm.MostOff, Is.LessThan(1f), "wind " + from);
                Assert.That(least, Is.GreaterThan(0f), "wind " + from);
                Assert.That(last, Is.LessThan(0.6f), "her way is off her, wind " + from);
                Assert.That(Math.Abs(end.X - route.Berth.ArriveX) + Math.Abs(end.Z - route.Berth.ArriveZ), Is.LessThan(2f), "wind " + from);
                Assert.That(Math.Abs(DockingHelm.Delta(end.Heading, route.Berth.ArriveHeading)), Is.LessThan(10f), "wind " + from);
            }
        }

        [Test]
        public void FrozenThroughATackSheComesOutOnTheOtherSide()
        {
            var helm = new DockingHelm(RouteWithATack());
            float time = 0f;
            var end = OnRails(helm, new CreepPoint { Heading = 50f }, 3f, 3f, 0.25f, (at, speed) => { }, () => helm.Tacks == 1 && !helm.Tacking && helm.Remaining < 500f, ref time);
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None));
            Assert.That(helm.Tacks, Is.EqualTo(1));
            Assert.That(Math.Abs(DockingHelm.Delta(end.Heading, -50f)), Is.LessThan(5f));
        }

        [Test]
        public void FrozenPartWayOffHerRouteSheIsEasedOntoItAndCanBeLetGoAgain()
        {
            var route = Plan(Plain, Wind(180), 0f, out _);
            var helm = new DockingHelm(route);
            RoutePoint a = route.Points[0], b = route.Points[1];
            double h = Math.Atan2(b.X - a.X, b.Z - a.Z);
            var at = new CreepPoint { X = a.X + (float)Math.Cos(h) * 10f, Z = a.Z - (float)Math.Sin(h) * 10f, Heading = a.Heading };
            float before = float.NaN, time = 0f, jump = 0f;
            CreepPoint was = at;
            float half = helm.Total / 2f;
            var end = OnRails(helm, at, 2f, 3f, 0.1f, (now, speed) =>
            {
                jump = Math.Max(jump, (float)Math.Sqrt((now.X - was.X) * (now.X - was.X) + (now.Z - was.Z) * (now.Z - was.Z)));
                was = now;
                before = speed;
            }, () => helm.Remaining < half, ref time);
            Assert.That(jump, Is.LessThan(0.5f), "no leap");
            Assert.That(helm.OffRoute, Is.LessThan(1f));
            Assert.That(before, Is.GreaterThan(1.5f));
            // Live again, by the same helm.
            float order = helm.Order;
            helm.Step(time + 0.02f, end.X, end.Z, end.Heading, before);
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None));
            Assert.That(Math.Abs(DockingHelm.Delta(order, helm.Order)), Is.LessThan(5f));
            Assert.That(helm.Remaining, Is.LessThan(half + 1f));
        }

        private static DockingTrouble Trouble(HarbourInput h, DockingWind? inWind = null)
        {
            var wind = inWind ?? Wind(0);
            Assert.That(Plan(h, wind, 0f, out var refusal), Is.Null);
            return DockingDiagnosis.Explain(_drawn, Ship, wind, 0, 800, 0, -20, refusal);
        }

        private static void Raise(HarbourInput h, float height, float x0, float x1, float z0, float z1)
        {
            for (int j = 0; j < 241; j++)
                for (int i = 0; i < 241; i++)
                {
                    float x = -600 + i * Cell, z = -600 + j * Cell;
                    if (x >= x0 && x <= x1 && z >= z0 && z <= z1) h.Survey.Heights[j * 241 + i] = height;
                }
        }

        [Test]
        public void SaysWhatIsWrongWithTheBerths()
        {
            var none = Harbour();
            none.Bollards.Clear();
            Assert.That(Trouble(none), Is.EqualTo(DockingTrouble.NoQuay));

            Assert.That(Trouble(Harbour(seabed: -2f)), Is.EqualTo(DockingTrouble.BerthsShallow));

            // She needs 2.5 m: there at high water only.
            var dry = Harbour(seabed: -2f);
            dry.HighWater = 1f;
            Assert.That(Trouble(dry), Is.EqualTo(DockingTrouble.BerthsDry));

            var dhow = new MooredVessel { X = 0, Z = 5, Heading = 90, HalfLength = 40, HalfWidth = 4 };
            var taken = Harbour();
            taken.Vessels.Add(dhow);
            Assert.That(Trouble(taken), Is.EqualTo(DockingTrouble.BerthsTaken));

            var both = Harbour(seabed: -2f);
            both.HighWater = 1f;
            both.Vessels.Add(dhow);
            Assert.That(Trouble(both), Is.EqualTo(DockingTrouble.BerthsDryAndTaken));
        }

        /// <summary>
        /// Like Firefly Grotto: the quay is the cavern's rock floor, not the town, and from above the whole harbour is the hill
        /// over it, with the roof this high.
        /// </summary>
        private static HarbourInput Grotto(float roof, float mastHeight)
        {
            var h = Harbour();
            var s = h.Survey;
            s.Town = new byte[0];
            s.TownW = s.TownH = 0;
            int n = s.Nx;
            s.Under = Enumerable.Repeat(float.NaN, n * n).ToArray();
            s.Roof = Enumerable.Repeat(float.NaN, n * n).ToArray();
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float x = s.X0 + i * Cell, z = s.Z0 + j * Cell;
                    if (Math.Abs(x) > 150f || z < -60f || z > 150f) continue;
                    int k = j * n + i;
                    s.Under[k] = s.Heights[k];
                    s.Roof[k] = roof;
                    s.Heights[k] = roof + 40f;
                }
            h.Bollards.Clear();
            foreach (float x in new[] { -30f, -10f, 10f, 30f }) h.Bollards.Add(new[] { x, -10f });
            h.MastHeight = mastHeight;
            return h;
        }

        [Test]
        public void DocksAtARockQuayUnderACavernRoof()
        {
            var route = Plan(Grotto(roof: 40f, mastHeight: 20f), Wind(90), 0f, out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(route.Berth.LieZ, Is.InRange(-8f, 0f), "she lies off the rock quay");
        }

        [Test]
        public void NoWayInUnderARoofTooLowForHerMasts()
        {
            Assert.That(Plan(Grotto(roof: 15f, mastHeight: 20f), Wind(90), 0f, out _), Is.Null);
        }

        [Test]
        public void SaysWhatIsInTheWay()
        {
            // A bar round the quay, to the land either side.
            var shoals = Harbour();
            Raise(shoals, -1f, -300, 300, 250, 270);
            Raise(shoals, -1f, -300, -280, -100, 270);
            Raise(shoals, -1f, 280, 300, -100, 270);
            Raise(shoals, -1f, -300, 300, -100, -5);
            Assert.That(Trouble(shoals), Is.EqualTo(DockingTrouble.Shoals));

            // A gap in it that another vessel fills.
            var vessels = Harbour();
            Raise(vessels, -1f, -300, -20, 250, 270);
            Raise(vessels, -1f, 20, 300, 250, 270);
            Raise(vessels, -1f, -300, -280, -100, 270);
            Raise(vessels, -1f, 280, 300, -100, 270);
            Raise(vessels, -1f, -300, 300, -100, -5);
            vessels.Vessels.Add(new MooredVessel { X = 0, Z = 260, Heading = 90, HalfLength = 18, HalfWidth = 4 });
            Assert.That(Trouble(vessels), Is.EqualTo(DockingTrouble.VesselsInTheWay));
        }

        [Test]
        public void BlamesTheWindAndThePoliciesWhereThereIsWater()
        {
            var ship = new DockingShip { CanTack = false };
            var wind = DockingWind.Under(ship, 0, 8f, 3, true);
            var harbour = new DockingHarbour(Plain, ship);
            Assert.That(DockingDiagnosis.Explain(harbour, ship, wind, 0, 800, 0, -20, DockingRefusal.NoRoute), Is.EqualTo(DockingTrouble.Wind));
            wind = DockingWind.Under(ship, 0, 8f, 8, true);
            Assert.That(DockingDiagnosis.Explain(harbour, ship, wind, 0, 800, 0, -20, DockingRefusal.NoRoute), Is.EqualTo(DockingTrouble.Policies));
        }

        [Test]
        public void OneOfTheCaptainsOtherShipsMayAlwaysTack()
        {
            // A beat in from 800 m out, the wind off the quay. Pushed round by the help she can't hang in irons: where she could only wear round the long way, she tacks, as
            // slowly as her figures say, and is in sooner.
            var ship = new DockingShip { CanTack = false, TackSpeed = 1f, TackRadius = 60f };
            var harbour = new DockingHarbour(Plain, ship);
            var alone = DockingPlanner.Plan(harbour, ship, DockingWind.Under(ship, 180, 8f, 3, true), 0, 800, 0, -20, out var refusal, out _);
            Assert.That(alone, Is.Not.Null, refusal.ToString());
            Assert.That(alone.Tacks, Is.EqualTo(0), "she can't tack, by policy and rig");
            var helped = DockingPlanner.Plan(harbour, ship, DockingWind.Under(ship, 180, 8f, 3, true, assisted: true), 0, 800, 0, -20, out refusal, out _);
            Assert.That(helped, Is.Not.Null, refusal.ToString());
            Assert.That(helped.Tacks, Is.GreaterThan(0), "alone " + alone.Length.ToString("F0") + " m, " + alone.Tacks + " tacks, " + alone.SecondsToTieUp().ToString("F0")
                + " s; helped " + helped.Length.ToString("F0") + " m, " + helped.Tacks + " tacks, " + helped.SecondsToTieUp().ToString("F0") + " s; first legs "
                + string.Join(" ", helped.Points.Take(12).Select(q => q.Heading.ToString("F0"))));
            Assert.That(helped.SecondsToTieUp(), Is.LessThan(alone.SecondsToTieUp()), "in sooner: " + helped.Length.ToString("F0") + " m against " + alone.Length.ToString("F0"));
        }

        [Test]
        public void AVesselAcrossThePierIsInNobodysWay()
        {
            // A pier 3 m wide standing in the water, bollards along its middle, and a dhow on its south side.
            var h = Harbour();
            Raise(h, -10f, -600, 600, -600, 600);
            h.Survey.TownH = 6;
            h.Survey.Town = Enumerable.Repeat((byte)1, h.Survey.TownW * h.Survey.TownH).ToArray();
            h.Vessels.Add(new MooredVessel { X = 0, Z = -6, Heading = 90, HalfLength = 40, HalfWidth = 2 });
            var route = Plan(h, Wind(90), 0f, out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(route.Berth.LieZ, Is.GreaterThan(0f), "the free side");
        }

        [Test]
        public void TheRouteTellsHowLongSheTakesAndWhatWaterTheBerthNeeds()
        {
            var route = Plan(Plain, Wind(90), 0f, out _);
            // At 1 to 4 m/s, and the lines.
            Assert.That(route.SecondsToTieUp(), Is.InRange(route.Length / 4f + 100f, route.Length + 300f));
            // 10 m of water; she draws 1.8 and wants 0.7 to spare.
            var berth = route.Berth;
            Assert.That(route.SeaNeededAt(berth.LieX, berth.LieZ, berth.LieHeading), Is.EqualTo(-7.5f).Within(0.01f));
            // Hove in until she touches the quay, it is still only the bottom that counts.
            Assert.That(route.SeaNeededAt(berth.LieX, Ship.HalfBeam - 1f, berth.LieHeading), Is.EqualTo(-7.5f).Within(0.01f));
        }

        [Test]
        public void TheTideIsFirstPlannedForTheSoonestSheCouldBeIn()
        {
            // Fort Aestrin, 2026-12-21: the old first guess (240 s + 1 s for every 2 m) put her alongside after 890 s from 1.3 km,
            // past the next low water, and turned every berth away. The Captain had her tied up in 400 s.
            var wind = Wind(90);
            var route = Plan(Plain, wind, 0f, out _);
            float soonest = DockingRoute.SoonestTieUp(route.Length, Ship, wind);
            Assert.That(soonest, Is.LessThanOrEqualTo(route.SecondsToTieUp()), "never longer than the route itself");
            Assert.That(DockingRoute.SoonestTieUp(1300f, Ship, Wind(90, speed: 16.6f)), Is.LessThan(400f), "the Captain's 400 s from 1.3 km, in that day's wind");
            Assert.That(DockingRoute.SoonestTieUp(0f, Ship, wind), Is.EqualTo(40f).Within(0.01f), "the lines alone");
            Assert.That(DockingRoute.SoonestTieUp(2000f, Ship, wind), Is.GreaterThan(DockingRoute.SoonestTieUp(1000f, Ship, wind)));
        }

        /// <summary>A pier along z = 0 off a beach that falls away from it: so deep at the pier, and so much deeper each metre out.</summary>
        private static HarbourInput Beach(float atQuay, float slope)
        {
            var h = Harbour();
            h.Survey.TownH = 6;
            h.Survey.Town = Enumerable.Repeat((byte)1, h.Survey.TownW * h.Survey.TownH).ToArray();
            for (int j = 0; j < 241; j++)
                for (int i = 0; i < 241; i++)
                    h.Survey.Heights[j * 241 + i] = Math.Max(-20f, -atQuay - slope * (-600 + j * Cell));
            return h;
        }

        [Test]
        public void WhereTheBottomSlopesAwaySheLiesFurtherOff()
        {
            // As at Alchemist's Island at low water: too shallow close in, deep enough where the lines are thrown. She needs 2.5 m.
            var route = Plan(Beach(1.4f, 0.23f), Wind(90), 0f, out var refusal);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            Assert.That(route.Berth.LieZ - Ship.HalfBeam, Is.InRange(4f, 8f));
            Assert.That(route.Berth.ArriveZ, Is.GreaterThan(route.Berth.LieZ));
            Assert.That(route.SeaNeededAt(0, route.Berth.LieZ, 90), Is.LessThanOrEqualTo(0f));
            Assert.That(route.SeaNeededAt(0, Ship.HalfBeam, 90), Is.GreaterThan(0f), "not right alongside");

            Assert.That(Plan(Beach(0f, 0.15f), Wind(90), 0f, out refusal), Is.Null, "too shallow as far as the lines reach");
            Assert.That(refusal, Is.EqualTo(DockingRefusal.NoBerth));
        }

        [Test]
        public void NoBerthBeyondAnotherPier()
        {
            // A narrow pier 4 to 5 m off the quay: the water beyond it isn't this quay's.
            var h = Harbour();
            h.Survey.TownZ1 = 5f;
            h.Survey.TownH = 34;
            h.Survey.Town = new byte[h.Survey.TownW * h.Survey.TownH];
            for (int r = 0; r < h.Survey.TownH; r++)
                for (int c = 0; c < h.Survey.TownW; c++)
                    if (r < 2 || r >= 10) h.Survey.Town[r * h.Survey.TownW + c] = 1;
            Assert.That(Plan(h, Wind(90), 0f, out var refusal), Is.Null);
            Assert.That(refusal, Is.EqualTo(DockingRefusal.NoBerth));
        }

        [Test]
        public void EveryTroubleHasItsLines()
        {
            var dir = new System.IO.DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "Lines", "barks.txt"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "Lines/barks.txt");
            var lines = LineLibrary.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(dir.FullName, "Lines", "barks.txt")), "barks.txt");
            var troubles = Enum.GetValues(typeof(DockingTrouble)).Cast<DockingTrouble>().ToList();
            foreach (var trouble in troubles)
            {
                var section = lines.Section(DockingDiagnosis.LineKey(trouble));
                Assert.That(section, Is.Not.Null, trouble.ToString());
                Assert.That(section.Lines.Any(l => l.Conditions.Count == 0), Is.True, trouble + ": one anyone can say");
            }
            Assert.That(troubles.Select(DockingDiagnosis.LineKey), Is.Unique);
            Assert.That(troubles.Select(DockingDiagnosis.Notice), Is.Unique);
        }

        [Test]
        public void TheHelmBringsHerToTheLinesAtAGentleSpeed()
        {
            foreach (int from in new[] { 0, 90, 180, 270 })
            {
                var route = Plan(Plain, Wind(from), 0f, out _);
                var helm = Sail(route, out float yaw);
                string at = "wind " + from + ": " + string.Join("; ", helm.Log);
                Assert.That(helm.Ordered, Is.True, at);
                Assert.That(helm.SpeedAtLines, Is.InRange(0.5f, 1.5f), at);
                Assert.That(Math.Abs(DockingHelm.Delta(yaw, route.Berth.ArriveHeading)), Is.LessThan(15f), at);
            }
        }

        [Test]
        public void GivesUpWhenSheLiesDead()
        {
            var route = Plan(Plain, Wind(90), 0f, out _);
            var helm = new DockingHelm(route);
            var p = route.Points[0];
            for (float t = 0; t < 60 && helm.Failure == DockingFailure.None; t += 0.5f)
                helm.Step(t, p.X, p.Z, p.Heading, 0f);
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.StoppedShort));
        }

        [Test]
        public void ThePictureShowsWhatBlocksHer()
        {
            var h = Harbour();
            h.Vessels.Add(new MooredVessel { X = 100, Z = 60, Heading = 90, HalfLength = 12, HalfWidth = 3 });
            // A shoal she can't cross, well under water.
            for (int j = 140; j <= 144; j++)
                for (int i = 60; i <= 70; i++)
                    h.Survey.Heights[j * 241 + i] = -1f;
            var harbour = new DockingHarbour(h, Ship);
            foreach (int most in new[] { 1024, 100 })
            {
                var picture = harbour.Picture(most);
                Assert.That(Math.Max(picture.Width, picture.Height), Is.LessThanOrEqualTo(most));
                Assert.That(picture.At(0, 200), Is.EqualTo(HarbourGround.Open));
                Assert.That(picture.At(0, -100), Is.EqualTo(HarbourGround.Land));
                Assert.That(picture.At(0, -3), Is.EqualTo(HarbourGround.Land), "the quay");
                Assert.That(picture.At(108, 60), Is.EqualTo(HarbourGround.Vessel), "lying east and west");
                Assert.That(picture.At(100, 90), Is.EqualTo(HarbourGround.Open));
                Assert.That(picture.At(-275, 110), Is.EqualTo(HarbourGround.Shallow));
                Assert.That(picture.At(9000, 0), Is.EqualTo(HarbourGround.Open), "outside");
            }
        }

        [Test]
        public void TheRouteStartsWithTheTurnSheHasToMake()
        {
            // She heads away from the island: a route that began the other way would be one she isn't on.
            var harbour = new DockingHarbour(Plain, Ship);
            foreach (float heading in new[] { -60f, 60f, 100f })
            {
                var route = DockingPlanner.Plan(harbour, Ship, Wind(0, wear: true), 0, 500, 0, 0, out _, out _, heading);
                Assert.That(route, Is.Not.Null, "heading " + heading);
                var p = route.Points[0];
                Assert.That(Math.Sqrt(p.X * p.X + (p.Z - 500) * (p.Z - 500)), Is.LessThan(26), "heading " + heading);
                Assert.That(Math.Abs(DockingHelm.Delta(heading, p.Heading)), Is.LessThanOrEqualTo(20f), "heading " + heading);
                for (int i = 1; i < route.Points.Count; i++)
                    Assert.That(Math.Abs(DockingHelm.Delta(route.Points[i - 1].Heading, route.Points[i].Heading)), Is.LessThan(21f), "no turn on the spot, point " + i);
            }
        }

        [Test]
        public void ComingAboutForTheRouteIsNotBeingOffIt()
        {
            // A straight route west; she is on its first point heading east, as at Gold Rock on 2026-12-13.
            var route = new DockingRoute { Ship = Ship, Wind = Wind(0), Berth = new DockingBerth { ArriveX = -2000, ArriveZ = 0, ArriveHeading = 270 } };
            for (int i = 0; i <= 40; i++) route.Points.Add(new RoutePoint { X = -50f * i, Z = 0, Heading = 270 });
            var helm = new DockingHelm(route);
            float x = 0, z = 0, yaw = 80f;
            for (float t = 0; t < 200 && helm.Failure == DockingFailure.None; t += 0.1f)
            {
                helm.Step(t, x, z, yaw, 4f);
                if (t < 1f) Assert.That(helm.Joined, Is.False, "crossing the route isn't joining it");
                yaw += Math.Max(-0.2f, Math.Min(0.2f, DockingHelm.Delta(yaw, helm.Order)));
                x += 0.4f * (float)Math.Sin(yaw * Math.PI / 180);
                z += 0.4f * (float)Math.Cos(yaw * Math.PI / 180);
            }
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.None));
            Assert.That(helm.Joined, Is.True);
            Assert.That(helm.OffRoute, Is.LessThan(15f));
        }

        [Test]
        public void CloseHauledSheKeepsRoomToLeeward()
        {
            // A rock to leeward of the straight way in, with a north wind and the berth far to the east: she could shave past.
            var h = Harbour();
            foreach (var (i0, i1, j0, j1) in new[] { (50, 70, 100, 135) })
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        h.Survey.Heights[j * 241 + i] = 4f;
            var harbour = new DockingHarbour(h, Ship);
            var wind = Wind(0, 4, wear: true);
            var route = DockingPlanner.Plan(harbour, Ship, wind, -1100, -300, 0, 0, out var refusal, out _, 60);
            Assert.That(route, Is.Not.Null, refusal.ToString());
            // Every close leg, sailed five degrees low from its start, still clears everything; a short one is made good after it.
            float startX = route.Points[0].X, startZ = route.Points[0].Z;
            for (int i = 1; i < route.Points.Count; i++)
            {
                var p = route.Points[i];
                var q = route.Points[i - 1];
                float run = (float)Math.Sqrt((p.X - startX) * (p.X - startX) + (p.Z - startZ) * (p.Z - startZ));
                if (Math.Abs(DockingHelm.Delta(p.Heading, q.Heading)) > 1f) { startX = p.X; startZ = p.Z; continue; }
                float off = DockingHelm.Delta(wind.From, p.Heading);
                if (Math.Abs(off) > wind.Limit + 13f || run < 100f) continue;
                double course = p.Heading * Math.PI / 180, low = Math.Sign(off) * Math.Min(run * 0.08f, 100f);
                Assert.That(harbour.HullClearance(p.X + (float)(low * Math.Cos(course)), p.Z - (float)(low * Math.Sin(course)), (float)course),
                    Is.GreaterThan(0f), "point " + i + " at " + p.X + ", " + p.Z);
            }
        }

        [Test]
        public void SeesThatSheStandsIntoDangerOffTheRoute()
        {
            var route = Plan(Plain, Wind(90), 0f, out _);
            var helm = new DockingHelm(route);
            var p = route.Points[0];
            helm.Step(0, p.X, p.Z, p.Heading, 3f);
            Assert.That(helm.Joined, Is.True);
            Assert.That(helm.StandsIntoDanger(p.X, p.Z, p.Heading), Is.False, "on the route");
            helm.Step(1, 400, 60, p.Heading, 3f);
            Assert.That(helm.StandsIntoDanger(0, 100, 180), Is.True, "off it, heading for the quay");
            Assert.That(helm.StandsIntoDanger(0, 300, 0), Is.False, "off it, heading out to sea");
        }

        // A straight route east with the wind just on its limit and a rock 20 m south of it, as at Gold Rock on 2026-12-13.
        private static DockingHelm PastARock(out DockingHarbour harbour)
        {
            var h = Harbour();
            for (int j = 142; j <= 146; j++)
                for (int i = 100; i <= 140; i++)
                    h.Survey.Heights[j * 241 + i] = 4f;
            harbour = new DockingHarbour(h, Ship);
            float z = h.Survey.Z0 + 146 * h.Survey.Cell + 25f, x0 = h.Survey.X0;
            var route = new DockingRoute { Ship = Ship, Wind = Wind(0), Harbour = harbour, Berth = new DockingBerth { ArriveX = x0 + 2000, ArriveZ = z, ArriveHeading = 90 } };
            for (int i = 0; i <= 40; i++) route.Points.Add(new RoutePoint { X = x0 + 50f * i, Z = z, Heading = 90 });
            return new DockingHelm(route);
        }

        [Test]
        public void ARouteSheNeverGotOntoIsWatchedToo()
        {
            var helm = PastARock(out var harbour);
            float x = harbour.Survey.X0 + 100 * harbour.Survey.Cell - 200f, z = harbour.Survey.Z0 + 146 * harbour.Survey.Cell + 4f;
            for (float t = 0; t < 1f; t += 0.1f) helm.Step(t, x, z, 90, 3f);
            Assert.That(helm.Joined, Is.False);
            Assert.That(helm.StandsIntoDanger(x, z, 70), Is.True, "she heads clear of it, but keeps as far to leeward");
            Assert.That(helm.HeadsForDanger(x, z, 70), Is.False);
            z += 21f;
            helm.Step(1f, x, z, 90, 3f);
            Assert.That(helm.StandsIntoDanger(x, z, 90), Is.False, "on the route");
        }

        [Test]
        public void AtRestOffTheRouteSheIsGivenTimeToGetOntoIt()
        {
            // The rock is 100 m on; helped along, she is brought onto the route long before she is there.
            var helm = PastARock(out var harbour);
            float x = harbour.Survey.X0 + 100 * harbour.Survey.Cell - 120f, z = harbour.Survey.Z0 + 146 * harbour.Survey.Cell + 4f;
            for (float t = 0; t < 3f; t += 0.1f) helm.Step(t, x, z, 90, 0f);
            Assert.That(helm.StandsIntoDanger(x, z, 90), Is.True, "as a ship under way is judged");
            Assert.That(helm.StandsIntoDanger(x, z, 90, 0f), Is.False, "she makes no way yet");
            Assert.That(helm.StandsIntoDanger(x, z, 90, 3f), Is.True, "fast, and no nearer the route");
            for (float t = 3f; t < 7.5f; t += 0.1f) helm.Step(t, x, z + (t - 3f), 90, 3f);
            Assert.That(helm.OffRoute, Is.GreaterThanOrEqualTo(15f));
            Assert.That(helm.StandsIntoDanger(x, z + 4.4f, 90, 3f), Is.False, "fast, and coming onto it");
        }

        [TestCase(0f), TestCase(float.PositiveInfinity), TestCase(float.NaN)]
        public void AShipHeldFromTurningIsNotReckonedWith(float inertia)
        {
            Assert.That(new ShipModel { Mass = 11000f, YawInertia = inertia }.Sound, Is.False);
            Assert.That(new ShipModel { Mass = 11000f, YawInertia = 590000f }.Sound, Is.True);
        }

        [Test]
        public void WhereSheFloatsAlreadyIsNoDanger()
        {
            // Lying over the far edge of the rock (by the low-water reading), well off her route: going on as she lies or out is
            // no danger, only standing further onto it.
            var helm = PastARock(out var harbour);
            float x = harbour.Survey.X0 + 120 * harbour.Survey.Cell, z = harbour.Survey.Z0 + 142 * harbour.Survey.Cell - 15f;
            while (harbour.HullClearance(x, z, 0f) >= 0f && z < harbour.Survey.Z0 + 146 * harbour.Survey.Cell) z += 0.25f;
            float here = harbour.HullClearance(x, z, 0f);
            Assert.That(here, Is.LessThan(0f).And.GreaterThan(-harbour.HalfBeam + 0.6f), "she lies over its edge");
            for (float t = 0; t < 1f; t += 0.1f) helm.Step(t, x, z, 180, 3f);
            Assert.That(helm.OffRoute, Is.GreaterThanOrEqualTo(15f), "off her route");
            Assert.That(helm.HeadsForDanger(x, z, 180), Is.False, "heading out");
            Assert.That(helm.HeadsForDanger(x, z, 0), Is.True, "heading onto it");
        }

        [Test]
        public void KnowsWhenSheIsAground()
        {
            var helm = PastARock(out var harbour);
            float x = harbour.Survey.X0 + 120 * harbour.Survey.Cell, z = harbour.Survey.Z0 + 146 * harbour.Survey.Cell;
            for (float t = 0; t < 15 && helm.Failure == DockingFailure.None; t += 0.1f) helm.Step(t, x, z, 90, 0.2f);
            Assert.That(helm.Failure, Is.EqualTo(DockingFailure.Aground));
        }

        [Test]
        public void KeepsOffHerClosestCourseWhereItCostsLittle()
        {
            // Straight in would be 3 degrees inside the 6 she keeps off her limit; keeping off costs her next to nothing.
            var harbour = new DockingHarbour(Plain, Ship);
            var wind = Wind(0, 4, wear: true);
            var route = DockingPlanner.Plan(harbour, Ship, wind, -1100, -250, 0, 0, out _, out _, 60);
            Assert.That(route, Is.Not.Null);
            foreach (var p in route.Points)
            {
                float dx = p.X - route.Berth.ArriveX, dz = p.Z - route.Berth.ArriveZ;
                if (dx * dx + dz * dz < 190 * 190 || p.X < -900) continue; // the last stretch; still turning from the heading she was on
                Assert.That(Math.Abs(DockingHelm.Delta(p.Heading, 0)), Is.GreaterThanOrEqualTo(wind.Limit + 5.9f), p.X + ", " + p.Z);
            }
        }

        [Test]
        public void KeepingOffIsNotWorthGoingRoundFor()
        {
            // A little further to leeward, keeping off would take her round in circles out at sea: she goes straight in, inside her limit.
            var harbour = new DockingHarbour(Plain, Ship);
            var wind = Wind(0, 4, wear: true);
            var route = DockingPlanner.Plan(harbour, Ship, wind, -1100, -300, 0, 0, out _, out _, 60);
            Assert.That(route, Is.Not.Null);
            Assert.That(route.Length, Is.LessThan(1.2f * (float)Math.Sqrt(1100 * 1100 + 300 * 300)));
            foreach (var p in route.Points)
            {
                if (p.X < -900) continue; // still turning from the heading she was on
                Assert.That(Math.Abs(DockingHelm.Delta(p.Heading, 0)), Is.GreaterThanOrEqualTo(wind.Limit - 0.1f), p.X + ", " + p.Z);
            }
        }
        // ---- the shipyard

        /// <summary>Gold Rock as charted in the developer's game (the goldrock_shipyard_approach fixture), for the medium dhow there.</summary>
        private static HarbourInput GoldRock(float sea)
        {
            string save = MonoSaveReader.Read<object>(System.IO.Path.Combine(ModSaveTests.RepoRoot(), "Harness", "Fixtures", "goldrock_shipyard_approach",
                "save", "mod", "com.zorkinian.virtualcrew.save")).ToString();
            string chart = System.Text.RegularExpressions.Regex.Match(save, "\"scene:1\":\"(U1ZDU[^\"]+)\"").Groups[1].Value;
            var h = new HarbourInput { Survey = IslandSurveyCodec.FromBase64(chart), SeaLevel = sea, HighWater = 0.5f };
            float[] bollards =
            {
                746.3f, -237.7f, 762.5f, -240.7f, 728.8f, -249.9f, 805.6f, -221.6f, 831.6f, -199.3f, 748.9f, -244.7f, 786.6f, -231.5f, 819.1f, -181.5f, 816.5f, -209.8f,
                809.5f, -200.1f, 824.6f, -189.5f, 796.0f, -226.5f, 727.2f, -243.3f, 706.9f, -255.6f, 821.5f, -217.3f, 705.0f, -248.9f, 804.2f, -191.9f, 777.5f, -236.3f,
            };
            for (int i = 0; i < bollards.Length; i += 2) h.Bollards.Add(new[] { bollards[i], bollards[i + 1] });
            return h;
        }

        private static readonly DockingShip MediumDhow = new DockingShip
        {
            HalfBeam = 2.65f, Bow = 12.95f, Stern = 14.28f, Draft = 2.8f, TurnRadius = 133f, TackRadius = 70f, TackSpeed = 1f, CanTack = false,
            CloseHauled = 45f, Drag = 0.0089f, TurnDrag = 0.0158f, WindDrag = 0.002f, BoxAhead = 9.6f, BoxAstern = 11f, BoxHalfWidth = 2.52f,
        };
        // The trigger of the yard there, as the game has it: the slip between its two piers.
        private static readonly DockingArea GoldRockYard = new DockingArea { X = 817.1f, Z = -194.7f, Heading = 235.5f, HalfLength = 9.2f, HalfWidth = 17.5f };
        private const float KeeperX = 782.8f, KeeperZ = -162.7f;

        [Test]
        public void ForTheShipyardSheGoesIntoTheYardEvenAtLowWater()
        {
            var harbour = new DockingHarbour(GoldRock(-1.5f), MediumDhow);
            var wind = new DockingWind { From = 61.7f, Speed = 7.1f, Limit = 48.7f };
            var route = DockingPlanner.Plan(harbour, MediumDhow, wind, 1920.8f, -171.9f, KeeperX, KeeperZ, out var refusal, out string note, 259f, GoldRockYard);
            Assert.That(route, Is.Not.Null, refusal + ": " + note);
            Assert.That(route.Berth.InArea, Is.True, note);
            Assert.That(GoldRockYard.Holds(MediumDhow, route.Berth.LieX, route.Berth.LieZ, route.Berth.LieHeading), Is.True);
            Assert.That(route.LeastClearance, Is.GreaterThanOrEqualTo(2.4f));
            // She can carry her way past the spot: the slip is closed at its end.
            float heading = route.Berth.ArriveHeading * (float)(Math.PI / 180);
            for (float ahead = 0; ahead <= 10; ahead++)
                Assert.That(harbour.HullClearance(route.Berth.ArriveX + (float)Math.Sin(heading) * ahead, route.Berth.ArriveZ + (float)Math.Cos(heading) * ahead, heading),
                    Is.GreaterThan(0f), ahead + " m on");
            var helm = Sail(route, out _);
            Assert.That(helm.Ordered, Is.True, helm.Failure.ToString());
        }

        [Test]
        public void WithNoWayIntoTheYardTheNearestQuayHasToDo()
        {
            // Dead to windward: she can't sail up the slip, nor coast that far.
            var harbour = new DockingHarbour(GoldRock(-1.5f), MediumDhow);
            var wind = new DockingWind { From = 0f, Speed = 7.1f, Limit = 48.7f };
            var route = DockingPlanner.Plan(harbour, MediumDhow, wind, 1920.8f, -171.9f, KeeperX, KeeperZ, out _, out string note, 259f, GoldRockYard);
            Assert.That(route, Is.Not.Null, note);
            Assert.That(route.Berth.InArea, Is.False);
            Assert.That(note, Does.Contain("none in the area"));
            Assert.That(DockingPlanner.Plan(harbour, MediumDhow, wind, 1920.8f, -171.9f, KeeperX, KeeperZ, out _, out _, 259f, GoldRockYard, areaOnly: true), Is.Null);
        }

        [Test]
        public void AShipAcrossTheMouthOfTheYardKeepsHerOut()
        {
            // As in the developer's game: a large trading dhow lay across the slip's mouth, and the route went through her.
            var h = GoldRock(-1.5f);
            h.Vessels.Add(new MooredVessel { X = 824, Z = -231, Heading = 90, HalfLength = 15.1f, HalfWidth = 3.5f });
            var wind = new DockingWind { From = 62f, Speed = 5.8f, Limit = 48.7f };
            var harbour = new DockingHarbour(h, MediumDhow);
            var route = DockingPlanner.Plan(harbour, MediumDhow, wind, 939, -427, KeeperX, KeeperZ, out _, out string note, 328f, GoldRockYard);
            Assert.That(route, Is.Not.Null, note);
            Assert.That(route.Berth.InArea, Is.False);
            Assert.That(route.LeastClearance, Is.GreaterThanOrEqualTo(2.4f));
        }

        // ---- Fort Aestrin, as charted in the developer's game (2026-12-20)

        /// <summary>Fort Aestrin with the trading dhow that lay at its trader quay, at this sea and with 0.4 m to spare for waves at the docks.</summary>
        internal static HarbourInput FortAestrin(float sea)
        {
            string chart = System.IO.File.ReadAllText(System.IO.Path.Combine(ModSaveTests.RepoRoot(), "Tests", "Data", "fort_aestrin_chart.txt")).Trim();
            var h = new HarbourInput { Survey = IslandSurveyCodec.FromBase64(chart), SeaLevel = sea, HighWater = 0.35f, TroughAtDocks = 0.4f };
            float[] bollards =
            {
                -30.7f, 87.9f, -38.3f, 72.0f, -46.1f, 55.9f, 15.8f, 98.2f, 30.3f, 91.3f, -60.0f, 55.4f, -156.2f, 55.4f, -124.0f, 55.4f, -171.3f, 55.4f,
                44.6f, 84.5f, -91.9f, 55.4f, -188.0f, 51.0f, -15.2f, 120.1f, -23.1f, 104.0f, -139.0f, 55.4f, -74.9f, 55.4f, 2.8f, 104.4f, -107.0f, 55.4f,
            };
            for (int i = 0; i < bollards.Length; i += 2) h.Bollards.Add(new[] { bollards[i], bollards[i + 1] });
            h.Vessels.Add(new MooredVessel { X = -83, Z = 75, Heading = 199, HalfLength = 16, HalfWidth = 4 });
            return h;
        }

        // The Captain's medium dhow as she was figured then: wind from 79 at 13.5 m/s, no closer than 75 degrees, no tacking.
        private static readonly DockingShip AestrinDhow = new DockingShip
        {
            HalfBeam = 2.7f, Bow = 13.0f, Stern = 14.3f, Draft = 2.67f, TurnRadius = 115f, TackRadius = 61f, TackSpeed = 1f, CanTack = false,
            CloseHauled = 75f, Drag = 0.0089f, TurnDrag = 0.0165f, WindDrag = 0.0019f, BoxAhead = 9.6f, BoxAstern = 11f, BoxHalfWidth = 2.52f,
        };
        private static readonly DockingWind AestrinWind = new DockingWind { From = 79f, Speed = 13.5f, Limit = 75f };

        [Test]
        public void RunningDownToFortAestrinSheGoesStraightIn()
        {
            // The Captain ran in by hand from here, 152 then 160 then round onto 125 into the quay: about 1.3 km. The planner found
            // the same last leg, but first stood 2.5 km north and back.
            var harbour = new DockingHarbour(FortAestrin(-1.09f), AestrinDhow);
            var route = DockingPlanner.Plan(harbour, AestrinDhow, AestrinWind, -621, 1178, -19, 78, out var refusal, out string note, 150f);
            Assert.That(route, Is.Not.Null, refusal + ": " + note);
            Assert.That(route.Points.Max(p => p.Z), Is.LessThan(1250f), "no standing off to the north");
            Assert.That(route.Length, Is.LessThan(1800f));
        }

        /// <summary>Two high tides a day between -1.45 and 0.35 m, as at Fort Aestrin.</summary>
        private static TideForecast AestrinTide(double hoursAfterHigh) => new TideForecast
        {
            LunarAngle = hoursAfterHigh * Math.PI / 6, LunarRate = Math.PI / 6, SolarRate = Math.PI / 6, Magnitude = 1.8f, Offset = 0.35f,
        };

        // Brigador, a laden brig, as she was measured there on 2026-12-23. The game's hour is 125 s.
        private static readonly DockingShip Brigador = new DockingShip { HalfBeam = 3.66f, Bow = 15.4f, Stern = 15.5f, Draft = 3.71f };

        private static TideChance? AestrinWait(DockingShip ship, double hoursAfterHigh, float seconds, System.Collections.Generic.List<float> tried = null)
        {
            var tide = AestrinTide(hoursAfterHigh);
            var input = FortAestrin(TideForecast.SeaUntil(tide, -1.45f, tide.At(0), seconds / 125));
            return TideWait.Find(input, ship, tide, -19, 78, 1.0 / 125, seconds, h =>
            {
                tried?.Add(h.SeaLevel);
                var planner = new DockingPlanner(h, ship, DockingWind.Under(ship, 0f, 8f, 3, false));
                planner.FindBerths(-19, 78);
                return planner.Berths.Count > 0 ? seconds : (float?)null;
            });
        }

        [Test]
        public void TooDeepForLowWaterSheWaitsForTheTide()
        {
            var tried = new System.Collections.Generic.List<float>();
            var wait = AestrinWait(Brigador, 6, 250f, tried);
            Assert.That(wait, Is.Not.Null);
            Assert.That(wait.Value.Sea, Is.InRange(-0.35f, 0.05f), "in the game she found none at -0.35, and 26 at 0.05");
            Assert.That(wait.Value.Hours, Is.InRange(2.5, 5.0));
            var tide = AestrinTide(6);
            for (double h = 0; h <= 2; h += 0.25)
                Assert.That(tide.At(wait.Value.Hours + h), Is.GreaterThanOrEqualTo(wait.Value.Sea), "all the way in");
            Assert.That(tried.Count, Is.LessThanOrEqualTo(5));

            // Planned again when it is time, she finds a berth.
            var then = AestrinTide(6 + wait.Value.Hours);
            var planner = new DockingPlanner(new DockingHarbour(FortAestrin(TideForecast.SeaUntil(then, -1.45f, then.At(0), 2)), Brigador), Brigador,
                DockingWind.Under(Brigador, 0f, 8f, 3, false));
            planner.FindBerths(-19, 78);
            Assert.That(planner.Berths, Is.Not.Empty);
        }

        [Test]
        public void ATideTooShortForHerIsLeftForTheNext()
        {
            // Two hours past high water it still stands high enough, but not until she is in.
            var wait = AestrinWait(Brigador, 2, 250f);
            Assert.That(wait, Is.Not.Null);
            Assert.That(wait.Value.Hours, Is.GreaterThan(5));
            Assert.That(AestrinWait(Brigador, 6, 1500f), Is.Null, "twelve hours in: no tide lasts so long");
        }

        [Test]
        public void TooDeepForAnyTideSheDoesNotWait()
        {
            var deep = new DockingShip { HalfBeam = 3.66f, Bow = 15.4f, Stern = 15.5f, Draft = 6f };
            Assert.That(AestrinWait(deep, 6, 250f), Is.Null);
        }

        // ---- Firefly Grotto, as charted in the developer's game (2026-12-22), the roof of its cavern taken off

        private static DockingShip GrottoShip(float closeHauled) => new DockingShip
        {
            HalfBeam = 4.005f, Bow = 11.86f, Stern = 14.28f, Draft = 2.616f, TurnRadius = 92.2f, TackRadius = 62.5f, TackSpeed = 1.985f, CanTack = true,
            CloseHauled = closeHauled, Drag = 0.0091f, TurnDrag = 0.01736f, WindDrag = 0.00207f,
            Speeds = new[]
            {
                new float[13],
                new[] { 0f, 2.110f, 2.484f, 2.551f, 2.633f, 2.639f, 2.686f, 2.827f, 2.942f, 2.830f, 2.496f, 2.366f, 2.285f },
                new[] { 0f, 2.387f, 2.711f, 2.782f, 2.826f, 2.843f, 3.002f, 3.192f, 3.330f, 2.935f, 2.783f, 2.688f, 2.614f },
                new[] { 0f, 2.927f, 3.177f, 3.309f, 3.341f, 3.434f, 3.728f, 4.014f, 3.959f, 3.642f, 3.488f, 3.436f, 3.375f },
                new[] { 0f, 3.448f, 3.657f, 3.784f, 3.858f, 4.092f, 4.506f, 4.829f, 4.398f, 4.323f, 4.227f, 4.160f, 4.106f },
                new[] { 0f, 3.860f, 4.064f, 4.164f, 4.253f, 4.619f, 5.106f, 5.377f, 4.927f, 4.843f, 4.794f, 4.723f, 4.673f },
            },
        };

        private static DockingRoute ToTheGrotto(DockingShip ship, DockingWind wind)
        {
            string chart = System.IO.File.ReadAllText(System.IO.Path.Combine(ModSaveTests.RepoRoot(), "Tests", "Data", "firefly_grotto_chart.txt")).Trim();
            var h = new HarbourInput { Survey = IslandSurveyCodec.FromBase64(chart), SeaLevel = -1.45f, HighWater = 0.35f, TroughAtDocks = 0.7f };
            float[] bollards =
            {
                -87.3f, -1038.4f, -61.0f, -1064.2f, -70.0f, -1055.1f, -114.6f, -1020.5f, -103.4f, -1025.0f, -96.0f, -1030.1f, -125.8f, -1015.9f,
                -136.7f, -1011.4f, -78.7f, -1046.8f,
            };
            for (int i = 0; i < bollards.Length; i += 2) h.Bollards.Add(new[] { bollards[i], bollards[i + 1] });
            var route = DockingPlanner.Plan(new DockingHarbour(h, ship), ship, wind, 216.5f, -2126.3f, -138.3f, -1032.4f, out var refusal, out string note, 343f);
            Assert.That(route, Is.Not.Null, refusal + ": " + note);
            TestContext.Progress.WriteLine("Grotto, no closer than " + wind.Limit.ToString("0") + ": " + route.Length.ToString("0") + " m, " + route.Tacks + " tacks, clear "
                + route.LeastClearance.ToString("0.0") + " m");
            return route;
        }

        [Test]
        public void TheCaptainsPointsGoBeforeWhatHerFiguresSay()
        {
            // Her figures said 75 degrees, the Captain's policies 3 points: she was sent 24.6 km to a berth 1.2 km off.
            var ship = GrottoShip(75f);
            var wind = DockingWind.Under(ship, 55.9f, 12.55f, 3, false);
            Assert.That(wind.Limit, Is.EqualTo(43.3f).Within(1f));
            Assert.That(ToTheGrotto(ship, wind).Length, Is.LessThan(5000f));
        }

        [Test]
        public void TheCaptainsPointsHoldWhereHerFiguresGiveNoWay()
        {
            var ship = GrottoShip(75f);
            foreach (var row in ship.Speeds) row[1] = row[2] = row[3] = row[4] = 0f;
            Assert.That(ship.PlanningSpeed(45f, 43f, 12f, false), Is.Zero);
            Assert.That(ship.PlanningSpeed(45f, 43f, 12f, true), Is.GreaterThan(1f));
            Assert.That(ship.PlanningSpeed(40f, 43f, 12f, true), Is.Zero, "closer than the Captain says");
        }

        [Test]
        public void TheBestOfTheHeadingStepsIsTakenNotTheFirst()
        {
            // No closer than 75 degrees, the steps from north beat at 79 and 86: 20 km. From her limit itself it is under 8.
            var route = ToTheGrotto(GrottoShip(75f), new DockingWind { From = 55.88f, Speed = 12.55f, Limit = 75f, MayTack = true });
            Assert.That(route.Length, Is.LessThan(8000f));
        }

        [Test]
        public void TheYardOnlyCountsAShipThatReachesWellIntoIt()
        {
            var yard = new DockingArea { X = 0, Z = 0, Heading = 0, HalfLength = 20, HalfWidth = 9 };
            var ship = new DockingShip { BoxAhead = 10, BoxAstern = 10, BoxHalfWidth = 2.5f };
            Assert.That(yard.Holds(ship, 0, 0, 45), Is.True);
            Assert.That(yard.Holds(ship, 0, 26, 0), Is.True, "half in");
            Assert.That(yard.Holds(ship, 0, 28, 0), Is.False, "barely touching");
            Assert.That(yard.Holds(ship, 0, 21, 90), Is.False, "across the mouth, outside");
            Assert.That(yard.Holds(ship, 12, 0, 0), Is.False, "alongside, outside");
            Assert.That(yard.Holds(ship, 15, 0, 90), Is.True, "poking in from the side");
        }

        // A plain ship: turns towards the order, gains the speed of its point of sailing, and coasts as the rules assume.
        private static DockingHelm Sail(DockingRoute route, out float yaw)
        {
            var helm = new DockingHelm(route);
            var ship = route.Ship;
            var p = route.Points[0];
            float x = p.X, z = p.Z, v = 3f, struck = -1f;
            const float dt = 0.1f;
            yaw = p.Heading;
            for (float t = 0; t < 3000; t += dt)
            {
                helm.Step(t, x, z, yaw, v);
                if (helm.StrikeNow) struck = t;
                if (helm.LinesNow) helm.LinesOrdered(yaw, v);
                if (helm.Ordered || helm.Failure != DockingFailure.None) break;
                float turn = Math.Max(-1f, Math.Min(1f, DockingHelm.Delta(yaw, helm.Order) / 10f)) * v / 38f * 57.3f * dt;
                float off = DockingHelm.Delta(yaw, route.Wind.From), metres = v * dt;
                yaw += turn;
                if (struck < 0 || t - struck < 5f)
                    v += (ship.SteadySpeed(off, route.Wind.Speed) - v) * 0.04f * dt;
                else
                    v *= (float)Math.Exp(-(ship.Drag * metres + ship.TurnDrag * Math.Abs(turn)
                        + ship.WindDrag * route.Wind.Speed * route.Wind.Speed / 64 * Math.Cos(off * Math.PI / 180) / (v * v) * metres));
                x += (float)Math.Sin(yaw * Math.PI / 180) * v * dt;
                z += (float)Math.Cos(yaw * Math.PI / 180) * v * dt;
            }
            return helm;
        }
    }
}
