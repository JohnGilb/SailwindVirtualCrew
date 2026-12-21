using System.Collections.Generic;
using NUnit.Framework;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Which sails Put to Sea makes for the way out (DepartureSails).</summary>
    [TestFixture]
    public class DepartureSailsTests
    {
        // A fore-and-aft sail: drives from 30° off the bow round to astern, nothing closer.
        private static SailPush ForeAndAft() => Push(a => a < 30f ? 0f : 10f);

        // A square sail: backed (drags) with the wind less than 70° off the bow, drives abaft that.
        private static SailPush Square() => Push(a => a < 70f ? -3f : 10f);

        private static SailPush Push(System.Func<float, float> byAngleOffBow)
        {
            var p = new SailPush();
            for (int i = 0; i < SailPush.Count; i++)
            {
                float a = i * SailPush.Step;
                p.Forward[i] = byAngleOffBow(a > 180f ? 360f - a : a);
            }
            return p;
        }

        private static ShipModel Ship(IList<SailPush> sails)
        {
            var m = new ShipModel { Mass = 20000f, YawInertia = 200000f, HullDrag = 0.01f, SideDrag = 1f, RudderPower = 10f, MostRudder = 35f };
            foreach (var s in sails) m.Sails.Add(s, 1f);
            return m;
        }

        // Due north from a standing start heading north, a straight run of 600 m.
        private static DepartureRoute Route(float windFrom, float heading = 0f)
        {
            var r = new DepartureRoute { Wind = new DockingWind { From = windFrom, Speed = 8f }, OpeningPoints = 1, OpeningSeconds = 20f };
            r.Opening.Add(new DepartureOrder { At = 0f, Heading = heading });
            double h = heading * System.Math.PI / 180;
            for (int k = 0; k <= 6; k++)
                r.Points.Add(new RoutePoint { X = (float)System.Math.Sin(h) * 100f * k, Z = (float)System.Math.Cos(h) * 100f * k, Heading = heading });
            return r;
        }

        [Test]
        public void SquareStaysFurledCloseHauled()
        {
            var sails = new List<SailPush> { ForeAndAft(), Square() };
            var c = DepartureSails.Choose(Ship(sails), sails, Route(windFrom: 50f));
            Assert.That(c.Keep[0], Is.True);
            Assert.That(c.Keep[1], Is.False, "backed on the way out");
            Assert.That(c.OnCourse[1], Is.LessThan(0f));
        }

        [Test]
        public void SquareSetOffTheWind()
        {
            var sails = new List<SailPush> { ForeAndAft(), Square() };
            var c = DepartureSails.Choose(Ship(sails), sails, Route(windFrom: 150f));
            Assert.That(c.Keep, Is.EqualTo(new[] { true, true }));
        }

        [Test]
        public void HelpsGettingGoingButNotBackedLater()
        {
            // Turned from a beam start (wind 90° off, the square draws) onto a beat (40° off, it is backed): it stays furled.
            var sails = new List<SailPush> { ForeAndAft(), Square() };
            var r = Route(windFrom: 40f);
            r.Opening[0] = new DepartureOrder { At = 0f, Heading = -50f };
            var c = DepartureSails.Choose(Ship(sails), sails, r);
            Assert.That(c.Opening[1], Is.GreaterThan(0f));
            Assert.That(c.Keep[1], Is.False);
        }

        [Test]
        public void SomethingAlwaysGoesUp()
        {
            var sails = new List<SailPush> { Square() };
            var c = DepartureSails.Choose(Ship(sails), sails, Route(windFrom: 20f));
            Assert.That(c.Keep[0], Is.True);
        }

        [Test]
        public void ApparentWindComesForwardWithWay()
        {
            DepartureSails.Apparent(90f, 8f, 0f, 0f, out float still, out float stillSpeed);
            DepartureSails.Apparent(90f, 8f, 0f, 4f, out float moving, out float movingSpeed);
            Assert.That(still, Is.EqualTo(90f).Within(0.01f));
            Assert.That(stillSpeed, Is.EqualTo(8f).Within(0.01f));
            Assert.That(moving, Is.LessThan(90f).And.GreaterThan(0f));
            Assert.That(movingSpeed, Is.GreaterThan(8f));
        }
    }
}
