using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The Captain's order to dock at the destination and only then hand command back (docs/AutoDocking.md, section 6). It is
    /// given with the destination, mostly far out at sea, and stands behind it until the island is close enough to be looked
    /// over. Then the crew plan a way in, the pilot sails it, the deckhands strike sail, throw the lines and heave her in. When
    /// they can't, they call for the Captain. Taking the wheel, or giving the pilot any other order, withdraws it.
    /// </summary>
    internal sealed class DockingOrder
    {
        private const string Phase = "Docking";
        private const float LookEvery = 2f, SteerEvery = 0.5f, TrackEvery = 5f;
        /// <summary>Tries at looking the island over before giving up, and at planning anew when a run in goes wrong.</summary>
        private const int MostLooks = 10, MostRuns = 3;
        /// <summary>The wind has shifted for good when it has been this far from the plan's for this long.</summary>
        private const float ShiftDegrees = 20f, ShiftSpeed = 4f, ShiftSeconds = 10f;
        /// <summary>No new plan on a wind shift nearer the berth than this, nor sooner after the last.</summary>
        private const float ReplanWithin = 350f, ReplanEvery = 30f;
        /// <summary>A new plan when she has been this far off the route for this long.</summary>
        private const float SetOffMetres = 25f, SetOffSeconds = 3f;
        /// <summary>When she stands into danger she is planned for at once, again after this long.</summary>
        private const float DangerEvery = 8f;
        /// <summary>
        /// With no way in only for want of wind, they stand on and look again this often, so many times, while there is this much
        /// clear water round her: more than she sails meanwhile.
        /// </summary>
        private const float WaitForWind = 20f, RoomToWait = 250f;
        private const int MostWaits = 3;
        private const float WithoutPilotSeconds = 30f;
        private const float SlackLinesSeconds = 30f, LinesSeconds = 90f, SettledSeconds = 10f, SettledSpeed = 0.35f, HeaveEvery = 1f;

        internal enum Stage
        {
            None,
            /// <summary>On passage: the island is still too far off.</summary>
            Underway,
            /// <summary>Looking the island over and planning.</summary>
            Looking,
            Sailing,
            /// <summary>The lines are being thrown.</summary>
            Lines,
            HeavingIn,
        }

        internal static DockingOrder Current => CrewRuntime.Current?.Docking;

        internal Stage Now { get; private set; }
        internal DockingGoal Goal { get; private set; }
        /// <summary>Her sails are struck for the berth: nobody is to set or trim them.</summary>
        internal bool SailsStruck => Now >= Stage.Sailing && _helm != null && _helm.Struck;
        /// <summary>She is being sailed in, so her sails are trimmed even if the First Officer's auto-trim is off.</summary>
        internal bool WantsTrim => Now == Stage.Sailing && !SailsStruck;

        /// <summary>For the developers' docking chart: this order once it has been planned, until then the one before; null when there was none.</summary>
        internal DockingChart Chart { get; private set; }
        /// <summary>The rules she is being sailed in by; null when she isn't.</summary>
        internal DockingHelm Helm => _helm;

        /// <summary>The berth she is being sailed to, measured from <paramref name="origin"/>, for her consorts to leave free; null: none.</summary>
        internal MooredVessel? BerthAhead(Vector3 origin)
        {
            if (Now < Stage.Sailing || _route == null || !_island || !_ship) return null;
            Vector3 off = _island.position - origin;
            var berth = _route.Berth;
            return new MooredVessel
            {
                X = berth.LieX + off.x, Z = berth.LieZ + off.z, Heading = berth.LieHeading,
                HalfLength = FlotillaSea.Find(_ship)?.Ship.HalfLength ?? 12f, HalfWidth = FlotillaSea.Find(_ship)?.HalfBeam ?? 4f,
            };
        }

        private string _key, _name;
        private Task<DockingPlan> _plan;
        private DockingHelm _helm;
        private DockingRoute _route;
        // The heave that brought her in, for what it ended on.
        private HeaveInOperation _heave;
        private Transform _island, _ship;
        private Rigidbody _body;
        private int _looks, _runs, _waits;
        private float _nextLook, _clock, _nextSteer, _nextTrack, _unmanned, _shifted, _setOff, _plannedAt, _linesAt, _nextHeave, _settled;
        private bool _linesAgain, _danger, _missesYard, _yardBlocked;

        // ------------------------------------------------------------------ the order

        /// <summary>Docks at the destination just set. With no goal, hands command back near it as ever.</summary>
        internal void Give(string islandKey, string name, DockingGoal? goal)
        {
            End("a new destination was ordered");
            if (goal == null) return;
            _key = islandKey;
            _name = name;
            Goal = goal.Value;
            _looks = _runs = _waits = 0;
            _missesYard = false;
            DockingSurvey.ForgetWind();
            _nextLook = 0f;
            Now = Stage.Underway;
            CrewDebugLog.Info(Phase, "Ordered to dock at " + name + " (" + Goal + ").");
        }

        /// <summary>What a save keeps: the goal, while the destination still stands. The way in is planned anew after loading.</summary>
        internal string Saved => Now >= Stage.Underway && Now <= Stage.Sailing ? Goal.ToString() : null;

        internal void Restore(string islandKey, string name, string saved)
        {
            if (Enum.TryParse(saved, out DockingGoal goal)) Give(islandKey, name, goal);
            else End("a game was loaded");
            Chart = null;
        }

        /// <summary>For the windows: "then dock near the trader", or null.</summary>
        internal string Describe() =>
            Now == Stage.None ? null
            : Now == Stage.Underway ? "then dock " + Place
            : "docking " + (_missesYard ? "as near the shipyard as she can" : Place);

        private string Place => Goal == DockingGoal.Shipyard ? "at the shipyard" : "near the trader";

        private void End(string why)
        {
            if (Now == Stage.None) return;
            CrewDebugLog.Info(Phase, "Docking at " + _name + " ended (" + Now + "): " + why + ".");
            if (Chart != null && !Chart.Ended) Chart.End("Ended: " + why);
            // A destination changed on passage is no docking to report.
            if (Now != Stage.Underway || _record != null || why.StartsWith("failed"))
            {
                Record("ended while " + Now + ": " + why);
                CloseRecord();
            }
            Now = Stage.None;
            if (_route != null) DockingSketches.Over();
            _plan = null;
            _helm = null;
            _route = null;
            _heave = null;
        }

        // ------------------------------------------------------------------ every frame

        internal void Tick()
        {
            if (Now == Stage.None || Time.timeScale <= 0f || !GameState.playing) return;
            var ap = Autopilot.Instance;
            if (ap == null) return;
            DockingSurvey.WatchWind();
            if (Now <= Stage.Sailing && (!ap.HasDestination || ap.destinationKey != _key))
            {
                End("the Captain ordered otherwise");
                return;
            }
            // Another mod holds the helm (docs/CrewApi.md, Control holds): the way in can't be sailed, so the docking
            // is called off; the destination stands. On passage the pilot just stands by.
            if (Now == Stage.Looking || Now == Stage.Sailing)
            {
                var held = Api.CrewControls.BlockerFor(Api.ControlKey.Helm, Source);
                if (held != null)
                {
                    End(Api.CrewControls.Describe(held));
                    return;
                }
            }
            Chart?.Follow();
            switch (Now)
            {
                case Stage.Underway: TickUnderway(ap); break;
                case Stage.Looking: TickLooking(ap); break;
                case Stage.Sailing: TickSailing(ap); break;
                case Stage.Lines: TickLines(); break;
                case Stage.HeavingIn:
                    if (HeaveInOperation.Current == null) Done();
                    break;
            }
        }

        private void TickUnderway(Autopilot ap)
        {
            if (!ap.autopilotEngaged || Time.time < _nextLook) return;
            _nextLook = Time.time + LookEvery;
            if (!CanLook || TiedUp() || (PutToSeaOrder.Current?.Active ?? false)) return;
            _plan = DockingSurvey.Begin(_key, Goal, out string why);
            if (_plan != null)
            {
                Now = Stage.Looking;
                return;
            }
            CrewDebugLog.Debug(Phase, "Can't look " + _name + " over yet: " + why);
            if (++_looks >= MostLooks) Fail("can't look the island over: " + why, DockingTrouble.Unknown);
        }

        /// <summary>
        /// Near enough to plan. Once she has been sailing in, what the crew saw then will do: a run that goes wrong further off than
        /// they can look an island over is still planned again.
        /// </summary>
        private bool CanLook => DockingSurvey.CloseEnough(_key) || _runs > 0 && DockingSurvey.CanPlanAgain(_key);

        /// <summary>Back to making for the island until there is a new way in: the old route's last heading may lead away from it.</summary>
        private void StandBy(Autopilot ap, float seconds)
        {
            Now = Stage.Underway;
            _nextLook = Time.time + seconds;
            ap.EndDockingHeading();
        }

        internal static bool TiedUp()
        {
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var lines = top ? top.GetComponent<BoatMooringRopes>() : null;
            return lines && lines.ropes != null && lines.ropes.Any(r => r && r.IsMoored());
        }

        /// <summary>
        /// The autopilot has come as near as it goes by itself. True when docking goes on from here (or has just failed), so
        /// command isn't handed back in the usual way.
        /// </summary>
        internal bool TakesOver(string islandKey)
        {
            if (Now == Stage.None || islandKey != _key) return false;
            // By the reckoning she is there, but the island isn't.
            if (Now == Stage.Underway && !CanLook) Fail("the island isn't where it was reckoned to be", DockingTrouble.NotThere);
            return true;
        }

        private void TickLooking(Autopilot ap)
        {
            if (!_plan.IsCompleted) return;
            var plan = _plan.Result;
            _plan = null;
            if (plan.Route == null && plan.NoBollards && ++_looks < MostLooks)
            {
                CrewDebugLog.Info(Phase, "No bollards to be seen at " + _name + "; looking again in " + F(LookEvery, "0") + " s.");
                StandBy(ap, LookEvery);
                return;
            }
            ShowPlan(plan);
            if (plan.Route == null && plan.WantsMoreWind && plan.Room > RoomToWait && _waits < MostWaits)
            {
                _waits++;
                CrewDebugLog.Info(Phase, "No way in with so little wind (" + plan.Note + "); looking again in " + F(WaitForWind, "0") + " s.");
                StandBy(ap, WaitForWind);
                return;
            }
            if (plan.Route == null)
            {
                Fail(plan.Refusal + ", " + plan.Trouble + " (" + plan.Note + ")", plan.Trouble);
                return;
            }
            var context = CrewBoatContextResolver.Resolve();
            var island = DockingSurvey.FindIsland(_key);
            if (context == null || !context.TopBoat || !context.Rigidbody || !island)
            {
                Fail("the ship or the island is gone", DockingTrouble.Unknown);
                return;
            }
            _ship = context.TopBoat;
            _body = context.Rigidbody;
            _island = island.transform;
            bool first = _runs++ == 0;
            _waits = 0;
            bool missedBefore = _missesYard;
            Begin(plan);
            Now = Stage.Sailing;
            if (_missesYard && !missedBefore) TellYardMissed();
            else if (first)
                WakeAndCall("the way in to dock is planned", "fo.dock.begin", new LineContext().Set("destination", _name).Set("goal", Goal.ToString().ToLowerInvariant()),
                    "The crew are taking her in to dock at " + _name + ".", ShipRole.Pilot, ShipRole.ChiefOfficer);
        }

        /// <summary>The berth isn't one the shipyard serves: the Captain should know before she is tied up there.</summary>
        private void TellYardMissed() =>
            WakeAndCall("the way in to dock misses the shipyard", _yardBlocked ? "fo.dock.begin.no_yard.vessels" : "fo.dock.begin.no_yard", new LineContext().Set("destination", _name),
                (_yardBlocked ? "Another ship bars the way in to the shipyard at " + _name + ". The crew" : "The crew can't bring her in to the shipyard at " + _name + " and") + " are making for the nearest quay they can. The shipyard can't work on her there.",
                ShipRole.Pilot, ShipRole.ChiefOfficer);

        private void ShowPlan(DockingPlan plan)
        {
            if (Chart == null || Chart.Ended)
            {
                var context = CrewBoatContextResolver.Resolve();
                var island = DockingSurvey.FindIsland(_key);
                Chart = new DockingChart(_name, island ? island.transform : null, context != null ? context.TopBoat : null);
            }
            Chart.Planned(plan.Harbour, plan.Route, plan.Route == null ? "No way in: " + plan.Refusal + " (" + plan.Note + ")"
                : "Planned " + F(plan.Route.Length, "0") + " m, " + plan.Route.Tacks + " tacks (" + plan.Note + ")");
        }

        private void Begin(DockingPlan plan)
        {
            _route = plan.Route;
            _missesYard = plan.MissesYard;
            _yardBlocked = plan.YardBlocked;
            _helm = new DockingHelm(_route);
            _clock = _nextSteer = _nextTrack = _unmanned = _shifted = _setOff = 0f;
            _danger = false;
            _plannedAt = Time.time;
            var berth = _route.Berth;
            string text = "Route " + F(_route.Length, "0") + " m, " + _route.Tacks + " tacks, least clearance " + F(_route.LeastClearance, "0.0")
                + " m; berth at " + F(berth.LieX, "0") + ", " + F(berth.LieZ, "0") + " heading " + F(berth.LieHeading, "0") + ", arriving on "
                + F(berth.ArriveHeading, "0") + ", " + (berth.Starboard ? "starboard" : "port") + " side to" + (berth.InArea ? ", in the shipyard" : _missesYard ? ", not in the shipyard" : "") + "; wind from " + F(_route.Wind.From, "0")
                + " at " + F(_route.Wind.Speed, "0.0") + " m/s (" + plan.Note + ").";
            CrewDebugLog.Info(Phase, text);
            DockingSketches.Ordered(plan.Sketch, _key);
            OpenRecord();
            Record(text);
            Record("points: " + string.Join(" ", _route.Points.Select(p => F(p.X, "0") + "," + F(p.Z, "0") + (p.Tack ? "t" : "")).ToArray()));
        }

        private void TickSailing(Autopilot ap)
        {
            if (!_ship || !_body || !_island)
            {
                Fail("the ship or the island is gone", DockingTrouble.Unknown);
                return;
            }
            // No pilot: the route waits a little for the next one. A pilot who isn't steering has been relieved by the Captain.
            if (VirtualCrewManager.Instance.ActivePilotTask == null)
            {
                _unmanned += Time.deltaTime;
                if (_unmanned > WithoutPilotSeconds) Fail("nobody at the helm", DockingTrouble.NoPilot);
                return;
            }
            if (!ap.autopilotEngaged)
            {
                // A new pilot engages within moments of being posted.
                _unmanned += Time.deltaTime;
                if (_unmanned < 1f) return;
                End("the Captain has the helm");
                ap.ClearDestination();
                Call("fo.dock.captain", null, null, ShipRole.ChiefOfficer, ShipRole.Pilot);
                return;
            }
            _unmanned = 0f;

            _clock += Time.deltaTime;
            Step(ap);
            if (_helm.StrikeNow) StrikeSail();
            if (_helm.LinesNow && ThrowLines())
            {
                _linesAt = _nextHeave = _clock;
                _settled = 0f;
                _linesAgain = false;
                Now = Stage.Lines;
                // She holds this heading from here, and the pilot has no destination any more.
                ap.ClearDestination();
                return;
            }
            if (_helm.Failure != DockingFailure.None)
            {
                RecordHelm();
                if (_helm.Failure == DockingFailure.Aground)
                {
                    // Driving on only sets her harder on it.
                    StrikeSail();
                    Fail("aground, " + F(_helm.Remaining, "0") + " m short", DockingTrouble.Aground);
                    return;
                }
                if (_helm.Struck || _runs >= MostRuns)
                {
                    Fail(_helm.Failure + ", " + F(_helm.Remaining, "0") + " m short", DockingDiagnosis.Of(_helm.Failure));
                    return;
                }
                CrewDebugLog.Info(Phase, "The run in went wrong (" + _helm.Failure + "); planning it again.");
                Chart?.Tell("The run in went wrong (" + _helm.Failure + "); planning again");
                _helm = null;
                // They may be at a new plan already.
                if (_plan != null) Now = Stage.Looking;
                else StandBy(ap, 0f);
                return;
            }
            FollowTheWind();
        }

        private void Step(Autopilot ap)
        {
            var at = _ship.position - _island.position;
            float yaw = _ship.eulerAngles.y, speed = Vector3.Dot(_body.velocity, _ship.forward);
            bool wasTacking = _helm.Tacking;
            _helm.Step(_clock, at.x, at.z, yaw, speed);
            if (_clock >= _nextSteer || _helm.Tacking != wasTacking)
            {
                _nextSteer = _clock + SteerEvery;
                ap.SteerDocking(_helm.Order);
                WorkSailsForTack(speed);
            }
            if (_clock >= _nextTrack)
            {
                _nextTrack = _clock + TrackEvery;
                Record(F(_clock, "0") + " s: " + F(at.x, "0") + "," + F(at.z, "0") + " hdg " + F(yaw, "0") + " order " + F(Mathf.Repeat(_helm.Order, 360f), "0")
                    + " speed " + F(speed, "0.0") + " to go " + F(_helm.Remaining, "0") + " off " + F(_helm.OffRoute, "0"));
            }
        }

        /// <summary>
        /// The Captain's Pre-Tack and Post-Tack orders for the route's tacks (docs/TackStandingOrders.md). The spot is fixed,
        /// so Pre-Tack is ordered on the way there, early enough to be done in time, and the helm doesn't wait for it.
        /// </summary>
        private void WorkSailsForTack(float speed)
        {
            var tack = VirtualCrewManager.Instance.Tack;
            if (_helm.Tacking)
                tack.HelmOver();
            else if (tack.PreparingAhead)
            {
                if (float.IsPositiveInfinity(_helm.ToTack)) tack.Withdraw("no tack on the route any more");
            }
            else if (!tack.Active && _helm.ToTack < Mathf.Max(0f, speed) * tack.LeadSeconds)
                tack.PrepareAhead(_helm.TackSide);
        }

        /// <summary>Keeps the rules up with the wind, and plans anew when it has shifted for good or has set her off the route.</summary>
        private void FollowTheWind()
        {
            if (_plan != null)
            {
                if (!_plan.IsCompleted) return;
                var plan = _plan.Result;
                _plan = null;
                if (plan.Route == null && _danger && Threatens(_helm.HeadsForDanger))
                {
                    Fail("set off the route into danger, and no other way in: " + plan.Note, DockingTrouble.Astray);
                    return;
                }
                _danger = false;
                // Too late, or no better way: the old one stands.
                if (plan.Route == null || _helm.Struck || _helm.Tacking)
                {
                    string kept = "kept the old route: " + (plan.Route == null ? plan.Note : "too late for the new one");
                    Record(kept);
                    Chart?.Tell("Planned again, but " + kept);
                }
                else
                {
                    bool missedBefore = _missesYard;
                    ShowPlan(plan);
                    Begin(plan);
                    if (_missesYard && !missedBefore) TellYardMissed();
                }
                return;
            }
            // (The route's own wind says "no tacking" wherever it needs none, so it is the tacks that count, not the policy.)
            _helm.SetWind(DockingSurvey.WindThisMoment(_route.Ship));
            var wind = DockingSurvey.WindNow(_route.Ship);
            bool shifted = Math.Abs(DockingHelm.Delta(_route.Wind.From, wind.From)) > ShiftDegrees || Math.Abs(wind.Speed - _route.Wind.Speed) > ShiftSpeed
                || !wind.MayTack && _route.Tacks > 0 || wind.Limit > _route.Wind.Limit + 5f;
            _shifted = shifted ? _shifted + Time.deltaTime : 0f;
            _setOff = _helm.Following && _helm.OffRoute > SetOffMetres ? _setOff + Time.deltaTime : 0f;
            if (Time.time - _plannedAt >= DangerEvery && Threatens(_helm.StandsIntoDanger))
            {
                _danger = true;
                CrewDebugLog.Info(Phase, "Standing into danger, " + F(_helm.OffRoute, "0") + " m off the route; planning again.");
            }
            else if (_shifted < ShiftSeconds && _setOff < SetOffSeconds || _helm.Struck || _helm.Tacking || _helm.Remaining < ReplanWithin
                || Time.time - _plannedAt < ReplanEvery) return;
            else
                CrewDebugLog.Info(Phase, F(_helm.OffRoute, "0") + " m off the route, wind now from " + F(wind.From, "0") + " at " + F(wind.Speed, "0.0")
                    + " m/s; planning again.");
            _plannedAt = Time.time;
            _plan = DockingSurvey.Begin(_key, Goal, out _);
        }

        private bool Threatens(Func<float, float, float, bool> danger)
        {
            var at = _ship.position - _island.position;
            return danger(at.x, at.z, _ship.eulerAngles.y);
        }

        // ------------------------------------------------------------------ the deck

        private static CommandSource Source => CommandSource.Crew("First Officer");

        internal static void StrikeSail()
        {
            var manager = VirtualCrewManager.Instance;
            // Whatever is left of a tack must not set sail again.
            manager.Tack.Abandon("striking sail to dock");
            foreach (var sail in manager.AllSails.ToList())
            {
                if (sail is StowedSail || sail.getRealSail() == null || sail.getHalyardWinch() == null) continue;
                manager.AddWorkRequest(new SailWorkTask(sail, "Halyard Reef", new WinchTarget(sail.getHalyardWinch(), 0f)), Source);
            }
        }

        private MooringSide Side => _route.Berth.Starboard ? MooringSide.Starboard : MooringSide.Port;

        private bool ThrowLines()
        {
            // The same command casts off when a line is fast already.
            if (VirtualCrewManager.Instance.CanAddUnmooringRequest(Side) || !CrewCommands.Moor(Source, Side)) return false;
            _helm.LinesOrdered(_ship.eulerAngles.y, Vector3.Dot(_body.velocity, _ship.forward));
            return true;
        }

        private void TickLines()
        {
            if (!_ship || !_body)
            {
                End("the ship is gone");
                return;
            }
            _clock += Time.deltaTime;
            var ropes = _ship.GetComponent<BoatMooringRopes>();
            int fast = ropes && ropes.ropes != null ? ropes.ropes.Count(r => r && r.IsMoored()) : 0;
            var velocity = _body.velocity;
            velocity.y = 0f;
            float waited = _clock - _linesAt;
            // Both lines fast: heave in at once, while she may still carry some way. When there is nothing to haul her in by yet, the
            // crew try again until she lies still.
            _settled = fast >= 2 && velocity.magnitude < SettledSpeed ? _settled + Time.deltaTime : 0f;
            bool giveUp = _settled >= SettledSeconds || waited >= LinesSeconds;
            if (fast >= 2 && _clock >= _nextHeave)
            {
                _nextHeave = _clock + HeaveEvery;
                if (CrewCommands.HeaveIn(Source)) giveUp = true;
            }
            if (fast < 2 && waited > SlackLinesSeconds && !_linesAgain)
            {
                _linesAgain = true;
                VirtualCrewManager.Instance.AddMooringRequests(Side);
            }
            if (!giveUp) return;
            RecordHelm();
            if (fast == 0)
            {
                Fail("no line fast after " + F(waited, "0") + " s", DockingTrouble.NoLines);
                return;
            }
            Record(fast + " lines fast after " + F(waited, "0") + " s");
            CrewCommands.DisengageAutopilot(Source);
            Now = Stage.HeavingIn;
            if (HeaveInOperation.Current == null) CrewCommands.HeaveIn(Source);
            _heave = HeaveInOperation.Current;
        }

        // ------------------------------------------------------------------ how it ends

        private void Done()
        {
            var context = new LineContext().Set("destination", _name).Set("goal", Goal.ToString().ToLowerInvariant());
            string notice = "Docked at " + _name + ". You have command, " + CrewSpeech.AnyTitle() + ".", key = "fo.dock.done";
            var at = _ship && _island ? _ship.position - _island.position : new Vector3(_route.Berth.LieX, 0f, _route.Berth.LieZ);
            double? afloat = DockingSurvey.HoursAfloat(_key, _route, at.x, at.z, _ship ? _ship.eulerAngles.y : _route.Berth.LieHeading);
            if (_heave != null && _heave.TouchedBottom)
            {
                // The berth is too shallow to haul her right up to the quay on this tide.
                CrewDebugLog.Info(Phase, "She touched bottom before she was alongside.");
                key = "fo.dock.done.shallow";
                notice += " The ship touched bottom before she was alongside: heave in again when the tide is higher.";
            }
            else if (afloat != null)
            {
                // The berth was chosen for the tide on the way in: it won't do at low water.
                int hours = (int)afloat.Value;
                string within = hours < 1 ? "less than an hour" : hours == 1 ? "about an hour" : "about " + hours + " hours";
                CrewDebugLog.Info(Phase, "She may touch bottom here at low water, in " + F((float)afloat.Value, "0.0") + " h.");
                key = "fo.dock.done.dries";
                context.Set("hours", within);
                notice += " The ship may touch bottom in " + within + ", as the tide falls.";
            }
            Call(key, context, notice, ShipRole.ChiefOfficer, ShipRole.Pilot);
            End("docked");
        }

        /// <summary>The crew can't: the First Officer, else the Pilot, shouts for the Captain and says why, and the pilot holds the last course.</summary>
        private void Fail(string why, DockingTrouble trouble)
        {
            CrewDebugLog.Info(Phase, "Can't dock at " + _name + ": " + why);
            WakeAndCall("can't dock", DockingDiagnosis.LineKey(trouble), new LineContext().Set("destination", _name),
                DockingDiagnosis.Notice(trouble) + " Guide them in, " + CrewSpeech.AnyTitle() + "!", ShipRole.ChiefOfficer, ShipRole.Pilot);
            Autopilot.Instance?.ClearDestination();
            End("failed, " + why);
        }

        /// <summary>
        /// <see cref="Call"/> for what the Captain must be up for: they are woken, or their wait ended, first. While their eyes
        /// are still closing they can't be woken yet, so the call is held until they are.
        /// </summary>
        internal static void WakeAndCall(string why, string key, LineContext ctx, string notice, params ShipRole[] roles) =>
            WakeAnd(why, () => Call(key, ctx, notice, roles));

        /// <summary><see cref="WakeAndCall"/> for what is more than one line.</summary>
        internal static void WakeAnd(string why, Action call)
        {
            PlayerWaitingState.Interrupt(why);
            if (GameState.sleeping && CrewSpeech.Enabled) CrewReactions.QueueAlarm(call, 60f);
            else call();
        }

        /// <summary>Yelled, so it is heard and shown wherever the Captain is; with nobody to say it, or the Captain busy, a notice.</summary>
        internal static void Call(string key, LineContext ctx, string notice, params ShipRole[] roles)
        {
            var crew = VirtualCrewManager.Instance.Crew;
            foreach (var role in roles)
                foreach (var c in crew.Where(c => c.Role == role).ToList())
                {
                    if (!ChatterSystem.CanTalk(c)) continue;
                    string said = ChatterSystem.TrySay(c, key, ctx ?? new LineContext(), 1.0, null, 0, force: true, loud: true);
                    CrewDebugLog.Info(Phase, key + " " + c.Name + " (" + role + "): " + said);
                    if (said.StartsWith("said")) return;
                }
            if (notice == null) return;
            CrewDebugLog.Info(Phase, key + " notice: " + notice);
            CrewAnnounce.Banner(notice);
        }

        // ------------------------------------------------------------------ for Report Issue

        private const int MostRecords = 5;
        private static readonly List<string> Records = new List<string>();
        private StringBuilder _record;

        /// <summary>The last few dockings (routes, tracks, outcomes), the one under way included; null when there were none.</summary>
        internal static string Report()
        {
            var all = new List<string>(Records);
            if (Current?._record != null) all.Add(Current._record + "(under way)");
            return all.Count == 0 ? null : string.Join("\n\n", all.ToArray());
        }

        private void OpenRecord()
        {
            if (_record == null) _record = new StringBuilder("Docking at " + _name + " (" + _key + ", " + Goal + "), mooring on "
                + (VirtualCrewManager.Instance.CurrentVesselKey ?? "?") + "\n");
        }

        private void Record(string line)
        {
            OpenRecord();
            _record.Append(line).Append('\n');
        }

        private void RecordHelm()
        {
            foreach (string line in _helm.Log)
            {
                CrewDebugLog.Info(Phase, line);
                Record(line);
            }
        }

        private void CloseRecord()
        {
            Records.Add(_record.ToString());
            if (Records.Count > MostRecords) Records.RemoveAt(0);
            _record = null;
        }

        private static string F(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
    }
}
