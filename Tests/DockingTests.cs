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
                        if (dx * dx + dz * dz < 180 * 180) continue; // coasting in, sails struck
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
            var wind = DockingWind.Under(ship, 0, 8f, 3, 0, true);
            var harbour = new DockingHarbour(Plain, ship);
            Assert.That(DockingDiagnosis.Explain(harbour, ship, wind, 0, 800, 0, -20, DockingRefusal.NoRoute), Is.EqualTo(DockingTrouble.Wind));
            wind = DockingWind.Under(ship, 0, 8f, 8, 0, true);
            Assert.That(DockingDiagnosis.Explain(harbour, ship, wind, 0, 800, 0, -20, DockingRefusal.NoRoute), Is.EqualTo(DockingTrouble.Policies));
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
            var harbour = new DockingHarbour(Plain, Ship);
            var wind = Wind(0, 4, wear: true);
            var route = DockingPlanner.Plan(harbour, Ship, wind, -1100, -300, 0, 0, out _, out _, 60);
            Assert.That(route, Is.Not.Null);
            foreach (var p in route.Points)
            {
                float dx = p.X - route.Berth.ArriveX, dz = p.Z - route.Berth.ArriveZ;
                if (dx * dx + dz * dz < 190 * 190 || p.X < -900) continue; // the last stretch; still turning from the heading she was on
                Assert.That(Math.Abs(DockingHelm.Delta(p.Heading, 0)), Is.GreaterThanOrEqualTo(wind.Limit + 5.9f), p.X + ", " + p.Z);
            }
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
