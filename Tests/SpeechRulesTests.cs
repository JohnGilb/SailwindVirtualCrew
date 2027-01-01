using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>Crew speech, phase 9: legendary crew's own lines and one-off "(first)" lines.</summary>
    [TestFixture]
    public class SpeechRulesTests
    {
        private static Crewman Make(string name, string id) =>
            new Crewman(name, ShipRole.Lookout, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, id: id);

        private static LineLibrary Lib(string text)
        {
            var lib = LineLibrary.Parse(text);
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            return lib;
        }

        private static LinePicker Picker(LineLibrary lib) => new LinePicker(lib, new SystemRandom(3), new ManualClock());

        [Test]
        public void ALegendaryCrewmanHasTheirOwnLines()
        {
            var lib = Lib("[ack]\nAye.\n[legend.rodrigo_de_triana.ack]\nTierra! Er, aye.");
            var picker = Picker(lib);
            var rodrigo = Make("Rodrigo de Triana", "legendary-rodrigo-de-triana");
            var anyone = Make("Ama", "ama");
            Assert.That(LineContext.LegendKey(rodrigo.Id), Is.EqualTo("rodrigo_de_triana"));
            Assert.That(LineContext.LegendKey("legendary-nobody"), Is.Null, "only the catalogue's legends");
            Assert.That(picker.Pick("ack", new LineContext().WithSpeaker(rodrigo, false)).Text, Is.EqualTo("Tierra! Er, aye."));
            Assert.That(picker.Pick("ack", new LineContext().WithSpeaker(anyone, false)).Text, Is.EqualTo("Aye."));
        }

        [Test]
        public void ALegendFallsBackWhenTheirOwnLinesDontFit()
        {
            var lib = Lib("[ack]\nAye.\n[legend.rodrigo_de_triana.ack]\n(time=night) Night eyes, Captain.");
            var rodrigo = Make("Rodrigo de Triana", "legendary-rodrigo-de-triana");
            Assert.That(Picker(lib).Pick("ack", new LineContext().Set("time", "morning").WithSpeaker(rodrigo, false)).Text, Is.EqualTo("Aye."));
        }

        [Test]
        public void AFirstLineWinsOnceForEachCrewman()
        {
            var lib = Lib("[react.storm_in]\n@cooldown 0s\nBlow, then.\n(first) My first real storm!");
            var picker = Picker(lib);
            var ama = Make("Ama", "ama");
            var brann = Make("Brann", "brann");
            Assert.That(picker.Pick("react.storm_in", new LineContext().WithSpeaker(ama, true)).Text, Is.EqualTo("My first real storm!"));
            Assert.That(ama.SaidFirsts, Does.Contain("react.storm_in"));
            for (int i = 0; i < 5; i++)
                Assert.That(picker.Pick("react.storm_in", new LineContext().WithSpeaker(ama, true)).Text, Is.EqualTo("Blow, then."));
            Assert.That(picker.Pick("react.storm_in", new LineContext().WithSpeaker(brann, false)).Text, Is.EqualTo("My first real storm!"), "each crewman has their own first");
            Assert.That(picker.Pick("react.storm_in", new LineContext()).Text, Is.EqualTo("Blow, then."), "no speaker, no first");
        }

        // ------------------------------------------------------------------ the director's rules

        [TestCase("ack", true)]
        [TestCase("bark.sail.haul", true)]
        [TestCase("bark.lookout.collision", true)]
        [TestCase("bark.lookout.vessel_collision", true)]
        [TestCase("fail.busy", true)]
        [TestCase("react.panic", true)]
        [TestCase("react.player_overboard", true)]
        [TestCase("react.land_sighted", false)]
        [TestCase("chat.weather", false)]
        [TestCase("look.status", false)]
        [TestCase("idle.mutter", false)]
        [TestCase("status.tired", false)]
        public void InAPanicOnlyOrdersAndAlarms(string key, bool allowed) =>
            Assert.That(SpeechRules.AllowedDuringPanic(key), Is.EqualTo(allowed));

        [Test]
        public void TheDecksMustMatch()
        {
            Assert.That(SpeechRules.SameDeck(true, false), Is.False, "below decks, the Captain on deck");
            Assert.That(SpeechRules.SameDeck(false, true), Is.False);
            Assert.That(SpeechRules.SameDeck(true, true), Is.True);
            Assert.That(SpeechRules.SameDeck(null, true), Is.True, "unknown: heard");
            Assert.That(SpeechRules.IsAlarm("bark.lookout.collision"), Is.True);
            Assert.That(SpeechRules.IsAlarm("bark.lookout.vessel_collision"), Is.True);
            Assert.That(SpeechRules.IsAlarm("bark.lookout.vessel"), Is.False, "a warning, not yet the alarm");
        }

        [TestCase(false, 53f, "bark.lookout.shoal")]
        [TestCase(false, 10f, "bark.lookout.collision")]
        [TestCase(true, 53f, "bark.lookout.vessel")]
        [TestCase(true, 10f, "bark.lookout.vessel_collision")]
        public void AVesselAheadIsNotCalledShallows(bool vessel, float seconds, string key) =>
            Assert.That(SpeechRules.HazardKey(vessel, seconds), Is.EqualTo(key));

        [TestCase("BOAT dhow small (10) (trader)", true)]
        [TestCase("BOAT NPC junk small (110)", true)]
        [TestCase("BOAT medi medium (50)", true)]
        [TestCase("stone dock (15)", false)]
        [TestCase("Terrain", false)]
        [TestCase(null, false)]
        public void AVesselIsKnownByItsName(string name, bool vessel) =>
            Assert.That(SpeechRules.IsVesselName(name), Is.EqualTo(vessel));

        // ------------------------------------------------------------------ role words

        [Test]
        public void PositionsAndDaysAsANavigatorSaysThem()
        {
            Assert.That(RoleWords.Latitude(34.4), Is.EqualTo("34 degrees north"));
            Assert.That(RoleWords.Latitude(-1.2), Is.EqualTo("1 degree south"));
            Assert.That(RoleWords.Longitude(-12.6), Is.EqualTo("13 degrees west"));
            Assert.That(RoleWords.Days(0.2), Is.EqualTo("less than half a day"));
            Assert.That(RoleWords.Days(0.6), Is.EqualTo("half a day"));
            Assert.That(RoleWords.Days(1.0), Is.EqualTo("a day"));
            Assert.That(RoleWords.Days(1.5), Is.EqualTo("a day and a half"));
            Assert.That(RoleWords.Days(3.4), Is.EqualTo("3 days"));
        }

        [TestCase(StandingOrderWindState.PortBeam, "Port Beam")]
        [TestCase(StandingOrderWindState.StbdRun, "Starboard Run")]
        [TestCase(StandingOrderWindState.StbdClose, "Starboard Close")]
        [TestCase(StandingOrderWindState.HeelAbove20, "heel over 20 degrees")]
        [TestCase(StandingOrderWindState.HeelAbove30, "heel over 30 degrees")]
        [TestCase(StandingOrderWindState.WaterAbove30, "water over 30 percent")]
        public void AStandingOrderIsNamedAsASailorSaysIt(StandingOrderWindState state, string spoken) =>
            Assert.That(StandingOrderStates.SpokenLabel(state), Is.EqualTo(spoken));

        [Test]
        public void DaysToGoFollowTheGameClock()
        {
            // 9000 m at 5 m/s is 1800 s; at 0.04 game hours a second, 72 game hours: 3 days.
            Assert.That(RoleWords.DaysToGo(9000, 5, 0.04), Is.EqualTo(3).Within(1e-9));
            Assert.That(RoleWords.DaysToGo(9000, 0.1, 0.04), Is.Null, "barely moving");
        }

        [Test]
        public void InIronsIsHeadToWindWithNoWayOn()
        {
            Assert.That(Irons.Stalled(10, 0.2), Is.True);
            Assert.That(Irons.Stalled(-15, 0.4), Is.True);
            Assert.That(Irons.Stalled(10, 3), Is.False, "moving: a tack swinging through");
            Assert.That(Irons.Stalled(60, 0.2), Is.False, "off the wind: just slow");
        }

        [Test]
        public void TheBilgeBandsAreCrossedBothWays()
        {
            Assert.That(BilgeLevels.Band(0.02), Is.EqualTo("low"));
            Assert.That(BilgeLevels.Band(0.3), Is.EqualTo("high"));
            Assert.That(BilgeLevels.Band(0.6), Is.EqualTo("critical"));
            Assert.That(BilgeLevels.Crossed("normal", "high"), Is.EqualTo("high"));
            Assert.That(BilgeLevels.Crossed("high", "critical"), Is.EqualTo("critical"));
            Assert.That(BilgeLevels.Crossed("low", "critical"), Is.EqualTo("critical"));
            Assert.That(BilgeLevels.Crossed("critical", "low"), Is.EqualTo("low"), "pumped dry");
            Assert.That(BilgeLevels.Crossed("normal", "low"), Is.Null, "never was high");
            Assert.That(BilgeLevels.Crossed("critical", "high"), Is.Null, "falling, still high");
            Assert.That(BilgeLevels.Crossed(null, "critical"), Is.Null, "the first reading only records");
        }

        // ------------------------------------------------------------------ shipped lines

        /// <summary>Every section the code says from (docs/CrewLinesCatalogue.md) ships with lines.</summary>
        [Test]
        public void EverySectionTheCodeUsesShips()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(RepoRoot(), "Lines"));
            Assert.That(lib.Warnings, Is.Empty, lib.Summary());
            string[] keys =
            {
                "ack", "fail.no_path", "fail.exhausted", "fail.busy", "preempted", "done.mooring", "done.bail", "done.cargo",
                "bark.helm.take", "bark.helm.hand_over", "bark.helm.small_turn", "bark.helm.large_turn", "bark.helm.reroute",
                "bark.helm.arrived", "bark.helm.irons", "bark.helm.tack", "bark.helm.bear_away", "bark.helm.steady",
                "bark.helm.headed", "bark.helm.freed", "bark.helm.land", "bark.helm.close", "bark.helm.close_about", "bark.helm.fall_off",
                "pilot.policy.ask", "pilot.policy.cancel", "pilot.policy.wind.ask", "pilot.policy.wind.set", "pilot.policy.captain.ask", "pilot.policy.captain.set",
                "bark.helm.drowsy", "bark.helm.doze", "bark.helm.jolt", "bark.helm.poked",
                "bark.nav.noon_sight", "bark.nav.star_sight", "bark.nav.blocked", "bark.nav.plot_island", "bark.nav.fix", "bark.nav.line",
                "bark.nav.eta", "bark.nav.lost", "bark.nav.course",
                "look.nav.tide.high", "look.nav.tide.low", "look.nav.tide.rising", "look.nav.tide.falling", "look.nav.tide.none",
                "nav.policy.ask", "nav.policy.cancel", "nav.policy.set", "nav.policy.tools.ask", "nav.policy.tools.none",
                "nav.map.ask.name", "nav.map.ask.name.what", "nav.case.give", "nav.case.handsfull",
                "bark.lookout.post", "bark.lookout.maybe", "bark.lookout.land", "bark.lookout.lost", "bark.lookout.sail",
                "lookout.policy.ask", "lookout.policy.cancel", "lookout.policy.bell.ask", "lookout.policy.bell.set",
                "lookout.policy.ships.ask", "lookout.policy.ships.set", "lookout.policy.nearest.ask", "lookout.policy.nearest.set",
                "look.supercargo.cargo", "look.supercargo.none", "look.supercargo.report", "look.supercargo.contracts",
                "look.lookout.ships", "look.lookout.ship.underway", "look.lookout.ship.more", "look.lookout.ship.still",
                "bark.lookout.shoal", "bark.lookout.collision", "bark.lookout.vessel", "bark.lookout.vessel_collision",
                "bark.qm.water_threshold", "bark.qm.lantern_refill", "bark.qm.fuel_low", "react.supplies_low",
                "bark.cargo.sell_order", "supercargo.cargo.ask", "bark.steward.nutrition",
                "bark.fo.shift_change", "bark.fo.station", "bark.fo.standing_order", "bark.fo.ready_about", "bark.fo.back_sails", "bark.fo.docking_chart", "fo.docking_chart.ask", "fo.docking_chart.give", "fo.docking_chart.handsfull", "fo.docking_chart.return", "bark.fo.orders_on", "bark.fo.orders_off", "bark.fo.trim", "bark.fo.praise",
                "fo.dest.ask.mark", "fo.dest.mark.nothing", "fo.dest.mark.close", "fo.dest.mark.nopilot", "fo.dest.mark.order",
                "fo.dest.mark.sighting", "fo.dest.mark.ack", "bark.fo.mark_arrived", "look.pilot.dest.mark",
                "status.sleep", "status.wake", "status.tired", "status.exhausted", "status.crash", "status.handover",
                "idle.mutter", "react.night_watch", "react.crew_fired.farewell", "react.crew_fired.reply",
                // News that used to be the game's banner.
                "bark.qm.water_refill", "bark.cargo.load_plan", "bark.cargo.load_result", "bark.cargo.loaded",
                "bark.cargo.dockhands", "bark.cargo.dockhands_cannot_pay",
                "bark.cargo.no_dock_cargo", "bark.cargo.scavenge_plan", "bark.cargo.scavenge_result",
                "bark.cargo.nothing_to_scavenge", "bark.cargo.not_moored", "bark.cargo.nothing_to_sell", "bark.cargo.not_full",
                "fail.no_room", "fail.shore", "recruit.refused",
                "bark.kedge.start", "bark.kedge.letgo", "bark.kedge.set", "bark.kedge.stalled", "bark.kedge.home",
                "bark.kedge.dragged", "bark.kedge.no_hold", "bark.kedge.stopped", "fail.kedge",
                "qm.supply.quote", "qm.supply.cannot_pay", "qm.supply.none_here", "qm.supply.nothing", "qm.supply.bought",
                "bark.qm.resupply.bought", "bark.qm.resupply.cannot_pay", "bark.qm.resupply.none_here", "bark.qm.pack_food",
                "qm.supply.declined", "qm.policy.ask", "qm.policy.cancel", "qm.policy.set",
                "react.pay_missed", "react.pay_missed_long", "react.pay_resumed",
            };
            foreach (var key in keys)
                Assert.That(lib.Section(key)?.Lines.Count ?? 0, Is.GreaterThan(0), "[" + key + "] has lines");
        }

        /// <summary>Pytheas' own fixes are by the sun: after dark, by the quadrant or a mod's stars, they say a plain one.</summary>
        [TestCase("morning", true)]
        [TestCase("afternoon", true)]
        [TestCase("evening", false)]
        [TestCase("night", false)]
        public void PytheasCreditsTheSunOnlyByDay(string time, bool sun)
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(RepoRoot(), "Lines"));
            var pytheas = Make("Pytheas", "legendary-pytheas");
            for (int seed = 0; seed < 8; seed++)
            {
                var picker = new LinePicker(lib, new SystemRandom(seed), new ManualClock());
                var line = picker.Pick("bark.nav.fix", new LineContext().Set("lat", "31 degrees north").Set("time", time).WithSpeaker(pytheas, false));
                Assert.That(line, Is.Not.Null);
                Assert.That(line.Text.Contains("sun") || line.Text.Contains("gnomon"), Is.EqualTo(sun), line.Text);
            }
        }

        /// <summary>Set Destination at the dock: the First Officer says they put to sea first, tied up or on the way out.</summary>
        [Test]
        public void PuttingToSeaFirstAlwaysHasALine()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(RepoRoot(), "Lines"));
            foreach (string tied in new[] { "yes", "no" })
                for (int seed = 0; seed < 8; seed++)
                {
                    var picker = new LinePicker(lib, new SystemRandom(seed), new ManualClock());
                    var line = picker.Pick("fo.dest.depart", new LineContext().Set("destination", "Gold Rock City").Set("tied", tied));
                    Assert.That(line, Is.Not.Null, "tied " + tied);
                    Assert.That(line.Text, Does.Contain("Gold Rock City").And.Not.Contain("{"));
                    if (tied == "no") Assert.That(line.Text, Does.Not.Contain("cast off"));
                }
        }

        /// <summary>
        /// Making for what the lookout is tracking (docs/LookoutDestination.md): someone always has a line, whoever can
        /// answer, whether or not the land has a name, and no line leaves a blank.
        /// </summary>
        [Test]
        public void TheLookoutsMarkAlwaysHasALine()
        {
            var lib = new LineLibrary();
            lib.LoadFolder(System.IO.Path.Combine(RepoRoot(), "Lines"));
            string[] yesNo = { "yes", "no" };
            foreach (string named in yesNo)
                foreach (string answers in yesNo)
                    foreach (string beating in yesNo)
                        for (int seed = 0; seed < 8; seed++)
                        {
                            var picker = new LinePicker(lib, new SystemRandom(seed), new ManualClock());
                            var ctx = new LineContext().Set("direction", "northeast").Set("heading", "north").Set("pilot", "Ann")
                                .Set("named", named).Set("lookout_answers", answers).Set("beating", beating).Set("destination", "the lookout's mark");
                            if (answers == "yes") ctx.Set("lookout", "Ben");
                            if (named == "yes") ctx.Set("island", "Gold Rock City");
                            var keys = new System.Collections.Generic.List<string> { "fo.dest.mark.order", "fo.dest.mark.ack", "bark.fo.mark_arrived", "look.pilot.dest.mark" };
                            if (answers == "yes") keys.Add("fo.dest.mark.sighting");
                            foreach (string key in keys)
                            {
                                var line = picker.Pick(key, ctx);
                                Assert.That(line, Is.Not.Null, key + " named " + named + " answers " + answers + " beating " + beating);
                                Assert.That(line.Text, Does.Not.Contain("{"), key);
                                if (key == "fo.dest.mark.sighting")
                                    Assert.That(line.Text.Contains("Gold Rock City"), Is.EqualTo(named == "yes"), line.Text);
                            }
                        }
            Assert.That(lib.Section("bark.fo.mark_arrived").Lines.Count, Is.EqualTo(1));
            Assert.That(SpeechRules.AllowedDuringPanic("bark.fo.mark_arrived"), Is.True, "called even in a panic");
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
