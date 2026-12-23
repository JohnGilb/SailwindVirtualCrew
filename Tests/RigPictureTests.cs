using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The whole-boat sail picture: which sails share a line from above, and where each order puts them.</summary>
    [TestFixture]
    public class RigPictureTests
    {
        private static RigSail Gaff(float z, float chord = 9f) => new RigSail { Shape = RigSailShape.Gaff, FootZ = z, HeadZ = z, Chord = chord };
        private static RigSail Yard(float z, int braces) => new RigSail { Shape = RigSailShape.Square, FootZ = z, HeadZ = z, Chord = 10f, Braces = braces };
        private static RigSail Jib(float tack) => new RigSail { Shape = RigSailShape.Staysail, FootZ = tack, Chord = 6f };
        private static RigSailState At(float? angle, float? set = 1f) => new RigSailState { Angle = angle, Set = set };

        [Test]
        public void StackedSailsShareALineWhileOrderedAlike()
        {
            var rig = new[] { Gaff(-5f), Gaff(-5.2f, 6f) };
            var alike = RigPicture.Marks(rig, new[] { At(38f), At(40f) });
            Assert.That(alike.Count, Is.EqualTo(1));
            Assert.That((alike[0].Count, alike[0].Length), Is.EqualTo((2, 9f)));
            Assert.That(RigPicture.Marks(rig, new[] { At(24f), At(58f) }).Count, Is.EqualTo(2), "different sheets");
            Assert.That(RigPicture.Marks(rig, new[] { At(24f), At(null, null) }).Count, Is.EqualTo(2), "one left alone");
            Assert.That(RigPicture.Marks(rig, new[] { At(24f), At(24f, 0f) }).Count, Is.EqualTo(2), "one reefed");
            Assert.That(RigPicture.Marks(new[] { Gaff(6f), Gaff(-5f) }, new[] { At(38f), At(38f) }).Count, Is.EqualTo(2), "two masts");
        }

        [Test]
        public void SquaresOnTheSameBracesAreOneYard()
        {
            var marks = RigPicture.Marks(new[] { Yard(6f, 1), Yard(6f, 1), Yard(-5f, 2) }, new[] { At(42f), At(null, 0f), At(10f) });
            Assert.That(marks.Select(m => m.Angle), Is.EqualTo(new float?[] { 42f, 10f }));
            Assert.That(marks[0].Count, Is.EqualTo(1), "one yard, not two sails");
            Assert.That(marks[0].Reefed, Is.False, "the course is set");
            Assert.That(RigPicture.Marks(new[] { Yard(6f, 1), Yard(6f, 1) }, new[] { At(42f), At(10f) }).Single().Angle, Is.EqualTo(10f), "the last order");
        }

        [Test]
        public void ARakedSpritsailIsSeenAtItsYard()
        {
            var sprit = new RigSail { Shape = RigSailShape.Square, HeadZ = 20f, FootZ = 18.5f, Chord = 7f, Braces = 1 };
            Assert.That(RigPicture.Marks(new[] { sprit }, new[] { At(0f) }).Single().Z, Is.EqualTo(20f));
        }

        [Test]
        public void ALugIsWiderThanItIsTall()
        {
            Assert.That(RigPicture.IsLug("balanced lug low (180%)"), Is.True);
            Assert.That(RigPicture.IsLug("full gaff (125%)") || RigPicture.IsLug(null), Is.False);
            Assert.That(RigPicture.Chord(RigSailShape.Lug, 86.8f, 7.2f), Is.EqualTo(12.1f).Within(0.1f), "11.2 m from boom end to boom end in the game");
        }

        [Test]
        public void ASquareAndAGaffOnOneMastStayApart() =>
            Assert.That(RigPicture.Marks(new[] { Yard(-5f, 1), Gaff(-5f) }, new[] { At(20f), At(20f) }).Count, Is.EqualTo(2));

        [Test]
        public void StaysailTacksKeepAGap()
        {
            var marks = RigPicture.Marks(new[] { Jib(12f), Jib(12.2f), Jib(5f) }, new[] { At(50f), At(50f), At(50f) });
            Assert.That(marks.Select(m => m.Z).OrderByDescending(z => z), Is.EqualTo(new[] { 12.2f, 10.4f, 5f }).Within(0.001f));
        }

        [Test]
        public void SheetsSayWhichSide()
        {
            Assert.That(RigPicture.JibAngle(0.5f, 1f, 1), Is.EqualTo(-54f).Within(0.001f));
            Assert.That(RigPicture.JibAngle(1f, 0f, -1), Is.EqualTo(12f).Within(0.001f));
            Assert.That(RigPicture.JibAngle(1f, 1f, -1), Is.EqualTo(-89f).Within(0.001f), "let fly: to leeward");
            Assert.That(RigPicture.SheetAngle(0f, 1), Is.EqualTo(4f).Within(0.001f));
            Assert.That(RigPicture.LeeSide(StandingOrderWindState.PortBeam), Is.EqualTo(1));
            Assert.That(RigPicture.LeeSide(StandingOrderWindState.StbdPostTack), Is.EqualTo(-1));
            Assert.That(RigPicture.LeeSide(StandingOrderWindState.HeelAbove20), Is.EqualTo(0));
        }

        [Test]
        public void TheWindArrowAgreesWithTheState()
        {
            foreach (StandingOrderWindState state in System.Enum.GetValues(typeof(StandingOrderWindState)))
            {
                float? from = RigPicture.WindFrom(state);
                Assert.That(from.HasValue, Is.EqualTo(RigPicture.LeeSide(state) != 0), state.ToString());
                if (!from.HasValue)
                    continue;
                Assert.That(System.Math.Sign(from.Value), Is.EqualTo(-RigPicture.LeeSide(state)), state + ": sails blow away from it");
                if (!StandingOrderStates.IsTackOrder(state))
                    Assert.That(StandingOrderStates.Classify(from.Value), Is.EqualTo(state));
            }
        }

        [Test]
        public void ALaterOrderReplacesAnEarlierOne()
        {
            var standing = new StandingOrderTargets { HasHalyard = true, Halyard = 1f, HasSimpleSheet = true, SimpleSheet = 0.5f };
            RigPicture.Supersede(standing, new StandingOrderTargets { HasTrim = true });
            Assert.That((standing.HasHalyard, standing.HasSimpleSheet, standing.HasTrim), Is.EqualTo((true, false, true)));
            RigPicture.Supersede(standing, new StandingOrderTargets { HasSimpleSheet = true, SimpleSheet = 0.25f });
            Assert.That((standing.SimpleSheet, standing.HasTrim), Is.EqualTo((0.25f, false)));
        }

        [Test]
        public void ASailsReachComesFromItsArea()
        {
            Assert.That(RigPicture.Chord(RigSailShape.Staysail, 93f, 20.4f), Is.EqualTo(9.1f).Within(0.1f));
            Assert.That(RigPicture.Chord(RigSailShape.Square, 67f, 6.5f), Is.EqualTo(10.3f).Within(0.1f));
            Assert.That(RigPicture.Chord(RigSailShape.Gaff, 262f, 11.2f), Is.EqualTo(11.2f).Within(0.1f), "a fin sail: held to its height");
        }
    }
}
