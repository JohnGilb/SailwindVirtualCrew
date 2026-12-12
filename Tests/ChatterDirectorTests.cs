using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew speech, phase 4: who opens a reaction, who answers, and with what.</summary>
    [TestFixture]
    public class ChatterDirectorTests
    {
        private const string Lines = @"
[react.land_sighted]
@speaker lookout
Land ho!

[react.land_sighted.reply]
@chance 100%
@max 2
@delay 1-3s
@cooldown 0s
At last!
Fresh water!
(role=navigator) I'll mark it.

[react.panic]
@speaker chiefofficer, any
All hands!

[react.crew_fired.reply]
@chance 100%
@max 5
@cooldown 0s
Shame about {target}.
Good riddance.
One less mouth.
Fair winds to {target}.
Bye.

[recruit.hired]
@speaker lookout
You won't regret it!
";

        private static Crewman Make(string name, ShipRole role, int cha = 3) =>
            new Crewman(name, role, 3, 3, 3, 3, 3, cha, 3, 3, 3, 3, 3, cha, id: name.ToLowerInvariant());

        private readonly Crewman _ama = Make("Ama", ShipRole.Lookout);
        private readonly Crewman _brann = Make("Brann", ShipRole.Deckhand);
        private readonly Crewman _tove = Make("Tove", ShipRole.Deckhand);
        private readonly Crewman _mire = Make("Mireille", ShipRole.Navigator);
        private readonly Crewman _fo = Make("Hollis", ShipRole.ChiefOfficer);

        private List<ReactionCandidate> Crew(params Crewman[] crew) => crew.Select(c => new ReactionCandidate(c, false)).ToList();

        private ChatterDirector Director(int seed = 1, bool force = false)
        {
            var lib = LineLibrary.Parse(Lines);
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            var picker = new LinePicker(lib, new SystemRandom(seed), new ManualClock());
            return new ChatterDirector(() => lib, picker, new SystemRandom(seed)) { Force = force };
        }

        [Test]
        public void TheSpeakerRoleOpensThenOthersReply()
        {
            var turns = Director().Plan("react.land_sighted", Crew(_brann, _ama, _tove, _mire), new LineContext());
            Assert.That(turns[0].Crew, Is.SameAs(_ama), "the lookout calls it");
            Assert.That(turns[0].Line.Text, Is.EqualTo("Land ho!"));
            Assert.That(turns[0].Pause, Is.EqualTo(0));
            Assert.That(turns.Count, Is.EqualTo(3), "@max 2 replies");
            Assert.That(turns.Skip(1).Select(t => t.Key), Is.All.EqualTo("react.land_sighted.reply"));
            Assert.That(turns.Skip(1).Select(t => t.Pause), Is.All.InRange(1.0, 3.0));
            Assert.That(turns.Select(t => t.Crew).Distinct().Count(), Is.EqualTo(3), "nobody speaks twice");
            Assert.That(turns.Select(t => t.Line.Text).Distinct().Count(), Is.EqualTo(3), "no reply repeats another");
        }

        [Test]
        public void WithoutTheSpeakerRoleThereIsNoOpener()
        {
            var turns = Director().Plan("react.land_sighted", Crew(_brann, _tove), new LineContext());
            Assert.That(turns.Select(t => t.Key), Is.All.EqualTo("react.land_sighted.reply"), "replies only");
        }

        [Test]
        public void SpeakerRolesFallBackInOrder()
        {
            var withFo = Director().Plan("react.panic", Crew(_brann, _fo), new LineContext());
            Assert.That(withFo[0].Crew, Is.SameAs(_fo), "the first officer first");
            var without = Director().Plan("react.panic", Crew(_brann, _tove), new LineContext());
            Assert.That(without[0].Crew, Is.SameAs(_brann), "else anyone");
        }

        [Test]
        public void AGivenOpenerOverridesTheRole()
        {
            var turns = Director().Plan("recruit.hired", Crew(_ama, _brann), new LineContext(), opener: _brann);
            Assert.That(turns.Single().Crew, Is.SameAs(_brann));
        }

        [Test]
        public void ExcludedCrewNeverSpeakAndTokensFill()
        {
            var situation = new LineContext().Set("target", "Tove");
            for (int seed = 1; seed < 20; seed++)
            {
                // Forced: @chance 100% is still scaled by charisma (3 → ×0.9), and this test is about who and what.
                var turns = Director(seed, force: true).Plan("react.crew_fired", Crew(_ama, _brann, _tove, _mire), situation, exclude: new[] { _tove.Id });
                Assert.That(turns.Count, Is.EqualTo(3), "everyone else answers (@max 5)");
                Assert.That(turns.Select(t => t.Crew), Has.None.SameAs(_tove));
                Assert.That(turns.Select(t => t.Line.Text), Has.None.Contains("{target}"));
            }
        }

        [Test]
        public void RepliesRespectConditions()
        {
            for (int seed = 1; seed < 30; seed++)
            {
                var turns = Director(seed).Plan("react.land_sighted", Crew(_ama, _brann, _tove), new LineContext());
                Assert.That(turns.Select(t => t.Line.Text), Has.None.EqualTo("I'll mark it."), "only a navigator marks the chart");
            }
        }

        [Test]
        public void ChancesDecideWhoAnswersUnlessForced()
        {
            var lib = LineLibrary.Parse("[react.x.reply]\n@chance 10%\n@max 9\n@cooldown 0s\nA.\nB.\nC.\nD.\nE.\nF.");
            var crew = Crew(_ama, _brann, _tove, _mire, _fo);
            int replies = 0;
            for (int seed = 1; seed <= 200; seed++)
            {
                var d = new ChatterDirector(() => lib, new LinePicker(lib, new SystemRandom(seed), new ManualClock()), new SystemRandom(seed));
                replies += d.Plan("react.x", crew, null).Count;
            }
            double perCrewman = replies / (200.0 * crew.Count);
            Assert.That(perCrewman, Is.EqualTo(0.09).Within(0.03), "10% × charisma 3 (0.9)");

            var forced = new ChatterDirector(() => lib, new LinePicker(lib, new SystemRandom(1), new ManualClock()), new SystemRandom(1)) { Force = true };
            Assert.That(forced.Plan("react.x", crew, null).Count, Is.EqualTo(5), "forced: everyone");
        }

        [Test]
        public void UnknownEventsPlanNothing()
        {
            Assert.That(Director().Plan("react.nothing", Crew(_ama), null), Is.Empty);
            Assert.That(Director().Plan("react.land_sighted", null, null), Is.Empty);
        }
    }
}
