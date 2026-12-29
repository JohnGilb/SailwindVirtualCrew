using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Each role's own calls (docs/CrewLinesCatalogue.md sections 3, 5–11, 13; AnimaleseIntegration.md phase 9):
    /// <list type="bullet">
    /// <item>the lookout: something glimpsed (bark.lookout.maybe), land identified (bark.lookout.land), lost from sight
    /// (bark.lookout.lost), another ship (bark.lookout.sail), shallows predicted ahead (bark.lookout.shoal) and, when
    /// close, the collision alarm (bark.lookout.collision), or another vessel in our path (bark.lookout.vessel,
    /// bark.lookout.vessel_collision);</item>
    /// <item>the navigator: a fix (bark.nav.fix), a line that makes none yet (bark.nav.line), an island plotted (bark.nav.plot_island), a sight that couldn't be
    /// taken (bark.nav.blocked), the days to the destination (bark.nav.eta), too long without a fix (bark.nav.lost);</item>
    /// <item>the pilot in irons (bark.helm.irons);</item>
    /// <item>the first officer: shift changes, posting a pilot or lookout, standing orders, auto-trim, and praise for
    /// work done in a storm; the crewman named answers (ack), and an off-going watch hands over (status.handover);</item>
    /// <item>the quartermaster: bilge bands, lantern fuel and the Captain's food and water running low;</item>
    /// <item>the steward: a nutrient the Captain lacks that nothing aboard supplies;</item>
    /// <item>orders: failures (fail.*), being preempted, long jobs done (done.*), the supercargo's sell order;</item>
    /// <item>idle crew muttering to themselves (idle.mutter).</item>
    /// </list>
    /// Game code calls the <c>On…</c> hooks; they are queued and played on the next speech tick, when the crew may talk.
    /// </summary>
    internal static class RoleWatch
    {
        private const string Phase = "Chatter";

        // Lookout.
        /// <summary>A new ship not worth a bell is still called this long after, once the lookout may talk.</summary>
        internal const float SailHoldSeconds = 60f;
        // Navigator: too long without a fix, in game hours; and the pause before the ETA follows a fix.
        internal const double LostAfterHours = 36, LostRepeatHours = 24;
        internal const float EtaDelaySeconds = 9f;
        // Jobs: "done" only after this long at work (real seconds).
        internal const float LongJobSeconds = 45f;
        // The Captain's supplies: low when less than this many days are left.
        internal const double SupplyLowDays = 1.5;
        // Lantern fuel: said when it first runs low or a refill is used up, else reminded this often (game hours).
        internal const double FuelRepeatHours = 48;
        internal const float SupplyScanSeconds = 60f, NutritionScanSeconds = 30f;

        private static readonly Dictionary<long, float> _workingSince = new Dictionary<long, float>();
        private static readonly Dictionary<string, double> _gameCooldowns = new Dictionary<string, double>();
        private static readonly List<KeyValuePair<float, Action>> _later = new List<KeyValuePair<float, Action>>();
        private static readonly HeldLatch _irons = new HeldLatch(Irons.HoldSeconds, 5);
        private static float _nextSupplyScan, _nextFuelScan, _nextNutritionScan, _lastSellOrder = -999f;
        private static ShipSighting _sail;
        private static float _sailUntil;
        private static string _bilgeBand;
        private static bool _fuelSeen;
        private static int? _fuelWarned;

        // ---------------------------------------------------------------- bus

        internal static void Subscribe(EventBus events, List<IDisposable> into)
        {
            into.Add(events.Subscribe<TaskStatusChanged>(e =>
            {
                if (e.To == "Working" && !_workingSince.ContainsKey(e.TaskId)) _workingSince[e.TaskId] = PlayClock.Now;
            }));
            into.Add(events.Subscribe<TaskFinished>(e =>
            {
                // Look the task up now: the board prunes finished tasks.
                var task = ChatterSystem.FindTask(e.TaskId);
                float seconds = _workingSince.TryGetValue(e.TaskId, out float since) ? PlayClock.Now - since : 0f;
                _workingSince.Remove(e.TaskId);
                if (task != null) CrewReactions.Queue(() => OnFinished(task, e, seconds), "OnFinished");
            }));
            into.Add(events.Subscribe<NavigationReading>(e => CrewReactions.Queue(() => OnReading(e), "OnReading")));
            into.Add(events.Subscribe<CommandRejected>(e => CrewReactions.Queue(() => OnRejected(e), "OnRejected")));
        }

        // ---------------------------------------------------------------- hooks from game code

        /// <summary>The lookout's grounding check found land, rocks or another vessel ahead: a warning, or the alarm when close.</summary>
        internal static void OnGrounding(LookoutGroundingRiskResult result) => CrewReactions.QueueAlarm(() =>
        {
            var lookout = VirtualCrewManager.Instance?.Lookout;
            if (lookout == null) return;
            float seconds = result.HitDistance / Mathf.Max(result.Speed, 0.15f);
            var ctx = new LineContext().Set("bearing16", CompassWords.Point16(ShipWatch.Bearing(result.Direction)))
                .Set("bearing8", CompassWords.Point8(ShipWatch.Bearing(result.Direction)));
            if (!string.IsNullOrEmpty(result.IslandName)) ctx.Set("island", result.IslandName);
            bool vessel = result.VesselName != null;
            string key = SpeechRules.HazardKey(vessel, seconds);
            string said = SpeechRules.IsAlarm(key)
                ? ChatterSystem.Alarm(lookout, key, ctx)
                : ChatterSystem.TrySay(lookout, key, ctx, 1, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, (vessel ? "vessel collision in " : "grounding in ") + seconds.ToString("0") + " s: " + said);
        });

        /// <summary>A shift begins: the first officer calls it, the off-going pilot and lookout hand over.</summary>
        internal static void OnShiftChange(CrewShift shift, Crewman oldPilot, Crewman newPilot, Crewman oldLookout, Crewman newLookout) =>
            CrewReactions.Queue(() =>
            {
                var fo = VirtualCrewManager.Instance?.FirstOfficer;
                var relief = newPilot ?? newLookout;
                var ctx = new LineContext().Set("shift", shift == CrewShift.Night ? "night" : "day");
                if (relief != null) ctx.Set("target", relief.Name);
                if (fo != null) FirstOfficerOrder(fo, "bark.fo.shift_change", ctx, relief != fo ? relief : null);
                Handover(oldPilot, newPilot, 4f);
                Handover(oldLookout, newLookout, 7f);
            });

        /// <summary>The first officer posted <paramref name="crew"/> to the helm or the lookout between shifts.</summary>
        internal static void OnStation(Crewman crew, string station) => CrewReactions.Queue(() =>
        {
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            if (fo == null || crew == null || fo == crew) return;
            FirstOfficerOrder(fo, "bark.fo.station", new LineContext().Set("target", crew.Name).Set("station", station), crew);
        });

        /// <summary>A standing order fired for a wind or heel state.</summary>
        internal static void OnStandingOrder(StandingOrderWindState state, ICommonSailActions sail) => CrewReactions.Queue(() =>
        {
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            if (fo == null) return;
            string name = state.ToString();
            var ctx = new LineContext().Set("order", StandingOrderTriggers.IsModState(state) ? "trigger"
                    : name.StartsWith("Heel") ? "heel" : name.StartsWith("Water") ? "water" : "wind")
                .Set("order_name", StandingOrderStates.SpokenLabel(state));
            string spoken = sail != null ? BarkKeys.SpokenName(sail.getSailName()) : null;
            if (spoken != null) ctx.Set("sail", spoken);
            ChatterSystem.TrySay(fo, "bark.fo.standing_order", ctx, 0.6, "fo.standing_order", 300);
        });

        /// <summary>Sails are being set for a tack before the helm goes over.</summary>
        internal static void OnReadyAbout() => CrewReactions.Queue(() =>
        {
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            if (fo != null) ChatterSystem.TrySay(fo, "bark.fo.ready_about", new LineContext(), 0.8, "fo.ready_about", 120);
        });

        /// <summary>She stuck head to wind in a tack: the In Irons orders are given.</summary>
        internal static void OnBackSails() => CrewReactions.Queue(() =>
        {
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            if (fo != null) ChatterSystem.TrySay(fo, "bark.fo.back_sails", new LineContext(), 1, "fo.back_sails", 120);
        });

        /// <summary>The first officer's auto-trim pass (every two game hours): rarely remarked on.</summary>
        internal static void OnAutoTrim() => CrewReactions.Queue(() =>
        {
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            if (fo != null) ChatterSystem.TrySay(fo, "bark.fo.trim", new LineContext(), 0.25, "fo.trim", 1800);
        });

        /// <summary>The Captain switched auto-trim on: the First Officer goes to look the sails over.</summary>
        internal static void OnAutoTrimStart() => FirstOfficerSays("fo.autotrim.start", null);

        /// <summary>Auto-trim sets more of <paramref name="sail"/>: there's heel to spare.</summary>
        internal static void OnAutoTrimRaise(ICommonSailActions sail) => FirstOfficerSays("fo.autotrim.raise", sail);

        /// <summary>Auto-trim would set more sail, but she'd heel past the limit.</summary>
        internal static void OnAutoTrimNoMoreSail() => FirstOfficerSays("fo.autotrim.no_more_sail", null);

        /// <summary>Auto-trim shortens <paramref name="sail"/>: she's heeling past the limit.</summary>
        internal static void OnAutoTrimReef(ICommonSailActions sail) => FirstOfficerSays("fo.autotrim.reef", sail);

        // The First Officer, aloud for the Captain, every time (the heel limit spaces its own remarks).
        private static void FirstOfficerSays(string key, ICommonSailActions sail) => CrewReactions.Queue(() =>
        {
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            if (fo == null) return;
            var ctx = new LineContext();
            string spoken = sail != null ? BarkKeys.SpokenName(sail.getSailName()) : null;
            if (spoken != null) ctx.Set("sail", spoken);
            ChatterSystem.TrySay(fo, key, ctx, 1.0, null, 0, force: true, loud: true);
        });

        /// <summary>A pilot or lookout too worn out to stay on post is stood down.</summary>
        internal static void OnStoodDownExhausted(Crewman crew, string post) => CrewReactions.Queue(() =>
        {
            if (crew != null) ChatterSystem.TrySay(crew, "fail.exhausted", new LineContext().Set("station", post), 0.8, null, 0);
        });

        /// <summary>
        /// The Captain's order on a sail has to wait for work that cannot be interrupted (a yard being dipped): whoever
        /// is doing it says so.
        /// </summary>
        internal static void OnGearBusy(ICommonSailActions orderedSail, SailwindVirtualCrew.Core.CrewTask holder) => CrewReactions.Queue(() =>
        {
            if (orderedSail == null || holder == null || holder.Assigned.Count == 0) return;
            if (!(holder.Assigned[0] is Crewman crew)) return;
            var ctx = new LineContext().Set("task", holder.Label);
            string sail = BarkKeys.SpokenName(orderedSail.getSailName());
            if (sail != null) ctx.Set("sail", sail);
            ChatterSystem.TrySay(crew, "fail.busy", ctx, 0.8, "fail.busy", 20);
        });

        /// <summary>The Captain marked cargo for sale: the supercargo acknowledges (once for a batch).</summary>
        internal static void OnSellOrder(ShipItem item)
        {
            if (PlayClock.Now - _lastSellOrder < 30f) return;
            _lastSellOrder = PlayClock.Now;
            string cargo = item != null ? BarkKeys.SpokenName(item.name) : null;
            CrewReactions.Queue(() =>
            {
                var supercargo = VirtualCrewManager.Instance?.Crew.FirstOrDefault(c => c.Role == ShipRole.Supercargo);
                if (supercargo == null) return;
                var ctx = new LineContext();
                if (cargo != null) ctx.Set("cargo", cargo);
                string port = PortRecruits.NearbyPortName();
                if (!string.IsNullOrEmpty(port)) ctx.Set("port", port);
                ChatterSystem.TrySay(supercargo, "bark.cargo.sell_order", ctx, 0.8, null, 0);
            });
        }

        // ---------------------------------------------------------------- the lookout's land (from CrewReactions.PollLand)

        internal static void LookoutMaybe(string islandKey)
        {
            var lookout = VirtualCrewManager.Instance?.Lookout;
            if (lookout == null || !TryBearing(islandKey, out double bearing)) return;
            ChatterSystem.TrySay(lookout, "bark.lookout.maybe", new LineContext().Set("bearing8", CompassWords.Point8(bearing)), 0.8, "lookout.maybe", 60);
        }

        internal static void LookoutLand(string islandKey, string island, bool visited)
        {
            // The bell has just called this landfall (loud); the watch's own "Land ho" would only repeat it.
            var lookout = VirtualCrewManager.Instance?.Lookout;
            if (PlayClock.Now - _landBellAt < LandBellQuietSeconds)
            {
                ChatterSystem.Dropped(lookout?.Name, "bark.lookout.land", "the land bell called it " + (PlayClock.Now - _landBellAt).ToString("0.0") + " s ago");
                return;
            }
            if (lookout == null) return;
            ChatterSystem.TrySay(lookout, "bark.lookout.land", LandContext(islandKey, island, visited), 1, null, 0);
        }

        /// <summary>
        /// The lookout rang the bell for land made out for certain: they yell "Land ho!" (bark.lookout.land) for the
        /// Captain, always and wherever the Captain is. Queued as an alarm, like the bell it goes with: said even with
        /// Reactions off, and held briefly while the Captain is busy.
        /// </summary>
        internal static void LookoutLandBell(string islandKey)
        {
            _landBellAt = PlayClock.Now;
            CrewDebugLog.Debug(Phase, "land bell rung for " + islandKey + " (lookout now: " + (VirtualCrewManager.Instance?.Lookout?.Name ?? "none") + ")");
            CrewReactions.QueueAlarm(() =>
            {
                var mgr = VirtualCrewManager.Instance;
                var lookout = mgr?.Lookout;
                if (lookout == null)
                {
                    ChatterSystem.Dropped(null, "bark.lookout.land", "the land bell's call: no lookout on watch");
                    return;
                }
                string island = null;
                mgr.LookoutMemory.TryGetName(islandKey, out island);
                var ctx = LandContext(islandKey, island, Visited(islandKey));
                string said = ChatterSystem.TrySay(lookout, "bark.lookout.land", ctx, 1, null, 0, force: true, loud: true);
                CrewDebugLog.Debug(Phase, "land bell: " + said);
            });
        }

        // The bell's call waits up to 15 s for the Captain (an alarm's hold): the watch's own call stays quiet a while longer.
        private const float LandBellQuietSeconds = 30f;
        private static float _landBellAt = float.MinValue;

        private static LineContext LandContext(string islandKey, string island, bool visited)
        {
            var ctx = new LineContext().Set("visited", visited);
            if (TryBearing(islandKey, out double bearing))
                ctx.Set("bearing16", CompassWords.Point16(bearing)).Set("bearing8", CompassWords.Point8(bearing));
            if (visited && !string.IsNullOrEmpty(island)) ctx.Set("island", island);
            return ctx;
        }

        internal static void LookoutLost(string islandKey, string island)
        {
            var lookout = VirtualCrewManager.Instance?.Lookout;
            if (lookout == null) return;
            var ctx = new LineContext();
            if (!string.IsNullOrEmpty(island)) ctx.Set("island", island);
            ChatterSystem.TrySay(lookout, "bark.lookout.lost", ctx, 0.7, "lookout.lost", 120);
        }

        /// <summary>Whether the Captain has been to the island (a port visited, or the SailAdex mod's record).</summary>
        internal static bool Visited(string islandKey)
        {
            var island = Island(islandKey);
            return island != null && LookoutIslandKnowledge.HasPlayerVisitedIsland(island);
        }

        private static IslandHorizon Island(string key)
        {
            var tracker = IslandDistanceTracker.instance;
            if (tracker?.islands == null || key == null) return null;
            foreach (var i in tracker.islands)
                if (i != null && LookoutVisibility.GetIslandKey(i) == key)
                    return i;
            return null;
        }

        private static bool TryBearing(string islandKey, out double bearing) => TryLocate(islandKey, out bearing, out _);

        /// <summary>The island's compass bearing and distance (m) from the active boat; false without either.</summary>
        internal static bool TryLocate(string islandKey, out double bearing, out double distance)
        {
            bearing = 0;
            distance = 0;
            var island = Island(islandKey);
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (island == null || !boat) return false;
            Vector3 to = ScatteredLand.PositionOf(island, boat.position) - boat.position;
            to.y = 0f;
            if (to.sqrMagnitude < 1f) return false;
            bearing = ShipWatch.Bearing(to);
            distance = to.magnitude;
            return true;
        }

        // ---------------------------------------------------------------- the once-a-second check

        internal static void Poll(VirtualCrewManager mgr, bool talk, double gameHours, double hoursAtSea)
        {
            float now = PlayClock.Now;
            RunLater(now, talk);
            if (!talk) return;

            PollSails(mgr, now);
            PollIrons(mgr, now);
            PollNavLost(mgr, gameHours, hoursAtSea);
            PollBilge(mgr);
            if (now >= _nextSupplyScan)
            {
                _nextSupplyScan = now + SupplyScanSeconds;
                PollSupplies(mgr, gameHours);
            }
            // One a second: together they make a frame that shows.
            else if (now >= _nextFuelScan)
            {
                _nextFuelScan = now + SupplyScanSeconds;
                PollFuel(mgr, gameHours);
            }
            else if (now >= _nextNutritionScan)
            {
                _nextNutritionScan = now + NutritionScanSeconds;
                PollNutrition(mgr, gameHours);
            }
            PollMutter(mgr);
        }

        /// <summary>
        /// The lookout sighted a new ship under way (<see cref="LookoutShips"/>). With the bell they yell it for the
        /// Captain, always; without, it is a remark like any other, said when the crew may next talk.
        /// </summary>
        internal static void LookoutSail(ShipSighting ship, bool bell)
        {
            if (!bell)
            {
                _sail = ship;
                _sailUntil = PlayClock.Now + SailHoldSeconds;
                return;
            }
            CrewReactions.QueueAlarm(() =>
            {
                var lookout = VirtualCrewManager.Instance?.Lookout;
                if (lookout == null) return;
                string said = ChatterSystem.TrySay(lookout, "bark.lookout.sail", SailContext(LookoutShips.Instance?.Find(ship.Id) ?? ship),
                    1, null, 0, force: true, loud: true);
                CrewDebugLog.Debug(Phase, "ship bell: " + said);
            });
        }

        // A new ship waiting to be called, while she is still in sight.
        private static void PollSails(VirtualCrewManager mgr, float now)
        {
            if (_sail == null) return;
            var ship = LookoutShips.Instance?.Find(_sail.Id);
            if (now > _sailUntil || mgr.Lookout == null || ship == null)
            {
                _sail = null;
                return;
            }
            if (ChatterSystem.TrySay(mgr.Lookout, "bark.lookout.sail", SailContext(ship), 1, "lookout.sail", 60).StartsWith("said"))
                _sail = null;
        }

        private static LineContext SailContext(ShipSighting ship)
        {
            var ctx = LookoutReports.Describe(new LineContext(), ship);
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat)
                ctx.Set("side", CompassWords.Delta(ShipWatch.Bearing(boat.forward), ship.Bearing) >= 0 ? "starboard" : "port");
            return ctx;
        }

        // The pilot steering head to wind with no way on.
        private static void PollIrons(VirtualCrewManager mgr, float now)
        {
            var ap = Autopilot.Instance;
            var pilot = mgr.Pilot;
            bool stalled = false;
            if (ap != null && pilot != null && ap.autopilotEngaged)
            {
                var body = ap.GetSailInfoBoatRigidbody(ap.GetSailInfoBoatTransform());
                if (body != null)
                {
                    Vector3 v = body.velocity;
                    v.y = 0f;
                    stalled = Irons.Stalled(ap.GetApparentWindAngle(), v.magnitude);
                }
            }
            if (_irons.Update(stalled, now) > 0)
                ChatterSystem.TrySay(pilot, "bark.helm.irons", new LineContext(), 1, "helm.irons", 600);
        }

        // Too long at sea without a fix (the voyage track's newest reading, saved, so a load doesn't forget it).
        private static void PollNavLost(VirtualCrewManager mgr, double gameHours, double hoursAtSea)
        {
            var nav = mgr.Navigator;
            if (nav == null || hoursAtSea <= 0) return;
            double since = HoursSinceFix(gameHours) is double h ? Math.Min(h, hoursAtSea) : hoursAtSea;
            if (since < LostAfterHours || !GameCooldown("nav.lost", gameHours, LostRepeatHours, peek: true)) return;
            if (ChatterSystem.TrySay(nav, "bark.nav.lost", new LineContext().Set("hours_since_fix", Math.Round(since)), 1, null, 0).StartsWith("said"))
                GameCooldown("nav.lost", gameHours, LostRepeatHours);
        }

        /// <summary>Game hours since the newest fix on the voyage track (latitude or longitude), or null without one.</summary>
        private static double? HoursSinceFix(double gameHours)
        {
            var fix = NavigatorMapService.Instance?.LatestFix();
            return fix == null ? (double?)null : Math.Max(0, gameHours - NavigationRules.FixHours(fix));
        }

        // The quartermaster watches the bilge's bands.
        private static void PollBilge(VirtualCrewManager mgr)
        {
            var qm = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Quartermaster);
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var damage = top ? top.GetComponent<BoatDamage>() : null;
            if (damage == null) return;
            string band = BilgeLevels.Band(damage.waterLevel);
            string crossed = BilgeLevels.Crossed(_bilgeBand, band);
            _bilgeBand = band;
            if (crossed != null && qm != null)
                ChatterSystem.TrySay(qm, "bark.qm.water_threshold", new LineContext().Set("level", crossed).Set("rising", crossed != "low"), 1, "qm.water", 60);
        }

        // The Captain's food and water: the quartermaster warns, others may chime in (twice a game day at most).
        private static void PollSupplies(VirtualCrewManager mgr, double gameHours)
        {
            if (!VirtualCrewManager.TryGetSupplies(out float water, out float food, out float sealedFood, out _, out _)) return;
            var qm = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Quartermaster);
            // The Captain drinks about 96 and eats about 72 a game day; a sip of a barrel is 10. Food still in sealed
            // crates isn't counted as ready: when the rest runs low, the speaker suggests breaking a seal.
            CheckSupply("water", SuppliesRules.WaterDays(water), false, qm, gameHours);
            CheckSupply("food", SuppliesRules.FoodDays(food), sealedFood > 0f, qm, gameHours);
        }

        private static void CheckSupply(string supply, double days, bool sealedAboard, Crewman qm, double gameHours)
        {
            if (days >= SupplyLowDays || !GameCooldown("supplies." + supply, gameHours, 12, peek: true)) return;
            var ctx = new LineContext().Set("supply", supply).Set("days_left", RoleWords.Days(days)).Set("sealed", sealedAboard);
            string said = CrewReactions.Fire("react.supplies_low", ctx, opener: qm);
            if (!said.Contains("nobody spoke")) GameCooldown("supplies." + supply, gameHours, 12);
        }

        // Lantern fuel: fewer refills aboard than lanterns.
        private static void PollFuel(VirtualCrewManager mgr, double gameHours)
        {
            var qm = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Quartermaster);
            if (qm == null) return;
            CrewLanternService.CountFuel(out int lanterns, out int refills);
            bool low = lanterns > 0 && refills < lanterns;
            if (!_fuelSeen)
            {
                // Fuel already low at a load or reload is known: only a refill used up, or the reminder, speaks.
                _fuelSeen = true;
                _fuelWarned = low ? refills : (int?)null;
                if (low) GameCooldown("qm.fuel", gameHours, FuelRepeatHours);
                return;
            }
            if (!low)
            {
                _fuelWarned = null;
                return;
            }
            bool news = _fuelWarned is int warned ? refills < warned : true;
            if (!news && !GameCooldown("qm.fuel", gameHours, FuelRepeatHours, peek: true)) return;
            if (ChatterSystem.TrySay(qm, "bark.qm.fuel_low", new LineContext().Set("fuel_left", refills), 1, null, 0).StartsWith("said"))
            {
                GameCooldown("qm.fuel", gameHours, FuelRepeatHours);
                _fuelWarned = refills;
            }
        }

        // A nutrient the Captain is low on that nothing in reach supplies: the steward says what to buy.
        private static void PollNutrition(VirtualCrewManager mgr, double gameHours)
        {
            var steward = mgr.Crew.FirstOrDefault(c => c.Role == ShipRole.Steward);
            if (steward == null || GameState.currentBoat == null) return;
            if (!VirtualCrewManager.TryGetSupplies(out _, out _, out _, out bool vitamins, out bool protein)) return;
            string nutrient = PlayerNeeds.vitamins < StewardRules.NutrientLowPercent && !vitamins ? "vitamins"
                : PlayerNeeds.protein < StewardRules.NutrientLowPercent && !protein ? "protein" : null;
            if (nutrient == null || !GameCooldown("steward." + nutrient, gameHours, 12, peek: true)) return;
            if (ChatterSystem.TrySay(steward, "bark.steward.nutrition", new LineContext().Set("nutrient", nutrient), 1, null, 0).StartsWith("said"))
                GameCooldown("steward." + nutrient, gameHours, 12);
        }

        // Idle crew mutter to themselves now and then (not when every bark is forced: that is for testing the rest).
        private static void PollMutter(VirtualCrewManager mgr)
        {
            if (ChatterSystem.ForceAll) return;
            LineContext now = null;
            foreach (var c in mgr.Crew)
            {
                if (c.CurrentTask != null || !ChatterSystem.CanTalk(c)) continue;
                ChatterSystem.TrySay(c, "idle.mutter", now ?? (now = CrewChats.Situation()), MutterChance, "idle.mutter", 240);
            }
        }

        /// <summary>Per idle crewman per second, before chattiness and charisma: about once in ten minutes each.</summary>
        internal const double MutterChance = 0.0017;

        // ---------------------------------------------------------------- bus handlers

        private static void OnFinished(CrewTask task, TaskFinished e, float seconds)
        {
            var crew = task.Assigned.Count > 0 ? task.Assigned[0] as Crewman : null;
            if (crew == null) return;
            var ctx = new LineContext().Set("task", task.Label);
            string reason = (e.Reason ?? "").ToLowerInvariant();

            if (e.Outcome == "Failed" && (reason.Contains("could not walk") || reason.Contains("could not reach")
                || reason.Contains("no place to stand") || reason.Contains("no mooring route")))
            {
                ChatterSystem.TrySay(crew, "fail.no_path", ctx, 0.8, null, 0);
                return;
            }
            if (e.Outcome == "Abandoned" && reason.StartsWith("preempted by "))
            {
                ctx.Set("new_task", e.Reason.Substring("preempted by ".Length));
                ChatterSystem.TrySay(crew, "preempted", ctx, 0.5, "preempted", 30);
                return;
            }
            if (e.Outcome != "Completed") return;

            string family = task is MooringTask ? "mooring" : task is BailTask ? "bail"
                : task is HaulSellTask || task is HaulLoadTask ? "cargo" : null;
            if (family != null && seconds >= LongJobSeconds)
                ChatterSystem.TrySay(crew, "done." + family, ctx, 0.35, "done", 120);

            // The first officer thanks hands who got a job done in a storm.
            var fo = VirtualCrewManager.Instance?.FirstOfficer;
            bool hard = task is SailWorkTask || task is BailTask || task is MooringTask || task is SailStorageTask;
            if (fo != null && fo != crew && hard && ShipWatch.Weather == "storm")
                Later(2.5f, () => ChatterSystem.TrySay(fo, "bark.fo.praise", new LineContext().Set("target", crew.Name), 0.5, "fo.praise", 600));
        }

        private static void OnReading(NavigationReading e, bool waited = false)
        {
            // The Captain's own entry: answered in the conversation it was made in.
            if (e.InstrumentId == Instruments.CaptainsEntry.Id) return;
            var nav = e.CrewId != null ? ChatterSystem.CrewById(e.CrewId) : VirtualCrewManager.Instance?.Navigator;
            if (nav == null) return;
            // Still on about how they took it: what it gave comes after, not never.
            float wait = waited || !SightNarration.LastToldBy(nav.Id) ? 0f : (float)ChatterSystem.Gate.ReadyIn(nav.Id);
            if (wait > 0f)
            {
                Later(wait + 0.2f, () => OnReading(e, waited: true));
                return;
            }
            if (e.Failed)
            {
                ChatterSystem.TrySay(nav, "bark.nav.blocked", new LineContext().Set("reason", e.Reason ?? "weather").Set("time", CrewChats.TimeOfDay()), 1, null, 0);
                return;
            }
            if (e.HasSpeed)
            {
                ChatterSystem.TrySay(nav, "bark.nav.log", new LineContext().Set("speed", NavigatorMapRules.SayKnots(e.Knots)), 1, null, 0);
                return;
            }
            var ctx = new LineContext().Set("time", TimeOfDay());
            if (!e.HasLatitude && !e.HasLongitude && !e.SessionHasLatitude && !e.SessionHasLongitude)
            {
                ChatterSystem.TrySay(nav, "bark.nav.line", ctx.Set("measured", e.Measured ?? ""), 1, null, 0);
                return;
            }
            if (!e.HasLatitude && !e.HasLongitude)
            {
                // Lines that only cross those of another instrument: what they come to together.
                if (e.SessionHasLatitude) ctx.Set("lat", RoleWords.Latitude((float)e.SessionLatitude));
                if (e.SessionHasLongitude) ctx.Set("lon", RoleWords.Longitude((float)e.SessionLongitude));
            }
            if (e.HasLatitude) ctx.Set("lat", RoleWords.Latitude(e.Latitude));
            if (e.HasLongitude) ctx.Set("lon", RoleWords.Longitude(e.Longitude));
            if (e.Island != null)
            {
                ChatterSystem.TrySay(nav, "bark.nav.plot_island", ctx.Set("island", e.Island), 1, null, 0);
                return;
            }
            ChatterSystem.TrySay(nav, "bark.nav.fix", ctx, 1, null, 0);
            Later(EtaDelaySeconds, () => SayEta(nav));
        }

        // With a destination set and the ship under way: how many days to go.
        private static void SayEta(Crewman nav)
        {
            var mgr = VirtualCrewManager.Instance;
            var ap = Autopilot.Instance;
            if (mgr == null || ap == null || !ap.HasDestination || ap.destinationIsMark || !mgr.TryGetNavigatorPosition(out float lat, out float lon)) return;
            var body = ap.GetSailInfoBoatRigidbody(ap.GetSailInfoBoatTransform());
            if (body == null || Sun.sun == null) return;
            Vector3 v = body.velocity;
            v.y = 0f;
            double degrees = Math.Sqrt(Math.Pow(ap.destinationLatitude - lat, 2) + Math.Pow(ap.destinationLongitude - lon, 2));
            double hoursPerSecond = Sun.sun.initialTimescale > 0 ? Sun.sun.initialTimescale : Sun.sun.timescale;
            double? days = RoleWords.DaysToGo(degrees * 9000.0, v.magnitude, hoursPerSecond);
            if (!days.HasValue) return;
            var ctx = new LineContext().Set("days", RoleWords.Days(days.Value)).Set("days_to_go", Math.Round(days.Value, 1));
            if (!string.IsNullOrEmpty(ap.DestinationName)) ctx.Set("port", ap.DestinationName);
            ChatterSystem.TrySay(nav, "bark.nav.eta", ctx, 1, null, 0);
        }

        // The Captain tried to post a crewman who is too tired: they say so.
        private static void OnRejected(CommandRejected e)
        {
            if ((e.Name != "pilot.post" && e.Name != "lookout.post") || e.Reason == null) return;
            int cut = e.Reason.IndexOf(" is not available", StringComparison.Ordinal);
            if (cut <= 0) return;
            var crew = ChatterSystem.CrewById(e.Reason.Substring(0, cut));
            if (crew != null && crew.IsExhausted)
                ChatterSystem.TrySay(crew, "fail.exhausted", new LineContext().Set("station", e.Name == "pilot.post" ? "helm" : "lookout"), 1, null, 0);
        }

        // ---------------------------------------------------------------- helpers

        // The first officer gives an order; the crewman named answers a moment later.
        private static void FirstOfficerOrder(Crewman fo, string key, LineContext ctx, Crewman answers)
        {
            string said = ChatterSystem.TrySay(fo, key, ctx, 0.7, key, 120);
            if (said.StartsWith("said") && answers != null)
                Later(2.5f, () => ChatterSystem.TrySay(answers, "ack", new LineContext(), 0.8, null, 0));
        }

        private static void Handover(Crewman from, Crewman to, float delay)
        {
            if (from == null || to == null || from == to) return;
            Later(delay, () => ChatterSystem.TrySay(from, "status.handover", new LineContext().Set("target", to.Name), 0.6, null, 0));
        }

        private static void Later(float seconds, Action a) => _later.Add(new KeyValuePair<float, Action>(PlayClock.Now + seconds, a));

        private static void RunLater(float now, bool talk)
        {
            for (int i = 0; i < _later.Count; i++)
            {
                if (_later[i].Key > now) continue;
                var a = _later[i].Value;
                _later.RemoveAt(i--);
                if (talk) a();
            }
        }

        // Once per <hours> of game time for a key; peek only asks.
        private static bool GameCooldown(string key, double gameHours, double hours, bool peek = false)
        {
            if (!ChatterSystem.SkipGameCooldowns && _gameCooldowns.TryGetValue(key, out double last) && gameHours - last < hours)
                return false;
            if (!peek) _gameCooldowns[key] = gameHours;
            return true;
        }

        /// <summary>"morning", "afternoon", "evening" or "night".</summary>
        internal static string TimeOfDay() => CrewChats.TimeOfDay();

        /// <summary>Harness: what the role detectors read now.</summary>
        internal static string Describe()
        {
            VirtualCrewManager.TryGetSupplies(out float water, out float food, out float sealedFood, out bool vit, out bool pro);
            CrewLanternService.CountFuel(out int lanterns, out int refills);
            return "bilge " + (_bilgeBand ?? "-") + "; water " + (SuppliesRules.WaterDays(water)).ToString("0.0") + " d; food " + (SuppliesRules.FoodDays(food)).ToString("0.0")
                + " d (+" + (SuppliesRules.FoodDays(sealedFood)).ToString("0.0") + " d sealed); vitamins " + (vit ? "aboard" : "none") + ", protein " + (pro ? "aboard" : "none")
                + "; lanterns " + lanterns + ", refills " + refills + "; irons " + (_irons.On ? "yes" : "no")
                + "; last fix " + (HoursSinceFix(CrewReactions.GameHoursNow) is double h ? h.ToString("0") + " h ago" : "none");
        }

        /// <summary>Harness: the lookout's grounding check finds ground <paramref name="seconds"/> ahead, as if sailing at 3 m/s.</summary>
        internal static void SimulateGrounding(float seconds)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            Vector3 ahead = boat ? boat.forward : Vector3.forward;
            ahead.y = 0f;
            OnGrounding(new LookoutGroundingRiskResult { Speed = 3f, HitDistance = 3f * seconds, Direction = ahead.normalized, IslandName = "Gold Rock" });
        }

        /// <summary>Harness: the same check finds another vessel <paramref name="seconds"/> ahead.</summary>
        internal static void SimulateVesselAhead(float seconds)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            Vector3 ahead = boat ? boat.forward : Vector3.forward;
            ahead.y = 0f;
            OnGrounding(new LookoutGroundingRiskResult { Speed = 3f, HitDistance = 3f * seconds, Direction = ahead.normalized,
                IslandName = "Gold Rock", VesselName = "BOAT dhow small (10) (trader)" });
        }

        /// <summary>Harness: <paramref name="crewId"/> mutters now (ignoring chance and the gate).</summary>
        internal static string MutterNow(string crewId)
        {
            var c = ChatterSystem.CrewById(crewId);
            return c == null ? "no crewman " + crewId : ChatterSystem.TrySay(c, "idle.mutter", CrewChats.Situation(), 1, null, 0, force: true);
        }

        /// <summary>Harness: the supplies check now, as if <paramref name="days"/> of <paramref name="supply"/> were left.</summary>
        internal static string SuppliesNow(string supply, double days) => SuppliesNow(supply, days, false);

        /// <summary>Harness: as <see cref="SuppliesNow(string, double)"/>, with <paramref name="sealedAboard"/> saying more waits in sealed crates.</summary>
        internal static string SuppliesNow(string supply, double days, bool sealedAboard)
        {
            _gameCooldowns.Remove("supplies." + supply);
            var mgr = VirtualCrewManager.Instance;
            var qm = mgr?.Crew.FirstOrDefault(c => c.Role == ShipRole.Quartermaster);
            var ctx = new LineContext().Set("supply", supply).Set("days_left", RoleWords.Days(days)).Set("sealed", sealedAboard);
            return CrewReactions.Fire("react.supplies_low", ctx, opener: qm);
        }

        /// <summary>Harness: publishes <paramref name="e"/> on the bus as its own type (as game code would).</summary>
        internal static void PublishForHarness(ICrewEvent e)
        {
            var bus = CrewRuntime.Current?.Core.Events;
            if (bus == null || e == null) return;
            typeof(EventBus).GetMethod("Publish").MakeGenericMethod(e.GetType()).Invoke(bus, new object[] { e });
        }

        /// <summary>Harness: forget cooldowns and what was reported, so a scenario starts clean.</summary>
        internal static void ResetForHarness()
        {
            _gameCooldowns.Clear();
            // A land bell rung while the fixture loaded would keep the lookout's own call quiet for its first 30 s.
            _landBellAt = float.MinValue;
            _sail = null;
            _nextSupplyScan = _nextFuelScan = _nextNutritionScan = 0f;
            _lastSellOrder = -999f;
            _fuelSeen = false;
            _fuelWarned = null;
        }

        internal static void Shutdown()
        {
            _workingSince.Clear();
            _sail = null;
            _gameCooldowns.Clear();
            _later.Clear();
            _irons.Reset();
            _nextSupplyScan = _nextFuelScan = _nextNutritionScan = 0f;
            _lastSellOrder = -999f;
            _bilgeBand = null;
            _fuelSeen = false;
            _fuelWarned = null;
        }
    }
}
