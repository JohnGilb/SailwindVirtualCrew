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
        public void ASquareWheelWithoutQuartersKeepsTheSidesMirrored()
        {
            Assert.That(Ids(CommandWheel.SailOptions(WheelSailKind.Square, 1f, quarters: false)),
                Is.EqualTo(new[] { "reef", "s4", "s2", "ahead", "p2", "p4" }));
            Assert.That(CommandWheel.SailOptions(WheelSailKind.Jib, 1f, quarters: false).Count, Is.EqualTo(11));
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
        public void AShipOfTheFlotillaHasFollowMeOnTopAndStopAtTheBottom()
        {
            var options = CommandWheel.ArrangeTopToBottom(CommandWheel.FlotillaOptions(null));
            Assert.That(Ids(options), Is.EqualTo(new[] { "flotilla_follow", "flotilla_load", "flotilla_sell", "flotilla_stop", "flotilla_home" }));
            Assert.That(options.Select((o, i) => CommandWheel.SliceCenterDegrees(options, i)), Is.EqualTo(new[] { 0f, 60f, 120f, 180f, 270f }).Within(0.01f));
            var session = new CommandWheelSession(options);
            string At(float degrees)
            {
                double r = degrees * System.Math.PI / 180.0;
                session.Move((float)(200 * System.Math.Sin(r)), (float)(200 * System.Math.Cos(r)), 0.05f);
                return session.Choice?.Id;
            }
            Assert.That(new[] { 0f, 29f, 331f }.Select(At), Is.All.EqualTo("flotilla_follow"));
            Assert.That(new[] { 31f, 89f }.Select(At), Is.All.EqualTo("flotilla_load"));
            Assert.That(new[] { 91f, 149f }.Select(At), Is.All.EqualTo("flotilla_sell"));
            Assert.That(new[] { 151f, 180f, 209f }.Select(At), Is.All.EqualTo("flotilla_stop"));
            Assert.That(new[] { 211f, 270f, 329f }.Select(At), Is.All.EqualTo("flotilla_home"));
            session.Move(10f, 10f, 0.05f);
            Assert.That(session.Choice, Is.Null, "the centre cancels");
        }

        [Test]
        public void TheEndsStayPutAndTheSlicesFillTheWheelHoweverManyThereAre([Range(1, 8)] int others, [Values] bool grouped)
        {
            var options = new System.Collections.Generic.List<WheelOption>
            {
                new WheelOption { Id = "bottom", Place = WheelPlace.Bottom }, new WheelOption { Id = "top", Place = WheelPlace.Top },
            };
            for (int i = 0; i < others; i++)
                options.Add(new WheelOption { Id = "o" + i, Group = grouped && i < 2 ? "g" : null });
            var wheel = CommandWheel.ArrangeTopToBottom(options);
            Assert.That(wheel, Is.EquivalentTo(options));
            var spans = wheel.Select((o, i) => CommandWheel.SliceDegrees(wheel, i)).ToList();
            Assert.That(spans.Sum(), Is.EqualTo(360f).Within(0.01f));
            if (others < 2 || grouped && others == 2)
            {
                Assert.That(spans, Is.All.EqualTo(360f / wheel.Count).Within(0.01f), "nothing for one side: an even wheel");
                return;
            }
            int bottom = wheel.FindIndex(o => o.Id == "bottom");
            Assert.That(wheel[0].Id, Is.EqualTo("top"));
            Assert.That(CommandWheel.SliceCenterDegrees(wheel, bottom), Is.EqualTo(180f).Within(0.01f));
            Assert.That(spans[0], Is.EqualTo(spans.Min()).Within(0.01f), "the ends are ordinary slices");
            Assert.That(spans[bottom], Is.EqualTo(spans[0]).Within(0.01f));
            Assert.That(System.Math.Abs(2 * bottom - wheel.Count), Is.LessThanOrEqualTo(1), "the sides differ by one at most");
            if (grouped)
                Assert.That(System.Math.Abs(wheel.FindIndex(o => o.Id == "o0") - wheel.FindIndex(o => o.Id == "o1")), Is.EqualTo(1));
        }

        [Test]
        public void HerCargoWorkIsStoppedFromItsOwnSlice()
        {
            WheelAction Of(bool? loading, string id) => CommandWheel.FlotillaOptions(loading).Single(o => o.Id == id).Action;
            Assert.That(Of(null, "flotilla_load"), Is.EqualTo(WheelAction.FlotillaLoad));
            Assert.That(Of(null, "flotilla_sell"), Is.EqualTo(WheelAction.FlotillaSell));
            Assert.That(Of(true, "flotilla_load"), Is.EqualTo(WheelAction.FlotillaStopCargo));
            Assert.That(Of(true, "flotilla_sell"), Is.EqualTo(WheelAction.FlotillaSell));
            Assert.That(Of(false, "flotilla_sell"), Is.EqualTo(WheelAction.FlotillaStopCargo));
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

        private static System.Collections.Generic.List<WheelOption> OpenOptions(OpenViewState state, bool pilot = true, bool deckhand = true) =>
            CommandWheel.Arrange(CommandWheel.Available(CommandWheel.OpenViewOptions(state),
                r => r == WheelRequirement.Pilot ? pilot : r == WheelRequirement.Deckhand ? deckhand : true));

        private static string[] OpenWheel(OpenViewState state, bool pilot = true, bool deckhand = true) => Ids(OpenOptions(state, pilot, deckhand));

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
        public void ShoveOffSitsOnItsOwnSideByTheMooring()
        {
            var port = OpenWheel(new OpenViewState { PortMooring = WheelMooring.Moor, CanShoveOffPort = true, AllSailsFurled = true });
            Assert.That(port, Is.EquivalentTo(new[] { "heading", "moor_port", "shove_off_port", "deploy_all" }));
            var both = OpenOptions(new OpenViewState { CanShoveOffPort = true, CanShoveOffStarboard = true, AnySailSet = true });
            Assert.That(both.ConvertAll(o => o.Id), Is.EqualTo(new[] { "heading", "shove_off_stbd", "furl_all", "shove_off_port" }));
            Assert.That(both[1].Starboard, Is.True);
            Assert.That(both[3].Starboard, Is.False);
        }

        [Test]
        public void PutToSeaIsOfferedWhenMooredAndCanBeBelayed()
        {
            var moored = new OpenViewState { PortMooring = WheelMooring.Unmoor, CanHeaveIn = true, CanPutToSea = true };
            Assert.That(OpenWheel(moored), Has.Member("put_to_sea"));
            Assert.That(OpenWheel(moored, deckhand: false), Has.No.Member("put_to_sea"));
            moored.ShoreLeave = WheelShoreLeave.Recall;
            Assert.That(OpenWheel(moored), Has.No.Member("put_to_sea"), "the crew are ashore");
            var under = OpenWheel(new OpenViewState { CanPutToSea = true, PuttingToSea = true });
            Assert.That(under, Has.Member("belay_put_to_sea"));
            Assert.That(under, Has.No.Member("put_to_sea"));
        }

        [Test]
        public void ShoveOffNeedsADeckhandAboard()
        {
            Assert.That(OpenWheel(new OpenViewState { CanShoveOffPort = true }, deckhand: false), Has.No.Member("shove_off_port"));
            Assert.That(OpenWheel(new OpenViewState { CanShoveOffPort = true, ShoreLeave = WheelShoreLeave.Recall }), Has.No.Member("shove_off_port"));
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
            Assert.That(ids, Has.Member("reports").And.No.Member("pilot_report").And.No.Member("navigator_report"), "two share a wheel of their own");
            Assert.That(ids[0], Is.EqualTo("heading"), "Take My Heading keeps the top");
            Assert.That(OpenWheel(new OpenViewState { PilotOnDuty = true, AnySailSet = true }),
                Has.Member("pilot_report").And.No.Member("reports"), "a single report needs no wheel");
            Assert.That(OpenWheel(new OpenViewState { PilotOnDuty = true, NavigatorAwake = true, ShoreLeave = WheelShoreLeave.Recall }),
                Has.No.Member("reports").And.No.Member("pilot_report"), "not while the crew are ashore");
        }

        [Test]
        public void ASupercargoAwakeHasAReport()
        {
            Assert.That(OpenWheel(new OpenViewState { SupercargoAwake = true }, pilot: false, deckhand: false), Is.EqualTo(new[] { "supercargo_report" }));
            Assert.That(OpenWheel(new OpenViewState { SupercargoAwake = true, ShoreLeave = WheelShoreLeave.Recall }),
                Has.No.Member("supercargo_report"), "not while the crew are ashore");
            var all = OpenOptions(new OpenViewState { LookoutOnWatch = true, PilotOnDuty = true, NavigatorAwake = true, SupercargoAwake = true });
            Assert.That(Ids(all.Single(o => o.Id == "reports").Children), Is.EqualTo(AllReports.Concat(new[] { "supercargo_report" })));
        }

        private static readonly string[] AllReports = { "lookout_report", "pilot_report", "navigator_report" };

        // At sea: heading, reports, furl, anchor, a quarter each.
        private static CommandWheelSession AtSea(bool acrossWind = false) => new CommandWheelSession(OpenOptions(new OpenViewState
        {
            LookoutOnWatch = true, PilotOnDuty = true, NavigatorAwake = true, AnySailSet = true, Anchor = WheelAnchor.Drop, HeadingAcrossWind = acrossWind,
        }));

        // Holds the cursor still for a while, a twentieth of a second at a time, or until a wheel opens or closes.
        private static WheelChange Hold(CommandWheelSession s, float x, float y, float seconds)
        {
            for (float t = 0f; t < seconds - 0.001f; t += 0.05f)
            {
                var change = s.Move(x, y, 0.05f);
                if (change != WheelChange.None)
                    return change;
            }
            return WheelChange.None;
        }

        [Test]
        public void ReportsSitOnTheRightAndListTheCrewOnHand()
        {
            var options = AtSea().Current.Options;
            Assert.That(Ids(options), Is.EqualTo(new[] { "heading", "reports", "furl_all", "anchor_drop" }));
            Assert.That(Ids(options[1].Children), Is.EqualTo(AllReports));
        }

        [Test]
        public void HoldingOnReportsOpensAWheelAtTheCursorWithBackTowardsTheFirst()
        {
            var s = AtSea();
            Assert.That(Hold(s, 180f, 40f, 0.7f), Is.EqualTo(WheelChange.None), "not yet");
            Assert.That(s.Current.Fill[1], Is.EqualTo(0.933f).Within(0.01f));
            Assert.That(s.Choice, Is.Null, "letting go on Reports gives no order");
            Assert.That(Hold(s, 180f, 40f, 0.1f), Is.EqualTo(WheelChange.Opened));
            var second = s.Current;
            Assert.That((second.CentreX, second.CentreY), Is.EqualTo((180f, 40f)));
            Assert.That(Ids(second.Options), Is.EqualTo(new[] { "back" }.Concat(AllReports)));
            Assert.That(s.Slice, Is.EqualTo(CommandWheel.Cancel), "the cursor starts on Cancel");
            Assert.That(second.StartDegrees, Is.EqualTo(CommandWheel.Degrees(-180f, -40f)));
            // Clockwise from Back, which is to the left: up, right, down.
            s.Move(180f, 160f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("lookout_report"));
            s.Move(300f, 40f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("pilot_report"));
            s.Move(180f, -80f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("navigator_report"));
            s.Move(0f, 0f, 0.01f);
            Assert.That(s.Pointed.Id, Is.EqualTo("back"), "the first wheel's centre is on Back");
            Assert.That(s.Choice, Is.Null, "letting go on Back gives no order");
        }

        [Test]
        public void BackReturnsAndReportsWaitsForTheCursorToLeave()
        {
            var s = AtSea();
            Hold(s, 200f, 0f, 1f);
            Assert.That(Hold(s, 110f, 0f, 1f), Is.EqualTo(WheelChange.WentBack));
            Assert.That(s.Levels.Count, Is.EqualTo(1));
            Assert.That(s.Pointed.Id, Is.EqualTo("reports"), "the cursor is still over it");
            Assert.That(Hold(s, 110f, 0f, 3f), Is.EqualTo(WheelChange.None), "so it doesn't open again");
            s.Move(0f, 150f, 0.05f);
            Assert.That(s.Choice.Id, Is.EqualTo("heading"));
            Assert.That(Hold(s, 150f, 0f, 1f), Is.EqualTo(WheelChange.Opened), "left and come back, it does");
        }

        [Test]
        public void ASliceFillsOnlyInsideTheRimAndDrainsWhenLeft()
        {
            var s = AtSea();
            Assert.That(Hold(s, 400f, 0f, 2f), Is.EqualTo(WheelChange.None), "past the rim it doesn't fill");
            Hold(s, 200f, 0f, 0.5f);
            float filled = s.Current.Fill[1];
            s.Move(0f, 150f, 0.05f);
            Assert.That(s.Current.Fill[1], Is.LessThan(filled).And.GreaterThan(0f), "it empties, not all at once");
            Hold(s, 0f, 150f, 0.3f);
            Assert.That(s.Current.Fill[1], Is.Zero);
            Assert.That(s.Move(200f, 0f, 5f), Is.EqualTo(WheelChange.None), "one long frame doesn't open it");
        }

        [Test]
        public void ASecondWheelFitsTheScreenFromAnywhereOnTheFirst()
        {
            float reach = CommandWheel.OuterRadius(6) + CommandWheel.OuterRadius(4) * CommandWheelSession.SecondaryScale;
            Assert.That(reach, Is.LessThan(540f));
        }

        [Test]
        public void TackAndWearLieOutsideTakeMyHeadingAcrossTheWind()
        {
            var s = AtSea(acrossWind: true);
            s.Move(-30f, 200f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("heading"), "inside the rim");
            s.Move(-30f, 320f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("tack"));
            s.Move(30f, 320f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("wear"));
            s.Move(30f, 900f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("wear"), "to the edge of the screen");
            // The slice is 90 degrees wide, its outer slices 72.
            s.Move(300f, 340f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("heading"), "beside them the slice itself");
            s.Move(-320f, 0f, 0.01f);
            Assert.That(s.Choice.Id, Is.EqualTo("anchor_drop"));

            var plain = AtSea();
            plain.Move(-30f, 320f, 0.01f);
            Assert.That(plain.Choice.Id, Is.EqualTo("heading"), "not offered, the slice runs to the edge as ever");
            Assert.That(OpenWheel(new OpenViewState { HeadingAcrossWind = true }, pilot: false), Is.Empty);
        }

        [Test]
        public void ARotatedWheelPicksFromItsFirstSlice()
        {
            Assert.That(CommandWheel.Pick(-200, 0, 4, 74, 270f), Is.EqualTo(0));
            Assert.That(CommandWheel.Pick(0, 200, 4, 74, 270f), Is.EqualTo(1));
            Assert.That(CommandWheel.Pick(0, -200, 4, 74, 270f), Is.EqualTo(3));
            Assert.That(CommandWheel.Pick(-10, 200, 4, 74, 350f), Is.EqualTo(0));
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
        public void SellCargoOffersAllAndPlanOnlyWithAPlansCargoToSellHere()
        {
            WheelOption Sell(bool plan) => CommandWheel.OpenViewOptions(new OpenViewState { CanSell = true, CanSellPlan = plan }).Single(o => o.Id == "sell_cargo");
            Assert.That(Sell(false).Outer, Is.Null);
            Assert.That(Sell(true).Outer.Select(o => o.Id), Is.EqualTo(new[] { "sell_all", "sell_plan" }));
            Assert.That(Sell(true).Outer.Select(o => o.Action), Is.EqualTo(new[] { WheelAction.SellCargo, WheelAction.SellPlan }));
            Assert.That(Sell(true).Action, Is.EqualTo(WheelAction.SellCargo), "the slice itself is unchanged");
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
        public void DeployAllTakesFurlAllsPlaceWhenEverySailIsFurled()
        {
            var furled = new OpenViewState { Anchor = WheelAnchor.Raise, AllSailsFurled = true };
            Assert.That(OpenWheel(furled), Is.EqualTo(new[] { "heading", "deploy_all", "anchor_raise" }));
            Assert.That(OpenWheel(furled, deckhand: false), Has.No.Member("deploy_all"));
            Assert.That(OpenWheel(new OpenViewState { AllSailsFurled = true, ShoreLeave = WheelShoreLeave.Recall }), Has.No.Member("deploy_all"));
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

        [Test]
        public void KedgeHereShowsOnlyWhenOfferedWithADeckhandAboard()
        {
            Assert.That(OpenWheel(new OpenViewState()), Has.No.Member("kedge"));
            Assert.That(OpenWheel(new OpenViewState { CanKedge = true, Anchor = WheelAnchor.Drop }), Has.Member("kedge").And.Member("anchor_drop"));
            Assert.That(OpenWheel(new OpenViewState { CanKedge = true, PortMooring = WheelMooring.Unmoor }), Has.Member("kedge"), "with lines tied too");
            Assert.That(OpenWheel(new OpenViewState { CanKedge = true }, deckhand: false), Has.No.Member("kedge"));
            Assert.That(OpenWheel(new OpenViewState { CanKedge = true, ShoreLeave = WheelShoreLeave.Recall }), Has.No.Member("kedge"), "not with the crew ashore");
        }

        [Test]
        public void StopKedgingTakesThePlaceOfKedgeHereAndTheAnchor()
        {
            foreach (var port in new[] { WheelMooring.None, WheelMooring.Unmoor })
            {
                var ids = OpenWheel(new OpenViewState { Kedging = true, CanKedge = true, Anchor = WheelAnchor.Raise, PortMooring = port });
                Assert.That(ids, Has.Member("kedge_stop"));
                Assert.That(ids, Has.No.Member("kedge").And.No.Member("anchor_raise"));
            }
        }

        [Test]
        public void TheKedgeCaptionGivesTheDistanceWithWhatDecidedItOrWhyNot()
        {
            Assert.That(CommandWheel.KedgeCaption(37.6f, KedgeLimit.None, KedgeRefusal.None), Is.EqualTo("Kedge here, 38 m"));
            Assert.That(CommandWheel.KedgeCaption(44f, KedgeLimit.Rope, KedgeRefusal.None), Is.EqualTo("Kedge here, 44 m (as far as the rope goes)"));
            Assert.That(CommandWheel.KedgeCaption(16f, KedgeLimit.Haul, KedgeRefusal.None), Is.EqualTo("Kedge here, 16 m (as close as she'll haul)"));
            Assert.That(CommandWheel.KedgeCaption(28f, KedgeLimit.Way, KedgeRefusal.None), Is.EqualTo("Kedge here, 28 m (as far as the way is clear)"));
            Assert.That(CommandWheel.KedgeCaption(0f, KedgeLimit.None, KedgeRefusal.TooDeep), Is.EqualTo("Kedge here (too deep)"));
            Assert.That(CommandWheel.KedgeCaption(0f, KedgeLimit.None, KedgeRefusal.Blocked), Is.EqualTo("Kedge here (something in the way)"));
        }

        [Test]
        public void AFullWheelIsSeatedQuickly()
        {
            var state = new OpenViewState
            {
                PortMooring = WheelMooring.Unmoor, StarboardMooring = WheelMooring.Moor, AnySailSet = true, CanHeaveIn = true, CanSell = true,
                CanLoad = true, CanScavenge = true, LookoutOnWatch = true, PilotOnDuty = true, NavigatorAwake = true, LookingAtSea = true,
                CanKedge = true, ShoreLeave = WheelShoreLeave.Give,
            };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ids = OpenWheel(state);
            clock.Stop();
            Assert.That(ids.Length, Is.EqualTo(12));
            Assert.That(ids[0], Is.EqualTo("heading"));
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(50), "the game waits for it");
        }
    }
}
