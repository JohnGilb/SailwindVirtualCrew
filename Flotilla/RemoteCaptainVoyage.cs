using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship bound for a place (docs/Flotilla.md, Go to): her route, her berth there, and letting go the anchor. The
    /// same route and the same berth whether the game sails her or she is reckoned.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>She comes in slower from here, takes in sail here, and lets go when this near and this slow (metres, m/s).</summary>
        private const float SlowFrom = 350f, SailsIn = 45f, LetGoWithin = 12f, LetGoUnder = 0.45f;
        /// <summary>Close in, she doesn't beat: the quiet help brings her up to her berth.</summary>
        private const float NoBeating = 250f;
        private const float AnchorSeconds = 90f, RopeEnough = 0.02f;
        /// <summary>No clear water so often, and she looks for another way; no nearer after so many ways, and there is none.</summary>
        private const int BlockedLooks = 4, MostPlans = 4;
        private const float Nearer = 300f;
        /// <summary>The wind a route is made for, when it blows less (m/s).</summary>
        private const float PlanWind = 10f;

        private sealed class Plan
        {
            internal List<RouteLeg> Legs;
            internal Berth Berth;
            internal SeaPoint From;
            internal HarbourExit? Out;
            internal string Log;
        }

        private Task<Plan> _planning;
        private RouteFollower _route;
        private Berth _berth;
        // Unseen, she is on her way out of a harbour: her route begins there, when she has had the time.
        private HarbourExit? _out;
        private float _outAt;
        private int _blocked, _plans;
        private double _leastLeft;
        private GPButtonRopeWinch _dropping;
        private float _dropSince = -1f;
        // The rope is out, and she drops back from over the anchor.
        private bool _fallsBack;
        // Frozen, she has come to her berth: the anchor follows once her hull is there.
        private bool _anchorNow;

        internal RouteFollower Route => _route;
        internal Berth BerthChosen => _berth;
        /// <summary>Where she rides, or means to; for other ships to keep off. Null: nowhere.</summary>
        internal SeaPoint? BerthTaken => _route != null && Order != null && FlotillaOrderRules.IsVoyage(Order) ? _berth.At : (SeaPoint?)null;

        private static string NameOf(string key)
        {
            var island = IslandNaming.FindByKey(key);
            return island ? IslandNaming.DisplayName(island) : "a place nobody knows";
        }

        private void ForgetVoyage()
        {
            _planning = null;
            _route = null;
            _out = null;
            _blocked = _plans = 0;
            _leastLeft = double.MaxValue;
            _anchorNow = _anchorHere = false;
            StopDropping();
        }

        private void StopDropping()
        {
            if (_dropping)
                RemoteWinches.Release(_dropping);
            _dropping = null;
            _dropSince = -1f;
            _fallsBack = false;
        }

        // The way to steer for her berth. False: she isn't to sail just now.
        private bool MakeVoyage(SeaShip me, float from, bool wear, ref float limit, ref float look, out float goal, out float? speed, out int side)
        {
            goal = Heading;
            speed = null;
            side = 0;
            if (_route == null && !Planned(me))
            {
                if (ReferenceEquals(_under, Order))
                    Lie(null);
                return false;
            }
            if (_out.HasValue)
            {
                LeaveUnseen(_out.Value);
                return false;
            }
            _route.Update(me.X, me.Z);
            if (_route.Strayed)
            {
                CrewDebugLog.Info("Flotilla", Key + " is " + Math.Abs(_route.Off).ToString("F0") + " m off her route, and looks for another.");
                _route = null;
                return true;
            }
            float off = (float)new SeaPoint(me.X, me.Z).To(_berth.At);
            bool last = _route.Leg == _route.Legs.Count - 1;
            if (last && off < SailsIn)
            {
                _stuck = false;
                Lie(new Vector2((float)_berth.At.X, (float)_berth.At.Z));
                if (Holds)
                    Arrive(from);
                else if (!_berth.Anchors && off < LetGoWithin)
                    Arrived();
                return false;
            }
            if (_route.Left < SlowFrom)
                speed = Mathf.Max(0.8f, off / 70f);
            goal = _route.Steer;
            bool close = _route.Narrow || _route.Left < NoBeating;
            // On her way by the corners only the next stretch matters.
            look = Mathf.Min(look, Mathf.Max(close ? 60f : 120f, Mathf.Min(StopSeconds * _speed, 60f + (float)new SeaPoint(me.X, me.Z).To(_route.Legs[_route.Leg].To))));
            _lane = close ? 8f : LaneWidth;
            if (close)
            {
                limit = 0f;
                return true;
            }
            if (_route.TurnBack != 0)
            {
                // The tack that takes her back to the line soonest.
                float back = _route.Along + 90f * _route.TurnBack;
                int to = Math.Abs(RemoteCourse.Delta(from - limit, back)) < Math.Abs(RemoteCourse.Delta(from + limit, back)) ? 1 : -1;
                if (to != _tackSide)
                {
                    _tackSide = to;
                    _tackUntil = _clock + TackCommitSeconds;
                }
            }
            side = TackSide(goal, from, limit, wear);
            return true;
        }

        private bool Unseen => CastOffRules.SkipsHarbour(Holds, GameState.sleeping, _seen);

        private void LeaveUnseen(HarbourExit exit)
        {
            if (!Unseen)
            {
                // The Captain is about after all: she goes from where she lies.
                _out = null;
                _route = null;
                return;
            }
            Lie(null);
            var there = new SeaShip { X = (float)exit.At.X, Z = (float)exit.At.Z, HalfLength = FlotillaSea.Find(Top)?.Ship.HalfLength ?? 12f };
            if (_clock < _outAt || _others.Any(o => SeaRules.Between(there, o) < RoomToReckon))
                return;
            var next = _route.Legs[0].To;
            _reckoned.X = exit.At.X;
            _reckoned.Z = exit.At.Z;
            _reckoned.Heading = SeaRules.Bearing((float)(next.X - exit.At.X), (float)(next.Z - exit.At.Z));
            _reckoned.Speed = 0f;
            _station = null;
            _out = null;
            CrewDebugLog.Info("Flotilla", Key + " is out of the harbour, " + exit.Metres.ToString("F0") + " m from where she lay.");
        }

        // ------------------------------------------------------------------ planning

        // Whether she has a route. May end her order, when there is none.
        private bool Planned(SeaShip me)
        {
            if (_planning == null)
            {
                var island = IslandNaming.FindByKey(_under.placeKey);
                if (!island)
                {
                    FlotillaService.GiveUp(Key, "nobody aboard knows where that is");
                    return false;
                }
                LandSurvey.Tick();
                if (!LandSurvey.Ready || FlotillaSea.Find(Top) == null && !Holds)
                    return false;
                StartPlan(me, island);
                return false;
            }
            if (!_planning.IsCompleted)
                return false;
            var done = _planning;
            _planning = null;
            if (done.Status != TaskStatus.RanToCompletion)
                CrewDebugLog.Warn("Flotilla", Key + "'s route can't be worked out: " + done.Exception?.GetBaseException());
            var plan = done.Status == TaskStatus.RanToCompletion ? done.Result : null;
            CrewDebugLog.Info("Flotilla", Key + ", bound for " + _under.placeKey + ": " + (plan?.Log ?? "no route"));
            if (plan?.Legs == null)
            {
                FlotillaService.GiveUp(Key, "there is no way to " + NameOf(_under.placeKey) + " for her");
                return false;
            }
            _berth = plan.Berth;
            _route = new RouteFollower(plan.Legs, plan.From);
            _out = plan.Out;
            _outAt = _clock + (float)(plan.Out?.Metres ?? 0) / AssistRules.CreepSpeed;
            _blocked = 0;
            return true;
        }

        private void StartPlan(SeaShip me, IslandHorizon island)
        {
            float wind = Mathf.Max(PlanWind, Wind.currentWind.magnitude), need = WaterNeeded(wind);
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            var ship = FlotillaSea.Find(Top)?.Ship;
            var search = new BerthSearch
            {
                HalfLength = ship?.HalfLength ?? 12f, Tide = LandSurvey.Tide, RopeLength = rope ? rope.maxLength : 0f,
                Bow = rope ? Mathf.Clamp(rope.transform.position.y - Top.position.y + _float.Ride, 0.5f, 10f) : 2f,
            };
            FlotillaPorts.Find(island, search);
            search.Taken.AddRange(FlotillaService.BerthsTaken(this));
            var grids = LandSurvey.Grids();
            var from = new SeaPoint(me.X, me.Z);
            bool clear = false, unseen = Unseen;
            _planning = Task.Run(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var map = new ShoalMap(grids, need);
                var berths = Anchorage.Find(map, grids, search);
                int anchorages = berths.Count;
                berths.AddRange(Anchorage.LieOff(map, search, from));
                clear = map.Clear(from.X, from.Z) > 0;
                var exit = unseen ? SeaRoute.WayOut(map, from, search.Place) : null;
                var start = exit?.At ?? from;
                foreach (var berth in berths)
                {
                    var legs = SeaRoute.Find(map, start, berth.At);
                    if (legs == null)
                        continue;
                    double far = exit?.Metres ?? 0;
                    var at = start;
                    foreach (var l in legs)
                    {
                        far += at.To(l.To);
                        at = l.To;
                    }
                    return new Plan
                    {
                        Legs = legs, Berth = berth, From = start, Out = exit,
                        Log = (far / 1000).ToString("F1") + " km by " + legs.Count + " legs, " + (berth.Anchors ? "to anchor in " + berth.Depth.ToString("F0") + " m" : "to lie off")
                            + ", " + at.To(search.Place).ToString("F0") + " m from the place; " + anchorages + " anchorages, " + (exit.HasValue ? exit.Value.Metres.ToString("F0") + " m of it out of the harbour, unseen, " : "")
                            + "worked out in " + clock.ElapsedMilliseconds + " ms.",
                    };
                }
                return new Plan { Log = "no way to any of " + berths.Count + " berths from " + (clear ? "deep" : "shoal") + " water." };
            });
        }

        // She can't go on that way. Another, if one may help; else the order is given up.
        private void Blocked()
        {
            if (_route == null || ++_blocked < BlockedLooks)
                return;
            if (_route.Left < _leastLeft - Nearer)
                _plans = 0;
            _leastLeft = Math.Min(_leastLeft, _route.Left);
            _route = null;
            if (++_plans >= MostPlans)
                FlotillaService.GiveUp(Key, "there is land in her way");
        }

        // ------------------------------------------------------------------ the berth

        // Moored: she counts as made fast there, and is set down alongside when the Captain comes near (SetAlongside).
        private void Arrived(bool moored = false)
        {
            var order = Order;
            if (Berths)
            {
                LiesHere();
                return;
            }
            StopDropping();
            bool port = FlotillaPorts.IsPort(order.placeKey);
            order.arrived = true;
            order.moored = moored;
            order.atPort = port && (_berth.Anchors || moored) || order.placeKey == FlotillaHomes.Of(Key);
            if (order.atPort)
                order.endsAtHours = 0;
            FlotillaService.Tell(Key, (moored ? "she is moored at " : _berth.Anchors ? "she lies at anchor at " : "she lies to off ") + NameOf(order.placeKey));
        }

        // Live, every second while she lies near her berth with her sails in.
        private bool LettingGo()
        {
            if (!_anchorHere && (!FlotillaOrderRules.IsVoyage(_under) || _under.arrived || _route == null) || !_lying || !_station.HasValue || !_berth.Anchors)
                return false;
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            if (!rope)
                return false;
            if (_dropSince < 0f)
            {
                Vector2 here = FlotillaSea.Place(rope.transform.position);
                // Stopped by land on her way she keeps her place too: that is no anchorage, and she hasn't arrived.
                Vector2 at = _anchorHere ? _station.Value : new Vector2((float)_berth.At.X, (float)_berth.At.Z);
                if ((here - at).magnitude > LetGoWithin + (FlotillaSea.Find(Top)?.Ship.HalfLength ?? 10f) || _drift.magnitude > LetGoUnder || Sails.SailsSet > 0)
                    return false;
                _dropSince = _clock;
                _dropping = _rig.AnchorWinches.FirstOrDefault(w => w && w.rope == rope);
                if (_dropping)
                {
                    Crew(out _, out float power);
                    RemoteWinches.Work(new WinchTarget(_dropping, RopeShare(rope)) { MaxPower = power });
                }
            }
            if (Anchored && rope.currentLength >= RopeShare(rope) - RopeEnough)
            {
                Arrived();
                return true;
            }
            // Kept in her place right over it, it never bites, and one set by hand comes loose at once (Gold Rock, 2026-12-28).
            if (!_fallsBack && !Anchored && rope.currentLength >= RopeShare(rope) - RopeEnough)
            {
                _fallsBack = true;
                float back = AnchorRules.FallBack(rope.currentLength * rope.maxLength, rope.transform.position.y - rope.joint.transform.position.y), from = WindNow;
                _station = FlotillaSea.Place(Top.position) - new Vector2(SeaRules.Sin(from), SeaRules.Cos(from)) * back;
            }
            // Some ground won't take an anchor, or the winch is fouled: her crew see to it.
            if (_clock - _dropSince > AnchorSeconds && !Anchored)
            {
                SetAnchor(rope, rope.joint.transform.position);
                CrewDebugLog.Info("Flotilla", Key + "'s anchor wouldn't bite, and was set by hand.");
                Arrived();
            }
            return true;
        }

        private float RopeShare(RopeControllerAnchor rope)
        {
            float height = _berth.Depth + LandSurvey.Tide + Mathf.Clamp(rope.transform.position.y - DockingSurvey.SeaNow(), 0.5f, 10f);
            return AnchorRules.Rope(height, rope.maxLength) / rope.maxLength;
        }

        // Frozen: she is set down where she would lie, astern of her anchor with the wind ahead.
        private void Arrive(float windFrom)
        {
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            _reckoned.Speed = 0f;
            if (_berth.Anchors && rope)
            {
                float height = RopeShare(rope) * rope.maxLength, depth = _berth.Depth + LandSurvey.Tide + 2f;
                float run = Mathf.Sqrt(Mathf.Max(0f, 0.85f * height * 0.85f * height - depth * depth)) + (FlotillaSea.Find(Top)?.Ship.HalfLength ?? 10f);
                _reckoned.X = _berth.At.X - SeaRules.Sin(windFrom) * run;
                _reckoned.Z = _berth.At.Z - SeaRules.Cos(windFrom) * run;
                _reckoned.Heading = windFrom;
                _anchorNow = true;
            }
            _station = new Vector2((float)_reckoned.X, (float)_reckoned.Z);
            Arrived(moored: FlotillaPorts.HasDocks(_under.placeKey));
        }

        // Once her hull is at her berth.
        private void AnchorFrozen()
        {
            _anchorNow = false;
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            if (!rope)
                return;
            Vector3 at = FlotillaSea.World((float)_berth.At.X, (float)_berth.At.Z);
            float depth = SeaBed.Depth(at.x, at.z);
            at.y = DockingSurvey.SeaNow() - (float.IsInfinity(depth) ? _berth.Depth : depth) + 0.3f;
            SetAnchor(rope, at);
        }

        private void SetAnchor(RopeControllerAnchor rope, Vector3 at)
        {
            float share = RopeShare(rope);
            var body = rope.joint.GetComponent<Rigidbody>();
            rope.joint.transform.position = at;
            if (body)
                body.position = at;
            BodyMonitor.Moved(rope.joint);
            _ropes.anchor.OnLoad(true, share);
        }

        // A new order to the port where she is made fast already: nothing is to be done.
        private bool ThereAlready()
        {
            var order = Order;
            if (ReferenceEquals(_under, order) || !FlotillaOrderRules.IsVoyage(order) || !Moored(_ropes) || !LineRules.Alongside(_ropes.ropes.Where(r => r && r.IsMoored()).Min(r => HeaveInSurvey.Run(r)))
                || !IslandNaming.TryGetPort(IslandNaming.FindByKey(order.placeKey), out var port)
                || new Vector2(port.transform.position.x - Top.position.x, port.transform.position.z - Top.position.z).magnitude > FlotillaPorts.DocksWithin)
                return false;
            order.arrived = order.atPort = order.docked = true;
            order.endsAtHours = 0;
            FlotillaService.Tell(Key, "she is moored at " + NameOf(order.placeKey) + " already");
            return true;
        }

        // Frozen, or with the Captain asleep, she can't work her way out: her lines are taken in, and she is reckoned from there.
        // Else she finds her own way out (RemoteCaptainDocking).
        private bool CastOff()
        {
            bool goingIn = FlotillaOrderRules.BerthsWithFlagship(Order) || _dock != DockStage.None && !_dockOut;
            if (!Moored(_ropes) || !CastOffRules.Slips(Body.isKinematic, Metres, GameState.sleeping, goingIn, _seen))
                return false;
            _ropes.UnmoorAllRopes();
            CrewDebugLog.Info("Flotilla", Key + " cast off, " + Metres.ToString("F0") + " m off" + (GameState.sleeping ? ", as the Captain sleeps." : "."));
            return true;
        }
    }

    /// <summary>Ports as places to lie at: their quays, and the water off them.</summary>
    internal static class FlotillaPorts
    {
        internal const float DocksWithin = 1500f;
        private static List<GPButtonDockMooring> _docks;
        private static float _docksAt;

        internal static bool IsPort(string key)
        {
            var island = IslandNaming.FindByKey(key);
            return island && IslandNaming.IsPort(island);
        }

        /// <summary>The port a ship made fast there lies at; null: there is none so near.</summary>
        internal static string Near(Vector3 at)
        {
            var tracker = IslandDistanceTracker.instance;
            IslandHorizon best = null;
            float nearest = DocksWithin;
            if (tracker != null && tracker.islands != null)
                foreach (var island in tracker.islands)
                {
                    if (!island || !IslandNaming.IsPort(island) || !IslandNaming.TryGetPort(island, out var port))
                        continue;
                    float off = new Vector2(port.transform.position.x - at.x, port.transform.position.z - at.z).magnitude;
                    if (off >= nearest)
                        continue;
                    nearest = off;
                    best = island;
                }
            return best ? LookoutVisibility.GetIslandKey(best) : null;
        }

        /// <summary>A port with bollards to lie at.</summary>
        internal static bool HasDocks(string key)
        {
            var island = IslandNaming.FindByKey(key);
            return island && IslandNaming.TryGetPort(island, out var port)
                && Docks().Count(d => new Vector2(d.transform.position.x - port.transform.position.x, d.transform.position.z - port.transform.position.z).magnitude < DocksWithin) > 1;
        }

        // Switched off or not: a quay is where it is.
        private static List<GPButtonDockMooring> Docks()
        {
            if (_docks == null || Time.unscaledTime - _docksAt > 60f)
            {
                _docksAt = Time.unscaledTime;
                _docks = Resources.FindObjectsOfTypeAll<GPButtonDockMooring>().Where(d => d && d.gameObject.scene.IsValid() && !d.GetComponentInParent<BoatRefs>()).ToList();
            }
            _docks.RemoveAll(d => !d);
            return _docks;
        }

        internal static void Find(IslandHorizon island, BerthSearch search)
        {
            SeaPoint At(Vector3 world)
            {
                Vector2 p = FlotillaSea.Place(world);
                return new SeaPoint(p.x, p.y);
            }
            Vector3 place = island.GetPosition();
            bool port = IslandNaming.TryGetPort(island, out var office);
            if (port)
                place = office.transform.position;
            float Flat(Vector3 v) => new Vector2(v.x - place.x, v.z - place.z).magnitude;
            var docks = Docks().Select(d => d.transform.position).Where(d => Flat(d) < DocksWithin).OrderBy(Flat).ToList();
            search.Docks.AddRange(docks.Select(At));
            search.Place = At(place);
            // Land without a port: anywhere round it.
            if (!port)
                search.Within = 1500;
        }
    }
}
