using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The navigator's guesses from port (docs/ScrambledSeasCharting.md 9).</summary>
    public class IslandGuessTests
    {
        private static KeyValuePair<double, double> At(double bearing, double miles) =>
            new KeyValuePair<double, double>(Math.Sin(bearing * Math.PI / 180) * miles, Math.Cos(bearing * Math.PI / 180) * miles);

        private static IslandGuessInput Points(params KeyValuePair<double, double>[] p) =>
            new IslandGuessInput { Offsets = p.ToList(), Compact = true };

        [Test]
        public void OnePlaceIsOneDirection()
        {
            var g = IslandGuessRules.Describe(Points(At(160, 175)));
            Assert.That((g.Kind, g.Direction, g.Distance), Is.EqualTo((IslandGuessKind.Toward, "south-southeast", "about 175 miles")));
            var input = Points(At(160, 175));
            input.BoardMiles = 175;
            Assert.That(IslandGuessRules.Describe(input).Distance, Is.EqualTo("175 miles"));
        }

        [Test]
        public void MirrorGivesEitherWay()
        {
            var input = Points(At(112.5, 66));
            input.HandednessKnown = false;
            input.MirrorAxis = new KeyValuePair<double, double>(0, 1);   // fixes on a north-south line
            input.BoardMiles = 66;
            var g = IslandGuessRules.Describe(input);
            Assert.That((g.Kind, g.Direction, g.Direction2), Is.EqualTo((IslandGuessKind.Either, "east-southeast", "west-southwest")));
        }

        [Test]
        public void NoNorthGivesTheDistanceOnly()
        {
            var input = Points(At(30, 98));
            input.NorthKnown = false;
            input.BoardMiles = 98;
            Assert.That(IslandGuessRules.Describe(input).Kind, Is.EqualTo(IslandGuessKind.NoNorth));
            input.Compact = false;
            Assert.That(IslandGuessRules.Describe(input).Kind, Is.EqualTo(IslandGuessKind.DistanceOnly));
        }

        [Test]
        public void RingIsDistanceOnlyAndArcIsBetween()
        {
            var ring = Enumerable.Range(0, 64).Select(i => At(i * 360.0 / 64, 98)).ToArray();
            var input = new IslandGuessInput { Offsets = ring, BoardMiles = 98 };
            Assert.That(IslandGuessRules.Describe(input).Kind, Is.EqualTo(IslandGuessKind.DistanceOnly));
            var arc = Enumerable.Range(0, 20).Select(i => At(135 + i * 3, 216)).ToArray();
            var g = IslandGuessRules.Describe(new IslandGuessInput { Offsets = arc, BoardMiles = 216 });
            Assert.That((g.Kind, g.Direction, g.Direction2), Is.EqualTo((IslandGuessKind.Between, "southeast", "south-southwest")));
        }

        [Test]
        public void SweepWithoutDistanceIsTowardFar()
        {
            var sweep = Enumerable.Range(1, 40).Select(i => At(80, i * 6)).ToArray();
            var g = IslandGuessRules.Describe(new IslandGuessInput { Offsets = sweep });
            Assert.That((g.Kind, g.Direction), Is.EqualTo((IslandGuessKind.TowardFar, "east")));
        }

        [Test]
        public void SpecialCases()
        {
            Assert.That(IslandGuessRules.Describe(new IslandGuessInput { Same = true }).Kind, Is.EqualTo(IslandGuessKind.Here));
            var cant = IslandGuessRules.Describe(new IslandGuessInput { CantSolve = true, BoardMiles = 175 });
            Assert.That((cant.Kind, cant.Distance), Is.EqualTo((IslandGuessKind.CantSolve, "175 miles")));
            Assert.That(IslandGuessRules.Describe(new IslandGuessInput { OffSheet = true, BoardMiles = 2267 }).Distance, Is.EqualTo("2,267 miles"));
            Assert.That(IslandGuessRules.Describe(new IslandGuessInput()).Kind, Is.EqualTo(IslandGuessKind.Nothing));
        }

        [Test]
        public void RunsWrapAroundNorth()
        {
            var on = new bool[16];
            on[15] = on[0] = on[1] = true;
            on[8] = true;
            var runs = IslandGuessRules.Runs(on);
            Assert.That(runs, Is.EquivalentTo(new[] { new KeyValuePair<int, int>(15, 3), new KeyValuePair<int, int>(8, 1) }));
        }
    }
}
