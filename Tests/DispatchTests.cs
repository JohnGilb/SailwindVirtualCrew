using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class DispatchTests
    {
        private const double Pace = 514.444;
        private DispatchBook _book;
        private readonly Dictionary<string, Addressee> _ships = new Dictionary<string, Addressee>();

        [SetUp]
        public void Fresh()
        {
            _book = new DispatchBook();
            _ships.Clear();
            Ship("a", 5000, 0);
        }

        private void Ship(string key, double x, double z, bool answers = true, AddresseeState state = AddresseeState.Sailing) =>
            _ships[key] = new Addressee { State = state, X = x, Z = z, Answers = answers };

        private DispatchSaveData Send(double at, double x = 0, FlotillaOrderKind kind = FlotillaOrderKind.Stop, string ship = "a") =>
            _book.Send(new DispatchSaveData { vesselKey = ship, kind = kind, x = x, days = 30 }, at);

        private List<DispatchSaveData> Run(double to) => _book.Advance(to, Pace, k => _ships.TryGetValue(k, out var s) ? s : default(Addressee));

        [Test]
        public void EightGameMilesAnHour() => Assert.That(DispatchBook.MetresAnHour(0.008), Is.EqualTo(Pace).Within(0.1));

        [Test]
        public void ItArrivesWithinTwoHundredMetresInSmallStepsOrOne()
        {
            var d = Send(0);
            double hour = 0;
            while (Run(hour).Count == 0) hour += 0.1;
            Assert.That(hour, Is.EqualTo(4800 / Pace).Within(0.11));
            Assert.That(d.over, Is.True);
            Send(100);
            Assert.That(Run(120), Has.Count.EqualTo(1), "one long step carries it past her");
            Assert.That(Run(121), Is.Empty, "read once");
        }

        [Test]
        public void AClockSetBackMovesNothing()
        {
            var d = Send(10);
            Run(8);
            Assert.That(d.x, Is.Zero);
            Run(9);
            Assert.That(d.x, Is.EqualTo(Pace).Within(1));
        }

        [Test]
        public void ItFollowsHerAndCatchesHerOnlyWhenSheIsSlower()
        {
            Send(0);
            double x = 5000;
            for (int h = 1; h < 200; h++)
            {
                Ship("a", x += Pace * 1.06, 0);
                Assert.That(Run(h), Is.Empty);
            }
            Assert.That(Enumerable.Range(200, 60).Any(h => Run(h).Count == 1), Is.True, "once she stops");
        }

        [Test]
        public void HeldAboardUntilSomebodyCanAnswer()
        {
            var d = Send(0);
            Ship("a", 5000, 0, answers: false);
            Assert.That(Run(20), Is.Empty);
            Assert.That(d.aboard && !d.over, Is.True);
            Ship("a", 90000, 0);
            Assert.That(Run(21).Single(), Is.SameAs(d), "it goes where she goes");
        }

        [Test]
        public void TheNewestSentWins()
        {
            var older = Send(0);
            var newer = Send(1, x: 4000, kind: FlotillaOrderKind.ReturnHome);
            Assert.That(Run(3).Single(), Is.SameAs(newer), "it had less far to go");
            Assert.That(older.over, Is.True);
            Assert.That(Run(50), Is.Empty);
            Send(60);
            var last = Send(60);
            Assert.That(Run(90).Single(), Is.SameAs(last), "both at once");
        }

        [Test]
        public void AnOrderInPersonCancelsThemAll()
        {
            Send(0);
            Send(0, ship: "b");
            _book.Overtaken("a");
            Assert.That(_book.All.Single().vesselKey, Is.EqualTo("b"));
        }

        [Test]
        public void TheCaptainIsToldTheSameBeforeAndAfter()
        {
            var d = Send(0);
            d.expectedAtHours = 9;
            Assert.That(_book.Shown("a"), Is.SameAs(d));
            Assert.That(DispatchRules.Expected(d, 3), Is.EqualTo("It should reach her in about 6 hours."));
            _book.Seen("a");
            Assert.That(_book.Shown("a"), Is.SameAs(d), "seen, but it hasn't come");
            Run(9.5);
            Assert.That(_book.Shown("a"), Is.SameAs(d));
            Assert.That(DispatchRules.Expected(d, 9.5), Is.EqualTo("It should have reached her by now."));
            Assert.That(DispatchRules.Expected(d, 57), Is.EqualTo("It should have reached her 2 days ago."));
            d.expectedIsEarliest = true;
            Assert.That(DispatchRules.Expected(d, 3), Is.EqualTo("It should reach her in 6 hours at the earliest."));
            _book.Seen("a");
            Assert.That(_book.Shown("a"), Is.Null);
        }

        [Test]
        public void SunkOrNotFound()
        {
            var d = Send(0);
            _ships.Clear();
            Assert.That(Run(50), Is.Empty);
            Assert.That(d.over, Is.False, "it waits while a game loads");
            Assert.That(d.x, Is.Zero);
            Ship("a", 5000, 0, state: AddresseeState.Sunk);
            Assert.That(Run(51), Is.Empty);
            Assert.That(d.over, Is.True);
            Assert.That(_book.Shown("a"), Is.SameAs(d), "which nobody tells the Captain");
        }

        [Test]
        public void NumbersGoOnAfterALoad()
        {
            Send(0);
            Send(0);
            var loaded = new DispatchBook();
            loaded.Restore(_book.Capture());
            Assert.That(loaded.Send(new DispatchSaveData { vesselKey = "a" }, 1).number, Is.EqualTo(3));
            loaded.Restore(null);
            Assert.That(loaded.All, Is.Empty);
            Assert.That(loaded.Capture(), Is.Null);
        }

        [Test]
        public void HoursAndTheHourWhereSheIs()
        {
            Assert.That(DispatchRules.LocalHour(23, 135000 * 2), Is.EqualTo(1).Within(1e-3));
            Assert.That(DispatchRules.LocalHour(0.5, -135000), Is.EqualTo(23.5).Within(1e-3));
            Assert.That(DispatchRules.Hours(0, 0, 3000, 0, null, null, 500), Is.EqualTo(6));
            Assert.That(DispatchRules.Hours(0, 0, 3000, 0, 0, 5000, 500), Is.EqualTo(10));
        }
    }
}
