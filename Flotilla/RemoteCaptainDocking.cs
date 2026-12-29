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
    /// The captain of a ship going alongside, or leaving a quay (docs/Flotilla.md, Docking). She sails in by the flagship's own
    /// route and helm (see the other part, RemoteCaptainPassage), and the quiet help slides her in to her berth; where there is no
    /// way she can sail, she creeps along a checked way at 3 knots by the help alone. Out again the same. Only with the Captain near
    /// enough for the town to be there.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        private enum DockStage { None, Reading, Planning, Weighing, Shoving, Sailing, Creeping, Sliding, MakingFast }

        private const float DockAgainSeconds = 250f, ReadSeconds = 60f, OutAgainSeconds = 60f, WaitsForShip = 30f;
        private const int MostDockTries = 3, MostBerths = 40;
        private const long MostMilliseconds = 4000;
        /// <summary>So much open water will do to set sail in, the best first.</summary>
        private static readonly float[] OpenEnough = { 100f, 70f, 45f };
        private const float NearlyAlongside = 40f;
        private const float SlideOver = 0.5f, SlideStuckSeconds = 20f, SlideGoodEnough = 3f;
        /// <summary>The longest a line may be when she lies in her berth.</summary>
        private const float LongestLine = 20f, ThrowSeconds = 8f;
        /// <summary>A ship that has moved so far since the way was made, or come so near to it (metres), is looked out for.</summary>
        private const float ShipMoved = 3f, WayAhead = 25f, ShipRoom = 3f;

        private sealed class DockPlan
        {
            /// <summary>The way itself, sailed or crept along; null: none.</summary>
            internal List<CreepPoint> Path;
            internal DockingBerth Berth;
            /// <summary>The route under sail, in or out; neither: she creeps.</summary>
            internal DockingRoute In;
            internal DepartureRoute Out;
            internal bool Sailed => In != null || Out != null;
            internal CreepPoint From;
            internal DockingShip Ship;
            internal string Log;
            /// <summary>The harbour, for the docking chart; null: as last drawn.</summary>
            internal HarbourPicture Picture;
            /// <summary>Not a berth but a trading anchorage: she creeps to it and lets go (docs/flotilla/trading-anchorage.md).</summary>
            internal AnchorSpot? Anchor;
            internal float AnchorWind;
            /// <summary>The harbour it was found in, to watch her swing by once she lies there.</summary>
            internal DockingHarbour Harbour;
            /// <summary>Quay berths found free, none of which she could get to: she had rather not anchor over them.</summary>
            internal List<DockingBerth> Free;
            /// <summary>With no way: the tide that will give her one; null: none will.</summary>
            internal TideChance? Tide;
        }

        private DockStage _dock;
        private bool _dockOut;
        private IslandHorizon _dockAt;
        private IslandSurvey _dockSurvey;
        private bool _dockRead;
        private string _dockProblem;
        private Task<DockPlan> _dockPlanning;
        private DockPlan _dockPlan;
        private CreepHelm _creep;
        private CreepWish _wish;
        private readonly Dictionary<Transform, Vector3> _dockShips = new Dictionary<Transform, Vector3>();
        private int _dockTries, _outTries, _planFaults;
        /// <summary>A search that breaks down this often running counts as finding no way.</summary>
        private const int MostPlanFaults = 3;
        /// <summary>Not to look for a way in from sea before this (_clock).</summary>
        private float _sailNext;
        private float _dockNext, _dockSince, _slideLeast, _slideSince, _shipSince = -1f;
        /// <summary>She has weighed from her anchorage to go alongside; and cast off, without being clear of the port yet.</summary>
        private bool _leftAnchor, _inHarbour;

        /// <summary>She is on her way in or out, and nothing else is to steer her.</summary>
        internal bool Docking => _dock >= DockStage.Shoving;
        /// <summary>Moored, or moving among the quays.</summary>
        internal bool InHarbourWaters => _dock != DockStage.None || _inHarbour || Moored(_ropes);
        internal string DockingStage => _dock.ToString();
        /// <summary>The berth she is making for (as <see cref="FlotillaSea"/> gives places); null: none.</summary>
        internal MooredVessel? DockTaken(Vector3 origin)
        {
            if (_dockOut || _dockPlan?.Berth == null || !_dockAt || _dock < DockStage.Weighing)
                return null;
            return BerthAt(_dockPlan.Berth, _dockAt.transform.position - origin);
        }

        private string DockDoing =>
            _dock == DockStage.None || _approach && !Docking ? null
            : UnderSail ? _dockOut ? "standing out of harbour" : "sailing in to her berth"
            : _dockOut ? _dock == DockStage.Shoving ? _dockPlan?.Out != null && _dockPlan.Out.Start.Off == 0f ? "turning to make sail" : "shoving off from the quay" : Docking ? "creeping out from the quay" : "making ready to cast off"
            : _dock == DockStage.MakingFast ? "making fast" : Docking ? "going alongside" : _dock == DockStage.Weighing ? "weighing anchor" : "looking for a berth";

        private void ForgetDocking(float again = 0f)
        {
            bool sailed = UnderSail;
            EndChart();
            _dock = DockStage.None;
            _passage = null;
            _approach = false;
            if (_ashore)
                TakeBackLines();
            ForgetLines();
            if (sailed)
                Lie(null); // Whatever she does next sets her sails for itself.
            _dockPlanning = null;
            _sailCheck = null;
            _dockPlan = null;
            _creep = null;
            _shipSince = -1f;
            _dockNext = _clock + again;
            _sailNext = 0f;
            if (_leftAnchor && _under != null && !Berths && _under.arrived && !_under.docked && !Anchored && !Moored(_ropes))
                BackToAnchor();
            _leftAnchor = false;
        }

        /// <summary>A port near enough to see her quays, where she is made fast: she can find her own way out.</summary>
        internal static IslandHorizon PortAbout(Transform ship)
        {
            var tracker = IslandDistanceTracker.instance;
            return tracker == null || tracker.islands == null ? null
                : tracker.islands.Where(i => i && i.islandIndex > 0 && IslandNaming.IsPort(i) && IslandSurveyCapture.Ready(i, out _))
                    .OrderBy(i => IslandNaming.TryGetPort(i, out var port) ? (port.transform.position - ship.position).sqrMagnitude : float.MaxValue).FirstOrDefault();
        }

        // ------------------------------------------------------------------ no harm in harbour

        // Going in and out is new: until it has proven itself, a mistake in it is not to cost the Captain a ship.
        // For a while after too, as she may have been left somewhere awkward.
        private const float SparedSeconds = 300f;
        private float _sparedUntil = -1f, _hull = -1f, _nextHit;

        /// <summary>Nothing she strikes does her any damage: she is docking, departing, or was a short while ago.</summary>
        internal bool Spared => _dock != DockStage.None || _inHarbour || Time.time < _sparedUntil;

        private void SpareHull() => _sparedUntil = Time.time + SparedSeconds;

        // Every frame. Blows are stopped before they land (SpareShipsInHarbour); this undoes damage that comes another way.
        private void KeepHull()
        {
            if (_dock != DockStage.None || _inHarbour)
                SpareHull();
            if (!_damage || GameState.currentlyLoading || !Spared)
            {
                _hull = -1f;
                return;
            }
            _hull = _damage.hullDamage = _hull < 0f ? _damage.hullDamage : Mathf.Min(_hull, _damage.hullDamage);
        }

        /// <summary>A blow that did her no damage: for the log, as it may be a mistake in her way.</summary>
        internal void Struck(Collider what, float speed)
        {
            if (Time.time < _nextHit)
                return;
            _nextHit = Time.time + 5f;
            string told = Key + " struck " + (what ? what.name + " of " + what.transform.root.name : "something") + " at " + speed.ToString("F1") + " m/s (" + Doing + ", " + _dock + "); no damage done.";
            CrewDebugLog.Info("Flotilla", told);
        }

        // ------------------------------------------------------------------ every second

        // True while it keeps her: nothing else is to steer her, or work her anchor.
        private bool Dock()
        {
            bool moored = Moored(_ropes);
            if (_dock == DockStage.None && !MayStart(moored))
            {
                if (!_inHarbour || moored || _anchorHere || !FlotillaOrderRules.UnderWay(_under))
                    return false;
                // Frozen, and nobody to see her: she is reckoned out.
                if (TooFarToBegin)
                {
                    _inHarbour = false;
                    return false;
                }
                // Cast off, and not out yet: she sets no sail among the quays, but waits to try again.
                if (PortAbout(Top))
                {
                    if (!_lying)
                        Lie(null);
                    return true;
                }
                _inHarbour = false;
                return false;
            }
            if (!_dockAt || !IslandSurveyCapture.Ready(_dockAt, out _) || Holds && Metres > DocksLoaded)
            {
                bool had = Docking;
                ForgetDocking(30f);
                return had;
            }
            WorkLines();
            _chart?.Follow();
            switch (_dock)
            {
                case DockStage.Reading: ReadHarbour(); break;
                case DockStage.Planning: WaitForWay(); break;
                case DockStage.Weighing:
                    if (!Weigh())
                        Look(); // She has swung: the way starts from where she is now.
                    break;
                case DockStage.Creeping: Creep(); break;
                case DockStage.Sliding: Slide(); break;
                case DockStage.MakingFast: MakeFast(); break;
                case DockStage.Shoving: Shove(); break;
                case DockStage.Sailing: Sail(); break;
            }
            // While they look for a berth she lies where she is, or sails on toward the port.
            return _dock != DockStage.None && !(_approach && !Docking);
        }

        // A game loaded, or the Captain leaving her, when she was nearly alongside: she has no route, and may have a line ashore.
        // She goes on in from there, rather than set sail among the quays.
        private bool CaughtGoingIn()
        {
            if (_inHarbour || _route != null || _anchorHere || !FlotillaOrderRules.IsVoyage(_under) && !Berths || _under.arrived || _under.docked || _under.moored || !FlotillaPorts.IsPort(_under.placeKey))
                return false;
            var port = PortAbout(Top);
            return port && port == IslandNaming.FindByKey(_under.placeKey) && MooringLocator.KnownDocks().Any(d => d && d.gameObject.activeInHierarchy
                && !d.GetComponentInParent<BoatMooringRopes>() && Vector3.Distance(d.transform.position, Top.position) < NearlyAlongside);
        }

        private bool MayStart(bool moored)
        {
            if (_clock < _dockNext || _damage && _damage.sunk || TooFarToBegin)
                return false;
            if (CaughtGoingIn())
            {
                if (moored)
                    TakeBackLines();
                moored = false;
                if (!Berths)
                    _under.arrived = true;
                else if (!_lying)
                    Lie(null);
            }
            if (Berths)
            {
                if (!MayBerth(out bool comes))
                    return false;
                _dockAt = IslandNaming.FindByKey(_under.placeKey);
                _dockOut = false;
                _approach = comes;
            }
            else if (moored || _inHarbour)
            {
                if (!FlotillaOrderRules.UnderWay(_under) || moored && _under.kind == FlotillaOrderKind.Follow && FlotillaService.WaitsToLeave(this))
                    return false;
                _dockAt = PortAbout(Top);
                _dockOut = true;
            }
            else
            {
                // The tide will take her in, but not yet.
                if (HoursNow < _under.docksAtHours)
                    return false;
                if (!FlotillaOrderRules.IsVoyage(_under) || _under.docked || _under.moored || !_under.arrived && (_route == null || _stuck) || !FlotillaPorts.IsPort(_under.placeKey))
                    return false;
                // From her anchorage or off it, with her sails in; or straight from sea.
                bool comes = !_under.arrived && !_lying;
                if (comes ? !MaySailIn() : Sails.SailsSet > 0 || _drift.magnitude > 0.8f)
                    return false;
                _dockAt = IslandNaming.FindByKey(_under.placeKey);
                _dockOut = false;
                _approach = comes;
            }
            if (!_dockAt || !IslandSurveyCapture.Ready(_dockAt, out _))
                return false;
            _dock = DockStage.Reading;
            _dockSurvey = DockingSurvey.ReadingOf(LookoutVisibility.GetIslandKey(_dockAt));
            _dockRead = false;
            _dockSince = _clock;
            if (_dockOut && !_lying)
                Lie(null);
            return true;
        }

        private void ReadHarbour()
        {
            if (_dockSurvey != null)
            {
                Look();
                return;
            }
            if (_dockProblem != null)
            {
                CrewDebugLog.Info("Flotilla", Key + " can't look the harbour over: " + _dockProblem);
                _dockProblem = null;
                ForgetDocking(DockAgainSeconds);
                return;
            }
            // One island is looked over at a time, and the flagship may be at it.
            if (_clock - _dockSince > ReadSeconds)
            {
                CrewDebugLog.Info("Flotilla", Key + " can't get the harbour looked over.");
                ForgetDocking(DockAgainSeconds);
                return;
            }
            if (!_dockRead)
                _dockRead = DockingSurvey.ReadIsland(_dockAt, s => _dockSurvey = s, p => _dockProblem = p);
        }

        // Finds her way from where she is, on another thread.
        private void Look()
        {
            // Her own lines would make the bollards of her berth look taken.
            if (_ashore)
                TakeBackLines();
            ForgetLines();
            SetHull();
            if (!DockingSurvey.TryReadFor(Top, _dockAt, _dockSurvey, out var input, out var ship, out var at, out string why))
            {
                CrewDebugLog.Info("Flotilla", Key + " can't dock: " + why + ".");
                ForgetDocking(DockAgainSeconds);
                return;
            }
            Vector3 origin = _dockAt.transform.position;
            input.Vessels.AddRange(FlotillaService.DocksTaken(this, origin));
            var look = new DockQuestion { Input = input, Ship = ship, Leaving = _dockOut, OnlySail = _approach, Again = _dockPlan?.Berth };
            _dockShips.Clear();
            foreach (var c in FlotillaSea.Ships)
                if (c != null && c.Root && c.Root != Top)
                    _dockShips[c.Root] = c.Root.position - origin;
            Goal(_dockSurvey, input, out look.GoalX, out look.GoalZ);
            look.From = new CreepPoint { X = at.x, Z = at.y, Heading = Yaw };
            input.TroughAtDocks = 0.4f;
            AskForSail(look);
            look.Anchorage = AskForAnchorage(input, origin);
            AskForTide(look, _dockSurvey);
            if (!_dockOut)
                _under.docksAtHours = 0;
            _sailCheck = null;
            _dock = DockStage.Planning;
            _dockPlanning = Task.Run(() => WayOnTide(look));
        }

        // The trader, or the middle of the quays.
        private static void Goal(IslandSurvey survey, HarbourInput input, out float x, out float z)
        {
            if (survey.TryPoi("port_trader", out x, out z) || input.Bollards.Count == 0)
                return;
            x = input.Bollards.Average(b => b[0]);
            z = input.Bollards.Average(b => b[1]);
        }

        private static DockPlan FindWay(DockingHarbour harbour, DockQuestion look)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var creep = new CreepPlanner(harbour);
            var ship = look.Ship;
            var from = look.From;
            if (look.Leaving)
            {
                foreach (float open in OpenEnough)
                {
                    var way = creep.FindOut(from, open);
                    if (way != null)
                        return new DockPlan { Path = way, Ship = ship, Log = "out by " + way.Count + " corners, " + CreepPlanner.Length(way).ToString("F0") + " m, to where " + open.ToString("F0") + " m are clear, worked out in " + clock.ElapsedMilliseconds + " ms." };
                }
                return new DockPlan { Log = "no way out from " + from.X.ToString("F0") + ", " + from.Z.ToString("F0") + " (" + harbour.HullClearance(from.X, from.Z, from.Heading * Mathf.Deg2Rad).ToString("F1") + " m clear)." };
            }
            var planner = new DockingPlanner(harbour, ship, DockingWind.Under(ship, 0f, 8f, 3, false));
            planner.FindBerths(look.GoalX, look.GoalZ);
            var tried = new HashSet<string>();
            // The one she is off already comes first.
            bool Same(DockingBerth b) => SameBerth(b, look.Again);
            foreach (var berth in planner.Berths.OrderBy(b => Same(b) ? 0 : 1).ThenBy(b => b.Walk).ThenBy(b => Math.Abs(RemoteCourse.Delta(from.Heading, b.LieHeading))))
            {
                if (tried.Count >= MostBerths || clock.ElapsedMilliseconds > MostMilliseconds)
                    break;
                if (!tried.Add(berth.LieX.ToString("F0") + "," + berth.LieZ.ToString("F0") + "," + berth.LieHeading.ToString("F0")))
                    continue;
                var way = creep.FindIn(from, berth);
                if (way != null)
                    return new DockPlan
                    {
                        Path = way, Berth = berth, Ship = ship, Log = "alongside " + berth.Walk.ToString("F0") + " m from the trader, by " + way.Count + " corners, " + CreepPlanner.Length(way).ToString("F0")
                            + " m, worked out in " + clock.ElapsedMilliseconds + " ms; " + planner.BerthNote,
                    };
            }
            return new DockPlan
            {
                Free = planner.Berths.ToList(),
                Log = "no berth she can get to, of " + tried.Count + " tried (no room to slide in " + creep.NoRoom + ", no way there " + creep.NoWay + "; she is " + (harbour.HalfBeam * 2f).ToString("F1") + " m wide, " + (ship.Bow + ship.Stern).ToString("F1") + " long); " + planner.BerthNote + "; " + clock.ElapsedMilliseconds + " ms.",
            };
        }

        // ------------------------------------------------------------------ a trading anchorage (docs/flotilla/trading-anchorage.md)

        private const long MostAnchorageMilliseconds = 6000;

        // No berth she can get to: where she can anchor and still trade, the nearest she can creep to of the best few.
        private static DockPlan FindAnchorage(DockingHarbour harbour, DockQuestion look, List<DockingBerth> free)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var q = look.Anchorage;
            if (free != null)
                q.FreeBerths.AddRange(free);
            var spots = TradingAnchorage.Find(harbour, look.Ship, q);
            if (spots.Count == 0)
                return new DockPlan { Log = "no anchorage she could trade from either (" + q.Landings.Count + " landings), " + clock.ElapsedMilliseconds + " ms" };
            var creep = new CreepPlanner(harbour);
            int tried = 0;
            foreach (var spot in spots)
            {
                if (clock.ElapsedMilliseconds > MostAnchorageMilliseconds)
                    break;
                tried++;
                var drop = spot.Drop(look.Ship, q.WindFrom);
                var way = creep.FindTo(look.From, drop);
                if (way == null)
                    continue;
                return new DockPlan
                {
                    Path = way, Ship = look.Ship, Anchor = spot, AnchorWind = q.WindFrom, Harbour = harbour,
                    // For the others to keep clear of where she lets go.
                    Berth = new DockingBerth { LieX = drop.X, LieZ = drop.Z, LieHeading = drop.Heading, ArriveX = drop.X, ArriveZ = drop.Z, ArriveHeading = drop.Heading },
                    Log = "to anchor in " + spot.Depth.ToString("F1") + " m " + spot.ToTrader.ToString("F0") + " m from the trader, clear as the wind goes "
                        + spot.Swing.ToString("F0") + " degrees round either way" + (spot.Blocks > 0 ? ", over " + spot.Blocks + " free berth(s)" : "") + ", by " + way.Count
                        + " corners, " + CreepPlanner.Length(way).ToString("F0") + " m, worked out in " + clock.ElapsedMilliseconds + " ms",
                };
            }
            return new DockPlan { Log = "no way to any of " + tried + " anchorages she could trade from (" + spots.Count + " found), " + clock.ElapsedMilliseconds + " ms" };
        }

        // On the main thread: what the search needs from the game. Null: she isn't to look (no trader, no NavMesh over the town).
        private AnchorageQuestion AskForAnchorage(HarbourInput input, Vector3 origin)
        {
            if (!Berths || _dockOut || _approach || !FlotillaSea.FlagshipMoored || !IslandNaming.TryGetPort(_dockAt, out var port) || !port)
                return null;
            var dude = port.GetDude();
            if (!dude || !ShoreNavMesh.IsReady)
                return null;
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            if (!rope)
                return null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Vector3 trader = dude.transform.position;
            var q = new AnchorageQuestion
            {
                TraderX = trader.x - origin.x, TraderZ = trader.z - origin.z, WindFrom = WindNow, RopeLength = rope.maxLength,
                BowHeight = Mathf.Clamp(rope.transform.position.y - DockingSurvey.SeaNow(), 0.5f, 10f),
            };
            // Landings are looked for only near water an anchor could lie in: the town behind is no use to her.
            var survey = input.Survey;
            float shore = input.SeaLevel + input.GroundLowered;
            bool Wet(float x, float z) => survey.Sample(x, z) < shore && survey.TownAt(x, z) == 0;
            float reach = TradingAnchorage.LandReach, step = 6f;
            bool NearWater(Vector3 world)
            {
                float x = world.x - origin.x, z = world.z - origin.z;
                for (float dz = -reach; dz <= reach; dz += step)
                    for (float dx = -reach; dx <= reach; dx += step)
                        if (dx * dx + dz * dz <= reach * reach && Wet(x + dx, z + dz))
                            return true;
                return false;
            }
            foreach (var l in ShoreNavMesh.LandingsNear(trader, TradingAnchorage.TradeReach + reach, trader, NearWater))
                q.Landings.Add(new[] { l.x - origin.x, l.z - origin.z });
            CrewDebugLog.Debug("Flotilla", Key + ": " + q.Landings.Count + " landings near " + port.GetPortName() + "'s trader, found in " + clock.ElapsedMilliseconds + " ms.");
            return q;
        }

        private void WaitForWay()
        {
            if (!_dockPlanning.IsCompleted)
                return;
            var done = _dockPlanning;
            _dockPlanning = null;
            if (done.Status != TaskStatus.RanToCompletion)
                CrewDebugLog.Warn("Flotilla", Key + "'s way alongside can't be worked out: " + done.Exception?.GetBaseException());
            _dockPlan = done.Status == TaskStatus.RanToCompletion ? done.Result : null;
            if (_dockPlan != null)
                _planFaults = 0;
            else if (++_planFaults < MostPlanFaults)
            {
                // It says nothing about the harbour: she looks again, for a way without sails, which needs fewer of her figures.
                _sailTries = MostSailTries;
                ForgetDocking(_dockOut ? OutAgainSeconds : DockAgainSeconds);
                return;
            }
            else
                _planFaults = 0;
            CrewDebugLog.Info("Flotilla", Key + ": " + (_dockPlan?.Log ?? "no way"));
            if (_dockPlan?.Path == null && _approach)
            {
                // On to her anchorage, and from there by the help alone if need be.
                // Only the next look from sea waits: once she lies there she looks at once, for an anchorage too.
                ForgetDocking();
                _sailNext = _clock + SailAgainSeconds;
                return;
            }
            var tide = _dockPlan?.Tide;
            if (_dockPlan?.Path == null && !_dockOut && Berths)
            {
                NoBerthHere(tide);
                return;
            }
            if (_dockPlan?.Path == null)
            {
                if (_dockOut && tide.HasValue)
                {
                    WaitToLeave(tide.Value);
                    return;
                }
                if (_dockOut && ++_outTries >= MostDockTries)
                    FlotillaService.GiveUp(Key, "there is no way out from her berth");
                // Adrift in the harbour, or still at her anchor.
                if (!_dockOut && _under.arrived && !Anchored && _berth.Anchors)
                    BackToAnchor();
                ForgetDocking(_dockOut ? OutAgainSeconds : DockAgainSeconds);
                if (!_dockOut && tide.HasValue)
                {
                    WaitForTide(tide);
                    FlotillaService.Tell(Key, "the tide is too low for her to berth at " + NameOf(_under.placeKey) + ", and she " + DocksWhen);
                }
                return;
            }
            if (BerthIsTaken() && ++_dockTries <= MostDockTries)
            {
                CrewDebugLog.Info("Flotilla", Key + "'s berth has been taken meanwhile: she looks for another.");
                _dockPlan = null;
                Look();
                return;
            }
            // At a trading anchorage meanwhile, she still goes alongside when the tide serves.
            if (_dockPlan.Anchor.HasValue)
                WaitForTide(tide);
            DrawWay();
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            if (rope && rope.currentLength > AnchorAweigh)
            {
                _dock = DockStage.Weighing;
                _leftAnchor = !_dockOut;
                return;
            }
            if (_dockOut)
                LetGoLines();
            RemoteLog.Begin(Key, _dockPlan.Log, _dockPlan.Path);
            if (_dockPlan.Sailed)
            {
                SetOff();
                return;
            }
            _creep = new CreepHelm(_dockPlan.Path);
            StartPushing();
            _dock = DockStage.Creeping;
            _dockSince = _clock;
            _shipSince = -1f;
            StartSailChecks();
            if (!_lying)
                Lie(null);
        }

        private void LetGoLines()
        {
            foreach (var r in _ropes.ropes)
                if (r)
                    MooringLineTender.Release(r);
            _ropes.UnmoorAllRopes();
            _inHarbour = true;
            CrewDebugLog.Info("Flotilla", Key + " casts off.");
        }

        private void BackToAnchor()
        {
            _under.arrived = _under.atPort = false;
            _route = null;
        }

        // ------------------------------------------------------------------ on the way

        private Vector2 InHarbour => new Vector2(Here.x - _dockAt.transform.position.x, Here.z - _dockAt.transform.position.z);

        private void Creep()
        {
            var at = InHarbour;
            if (ShipAhead(at))
            {
                _wish = new CreepWish { Heading = Heading };
                if (_shipSince < 0f)
                    _shipSince = _clock;
                if (_clock - _shipSince > WaitsForShip)
                    TryAnew("there is a ship in the way");
                return;
            }
            _shipSince = -1f;
            if (FlagshipTakesBerth())
            {
                TryAnew("the flagship takes that berth");
                return;
            }
            if (_wish.Lost)
            {
                TryAnew("she is off her way");
                return;
            }
            if (_dockOut && !_wish.Arrived && SailFromHere(at))
                return;
            if (!_wish.Arrived)
                return;
            if (_dockOut)
            {
                CrewDebugLog.Info("Flotilla", Key + " is clear of the quay after " + (_clock - _dockSince).ToString("F0") + " s.");
                RemoteLog.Event(Key, "clear of the quay");
                _outTries = _sailTries = 0;
                _inHarbour = false;
                ForgetDocking();
                _station = null;
                return;
            }
            if (_dockPlan.Anchor.HasValue)
            {
                LetGoHere();
                return;
            }
            CrewDebugLog.Debug("Flotilla", Key + " is off her berth after " + (_clock - _dockSince).ToString("F0") + " s.");
            StartSliding();
        }

        // At her trading anchorage, bow over the spot: the anchor goes down here (LettingGo), and she lies where she is meanwhile.
        private void LetGoHere()
        {
            var spot = _dockPlan.Anchor.Value;
            Vector3 origin = _dockAt.transform.position;
            Vector2 anchor = FlotillaSea.Place(origin + new Vector3(spot.X, 0f, spot.Z));
            _berth = new Berth { At = new SeaPoint(anchor.x, anchor.y), Depth = spot.Depth, Anchors = true };
            _trading = new TradingAnchorageWatch { Spot = spot, Harbour = _dockPlan.Harbour, Island = _dockAt, Wind = _dockPlan.AnchorWind };
            CrewDebugLog.Info("Flotilla", Key + " is over her anchorage after " + (_clock - _dockSince).ToString("F0") + " s, and lets go.");
            RemoteLog.Event(Key, "over her anchorage");
            ForgetDocking();
            Lie(FlotillaSea.Place(Here));
            _anchorHere = true;
        }

        private void StartSliding()
        {
            _dock = DockStage.Sliding;
            _slideLeast = float.MaxValue;
            _slideSince = _clock;
        }

        private void TryAnew(string why)
        {
            _wish = new CreepWish { Heading = Heading };
            RemoteLog.Event(Key, "stops: " + why);
            CrewDebugLog.Info("Flotilla", Key + " stops on her way: " + why + ".");
            _station = null;
            if (++_dockTries <= MostDockTries)
            {
                Look();
                return;
            }
            _dockTries = _sailTries = 0;
            if (!_dockOut && Berths)
            {
                NoBerthHere();
                return;
            }
            if (!_dockOut)
                BackToAnchor();
            ForgetDocking(DockAgainSeconds);
        }

        // Others are only looked out for when they aren't where they were as the way was made: that went clear of them.
        private bool ShipAhead(Vector2 at)
        {
            Vector3 origin = _dockAt.transform.position;
            float length = FlotillaSea.Find(Top)?.Ship.HalfLength ?? 12f, look = Mathf.Max(WayAhead, LookAhead * _speed);
            int leg = UnderSail ? _passage.Index + 1 : _creep.Leg;
            foreach (var c in FlotillaSea.Ships)
            {
                if (c == null || !c.Root || c.Root == Top)
                    continue;
                Vector3 place = c.Root.position - origin;
                if (_dockShips.TryGetValue(c.Root, out var was) && new Vector2(place.x - was.x, place.z - was.z).magnitude < ShipMoved)
                    continue;
                if (new Vector2(place.x - at.x, place.z - at.y).magnitude > look + length + c.Ship.HalfLength)
                    continue;
                // End to end at the worst: a new way goes by how she lies now.
                for (float d = 0f; d <= look; d += 5f)
                {
                    var p = CreepPlanner.Along(_dockPlan.Path, leg, at.x, at.y, d);
                    if (new Vector2(place.x - p.X, place.z - p.Z).magnitude < length + c.Ship.HalfLength + ShipRoom)
                        return true;
                }
            }
            return false;
        }

        private void Slide()
        {
            var berth = _dockPlan.Berth;
            float off = (InHarbour - new Vector2(berth.LieX, berth.LieZ)).magnitude;
            if (off < _slideLeast - 0.1f)
            {
                _slideLeast = off;
                _slideSince = _clock;
            }
            if (off > SlideOver && _clock - _slideSince < SlideStuckSeconds)
                return;
            if (off > SlideGoodEnough)
            {
                TryAnew("she can't get in to her berth, " + off.ToString("F1") + " m off");
                return;
            }
            ThrowLines();
        }

        // ------------------------------------------------------------------ the lines

        // Which of her lines go to which bollards, lying so.
        private List<KeyValuePair<PickupableBoatMooringRope, GPButtonDockMooring>> LinesFor(Vector3 at, Quaternion lies, bool starboard)
        {
            float side = starboard ? 1f : -1f, length = FlotillaSea.Find(Top)?.Ship.HalfLength ?? 12f;
            var turn = lies * Quaternion.Inverse(Top.rotation);
            Vector3 Cleat(PickupableBoatMooringRope r) => at + turn * (MooringLocator.GetRopeAnchorWorld(r) - Top.position);
            float Along(Vector3 p) => Vector3.Dot(p - at, lies * Vector3.forward);
            float Abeam(Vector3 p) => Vector3.Dot(p - at, lies * Vector3.right) * side;
            var free = _ropes.ropes.Where(r => r && !r.IsMoored()).ToList();
            var ropes = free.Where(r => Abeam(Cleat(r)) > -0.5f).ToList();
            if (ropes.Count < 2)
                ropes = free;
            var docks = MooringLocator.KnownDocks().Where(d => d && d.gameObject.activeInHierarchy && !d.GetComponentInParent<BoatMooringRopes>()
                && !(d.spring && d.spring.connectedBody) && Abeam(d.transform.position) > 0f && Abeam(d.transform.position) < LongestLine
                && Mathf.Abs(Along(d.transform.position)) < length + 12f).ToList();
            var plan = MooringHeaveRules.PlanUncrossedLines(ropes.Select(r => Along(Cleat(r))).ToList(), docks.Select(d => Along(d.transform.position)).ToList(),
                (i, j) => Vector3.Distance(Cleat(ropes[i]), docks[j].transform.position));
            var lines = new List<KeyValuePair<PickupableBoatMooringRope, GPButtonDockMooring>>();
            for (int i = 0; i < plan.Length; i++)
                if (plan[i] >= 0 && Vector3.Distance(Cleat(ropes[i]), docks[plan[i]].transform.position) <= LongestLine)
                    lines.Add(new KeyValuePair<PickupableBoatMooringRope, GPButtonDockMooring>(ropes[i], docks[plan[i]]));
            return lines;
        }

        private static void Snug(IEnumerable<PickupableBoatMooringRope> fast)
        {
            foreach (var r in fast)
            {
                HeaveInSurvey.SetLength(r, MooringHeaveRules.SnugLength(HeaveInSurvey.Length(r), HeaveInSurvey.Run(r), MooringHeaveRules.MinLength(HeaveInSurvey.Height(r))));
                MooringLineTender.Tend(r);
            }
        }

        private void MakeFast()
        {
            if (Holds)
            {
                MoorFrozen();
                return;
            }
            if (_flying.Count > 0 && _clock - _dockSince < ThrowSeconds)
                return;
            var fast = _ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            if (fast.Count == 0)
            {
                // Again from where she is, rather than off and in once more.
                if (++_dockTries <= MostDockTries)
                {
                    CrewDebugLog.Info("Flotilla", Key + "'s lines didn't hold: again.");
                    ThrowLines();
                }
                else
                    TryAnew("her lines didn't hold");
                return;
            }
            IsFast(fast);
        }

        private void IsFast(List<PickupableBoatMooringRope> fast)
        {
            ForgetLines();
            Snug(fast);
            RemoteLog.Event(Key, "made fast by " + fast.Count + " lines");
            _dockTries = _sailTries = 0;
            _under.arrived = _under.atPort = _under.docked = true;
            _inHarbour = false;
            _under.endsAtHours = _under.docksAtHours = 0;
            string place = NameOf(_under.placeKey);
            ForgetDocking();
            ForgetVoyage();
            FlotillaService.Tell(Key, "she is moored at " + place);
        }

        // ------------------------------------------------------------------ the help

        // Every physics step while she is moved by it alone.
        private void DriveDocking(float dt)
        {
            if (FlotillaSea.Shifting || !_dockAt || _dockPlan == null)
                return;
            if (UnderSail)
            {
                DriveSailing(dt);
                return;
            }
            NextWish(InHarbour);
            _pace = Vector2.MoveTowards(_pace, new Vector2(_wish.SpeedX, _wish.SpeedZ), AssistRules.HarbourPace * dt);
            Push(new Vector3(_harbourEast.Step(_pace.x, _moving.x, dt), 0f, _harbourNorth.Step(_pace.y, _moving.z, dt)));
            float push = _turn.Step(AssistRules.TurnWanted(RemoteCourse.Delta(Top.eulerAngles.y, _wish.Heading)), Body.angularVelocity.y * Mathf.Rad2Deg, dt);
            Body.AddTorque(Vector3.up * push * Mathf.Deg2Rad, ForceMode.Acceleration);
        }

        // Which way the help alone is to take her now, live or frozen.
        private CreepWish NextWish(Vector2 at)
        {
            if (_dock == DockStage.Shoving)
                _wish = ShoveOn(at);
            else if (_dock == DockStage.Creeping)
            {
                if (_shipSince < 0f && !_wish.Arrived)
                    _wish = _creep.Step(at.x, at.y, Yaw);
            }
            else
            {
                var berth = _dockPlan.Berth;
                var off = new Vector2(berth.LieX - at.x, berth.LieZ - at.y);
                Vector2 go = off.magnitude < 0.05f ? Vector2.zero : off.normalized * Mathf.Clamp(off.magnitude * 0.12f, 0f, AssistRules.Speed);
                _wish = new CreepWish { SpeedX = go.x, SpeedZ = go.y, Heading = berth.LieHeading };
            }
            return _wish;
        }
    }
}
