using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship sailing in to a berth or out from one (docs/Flotilla.md, Docking): the route is the flagship's
    /// <see cref="DockingPlanner"/>'s or <see cref="DeparturePlanner"/>'s, and so is the helm. The quiet help turns her, holds her on
    /// the line, keeps her moving, and takes her way off as she comes to the berth. Also sets down alongside a ship that came in
    /// with the Captain far away.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>She is brought in from no further than this (metres from the port), and in no less wind than this (m/s).</summary>
        private const float SailInFrom = 1500f, LeastWind = 1.5f;
        private const int MostSailTries = 2;
        private const float SailAgainSeconds = 60f, LookAhead = 20f;
        /// <summary>Her speed as the lines would be ordered: what the helm strikes sail for.</summary>
        private const float ArriveSpeed = 1f;
        /// <summary>So far off the route, for so long, it is made anew.</summary>
        private const float AstrayMetres = 25f, AstraySeconds = 5f, DangerEvery = 3f;
        /// <summary>This near the spot off her berth, and lying about as she is to, she is slid straight in.</summary>
        private const float SlideFrom = 6f, SlideWithin = 20f, CarriedWithin = 1f;
        private const float ShoveSeconds = 45f, ShovedWithin = 0.7f, ShovedRound = 6f;
        /// <summary>The same as the flagship's way out counts as done (DepartureHelm).</summary>
        private const float AtTheEnd = 20f, NearTheEnd = 150f, WellOut = 100f;
        /// <summary>The wind's strength is averaged over about this many seconds for a route.</summary>
        private const float WindSeconds = 60f;

        /// <summary>What is asked of the planners, gathered for another thread.</summary>
        private sealed class DockQuestion
        {
            internal HarbourInput Input;
            internal DockingShip Ship;
            internal CreepPoint From;
            internal float GoalX, GoalZ;
            internal bool Leaving, OnlySail;
            internal DockingBerth Again;
            // For a way under sail; no model: none is looked for.
            internal ShipModel Model;
            internal float WindFrom, WindSpeed, Bearing = float.NaN, Yaw = float.NaN;
            internal int WindPoints;
            internal bool Wear;
            internal bool? QuayToStarboard;
            /// <summary>With no berth she can get to, a trading anchorage to look for; null: none.</summary>
            internal AnchorageQuestion Anchorage;
            /// <summary>The tide to come (null: none), low water, and the sea as it stands now.</summary>
            internal TideForecast Tide;
            internal float Low, SeaNow, HoursASecond;
            /// <summary>The least water there will be in the seconds to come.</summary>
            internal float SeaIn(float seconds) => TideForecast.SeaUntil(Tide, Low, SeaNow, seconds * HoursASecond);
        }

        private DockingHelm _passage;
        /// <summary>The way in is looked for while she sails on toward the port.</summary>
        private bool _approach;
        private int _sailTries;
        private float _passageTime, _astraySince = -1f, _nextDanger, _windMean = -1f;

        /// <summary>She sails by the harbour route.</summary>
        private bool UnderSail => _dock == DockStage.Sailing && _passage != null;
        /// <summary>What she steers, and whether she is going about: by the harbour route, or on her own course.</summary>
        private float Steers => UnderSail ? _passage.Order : _course.Steer;
        private bool GoesAbout => UnderSail ? _passage.Tacking : _course.Tacking;
        private bool Wears => !UnderSail && _course.Wearing;
        internal DockingHelm Passage => _passage;

        private static float WindNow => RemoteCourse.Compass(Mathf.Atan2(-Wind.currentWind.x, -Wind.currentWind.z) * Mathf.Rad2Deg);

        private void WatchWind()
        {
            float now = Wind.currentWind.magnitude;
            _windMean = _windMean < 0f ? now : Mathf.Lerp(_windMean, now, 1f / WindSeconds);
        }

        // ------------------------------------------------------------------ the way

        private bool MaySailIn() =>
            _clock >= _sailNext && _sailTries < MostSailTries && _windMean >= LeastWind && IslandNaming.TryGetPort(IslandNaming.FindByKey(_under.placeKey), out var port)
            && new Vector2(port.transform.position.x - Top.position.x, port.transform.position.z - Top.position.z).magnitude < SailInFrom;

        // Her sails as she could set them, the wind and the Captain's policies.
        private void AskForSail(DockQuestion look)
        {
            if (_sailTries >= MostSailTries || _windMean < LeastWind)
                return;
            try
            {
                look.Model = ShipReader.Read(new CrewBoatContext { TopBoat = Top }, out string why, Sails.All.Select(s => s.getRealSail()).Where(s => s).ToList());
                if (look.Model == null)
                    CrewDebugLog.Info("Flotilla", Key + " can't be sailed in harbour: " + why + ".");
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Flotilla", Key + "'s sailing can't be worked out: " + e.Message);
            }
            var manager = VirtualCrewManager.Instance;
            look.WindFrom = WindNow;
            look.WindSpeed = _windMean;
            look.WindPoints = manager.ClosestWindPoints;
            look.Wear = manager.FirstOfficerDestinationWear;
            if (look.Leaving)
            {
                look.QuayToStarboard = QuaySide();
                if (_under.kind == FlotillaOrderKind.HoldHeading)
                    look.Bearing = _under.heading;
                else if (FlotillaOrderRules.IsVoyage(_under) && IslandNaming.FindByKey(_under.placeKey) is IslandHorizon to && to && to != _dockAt)
                    look.Bearing = SeaRules.Bearing(to.transform.position.x - Top.position.x, to.transform.position.z - Top.position.z);
                else if (_under.kind == FlotillaOrderKind.Follow && FlotillaSea.Flagship is FlotillaSea.Contact flagship && flagship.Root)
                    look.Bearing = SeaRules.Bearing(flagship.Root.position.x - Top.position.x, flagship.Root.position.z - Top.position.z);
                return;
            }
            // Lying still she can be turned to any heading; with way on, no sharp turn if there is another way, and from where she will be then.
            if (_speed > 0.8f)
            {
                look.Yaw = look.From.Heading;
                if (Holds)
                    return; // She waits for the answer (MoveOnRails).
                look.From.X += _drift.x * 2f;
                look.From.Z += _drift.z * 2f;
            }
        }

        // Where her lines are made fast, seen from her; null: she isn't.
        private bool? QuaySide()
        {
            float side = _ropes.ropes.Where(r => r && r.IsMoored()).Sum(r => Mathf.Sign(Vector3.Dot(r.transform.position - Top.position, Top.right)));
            return side == 0f ? (bool?)null : side > 0f;
        }

        // On another thread. Null when there is no way she can sail, or none was asked for (then nothing is said).
        private static DockPlan FindSailed(DockingHarbour harbour, DockQuestion look, out string refused)
        {
            refused = null;
            if (look.Model == null)
                return null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ShipFigures.Work(look.Model, look.WindSpeed, look.Ship);
            // The help turns her through the wind: she tacks where that is quicker, whatever the Captain's policy or her rig.
            var wind = DockingWind.Under(look.Ship, look.WindFrom, look.WindSpeed, look.WindPoints, look.Wear, assisted: true);
            string told = ", wind " + wind.From.ToString("F0") + " at " + wind.Speed.ToString("F1") + " m/s, no closer than " + wind.Limit.ToString("F0") + "; " + clock.ElapsedMilliseconds + " ms for her figures, ";
            List<CreepPoint> Path(List<RoutePoint> points) => points.Select(p => new CreepPoint { X = p.X, Z = p.Z, Heading = p.Heading }).ToList();
            if (look.Leaving)
            {
                var lying = new DepartureStart { X = look.From.X, Z = look.From.Z, Heading = look.From.Heading };
                var starts = look.QuayToStarboard.HasValue ? DepartureShove.Starts(harbour, look.Ship, lying, look.QuayToStarboard.Value) : DepartureShove.Turned(harbour, lying);
                var refusal = DepartureRefusal.NoRoom;
                var route = starts.Count == 0 ? null : DeparturePlanner.Plan(harbour, look.Ship, look.Model, wind, starts, out refusal, look.Bearing);
                if (route == null)
                {
                    refused = "no way out under sail: " + refusal + " of " + starts.Count + " starts" + told + clock.ElapsedMilliseconds + " ms in all";
                    return null;
                }
                return new DockPlan
                {
                    Out = route, Path = Path(route.Points), From = look.From, Ship = look.Ship,
                    Log = "out under sail, " + route.Length.ToString("F0") + " m with " + route.Tacks + " tacks, shoved " + route.Start.Off.ToString("F0") + " m off and " + route.Start.Swing.ToString("F0") + " round" + told + clock.ElapsedMilliseconds + " ms in all.",
                };
            }
            var found = DockingPlanner.Plan(harbour, look.Ship, wind, look.From.X, look.From.Z, look.GoalX, look.GoalZ, out var why, out string note, look.Yaw);
            if (found == null)
            {
                refused = "no way in under sail: " + why + " (" + note + ")" + told + clock.ElapsedMilliseconds + " ms in all";
                return null;
            }
            return new DockPlan
            {
                In = found, Berth = found.Berth, Path = Path(found.Points), From = look.From, Ship = look.Ship,
                Log = "in under sail to " + found.Berth.Walk.ToString("F0") + " m from the trader, " + found.Length.ToString("F0") + " m with " + found.Tacks + " tacks" + told + clock.ElapsedMilliseconds + " ms in all; " + note,
            };
        }

        // ------------------------------------------------------------------ sail from part way out

        /// <summary>
        /// While she creeps out, whether she could sail from where she is now is asked this often (seconds), once she has moved so far
        /// (metres) since it was last asked: what kept her from sailing is often only the berth itself.
        /// </summary>
        private const float SailCheckSeconds = 15f, SailCheckMoved = 10f;
        private Task<DockPlan> _sailCheck;
        private float _sailCheckAt;
        private Vector2 _sailCheckFrom;
        private readonly Dictionary<Transform, Vector3> _sailCheckShips = new Dictionary<Transform, Vector3>();

        private void StartSailChecks()
        {
            _sailCheck = null;
            _sailCheckAt = _clock + SailCheckSeconds;
            _sailCheckFrom = InHarbour;
        }

        // Every second while she creeps out. True: she has set sail by the way found.
        private bool SailFromHere(Vector2 at)
        {
            if (_sailCheck != null)
                return _sailCheck.IsCompleted && SailCheckDone();
            if (_clock < _sailCheckAt || (at - _sailCheckFrom).magnitude < SailCheckMoved || _sailTries >= MostSailTries || _windMean < LeastWind)
                return false;
            _sailCheckAt = _clock + SailCheckSeconds;
            _sailCheckFrom = at;
            SetHull();
            if (!DockingSurvey.TryReadFor(Top, _dockAt, _dockSurvey, out var input, out var ship, out var from, out _))
                return false;
            Vector3 origin = _dockAt.transform.position;
            input.Vessels.AddRange(FlotillaService.DocksTaken(this, origin));
            input.TroughAtDocks = 0.4f;
            // Cast off, she has no quay to be shoved from: the way starts where she is, as she heads.
            var look = new DockQuestion { Input = input, Ship = ship, Leaving = true, From = new CreepPoint { X = from.x, Z = from.y, Heading = Yaw } };
            AskForSail(look);
            if (look.Model == null)
                return false;
            AskForTide(look, _dockSurvey);
            _sailCheckShips.Clear();
            foreach (var c in FlotillaSea.Ships)
                if (c != null && c.Root && c.Root != Top)
                    _sailCheckShips[c.Root] = c.Root.position - origin;
            _sailCheck = Task.Run(() =>
            {
                var harbour = new DockingHarbour(look.Input.At(look.SeaIn(LeaveSeconds)), look.Ship);
                var way = FindSailed(harbour, look, out string refused);
                if (way == null)
                    return new DockPlan { Log = refused };
                way.Picture = harbour.Picture();
                return way;
            });
            return false;
        }

        private bool SailCheckDone()
        {
            var done = _sailCheck;
            _sailCheck = null;
            if (done.Status != TaskStatus.RanToCompletion)
            {
                CrewDebugLog.Warn("Flotilla", Key + "'s way out under sail can't be worked out: " + done.Exception?.GetBaseException());
                return false;
            }
            var plan = done.Result;
            if (plan.Out == null)
            {
                CrewDebugLog.Debug("Flotilla", Key + " creeps on: " + plan.Log + ".");
                return false;
            }
            // Held up by a ship, she waits for it to pass and then creeps on, or tries anew; under sail she couldn't wait.
            if (_dock != DockStage.Creeping || !_dockOut || _shipSince >= 0f)
                return false;
            string crept = (_clock - _dockSince).ToString("F0");
            CrewDebugLog.Info("Flotilla", Key + " sets sail after creeping " + crept + " s: " + plan.Log);
            RemoteLog.Event(Key, "sets sail after creeping " + crept + " s: " + plan.Log);
            _dockPlan = plan;
            _dockShips.Clear();
            foreach (var s in _sailCheckShips)
                _dockShips[s.Key] = s.Value;
            _creep = null;
            DrawWay();
            SetOff();
            return true;
        }

        // Shoved off, or turned on the spot to the heading the way out starts on, first if need be.
        private void SetOff()
        {
            var start = _dockPlan.Out?.Start;
            if (start.HasValue && (start.Value.Off > 0f || Mathf.Abs(start.Value.Swing) > 0f))
                StartShoving();
            else
                StartSailing();
        }

        // ------------------------------------------------------------------ off the quay

        private void StartShoving()
        {
            _dock = DockStage.Shoving;
            StartPushing();
            _dockSince = _clock;
            _shipSince = -1f;
            if (!_lying)
                Lie(null);
        }

        private void Shove()
        {
            var to = _dockPlan.Out.Start;
            bool there = (InHarbour - new Vector2(to.X, to.Z)).magnitude < ShovedWithin && Mathf.Abs(RemoteCourse.Delta(Yaw, to.Heading)) < ShovedRound;
            if (there || _clock - _dockSince > ShoveSeconds)
                StartSailing();
        }

        // Her end that swings in gets no nearer the quay than it was: she is turned only as she gains room for it.
        private CreepWish ShoveOn(Vector2 at)
        {
            var to = _dockPlan.Out.Start;
            var off = new Vector2(to.X, to.Z) - at;
            float gained = (at - new Vector2(_dockPlan.From.X, _dockPlan.From.Z)).magnitude;
            Vector2 go = off.magnitude < 0.05f ? Vector2.zero : off.normalized * Mathf.Min(AssistRules.Speed, off.magnitude * 0.3f);
            return new CreepWish
            {
                SpeedX = go.x, SpeedZ = go.y,
                Heading = off.magnitude < ShovedWithin ? to.Heading : _dockPlan.From.Heading + DepartureShove.MaySwing(to.Swing, gained, _dockPlan.Ship.Stern, _dockPlan.Ship.HalfBeam),
            };
        }

        // ------------------------------------------------------------------ under sail

        private void StartSailing()
        {
            _passage = _dockPlan.Out != null ? DockingHelm.Outward(_dockPlan.Out) : new DockingHelm(_dockPlan.In, ArriveSpeed);
            _dock = DockStage.Sailing;
            _approach = false;
            _passageTime = 0f;
            _astraySince = _shipSince = -1f;
            _nextDanger = _clock + DangerEvery;
            _dockSince = _clock;
            _lying = _stuck = false;
            _station = null;
            _avoiding = null;
            _changingSince = -1f;
            _wasTacking = _postTack = false;
            _asked = null;
            _ahead.Reset();
            _turn.Reset();
            _aside.Reset();
            _asidePace = 0f;
            Sails.SetStruck(false);
        }

        // Every second.
        private void Sail()
        {
            var at = InHarbour;
            float yaw = Yaw, from = WindNow;
            var manager = VirtualCrewManager.Instance;
            _passage.SetWind(DockingWind.Under(_dockPlan.Ship, from, Wind.currentWind.magnitude, manager.ClosestWindPoints, manager.FirstOfficerDestinationWear));
            FollowTack(RemoteCourse.Delta(Heading, from));

            _asked = null;
            if (_dockOut)
            {
                float clear = _dockPlan.Out.Harbour.Clearance(at.x, at.y);
                if (!_passage.Tacking && (_passage.Remaining < AtTheEnd || clear >= DeparturePlanner.OpenWater && _passage.Remaining < NearTheEnd || clear >= DeparturePlanner.OpenWater + WellOut))
                {
                    IsOut();
                    return;
                }
            }
            else
            {
                float left = _passage.Remaining;
                if (_passage.Struck || left < PassageRules.StrikeWithin)
                    Sails.SetStruck(true);
                // Frozen she is carried all the way to the spot off her berth.
                if ((Holds ? left < CarriedWithin : PassageRules.TakesOver(left, Sails.SailsSet == 0, _speed)) || _passage.Failure != DockingFailure.None && left < PassageRules.StrikeWithin)
                {
                    TakeOver(at, yaw);
                    return;
                }
                _asked = PassageRules.SpeedWanted(left);
            }
            Sails.Keep(_asked, _speed, _acceleration, _ahead.Push);

            string trouble = Trouble(at, yaw);
            if (trouble == null)
                return;
            Finished(trouble);
            _sailTries++;
            StopSailing();
            TryAnew(trouble);
            // She has way on yet, and is brought back to where she was told to stop.
            if (_lying)
                _station = FlotillaSea.Place(Here);
        }

        // What keeps her from going on by this route; null: nothing.
        private string Trouble(Vector2 at, float yaw)
        {
            if (_passage.Failure != DockingFailure.None)
                return "the helm gave up (" + _passage.Failure + ")";
            if (_passage.OffRoute > AstrayMetres && _passage.Following && !_passage.Tacking)
            {
                if (_astraySince < 0f)
                    _astraySince = _clock;
                if (_clock - _astraySince > AstraySeconds)
                    return "she is " + _passage.OffRoute.ToString("F0") + " m off her route";
            }
            else
                _astraySince = -1f;
            if (_clock >= _nextDanger)
            {
                _nextDanger = _clock + DangerEvery;
                if (_passage.StandsIntoDanger(at.x, at.y, yaw, _speed))
                {
                    CrewDebugLog.Info("Flotilla", Key + " stands into danger at " + at.x.ToString("F0") + ", " + at.y.ToString("F0") + ", making "
                        + _speed.ToString("F1") + " m/s with " + _passage.Remaining.ToString("F0") + " m to go: " + _passage.DangerNote + ".");
                    return "she stands into danger";
                }
            }
            if (FlagshipTakesBerth())
                return "the flagship takes that berth";
            return ShipAhead(at) ? "there is a ship in the way" : null;
        }

        private void IsOut()
        {
            Finished("clear of the harbour");
            CrewDebugLog.Info("Flotilla", Key + " is out of harbour after " + (_clock - _dockSince).ToString("F0") + " s.");
            // She sails on: her order's course takes over, with the sails as they are.
            _dock = DockStage.None;
            _passage = null;
            _inHarbour = false;
            _outTries = _sailTries = _dockTries = 0;
            _course.Reset();
            _changingSince = -1f;
            ForgetDocking();
        }

        private void StopSailing()
        {
            _dock = DockStage.Planning;
            _passage = null;
            _asked = null;
            StartPushing();
            Lie(FlotillaSea.Place(Here));
        }

        // The last of it is for the help alone: straight in from the spot off her berth, or along a way looked for from here.
        private void TakeOver(Vector2 at, float yaw)
        {
            var berth = _dockPlan.Berth;
            float off = (at - new Vector2(berth.ArriveX, berth.ArriveZ)).magnitude, round = Mathf.Abs(RemoteCourse.Delta(yaw, berth.ArriveHeading));
            string told = off.ToString("F0") + " m from the spot off her berth, " + round.ToString("F0") + " degrees round, making " + _speed.ToString("F1") + " m/s";
            Finished("sailed in: " + told);
            CrewDebugLog.Info("Flotilla", Key + " is in after " + (_clock - _dockSince).ToString("F0") + " s, " + told + ".");
            StopSailing();
            if (off < SlideFrom && round < SlideWithin)
            {
                StartSliding();
                return;
            }
            _sailTries = MostSailTries;
            if (_ashore)
                LookFromHere();
            else
                Look();
        }

        // The helm's own log goes with the record of this passage.
        private void Finished(string how)
        {
            foreach (string line in _passage.Log)
                RemoteLog.Event(Key, "  helm: " + line);
            RemoteLog.Event(Key, how + "; " + _passage.Remaining.ToString("F0") + " m left, at most " + _passage.MostOff.ToString("F0") + " m off the route");
        }

        // Every physics step while she sails by the harbour route.
        private void DriveSailing(float dt)
        {
            var at = InHarbour;
            float yaw = Top.eulerAngles.y;
            _passageTime += dt;
            _passage.Step(_passageTime, at.x, at.y, yaw, _speed);
            Vector3 bow = Top.forward;
            bow.y = 0f;
            bow.Normalize();
            Body.AddForce(bow * (_ahead.Step(AssistRules.Speed, _speed, dt) - (_dockOut ? 0f : PassageRules.Brake(_passage.Remaining, _speed))), ForceMode.Acceleration);
            float push = _turn.Step(AssistRules.TurnWanted(RemoteCourse.Delta(yaw, _passage.Order)), Body.angularVelocity.y * Mathf.Rad2Deg, dt);
            Body.AddTorque(Vector3.up * push * Mathf.Deg2Rad, ForceMode.Acceleration);
            if (_passage.Tacking || !_passage.Following)
            {
                _aside.Reset();
                return;
            }
            // Back to the line at 1 knot at most, and held there against her leeway.
            var right = Quaternion.Euler(0f, _passage.LegHeading, 0f) * Vector3.right;
            _asidePace = Mathf.MoveTowards(_asidePace, AssistRules.SpeedToward(-_passage.Side), AssistRules.HarbourPace * dt);
            Push(right * _aside.Step(_asidePace, Vector3.Dot(_moving, right), dt));
        }

        // ------------------------------------------------------------------ moored while nobody looked

        private const float BollardSeconds = 20f, BerthReadSeconds = 120f;
        private const int BerthsWeighed = 24;
        private Task<List<DockingBerth>> _berthing;
        private IslandSurvey _berthSurvey;
        private bool _berthRead;
        private float _nextBerthing, _berthingSince = -1f;

        private void ForgetBerthing()
        {
            _berthing = null;
            _berthSurvey = null;
            _berthRead = false;
            _berthingSince = -1f;
        }

        // Every second, whichever way she is moved. She came in with the Captain far away: alongside with her, now that the quays are there.
        private void SetAlongside()
        {
            if (_under == null || !_under.moored || Time.unscaledTime < _nextBerthing || FlotillaSea.Shifting || !FlotillaSea.Known || Time.timeScale == 0f
                || _mode == RemoteMode.Reckoned || !GameState.playing || GameState.recovering || _damage && _damage.sunk)
                return;
            _nextBerthing = Time.unscaledTime + 1f;
            var island = IslandNaming.FindByKey(_under.placeKey);
            if (!island || !IslandSurveyCapture.Ready(island, out _))
            {
                ForgetBerthing();
                return;
            }
            if (_berthingSince < 0f)
                _berthingSince = Time.unscaledTime;
            if (_berthSurvey == null)
                _berthSurvey = DockingSurvey.ReadingOf(LookoutVisibility.GetIslandKey(island));
            if (_berthSurvey == null)
            {
                if (Time.unscaledTime - _berthingSince > BerthReadSeconds)
                    NoBerth("the harbour can't be looked over");
                // One island is looked over at a time.
                else if (!_berthRead)
                    _berthRead = DockingSurvey.ReadIsland(island, s => { _berthSurvey = s; _berthingSince = Time.unscaledTime; }, p =>
                    {
                        _berthRead = false;
                        CrewDebugLog.Info("Flotilla", Key + "'s harbour can't be looked over: " + p);
                    });
                return;
            }
            if (_berthing == null)
            {
                if (!DockingSurvey.TryReadFor(Top, island, _berthSurvey, out var input, out var ship, out _, out string why))
                {
                    NoBerth(why);
                    return;
                }
                if (input.Bollards.Count == 0)
                {
                    // They may not have been loaded yet.
                    if (Time.unscaledTime - _berthingSince > BollardSeconds)
                        NoBerth("there are no bollards to be seen");
                    return;
                }
                input.Vessels.AddRange(FlotillaService.DocksTaken(this, island.transform.position));
                input.TroughAtDocks = 0.4f;
                // Set down there now: it is the water there is now that has to float her.
                input.SeaLevel = TideForecast.SeaUntil(DockingSurvey.Tide(_berthSurvey), input.SeaLevel, DockingSurvey.SeaNow() - SimpleTidesBridge.DefaultSeaLevel(), 0);
                Goal(_berthSurvey, input, out float goalX, out float goalZ);
                _berthing = Task.Run(() =>
                {
                    var planner = new DockingPlanner(new DockingHarbour(input, ship), ship, DockingWind.Under(ship, 0f, 8f, 3, false));
                    planner.FindBerths(goalX, goalZ);
                    return planner.Berths.OrderBy(b => b.Walk).Take(BerthsWeighed).ToList();
                });
                return;
            }
            if (!_berthing.IsCompleted)
                return;
            var done = _berthing;
            _berthing = null;
            if (done.Status != TaskStatus.RanToCompletion)
                NoBerth("looking for a berth failed: " + done.Exception?.GetBaseException().Message);
            else
                SetDown(island, done.Result);
        }

        private void NoBerth(string why)
        {
            ForgetBerthing();
            _under.moored = false;
            if (Berths)
            {
                // She looks for herself, and anchors if there is none.
                _under.arrived = _under.atPort = false;
                _dockNext = _clock;
                CrewDebugLog.Info("Flotilla", Key + " can't be set alongside: " + why + ".");
                return;
            }
            _dockNext = _clock + DockAgainSeconds;
            CrewDebugLog.Info("Flotilla", Key + " can't be set alongside: " + why + ".");
            FlotillaService.Tell(Key, "there was no berth for her at " + NameOf(_under.placeKey) + ", and she lies " + (Anchored ? "at anchor" : "off it"));
        }

        private void SetDown(IslandHorizon island, List<DockingBerth> berths)
        {
            DockingBerth berth = null;
            var lines = new List<KeyValuePair<PickupableBoatMooringRope, GPButtonDockMooring>>();
            Vector3 at = Vector3.zero;
            float y = DockingSurvey.SeaNow() + _float.Ride;
            foreach (var b in berths)
            {
                var lies = new Vector3(island.transform.position.x + b.LieX, y, island.transform.position.z + b.LieZ);
                var fast = LinesFor(lies, Quaternion.Euler(0f, b.LieHeading, 0f), b.Starboard);
                if (fast.Count <= lines.Count)
                    continue;
                berth = b;
                lines = fast;
                at = lies;
                if (lines.Count > 1)
                    break;
            }
            if (berth == null)
            {
                NoBerth(berths.Count == 0 ? "no berth is free that takes her" : "there is no bollard her lines reach");
                return;
            }
            ForgetBerthing();
            SpareHull();
            StopWeighing();
            StopDropping();
            StowAnchor();
            var turned = Quaternion.Euler(0f, berth.LieHeading, 0f);
            MoveHull(at, turned);
            Body.position = at;
            Body.rotation = turned;
            foreach (var part in Top.GetComponentsInChildren<Rigidbody>())
                Start(part, Vector3.zero);
            BodyMonitor.Moved(Body);
            foreach (var line in lines)
                line.Key.MoorTo(line.Value);
            Snug(lines.Select(l => l.Key));
            _placed = false;
            _station = null;
            _drift = Vector3.zero;
            _speed = 0f;
            _under.moored = false;
            _under.arrived = _under.atPort = _under.docked = true;
            _under.endsAtHours = _under.docksAtHours = 0;
            string told = "set down alongside at " + NameOf(_under.placeKey) + ", " + berth.Walk.ToString("F0") + " m from the trader, by " + lines.Count + " lines, with the Captain " + Metres.ToString("F0") + " m off";
            RemoteLog.Event(Key, told);
            CrewDebugLog.Info("Flotilla", Key + " is " + told + ".");
        }
    }
}
