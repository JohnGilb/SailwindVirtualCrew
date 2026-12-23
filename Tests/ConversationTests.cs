using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew speech, phase 8: line ids, conversations between idle crew, and the look-at focus.</summary>
    [TestFixture]
    public class ConversationTests
    {
        private const string Lines = @"
[chat.weather]
@cooldown 0s
Grey sky, {target}. #grey

[chat.weather.reply]
@cooldown 0s
@delay 1-2s
(answers=grey) Rain by noon, mark me. #rain
(answers=rain) You said that yesterday.
Aye.

[chat.food]
@cooldown 0s
(role=lookout) Is it fish again?
";

        private static Crewman Make(string name, ShipRole role) =>
            new Crewman(name, role, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, id: name.ToLowerInvariant());

        private readonly Crewman _ama = Make("Ama", ShipRole.Lookout);
        private readonly Crewman _brann = Make("Brann", ShipRole.Deckhand);

        private static LineLibrary Lib(string text = Lines)
        {
            var lib = LineLibrary.Parse(text);
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            return lib;
        }

        private static CrewConversation Chat(LineLibrary lib, int seed = 1) =>
            new CrewConversation(() => lib, new LinePicker(lib, new SystemRandom(seed), new ManualClock()), new SystemRandom(seed));

        [Test]
        public void ALineIdIsTakenOffTheText()
        {
            var lib = Lib();
            var line = lib.Section("chat.weather").Lines[0];
            Assert.That(line.Id, Is.EqualTo("grey"));
            Assert.That(line.Parts[0], Is.EqualTo("Grey sky, {target}."));
            Assert.That(lib.Section("chat.weather.reply").Lines[2].Id, Is.Null);
        }

        [Test]
        public void AHashInsideTheWordsIsNotAnId()
        {
            var lib = Lib("[ack]\nNumber #1 crew!\nTwo#three\nAye. #a_1");
            var lines = lib.Section("ack").Lines;
            Assert.That(lines[0].Parts[0], Is.EqualTo("Number #1 crew!"), "an id is the last word, so this '#1' is text");
            Assert.That(lines[0].Id, Is.Null);
            Assert.That(lines[1].Id, Is.Null);
            Assert.That(lines[2].Id, Is.EqualTo("a_1"));
        }

        [Test]
        public void AContinuationCanCarryTheId()
        {
            var lib = Lib("[ack]\nAye.\n+ On it. #on_it");
            var line = lib.Section("ack").Lines[0];
            Assert.That(line.Id, Is.EqualTo("on_it"));
            Assert.That(line.Parts, Is.EqualTo(new[] { "Aye.", "On it." }));
        }

        [Test]
        public void TwoIdsOnOneLineWarn()
        {
            var lib = LineLibrary.Parse("[ack]\nAye. #one\n+ On it. #two");
            Assert.That(lib.Warnings.Count, Is.EqualTo(1));
            Assert.That(lib.Section("ack").Lines[0].Id, Is.EqualTo("one"));
        }

        [Test]
        public void RepliesFollowTheIds()
        {
            var lib = Lib();
            var turns = Chat(lib).Plan(new ReactionCandidate(_brann, false), new ReactionCandidate(_ama, true), new LineContext(), "chat.weather");
            Assert.That(turns.Select(t => t.Line.Text), Is.EqualTo(new[]
            {
                "Grey sky, Ama.", "Rain by noon, mark me.", "You said that yesterday.",
            }));
            Assert.That(turns.Select(t => t.Crew.Name), Is.EqualTo(new[] { "Brann", "Ama", "Brann" }), "they take turns");
            Assert.That(turns[0].Pause, Is.EqualTo(0));
            Assert.That(turns.Skip(1).All(t => t.Pause >= 1 && t.Pause <= 2), "the reply section's @delay");
            Assert.That(turns[1].Key, Is.EqualTo("chat.weather.reply"));
        }

        [Test]
        public void TheFirstAnswerFallsBackToAGeneralReply()
        {
            var lib = Lib(@"
[chat.sea]
Calm today. #calm
[chat.sea.reply]
(answers=storm) Hold on!
Aye.
");
            var turns = Chat(lib).Plan(new ReactionCandidate(_brann, false), new ReactionCandidate(_ama, true), new LineContext(), "chat.sea");
            Assert.That(turns.Select(t => t.Line.Text), Is.EqualTo(new[] { "Calm today.", "Aye." }), "the general line, then no id to follow");
        }

        [Test]
        public void ALaterTurnNeedsAnAnsweringLine()
        {
            var lib = Lib(@"
[chat.sea]
Calm today. #calm
[chat.sea.reply]
(answers=calm) Too calm. #too
Aye.
");
            var turns = Chat(lib).Plan(new ReactionCandidate(_brann, false), new ReactionCandidate(_ama, true), new LineContext(), "chat.sea");
            Assert.That(turns.Select(t => t.Line.Text), Is.EqualTo(new[] { "Calm today.", "Too calm." }),
                "nothing answers #too, and a general 'Aye.' only ever answers the opener");
        }

        [Test]
        public void ARandomTopicMustFitTheOpener()
        {
            var lib = Lib();
            for (int seed = 1; seed < 20; seed++)
            {
                var turns = Chat(lib, seed).Plan(new ReactionCandidate(_brann, false), new ReactionCandidate(_ama, true), new LineContext());
                Assert.That(turns[0].Key, Is.EqualTo("chat.weather"), "only the lookout asks about fish");
            }
            var ama = Chat(lib).Plan(new ReactionCandidate(_ama, true), new ReactionCandidate(_brann, false), new LineContext(), "chat.food");
            Assert.That(ama.Single().Line.Text, Is.EqualTo("Is it fish again?"), "no reply section: a single line");
            Assert.That(CrewConversation.Topics(lib), Is.EqualTo(new[] { "chat.food", "chat.weather" }));
        }

        [Test]
        public void TheListenerIsTheTarget()
        {
            var lib = Lib("[chat.x]\n(target_role=lookout) Seen anything, {target}?\n[chat.x.reply]\nNot a thing, {target}.");
            var turns = Chat(lib).Plan(new ReactionCandidate(_brann, false), new ReactionCandidate(_ama, true), new LineContext(), "chat.x");
            Assert.That(turns.Select(t => t.Line.Text), Is.EqualTo(new[] { "Seen anything, Ama?", "Not a thing, Brann." }));
            Assert.That(Chat(lib).Plan(new ReactionCandidate(_ama, true), new ReactionCandidate(_brann, false), new LineContext(), "chat.x"), Is.Empty);
        }

        [Test]
        public void MaxTurnsCapsTheExchange()
        {
            var turns = Chat(Lib()).Plan(new ReactionCandidate(_brann, false), new ReactionCandidate(_ama, true), new LineContext(), "chat.weather", maxTurns: 2);
            Assert.That(turns.Count, Is.EqualTo(2));
        }

        // ------------------------------------------------------------------ look focus

        [Test]
        public void AGazeFiresAfterTwoSecondsOnce()
        {
            var f = new LookFocus();
            Assert.That(f.Update("ama", 0.0), Is.Null);
            Assert.That(f.Update("ama", 1.9), Is.Null);
            Assert.That(f.Update("ama", 2.0), Is.EqualTo("ama"));
            Assert.That(f.Update("ama", 5.0), Is.Null, "once per gaze");
        }

        [Test]
        public void AQuickGlanceAwayKeepsTheGaze()
        {
            var f = new LookFocus();
            f.Update("ama", 0.0);
            f.Update("ama", 1.0);
            f.Update(null, 1.1);
            f.Update(null, 1.2);
            Assert.That(f.Update("ama", 1.3), Is.Null);
            Assert.That(f.Update("ama", 2.1), Is.EqualTo("ama"), "0.2 s away is within the grace");
        }

        [Test]
        public void LookingAwayOrAtSomeoneElseStartsAgain()
        {
            var f = new LookFocus();
            f.Update("ama", 0.0);
            f.Update(null, 1.0);
            f.Update(null, 1.5);
            Assert.That(f.Update("ama", 2.5), Is.Null, "away 0.5 s: a new gaze");
            Assert.That(f.Update("ama", 4.5), Is.EqualTo("ama"));
            f.Update("brann", 5.0);
            Assert.That(f.Update("brann", 7.0), Is.EqualTo("brann"));
        }

        [Test]
        public void EachCrewmanHasACooldown()
        {
            var f = new LookFocus { CooldownSeconds = 60 };
            f.Update("ama", 0);
            Assert.That(f.Update("ama", 2), Is.EqualTo("ama"));
            f.Update(null, 3); f.Update(null, 4);
            f.Update("ama", 10);
            Assert.That(f.Update("ama", 12), Is.Null, "asked 10 s ago");
            f.Update(null, 13); f.Update(null, 14);
            f.Update("ama", 70);
            Assert.That(f.Update("ama", 72), Is.EqualTo("ama"));
        }

        [Test]
        public void AHailAnswersAtOnceAndOnlyOncePerGaze()
        {
            var f = new LookFocus { CooldownSeconds = 60 };
            f.Update("ama", 0);
            Assert.That(f.Update("ama", 2), Is.EqualTo("ama"));
            Assert.That(f.Hail("ama", 3), Is.EqualTo("ama"), "no wait and no cooldown");
            Assert.That(f.Update("ama", 6), Is.Null, "the dwell doesn't fire again on the same gaze");
            f.Update(null, 7); f.Update(null, 8);
            f.Update("ama", 10);
            Assert.That(f.Update("ama", 12), Is.Null, "the hail starts the cooldown");
            Assert.That(f.Hail("brann", 13), Is.EqualTo("brann"), "the gaze moves to whoever was hailed");
            Assert.That(f.Target, Is.EqualTo("brann"));
        }

        [Test]
        public void TheMostPressingStatusWins()
        {
            Assert.That(LookFocus.Status(true, true, true), Is.EqualTo("exhausted"));
            Assert.That(LookFocus.Status(false, true, true), Is.EqualTo("tired"));
            Assert.That(LookFocus.Status(false, false, true), Is.EqualTo("working"));
            Assert.That(LookFocus.Status(false, false, false), Is.EqualTo("idle"));
            Assert.That(LookFocus.Fatigue(false, false), Is.EqualTo("rested"));
        }

        [Test]
        public void LinesCanAskWhatEachIsDoingInDowntime()
        {
            var lib = Lib("[chat.dice]\n(activity=dice.play) Your throw, {target}. #throw\n"
                + "[chat.dice.reply]\n(answers=throw, activity=dice.play) Sixes!\n(answers=throw, target_activity=dice.play, !activity) Just watching.");
            ReactionCandidate Who(Crewman c, string doing) =>
                new ReactionCandidate(c, false, doing != null ? new LineContext().Set("activity", doing) : null);

            Assert.That(Chat(lib).Plan(Who(_ama, null), Who(_brann, "dice.play"), new LineContext()), Is.Empty, "the opener isn't playing");
            var both = Chat(lib).Plan(Who(_ama, "dice.play"), Who(_brann, "dice.play"), new LineContext());
            Assert.That(both.Select(t => t.Line.Text), Is.EqualTo(new[] { "Your throw, Brann.", "Sixes!" }));
            var watched = Chat(lib).Plan(Who(_ama, "dice.play"), Who(_brann, null), new LineContext());
            Assert.That(watched.Select(t => t.Line.Text), Is.EqualTo(new[] { "Your throw, Brann.", "Just watching." }));
        }

        // ------------------------------------------------------------------ shipped lines

        [Test]
        public void EveryShippedIdIsAnsweredAndEveryAnswerHasAnId()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(RepoRoot(), "Lines"));
            var topics = CrewConversation.Topics(lib);
            Assert.That(topics.Count, Is.GreaterThanOrEqualTo(4), "a few topics ship");
            foreach (var topic in topics)
            {
                var reply = lib.Section(topic + CrewConversation.ReplySuffix);
                var ids = new HashSet<string>(lib.Section(topic).Lines.Concat(reply?.Lines ?? new List<LineEntry>())
                    .Where(l => l.Id != null).Select(l => l.Id));
                var answered = new HashSet<string>((reply?.Lines ?? new List<LineEntry>())
                    .SelectMany(l => l.Conditions).Where(c => c.Key == "answers").Select(c => c.Value));
                foreach (var id in answered)
                    Assert.That(ids, Does.Contain(id), topic + ": (answers=" + id + ") names a line that exists");
                foreach (var id in ids)
                    Assert.That(answered, Does.Contain(id), topic + ": #" + id + " has an answer");
            }
            Assert.That(lib.Section("look.status"), Is.Not.Null);
            foreach (var status in new[] { "exhausted", "tired", "working", "idle" })
                Assert.That(lib.Section("look.status").Lines.Any(l => l.Conditions.Any(c => c.Key == "status" && c.Value == status)),
                    "look.status has a line for " + status);
        }

        private static string RepoRoot()
        {
            var dir = new System.IO.DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "SailwindVirtualCrew.csproj")))
                dir = dir.Parent;
            return dir.FullName;
        }
    }
}
