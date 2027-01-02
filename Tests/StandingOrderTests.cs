using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Standing orders and the first officer's schedule as core services (architecture step 6).</summary>
    [TestFixture]
    public class StandingOrderBookTests
    {
        private const string All = StandingOrderBook.AllSailsId, Jib = "dual:Jib", Square = "dual:Square", Simple = StandingOrderSail.OneSheet;
        private const StandingOrderWindState Close = StandingOrderWindState.PortClose, Beam = StandingOrderWindState.PortBeam;

        private sealed class Group : IStandingOrderGroup
        {
            public readonly HashSet<string> Sails;
            public Group(string id, params string[] sails) { Id = id; Sails = new HashSet<string>(sails); }
            public string Id { get; }
            public int Size => Sails.Count;
            public bool HasMember(string sailId) => Sails.Contains(sailId);
        }

        private List<StandingOrderConditionSaveData> _orders;
        private List<Group> _groups;
        private List<StandingOrderSail> _aboard;
        private StandingOrderBook _book;

        [SetUp]
        public void SetUp()
        {
            _orders = new List<StandingOrderConditionSaveData>();
            _groups = new List<Group>();
            _aboard = new List<StandingOrderSail>();
            _book = new StandingOrderBook(() => _orders, () => _groups, () => _aboard);
        }

        private static StandingOrderSail Sail(string id, string kind = Simple) => new StandingOrderSail(id, kind);
        private static StandingOrderTargets Halyard(float h) => new StandingOrderTargets { HasHalyard = true, Halyard = h };
        private static StandingOrderTargets Sheet(float s) => new StandingOrderTargets { HasSimpleSheet = true, SimpleSheet = s };
        private static StandingOrderTargets Sheets(float port, float starboard, float? halyard = null) => new StandingOrderTargets
        {
            HasHalyard = halyard.HasValue, Halyard = halyard ?? 0f,
            HasPortSheet = true, PortSheet = port, HasStarboardSheet = true, StarboardSheet = starboard
        };
        private static KeyValuePair<StandingOrderSail, StandingOrderTargets> Now(StandingOrderSail sail, StandingOrderTargets t) =>
            new KeyValuePair<StandingOrderSail, StandingOrderTargets>(sail, t);

        private string Orders(StandingOrderWindState state, StandingOrderSail sail) => _book.TryGet(state, sail, out var t) ? Text(t) : "";

        private static string Text(StandingOrderTargets t) => string.Join(" ", new[]
        {
            t.HasHalyard ? "H" + N(t.Halyard) : null, t.HasSimpleSheet ? "S" + N(t.SimpleSheet) : null,
            t.HasPortSheet ? "P" + N(t.PortSheet) : null, t.HasStarboardSheet ? "B" + N(t.StarboardSheet) : null,
            t.HasPitch ? "Y" + N(t.Pitch) : null, t.HasDipSide ? "D" + t.DipSide : null
        }.Where(x => x != null));
        private static string N(float v) => System.Math.Round(v * 100).ToString();

        [Test]
        public void WakeCaptainIsKeptWithoutOrdersAndOnlyForHeel()
        {
            _book.SetWakesCaptain(StandingOrderWindState.HeelAbove30, true);
            Assert.That(_book.WakesCaptain(StandingOrderWindState.HeelAbove30), Is.True);
            Assert.That(_book.WakesCaptain(StandingOrderWindState.HeelAbove20), Is.False);
            _book.Set(StandingOrderWindState.HeelAbove30, All, Halyard(0f));
            _book.Clear(StandingOrderWindState.HeelAbove30, All);
            Assert.That(_book.WakesCaptain(StandingOrderWindState.HeelAbove30), Is.True, "clearing the sails leaves it");
            _book.SetWakesCaptain(StandingOrderWindState.HeelAbove30, false);
            Assert.That(_orders, Is.Empty, "nothing left to save");

            _book.SetWakesCaptain(StandingOrderWindState.WaterAbove30, true);
            _book.SetWakesCaptain(StandingOrderWindState.PortBeam, true);
            Assert.That(_orders, Is.Empty);
        }

        [Test]
        public void SavesClampedTargetsAndDropsEmptyConditions()
        {
            _book.Set(Beam, All, Halyard(1.7f));
            Assert.That(Orders(Beam, Sail("main")), Is.EqualTo("H100"));
            Assert.That(Orders(StandingOrderWindState.PortRun, Sail("main")), Is.Empty);
            _book.Clear(Beam, All);
            Assert.That(_orders, Is.Empty, "the empty condition goes");
            _book.Set(StandingOrderWindState.None, All, Halyard(1f));
            Assert.That(_orders, Is.Empty, "no orders for no state");
        }

        [Test]
        public void ASailIsUnderItsGroupsOrdersAsSoonAsItIsInIt()
        {
            var jibs = new Group("jibs", "fore");
            _groups.Add(jibs);
            _book.Set(Close, "jibs", Sheets(1f, 0f, 1f), Jib);
            Assert.That(Orders(Close, Sail("fore", Jib)), Is.EqualTo("H100 P100 B0"));
            Assert.That(Orders(Close, Sail("new", Jib)), Is.Empty);

            jibs.Sails.Add("new");
            Assert.That(Orders(Close, Sail("new", Jib)), Is.EqualTo("H100 P100 B0"));
            jibs.Sails.Add("spanker");
            Assert.That(Orders(Close, Sail("spanker")), Is.EqualTo("H100"), "another rig: no jib's sheets");
            jibs.Sails.Add("topsail");
            Assert.That(Orders(Close, Sail("topsail", Square)), Is.EqualTo("H100"));

            // Every sail replaced: the orders wait for the new ones.
            foreach (string id in jibs.Sails.ToList())
            {
                jibs.Sails.Remove(id);
                _book.RemoveSail("jibs", id);
            }
            Assert.That(Orders(Close, Sail("fore", Jib)), Is.Empty);
            jibs.Sails.Add("clone");
            Assert.That(Orders(Close, Sail("clone", Jib)), Is.EqualTo("H100 P100 B0"));

            _book.ClearGroup("jibs");
            Assert.That(_orders, Is.Empty);
        }

        [Test]
        public void TheSmallerGroupCountsAndAllSailsGivesWay()
        {
            _groups.Add(new Group("jibs", "fore", "aft"));
            _groups.Add(new Group("front", "fore", "aft", "main"));
            _book.Set(Close, "jibs", Halyard(0.25f));
            _book.Set(Close, "front", new StandingOrderTargets { HasHalyard = true, Halyard = 0.5f, HasSimpleSheet = true, SimpleSheet = 0.75f });
            _book.Set(Close, All, new StandingOrderTargets { HasHalyard = true, Halyard = 1f, HasPitch = true, Pitch = 0.5f });
            Assert.That(Orders(Close, Sail("fore")), Is.EqualTo("H25 S75 Y50"), "each setting from the smallest group that has it");
            Assert.That(Orders(Close, Sail("main")), Is.EqualTo("H50 S75 Y50"));
            Assert.That(Orders(Close, Sail("mizzen")), Is.EqualTo("H100 Y50"));
            _book.Clear(Close, "jibs");
            Assert.That(Orders(Close, Sail("fore")), Is.EqualTo("H50 S75 Y50"));
        }

        [Test]
        public void AsNowKeepsWhatTheSailsShareForTheGroupAndTheRestForEach()
        {
            _groups.Add(new Group("g", "a", "b", "c", "stowed"));
            StandingOrderSail a = Sail("a", Jib), b = Sail("b", Jib), c = Sail("c");
            _book.Set(Close, "g", Halyard(0.5f));
            _book.SetEach(Close, "g", new[] { Now(a, Sheets(1f, 0f, 1f)), Now(b, Sheets(1f, 0f, 1f)), Now(c, Sheet(0.3f)), Now(Sail("stowed", null), null) });
            Assert.That(Orders(Close, a), Is.EqualTo("H100 P100 B0"));
            Assert.That(Orders(Close, c), Is.EqualTo("H50 S30"), "what wasn't read stays");
            Assert.That(Orders(Close, Sail("stowed", Jib)), Is.EqualTo("H50"), "as does a sail that wasn't there");

            _groups[0].Sails.Add("new");
            Assert.That(Orders(Close, Sail("new", Jib)), Is.EqualTo("H100 P100 B0"), "what the sails like it agree on");
            Assert.That(Orders(Close, Sail("new", Square)), Is.Empty, "no halyard all have, and no square to go by");

            _book.Set(Close, "g", Halyard(0.25f));
            Assert.That(Orders(Close, a), Is.EqualTo("H25 P100 B0"), "a group order replaces each sail's own");
            Assert.That(Orders(Close, c), Is.EqualTo("H25 S30"));

            _book.SetEach(Beam, "g", new[] { Now(a, Sheets(1f, 0f, 1f)), Now(b, Sheets(1f, 0f, 1f)) });
            Assert.That(_book.TryGetGroup(Beam, "g", out var shared, out var own) && shared.hasPortSheet, Is.True);
            Assert.That(own, Is.Empty, "all alike: the group's orders");
        }

        [Test]
        public void TheLastSailWithItsOwnOrdersLeavesThemToTheGroup()
        {
            _groups.Add(new Group("g", "a", "b"));
            _book.SetEach(Close, "g", new[] { Now(Sail("a"), Sheet(0.3f)), Now(Sail("b"), Sheet(0.6f)) });
            Assert.That(Orders(Close, Sail("new")), Is.Empty);
            _groups[0].Sails.Add("new");
            Assert.That(Orders(Close, Sail("new")), Is.Empty, "they differ");
            _book.RemoveSail("g", "a");
            Assert.That(Orders(Close, Sail("new")), Is.EqualTo("S60"));
            _book.RemoveSail("g", "b");
            Assert.That(Orders(Close, Sail("new")), Is.EqualTo("S60"), "its replacement takes them up");
        }

        [Test]
        public void MirroringSwapsTwoSheetSailsAndReplacesTheStarboardOrders()
        {
            _groups.Add(new Group("g", "main", "jib"));
            StandingOrderSail main = Sail("main", Jib), jib = Sail("jib");
            _book.SetEach(Close, "g", new[] { Now(main, Sheets(0.2f, 0.9f)), Now(jib, Sheet(0.4f)) });
            _book.Set(StandingOrderWindState.StbdRun, All, Halyard(1f));
            _book.MirrorPortToStarboard();

            Assert.That(Orders(StandingOrderWindState.StbdClose, main), Is.EqualTo("P90 B20"));
            Assert.That(Orders(StandingOrderWindState.StbdClose, jib), Is.EqualTo("S40"));
            Assert.That(Orders(Close, main), Is.EqualTo("P20 B90"));
            Assert.That(Orders(StandingOrderWindState.StbdRun, main), Is.Empty, "no port run orders: starboard run cleared");
        }

        // ------------------------------------------------------------------ saves up to 0.4.8, by sail

        private void SaveOld(StandingOrderWindState state, string sailId, StandingOrderTargets targets)
        {
            var condition = _orders.FirstOrDefault(c => c.windState == state);
            if (condition == null)
                _orders.Add(condition = new StandingOrderConditionSaveData { windState = state });
            var saved = new StandingOrderSailSaveData { sailIdentifier = sailId };
            targets.ApplyTo(saved);
            condition.sails.Add(saved);
        }

        [Test]
        public void AnOlderSavesOrdersGoToTheGroupsThatShareThem()
        {
            _groups.Add(new Group("jibs", "a", "b"));
            StandingOrderSail a = Sail("a", Jib), b = Sail("b", Jib), main = Sail("main");
            SaveOld(Close, "a", Sheets(1f, 0f, 1f));
            SaveOld(Close, "b", Sheets(1f, 0f, 1f));
            SaveOld(Close, "main", new StandingOrderTargets { HasHalyard = true, Halyard = 1f, HasSimpleSheet = true, SimpleSheet = 0.25f });

            Assert.That(Orders(Close, a), Is.Empty, "her sails aren't known yet");
            Assert.That(_orders[0].sails.Count, Is.EqualTo(3), "so the save is left alone");
            _aboard.AddRange(new[] { a, b, main });

            Assert.That(Orders(Close, a), Is.EqualTo("H100 P100 B0"));
            Assert.That(Orders(Close, main), Is.EqualTo("H100 S25"));
            Assert.That(_orders[0].sails, Is.Empty);
            Assert.That(_book.TryGetGroup(Close, All, out var all, out _) && all.hasHalyard && !all.hasPortSheet, Is.True, "set for every sail");
            Assert.That(_book.TryGetGroup(Close, "jibs", out var jibs, out var own) && jibs.hasPortSheet && own.Count == 0, Is.True);
            _groups[0].Sails.Add("new");
            Assert.That(Orders(Close, Sail("new", Jib)), Is.EqualTo("H100 P100 B0"));
        }

        [Test]
        public void EverySailKeepsExactlyTheOrdersOfAnOlderSave([Range(1, 400)] int seed)
        {
            var random = new System.Random(seed);
            float Step() => random.Next(random.Next(2) == 0 ? 2 : 5) / 4f;
            bool Often() => random.Next(4) > 0;
            var sails = Enumerable.Range(0, random.Next(1, 8)).Select(i => Sail("s" + i, new[] { Simple, Jib, Square }[random.Next(3)])).ToList();
            for (int g = random.Next(4); g > 0; g--)
                _groups.Add(new Group("g" + g, sails.Where(_ => random.Next(2) == 0).Select(s => s.Id).ToArray()));
            var expected = new Dictionary<string, string>();
            foreach (var sail in sails)
            {
                var t = new StandingOrderTargets();
                if (Often()) { t.HasHalyard = true; t.Halyard = Step(); }
                if (Often() && sail.SheetKind == Simple) { t.HasSimpleSheet = true; t.SimpleSheet = Step(); }
                if (Often() && sail.SheetKind != Simple) { t.HasPortSheet = t.HasStarboardSheet = true; t.PortSheet = Step(); t.StarboardSheet = Step(); }
                if (t.HasAny) SaveOld(Close, sail.Id, t);
                expected[sail.Id] = Text(t);
            }
            _aboard.AddRange(sails.Where(_ => random.Next(8) > 0)); // one may be gone
            if (_aboard.Count == 0) _aboard.AddRange(sails);
            // One that is gone and had no orders is like any new sail if she gets it back.
            foreach (var sail in sails.Where(s => _aboard.Contains(s) || expected[s.Id] != ""))
                Assert.That(Orders(Close, sail), Is.EqualTo(expected[sail.Id]), sail.Id + " " + sail.SheetKind);
        }

        [Test]
        public void APresentSettingSavesAsTheStepTheCrewWereSentTo()
        {
            Assert.That(StandingOrderTargets.FromPresent(0.988f), Is.EqualTo(1f));
            Assert.That(StandingOrderTargets.FromPresent(0.49f), Is.EqualTo(0.5f));
            Assert.That(StandingOrderTargets.FromPresent(0.31f), Is.EqualTo(0.31f), "between steps: as it is");
            Assert.That(StandingOrderTargets.FromPresent(-0.2f), Is.EqualTo(0f));
        }

        [Test]
        public void ADippedYardIsSavedSharedAndMirroredToTheOtherSideOfTheMast()
        {
            var order = new StandingOrderTargets { HasDipSide = true, DipSide = -1 };
            Assert.That(order.HasAny, Is.True);
            _book.Set(Close, All, order);
            Assert.That(_book.TryGet(Close, Sail("lateen"), out var saved) && saved.HasDipSide, Is.True);
            Assert.That(saved.DipSide, Is.EqualTo(-1));

            _book.MirrorPortToStarboard();
            Assert.That(_book.TryGet(StandingOrderWindState.StbdClose, Sail("lateen"), out var mirrored), Is.True);
            Assert.That((mirrored.HasDipSide, mirrored.DipSide), Is.EqualTo((true, 1)));

            Assert.That(saved.SharedWith(mirrored).HasDipSide, Is.False, "different sides");
            Assert.That(saved.Except(order).HasAny, Is.False);
            var added = new StandingOrderTargets();
            added.Add(saved);
            Assert.That((added.HasDipSide, added.DipSide), Is.EqualTo((true, -1)));
        }

        [Test]
        public void NoVesselMeansNoOrders()
        {
            var none = new StandingOrderBook(() => null);
            none.Set(Beam, All, Halyard(1f));
            Assert.That(none.TryGet(Beam, Sail("main"), out _), Is.False);
            Assert.DoesNotThrow(() => { none.MirrorPortToStarboard(); none.ClearGroup(All); none.RemoveSail(All, "main"); });
        }

        [Test]
        public void WindStatesClassifyByApparentAngle()
        {
            Assert.That(StandingOrderStates.Classify(5f), Is.EqualTo(StandingOrderWindState.None));
            Assert.That(StandingOrderStates.Classify(-45f), Is.EqualTo(StandingOrderWindState.PortClose));
            Assert.That(StandingOrderStates.Classify(90f), Is.EqualTo(StandingOrderWindState.StbdBeam));
            Assert.That(StandingOrderStates.Classify(-150f), Is.EqualTo(StandingOrderWindState.PortBroad));
            Assert.That(StandingOrderStates.Classify(170f), Is.EqualTo(StandingOrderWindState.StbdRun));
        }
    }

    [TestFixture]
    public class StandingOrderDirectorTests
    {
        private StandingOrderDirector _d;
        [SetUp] public void SetUp() => _d = new StandingOrderDirector();

        private List<StandingOrderWindState> Wind(float hours, float angle) => _d.Tick(hours, angle, null, null);

        [Test]
        public void IssuesOnSettlingIntoANewStateAndDelaysGoingBack()
        {
            Assert.That(Wind(0f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }), "first state: at once");
            Assert.That(Wind(0.1f, 95f), Is.Empty, "same state");
            Assert.That(Wind(0.2f, 140f), Is.EqualTo(new[] { StandingOrderWindState.StbdBroad }));
            Assert.That(Wind(0.3f, 90f), Is.Empty, "back to the previous state: wait");
            Assert.That(Wind(1.0f, 90f), Is.Empty);
            Assert.That(Wind(1.31f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }), "an hour later");
            Assert.That(Wind(1.4f, 5f), Is.Empty, "dead ahead is no state");
            Assert.That(Wind(1.5f, -45f), Is.EqualTo(new[] { StandingOrderWindState.PortClose }), "a third state: at once");
        }

        [Test]
        public void ReturningToTheIssuedStateCancelsAPendingReturn()
        {
            Wind(0f, 90f);
            Wind(0.1f, 140f);
            Wind(0.2f, 90f);   // pending return to beam
            Wind(0.3f, 140f);  // back on broad: pending cleared
            Assert.That(Wind(0.4f, 90f), Is.Empty, "the delay starts again");
            Assert.That(Wind(1.3f, 90f), Is.Empty);
            Assert.That(Wind(1.41f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }));
        }

        [Test]
        public void TriggersFireAfterThreeReadingsOnceAndRearmBelowTheMargin()
        {
            Assert.That(_d.Tick(0f, null, null, 35f), Is.Empty);
            Assert.That(_d.Tick(0f, null, null, 35f), Is.Empty);
            Assert.That(_d.Tick(0f, null, null, 35f), Is.EqualTo(new[] { StandingOrderWindState.WaterAbove30 }));
            Assert.That(_d.Tick(0f, null, null, 40f), Is.Empty, "fired once");
            _d.Tick(0f, null, null, 27f);   // not below 25: still fired
            Assert.That(Enumerable.Range(0, 3).SelectMany(_ => _d.Tick(0f, null, null, 35f)), Is.Empty);
            _d.Tick(0f, null, null, 24f);   // re-armed
            Assert.That(Enumerable.Range(0, 3).SelectMany(_ => _d.Tick(0f, null, null, 35f)), Is.EqualTo(new[] { StandingOrderWindState.WaterAbove30 }));
        }

        [Test]
        public void AReadingAtOrBelowTheThresholdRestartsTheCount()
        {
            _d.Tick(0f, null, null, 35f);
            _d.Tick(0f, null, null, 35f);
            _d.Tick(0f, null, null, 30f);
            Assert.That(_d.Tick(0f, null, null, 35f), Is.Empty);
        }

        [Test]
        public void SteepHeelSuppressesTheGentlerTrigger()
        {
            var fired = Enumerable.Range(0, 3).SelectMany(_ => _d.Tick(0f, null, 45f, null)).ToList();
            Assert.That(fired, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }), "heel 20 counts as fired with it");
            // The last reading, the one that fired, names what it stood in for.
            Assert.That(_d.Superseded, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30, StandingOrderWindState.HeelAbove20 }));
            Assert.That(Enumerable.Range(0, 5).SelectMany(_ => _d.Tick(0f, null, 25f, null)), Is.Empty);
        }

        private List<StandingOrderWindState> Heel(float degrees, int readings = 3) =>
            Enumerable.Range(0, readings).SelectMany(_ => _d.Tick(0f, null, degrees, null)).ToList();

        [Test]
        public void HeelTriggersFireInTurnAsSheHeelsFurther()
        {
            Assert.That(Heel(25f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove20 }));
            Assert.That(_d.Superseded, Is.Empty);
            Assert.That(Heel(35f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30 }));
            Assert.That(_d.Superseded, Is.Empty, "heel 20 had fired already");
            Assert.That(Heel(45f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }));
            Assert.That(Heel(33f), Is.Empty, "heel 40 re-arms, the others stay fired");
            Assert.That(Heel(45f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove40 }));
            Heel(24f);
            Assert.That(Heel(35f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30 }), "heel 30 re-armed below 25");
        }

        [Test]
        public void HeelThirtyStandsInForTwenty()
        {
            Assert.That(Heel(35f), Is.EqualTo(new[] { StandingOrderWindState.HeelAbove30 }));
            Assert.That(_d.Superseded, Is.EqualTo(new[] { StandingOrderWindState.HeelAbove20 }));
            Assert.That(Heel(35f, 1), Is.Empty);
            Assert.That(_d.Superseded, Is.Empty, "only on the reading that fired");
        }

        [Test]
        public void TriggersComeBeforeTheWindAndResetForgets()
        {
            _d.Tick(0f, 90f, null, 35f);
            _d.Tick(0f, 90f, null, 35f);
            Assert.That(_d.Tick(0f, 90f, null, 35f), Is.EqualTo(new[] { StandingOrderWindState.WaterAbove30 }));
            _d.Reset();
            Assert.That(_d.LastIssued, Is.EqualTo(StandingOrderWindState.None));
            Assert.That(_d.Tick(0f, 90f, null, null), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }));
        }

        private StandingOrderWindState? Deploy(float unroll)
        {
            var issued = _d.TickDeploys(new[] { new KeyValuePair<object, float>("main", unroll) });
            return issued.Count == 0 ? (StandingOrderWindState?)null : issued.Single().Value;
        }

        [Test]
        public void ADeployingSailTakesTheHeadingsOrdersOnce()
        {
            Wind(0f, 90f);
            Assert.That(Deploy(1f), Is.Null, "already set at the first reading");
            Assert.That(Deploy(0f), Is.Null, "reefing");
            Wind(0.1f, 140f);
            Assert.That(Deploy(0.02f), Is.Null, "still reefed");
            Assert.That(Deploy(0.1f), Is.EqualTo(StandingOrderWindState.StbdBroad));
            Assert.That(Deploy(0.6f), Is.Null, "once");
            Deploy(0f);
            Wind(0.2f, 5f);
            Assert.That(Deploy(0.5f), Is.EqualTo(StandingOrderWindState.StbdBroad), "dead ahead: the last heading issued");
            _d.Reset();
            Assert.That(Deploy(0.5f), Is.Null);
        }

        [Test]
        public void ASailDeployedDuringAReturnDelayFollowsTheWindBack()
        {
            Wind(0f, 90f);
            Wind(0.1f, 140f);
            Deploy(0f);
            Wind(0.2f, 90f);   // pending return to beam
            Assert.That(Deploy(0.5f), Is.EqualTo(StandingOrderWindState.StbdBeam), "the heading she is on");
            Wind(0.3f, 140f);  // the other sails still have broad's orders
            Assert.That(Deploy(0.5f), Is.EqualTo(StandingOrderWindState.StbdBroad));
            Assert.That(Deploy(0.5f), Is.Null);

            Deploy(0f);
            Wind(0.4f, 90f);
            Deploy(0.5f);
            Assert.That(Wind(1.5f, 90f), Is.EqualTo(new[] { StandingOrderWindState.StbdBeam }));
            Assert.That(Deploy(0.5f), Is.Null, "issued to every set sail");
        }

        [Test]
        public void OnlyOrdersThatSetTheSailDeployIt()
        {
            Assert.That(new StandingOrderTargets { HasHalyard = true, Halyard = 0.5f }.DeploysSail, Is.True);
            Assert.That(new StandingOrderTargets { HasHalyard = true, Halyard = 0f }.DeploysSail, Is.False);
            Assert.That(new StandingOrderTargets { HasSimpleSheet = true, SimpleSheet = 1f }.DeploysSail, Is.False);
        }
    }

    [TestFixture]
    public class FirstOfficerScheduleTests
    {
        [Test]
        public void TimedOrdersFireWhenTheirHourPasses()
        {
            var s = new FirstOfficerSchedule();
            Assert.That(s.Advance(11.9f, 11.9f, false), Is.Empty, "the first sample is the baseline");
            Assert.That(s.Advance(12.1f, 12.1f, false), Is.EqualTo(new[] { FirstOfficerOrder.NoonReading, FirstOfficerOrder.ChipLogReading }));
            Assert.That(s.Advance(14.5f, 14.5f, false), Is.EqualTo(new[] { FirstOfficerOrder.NavigatorToBed, FirstOfficerOrder.ChipLogReading }));
            Assert.That(s.Advance(23.9f, 23.9f, false), Is.EqualTo(new[] { FirstOfficerOrder.WakeNavigator, FirstOfficerOrder.ChipLogReading }), "20:00");
            Assert.That(s.Advance(0.2f, 24.2f, false), Is.EqualTo(new[] { FirstOfficerOrder.MidnightReading, FirstOfficerOrder.ChipLogReading }));
        }

        [Test]
        public void LongitudeDriftWithTheClockStoppedOrdersNothing()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(9.3349f, 100f, false);
            for (int i = 0; i < 20; i++)
            {
                Assert.That(s.Advance(9.3348f, 100f, false), Is.Empty, "a hair back is not a day going round");
                Assert.That(s.Advance(9.3350f, 100f, false), Is.Empty);
            }
        }

        [Test]
        public void ChipLogReadingEachWholeHour()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7.2f, 7.2f, false);
            Assert.That(s.Advance(7.9f, 7.9f, false), Is.Empty, "no hour mark passed");
            Assert.That(s.Advance(8.0f, 8.0f, false), Is.EqualTo(new[] { FirstOfficerOrder.ChipLogReading }), "on the hour");
            Assert.That(s.Advance(8.5f, 8.5f, false), Is.Empty);
            Assert.That(s.Advance(10.5f, 10.5f, false), Is.EqualTo(new[] { FirstOfficerOrder.WakeNavigator, FirstOfficerOrder.ChipLogReading }),
                "two hours crossed in one step: one reading");
            Assert.That(s.Advance(23.5f, 23.5f, false).Count(o => o == FirstOfficerOrder.ChipLogReading), Is.EqualTo(1));
            Assert.That(s.Advance(0.5f, 24.5f, false), Does.Contain(FirstOfficerOrder.ChipLogReading), "across midnight");
        }

        [Test]
        public void TrimEveryTwoHoursWhileAllowed()
        {
            var s = new FirstOfficerSchedule(); // local hour held at 07:00: only the trim interval moves
            s.Advance(7f, 8f, true);
            Assert.That(s.Advance(7f, 9.9f, true), Is.Empty);
            Assert.That(s.Advance(7f, 10.05f, true), Does.Contain(FirstOfficerOrder.TrimAllSails));
            Assert.That(s.Advance(7f, 11.5f, false), Is.Empty, "not allowed: the interval restarts");
            Assert.That(s.Advance(7f, 13f, true), Is.Empty);
            Assert.That(s.Advance(7f, 13.6f, true), Does.Contain(FirstOfficerOrder.TrimAllSails));
            s.RestartTrimInterval(14f);
            Assert.That(s.Advance(7f, 15.9f, true), Is.Empty);
        }

        [Test]
        public void ARequestedTrimFiresAtOnceAndOutlastsAHold()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, false);
            s.RequestTrimNow();
            Assert.That(s.Advance(7f, 8.01f, false), Is.Empty, "held (fast time, sleep): waits");
            Assert.That(s.Advance(7f, 8.02f, true, sailsQuiet: false), Is.Empty, "sail work going on: waits");
            Assert.That(s.Advance(7f, 8.03f, true, sailsQuiet: true), Does.Contain(FirstOfficerOrder.TrimAllSails), "at once, not two hours on");
            Assert.That(s.Advance(7f, 8.04f, true), Is.Empty, "once");
            Assert.That(s.Advance(7f, 10.1f, true), Does.Contain(FirstOfficerOrder.TrimAllSails), "then the usual interval");

            var fresh = new FirstOfficerSchedule();   // loaded with auto-trim on: no earlier tick
            fresh.RequestTrimNow();
            Assert.That(fresh.Advance(7f, 8f, true), Does.Contain(FirstOfficerOrder.TrimAllSails));

            var off = new FirstOfficerSchedule();
            off.RequestTrimNow();
            off.RestartTrimInterval(8f);              // switched off again before it fired
            Assert.That(off.Advance(7f, 8.1f, true), Is.Empty);
        }

        [Test]
        public void TheHeelWatchRunsOutAndCanBeOpenedAgain()
        {
            var w = new HeelWatch();
            Assert.That(w.Tick(1f), Is.False, "closed: nothing to end");
            w.Open(2f);
            Assert.That(w.Tick(1f), Is.False);
            Assert.That(w.SecondsLeft, Is.EqualTo(1f));
            Assert.That(w.Tick(1f), Is.True, "ends once");
            Assert.That(w.IsOpen, Is.False);
            Assert.That(w.Tick(1f), Is.False);
            w.Open(2f);
            Assert.That(w.IsOpen, Is.True, "the next round opens another");

            w.Open(0f);
            Assert.That(w.Tick(1000f), Is.False, "no time limit");
            Assert.That(w.IsOpen, Is.True);
            Assert.That(w.SecondsLeft, Is.Null);
        }

        [Test]
        public void DueTrimWaitsForQuietSails()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, true, sailsQuiet: true);
            Assert.That(s.Advance(7f, 10.05f, true, sailsQuiet: false), Is.Empty, "due, but sail work is going on");
            Assert.That(s.TrimPending, Is.True);
            Assert.That(s.Advance(7f, 10.5f, true, sailsQuiet: false), Is.Empty);
            Assert.That(s.Advance(7f, 10.6f, true, sailsQuiet: true), Does.Contain(FirstOfficerOrder.TrimAllSails), "fires once quiet");
            Assert.That(s.TrimPending, Is.False);
            Assert.That(s.Advance(7f, 10.7f, true, sailsQuiet: true), Is.Empty, "and only once");
            // The next interval counts from when the trim fell due (10.05), not from when it fired.
            Assert.That(s.Advance(7f, 12.1f, true, sailsQuiet: true), Does.Contain(FirstOfficerOrder.TrimAllSails));
        }

        [Test]
        public void WisdomSetsWhatTheOfficerNotices()
        {
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(3), Is.EqualTo(0.04f).Within(1e-6f));
            Assert.That(FirstOfficerSchedule.NoticesTrimError(3, 0.03f), Is.False, "Wisdom 3 misses 3%");
            Assert.That(FirstOfficerSchedule.NoticesTrimError(3, 0.05f), Is.True, "but sees 5%");
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(1), Is.EqualTo(0.08f).Within(1e-6f));
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(5), Is.EqualTo(0f));
            Assert.That(FirstOfficerSchedule.TrimNoticeThreshold(7), Is.EqualTo(0f), "never negative");
            Assert.That(FirstOfficerSchedule.NoticesTrimError(5, 0.001f), Is.True, "Wisdom 5 sees any error");
        }

        [Test]
        public void OnlyOneTrimEverWaits()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, true);
            s.Advance(7f, 10.1f, true, sailsQuiet: false);  // due, waiting
            s.Advance(7f, 12.2f, true, sailsQuiet: false);  // due again: skipped, still one waiting
            s.Advance(7f, 14.3f, true, sailsQuiet: false);
            var fired = s.Advance(7f, 14.4f, true, sailsQuiet: true);
            Assert.That(fired.FindAll(o => o == FirstOfficerOrder.TrimAllSails), Has.Count.EqualTo(1));
            Assert.That(s.Advance(7f, 14.5f, true, sailsQuiet: true), Is.Empty);
        }

        [Test]
        public void WaitingTrimDroppedWhenAutoTrimPauses()
        {
            var s = new FirstOfficerSchedule();
            s.Advance(7f, 8f, true);
            s.Advance(7f, 10.1f, true, sailsQuiet: false);
            Assert.That(s.TrimPending, Is.True);
            Assert.That(s.Advance(7f, 10.2f, false, sailsQuiet: true), Is.Empty, "suppressed (sleeping, sped up)");
            Assert.That(s.TrimPending, Is.False);
            Assert.That(s.Advance(7f, 10.3f, true, sailsQuiet: true), Is.Empty, "a pause doesn't fire as soon as it ends");

            s.Advance(7f, 12.4f, true, sailsQuiet: false);
            Assert.That(s.TrimPending, Is.True);
            s.RestartTrimInterval(12.5f);
            Assert.That(s.TrimPending, Is.False, "switching auto-trim off drops it too");
        }

        [Test]
        public void ObservingWithoutAnOfficerKeepsTheClock()
        {
            var s = new FirstOfficerSchedule();
            s.Observe(11f);
            s.Observe(13f);
            Assert.That(s.Advance(13.1f, 13.1f, false), Is.Empty, "noon passed while nobody could order it");
        }
    }
}
