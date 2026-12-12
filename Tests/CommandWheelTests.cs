using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The hold-right-click command wheel: which orders each target offers, where they sit, what the cursor picks.</summary>
    [TestFixture]
    public class CommandWheelTests
    {
        private static string[] Ids(System.Collections.Generic.IEnumerable<WheelOption> options) => options.Select(o => o.Id).ToArray();

        [Test]
        public void JibWheelPutsReefOnTopBetweenLetFlyAndTrimWithTheSidesMirrored()
        {
            var ids = Ids(CommandWheel.SailOptions(WheelSailKind.Jib, 1f));
            Assert.That(ids, Is.EqualTo(new[] { "reef", "trim", "s4", "s3", "s2", "s1", "p1", "p2", "p3", "p4", "fly" }));
        }

        [Test]
        public void SquareWheelAddsAheadAtTheBottom()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.Square, 1f);
            Assert.That(options.Count, Is.EqualTo(10));
            int ahead = options.FindIndex(o => o.Id == "ahead");
            Assert.That(CommandWheel.SliceCenterDegrees(ahead, options.Count), Is.EqualTo(180f));
        }

        [Test]
        public void SingleSheetWheelRunsHardToLetFlyClockwiseWithAGreyRim()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.SingleSheet, 1f);
            Assert.That(Ids(options), Is.EqualTo(new[] { "reef", "hard", "ease1", "ease2", "ease3", "fly" }));
            var shades = options.Skip(1).Select(o => o.Shade).ToArray();
            Assert.That(shades, Is.EqualTo(new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }));
            Assert.That(options.Skip(1).All(o => o.Rim == WheelRim.Shade));
        }

        [TestCase(1f, "reef")]
        [TestCase(0.99f, "reef")]
        [TestCase(0.5f, "deploy")]
        [TestCase(0f, "deploy")]
        public void TopSliceReefsOnlyAFullySetSail(float halyard, string expected)
        {
            Assert.That(CommandWheel.SailOptions(WheelSailKind.Jib, halyard)[0].Id, Is.EqualTo(expected));
        }

        [Test]
        public void JibSheetsMatchTheCrewWindowsButtons()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.Jib, 1f).ToDictionary(o => o.Id);
            Assert.That((options["p4"].Target, options["p4"].StarboardTarget), Is.EqualTo((0f, 1f)));
            Assert.That((options["p3"].Target, options["p3"].StarboardTarget), Is.EqualTo((0.25f, 1f)));
            Assert.That((options["p1"].Target, options["p1"].StarboardTarget), Is.EqualTo((0.75f, 1f)));
            Assert.That((options["s4"].Target, options["s4"].StarboardTarget), Is.EqualTo((1f, 0f)));
            Assert.That((options["s3"].Target, options["s3"].StarboardTarget), Is.EqualTo((1f, 0.25f)));
            Assert.That((options["fly"].Target, options["fly"].StarboardTarget), Is.EqualTo((1f, 1f)));
            Assert.That(options["trim"].Action, Is.EqualTo(WheelAction.JibTrim));
        }

        [Test]
        public void SquareSheetsSwingFromAheadToFull()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.Square, 1f).ToDictionary(o => o.Id);
            Assert.That((options["p4"].Target, options["p4"].StarboardTarget), Is.EqualTo((0f, 1f)));
            Assert.That((options["p2"].Target, options["p2"].StarboardTarget), Is.EqualTo((0.25f, 0.75f)), "1/2 port as in the crew window");
            Assert.That((options["s1"].Target, options["s1"].StarboardTarget), Is.EqualTo((0.625f, 0.375f)));
            Assert.That((options["ahead"].Target, options["ahead"].StarboardTarget), Is.EqualTo((0.5f, 0.5f)));
        }

        [Test]
        public void WithoutAPilotTheOpenViewWheelIsEmpty()
        {
            var none = CommandWheel.Available(CommandWheel.OpenViewOptions(new OpenViewState()), r => r != WheelRequirement.Pilot);
            Assert.That(none, Is.Empty);
            Assert.That(CommandWheel.Pick(300, 0, none.Count, 80), Is.EqualTo(CommandWheel.Cancel), "only Cancel to pick");
        }

        [Test]
        public void UnavailableOptionsDropOutAndTheRestReflow()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.SingleSheet, 1f);
            options[2].Requires = WheelRequirement.Pilot; // pretend one option needs a pilot
            var available = CommandWheel.Available(options, r => r == WheelRequirement.Deckhand);
            Assert.That(available.Count, Is.EqualTo(5));
            Assert.That(CommandWheel.SliceDegrees(available.Count), Is.EqualTo(72f));
        }

        [Test]
        public void PickUsesTheAngleOutsideTheCentre()
        {
            // Nine slices of 40°: straight up is slice 0, right is slice 2 (80°), left is slice 7 (280°).
            Assert.That(CommandWheel.Pick(0, 200, 9, 80), Is.EqualTo(0));
            Assert.That(CommandWheel.Pick(200, 0, 9, 80), Is.EqualTo(2));
            Assert.That(CommandWheel.Pick(-200, 0, 9, 80), Is.EqualTo(7));
            Assert.That(CommandWheel.Pick(-5000, 1, 9, 80), Is.EqualTo(7), "far beyond the wheel still picks by angle");
            Assert.That(CommandWheel.Pick(0, -200, 10, 80), Is.EqualTo(5), "straight down on a square wheel is Ahead");
            Assert.That(CommandWheel.Pick(-10, 15, 9, 80), Is.EqualTo(CommandWheel.Cancel));
        }

        [Test]
        public void PickWrapsAroundTheTop()
        {
            // Just left of straight up belongs to slice 0, not the last slice.
            Assert.That(CommandWheel.Pick(-10, 200, 9, 80), Is.EqualTo(0));
        }

        [Test]
        public void ASingleOptionFillsTheRing()
        {
            Assert.That(CommandWheel.Pick(0, -300, 1, 80), Is.EqualTo(0));
            Assert.That(CommandWheel.Pick(-300, 0, 1, 80), Is.EqualTo(0));
        }

        private static string[] OpenWheel(OpenViewState state, bool pilot = true, bool deckhand = true) =>
            Ids(CommandWheel.Arrange(CommandWheel.Available(CommandWheel.OpenViewOptions(state),
                r => r == WheelRequirement.Pilot ? pilot : r == WheelRequirement.Deckhand ? deckhand : true)));

        [Test]
        public void MooringSitsOnItsOwnSideAndFurlAtTheBottom()
        {
            var ids = OpenWheel(new OpenViewState { PortMooring = WheelMooring.Moor, StarboardMooring = WheelMooring.Unmoor, AnySailSet = true });
            Assert.That(ids, Is.EqualTo(new[] { "heading", "unmoor_stbd", "furl_all", "moor_port" }));
        }

        [Test]
        public void HeaveInShowsWhenMooredAndNeedsADeckhand()
        {
            var moored = OpenWheel(new OpenViewState { PortMooring = WheelMooring.Unmoor, CanHeaveIn = true });
            Assert.That(moored, Has.Member("heave_in"));
            Assert.That(moored, Has.Member("unmoor_port"));
            Assert.That(OpenWheel(new OpenViewState { PortMooring = WheelMooring.Unmoor }), Has.No.Member("heave_in"));
            Assert.That(OpenWheel(new OpenViewState { CanHeaveIn = true }, deckhand: false), Has.No.Member("heave_in"));
        }

        [Test]
        public void TheAnchorShowsOnlyWhenNoLineCanBeWorked()
        {
            var withLines = OpenWheel(new OpenViewState { PortMooring = WheelMooring.Moor, Anchor = WheelAnchor.Drop });
            Assert.That(withLines, Has.No.Member("anchor_drop"));
            var atSea = OpenWheel(new OpenViewState { Anchor = WheelAnchor.Raise, AnySailSet = true });
            Assert.That(atSea, Is.EqualTo(new[] { "heading", "furl_all", "anchor_raise" }), "anchor on the left, furl at the bottom");
        }

        [Test]
        public void GoingForASwimShowsOnlyLookingAtTheSeaAndNeedsNoCrew()
        {
            Assert.That(OpenWheel(new OpenViewState()), Has.No.Member("swim"));
            var ids = OpenWheel(new OpenViewState { LookingAtSea = true, AnySailSet = true });
            Assert.That(ids, Has.Member("swim"));
            Assert.That(ids[0], Is.EqualTo("heading"), "Take My Heading keeps the top");
            Assert.That(OpenWheel(new OpenViewState { LookingAtSea = true }, pilot: false, deckhand: false),
                Is.EqualTo(new[] { "swim" }), "offered with no crew role aboard");
        }

        [Test]
        public void LookoutReportShowsOnlyWithALookoutOnWatch()
        {
            Assert.That(OpenWheel(new OpenViewState()), Has.No.Member("lookout_report"));
            var ids = OpenWheel(new OpenViewState { LookoutOnWatch = true, AnySailSet = true });
            Assert.That(ids, Has.Member("lookout_report"));
            Assert.That(ids[0], Is.EqualTo("heading"), "Take My Heading keeps the top");
            Assert.That(OpenWheel(new OpenViewState { LookoutOnWatch = true }, pilot: false, deckhand: false),
                Is.EqualTo(new[] { "lookout_report" }), "needs no pilot or deckhand");
        }

        [Test]
        public void PilotAndNavigatorReportsShowOnlyWhenOnHand()
        {
            var none = OpenWheel(new OpenViewState());
            Assert.That(none, Has.No.Member("pilot_report").And.No.Member("navigator_report"));
            var ids = OpenWheel(new OpenViewState { PilotOnDuty = true, NavigatorAwake = true, AnySailSet = true });
            Assert.That(ids, Has.Member("pilot_report").And.Member("navigator_report"));
            Assert.That(ids[0], Is.EqualTo("heading"), "Take My Heading keeps the top");
            Assert.That(OpenWheel(new OpenViewState { PilotOnDuty = true, NavigatorAwake = true, ShoreLeave = WheelShoreLeave.Recall }),
                Has.No.Member("pilot_report").And.No.Member("navigator_report"), "not while the crew are ashore");
        }

        [Test]
        public void TwoOptionsLeaveTheAnchorAtTheNearestFreeSlice()
        {
            Assert.That(OpenWheel(new OpenViewState { Anchor = WheelAnchor.Drop }), Is.EqualTo(new[] { "heading", "anchor_drop" }));
        }

        [Test]
        public void CargoOrdersStayTogetherWhenTheWheelIsFull()
        {
            var ids = OpenWheel(new OpenViewState
            {
                PortMooring = WheelMooring.Unmoor, StarboardMooring = WheelMooring.Moor, AnySailSet = true, CanSell = true, CanLoad = true,
            });
            Assert.That(ids.Length, Is.EqualTo(6));
            Assert.That(ids[0], Is.EqualTo("heading"));
            int sell = System.Array.IndexOf(ids, "sell_cargo"), load = System.Array.IndexOf(ids, "load_cargo");
            int gap = System.Math.Abs(sell - load);
            Assert.That(gap == 1 || gap == ids.Length - 1, "sell and load are neighbours: " + string.Join(",", ids));
            Assert.That(System.Array.IndexOf(ids, "unmoor_port"), Is.GreaterThan(3), "port stays on the left: " + string.Join(",", ids));
            int stbd = System.Array.IndexOf(ids, "moor_stbd");
            Assert.That(stbd, Is.InRange(1, 2), "starboard stays on the right: " + string.Join(",", ids));
        }

        [TestCase(false, false, new string[0])]
        [TestCase(true, false, new[] { "sell_cargo" })]
        [TestCase(false, true, new[] { "load_cargo" })]
        [TestCase(true, true, new[] { "sell_cargo", "load_cargo" })]
        public void CargoOrdersShowOnlyWithCargoToMove(bool sell, bool load, string[] expected)
        {
            var ids = OpenWheel(new OpenViewState { CanSell = sell, CanLoad = load });
            Assert.That(ids.Where(id => id.EndsWith("_cargo")), Is.EquivalentTo(expected));
        }

        [Test]
        public void ScavengeIslandShowsOnlyWhenOfferedWithDeckhandsAboard()
        {
            Assert.That(OpenWheel(new OpenViewState()), Has.No.Member("scavenge_island"));
            Assert.That(OpenWheel(new OpenViewState { CanScavenge = true, Anchor = WheelAnchor.Raise }), Has.Member("scavenge_island"));
            Assert.That(OpenWheel(new OpenViewState { CanScavenge = true }, pilot: false, deckhand: false),
                Has.No.Member("scavenge_island"), "the deckhands do the fetching");
            Assert.That(OpenWheel(new OpenViewState { CanScavenge = true, ShoreLeave = WheelShoreLeave.Recall }),
                Has.No.Member("scavenge_island"), "not while the crew are ashore");
        }

        [Test]
        public void WithoutCrewTheOpenWheelIsEmpty()
        {
            var ids = OpenWheel(new OpenViewState { PortMooring = WheelMooring.Moor, AnySailSet = true, Anchor = WheelAnchor.Drop },
                pilot: false, deckhand: false);
            Assert.That(ids, Is.Empty);
        }

        [Test]
        public void NoSailSetMeansNoFurlAll()
        {
            Assert.That(OpenWheel(new OpenViewState()), Is.EqualTo(new[] { "heading" }));
        }

        [Test]
        public void CurrentTrimIsTheNearestOptionWithinTolerance()
        {
            var jib = CommandWheel.SailOptions(WheelSailKind.Jib, 1f);
            Assert.That(CommandWheel.CurrentOptionId(jib, 0.27f, 0.99f), Is.EqualTo("p3"));
            Assert.That(CommandWheel.CurrentOptionId(jib, 0.4f, 0.99f), Is.Null, "between 3/4 and 1/2: nothing");
            Assert.That(CommandWheel.CurrentOptionId(jib, 1f, 0.98f), Is.EqualTo("fly"));
            var single = CommandWheel.SailOptions(WheelSailKind.SingleSheet, 1f);
            Assert.That(CommandWheel.CurrentOptionId(single, 0.02f, 0f), Is.EqualTo("hard"));
        }

        [Test]
        public void LateenWheelGroupsSailPitchAndEase()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.Lateen, 1f);
            Assert.That(Ids(options), Is.EqualTo(new[]
            {
                "reef", "hard", "ease1", "ease2", "ease3", "fly", "dip",
                "pitch_h", "pitch_1", "pitch_2", "pitch_3", "pitch_v",
                "ease_flat", "ease_1", "ease_2", "ease_3", "ease_scoop",
            }));
            var runs = CommandWheel.GroupRuns(options);
            Assert.That(runs.Select(r => r.Group + ":" + r.Start + "+" + r.Count),
                Is.EqualTo(new[] { "sail:0+6", "pitch:7+5", "ease:12+5" }));
            var byId = options.ToDictionary(o => o.Id);
            Assert.That(byId["pitch_h"].Target, Is.EqualTo(0f), "pitch 0 is the peak lowered: horizontal");
            Assert.That(byId["pitch_v"].Target, Is.EqualTo(1f));
            Assert.That(byId["ease_flat"].Target, Is.EqualTo(0f), "ease 0 is sheeted flat");
            Assert.That(byId["ease_scoop"].Action, Is.EqualTo(WheelAction.LateenEase));
            Assert.That(byId["dip"].Action, Is.EqualTo(WheelAction.LateenDip));
            Assert.That(byId["dip"].Group, Is.Null, "Dip stands apart from the sail, pitch and ease groups");
        }

        [Test]
        public void GroupRunsWrapPastTheTopAndSkipUngroupedSlices()
        {
            WheelOption O(string g) => new WheelOption { Id = g ?? "-", Group = g };
            // a | - | b b | a : the two a's at the ends are one run across the top.
            var runs = CommandWheel.GroupRuns(new[] { O("a"), O(null), O("b"), O("b"), O("a") });
            Assert.That(runs.Select(r => r.Group + ":" + r.Start + "+" + r.Count), Is.EquivalentTo(new[] { "b:2+2", "a:4+2" }));
            Assert.That(CommandWheel.GroupRuns(new[] { O("a"), O("a"), O("a") }), Is.Empty, "one group all round sets nothing apart");
            Assert.That(CommandWheel.GroupRuns(new[] { O(null), O(null) }), Is.Empty);
        }

        [Test]
        public void LateenCurrentMarksSheetPitchAndEase()
        {
            var options = CommandWheel.SailOptions(WheelSailKind.Lateen, 1f);
            var ids = CommandWheel.CurrentOptionIds(options, 0.01f, -10f, 0.97f, 0.27f);
            Assert.That(ids, Is.EquivalentTo(new[] { "hard", "pitch_v", "ease_1" }));
            Assert.That(CommandWheel.CurrentOptionIds(options, 0.4f, -10f, float.NaN, 0.4f), Is.Empty);
        }
    }
}
