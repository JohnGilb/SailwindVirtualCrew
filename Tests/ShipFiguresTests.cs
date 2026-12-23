using System;
using NUnit.Framework;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The figures worked out from a vessel's own numbers, against what the large dhow did in the game (docs/AutoDocking.md).</summary>
    [TestFixture]
    public class ShipFiguresTests
    {
        // The large dhow's numbers as read in the game, with sails that push about as hers did.
        internal static ShipModel LargeDhow()
        {
            var m = new ShipModel
            {
                Mass = 15723.5f, YawInertia = 539985f, HullDrag = 0.0025f, SideDrag = 3f, YawDrag = 3.2f, SideDragAhead = 0.586f,
                WindFront = 1.45f, WindSide = 6f, WindAhead = -11.4f, RudderPower = 750f, RudderDrag = 0.0125f, MostRudder = 60f,
            };
            for (int i = 0; i < SailPush.Count; i++)
            {
                float angle = i * SailPush.Step, off = Math.Min(angle, 360f - angle), leeward = angle < 180f ? -1f : 1f;
                if (off < 20f) continue;
                m.Sails.Forward[i] = off < 100f ? 240f + 2f * Math.Min(off, 60f) : 260f;
                m.Sails.Side[i] = leeward * (off < 100f ? 550f : 300f);
                m.Sails.Turn[i] = leeward * 1000f;
            }
            return m;
        }

        // The large dhow with her sails' push 6 m (sideways) and 8 m (ahead) over her centre of mass, stiff enough to heel
        // about 15 degrees with the wind abeam at 10 m/s.
        private static ShipModel Heeling()
        {
            var m = LargeDhow();
            for (int i = 0; i < SailPush.Count; i++)
            {
                m.Sails.Heel[i] = m.Sails.Side[i] * 6f;
                m.Sails.Lean[i] = m.Sails.Forward[i] * 8f;
            }
            m.HeelStiffness = 550f * 10f * 6f / (float)Math.Sin(15 * Math.PI / 180);
            return m;
        }

        [Test]
        public void HeeledSheTurnsUpIntoTheWind()
        {
            var m = Heeling();
            // Wind from starboard: she heels to port, and the drive out to port turns her bow to starboard, into the wind.
            float heel = m.Heeled(m.Sails, 90f, 10f, out float moment);
            Assert.That(heel, Is.EqualTo(-15f).Within(0.5f));
            Assert.That(moment, Is.EqualTo(m.Sails.Lean[18] * 10f * (float)Math.Sin(15 * Math.PI / 180)).Within(1f));
            m.HeelStiffness = 0f;
            Assert.That(m.Heeled(m.Sails, 90f, 10f, out moment), Is.EqualTo(0f));
            Assert.That(moment, Is.EqualTo(0f));
        }

        [Test]
        public void HeelSlowsABearAway()
        {
            // Wind on her starboard beam, bearing away to port from little way: heeled, she comes round more slowly.
            float Turned(ShipModel m)
            {
                var s = new ShipModel.State { Ahead = 1.5f };
                for (float t = 0; t < 8f; t += 0.1f)
                {
                    m.Pilot(ref s, 300f, 0.1f);
                    m.Step(ref s, 0.1f, 90f, 10f, m.Sails);
                }
                return DockingHelm.Delta(s.Heading, 0f);
            }
            var upright = LargeDhow();
            var heeled = Heeling();
            Assert.That(Turned(upright), Is.GreaterThan(10f));
            Assert.That(Turned(heeled), Is.LessThan(Turned(upright) * 0.95f), "upright " + Turned(upright) + ", heeled " + Turned(heeled));
        }

        [Test]
        public void SailsAsSheetedUntilTheCrewTrims()
        {
            var m = LargeDhow();
            Assert.That(m.SailsAt(0f), Is.SameAs(m.Sails), "nothing read as sheeted");
            m.AsSheeted = new SailPush();
            for (int i = 0; i < SailPush.Count; i++) m.AsSheeted.Forward[i] = 100f;
            Assert.That(m.SailsAt(0f), Is.SameAs(m.AsSheeted));
            Assert.That(m.SailsAt(m.TrimLag - 0.1f), Is.SameAs(m.AsSheeted));
            float mid = m.SailsAt(m.TrimLag + m.TrimOver / 2f).Forward[18];
            Assert.That(mid, Is.GreaterThan(100f).And.LessThan(m.Sails.Forward[18]));
            Assert.That(m.SailsAt(m.TrimLag + m.TrimOver), Is.SameAs(m.Sails));
        }

        [Test]
        public void CoastsAsTheLargeDhowDid()
        {
            var m = LargeDhow();
            var s = new ShipModel.State { Ahead = 4f };
            for (float t = 0; t < 52.4f; t += 0.05f) m.Step(ref s, 0.05f, 0f, 8f, m.Furled, true);
            Assert.That(s.Run, Is.EqualTo(116f).Within(6f));
            Assert.That(s.Ahead, Is.EqualTo(1.4f).Within(0.15f));
        }

        [Test]
        public void FiguresComeOutNearTheMeasuredOnes()
        {
            var measured = new DockingShip();
            var ship = new DockingShip();
            ShipFigures.Work(LargeDhow(), 8f, ship);
            Assert.That(ship.TurnRadius, Is.EqualTo(measured.TurnRadius).Within(20f), ship.ToString());
            Assert.That(ship.TackRadius, Is.EqualTo(measured.TackRadius).Within(12f), ship.ToString());
            Assert.That(ship.Drag, Is.EqualTo(measured.Drag).Within(0.0025f), ship.ToString());
            Assert.That(ship.SteadySpeed(90f, 8f), Is.EqualTo(measured.SteadySpeed(90f, 8f)).Within(0.5f), ship.ToString());
            Assert.That(ship.CanTack, Is.True);
        }

        [Test]
        public void MorePushAbeamDoesNotMakeHerPointWorse()
        {
            var plain = new DockingShip();
            ShipFigures.Work(LargeDhow(), 12f, plain);
            var m = LargeDhow();
            for (int i = 0; i < SailPush.Count; i++)
            {
                float angle = i * SailPush.Step, off = Math.Min(angle, 360f - angle);
                if (off >= 60f && off <= 100f) m.Sails.Forward[i] *= 2f;
            }
            var ship = new DockingShip();
            ShipFigures.Work(m, 12f, ship);
            Assert.That(ship.SteadySpeed(90f, 12f), Is.GreaterThan(plain.SteadySpeed(90f, 12f) * 1.1f));
            Assert.That(ship.CloseHauled, Is.LessThanOrEqualTo(plain.CloseHauled), plain + " / " + ship);
            Assert.That(ship.CloseHauled, Is.LessThan(60f), ship.ToString());
        }

        [Test]
        public void AShipWhoseRudderIsTooWeakForATackWearsInstead()
        {
            var m = LargeDhow();
            m.RudderPower = 40f;
            var ship = new DockingShip();
            ShipFigures.Work(m, 8f, ship);
            Assert.That(ship.CanTack, Is.False, ship.ToString());
            Assert.That(DockingWind.Under(ship, 0f, 8f, 0, false).MayTack, Is.False);
            Assert.That(ship.TurnRadius, Is.GreaterThan(100f));
        }

        [Test]
        public void AShipWithNoSailSetMakesNoWay()
        {
            var m = LargeDhow();
            m.Sails = new SailPush();
            var ship = new DockingShip();
            ShipFigures.Work(m, 8f, ship);
            Assert.That(ship.SteadySpeed(90f, 8f), Is.LessThan(0.6f));
            Assert.That(ship.CanTack, Is.False);
        }

        [Test]
        public void SailsThatPushHarderThanTheFormulaAreCorrected()
        {
            var m = LargeDhow();
            var seen = new SailCorrection();
            float before = m.Sails.Forward[12];
            seen.Apply(m.Sails);
            Assert.That(m.Sails.Forward[12], Is.EqualTo(before), "nothing seen, nothing changed");
            for (int i = 0; i < 100; i++)
            {
                m.Sails.At(60f, 8f, out float f, out float s, out _);
                seen.See(m.Sails, 60f, 8f, 2f * f, 1.5f * s);
                m.Sails.At(-172f, 8f, out f, out s, out _);
                seen.See(m.Sails, -172f, 8f, 0.6f * f, 0.6f * s);
            }
            float side = m.Sails.Side[12], astern = m.Sails.Forward[35];
            seen.Apply(m.Sails);
            Assert.That(m.Sails.Forward[12], Is.EqualTo(2f * before).Within(0.02f * before));
            Assert.That(m.Sails.Forward[72 - 12], Is.EqualTo(2f * before).Within(0.02f * before), "both tacks alike");
            Assert.That(m.Sails.Side[12], Is.EqualTo(1.5f * side).Within(0.02f * Math.Abs(side)));
            Assert.That(m.Sails.Forward[35], Is.EqualTo(0.6f * astern).Within(0.02f * astern));
        }
    }
}
