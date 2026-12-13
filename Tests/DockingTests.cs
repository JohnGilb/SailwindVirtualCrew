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

        private static IslandSurvey Island(float seabed = -10f)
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

        private static DockingWind Wind(float from, int points = 3, int response = 0, bool wear = false, float speed = 8f) =>
            DockingWind.Under(new DockingShip(), from, speed, points, response, wear);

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
                    var wind = Wind(from, 3, points);
                    var route = Plan(Plain, wind, 0f, out _);
                    if (route == null || route.Tacks > 0) continue;
                    foreach (var p in route.Points)
                    {
                        float dx = p.X - route.Berth.ArriveX, dz = p.Z - route.Berth.ArriveZ;
                        if (dx * dx + dz * dz < 160 * 160) continue; // coasting in, sails struck
                        Assert.That(Math.Abs(DockingHelm.Delta(p.Heading, from)), Is.GreaterThanOrEqualTo(wind.Limit - 0.1f), points + " points, wind " + from);
                    }
                }
        }

        [Test]
        public void TheStricterPolicyCountsAndIsTakenAsTrueWind()
        {
            Assert.That(Wind(0, 3).Limit, Is.EqualTo(50f).Within(1f), "the default policy is about what she can sail anyway");
            Assert.That(Wind(0, 1).Limit, Is.EqualTo(50f), "no policy makes her sail closer than she can");
            float destination = Wind(0, 5, 0).Limit, response = Wind(0, 3, 5).Limit;
            Assert.That(response, Is.EqualTo(destination));
            Assert.That(destination, Is.GreaterThan(5 * 11.25f), "the true wind lies further aft than the apparent");
            Assert.That(Wind(0, 5, 0).MayTack, Is.True);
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
