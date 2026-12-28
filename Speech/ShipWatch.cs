using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The detectors (docs/CrewLinesCatalogue.md, "Suggested order" step 4; AnimaleseIntegration.md phase 7): things the
    /// crew remark on that have no event of their own, read from the game once a second, plus the pilot's turns and
    /// the sale session from bus events.
    /// <list type="bullet">
    /// <item>storms: sighted, once the game shows it (react.storm_near, with {bearing8}), inside (react.storm_in), left
    /// behind (react.storm_clear); held for the crew to be free to talk while still true (CrewReactions.QueueImportant);</item>
    /// <item>becalmed in open water (react.becalmed), heeling hard (react.overpowered);</item>
    /// <item>water in the bilge (react.bilge): only crew on the lowest deck notice;</item>
    /// <item>the player boarding after a while ashore (react.player_aboard), and falling in (react.player_overboard);</item>
    /// <item>days-at-sea milestones (react.voyage_long);</item>
    /// <item>the pilot calling turns, reroutes and arrival (bark.helm.*);</item>
    /// <item>the sale session: goods sold at a port other than where they were bought, talked over when the ship leaves
    /// or five minutes after the last sale (react.sale, yelled for the Captain, and each crewman's own payout in
    /// react.sale.reply); held for the crew to be free to talk.</item>
    /// </list>
    /// The pure parts (compass words, turns, latches, the session) are in core ShipDetectors.cs, unit tested.
    /// </summary>
    internal static class ShipWatch
    {
        private const string Phase = "Chatter";

        // Becalmed: wind under CalmBelow for 2 minutes, over CalmOver to end it; only this far from land.
        internal const float CalmBelow = 3f, CalmOver = 5f, CalmMinDistanceToLand = 500f;
        // Overpowered: the deck tilted this far for 3 seconds.
        internal const float HeelDegrees = 25f, HeelEndDegrees = 15f;
        // Bilge: water this high for 5 seconds (and under BilgeEnd to end).
        internal const float BilgeLevel = 0.15f, BilgeEnd = 0.05f;
        // The player back aboard after at least this long ashore (game minutes).
        internal const double AshoreMinutes = 30;
        // Overboard: in the water within this many real seconds of being aboard, and this close to the boat.
        internal const float OverboardRecentSeconds = 20f, OverboardRange = 40f;

        private static readonly HeldLatch _stormNear = new HeldLatch(5, 120);
        private static readonly HeldLatch _stormIn = new HeldLatch(3, 60);
        private static readonly HeldLatch _calm = new HeldLatch(120, 20);
        private static readonly HeldLatch _heel = new HeldLatch(3, 10);
        private static readonly HeldLatch _bilge = new HeldLatch(5, 30);
        private static readonly HeldLatch _overboard = new HeldLatch(1.5, 3);
        private static readonly SaleSession _sale = new SaleSession();
        private static readonly Dictionary<string, double> _gameCooldowns = new Dictionary<string, double>();

        private static bool _aboardWas;
        private static double _wentAshoreAt = -1;
        private static float _lastAboardAt = -999f;
        private static double _voyageDaysWas = -1;
        private static AutopilotOrderChanged _lastOrder;
        private static bool _stormWasInside;
        // The crew's ship as last seen: with the player off it, the active-boat lookup can come back empty.
        private static Transform _lastWorld;

        /// <summary>The weather as the crew would put it, for <c>(weather=...)</c>: storm, calm, windy or fair.</summary>
        internal static string Weather =>
            _stormIn.On ? "storm" : _calm.On ? "calm" : Wind.currentWind.magnitude >= 12f ? "windy" : "fair";

        /// <summary>The open sale session's totals, for the harness; null when none.</summary>
        internal static SaleSummary SaleInProgress => _sale.Current;

        // ---------------------------------------------------------------- bus

        internal static void Subscribe(EventBus events, List<IDisposable> into)
        {
            // Not through CrewReactions.Queue, which drops what comes up while the Captain is busy: goods are sold with the
            // trade screen open, so every sale made there would be lost. This only adds up; the talk waits (CloseSale).
            into.Add(events.Subscribe<CargoSold>(OnSold));
            into.Add(events.Subscribe<AutopilotOrderChanged>(e =>
            {
                CrewReactions.Queue(() => OnOrder(e), "OnOrder");
                // A warning, so it waits its turn rather than being dropped.
                if (e.CloseToWind != null)
                    CrewReactions.QueueAlarm(() => OnCloseOrder(e), label: "OnCloseOrder");
            }));
            into.Add(events.Subscribe<AutopilotRerouted>(e => CrewReactions.Queue(() => OnRerouted(e), "OnRerouted")));
            into.Add(events.Subscribe<AutopilotArrived>(e =>
            {
                // The queue drops what comes up while the Captain sleeps, and this is what wakes them.
                if (e.LookoutMark) OnReachedMark();
                // The pilot only holds her last course from here, so a Captain asleep is woken for the approach.
                else if (HelmAlarm.CaptainAway)
                    DockingOrder.WakeAndCall("arrived at the destination", HelmTurns.ArrivedKey, ArrivedContext(e),
                        "We're close to " + (string.IsNullOrEmpty(e.Destination) ? "our destination" : e.Destination) + ". The approach is yours, " + CrewSpeech.AnyTitle() + ".",
                        ShipRole.Pilot, ShipRole.ChiefOfficer);
                else CrewReactions.Queue(() => OnArrived(e), "OnArrived");
            }));
        }

        private static void OnSold(CargoSold e)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null) return;
            // A sale somewhere else (or in another currency) closes the old session before this one opens.
            if (_sale.IsOpen && (!string.Equals(_sale.Current.Port, e.SoldAt, StringComparison.OrdinalIgnoreCase) || _sale.Current.Currency != e.Currency))
                CloseSale("another port");
            var shares = new List<KeyValuePair<string, int>>();
            foreach (var c in mgr.ProfitSharers.Where(mgr.Crew.Contains))
                shares.Add(new KeyValuePair<string, int>(c.Id, c.RoleInfo?.ProfitSharePercent ?? 0));
            if (_sale.Add(e.BoughtAt, e.SoldAt, e.Profit, e.Currency, shares, PlayClock.Now))
                CrewDebugLog.Debug(Phase, "Sale session at " + e.SoldAt + ": " + _sale.Current.Sales + " sales, profit " + _sale.Current.Profit);
        }

        /// <summary>Harness: a tracked sale, published as the payroll reports it. Returns the session afterwards.</summary>
        internal static string SimulateSale(string boughtAt, string soldAt, int profit, int currency)
        {
            CrewRuntime.Publish(new CargoSold { InstanceId = -1, Profit = profit, Currency = currency, BoughtAt = boughtAt, SoldAt = soldAt });
            return _sale.IsOpen ? _sale.Current.Port + ": " + _sale.Current.Sales + " sales, profit " + _sale.Current.Profit : "none";
        }

        /// <summary>The ship is leaving (unmoored, anchor up): an open sale session is talked over now.</summary>
        internal static void OnDeparting() => CloseSale("departing");

        private static void CloseSale(string why)
        {
            var s = _sale.Close();
            if (s == null) return;
            CrewDebugLog.Debug(Phase, "Sale session at " + s.Port + " closed (" + why + "): " + s.Sales + " sales, profit " + s.Profit);
            var situation = new LineContext()
                .Set("profit", Money(s.Profit, s.Currency))
                .Set("profit_band", s.ProfitBand);
            if (!string.IsNullOrEmpty(s.Port)) situation.Set("port", s.Port);
            // The total is yelled for the Captain wherever they are (often still ashore); the crew's own shares are talk.
            CrewReactions.SayOrHold(SaleKey, () => CrewReactions.TryFire(SaleKey, situation, facts: c =>
            {
                s.Payouts.TryGetValue(c.Id, out int payout);
                return new LineContext().Set("payout", Money(payout, s.Currency)).Set("payout_band", s.PayoutBand(c.Id));
            }, loud: true, loudReplies: false), SaleHoldHours);
        }

        private const string SaleKey = "react.sale";
        // Game hours the total waits for the crew to be free: a day, so it outlasts the Captain's night's sleep.
        internal const double SaleHoldHours = 24;

        /// <summary>"57 Crowns", "1 Lion": an amount in a currency's coin.</summary>
        internal static string Money(int amount, int currency)
        {
            string name = PlayerGold.GetCurrencyName(currency) ?? "";
            int space = name.LastIndexOf(' ');
            string coin = space >= 0 ? name.Substring(space + 1) : name;
            if (Math.Abs(amount) == 1 && coin.EndsWith("s")) coin = coin.Substring(0, coin.Length - 1);
            return Math.Abs(amount) + (coin.Length > 0 ? " " + coin : "");
        }

        // The player changed the pilot's heading: the pilot calls the turn.
        private static void OnOrder(AutopilotOrderChanged e)
        {
            var last = _lastOrder;
            _lastOrder = e;
            var helm = VirtualCrewManager.Instance?.Pilot;
            // A new destination: the navigator charts it.
            var navigator = VirtualCrewManager.Instance?.Navigator;
            // (Not when the First Officer just ordered it in person: the navigator gave the heading then.)
            if (e.Mode == "destination" && !string.IsNullOrEmpty(e.Destination) && last != null && last.Destination != e.Destination && navigator != null
                && !FirstOfficerDestinationDialog.JustOrdered(e.Destination)
                // (Nor for what the lookout is tracking: the navigator has no part in that.)
                && !(Autopilot.Instance != null && Autopilot.Instance.destinationIsMark))
                ChatterSystem.TrySay(navigator, "bark.nav.course", new LineContext().Set("port", e.Destination), 0.6, null, 0);
            // The Captain took the wheel from the pilot.
            if (!e.Engaged && e.Cause == "player_wheel" && last != null && last.Engaged && helm != null)
            {
                ChatterSystem.TrySay(helm, "bark.helm.hand_over", new LineContext(), 1.0, null, 0);
                return;
            }
            // Too near the wind: the pilot has said so instead (OnCloseOrder).
            if (e.CloseToWind != null)
                return;
            // Wearing round to the order: she turns away from it first, so the pilot says why.
            if (e.Engaged && e.Manoeuvre == "wear" && helm != null)
            {
                ChatterSystem.TrySay(helm, "bark.helm.wear", HelmTurns.Facts(last?.Value ?? e.Value, e.Value, WindFrom()).Set("reason", "wear"), 0.6, "helm", 0);
                return;
            }
            // The helm handed back to the pilot on a heading: they hold it.
            if (e.Engaged && e.Mode == "heading" && helm != null && last != null && !last.Engaged)
            {
                ChatterSystem.TrySay(helm, "bark.helm.steady", new LineContext().Set("heading", CompassWords.Point16(e.Value)), 0.7, "helm", 0);
                return;
            }
            if (last == null || e.Mode != "heading" || last.Mode != "heading" || !e.Engaged)
                return;
            string key = HelmTurns.Key(last.Value, e.Value);
            var pilot = VirtualCrewManager.Instance?.Pilot;
            if (key == null || pilot == null)
                return;
            var facts = HelmTurns.Facts(last.Value, e.Value, WindFrom());
            ChatterSystem.TrySay(pilot, key, facts, 0.6, "helm", 0);
        }

        // The Captain ordered her closer to the wind than the Pilot's Wind Response policy: done, with a warning.
        private static void OnCloseOrder(AutopilotOrderChanged e)
        {
            var pilot = VirtualCrewManager.Instance?.Pilot;
            if (pilot == null) return;
            var facts = new LineContext()
                .Set("points", CompassWords.DescribePoints(e.PointsCloser))
                .Set("closer", e.PointsCloser > 0 ? "yes" : "no")
                .Set("how", e.CloseToWind);
            ChatterSystem.TrySay(pilot, e.CloseToWind == "hold" ? "bark.helm.close" : "bark.helm.close_about", facts, 1.0, null, 0, force: true, loud: true);
        }

        private static void OnRerouted(AutopilotRerouted e)
        {
            var pilot = VirtualCrewManager.Instance?.Pilot;
            if (pilot == null) return;
            var facts = HelmTurns.Facts(e.From, e.To, WindFrom()).Set("reason", e.Reason ?? "course");
            if (!string.IsNullOrEmpty(e.Destination)) facts.Set("destination", e.Destination);
            // Beating for the mark: crossing the wind is a tack; falling off it is bearing away. Else a plain reroute.
            string key = HelmTurns.RerouteKey;
            // Changing tack for the mark: through the wind (tack), or running off to wear round the long way.
            if (e.Reason == "tack")
                key = "bark.helm.tack";
            else if (e.Reason == "wear")
                key = "bark.helm.wear";
            // Charted land in the way.
            else if (e.Reason == "land")
                key = "bark.helm.land";
            // Holding a heading under the Pilot's Wind Response policy: the wind headed her, or freed her again.
            else if (e.Reason == "headed")
                key = e.PatienceOver ? "bark.helm.fall_off" : "bark.helm.headed";
            else if (e.Reason == "freed")
                key = "bark.helm.freed";
            else if (e.Reason == "wind")
                key = facts.Get("cross") == "tack" ? "bark.helm.tack" : "bark.helm.bear_away";
            ChatterSystem.TrySay(pilot, key, facts, 0.6, "helm.reroute", 120);
        }

        private static void OnArrived(AutopilotArrived e)
        {
            var pilot = VirtualCrewManager.Instance?.Pilot;
            if (pilot == null) return;
            ChatterSystem.TrySay(pilot, HelmTurns.ArrivedKey, ArrivedContext(e), 1.0, null, 0);
        }

        private static LineContext ArrivedContext(AutopilotArrived e)
        {
            var facts = new LineContext();
            if (!string.IsNullOrEmpty(e.Destination)) facts.Set("destination", e.Destination);
            return facts;
        }

        internal const string MarkArrivedKey = "bark.fo.mark_arrived";
        private static string MarkArrivedNotice => "We've arrived where the lookout was pointing us, " + CrewSpeech.AnyTitle() + "!";

        /// <summary>
        /// She is close to the land the lookout pointed out: the Captain is woken (or their wait ended) and the First
        /// Officer yells it, else the lookout or the pilot. With nobody free to, or crew speech off, a notice.
        /// </summary>
        private static void OnReachedMark()
        {
            PlayerWaitingState.Interrupt("reached the lookout's mark");
            if (!CrewSpeech.Enabled)
            {
                CrewAnnounce.Banner(MarkArrivedNotice);
                return;
            }
            CrewReactions.QueueAlarm(() =>
            {
                var mgr = VirtualCrewManager.Instance;
                var speakers = mgr.FirstOfficers.Concat(new[] { mgr.Lookout, mgr.Pilot });
                foreach (var c in speakers)
                {
                    if (!ChatterSystem.CanTalk(c)) continue;
                    string said = ChatterSystem.TrySay(c, MarkArrivedKey, new LineContext(), 1.0, null, 0, force: true, loud: true);
                    CrewDebugLog.Debug(Phase, MarkArrivedKey + " " + c.Name + ": " + said);
                    if (said.StartsWith("said")) return;
                }
                CrewAnnounce.Banner(MarkArrivedNotice);
            }, 60f);
        }

        // ---------------------------------------------------------------- the once-a-second check

        internal static void Poll(VirtualCrewManager mgr, bool talk, double gameHours, double hoursAtSea)
        {
            double now = PlayClock.Now;
            if (_sale.TimedOut(now))
                CloseSale("five quiet minutes");

            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var world = CrewBoatContextResolver.GetActiveWorldBoat();
            if (world) _lastWorld = world;
            else world = _lastWorld;
            PollStorm(talk, world, gameHours, now);
            PollCalm(talk, gameHours, now);
            PollHeel(talk, world, now);
            PollBilge(talk, top, now);
            PollPlayer(talk, top, world, gameHours, now);
            PollVoyage(talk, hoursAtSea);
        }

        // Storm calls go through the important-line queue (CrewReactions.QueueImportant): a storm sighted or entered while the
        // Captain is in a menu or asleep is still called afterwards, while it is still true. Sighting is the game's own:
        // a storm shows (its particles emit) once the camera is within its particlesDistance of the centre.
        private static void PollStorm(bool talk, Transform boat, double gameHours, double now)
        {
            int inside = _stormIn.Update(InsideStorm(boat), now);
            int seen = _stormNear.Update(!_stormIn.On && NearestVisibleStorm(boat) != null, now);
            if (inside > 0)
            {
                _stormWasInside = true;
                // In it: the sighting has passed, and a storm met is not sighted again on the way out.
                CrewReactions.CancelImportant(StormNearKey);
                GameCooldown(StormNearKey, gameHours, StormNearRepeatHours);
                if (GameCooldown(StormInKey, gameHours, StormInRepeatHours, peek: true))
                    CrewReactions.QueueImportant(StormInKey, () => InsideStorm(_lastWorld), () =>
                    {
                        if (!CrewReactions.TryFire(StormInKey, new LineContext().Set("wind", Mathf.Round(Wind.currentWind.magnitude))))
                            return false;
                        GameCooldown(StormInKey, CrewReactions.GameHoursNow, StormInRepeatHours);
                        return true;
                    });
            }
            else if (seen > 0 && GameCooldown(StormNearKey, gameHours, StormNearRepeatHours, peek: true))
                CrewReactions.QueueImportant(StormNearKey, () => !InsideStorm(_lastWorld) && NearestVisibleStorm(_lastWorld) != null, () =>
                {
                    // The bearing as it is when called, not when first seen.
                    var storm = NearestVisibleStorm(_lastWorld);
                    if (storm == null || !_lastWorld) return false;
                    Vector3 to = storm.transform.position - _lastWorld.position;
                    to.y = 0f;
                    // Loud: called down from aloft for the Captain wherever they are, like the lookout's other reports.
                    if (!CrewReactions.TryFire(StormNearKey, new LineContext().Set("bearing8", CompassWords.Point8(Bearing(to))), loud: true))
                        return false;
                    GameCooldown(StormNearKey, CrewReactions.GameHoursNow, StormNearRepeatHours);
                    return true;
                });
            if (inside < 0 && _stormWasInside)
            {
                _stormWasInside = false;
                CrewReactions.CancelImportant(StormInKey);
                // Out the other side: worth saying soon after, not hours later.
                CrewReactions.QueueImportant(StormClearKey, () => !InsideStorm(_lastWorld),
                    () => CrewReactions.TryFire(StormClearKey, new LineContext(), cooldownSeconds: 600), StormClearHoldHours);
            }
        }

        private const string StormNearKey = "react.storm_near", StormInKey = "react.storm_in", StormClearKey = "react.storm_clear";
        // Game hours: one sighting call per 6 (a storm entered counts as sighted), one "we're in it" per 3; the all-clear
        // waits at most a quarter hour for the crew to be free.
        internal const double StormNearRepeatHours = 6, StormInRepeatHours = 3, StormClearHoldHours = 0.25;

        private static readonly AccessTools.FieldRef<WeatherStorms, WanderingStorm[]> StormsRef =
            AccessTools.FieldRefAccess<WeatherStorms, WanderingStorm[]>("storms");
        private static readonly AccessTools.FieldRef<WanderingStorm, ParticleSystem> BottomParticlesRef =
            AccessTools.FieldRefAccess<WanderingStorm, ParticleSystem>("bottomParticles");

        /// <summary>
        /// Whether a storm can be seen: the game turns its particles on within its particlesDistance of the camera, when
        /// it is active in this region (WanderingStorm.Update). Storms with no visuals (particlesDistance 0) never are.
        /// </summary>
        internal static bool StormVisible(WanderingStorm storm)
        {
            if (!storm || !storm.active) return false;
            var particles = BottomParticlesRef(storm);
            return particles != null && particles.emission.enabled;
        }

        /// <summary>The nearest storm in sight of the Captain, or null.</summary>
        internal static WanderingStorm NearestVisibleStorm(Transform boat)
        {
            var weather = WeatherStorms.instance;
            var storms = weather != null ? StormsRef(weather) : null;
            if (!boat || storms == null) return null;
            WanderingStorm best = null;
            float bestDistance = float.MaxValue;
            foreach (var s in storms)
            {
                if (!StormVisible(s)) continue;
                float d = Vector3.Distance(s.transform.position, boat.position);
                if (d < bestDistance) { bestDistance = d; best = s; }
            }
            return best;
        }

        /// <summary>Whether the ship is inside the storm the game's weather follows (the nearest active one).</summary>
        internal static bool InsideStorm(Transform boat)
        {
            var storm = WeatherStorms.instance != null ? WeatherStorms.instance.GetCurrentStorm() : null;
            if (!boat || storm == null || !storm.active) return false;
            Vector3 to = storm.transform.position - boat.position;
            to.y = 0f;
            return to.magnitude < storm.GetRadius();
        }

        private static void PollCalm(bool talk, double gameHours, double now)
        {
            float wind = Wind.currentWind.magnitude;
            bool open = GameState.distanceToLand > CalmMinDistanceToLand;
            bool calm = open && (_calm.On ? wind < CalmOver : wind < CalmBelow);
            if (_calm.Update(calm, now) > 0 && talk && GameCooldown("react.becalmed", gameHours, 6))
                CrewReactions.Fire("react.becalmed", new LineContext().Set("hours_becalmed", 0));
        }

        private static void PollHeel(bool talk, Transform boat, double now)
        {
            float tilt = boat ? Vector3.Angle(boat.up, Vector3.up) : 0f;
            bool hard = _heel.On ? tilt > HeelEndDegrees : tilt > HeelDegrees;
            if (_heel.Update(hard, now) > 0 && talk)
                CrewReactions.Fire("react.overpowered", new LineContext().Set("heel", Mathf.Round(tilt)), cooldownSeconds: 600);
        }

        private static void PollBilge(bool talk, Transform top, double now)
        {
            var damage = top ? top.GetComponent<BoatDamage>() : null;
            float level = damage != null ? damage.waterLevel : 0f;
            bool wet = _bilge.On ? level > BilgeEnd : level > BilgeLevel;
            if (_bilge.Update(wet, now) > 0 && talk)
            {
                var nav = CrewNavigationCoordinator.Instance;
                CrewReactions.Fire("react.bilge", new LineContext().Set("deck", "lowest"), cooldownSeconds: 900,
                    who: c => nav != null && nav.IsOnLowestDeck(c));
            }
        }

        private static void PollPlayer(bool talk, Transform top, Transform world, double gameHours, double now)
        {
            // Swimming right beside the ship, the game still counts the player as on it (currentBoat stays set).
            bool aboard = GameState.currentBoat != null && top && GameState.currentBoat.IsChildOf(top) && !PlayerSwimming.swimming;
            if (aboard)
                _lastAboardAt = (float)now;
            if (aboard && !_aboardWas && _wentAshoreAt >= 0)
            {
                double minutes = (gameHours - _wentAshoreAt) * 60.0;
                if (minutes >= AshoreMinutes && talk)
                    CrewReactions.Fire("react.player_aboard", new LineContext().Set("minutes_ashore", Math.Round(minutes)), cooldownSeconds: 120);
            }
            if (!aboard && _aboardWas)
                _wentAshoreAt = gameHours;
            if (aboard)
                _wentAshoreAt = -1;
            _aboardWas = aboard;

            // Overboard: swimming, just off the boat.
            bool near = false;
            var cam = Camera.main;
            if (world && cam)
                near = (cam.transform.position - world.position).magnitude < OverboardRange;
            // A swim the Captain announced (the command wheel) is not falling in, nor is a dip beside a quay or shore
            // they can climb out onto (the rescue holds off there too).
            bool overboard = PlayerSwimming.swimming && near && now - _lastAboardAt < OverboardRecentSeconds
                             && !ManOverboardRescue.SwimLeaveActive
                             && !ShoreProximity.IsNearLand(ManOverboardRescue.PlayerWorld(), out _);
            if (_overboard.Update(overboard, now) > 0 && talk)
                // Loud: the Captain is in the water, often far astern, and must hear the crew.
                CrewReactions.Fire("react.player_overboard", new LineContext(), cooldownSeconds: 60, loud: true);
        }

        private static void PollVoyage(bool talk, double hoursAtSea)
        {
            double days = hoursAtSea / 24.0;
            if (_voyageDaysWas >= 0 && days >= _voyageDaysWas)
            {
                int milestone = VoyageMilestones.Crossed(_voyageDaysWas, days);
                if (milestone > 0 && talk)
                    CrewReactions.Fire("react.voyage_long", new LineContext().Set("days_at_sea", milestone));
            }
            _voyageDaysWas = days;
        }

        // ---------------------------------------------------------------- helpers

        // The compass bearing (0 north, 90 east) of a horizontal world direction. No +90 here: the autopilot adds that
        // to headings it measures from a boat's transform.forward, which points out the port side, not the bow.
        internal static double Bearing(Vector3 direction) =>
            CompassWords.Normalize(Autopilot.HeadingFromHorizontalForward(direction));

        // Where the wind blows from, as a compass bearing; null when calm.
        internal static double? WindFrom()
        {
            Vector3 w = Wind.currentWind;
            w.y = 0f;
            return w.sqrMagnitude < 0.01f ? (double?)null : Bearing(-w);
        }

        // Once per <hours> of game time for a key. peek: only ask, without starting the cooldown.
        private static bool GameCooldown(string key, double gameHours, double hours, bool peek = false)
        {
            if (!ChatterSystem.SkipGameCooldowns && _gameCooldowns.TryGetValue(key, out double last) && gameHours - last < hours)
                return false;
            if (!peek) _gameCooldowns[key] = gameHours;
            return true;
        }

        /// <summary>Harness: whether a crewman stands on the lowest deck (who may notice the bilge).</summary>
        internal static bool OnLowestDeck(Crewman c) => CrewNavigationCoordinator.Instance?.IsOnLowestDeck(c) ?? false;

        /// <summary>Harness: what the detectors read now.</summary>
        internal static string Describe()
        {
            var world = CrewBoatContextResolver.GetActiveWorldBoat();
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var storm = WeatherStorms.instance != null ? WeatherStorms.instance.GetCurrentStorm() : null;
            string stormText = "none";
            if (storm != null && world)
            {
                Vector3 to = storm.transform.position - world.position;
                to.y = 0f;
                stormText = (storm.active ? "active" : "inactive") + " edge " + Mathf.Round(to.magnitude - storm.GetRadius()) + " m to the "
                    + CompassWords.Point8(Bearing(to)) + (StormVisible(storm) ? ", in sight" : "");
            }
            var seen = NearestVisibleStorm(world);
            if (seen != null && seen != storm && world)
                stormText += "; in sight: " + seen.name + " " + Mathf.Round(Vector3.Distance(seen.transform.position, world.position)) + " m";
            var damage = top ? top.GetComponent<BoatDamage>() : null;
            return "storm " + stormText + (_stormIn.On ? " (in)" : _stormNear.On ? " (sighted)" : "")
                + "; held lines " + CrewReactions.DescribeImportant()
                + "; wind " + Wind.currentWind.magnitude.ToString("0.0") + " from " + (WindFrom().HasValue ? CompassWords.Point16(WindFrom().Value) : "-") + (_calm.On ? " (becalmed)" : "")
                + "; land " + Mathf.Round(GameState.distanceToLand) + " m"
                + "; tilt " + (world ? Vector3.Angle(world.up, Vector3.up).ToString("0") : "-") + (_heel.On ? " (overpowered)" : "")
                + "; bilge " + (damage != null ? (damage.waterLevel * 100f).ToString("0") + "%" : "-") + (_bilge.On ? " (wet)" : "")
                + "; player " + (_aboardWas ? "aboard" : PlayerSwimming.swimming ? "swimming" : "ashore")
                + (_lastWorld && Camera.main ? " " + Mathf.Round((Camera.main.transform.position - _lastWorld.position).magnitude) + " m from the ship" : "")
                + (CrewBoatContextResolver.GetActiveWorldBoat() ? "" : " (no active boat)")
                + "; sale " + (_sale.IsOpen ? _sale.Current.Sales + " sales, " + _sale.Current.Profit : "none");
        }

        internal static void Shutdown()
        {
            _stormNear.Reset();
            _stormIn.Reset();
            _calm.Reset();
            _heel.Reset();
            _bilge.Reset();
            _overboard.Reset();
            _sale.Close();
            _gameCooldowns.Clear();
            _aboardWas = false;
            _wentAshoreAt = -1;
            _lastAboardAt = -999f;
            _voyageDaysWas = -1;
            _lastOrder = null;
            _stormWasInside = false;
            _lastWorld = null;
        }
    }
}
