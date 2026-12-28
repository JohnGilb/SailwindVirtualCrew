using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship following the flagship into port and out again (docs/Flotilla.md, Follow me). When the flagship is
    /// sailed in to a berth, or is made fast, she goes alongside too, in another one: under sail, else by the help alone, and with no
    /// berth to be had she anchors where she is. When the flagship leaves she casts off and follows. Her order stays the same one
    /// throughout (<see cref="FlotillaOrderSaveData.berths"/>); the docking itself is in the other parts.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>With the flagship not in yet, a berth may still turn up: she looks again after so long.</summary>
        private const float FlagshipStillMoving = 30f;
        /// <summary>At anchor with a bollard this near, she is among the quays, and is brought out like a ship that was made fast.</summary>
        private const float AmongQuays = 120f;
        /// <summary>Hulls are measured roughly: berths clash when they overlap by more than a metre.</summary>
        private const float BerthRoom = -1f;

        /// <summary>Her anchor is to go down here, whatever the place.</summary>
        private bool _anchorHere;
        /// <summary>The Captain told her to come alongside: she looks for a berth from where she lies, at anchor or not.</summary>
        private bool _comeAlongside;
        private float _nextFlagshipLook;

        /// <summary>Lying at a trading anchorage (docs/flotilla/trading-anchorage.md): she watches that the wind doesn't swing her onto anything.</summary>
        private sealed class TradingAnchorageWatch
        {
            internal AnchorSpot Spot;
            internal DockingHarbour Harbour;
            internal IslandHorizon Island;
            /// <summary>The wind it was chosen for.</summary>
            internal float Wind;
            internal float NextLook;
            internal int Foul;
        }

        private TradingAnchorageWatch _trading;
        private const float AnchorageWatchSeconds = 60f, WindLeeway = 5f;
        /// <summary>Found foul this many times running, she shifts: a gust that backs the wind for a minute is no reason to.</summary>
        private const int FoulTimes = 2;

        private bool Berths => FlotillaOrderRules.BerthsWithFlagship(_under);

        private readonly NearingWatch _nearing = new NearingWatch();

        // Bound for her place by the berthed flagship, and kept from it by shoals: where she is will do, and from there she looks
        // for a berth or anchors (off Gold Rock she sailed round them for good, 2026-12-28).
        private bool GetsNoNearer(SeaShip me)
        {
            if (!Berths || !FlotillaSea.FlagshipMoored || _follow.State != FollowState.Stopped)
            {
                _nearing.Forget();
                return false;
            }
            bool was = _nearing.Over;
            if (!was && SeaRules.Far(FlotillaSea.Flagship.Ship.X - me.X, FlotillaSea.Flagship.Ship.Z - me.Z) < BerthRules.ThereAtMost)
                _nearing.Update(SeaRules.Far(_follow.StationX - me.X, _follow.StationZ - me.Z), _clock);
            if (_nearing.Over && !was)
                CrewDebugLog.Info("Flotilla", Key + " gets no nearer the flagship, and lies to where she is.");
            return _nearing.Over;
        }

        /// <summary>She has cast off to follow the flagship out, or is about to, and isn't clear of the port yet.</summary>
        internal bool LeavingPort => _mode != RemoteMode.None && _under != null && _under.kind == FlotillaOrderKind.Follow && !_under.berths && (_inHarbour || Moored(_ropes));

        // Once a second, whichever way she is moved, and at once with a new order.
        private void MindFlagship(bool now)
        {
            if (_under == null || _under.kind != FlotillaOrderKind.Follow || !ReferenceEquals(_under, Order) || !now && Time.unscaledTime < _nextFlagshipLook)
                return;
            _nextFlagshipLook = Time.unscaledTime + 1f;
            WatchAnchorage();
            MindTide();
            var flagship = FlotillaService.FlagshipBerth;
            if (_under.berths && flagship.Left)
                FollowOut();
            else if (!_under.berths && flagship.Joins && State.lostAtHours <= 0)
                FollowIn();
            // Nobody sees it: in the morning she is set down alongside. One already on her way in goes on with that (MoveOnRails).
            if (Berths && _dock == DockStage.None && !_under.arrived && GameState.sleeping && FlotillaSea.FlagshipMoored && !_anchorHere && _under.placeKey != null && FlotillaPorts.HasDocks(_under.placeKey))
            {
                _under.arrived = _under.atPort = _under.moored = true;
                _station = null;
                CrewDebugLog.Info("Flotilla", Key + " counts as moored with the flagship, as the Captain sleeps.");
            }
        }

        private void FollowIn()
        {
            _under.berths = true;
            _nearing.Forget();
            _under.docksAtHours = 0;
            _under.placeKey = FlotillaService.FlagshipPort;
            _dockTries = _outTries = _sailTries = 0;
            _dockNext = _clock;
            // Made fast here already.
            bool fast = Moored(_ropes);
            if (fast)
                _under.arrived = _under.docked = _under.atPort = true;
            string told = "the flagship berths at " + (_under.placeKey == null ? "no port" : NameOf(_under.placeKey)) + (fast ? ", where she is made fast already" : ", and she is to as well");
            RemoteLog.Event(Key, told);
            CrewDebugLog.Info("Flotilla", Key + ": " + told + ".");
        }

        private void FollowOut()
        {
            bool lay = _under.arrived;
            // Broken off on her way in, or at anchor among the quays, she has to find her way out of them.
            if (Docking || _ashore || Anchored && !Moored(_ropes) && QuaysWithin(AmongQuays))
                _inHarbour = true;
            _under.berths = _under.arrived = _under.docked = _under.atPort = _under.moored = false;
            _under.placeKey = null;
            _under.docksAtHours = 0;
            _anchorHere = false;
            _comeAlongside = false;
            _trading = null;
            StopDropping();
            ForgetBerthing();
            ForgetDocking();
            _dockTries = _outTries = _sailTries = 0;
            _follow.Reset();
            _nearing.Forget();
            _stuck = false;
            Lie(null); // Until she is clear, or her course is set.
            RemoteLog.Event(Key, "the flagship has left");
            if (lay)
                FlotillaService.Tell(Key, "she puts out to follow you");
        }

        private bool QuaysWithin(float metres) => MooringLocator.KnownDocks().Any(d => d && d.gameObject.activeInHierarchy
            && !d.GetComponentInParent<BoatMooringRopes>() && Vector3.Distance(d.transform.position, Top.position) < metres);

        // Near the flagship, with her sails in and no way on; or further off, with nowhere nearer to go to.
        private bool LiesThere()
        {
            var flagship = FlotillaSea.Flagship;
            if (!_lying || Sails.SailsSet > 0 || _drift.magnitude > 0.8f || flagship == null || !flagship.Root)
                return false;
            float off = new Vector2(flagship.Root.position.x - Top.position.x, flagship.Root.position.z - Top.position.z).magnitude;
            // Lying to with no water open near the flagship, or none ahead, she gets no nearer by following: Dragon Cliffs kept her
            // waiting 610 m off for good (2026-12-27).
            bool nearest = _lost == null && (_stuck || _follow.State == FollowState.Stopped);
            return BerthRules.LiesThere(off, FlotillaSea.FlagshipMoored, nearest) || QuaysWithin(NearlyAlongside);
        }

        /// <summary>
        /// The Captain may tell her to come alongside: she follows the flagship, which is berthed, and found no berth herself, so
        /// she lies at anchor or off the port. A berth may have come free since, or been missed.
        /// </summary>
        internal bool MayComeAlongside => _mode == RemoteMode.Live && Berths && _under.arrived && !_under.docked && !_under.moored
            && !Moored(_ropes) && _dock == DockStage.None && !_comeAlongside && _under.placeKey != null && FlotillaPorts.HasDocks(_under.placeKey)
            && FlotillaSea.FlagshipMoored;

        /// <summary>The Captain's order: look again for a berth, from where she lies. False with why when she can't now.</summary>
        internal bool ComeAlongside(out string why)
        {
            why = null;
            if (!MayComeAlongside)
            {
                why = Moored(_ropes) || _under != null && _under.docked ? "she is made fast already"
                    : _dock != DockStage.None ? "she is already going alongside" : "she isn't lying off a port the flagship is berthed at";
                return false;
            }
            GoAlongside("told to come alongside");
            return true;
        }

        // From where she lies, at anchor or not.
        private void GoAlongside(string why)
        {
            _under.arrived = _under.atPort = false;
            _under.docksAtHours = 0;
            _anchorHere = false;
            _comeAlongside = true;
            _trading = null;
            _dockTries = _sailTries = 0;
            _dockNext = _clock;
            RemoteLog.Event(Key, why);
            CrewDebugLog.Info("Flotilla", Key + ": " + why + "; she looks for a berth from where she lies.");
        }

        // Whether she may look for a berth now. From sea under sail only; lying there, also by the help alone.
        private bool MayBerth(out bool comes)
        {
            comes = false;
            if (_comeAlongside)
            {
                // From her anchorage or lying off, once her sails are in and she has no way on.
                if (_under.docked || Moored(_ropes))
                {
                    _comeAlongside = false;
                    return false;
                }
                // It stands until she has a berth or there is none (NoBerthHere).
                return Sails.SailsSet == 0 && _drift.magnitude <= 0.8f;
            }
            if (_under.arrived || _under.moored || _anchorHere || Moored(_ropes))
                return false;
            if (_under.placeKey == null || !FlotillaPorts.IsPort(_under.placeKey))
            {
                if (LiesThere())
                    AnchorHere();
                return false;
            }
            if (LiesThere())
                return true;
            // Called back while she was finding her way out (the flagship had left, and berths again): from where she lies.
            if (_inHarbour && PortAbout(Top) is IslandHorizon about && about == IslandNaming.FindByKey(_under.placeKey))
                return Sails.SailsSet == 0 && _drift.magnitude <= 0.8f;
            comes = !_lying && !_inHarbour;
            return comes && MaySailIn();
        }

        // There is no berth she can get to, or not before this tide.
        private void NoBerthHere(TideChance? tide = null)
        {
            bool settled = FlotillaSea.FlagshipMoored;
            _comeAlongside = false;
            ForgetDocking(settled ? 0f : FlagshipStillMoving);
            _dockTries = _sailTries = 0;
            if (!settled)
                return;
            WaitForTide(tide);
            AnchorHere();
        }

        private void AnchorHere()
        {
            _trading = null;
            Lie(null);
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            float depth = SeaBed.Depth(Here.x, Here.z);
            _berth = new Berth { At = new SeaPoint(FlotillaSea.Place(Here).x, FlotillaSea.Place(Here).y), Depth = depth - LandSurvey.Tide };
            _berth.Anchors = rope && !float.IsInfinity(depth) && AnchorRules.Fits(depth + Mathf.Clamp(rope.transform.position.y - DockingSurvey.SeaNow(), 0.5f, 10f), rope.maxLength);
            if (Anchored || !_berth.Anchors)
            {
                LiesHere();
                return;
            }
            if (!_station.HasValue)
                _station = FlotillaSea.Place(Here);
            _anchorHere = true;
        }

        private void LiesHere()
        {
            _anchorHere = false;
            StopDropping();
            _under.arrived = true;
            FlotillaService.Tell(Key, (WaitsForTide ? "the tide is too low for her to berth, so she " : "there is no berth for her here, so she ") + (Anchored ? _trading != null ? "lies at anchor where her crew can get ashore to trade" : "lies at anchor" : "lies to: it is too deep to anchor")
                + (WaitsForTide ? "; she " + DocksWhen : ""));
        }

        // Once a minute at her trading anchorage: were the wind to go a little further round, would she lie clear? If not, twice
        // running, she looks again from where she is, for a berth or another anchorage (as told to come alongside).
        private void WatchAnchorage()
        {
            var w = _trading;
            if (w == null || _mode != RemoteMode.Live || !Anchored || Moored(_ropes) || _dock != DockStage.None || Time.unscaledTime < w.NextLook)
                return;
            w.NextLook = Time.unscaledTime + AnchorageWatchSeconds;
            if (!w.Island || w.Harbour == null || !_ropes || !_ropes.anchor)
                return;
            Vector3 at = _ropes.anchor.transform.position - w.Island.transform.position;
            float wind = WindNow, far = w.Spot.LiesOff;
            bool clear = TradingAnchorage.LiesClear(w.Harbour, at.x, at.z, far, far, wind)
                && TradingAnchorage.LiesClear(w.Harbour, at.x, at.z, far, far, wind + WindLeeway)
                && TradingAnchorage.LiesClear(w.Harbour, at.x, at.z, far, far, wind - WindLeeway);
            if (clear)
            {
                w.Foul = 0;
                return;
            }
            if (++w.Foul < FoulTimes)
                return;
            string told = "the wind has gone " + Mathf.Abs(RemoteCourse.Delta(wind, w.Wind)).ToString("F0") + " degrees round, and she shifts her anchorage";
            RemoteLog.Event(Key, told);
            CrewDebugLog.Info("Flotilla", Key + ": " + told + ".");
            _trading = null;
            _under.arrived = _under.atPort = false;
            _comeAlongside = true;
            _dockTries = _sailTries = 0;
            _dockNext = _clock;
        }

        /// <summary>The flagship is being sailed to the berth she is making for.</summary>
        private bool FlagshipTakesBerth()
        {
            if (_dockOut || !_dockAt || !(DockingOrder.Current?.BerthAhead(_dockAt.transform.position) is MooredVessel flagship))
                return false;
            return DockTaken(_dockAt.transform.position) is MooredVessel hers && BerthRules.Clash(hers, flagship, BerthRoom);
        }

        // Somebody settled on it while she was working out her way.
        private bool BerthIsTaken()
        {
            if (_dockOut || !_dockAt || _dockPlan?.Berth == null)
                return false;
            Vector3 origin = _dockAt.transform.position;
            var hers = BerthAt(_dockPlan.Berth, Vector3.zero);
            return FlotillaService.DocksTaken(this, origin).Any(other => BerthRules.Clash(hers, other, BerthRoom));
        }

        private MooredVessel BerthAt(DockingBerth berth, Vector3 off) => new MooredVessel
        {
            X = berth.LieX + off.x, Z = berth.LieZ + off.z, Heading = berth.LieHeading,
            HalfLength = FlotillaSea.Find(Top)?.Ship.HalfLength ?? 12f, HalfWidth = HalfBeam,
        };
    }
}
