using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    // Lookout sighting sources (docs/CrewApi.md, step G): the contact memory and the per-kind policy.
    [TestFixture]
    public class SightingTests
    {
        private static SightingFix Fix(string key, double distance, double range = 1000, double identify = 400, bool hidden = false, bool instant = false) =>
            new SightingFix { Key = key, Distance = distance, Range = range, IdentifyRange = identify, Hidden = hidden, Instant = instant };

        private static string[] Say(List<SightingNews> news) => news.Select(n => n.ToString()).ToArray();

        [Test]
        public void SightedThenMadeOutThenLost()
        {
            var c = new SightingContacts();
            Assert.That(Say(c.Update(new[] { Fix("a", 1200) }, false)), Is.Empty, "beyond the range");
            Assert.That(Say(c.Update(new[] { Fix("a", 900) }, false)), Is.EqualTo(new[] { "Sighted a" }));
            Assert.That(c.InSight("a") && !c.Identified("a"));
            Assert.That(Say(c.Update(new[] { Fix("a", 600) }, false)), Is.Empty);
            Assert.That(Say(c.Update(new[] { Fix("a", 390) }, false)), Is.EqualTo(new[] { "Identified a" }));
            Assert.That(Say(c.Update(new[] { Fix("a", 900) }, false)), Is.Empty, "made out stays made out");
            Assert.That(c.Identified("a"));
            Assert.That(Say(c.Update(new[] { Fix("a", 1100) }, false)), Is.Empty, "held a little past the range");
            Assert.That(Say(c.Update(new[] { Fix("a", 1200) }, false)), Is.EqualTo(new[] { "Lost a" }));
            Assert.That(Say(c.Update(new[] { Fix("a", 900) }, false)), Is.EqualTo(new[] { "Sighted a" }), "news again once lost");
        }

        [Test]
        public void CloseEnoughIsMadeOutAtOnce()
        {
            var c = new SightingContacts();
            var news = c.Update(new[] { Fix("a", 300) }, false);
            Assert.That(news.Single().Kind, Is.EqualTo(SightingNewsKind.Sighted));
            Assert.That(news.Single().Identified, Is.True);
        }

        [Test]
        public void LandHidesButNotAnInstantSighting()
        {
            var c = new SightingContacts();
            Assert.That(Say(c.Update(new[] { Fix("a", 500, hidden: true) }, false)), Is.Empty);
            var news = c.Update(new[] { Fix("flare", 5000, range: 100, hidden: true, instant: true) }, false);
            Assert.That(news.Single().Identified, Is.True, "a flare is called made out, far past the range and behind land");
        }

        [Test]
        public void AThingNoLongerGivenIsLost()
        {
            var c = new SightingContacts();
            c.Update(new[] { Fix("a", 900), Fix("b", 100) }, false);
            Assert.That(Say(c.Update(new[] { Fix("b", 100) }, false)), Is.EqualTo(new[] { "Lost a" }));
            Assert.That(c.Keys, Is.EquivalentTo(new[] { "b" }));
        }

        [Test]
        public void TheFirstSweepsOfAWatchAreQuiet()
        {
            var c = new SightingContacts();
            Assert.That(Say(c.Update(new[] { Fix("a", 900), Fix("b", 300) }, true)), Is.Empty);
            Assert.That(c.InSight("a") && c.Identified("b"));
            Assert.That(Say(c.Update(new[] { Fix("a", 900), Fix("b", 300) }, false)), Is.Empty, "already known");
            Assert.That(Say(c.Update(new[] { Fix("a", 900), Fix("b", 300), Fix("c", 800) }, false)), Is.EqualTo(new[] { "Sighted c" }));
        }

        [Test]
        public void NewsComesNearestFirstAndDuplicateKeysCountOnce()
        {
            var c = new SightingContacts();
            var news = c.Update(new[] { Fix("far", 900), Fix("near", 700), Fix("near", 100) }, false);
            Assert.That(news.Select(n => n.Key), Is.EqualTo(new[] { "near", "far" }));
        }

        [Test]
        public void PoliciesDefaultByImportanceAndSurviveASave()
        {
            Assert.That(SightingPolicies.DefaultFor(SightingImportance.Routine), Is.EqualTo(SightingPolicy.Call));
            Assert.That(SightingPolicies.DefaultFor(SightingImportance.Notable), Is.EqualTo(SightingPolicy.Bell));
            Assert.That(SightingPolicies.DefaultFor(SightingImportance.Alarm), Is.EqualTo(SightingPolicy.Bell));

            var s = new CrewSettings().Lookout;
            Assert.That(s.SightingPolicy("dw.pirate", SightingImportance.Alarm), Is.EqualTo(SightingPolicy.Bell));
            s.SetSightingPolicy("dw.pirate", SightingPolicy.Ignore);
            s.SetSightingPolicy("bottle.message", SightingPolicy.Bell);
            var saved = s.SaveSightingPolicies();
            Assert.That(saved, Is.EqualTo(new[] { "bottle.message=Bell", "dw.pirate=Ignore" }));

            var loaded = new CrewSettings().Lookout;
            loaded.RestoreSightingPolicies(saved.Concat(new[] { "junk", "x.y=Shout", "=Call" }));
            Assert.That(loaded.SightingPolicy("dw.pirate", SightingImportance.Alarm), Is.EqualTo(SightingPolicy.Ignore));
            Assert.That(loaded.SightingPolicy("bottle.message", SightingImportance.Routine), Is.EqualTo(SightingPolicy.Bell));
            Assert.That(loaded.HasSightingPolicy("x.y"), Is.False);
            loaded.RestoreSightingPolicies(null);
            Assert.That(loaded.HasSightingPolicy("dw.pirate"), Is.False, "an older save: every kind on its default");
        }
    }
}
