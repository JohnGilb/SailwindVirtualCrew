using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Shore leave's rules (docs/ShoreLeave.md): refreshment tiers, replacing one, the stat cap, the wheel slot.</summary>
    [TestFixture]
    public class ShoreLeaveTests
    {
        private sealed class OfficerRules : ICrewmanRules
        {
            public int Modifier;
            public bool Panic;
            public RoleDefinition Role(string roleId) => BuiltInRoles.Current.Get(roleId);
            public bool IsPanicBoosted(Crewman crewman) => Panic;
            public int StatModifier(Crewman crewman) => Modifier;
            public int PayPenalty(Crewman crewman) => Penalty;
            public int Penalty;
        }

        private OfficerRules _rules;
        private ICrewmanRules _previous;

        [SetUp]
        public void SetUp()
        {
            _previous = Crewman.Rules;
            _rules = new OfficerRules();
            Crewman.Rules = _rules;
        }

        [TearDown]
        public void TearDown() => Crewman.Rules = _previous;

        private static Crewman Make(int stat = 3) =>
            new Crewman("C", ShipRole.Deckhand, stat, stat, stat, stat, stat, stat, stat, stat, stat, stat, stat, stat);

        [TestCase(0, 0, 0, 0)]
        [TestCase(7 * 60 + 59, 0, 0, 0)]
        [TestCase(8 * 60, 1, 1, 3)]
        [TestCase(23 * 60, 1, 1, 3)]
        [TestCase(24 * 60, 2, 1, 7)]
        [TestCase(47 * 60, 2, 1, 7)]
        [TestCase(48 * 60, 3, 2, 14)]
        [TestCase(200 * 60, 3, 2, 14)]
        public void TiersFollowTheHoursAshore(double minutes, int tier, int bonus, int days)
        {
            var r = ShoreLeaveRules.ForMinutesAshore(minutes);
            Assert.That((r.Tier, r.Bonus, r.Days), Is.EqualTo((tier, bonus, days)));
        }

        [Test]
        public void ALargerOrLongerRefreshmentReplacesButAShortLeaveNeverCutsALongOneShort()
        {
            Assert.That(ShoreLeaveRules.Replaces(1, 13, 0, 0, 10), Is.True, "none yet");
            Assert.That(ShoreLeaveRules.Replaces(1, 13, 2, 9, 10), Is.True, "the current one has run out");
            Assert.That(ShoreLeaveRules.Replaces(2, 24, 1, 15, 10), Is.True, "larger bonus");
            Assert.That(ShoreLeaveRules.Replaces(1, 17, 2, 20, 10), Is.False, "smaller bonus, even lasting");
            Assert.That(ShoreLeaveRules.Replaces(1, 17, 1, 13, 10), Is.True, "same bonus, longer");
            Assert.That(ShoreLeaveRules.Replaces(1, 13, 1, 17, 10), Is.False, "same bonus, shorter");
            Assert.That(ShoreLeaveRules.Replaces(0, 99, 0, 0, 10), Is.False, "nothing earned");
        }

        [Test]
        public void UnpaidWagesLowerEveryStatConstitutionToo()
        {
            var c = Make(3);
            _rules.Penalty = PayArrears.StatPenalty(5);
            Assert.That(new[] { c.Strength, c.Dexterity, c.Constitution, c.Intelligence, c.Wisdom, c.Charisma }, Is.All.EqualTo(1));
            Assert.That(c.MaxStamina, Is.EqualTo(960), "max stamina keeps using base Constitution");
            _rules.Penalty = PayArrears.StatPenalty(2);
            Assert.That(new[] { c.Strength, c.Dexterity, c.Constitution, c.Intelligence, c.Wisdom, c.Charisma }, Is.All.EqualTo(2));
            var weak = Make(1);
            Assert.That(weak.Strength, Is.EqualTo(1), "never below 1");
            _rules.Penalty = 0;
            Assert.That(c.Charisma, Is.EqualTo(3));
        }

        [Test]
        public void ApplyingAndExpiringARefreshmentMovesEveryStat()
        {
            var c = Make(3);
            var r = ShoreLeaveRules.Apply(c, 24 * 60, 10.5);
            Assert.That(r.Tier, Is.EqualTo(2));
            Assert.That(c.RefreshBonus, Is.EqualTo(1));
            Assert.That(c.RefreshUntilDay, Is.EqualTo(17.5));
            Assert.That(new[] { c.Strength, c.Dexterity, c.Constitution, c.Intelligence, c.Wisdom, c.Charisma }, Is.All.EqualTo(4));
            Assert.That(c.MaxStamina, Is.EqualTo(960), "max stamina keeps using base Constitution");

            ShoreLeaveRules.Apply(c, 8 * 60, 11);
            Assert.That(c.RefreshUntilDay, Is.EqualTo(17.5), "a shorter leave doesn't cut it short");

            Assert.That(c.ExpireRefreshment(17.4), Is.False);
            Assert.That(c.ExpireRefreshment(17.5), Is.True);
            Assert.That(c.Strength, Is.EqualTo(3));
            Assert.That(c.Constitution, Is.EqualTo(3));
        }

        [Test]
        public void NoCombinationOfIncreasesGoesAboveSeven()
        {
            var c = Make(5);
            _rules.Modifier = 2;
            c.SetRefreshment(2, 99);
            Assert.That(new[] { c.Strength, c.Dexterity, c.Constitution, c.Intelligence, c.Wisdom, c.Charisma }, Is.All.EqualTo(7));

            _rules.Panic = true;
            Assert.That(Make(1).Strength, Is.EqualTo(7), "panic baseline 5 plus an officer's 2");
            Assert.That(Make(1).Constitution, Is.EqualTo(5), "Constitution takes the panic baseline, not the officer");
        }

        [Test]
        public void TheCapNeverLowersAStatAndPenaltiesStillApply()
        {
            Assert.That(Crewman.CapIncrease(9, 11), Is.EqualTo(9), "already above 7 unaided: kept, not raised");
            Assert.That(Crewman.CapIncrease(5, 3), Is.EqualTo(3), "a penalty lowers it");
            Assert.That(Crewman.CapIncrease(1, -2), Is.EqualTo(1), "never below 1");

            var c = Make(4);
            _rules.Modifier = -2;
            c.SetRefreshment(1, 99);
            Assert.That(c.Strength, Is.EqualTo(3));
        }

        [Test]
        public void ExhaustionStillForcesOneWhateverTheRefreshment()
        {
            var c = Make(5);
            c.SetRefreshment(2, 99);
            c.SetStaminaToZero();
            Assert.That(c.Strength, Is.EqualTo(1));
            Assert.That(c.Constitution, Is.EqualTo(7), "Constitution is never impaired");
        }

        [Test]
        public void LeaveRestsAtTheSleepRate()
        {
            var c = Make(3);
            Assert.That(ShoreLeaveRules.StaminaRestored(c, 480f), Is.EqualTo(c.MaxStamina).Within(0.01));
            Assert.That(ShoreLeaveRules.StaminaRestored(c, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void TheTagCountsTheDaysLeft()
        {
            var c = Make(3);
            Assert.That(ShoreLeaveRules.Tag(c, 0), Is.Null);
            c.SetRefreshment(1, 12.2);
            Assert.That(ShoreLeaveRules.Tag(c, 10), Is.EqualTo("Refreshed +1 (3 days)"));
            Assert.That(ShoreLeaveRules.Tag(c, 11.5), Is.EqualTo("Refreshed +1 (1 day)"));
        }

        private static string[] OpenWheel(OpenViewState state) =>
            CommandWheel.Arrange(CommandWheel.Available(CommandWheel.OpenViewOptions(state), r => true)).Select(o => o.Id).ToArray();

        [Test]
        public void TheWheelOffersLeaveOrTheRecallNeverBoth()
        {
            var give = OpenWheel(new OpenViewState { ShoreLeave = WheelShoreLeave.Give, PortMooring = WheelMooring.Unmoor, CanHeaveIn = true });
            Assert.That(give, Has.Member("shore_leave"));
            Assert.That(give, Has.No.Member("all_hands_return"));

            var ashore = OpenWheel(new OpenViewState
            {
                ShoreLeave = WheelShoreLeave.Recall, PortMooring = WheelMooring.Unmoor, CanHeaveIn = true, AnySailSet = true,
                CanSell = true, CanLoad = true, LookoutOnWatch = true,
            });
            Assert.That(ashore[0], Is.EqualTo("all_hands_return"), "the recall takes the top");
            Assert.That(ashore, Is.EquivalentTo(new[] { "all_hands_return", "unmoor_port" }),
                "nothing that needs crew aboard; mooring waits for them");
            Assert.That(OpenWheel(new OpenViewState()), Has.No.Member("shore_leave"));
        }
    }
}
