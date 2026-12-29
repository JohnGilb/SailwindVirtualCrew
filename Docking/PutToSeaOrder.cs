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
    /// The Captain's order to put to sea from a quay (docs/Departure.md), the reverse of <see cref="DockingOrder"/>: the crew look
    /// for a way out while she is still tied up, set sail, cast off, shove her off with her bow swung out if that helps, and the
    /// pilot takes her out to open water. With no way out she stays where she is and they say why. Taking the wheel, or giving the
    /// pilot another order, withdraws it; a destination set meanwhile is made for once she is out.
    /// </summary>
    internal sealed class PutToSeaOrder
    {
        private const string Phase = "PutToSea";
        private const float SteerEvery = 0.5f, TrackEvery = 5f;
        /// <summary>The most the sails may take, then their first trim, and the lines.</summary>
        private const float SailSeconds = 300f, TrimSeconds = 75f, TrimEvery = 2f, LinesSeconds = 120f;
        private const float SailSet = 0.9f;
        private const int MostRuns = 3;
        /// <summary>As when docking: a wind shift for good, set off the route, and how often to plan again.</summary>
        private const float ShiftDegrees = 20f, ShiftSpeed = 4f, ShiftSeconds = 10f, ReplanEvery = 30f;
        private const float SetOffMetres = 25f, SetOffSeconds = 3f, DangerEvery = 8f, NearlyOut = 100f;
        /// <summary>While she gathers way: this far from where she should be by now, with way on, the rest is planned anew.</summary>
        private const float OpeningOff = 5f, OpeningReplanEvery = 6f;
        /// <summary>
        /// She surges and swings on her lines, and in a narrow slip a metre or two decides whether there is room: they look this
        /// often before they give up, so many seconds apart.
        /// </summary>
        private const int MostLooks = 3;
        private const float LookAgainAfter = 4f;
        private const float WithoutPilotSeconds = 30f, ResumeSeconds = 60f;

        internal enum Stage
        {
            None,
            /// <summary>Loaded a game saved on the way out: waiting for ship, island and pilot to be there.</summary>
            Resuming,
            /// <summary>Looking the harbour over, still tied up.</summary>
            Looking,
            MakingSail,
            /// <summary>Ready to go: is there still a way out?</summary>
            Checking,
            CastingOff,
            ShovingOff,
            Sailing,
        }

        internal static PutToSeaOrder Current => CrewRuntime.Current?.PutToSea;

        internal Stage Now { get; private set; }
        internal bool Active => Now != Stage.None;
        /// <summary>From the order until she has steerage way: the sails are this order's, and say nothing about how she sails.</summary>
        internal bool GettingUnderWay => Active && (Now < Stage.Sailing || _helm != null && _helm.Opening);
        /// <summary>Her sails are trimmed even if the First Officer's auto-trim is off.</summary>
        internal bool WantsTrim => Now >= Stage.ShovingOff;
        internal DepartureHelm Helm => _helm;
        internal DepartureRoute Route => _route;
        /// <summary>What a save keeps, once she is off the quay: the island. The way out is planned anew after loading.</summary>
        internal string Saved => Now == Stage.Resuming || Now >= Stage.ShovingOff ? _key : null;
        /// <summary>
        /// What the crew say once she is out, in place of the usual call: the First Officer's order for the destination, put off
        /// until then. False when it can't be said after all. Dropped with the order, however that ends; a save doesn't keep it.
        /// </summary>
        internal Func<bool> OnceOut;

        private string _key;
        private MooringSide? _quay;
        private Task<DeparturePlan> _plan;
        private DepartureRoute _route;
        private DepartureHelm _helm;
        private Transform _island, _ship;
        private Rigidbody _body;
        private List<ICommonSailActions> _sails = new List<ICommonSailActions>();
        /// <summary>Sails left furled because they would not drive her on the way out; set after all if there is no way out without them.</summary>
        private readonly List<ICommonSailActions> _furled = new List<ICommonSailActions>();
        private readonly List<CrewTask> _tasks = new List<CrewTask>();
        private float _since, _clock, _nextSteer, _nextTrack, _unmanned, _shifted, _setOff, _plannedAt, _nextTrim;
        private bool _hoisted, _trimmed, _danger;
        private int _runs, _trims, _looks;
        private float _lookAt;

        private static CommandSource Source => CommandSource.Crew("First Officer");

        // ------------------------------------------------------------------ the order

        /// <summary>The order can be given now: she is made fast, and there is a crew to work her. Cheap enough for the wheel.</summary>
        internal static bool Offered(out string why)
        {
            var mgr = VirtualCrewManager.Instance;
            why = mgr?.Tasks == null || Autopilot.Instance == null || Current == null ? "no crew"
                : Current.Active ? "the crew are putting to sea already"
                : !GameState.playing || GameState.currentShipyard != null ? "she is in a shipyard"
                : !DockingOrder.TiedUp() ? "she isn't made fast"
                : !mgr.HasFirstOfficer ? "no First Officer aboard"
                : mgr.ActivePilotTask == null && mgr.FreshestCrewman(ShipRole.Pilot) == null ? "no pilot available"
                : !mgr.Crew.Any(mgr.IsDeckhandCapable) ? "no deckhand aboard"
                : KedgeOperation.Current != null && !KedgeOperation.Current.Over ? "she is being kedged"
                : mgr.HasPendingMooringRequest(MooringSide.Port) || mgr.HasPendingMooringRequest(MooringSide.Starboard) ? "the lines are being worked"
                : null;
            return why == null;
        }

        internal bool TryGive(out string why)
        {
            if (!Offered(out why)) return false;
            var held = Api.CrewControls.BlockerFor(Api.ControlKey.Helm, Source);
            if (held != null)
            {
                why = Api.CrewControls.Describe(held);
                return false;
            }
            _sails = VirtualCrewManager.Instance.AllSails.Where(s => !(s is StowedSail) && s.getRealSail() != null && s.getHalyardWinch()?.rope != null).ToList();
            if (_sails.Count == 0)
            {
                why = "no sails to set";
                return false;
            }
            _key = DockingSurvey.IslandHere(out why);
            if (_key == null) return false;
            HeaveInOperation.Current?.Stop("putting to sea");
            Reset();
            _quay = ShoveOff.QuaySide();
            CrewDebugLog.Info(Phase, "Ordered to put to sea from " + _key + ", " + (_quay == null ? "no quay close enough to shove off from." : "the quay to " + _quay + "."));
            _plan = DockingSurvey.BeginDeparture(_key, _quay, false, Planned(), Bearing(), out why, willTrim: true);
            if (_plan == null) return false;
            Record("ordered");
            Enter(Stage.Looking);
            return true;
        }

        private void Reset()
        {
            _route = null;
            _helm = null;
            _plan = null;
            _tasks.Clear();
            _furled.Clear();
            _runs = _trims = _looks = 0;
            _lookAt = 0f;
            _hoisted = _trimmed = _danger = false;
            _unmanned = 0f;
            DockingSurvey.ForgetWind();
        }

        /// <summary>The Captain thinks better of it. Still tied up she stays so and the sails come in; off the quay the pilot holds her heading.</summary>
        internal void Cancel(string why, bool strike = true)
        {
            if (!Active) return;
            StopWork();
            if (strike && Now >= Stage.MakingSail && Now < Stage.ShovingOff && DockingOrder.TiedUp()) DockingOrder.StrikeSail();
            Autopilot.Instance?.EndSteerOut();
            End(why);
        }

        internal void Restore(string islandKey)
        {
            End("a game was loaded");
            if (string.IsNullOrEmpty(islandKey)) return;
            Reset();
            _key = islandKey;
            Enter(Stage.Resuming);
        }

        private void Enter(Stage stage)
        {
            Now = stage;
            _since = Time.time;
            CrewDebugLog.Debug(Phase, "Stage: " + stage);
        }

        private float InStage => Time.time - _since;

        private void End(string why)
        {
            if (Now == Stage.None) return;
            CrewDebugLog.Info(Phase, "Putting to sea ended (" + Now + "): " + why + ".");
            Record("ended while " + Now + ": " + why);
            Records.Add(_record.ToString());
            if (Records.Count > MostRecords) Records.RemoveAt(0);
            _record = null;
            Now = Stage.None;
            if (_route != null) DockingSketches.Over();
            _plan = null;
            _helm = null;
            _route = null;
            OnceOut = null;
            _tasks.Clear();
        }

        private void StopWork()
        {
            var mgr = VirtualCrewManager.Instance;
            foreach (var task in _tasks.Where(t => t.Status != CrewTaskStatus.Finished).ToList())
                mgr.Tasks?.Cancel(task, "the order to put to sea was withdrawn");
            _tasks.Clear();
            if (Now != Stage.CastingOff) return;
            foreach (var task in mgr.MooringTasks.ToList()) mgr.Tasks?.Cancel(task, "the order to put to sea was withdrawn");
        }

        // ------------------------------------------------------------------ every frame

        internal void Tick()
        {
            if (Now == Stage.None || Time.timeScale <= 0f || !GameState.playing || GameState.currentlyLoading) return;
            var ap = Autopilot.Instance;
            if (ap == null) return;
            // The order to dock watches it while it stands.
            if (DockingOrder.Current == null || DockingOrder.Current.Now == DockingOrder.Stage.None) DockingSurvey.WatchWind();
            if (GameState.currentShipyard != null)
            {
                End("she is in a shipyard");
                return;
            }
            var held = Api.CrewControls.BlockerFor(Api.ControlKey.Helm, Source);
            if (held != null)
            {
                Cancel(Api.CrewControls.Describe(held));
                return;
            }
            if (Now > Stage.Resuming && Now < Stage.CastingOff && !DockingOrder.TiedUp())
            {
                StopWork();
                End("the lines were cast off meanwhile");
                return;
            }
            switch (Now)
            {
                case Stage.Resuming: TickResuming(ap); break;
                case Stage.Looking: TickLooking(); break;
                case Stage.MakingSail: TickMakingSail(); break;
                case Stage.Checking: TickChecking(); break;
                case Stage.CastingOff: TickCastingOff(ap); break;
                case Stage.ShovingOff:
                    if (Manned(ap)) TickShovingOff();
                    break;
                case Stage.Sailing:
                    if (Manned(ap)) TickSailing(ap);
                    break;
            }
        }

        private void TickResuming(Autopilot ap)
        {
            if (DockingOrder.TiedUp())
            {
                End("she is made fast");
                return;
            }
            if (ap.steeringWheel == null || VirtualCrewManager.Instance.ActivePilotTask == null || !DockingSurvey.CloseEnough(_key) || !FindShip())
            {
                if (InStage > ResumeSeconds) Fail("nobody to take her on out after loading", DepartureTrouble.NoPilot);
                return;
            }
            if (_plan == null)
            {
                _plan = DockingSurvey.BeginDeparture(_key, null, true, null, Bearing(), out string why);
                if (_plan == null) Fail("can't look the harbour over: " + why, DepartureTrouble.Unknown);
                return;
            }
            if (!_plan.IsCompleted) return;
            var plan = _plan.Result;
            _plan = null;
            if (plan.Route == null)
            {
                Fail(plan.Refusal + ", " + plan.Trouble + " (" + plan.Note + ")", plan.Trouble);
                return;
            }
            Steer(ap, plan.Route.Opening[0].Heading);
            Sail(plan);
        }

        private void TickLooking()
        {
            if (!Looked()) return;
            var mgr = VirtualCrewManager.Instance;
            if (mgr.ActivePilotTask == null) CrewCommands.PostPilot(Source, mgr.FreshestCrewman(ShipRole.Pilot));
            DockingOrder.WakeAndCall("putting to sea", "fo.depart.begin", Context(), "The crew are putting to sea.", ShipRole.ChiefOfficer, ShipRole.Pilot);
            ChooseSails();
            Hoist();
            if (MooringLocator.IsCurrentBoatAnchoredFast() && mgr.AnchorWinches != null)
                Order(new SailWorkTask(null, "Raise Anchor", mgr.AnchorWinches.Where(w => w != null).Select(w => new WinchTarget(w, 0f)).ToArray()));
            Enter(Stage.MakingSail);
        }

        private void Hoist()
        {
            foreach (var sail in _sails.Where(s => s.getRealSail() != null && s.getRealSail().currentUnroll < SailSet))
                Order(new SailWorkTask(sail, "Halyard Full", new WinchTarget(sail.getHalyardWinch(), 1f)));
        }

        /// <summary>
        /// Of the sails still furled, sets only those that drive her on the way just planned, or help her get going and don't
        /// hold her back afterwards (<see cref="DepartureSails"/>). What the Captain has set already stays set.
        /// </summary>
        private void ChooseSails()
        {
            _furled.Clear();
            var context = CrewBoatContextResolver.Resolve();
            if (_route == null || context == null || !context.Rigidbody) return;
            var real = _sails.Select(s => s.getRealSail()).ToList();
            var model = ShipReader.Read(context, out _, new HashSet<Sail>(real.Where(r => r)));
            if (model == null) return;
            var choice = DepartureSails.Choose(model, real.Select(r => ShipReader.Alone(r, context.Rigidbody)).ToList(), _route);
            var notes = new List<string>();
            for (int i = 0; i < _sails.Count; i++)
            {
                string figures = _sails[i].getSailName() + " " + F(choice.OnCourse[i], "0") + " N on the way out, " + F(choice.Opening[i], "0") + " getting going";
                bool set = real[i].currentUnroll >= SailSet;
                if (choice.Keep[i] || set)
                {
                    notes.Add(figures + (choice.Keep[i] ? "" : " (set already)"));
                    continue;
                }
                _furled.Add(_sails[i]);
                CrewDebugLog.Info(Phase, "Leaving the " + _sails[i].getSailName() + " furled: " + figures + ".");
            }
            CrewDebugLog.Debug(Phase, "Sails for the way out: " + string.Join("; ", notes) + ".");
            if (_furled.Count == 0) return;
            _sails.RemoveAll(_furled.Contains);
            Record("left furled: " + string.Join(", ", _furled.Select(s => s.getSailName())));
        }

        private void Order(SailWorkTask task)
        {
            VirtualCrewManager.Instance.AddWorkRequest(task, Source);
            _tasks.Add(task);
        }

        /// <summary>A way out has been found. When there is none they say why, and she stays.</summary>
        private bool Looked()
        {
            if (_plan == null)
            {
                if (Time.time < _lookAt) return false;
                // Before sail is made they plan on trimming it; ready to go, by how it is really sheeted.
                _plan = DockingSurvey.BeginDeparture(_key, _quay, false, Planned(), Bearing(), out string why, willTrim: Now == Stage.Looking);
                if (_plan == null) Refuse("can't look the harbour over again: " + why, DepartureTrouble.Unknown);
                return false;
            }
            if (!_plan.IsCompleted) return false;
            var plan = _plan.Result;
            _plan = null;
            if (plan.Route != null)
            {
                _looks = 0;
                _route = plan.Route;
                Describe(plan);
                return true;
            }
            // Under less sail than first planned with, more sail is tried before waiting for room.
            if (!(Now == Stage.Checking && _furled.Count > 0) && RoomMayTurnUp(plan.Trouble) && ++_looks < MostLooks)
            {
                Record("no way out as she lies (" + plan.Refusal + ", " + plan.Trouble + "); looking again");
                _lookAt = Time.time + LookAgainAfter;
                return false;
            }
            if (Now == Stage.Checking && _furled.Count > 0)
            {
                // Under less sail there is no way out after all: the rest go up too, and she is looked over again.
                CrewDebugLog.Info(Phase, "No way out without the " + string.Join(", ", _furled.Select(s => s.getSailName())) + " (" + plan.Refusal + ", " + plan.Trouble + "); setting them too.");
                Record("no way out under less sail (" + plan.Refusal + ", " + plan.Trouble + "); setting the rest");
                _sails.AddRange(_furled);
                _furled.Clear();
                _looks = 0;
                _hoisted = _trimmed = false;
                _trims = 0;
                Hoist();
                Enter(Stage.MakingSail);
                return false;
            }
            Refuse(plan.Refusal + ", " + plan.Trouble + " (" + plan.Note + ")", plan.Trouble);
            return false;
        }

        private static bool RoomMayTurnUp(DepartureTrouble trouble) =>
            trouble == DepartureTrouble.HemmedIn || trouble == DepartureTrouble.Shallow || trouble == DepartureTrouble.NoWayOut;

        private void TickMakingSail()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!_hoisted)
            {
                // A task never taken on the board (the winch was being worked already) has no board.
                bool ready = _tasks.All(t => t.Status == CrewTaskStatus.Finished || t.Board == null);
                if (!ready && InStage < SailSeconds) return;
                var slack = _sails.Where(s => s.getRealSail() == null || s.getRealSail().currentUnroll < SailSet).ToList();
                if (!ready || slack.Count == _sails.Count || MooringLocator.IsCurrentBoatAnchoredFast())
                {
                    Refuse((ready ? "" : "the hands are still at it; ") + slack.Count + " of " + _sails.Count + " sails not set", DepartureTrouble.NoSail);
                    return;
                }
                if (slack.Count > 0) CrewDebugLog.Info(Phase, slack.Count + " of " + _sails.Count + " sails couldn't be set; leaving without.");
                _sails.RemoveAll(slack.Contains);
                _tasks.Clear();
                Record("sail set after " + F(InStage, "0") + " s");
                _hoisted = true;
                _nextTrim = 0f;
                Enter(Stage.MakingSail);
                return;
            }
            // Let go with her sails slack, she would only drift onto something.
            Trim();
            if (!_trimmed && InStage < TrimSeconds) return;
            Record("sails trimmed after " + F(InStage, "0") + " s" + (_trimmed ? "" : ", not done yet"));
            _plan = DockingSurvey.BeginDeparture(_key, _quay, false, Planned(), Bearing(), out string why);
            if (_plan == null) Refuse("can't look the harbour over again: " + why, DepartureTrouble.Unknown);
            else Enter(Stage.Checking);
        }

        private void TickChecking()
        {
            if (!Looked()) return;
            if (!FindShip())
            {
                Refuse("the ship or the island is gone", DepartureTrouble.Unknown);
                return;
            }
            CastOff();
            Enter(Stage.CastingOff);
        }

        /// <summary>Has the sails trimmed until there is nothing left to do: a lateen is thought over first, and worked when asked again.</summary>
        private void Trim()
        {
            var mgr = VirtualCrewManager.Instance;
            if (_trimmed || Time.time < _nextTrim || mgr.SailWorkUnderWay) return;
            _nextTrim = Time.time + (Now == Stage.Sailing ? 2f : 1f) * TrimEvery;
            // With a sharp eye there is always something left to better; twice over is enough to leave on.
            if (!mgr.TrimAllSailsNow(out bool thinking) && !thinking || !thinking && ++_trims >= 2) _trimmed = true;
            if (_trimmed) _trims = 0;
        }

        private static void CastOff()
        {
            var mgr = VirtualCrewManager.Instance;
            foreach (var side in new[] { MooringSide.Port, MooringSide.Starboard })
                if (mgr.CanAddUnmooringRequest(side)) CrewCommands.Moor(Source, side);
        }

        private void TickCastingOff(Autopilot ap)
        {
            if (DockingOrder.TiedUp())
            {
                // A line somebody gave up on is ordered again; nothing happens for those being worked.
                if (InStage > LinesSeconds) Refuse("still made fast after " + F(InStage, "0") + " s", DepartureTrouble.LinesFast);
                else CastOff();
                return;
            }
            // Somebody may still be walking back from the last line: that is no reason to wait.
            foreach (var task in VirtualCrewManager.Instance.MooringTasks.ToList()) VirtualCrewManager.Instance.Tasks?.Cancel(task, "every line is off");
            RecordPlace("lines off after " + F(InStage, "0") + " s");
            if (ap.steeringWheel == null) ap.FindHelmComponents();
            Steer(ap, _route.Opening[0].Heading);
            if (_quay != null && _route.Start.Off > 0f && !ShoveOff.TryStart(_quay.Value, _route, out string why))
            {
                CrewDebugLog.Info(Phase, "No shove: " + why + ".");
                Record("no shove: " + why);
            }
            if (ShoveOff.Active) Enter(Stage.ShovingOff);
            // Nothing to push against: she goes as she lies, which is what was just planned.
            else Sail(new DeparturePlan { Route = _route, Note = "as planned" });
        }

        private static void Steer(Autopilot ap, float heading)
        {
            ap.SteerOut(heading);
            if (!ap.autopilotEngaged) ap.Engage();
        }

        private void TickShovingOff()
        {
            if (ShoveOff.Active) return;
            // The shove never leaves her quite where it was meant to, and the wind has had her meanwhile: plan from how she really is.
            if (_plan == null)
            {
                RecordPlace("shoved off");
                _plannedAt = Time.time;
                _plan = DockingSurvey.BeginDeparture(_key, null, true, Planned(), Bearing(), out _);
                if (_plan != null) return;
            }
            else if (!_plan.IsCompleted) return;
            var plan = _plan?.Result;
            _plan = null;
            // She has sailed on while they were at it.
            float since = Time.time - _plannedAt;
            if (plan?.Route == null)
            {
                since = 0f;
                Record("no way out from here (" + (plan == null ? "no plan" : plan.Refusal + ", " + plan.Note) + "); going by the last plan");
                plan = new DeparturePlan { Route = _route, Note = "the last plan" };
            }
            Sail(plan);
            _clock = since;
        }

        private void Sail(DeparturePlan plan)
        {
            Begin(plan);
            _runs++;
            Enter(Stage.Sailing);
            _trimmed = false;
        }

        private void Begin(DeparturePlan plan)
        {
            _route = plan.Route;
            _helm = new DepartureHelm(_route);
            _clock = _nextSteer = _nextTrack = _shifted = _setOff = 0f;
            _danger = false;
            _plannedAt = Time.time;
            Describe(plan);
        }

        private bool FindShip()
        {
            var context = CrewBoatContextResolver.Resolve();
            var island = DockingSurvey.FindIsland(_key);
            if (context == null || !context.TopBoat || !context.Rigidbody || !island) return false;
            _ship = context.TopBoat;
            _body = context.Rigidbody;
            _island = island.transform;
            return true;
        }

        private float Heading => _helm?.Order ?? _route.Opening[0].Heading;

        /// <summary>The pilot is at the wheel and steering her out; ends the order when the Captain has taken it, or ordered otherwise.</summary>
        private bool Manned(Autopilot ap)
        {
            if (!_ship || !_body || !_island)
            {
                End("the ship or the island is gone");
                return false;
            }
            if (VirtualCrewManager.Instance.ActivePilotTask == null)
            {
                _unmanned += Time.deltaTime;
                if (_unmanned > WithoutPilotSeconds) Fail("nobody at the helm", DepartureTrouble.NoPilot);
                return false;
            }
            if (_unmanned > 0f)
            {
                // The next pilot takes over where the last one left off.
                _unmanned = 0f;
                if (!ap.autopilotEngaged || !ap.SteeredOut) Steer(ap, Heading);
                return true;
            }
            if (!ap.autopilotEngaged)
            {
                ap.EndSteerOut();
                End("the Captain has the helm");
                DockingOrder.Call("fo.depart.captain", null, null, ShipRole.ChiefOfficer, ShipRole.Pilot);
                return false;
            }
            // Any other order to the pilot ends it, but a destination: that is for when she is out.
            if (!ap.SteeredOut)
            {
                if (!ap.HasDestination)
                {
                    End("the Captain ordered otherwise");
                    return false;
                }
                ap.SteerOut(Heading);
            }
            return true;
        }

        private void TickSailing(Autopilot ap)
        {
            if (DockingOrder.TiedUp())
            {
                Cancel("a line was made fast", strike: false);
                return;
            }
            _clock += Time.deltaTime;
            var at = _ship.position - _island.position;
            float yaw = _ship.eulerAngles.y, speed = Vector3.Dot(_body.velocity, _ship.forward);
            bool wasTacking = _helm.Route.Tacking, wasOpening = _helm.Opening;
            _helm.Step(_clock, at.x, at.z, yaw, speed);
            if (wasOpening && !_helm.Opening) RecordPlace("steerage way");
            if (_clock >= _nextSteer || _helm.Route.Tacking != wasTacking)
            {
                _nextSteer = _clock + SteerEvery;
                ap.SteerOut(_helm.Order);
                if (!_helm.Opening) WorkSailsForTack(speed);
            }
            if (_clock >= _nextTrack)
            {
                _nextTrack = _clock + TrackEvery;
                RecordPlace(null);
            }
            // As she turns and gathers way, what was trimmed at the quay won't do any more: they keep at it, and once more on her course.
            if (_helm.Opening && _trimmed || wasOpening && !_helm.Opening) _trimmed = false;
            Trim();
            if (_helm.Out) Done(ap);
            else if (_helm.Failure != DockingFailure.None) GoneWrong();
            else FollowTheWind();
        }

        private void GoneWrong()
        {
            var failure = _helm.Failure;
            foreach (string line in _helm.Route.Log) Record(line);
            if (failure == DockingFailure.Aground)
            {
                // Driving on only sets her harder on it.
                DockingOrder.StrikeSail();
                Fail("aground", DepartureTrouble.Aground);
                return;
            }
            if (_runs >= MostRuns)
            {
                Fail(failure.ToString(), DepartureDiagnosis.Of(failure));
                return;
            }
            CrewDebugLog.Info(Phase, "It went wrong (" + failure + "); planning again.");
            Record("went wrong: " + failure + "; planning again");
            _plan = null;
            Enter(Stage.ShovingOff);
        }

        /// <summary>The Captain's tack orders for the route's tacks, as when docking.</summary>
        private void WorkSailsForTack(float speed)
        {
            var tack = VirtualCrewManager.Instance.Tack;
            var route = _helm.Route;
            if (route.Tacking)
                tack.HelmOver();
            else if (tack.PreparingAhead)
            {
                if (float.IsPositiveInfinity(route.ToTack)) tack.Withdraw("no tack on the route any more");
            }
            else if (!tack.Active && route.ToTack < Mathf.Max(0f, speed) * tack.LeadSeconds)
                tack.PrepareAhead(route.TackSide);
        }

        /// <summary>Plans anew when the wind has shifted for good or has set her off the route, as when docking.</summary>
        private void FollowTheWind()
        {
            if (_plan != null)
            {
                if (!_plan.IsCompleted) return;
                var plan = _plan.Result;
                _plan = null;
                if (plan.Route == null && _danger && Threatens(_helm.Route.HeadsForDanger))
                {
                    Fail("set off the route into danger, and no other way out: " + plan.Note, DepartureTrouble.Astray);
                    return;
                }
                _danger = false;
                if (plan.Route == null || _helm.Route.Tacking) Record("kept the old route: " + (plan.Route == null ? plan.Refusal + ", " + plan.Note : "tacking"));
                else
                {
                    // She has sailed on while they were at it.
                    float since = Time.time - _plannedAt;
                    Begin(plan);
                    if (_helm.Opening) _clock = since;
                }
                return;
            }
            _helm.SetWind(DockingSurvey.WindThisMoment(_route.Ship));
            if (_helm.Opening)
            {
                float speed = Vector3.Dot(_body.velocity, _ship.forward);
                if (_helm.Off < OpeningOff || speed < DeparturePlanner.Steerage || Time.time - _plannedAt < OpeningReplanEvery) return;
                Record(F(_clock, "0") + " s: " + F(_helm.Off, "0") + " m from where she should be; planning the rest anew");
                _plannedAt = Time.time;
                _plan = DockingSurvey.BeginDeparture(_key, null, true, Planned(), Bearing(), out _);
                return;
            }
            var wind = DockingSurvey.WindNow(_route.Ship);
            bool shifted = Math.Abs(DockingHelm.Delta(_route.Wind.From, wind.From)) > ShiftDegrees || Math.Abs(wind.Speed - _route.Wind.Speed) > ShiftSpeed
                || !wind.MayTack && _route.Tacks > 0 || wind.Limit > _route.Wind.Limit + 5f;
            _shifted = shifted ? _shifted + Time.deltaTime : 0f;
            _setOff = _helm.Route.Following && _helm.Off > SetOffMetres ? _setOff + Time.deltaTime : 0f;
            if (Time.time - _plannedAt >= DangerEvery && Threatens(_helm.Route.StandsIntoDanger)) _danger = true;
            else if (_shifted < ShiftSeconds && _setOff < SetOffSeconds || _helm.Route.Tacking || _helm.Remaining < NearlyOut || Time.time - _plannedAt < ReplanEvery) return;
            CrewDebugLog.Info(Phase, F(_helm.Off, "0") + " m off the route, wind now from " + F(wind.From, "0") + " at " + F(wind.Speed, "0.0") + " m/s"
                + (_danger ? ", standing into danger" : "") + "; planning again.");
            _plannedAt = Time.time;
            _plan = DockingSurvey.BeginDeparture(_key, null, true, null, Bearing(), out _);
        }

        private bool Threatens(Func<float, float, float, bool> danger)
        {
            var at = _ship.position - _island.position;
            return danger(at.x, at.z, _ship.eulerAngles.y);
        }

        // ------------------------------------------------------------------ what the plans go by

        private HashSet<Sail> Planned() => new HashSet<Sail>(_sails.Select(s => s.getRealSail()).Where(s => s));

        /// <summary>Compass bearing to the destination as the crew know it, or NaN: she comes out on that side if it pays.</summary>
        private static float Bearing()
        {
            var ap = Autopilot.Instance;
            if (ap == null || !ap.HasDestination) return float.NaN;
            float east, north;
            if (ap.destinationIsMark)
            {
                var mark = DockingSurvey.FindIsland(ap.destinationKey);
                var top = CrewBoatContextResolver.GetActiveTopBoat();
                if (!mark || !top) return float.NaN;
                var to = mark.transform.position - top.position;
                east = to.x;
                north = to.z;
            }
            else
            {
                if (!VirtualCrewManager.Instance.TryGetNavigatorPosition(out float latitude, out float longitude)) return float.NaN;
                east = ap.destinationLongitude - longitude;
                north = ap.destinationLatitude - latitude;
            }
            return Mathf.Repeat(Mathf.Atan2(east, north) * Mathf.Rad2Deg, 360f);
        }

        // ------------------------------------------------------------------ how it ends

        private static LineContext Context()
        {
            var ap = Autopilot.Instance;
            return ap != null && ap.HasDestination ? new LineContext().Set("destination", ap.DestinationName) : new LineContext();
        }

        private void Done(Autopilot ap)
        {
            RecordPlace("out");
            var context = Context();
            bool bound = ap.HasDestination;
            string notice = bound ? "Clear of the harbour. The pilot is steering for " + ap.DestinationName + "."
                : "Clear of the harbour. The pilot is holding this heading: give them a course, " + CrewSpeech.AnyTitle() + ".";
            ap.EndSteerOut();
            var onceOut = OnceOut;
            DockingOrder.WakeAnd("out of harbour", () =>
            {
                if (onceOut == null || !onceOut())
                    DockingOrder.Call(bound ? "fo.depart.done.bound" : "fo.depart.done", context, notice, ShipRole.ChiefOfficer, ShipRole.Pilot);
            });
            End("out in open water");
        }

        /// <summary>She can't go, and is still tied up: the sails come in again.</summary>
        private void Refuse(string why, DepartureTrouble trouble)
        {
            CrewDebugLog.Info(Phase, "Can't put to sea: " + why);
            StopWork();
            if (Now >= Stage.MakingSail) DockingOrder.StrikeSail();
            Say(trouble, " She stays tied up.");
            End("refused, " + why);
        }

        /// <summary>It went wrong on the way out: the Captain has to take over.</summary>
        private void Fail(string why, DepartureTrouble trouble)
        {
            CrewDebugLog.Info(Phase, "Can't take her out: " + why);
            Autopilot.Instance?.EndSteerOut();
            Say(trouble, " Take her out, " + CrewSpeech.AnyTitle() + "!");
            End("failed, " + why);
        }

        private static void Say(DepartureTrouble trouble, string then) =>
            DockingOrder.WakeAndCall("can't put to sea", DepartureDiagnosis.LineKey(trouble), Context(), DepartureDiagnosis.Notice(trouble) + then,
                ShipRole.ChiefOfficer, ShipRole.Pilot);

        // ------------------------------------------------------------------ for Report Issue

        private const int MostRecords = 5;
        private static readonly List<string> Records = new List<string>();
        private StringBuilder _record;

        /// <summary>The last few departures (routes, tracks, outcomes), the one under way included; null when there were none.</summary>
        internal static string Report()
        {
            var all = new List<string>(Records);
            if (Current?._record != null) all.Add(Current._record + "(under way)");
            return all.Count == 0 ? null : string.Join("\n\n", all.ToArray());
        }

        private void Record(string line)
        {
            if (_record == null) _record = new StringBuilder("Putting to sea from " + _key + " in " + (VirtualCrewManager.Instance.CurrentVesselKey ?? "?") + "\n");
            _record.Append(line).Append('\n');
        }

        private void RecordPlace(string what)
        {
            if (!_ship || !_body || !_island) return;
            var at = _ship.position - _island.position;
            Record((what == null ? "" : what + ", ") + F(_clock, "0") + " s: " + F(at.x, "0.0") + "," + F(at.z, "0.0") + " hdg " + F(_ship.eulerAngles.y, "0")
                + (_helm == null ? "" : (_helm.Opening ? " opening" : "") + " order " + F(Mathf.Repeat(_helm.Order, 360f), "0") + " to go " + F(_helm.Remaining, "0")
                    + " off " + F(_helm.Off, "0.0"))
                + " speed " + F(Vector3.Dot(_body.velocity, _ship.forward), "0.0") + " aside " + F(Vector3.Dot(_body.velocity, _ship.right), "0.0"));
        }

        private void Describe(DeparturePlan plan)
        {
            var r = plan.Route;
            string text = "Way out " + F(r.Length, "0") + " m, " + r.Tacks + " tacks, least clearance " + F(r.LeastClearance, "0.0") + " m; "
                + (r.Start.Off > 0f ? "shoved " + F(r.Start.Off, "0.0") + " m off, swung " + F(r.Start.Swing, "0") + " degrees; " : "")
                + "opening " + F(r.OpeningSeconds, "0") + " s: " + string.Join(", ", r.Opening.Select(o => "at " + F(o.At, "0") + " s " + F(Mathf.Repeat(o.Heading, 360f), "0")).ToArray())
                + "; wind from " + F(r.Wind.From, "0") + " at " + F(r.Wind.Speed, "0.0") + " m/s (" + plan.Note + ").";
            CrewDebugLog.Info(Phase, text);
            DockingSketches.Ordered(plan.Sketch, _key);
            Record(text);
            Record("points: " + string.Join(" ", r.Points.Select(p => F(p.X, "0") + "," + F(p.Z, "0") + (p.Tack ? "t" : "")).ToArray()));
        }

        private static string F(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
    }
}
