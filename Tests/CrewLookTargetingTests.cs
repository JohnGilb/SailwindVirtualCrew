using NUnit.Framework;
using UnityEngine;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// Looking at a crewman to talk to them: the view ray is tested against the body as posed, so a seated or
    /// lying crewman is picked by aiming at them, not at the empty air where a standing one's head would be.
    /// </summary>
    [TestFixture]
    public class CrewLookTargetingTests
    {
        // The player stands with eyes 1.6 m above the deck; the crewman is 1.5 m ahead (+z).
        private static readonly Vector3 Eye = new Vector3(0f, 1.6f, 0f);
        private const float Radius = 0.3f, MinAlong = 0.3f, Range = 7f;

        // Seated on the deck, legs out ahead (like Eadric when the bug was seen: head well below a standing one's).
        private static Vector3[] Seated()
        {
            var s = new Vector3[CrewLookTargeting.SkeletonPoints];
            s[CrewLookTargeting.Eye] = new Vector3(0f, 0.85f, 1.5f);
            s[CrewLookTargeting.Hips] = new Vector3(0f, 0.15f, 1.5f);
            s[CrewLookTargeting.KneeL] = new Vector3(-0.12f, 0.35f, 1.95f);
            s[CrewLookTargeting.FootL] = new Vector3(-0.12f, 0.05f, 2.3f);
            s[CrewLookTargeting.KneeR] = new Vector3(0.12f, 0.35f, 1.95f);
            s[CrewLookTargeting.FootR] = new Vector3(0.12f, 0.05f, 2.3f);
            return s;
        }

        // Lying on the back along +z, head nearest the player.
        private static Vector3[] Lying()
        {
            var s = new Vector3[CrewLookTargeting.SkeletonPoints];
            s[CrewLookTargeting.Eye] = new Vector3(0f, 0.3f, 1.5f);
            s[CrewLookTargeting.Hips] = new Vector3(0f, 0.2f, 2.2f);
            s[CrewLookTargeting.KneeL] = new Vector3(-0.1f, 0.2f, 2.65f);
            s[CrewLookTargeting.FootL] = new Vector3(-0.1f, 0.1f, 3.1f);
            s[CrewLookTargeting.KneeR] = new Vector3(0.1f, 0.2f, 2.65f);
            s[CrewLookTargeting.FootR] = new Vector3(0.1f, 0.1f, 3.1f);
            return s;
        }

        private static Vector3 Toward(Vector3 point) => (point - Eye).normalized;

        private static bool Hits(Vector3[] skeleton, Vector3 aimAt, out float along, System.Func<Vector3, bool> visible = null,
            float radius = Radius, float range = Range) =>
            CrewLookTargeting.TryHitSkeleton(Eye, Toward(aimAt), skeleton, radius, MinAlong, range, visible, out along);

        [Test]
        public void AimingAtASeatedCrewmansChestOrHipsPicksThem()
        {
            var s = Seated();
            Assert.That(Hits(s, Vector3.Lerp(s[CrewLookTargeting.Hips], s[CrewLookTargeting.Eye], 0.5f), out float along), Is.True);
            Assert.That(along, Is.EqualTo(Vector3.Distance(Eye, new Vector3(0f, 0.5f, 1.5f))).Within(0.1f));
            Assert.That(Hits(s, s[CrewLookTargeting.Hips], out _), Is.True);
            Assert.That(Hits(s, s[CrewLookTargeting.KneeR], out _), Is.True, "the legs out ahead count too");
        }

        [Test]
        public void TheEmptyAirWhereAStandingHeadWouldBeIsNotASeatedCrewman()
        {
            var s = Seated();
            var aboveHead = new Vector3(0f, 1.55f, 1.5f);
            Assert.That(Hits(s, aboveHead, out _), Is.False);

            // The old test (a standing column over the feet) picked exactly that spot.
            var column = new Vector3[CrewLookTargeting.SkeletonPoints];
            CrewLookTargeting.StandingSkeleton(new Vector3(0f, 0f, 1.5f), Vector3.up, column);
            Assert.That(Hits(column, aboveHead, out _, radius: 0.4f), Is.True);
        }

        [Test]
        public void ALyingCrewmanIsPickedAlongTheBodyNotAboveTheHead()
        {
            var s = Lying();
            Assert.That(Hits(s, s[CrewLookTargeting.Hips], out _), Is.True);
            Assert.That(Hits(s, new Vector3(0.05f, 0.15f, 2.9f), out _), Is.True, "aiming at the shins");
            Assert.That(Hits(s, new Vector3(0f, 1.2f, 1.5f), out _), Is.False);
        }

        [Test]
        public void ABoneHiddenBehindCoverFallsBackToOneInSight()
        {
            var s = Seated();
            // Everything below 0.4 m is behind a crate; the torso above it is not.
            System.Func<Vector3, bool> visible = p => p.y > 0.4f;
            Assert.That(Hits(s, new Vector3(0f, 0.6f, 1.5f), out _, visible), Is.True);
            Assert.That(Hits(s, s[CrewLookTargeting.Hips], out _, visible), Is.False, "only the hidden hips are on that ray");
            Assert.That(Hits(s, new Vector3(0f, 0.6f, 1.5f), out _, p => false), Is.False);
        }

        [Test]
        public void SomeoneNearerAlongTheRayAlreadyWins()
        {
            var s = Seated();
            Assert.That(Hits(s, s[CrewLookTargeting.Hips], out _, range: 1.0f), Is.False);
        }

        [Test]
        public void SegmentClosestPointIsClampedToItsEnds()
        {
            Vector3 eye = Vector3.zero, forward = Vector3.forward;
            // A segment off to the side, ending short of the ray: nearest at its end, 0.5 m off.
            bool hit = CrewLookTargeting.TryHitSegment(eye, forward, new Vector3(2f, 0f, 3f), new Vector3(0.5f, 0f, 3f), 0.6f,
                out float along, out Vector3 point);
            Assert.That(hit, Is.True);
            Assert.That(point.x, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(along, Is.EqualTo(3f).Within(1e-4f));
            Assert.That(CrewLookTargeting.TryHitSegment(eye, forward, new Vector3(2f, 0f, 3f), new Vector3(0.5f, 0f, 3f), 0.4f, out _, out _), Is.False);
            // A segment crossing the ray: hit where it crosses.
            Assert.That(CrewLookTargeting.TryHitSegment(eye, forward, new Vector3(-1f, 0f, 2f), new Vector3(1f, 0f, 4f), 0.01f, out along, out _), Is.True);
            Assert.That(along, Is.EqualTo(3f).Within(1e-4f));
        }
    }
}
