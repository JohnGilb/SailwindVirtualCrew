using System;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    public class CrewLinesTests
    {
        [TearDown]
        public void Clear()
        {
            foreach (string key in CrewLines.Keys.ToList())
                CrewLines.RemoveFact(key);
        }

        [Test]
        public void AFactReachesTheLinesUnlessItIsNullOrThrows()
        {
            CrewLines.AddFact("mymod_heat", () => "hot");
            CrewLines.AddFact("mymod_news", () => null);
            CrewLines.AddFact("mymod_bad", () => throw new InvalidOperationException());
            var ctx = new LineContext();
            CrewLines.AddTo(ctx);
            Assert.That(ctx.Get("mymod_heat"), Is.EqualTo("hot"));
            Assert.That(ctx.Get("mymod_news"), Is.Null);
            Assert.That(CrewLines.Keys, Is.EquivalentTo(new[] { "mymod_heat", "mymod_news" }), "the one that throws is dropped");
        }

        [TestCase("weather")]
        [TestCase("mymod.heat")]
        [TestCase("")]
        public void KeysOfOursAndUnreadableOnesAreRefused(string key) =>
            Assert.Throws<ArgumentException>(() => CrewLines.AddFact(key, () => "x"));
    }
}
