using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Settings, panic, day cooldowns and the navigator's records as core services (architecture step 6).</summary>
    [TestFixture]
    public class CrewSettingsTests
    {
        [Test]
        public void BailThresholdsStayInOrderWhicheverMoves()
        {
            var m = new MaintenanceSettings();
            m.SetBailOneDeckhand(50f);
            Assert.That(new[] { m.BailOneDeckhandPercent, m.BailTwoDeckhandsPercent, m.BailAllDeckhandsPercent }, Is.EqualTo(new[] { 50f, 50f, 66f }));
            m.SetBailAllDeckhands(20f);
            Assert.That(new[] { m.BailOneDeckhandPercent, m.BailTwoDeckhandsPercent, m.BailAllDeckhandsPercent }, Is.EqualTo(new[] { 20f, 20f, 20f }));
            m.SetBailTwoDeckhands(140f);
            Assert.That(new[] { m.BailOneDeckhandPercent, m.BailTwoDeckhandsPercent, m.BailAllDeckhandsPercent }, Is.EqualTo(new[] { 20f, 100f, 100f }), "clamped to 100");
        }

        [Test]
        public void LanternHoursSnapToQuarterHoursAndMidnightWraps()
        {
            Assert.That(MaintenanceSettings.SnapQuarterHour(18.1f), Is.EqualTo(18f));
            Assert.That(MaintenanceSettings.SnapQuarterHour(18.2f), Is.EqualTo(18.25f));
            Assert.That(MaintenanceSettings.SnapQuarterHour(24f), Is.EqualTo(0f));
            Assert.That(MaintenanceSettings.SnapQuarterHour(-3f), Is.EqualTo(0f));
            Assert.That(MaintenanceSettings.SnapQuarterHour(30f), Is.EqualTo(0f));
        }

        [Test]
        public void OldSavesGetTheDefaultsTheirVersionPredates()
        {
            var m = new MaintenanceSettings();
            m.Restore(0, 1f, 2f, 3f, false, false, 20f, 4f);
            Assert.That(new[] { m.BailOneDeckhandPercent, m.BailTwoDeckhandsPercent, m.BailAllDeckhandsPercent }, Is.EqualTo(new[] { 15f, 35f, 66f }));
            Assert.That(m.LanternAutoEnabled && m.LanternRefillEnabled, Is.True);
            Assert.That(m.LanternLightHour, Is.EqualTo(18f));
            m.Restore(1, 40f, 30f, 90f, false, false, 20f, 4f);
            Assert.That(new[] { m.BailOneDeckhandPercent, m.BailTwoDeckhandsPercent, m.BailAllDeckhandsPercent }, Is.EqualTo(new[] { 30f, 30f, 90f }), "put back in order");
            Assert.That(m.LanternAutoEnabled && m.LanternRefillEnabled, Is.True, "version 1 predates the lantern switches");
            m.Restore(3, 10f, 20f, 30f, false, true, 20.1f, 4f);
            Assert.That(m.LanternAutoEnabled, Is.False);
            Assert.That(m.LanternLightHour, Is.EqualTo(20f));
            Assert.That(m.LanternExtinguishHour, Is.EqualTo(4f));
            m.RestoreCaulk(3, false, 40f);
            Assert.That((m.CaulkEnabled, m.CaulkStartDamagePercent), Is.EqualTo((true, 15f)), "version 3 predates caulking");
            m.RestoreCaulk(4, false, 140f);
            Assert.That((m.CaulkEnabled, m.CaulkStartDamagePercent), Is.EqualTo((false, 100f)), "clamped to 100");

            var s = new StewardSettings();
            s.Restore(0, 10f, 10f, true);
            Assert.That((s.ThirstLimitPercent, s.HungerLimitPercent, s.TuckInEnabled), Is.EqualTo((50f, 50f, false)));
            s.Restore(1, 120f, 30f, true);
            Assert.That((s.ThirstLimitPercent, s.HungerLimitPercent, s.TuckInEnabled), Is.EqualTo((100f, 30f, false)), "tuck-in came with version 2");
            s.Restore(2, 20f, 30f, true);
            Assert.That(s.TuckInEnabled, Is.True);
            s.RestoreRouse(3, true, 9f);
            Assert.That((s.RouseEnabled, s.RouseHour), Is.EqualTo((false, 6f)), "rouse came with version 4");
            s.RestoreRouse(4, true, 4.6f);
            Assert.That((s.RouseEnabled, s.RouseHour), Is.EqualTo((true, 4.5f)), "quarter hours");
            Assert.That(s.ColdPillowEnabled, Is.False, "cold pillow is off by default");
            Assert.That(s.ThrowOutRotten, Is.True, "rotten food goes overboard by default");
            s.RestoreThrowOutRotten(5, false);
            Assert.That(s.ThrowOutRotten, Is.False);
            s.RestoreThrowOutRotten(4, false);
            Assert.That(s.ThrowOutRotten, Is.True, "it came with version 5: on in older saves");

            var f = new FirstOfficerSettings();
            f.Restore(0, false, true);
            Assert.That((f.AutoTrimEnabled, f.StandingOrdersEnabled), Is.EqualTo((true, false)));
            f.Restore(1, false, true);
            Assert.That((f.AutoTrimEnabled, f.StandingOrdersEnabled), Is.EqualTo((false, true)));
        }

        [Test]
        public void StandingOrdersWaitWhileSheIsMooredOrAnchored()
        {
            var f = new FirstOfficerSettings();
            f.SetStandingOrders(true);
            Assert.That(f.TickStoodDown(false, 1000f), Is.False, "under way");
            Assert.That(f.StandingOrdersActive, Is.True);

            Assert.That(f.TickStoodDown(true, 1f), Is.True);
            Assert.That((f.StandingOrdersEnabled, f.StandingOrdersActive), Is.EqualTo((true, false)), "the setting stays on");
            Assert.That(f.TickStoodDown(true, 1000f), Is.False);
            Assert.That(f.TickStoodDown(false, 2f), Is.False, "a line being shifted");
            Assert.That(f.TickStoodDown(true, 1f), Is.False);
            Assert.That(f.TickStoodDown(false, 2f), Is.False, "counted afresh");
            Assert.That(f.TickStoodDown(false, 1f), Is.True);
            Assert.That(f.StandingOrdersActive, Is.True);
        }

        [Test]
        public void TheCaptainsChoiceOfStandingOrdersAtTheBerthStands()
        {
            var f = new FirstOfficerSettings();
            foreach (bool choice in new[] { true, false })
            {
                f.SetStandingOrders(!choice);
                f.TickStoodDown(true, 1f);
                f.SetStandingOrders(choice);
                Assert.That(f.StandingOrdersActive, Is.False, "she is still fast");
                f.TickStoodDown(false, 3f);
                Assert.That(f.StandingOrdersActive, Is.EqualTo(choice));
            }
        }

        [TestCase(true, TestName = "StandingOrdersWaitThroughALoadAtTheBerth")]
        [TestCase(false, TestName = "StandingOrdersWaitThroughALoadAtTheBerth_SavesThatTurnedThemOff")]
        public void StandingOrdersWaitThroughALoad(bool savedEnabled)
        {
            var f = new FirstOfficerSettings();
            f.Restore(1, true, savedEnabled, true);
            Assert.That((f.StandingOrdersEnabled, f.StandingOrdersActive), Is.EqualTo((true, false)));
            Assert.That(f.TickStoodDown(false, 30f), Is.False, "the game hasn't made the lines fast yet");
            Assert.That(f.TickStoodDown(true, 1f), Is.False);
            Assert.That(f.TickStoodDown(false, 3f), Is.True, "cast off");

            f.Restore(1, true, savedEnabled, true);
            Assert.That(f.TickStoodDown(false, 90f), Is.True, "no line was ever fast");
            f.Restore(1, true, savedEnabled);
            Assert.That(f.StandingOrdersActive, Is.EqualTo(savedEnabled), "not fast when saved");
        }

        [Test]
        public void ThePilotsLimitServesEveryCourseTheCrewPick()
        {
            var p = new PilotSettings();
            Assert.That((p.ClosestWindPoints, p.ClosestWindDegrees), Is.EqualTo((3, 33.75f)), "the wind ignored on headings only");
            p.SetWindResponsePoints(5);
            Assert.That((p.ClosestWindPoints, p.ClosestWindDegrees), Is.EqualTo((5, 56.25f)));
            p.SetWindResponsePoints(0);
            Assert.That(p.ClosestWindPoints, Is.EqualTo(3));
        }

        [Test]
        public void TheFirstOfficersOldLimitGoesToThePilot()
        {
            int After(int pilot, int firstOfficer)
            {
                var p = new PilotSettings();
                p.RestorePolicies(pilot, firstOfficer);
                return p.WindResponsePoints;
            }
            Assert.That(After(0, 5), Is.EqualTo(5), "the Captain's choice is kept");
            Assert.That(After(0, 3), Is.EqualTo(0), "the default was nobody's choice, and serves anyway");
            Assert.That(After(4, 6), Is.EqualTo(4), "the Pilot's own goes first");
            Assert.That(After(0, 0), Is.EqualTo(0), "saves since");
        }

        [Test]
        public void ChangingTackIsATackByDefault()
        {
            var f = new FirstOfficerSettings();
            Assert.That(f.DestinationWear, Is.False);
            f.RestorePolicies(true);
            Assert.That(f.DestinationWear, Is.True);
        }

        [Test]
        public void PilotWindResponseIgnoresTheWindByDefaultAndClamps()
        {
            var p = new PilotSettings();
            Assert.That((p.WindResponsePoints, p.WindResponseEnabled), Is.EqualTo((0, false)));
            p.SetWindResponsePoints(3);
            Assert.That((p.WindResponseEnabled, p.WindResponseDegrees), Is.EqualTo((true, 33.75f)));
            p.SetWindResponsePoints(12);
            Assert.That(p.WindResponsePoints, Is.EqualTo(8));
            p.SetWindResponsePoints(-1);
            Assert.That(p.WindResponsePoints, Is.EqualTo(0));
            p.RestorePolicies(5);
            Assert.That(p.WindResponsePoints, Is.EqualTo(5));
            p.RestorePolicies(0);
            Assert.That(p.WindResponseEnabled, Is.False, "saves from before the policy");
        }

        [Test]
        public void ThePilotTakesTheHelmOnceTheCaptainHasLetGo()
        {
            Assert.That(new PilotSettings().TakesHelmBack, Is.True, "the default");

            var c = new CaptainAtHelm();
            Assert.That(c.Tick(false, false, 100), Is.False, "the Captain never had the wheel");
            c.Tick(true, false, 101);
            Assert.That((c.Tick(false, false, 103), c.Steering), Is.EqualTo((false, true)), "only just let go");
            c.Tick(true, false, 104);
            Assert.That(c.Tick(false, false, 107.9), Is.False, "gripped again: counted from the last touch");
            Assert.That((c.Tick(false, false, 108), c.Steering), Is.EqualTo((true, false)));
            Assert.That(c.Tick(false, false, 109), Is.False, "once");
        }

        [Test]
        public void AnOrderGivenAtTheWheelIsKeptAndOneOrderedOffIsNotTakenBack()
        {
            var c = new CaptainAtHelm();
            c.NoteOrder();
            c.Tick(true, false, 10);
            Assert.That(c.Ordered, Is.False, "ordered before the Captain took the wheel");
            c.NoteOrder();
            Assert.That((c.Tick(false, false, 14), c.Ordered), Is.EqualTo((true, true)));
            c.Tick(true, false, 20);
            Assert.That(c.Ordered, Is.False, "a new turn at the wheel");
            c.Forget();
            Assert.That(c.Tick(false, false, 30), Is.False, "ordered off meanwhile");
        }

        [Test]
        public void AWheelTheCaptainLockedStaysTheirsUntilTheyTakeItAgainAndLetGo()
        {
            var c = new CaptainAtHelm();
            Assert.That((c.Tick(false, true, 5), c.Steering), Is.EqualTo((false, false)), "locked, but not by the Captain");
            c.Tick(true, false, 10);
            Assert.That((c.Tick(false, true, 11), c.Tick(false, true, 300), c.Steering), Is.EqualTo((false, false, true)));
            c.Tick(true, false, 301);
            Assert.That(c.Tick(false, false, 304), Is.False, "only just let go");
            Assert.That(c.Tick(false, false, 305), Is.True);
        }

        [Test]
        public void NavigatorInstrumentsAreAllAllowedByDefaultAndToggleAlone()
        {
            var methods = Instruments.All;
            var n = new NavigatorSettings();
            Assert.That(methods.All(n.IsAllowed), Is.True);
            n.SetAllowed(Instruments.Quadrant, false);
            n.SetAllowed(Instruments.ChipLog, false);
            n.SetAllowed(Instruments.ChipLog, false);
            Assert.That(methods.Where(m => !n.IsAllowed(m)), Is.EquivalentTo(new[] { Instruments.Quadrant, Instruments.ChipLog }));
            n.SetAllowed(Instruments.Quadrant, true);
            Assert.That(methods.Where(m => !n.IsAllowed(m)), Is.EqualTo(new[] { Instruments.ChipLog }));

            var restored = new NavigatorSettings();
            restored.RestorePolicies(n.SaveDisallowed(), n.DisallowedMask);
            Assert.That(methods.Where(m => !restored.IsAllowed(m)), Is.EqualTo(new[] { Instruments.ChipLog }));
            restored.RestorePolicies(null, 0);
            Assert.That(methods.All(restored.IsAllowed), Is.True, "saves from before the policy");
        }

        [Test]
        public void CargoLoadDirectionIsForeToAftByDefault()
        {
            var s = new SupercargoSettings();
            Assert.That(s.LoadDirection, Is.EqualTo(CargoLoadDirection.ForeToAft));
            s.RestorePolicies((int)CargoLoadDirection.AftToFore);
            Assert.That(s.LoadDirection, Is.EqualTo(CargoLoadDirection.AftToFore));
            s.RestorePolicies(0);
            Assert.That(s.LoadDirection, Is.EqualTo(CargoLoadDirection.ForeToAft), "saves from before the policy");
            s.RestorePolicies(7);
            Assert.That(s.LoadDirection, Is.EqualTo(CargoLoadDirection.ForeToAft), "unknown values");
        }

        [Test]
        public void LayeringClosedHoldsIsOffByDefault() =>
            Assert.That(new SupercargoSettings().LayerEnclosedHolds, Is.False, "older saves keep packing tight from one end");

        [Test]
        public void StandingTheFirstLayerOnEndIsOffByDefault() =>
            Assert.That(new SupercargoSettings().StandFirstLayer, Is.False, "older saves keep laying crates flat");

        [Test]
        public void HiringDockhandsIsOffByDefault() =>
            Assert.That(new SupercargoSettings().HireDockhands, Is.False, "it costs money: the Captain's choice");

        [Test]
        public void MaxHeelPolicyIsOffByDefaultAndSnapsToFiveDegrees()
        {
            var f = new FirstOfficerSettings();
            Assert.That(f.MaxHeelEnabled, Is.False, "off by default (and in saves from before the policy)");
            f.SetMaxHeelDegrees(13f);
            Assert.That(f.MaxHeelDegrees, Is.EqualTo(15f));
            f.SetMaxHeelDegrees(3f);
            Assert.That(f.MaxHeelDegrees, Is.EqualTo(5f));
            f.SetMaxHeelDegrees(80f);
            Assert.That(f.MaxHeelDegrees, Is.EqualTo(30f));
            f.SetMaxHeelDegrees(1f);
            Assert.That((f.MaxHeelEnabled, f.MaxHeelDegrees), Is.EqualTo((false, 0f)));
            f.SetMaxHeelDegrees(float.NaN);
            Assert.That(f.MaxHeelEnabled, Is.False);
        }
    }

    [TestFixture]
    public class PanicClockTests
    {
        [Test]
        public void LastsFiveMinutesAndWearsOffOnce()
        {
            float now = 10f;
            var panic = new PanicClock(() => now);
            Assert.That(panic.IsActive, Is.False);
            Assert.That(panic.Activate(), Is.True);
            Assert.That(panic.Activate(), Is.False, "already on");
            now += 100f;
            Assert.That(panic.RemainingSeconds, Is.EqualTo(200f));
            Assert.That(panic.Expire(), Is.False);
            now += 200f;
            Assert.That(panic.Expire(), Is.True);
            Assert.That(panic.Expire(), Is.False, "only once");
            Assert.That(panic.IsActive, Is.False);
            Assert.That(panic.RemainingSeconds, Is.EqualTo(0f));
        }

        [Test]
        public void RestoresTheTimeLeft()
        {
            float now = 50f;
            var panic = new PanicClock(() => now);
            panic.Restore(30f);
            Assert.That(panic.IsActive && panic.RemainingSeconds == 30f, Is.True);
            panic.Restore(0f);
            Assert.That(panic.IsActive, Is.False);
        }
    }

    [TestFixture]
    public class DayCooldownsTests
    {
        [Test]
        public void ReadyAgainFromTheDayAndSnapshotsDropExpired()
        {
            int day = 3;
            var c = new DayCooldowns(() => day);
            Assert.That(c.IsReady("Gold Rock"), Is.True);
            Assert.That(c.IsReady(null), Is.False);
            c.Start("Gold Rock", 7);
            day = 9;
            Assert.That(c.IsReady("Gold Rock"), Is.False);
            Assert.That(c.Snapshot(), Is.EqualTo(new Dictionary<string, int> { { "Gold Rock", 10 } }));
            day = 10;
            Assert.That(c.IsReady("Gold Rock"), Is.True);
            Assert.That(c.Snapshot(), Is.Empty);

            c.Restore(new Dictionary<string, int> { { "a", 11 }, { "b", 10 }, { "", 20 } });
            Assert.That(c.Snapshot().Keys, Is.EquivalentTo(new[] { "a" }));
        }
    }

    [TestFixture]
    public class NavigatorLogTests
    {
        private float _hours = 48f;
        private NavigatorLog NewLog() => new NavigatorLog(() => _hours);

        [Test]
        public void KeepsTheLastThreeResultsNewestFirst()
        {
            var log = NewLog();
            foreach (var r in new[] { "1", "2", "3", "4" })
                log.AddResult(r);
            Assert.That(log.RecentResults, Is.EqualTo(new[] { "4", "3", "2" }));
        }

        [Test]
        public void AFrequentReadingKeepsOneLine()
        {
            var log = NewLog();
            log.AddResult("fix A");
            log.AddResult("fix B");
            log.AddResultReplacing("log 5", r => r.StartsWith("log"));
            log.AddResultReplacing("log 6", r => r.StartsWith("log"));
            Assert.That(log.RecentResults, Is.EqualTo(new[] { "log 6", "fix B", "fix A" }), "the fixes stay");
        }

        [Test]
        public void ASessionsReadingsShareALine()
        {
            var log = NewLog();
            NavigationResult Lon() => new NavigationResult(Instruments.Chronometer, 2, 12f, false, 0f, true, -6f) { TakenBy = "Eadric" };
            NavigationResult Lat() => new NavigationResult(Instruments.SunCompass, 2, 12.4f, true, 42.25f, false, 0f, true) { TakenBy = "Eadric" };
            void Take(NavigationResult r, double hours) => log.AddFix(log.Sessions.Add(r, hours, "ship", false));
            Take(Lon(), 60);
            log.AddResult("chip log");
            Take(Lat(), 60.4);
            Assert.That(log.RecentResults, Is.EqualTo(new[] { "D2-Day-1 H12:24 Chronometer+Sun Compass\n42° 15' N  6° 00' W", "chip log" }));
            Take(Lat(), 63.1);
            Assert.That(log.RecentResults[0], Is.EqualTo("D2-Day-2 H12:24 Sun Compass\n42° 15' N"), "over three hours after the first");
            Assert.That(log.RecentResults.Count, Is.EqualTo(3));
        }

        [Test]
        public void ToolCooldownsRunByGameHours()
        {
            var log = NewLog();
            Assert.That(log.IsToolOnCooldown("Quadrant"), Is.False);
            Assert.That(log.ToolCooldownProgress("Quadrant"), Is.EqualTo(1f));
            log.StartToolCooldown("Quadrant", 8f);
            Assert.That(log.IsToolOnCooldown("Quadrant"), Is.True);
            Assert.That(log.ToolCooldownProgress("Quadrant"), Is.EqualTo(0f));
            _hours += 2f;
            Assert.That(log.ToolCooldownProgress("Quadrant"), Is.EqualTo(0.25f));
            Assert.That(log.IsToolOnCooldown("SunCompass"), Is.False, "per tool");
            _hours += 6f;
            Assert.That(log.IsToolOnCooldown("Quadrant"), Is.False);
            Assert.That(log.ToolCooldownProgress("Quadrant"), Is.EqualTo(1f));
        }

        [Test]
        public void VisitedPortsRoundTrip()
        {
            var log = NewLog();
            log.VisitPort("Gold Rock");
            log.VisitPort("");
            Assert.That(log.HasVisitedPort("Gold Rock") && !log.HasVisitedPort("Dragon Cliffs"), Is.True);
            var other = NewLog();
            other.RestoreVisitedPorts(new Dictionary<string, bool>(log.VisitedPortsSnapshot()) { { "False Port", false } });
            Assert.That(other.VisitedPortsSnapshot().Keys, Is.EquivalentTo(new[] { "Gold Rock" }));
        }

        [Test]
        public void IslandsAverageTheirReadingsAndRestoreWithoutEmptyOnes()
        {
            var log = NewLog();
            log.AddIslandReading("k1", "Old", true, 10f, false, 0f);
            log.AddIslandReading("k1", "Gold Rock", true, 12f, true, -30f);
            var island = log.Islands["k1"];
            Assert.That(island.Name, Is.EqualTo("Gold Rock"), "renamed to the latest");
            // The newer reading weighs 1, the older 0.65.
            Assert.That(island.Latitude, Is.EqualTo((12f + 10f * 0.65f) / 1.65f).Within(1e-4f));
            Assert.That((island.Longitude, island.LatitudeCount, island.LongitudeCount), Is.EqualTo((-30f, 2, 1)));
            log.AddIslandReading("k2", null, true, 5f, false, 0f);
            Assert.That(log.PlottedIslands().Select(i => i.Key), Is.EqualTo(new[] { "k1" }), "only islands with both coordinates");
            Assert.That(log.Islands["k2"].DisplayName, Is.EqualTo("Island"));

            var restored = NewLog();
            restored.RestoreIsland("k1", "Gold Rock", 22f, 2, -30f, 1);
            restored.RestoreIsland("k3", "Nothing", 0f, 0, 0f, 0);
            Assert.That(restored.Islands.Keys, Is.EquivalentTo(new[] { "k1" }));
            Assert.That(restored.Islands["k1"].Latitude, Is.EqualTo(11f));
        }

        [Test]
        public void HourWindows()
        {
            Assert.That(WatchClock.IsHourInWindow(23f, 18f, 6f), Is.True, "wraps midnight");
            Assert.That(WatchClock.IsHourInWindow(6f, 18f, 6f), Is.False, "end excluded");
            Assert.That(WatchClock.IsHourInWindow(12f, 11f, 13f), Is.True);
            Assert.That(WatchClock.IsHourInWindow(3f, 5f, 5f), Is.True, "equal ends: all day");
            Assert.That(NavigatorLog.IsNearLocalNoon(12.9f), Is.True);
            Assert.That(NavigatorLog.IsNearLocalNoon(13.5f), Is.False);
        }
    }

    [TestFixture]
    public class PortCrewPoolsTests
    {
        private int _day = 10;
        private readonly HashSet<string> _aboard = new HashSet<string>();
        private int _drawn;

        // One fixture runs them all: each begins on day 10, with nobody aboard.
        [SetUp]
        public void Begin()
        {
            _day = 10;
            _aboard.Clear();
        }

        private PortCrewPools NewPools() => new PortCrewPools(() => _day,
            hub => new Crewman("Recruit" + (++_drawn), hub ? ShipRole.Navigator : ShipRole.Deckhand, new System.Random(_drawn)),
            id => _aboard.Contains(id));

        [Test]
        public void HubsOfferFiveOthersOneAndAVisitKeepsThePool()
        {
            var pools = NewPools();
            var hub = pools.PoolAt("Fort Aestrin", hub: true);
            Assert.That(hub.Count, Is.EqualTo(5));
            Assert.That(pools.PoolAt("Fort Aestrin", hub: true), Is.SameAs(hub), "drawn once");
            Assert.That(pools.PoolAt("Gold Rock", hub: false).Count, Is.EqualTo(1));
        }

        [Test]
        public void CrewHeldOutlastTheWeeklyDrawUntilTheirDaysAreUp()
        {
            var pools = NewPools();
            pools.IsRefreshDue();
            var others = pools.PoolAt("Fort Aestrin", hub: true).ToList();
            var held = new Crewman("Held", ShipRole.Steward, new System.Random(1));
            pools.Add("Gold Rock", false, held, 14);
            pools.Hold(others[0].Id, 14);
            foreach (int day in new[] { 17, 23 })
            {
                _day = day;
                pools.RefreshAll(null);
                Assert.That(pools.PoolAt("Gold Rock", false), Is.EqualTo(new[] { held }), "day " + day);
                Assert.That(pools.PoolAt("Fort Aestrin", true).Count, Is.EqualTo(5));
                Assert.That(pools.PoolAt("Fort Aestrin", true).Intersect(others), Is.EqualTo(new[] { others[0] }));
            }
            _day = 24;
            pools.RefreshAll(null);
            Assert.That(pools.PoolAt("Gold Rock", false), Has.No.Member(held));
            Assert.That(pools.Holds, Is.Empty);
        }

        [Test]
        public void HoldsAreSaved()
        {
            var pools = NewPools();
            pools.Add("Gold Rock", false, new Crewman("Held", ShipRole.Steward, new System.Random(1)), 14);
            var back = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData { portCrewHolds = pools.Holds }));
            Assert.That(back.portCrewHolds, Is.EqualTo(pools.Holds));
            var old = ModSaveIO.FromJson(ModSaveIO.ToJson(new VirtualCrewSaveData()));
            pools.RestoreHolds(old.portCrewHolds);
            Assert.That(pools.Holds, Is.Empty, "a save from before");
        }

        [Test]
        public void OneHiredIsNoLongerHeld()
        {
            var pools = NewPools();
            var held = new Crewman("Held", ShipRole.Steward, new System.Random(1));
            pools.Add("Gold Rock", false, held, 14);
            pools.Pools["Gold Rock"].Remove(held);
            pools.RefreshAll(null);
            Assert.That(pools.Holds, Is.Empty);
        }

        [Test]
        public void OneSentForIsNoFoolAtTheirTradeAndBlustersNoLess()
        {
            for (int seed = 0; seed < 50; seed++)
            {
                var plain = new Crewman("Sent", ShipRole.Navigator, new System.Random(seed));
                var sent = plain.WithLeast(3, new[] { "D", "I" });
                Assert.That((sent.Id, sent.Name, sent.Role, sent.ModelIndex), Is.EqualTo((plain.Id, plain.Name, plain.Role, plain.ModelIndex)));
                Assert.That(sent.BaseDexterity, Is.EqualTo(System.Math.Max(3, plain.BaseDexterity)));
                Assert.That(sent.BaseIntelligence, Is.EqualTo(System.Math.Max(3, plain.BaseIntelligence)));
                Assert.That(sent.AdvIntelligence - sent.BaseIntelligence, Is.EqualTo(plain.AdvIntelligence - plain.BaseIntelligence));
                Assert.That((sent.BaseStrength, sent.BaseConstitution, sent.BaseWisdom, sent.BaseCharisma),
                    Is.EqualTo((plain.BaseStrength, plain.BaseConstitution, plain.BaseWisdom, plain.BaseCharisma)));
            }
        }

        [Test]
        public void LegendaryCrewWaitOnlyAtHomeAndNotWhenAboard()
        {
            var pytheas = LegendaryCrewCatalog.All.First(d => d.HomePort == "Chronos");
            var pools = NewPools();
            var home = pools.PoolAt("Chronos", hub: false);
            Assert.That(home.Count(c => c.Id == pytheas.Id), Is.EqualTo(1));
            pools.PoolAt("Chronos", hub: false);
            Assert.That(home.Count(c => c.Id == pytheas.Id), Is.EqualTo(1), "not added twice");

            pools.Remove(pytheas.Id);
            _aboard.Add(pytheas.Id);
            pools.PoolAt("Chronos", hub: false);
            Assert.That(home.Any(c => c.Id == pytheas.Id), Is.False, "aboard: not waiting");

            // Fired at another port, a legendary goes home; anyone else stays where they were let go.
            _aboard.Remove(pytheas.Id);
            var legend = LegendaryCrewCatalog.Create(pytheas);
            Assert.That(pools.Return(legend, "Gold Rock"), Is.EqualTo("Chronos"));
            var plain = new Crewman("Bob", ShipRole.Deckhand, new System.Random(1));
            Assert.That(pools.Return(plain, "Gold Rock"), Is.EqualTo("Gold Rock"));
            Assert.That(pools.Pools["Gold Rock"], Has.Member(plain));
            Assert.That(pools.Return(new Crewman("Al", ShipRole.Deckhand, new System.Random(2)), null), Is.Null, "no port, nowhere to wait");
        }

        [Test]
        public void RedrawsEveryKnownPortWeekly()
        {
            var pools = NewPools();
            Assert.That(pools.IsRefreshDue(), Is.False, "the first day seen is the baseline");
            Assert.That(pools.LastRefreshDay, Is.EqualTo(10));
            var before = pools.PoolAt("Gold Rock", hub: false)[0];
            _day = 16;
            Assert.That(pools.IsRefreshDue(), Is.False);
            Assert.That(pools.DaysUntilRefresh(16 * 24f + 12f), Is.EqualTo(1), "half a day left rounds up");
            _day = 17;
            Assert.That(pools.IsRefreshDue(), Is.True);
            pools.RefreshAll(new Dictionary<string, bool> { { "Fort Aestrin", true } });
            Assert.That(pools.Pools["Fort Aestrin"].Count, Is.EqualTo(5));
            Assert.That(pools.Pools["Gold Rock"].Count, Is.EqualTo(1), "a port seen before is redrawn too");
            Assert.That(pools.Pools["Gold Rock"][0], Is.Not.SameAs(before));
            Assert.That(pools.LastRefreshDay, Is.EqualTo(17));
            Assert.That(pools.DaysUntilRefresh(17 * 24f), Is.EqualTo(7));
        }

        [Test]
        public void RestorePlacesLegendaryCrewAndKeepsTheDay()
        {
            var pools = NewPools();
            pools.RestoreLastRefreshDay(4);
            var nelson = LegendaryCrewCatalog.All.First(d => d.Role == ShipRole.ChiefOfficer);
            pools.Restore(new Dictionary<string, List<Crewman>>
            {
                { "Gold Rock", new List<Crewman> { LegendaryCrewCatalog.Create(nelson) } },
                { nelson.HomePort, new List<Crewman>() },
            }, pools.LastRefreshDay);
            Assert.That(pools.LastRefreshDay, Is.EqualTo(4));
            Assert.That(pools.Pools["Gold Rock"], Is.Empty, "a legendary away from home is sent back");
            Assert.That(pools.Pools[nelson.HomePort].Select(c => c.Id), Is.EqualTo(new[] { nelson.Id }));
        }
    }
}
