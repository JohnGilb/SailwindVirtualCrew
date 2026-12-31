using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Runs one of the Captain's other ships under an order (docs/Flotilla.md): steers her, sets her sails, and gives her the
    /// quiet help (1 knot and 5° a second, never past 30° of heel, no water taken on). Here she sails as any ship does,
    /// within about a kilometre and with the Captain awake; beyond that, see the other part.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>A change of tack that takes longer than this no longer keeps the sails from being planned.</summary>
        private const float TackSeconds = 60f;
        private const float PostTackWithin = 15f;
        private const float TurningWithin = 8f;
        /// <summary>With no sail drawing close-hauled, she bears away this much with each plan.</summary>
        private const float BearAwayStep = 5f;
        private const float WidestLimit = 100f;
        /// <summary>Making for a place that moves, she doesn't change tack for less than this (degrees), nor again within this (seconds).</summary>
        private const float TackFor = 11.25f, TackCommitSeconds = 60f;
        /// <summary>She looks this many seconds ahead for land, within these distances (metres), and as wide as this past her own sides.</summary>
        private const float LookSeconds = 90f, LeastLook = 200f, MostLook = 500f, LaneWidth = 25f, LookStep = 15f;
        /// <summary>With no clear way and less water ahead than this many metres and seconds, she stops, and looks again after so long.</summary>
        private const float StopMetres = 60f, StopSeconds = 40f, LookAgainSeconds = 10f;
        /// <summary>A way round is kept this long. One this far off the order, for this long, is no way to carry it out.</summary>
        private const float KeepWaySeconds = 10f, LostCause = 90f, LostCauseSeconds = 120f;
        private const float DraughtSeconds = 300f, UnknownDraught = 3f, UnknownHalfBeam = 4f;
        /// <summary>Nearer than <see cref="SeaRules.ActUnder"/> to another hull she is eased away from it, at this speed (m/s).</summary>
        private const float EaseAway = 0.4f;
        private const float ShipsWithin = 800f;
        private const float AnchorAweigh = 0.03f;
        private const float SpeedSmoothing = 3f;
        /// <summary>The game stills her for an instant when it moves its origin: no reason to let everything go.</summary>
        private const float FrozenAfter = 1f;
        /// <summary>No ship lying to drifts this far (metres): places are measured from somewhere else now.</summary>
        private const float StationLost = 200f;

        private readonly BoatDamage _damage;
        private readonly BoatMooringRopes _ropes;
        private readonly ShipRig _rig;
        private readonly RemoteHelm _helm;
        private readonly ShiftMarks _marks;
        private readonly RemoteCourse _course = new RemoteCourse();

        private readonly AssistDrive _ahead = new AssistDrive(0.15f, 0.3f, 0.5f, floor: true);
        private readonly AssistDrive _turn = new AssistDrive(1f, 1.5f, 15f);
        private readonly AssistDrive _east = new AssistDrive(0.02f, 0.3f, 0.3f), _north = new AssistDrive(0.02f, 0.3f, 0.3f);
        private readonly AssistDrive _clear = new AssistDrive(0.02f, 0.1f, 0.15f, floor: true);
        private readonly FollowRules _follow = new FollowRules();
        private readonly List<SeaShip> _others = new List<SeaShip>();
        private readonly Dictionary<float, float> _solid = new Dictionary<float, float>();

        private FlotillaOrderSaveData _under;
        private Vector3 _drift;
        /// <summary>The same as it is now, for the push among the quays: that averaged over seconds comes too late for it.</summary>
        private Vector3 _moving;
        private float _speed, _water, _lastLive, _nextSecond, _changingSince = -1f, _bearAway;
        private bool _wasTacking, _postTack, _crowded;
        private int _plansSeen;
        // Where she lies to, as FlotillaSea gives places.
        private Vector2? _station;
        // Not sailing for the moment, whatever her order: by the flagship, or with nowhere to go.
        private bool _lying, _stuck;
        private float _stuckUntil;
        private string _avoiding;
        private float _lane = LaneWidth;
        private int _avoidSide, _tackSide;
        private float _avoidHeading, _avoidUntil, _offSince = -1f, _tackUntil;
        private float _draught, _draughtAt = float.NegativeInfinity, _lastSpeed, _acceleration;
        private Vector3 _away, _awayFrom;
        private float _windFrom;
        private GPButtonRopeWinch _weighing;

        internal RemoteCaptain(string key, Transform top, ShipRig rig)
        {
            Key = key;
            Top = top;
            Body = top.GetComponent<Rigidbody>();
            _damage = top.GetComponent<BoatDamage>();
            _ropes = top.GetComponent<BoatMooringRopes>();
            _rig = rig;
            _helm = new RemoteHelm(top, Body);
            _marks = new ShiftMarks(top, _ropes);
            Sails = new RemoteSails(rig, ShipReader.Keeper(Body), () => VirtualCrewManager.Instance.Vessels.GetOrCreate(key));
            _water = _damage ? _damage.waterLevel : 0f;
            _float = new HullFloat(top);
            _switcher = top.GetComponent<BoatPhysicsSwitcher>();
            _items = top.GetComponent<BoatLocalItems>();
            _horizon = top.GetComponentInChildren<BoatHorizon>(true);
            WorkOutSpeeds();
        }

        internal string Key { get; }
        internal Transform Top { get; }
        internal Rigidbody Body { get; }
        internal RemoteSails Sails { get; }

        internal FlotillaOrderSaveData Order => VirtualCrewManager.Instance.Vessels.GetOrCreate(Key).flotillaOrder;
        /// <summary>The game is sailing her; otherwise see <see cref="Mode"/>.</summary>
        internal bool Live => _mode == RemoteMode.Live;
        internal float Heading => Holds ? _reckoned.Heading : _helm.Heading;
        /// <summary>Through the water, along her bow (m/s), smoothed.</summary>
        internal float Speed => _speed;
        internal float SteeringFor => Steers;
        internal float? AskedSpeed => _asked;
        /// <summary>On her way alongside, or out.</summary>
        internal bool InPassage => Docking;
        internal bool CloseHauled => _course.CloseHauled;
        internal FollowState Following => _follow.State;
        /// <summary>Given another place in the formation: her station is worked out afresh.</summary>
        internal void Replaced() => _follow.Reset();
        /// <summary>How far along the flagship's track she is; null when she isn't on it.</summary>
        internal float? Along => _follow.Along;
        /// <summary>Metres to her station.</summary>
        internal float Behind => _follow.Behind;
        internal float SpeedWanted => _follow.Speed;
        internal bool Lying => _lying;
        internal float Draught => _draught;
        /// <summary>What she is keeping clear of; null: nothing.</summary>
        internal string Avoiding => _avoiding;
        /// <summary>Signed heel, degrees: positive with her starboard side up.</summary>
        internal float Heel => HeelOf(Top);
        /// <summary>What the help gives her now: ahead (m/s²) and turning (degrees a second, squared). For the harness.</summary>
        internal float PushAhead => _ahead.Push;
        internal float PushTurn => _turn.Push;
        internal float PushAside => Docking ? UnderSail ? _aside.Push : _harbourEast.Push : _east.Push;
        internal bool Anchored => _ropes && _ropes.anchor && _ropes.anchor.IsSet();

        internal static float HeelOf(Transform ship) => Mathf.Asin(Mathf.Clamp(ship.right.y, -1f, 1f)) * Mathf.Rad2Deg;

        /// <summary>What she is doing, for the Captain.</summary>
        internal string Doing
        {
            get
            {
                if (_damage && _damage.sunk) return "sunk";
                if (_under == null) return "";
                if (_under.moored) return "moored";
                if (_mode == RemoteMode.None) return Moored(_ropes) ? "moored" : Anchored ? "at anchor" : "";
                if (_lost != null) return _lying ? "waiting where she last saw you" : "making for where she last saw you";
                if (DockDoing != null) return DockDoing;
                if (Moored(_ropes)) return "moored";
                if (_weighing) return "weighing anchor";
                if (_dropSince >= 0f && !Anchored) return "letting go her anchor";
                if (FlotillaOrderRules.IsVoyage(_under) && !_under.arrived && !_stuck && _lying)
                    return _route == null ? "plotting her course" : _out.HasValue ? "leaving harbour" : "coming to her berth";
                if (!Sailing)
                    return Anchored ? "at anchor" : _stuck ? "lying to, with no clear water ahead"
                        : Live && Sails.SailsSet > 0 ? "taking in sail" : _lying && _under.kind == FlotillaOrderKind.Follow ? "lying to near you" : "lying to";
                if (_avoiding != null)
                    return _avoiding;
                if (_under.kind == FlotillaOrderKind.Follow && !_course.Tacking && !_course.Wearing && (!Live || Sails.SailsSet > 0))
                    return _follow.State == FollowState.Sheer ? "getting out of your way"
                        : _follow.State == FollowState.Ahead ? "dropping back to her station"
                        : _follow.State == FollowState.Stopped ? "coming up to lie near you"
                        : _follow.State == FollowState.Join && FlotillaService.InWedge ? "making for her place"
                        : _follow.Behind > 30f ? "catching up" : "keeping station";
                string course = Mathf.RoundToInt(_course.Steer).ToString("000") + "°";
                return _course.Tacking ? "tacking to " + course : _course.Wearing ? "wearing round"
                    : Live && Sails.SailsSet == 0 ? "setting sail, on " + course
                    : _course.CloseHauled ? "close-hauled on " + course + ", as near as she can sail" : "steering " + course;
            }
        }

        // ------------------------------------------------------------------ every frame

        internal void Tick(bool mayPlan)
        {
            // Nothing comes aboard: the level may fall, never rise.
            if (_damage && !GameState.currentlyLoading)
                _water = _damage.waterLevel = Mathf.Min(_water, _damage.waterLevel);
            KeepHull();

            if (Time.timeScale == 0f)
                return;
            Settle();
            TakeSpeeds();
            WatchSight();
            if (!ReferenceEquals(_under, Order))
            {
                TakeOrder();
                MindFlagship(now: true);
            }
            else
                MindFlagship(now: false);
            SetAlongside();
            // Far off, its bare rock is only known from there.
            if (FlotillaOrderRules.UnderWay(_under))
                LandSurvey.Tick();
            if (_mode != RemoteMode.Live)
            {
                if (Holds)
                    Reckon();
                return;
            }
            if (Body.isKinematic)
                return;

            _clock += Time.deltaTime;
            _helm.ReadHeading();
            if (Time.time >= _nextSecond)
            {
                _nextSecond = Time.time + 1f;
                Second();
            }
            if (UnderSail || Sailing && !_weighing)
                _helm.Steer(Steers, _speed);
            Crew(out int hands, out float power);
            Sails.Frame(hands, power, mayPlan);
        }

        // Under way, or trying to be.
        private bool Sailing => FlotillaOrderRules.UnderWay(_under) && !_lying;

        // Not the order she had when the game was loaded.
        private bool _mayForget;

        private void TakeOrder()
        {
            // Near a port she may be among the quays, also when a load cut her docking short.
            if (_dock != DockStage.None || _inHarbour || PortAbout(Top))
                SpareHull();
            // Called away among the quays, she finds her way out of them first.
            if ((Docking || _ashore) && !(FlotillaOrderRules.IsVoyage(Order) && IslandNaming.FindByKey(Order.placeKey) == _dockAt))
                _inHarbour = true;
            _dock = DockStage.None;
            _under = Order;
            _course.Reset();
            _bearAway = 0f;
            _changingSince = -1f;
            _wasTacking = _postTack = false;
            _station = null;
            _lying = _stuck = false;
            _stuckUntil = _avoidUntil = _tackUntil = 0f;
            _avoiding = null;
            _avoidSide = _tackSide = 0;
            _offSince = -1f;
            _follow.Reset();
            _asked = null;
            ForgetVoyage();
            _leftAnchor = false;
            ForgetDocking();
            _dockTries = _outTries = _sailTries = 0;
            ForgetBerthing();
            // A fresh order to follow, or none: she isn't looking for the flagship any more.
            if (_mayForget)
            {
                _lost = null;
                State.lostAtHours = 0;
            }
            _mayForget = true;
            StopWeighing();
            if (!Sailing)
                _helm.Release();
            Sails.SetStruck(!Sailing);
            Sails.Keep(null, _speed, 0f, 0f);
            Sails.PlanNow();
            _nextSecond = 0f;
        }

        private void Second()
        {
            _acceleration += (_speed - _lastSpeed - _acceleration) * 0.2f;
            _lastSpeed = _speed;
            LookRound(out var me);
            WatchWind();
            if (!Dock() && FlotillaOrderRules.UnderWay(_under) && !Moored(_ropes) && !LettingGo() && !Weigh())
                SetCourse(me);
            else if (!UnderSail)
                _changingSince = -1f;
            // Her order may have ended there.
            if (!ReferenceEquals(_under, Order))
                return;

            Vector3 felt = Wind.currentWind - Body.velocity;
            felt.y = 0f;
            float awa = Vector3.SignedAngle(-Top.forward, felt, Vector3.up);
            bool changing = _changingSince >= 0f && _clock - _changingSince < TackSeconds;
            var tack = !changing || !GoesAbout && !_postTack ? StandingOrderWindState.None
                : _postTack ? (awa > 0f ? StandingOrderWindState.StbdPostTack : StandingOrderWindState.PortPostTack)
                : awa > 0f ? StandingOrderWindState.StbdPreTack : StandingOrderWindState.PortPreTack;
            if (Sailing && !UnderSail && !_weighing && !_asked.HasValue && !_course.Tacking && !_course.Wearing && Sails.AtRest && Sails.SailsSet > 0 && _speed > 1f
                && Mathf.Abs(_acceleration) < 0.03f && Mathf.Abs(RemoteCourse.Delta(Heading, _course.Steer)) < TurningWithin)
                _speeds.Measure(_speed, RemoteCourse.Delta(Heading, _windFrom), Wind.currentWind.magnitude, 1f);
            if (!_weighing)
                Sails.Second(awa, Heel, Mathf.Abs(RemoteCourse.Delta(Heading, Steers)) > TurningWithin, changing, tack, HeelList.Starboard(Body));
        }

        // The ships about her, and the nearest of them.
        private void LookRound(out SeaShip me)
        {
            var self = FlotillaSea.Find(Top);
            me = self?.Ship ?? default(SeaShip);
            me.VelocityX = _drift.x;
            me.VelocityZ = _drift.z;
            me.Heading = Heading;
            if (Holds)
            {
                me.X = (float)_reckoned.X;
                me.Z = (float)_reckoned.Z;
            }
            _others.Clear();
            _crowded = false;
            _away = Vector3.zero;
            if (self == null)
                return;
            float nearest = SeaRules.ActUnder;
            foreach (var c in FlotillaSea.Ships)
            {
                if (c == null || c == self)
                    continue;
                var other = Hindsight.Of(c.Ship, _late);
                float between = SeaRules.Between(me, other);
                if (between > ShipsWithin)
                    continue;
                var captain = FlotillaService.CaptainOf(c.Key);
                other.GivesWay = captain != null && captain._mode != RemoteMode.None && captain._under != null && captain.Sailing && FlotillaService.GivesWay(captain, this);
                _others.Add(other);
                if (between >= SeaRules.ActUnder)
                    continue;
                _crowded |= Mathf.Abs(RemoteCourse.Delta(Heading, SeaRules.Bearing(other.X - me.X, other.Z - me.Z))) < 60f;
                if (between >= nearest)
                    continue;
                nearest = between;
                _away = new Vector3(me.X - other.X, 0f, me.Z - other.Z).normalized;
                _awayFrom = new Vector3(other.VelocityX, 0f, other.VelocityZ);
            }
        }

        // The heading to steer, by way of her order, the wind, the ships about and the water ahead; and how fast.
        private void SetCourse(SeaShip me)
        {
            Vector3 wind = Wind.currentWind;
            float from = _windFrom = RemoteCourse.Compass(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg);
            if (Sails.PlansMade != _plansSeen)
            {
                _plansSeen = Sails.PlansMade;
                if (Sails.Draws == false && _course.CloseHauled)
                    _bearAway += BearAwayStep;
            }
            float apparent = VirtualCrewManager.Instance.Settings.Pilot.ClosestWindDegrees + _bearAway;
            float limit = Mathf.Min(WidestLimit, DestinationSteering.TrueWindLimit(apparent, Mathf.Max(0f, _speed), wind.magnitude));
            bool wear = VirtualCrewManager.Instance.FirstOfficerDestinationWear;
            float look = Mathf.Clamp(LookSeconds * Mathf.Max(2f, _speed), LeastLook, MostLook);
            bool land = SeaBed.LandNear(Here, look + 100f);
            float need = land ? WaterNeeded(wind.magnitude) : 0f;

            float goal = _under.heading;
            float? speed = null;
            int side = 0;
            _lane = LaneWidth;
            if (FlotillaOrderRules.IsVoyage(_under))
            {
                if (_stuck && _clock < _stuckUntil)
                    return;
                if (!MakeVoyage(me, from, wear, ref limit, ref look, out goal, out speed, out side) || _route == null)
                    return;
            }
            if (_under.kind == FlotillaOrderKind.Follow)
            {
                var flagship = FlotillaSea.Flagship;
                if (FlotillaSea.Find(Top) == null)
                {
                    Lie(null);
                    return;
                }
                if (!KeepsSight(me, flagship?.Ship))
                {
                    _lost.Update(me);
                    if (_lost.Arrived)
                    {
                        _stuck = false;
                        Lie(new Vector2(_lost.X, _lost.Z));
                        return;
                    }
                    goal = _lost.Steer;
                    side = TackSide(goal, from, limit, wear);
                }
                else if (FlotillaSea.Track.Count == 0)
                {
                    Lie(null);
                    return;
                }
            }
            if (_under.kind == FlotillaOrderKind.Follow && _lost == null)
            {
                var flagship = FlotillaSea.Flagship;
                Func<float, float, bool> open = null, straight = null;
                if (land)
                {
                    open = (x, z) => Deep(x, z, need);
                    straight = (x, z) => Straight(me, x, z, need);
                }
                var ahead = Hindsight.Of(flagship.Ship, _late);
                float spacing = FollowRules.Spacing(FlotillaSea.FlagshipSpeed, FlotillaService.LongestInLine);
                // In the wedge her place is laid out from where the flagship was then; in line, from her track (docs/Formations.md).
                if (FlotillaService.InWedge)
                    _follow.UpdateWedge(me, ahead, FlotillaSea.FlagshipSpeed, FlotillaService.Axis.Heading, _under.place, spacing,
                        FlotillaSea.FlagshipHeldFast, from, 1f, open);
                else
                    _follow.Update(me, ahead, FlotillaSea.FlagshipSpeed, FlotillaSea.Track, _under.place,
                        Hindsight.Spacing(spacing, _under.place, FlotillaSea.FlagshipSpeed, _late), FlotillaSea.FlagshipHeldFast, from, 1f, open, straight,
                        FlotillaService.Folded ? FormationRules.FoldSlowing : FollowRules.MostCorrection);
                goal = _follow.Steer;
                speed = float.IsInfinity(_follow.Speed) ? (float?)null : _follow.Speed;
                if (GetsNoNearer(me))
                {
                    _stuck = false;
                    Lie(null);
                    return;
                }
                if (_follow.State == FollowState.Stopped && _follow.Speed < (_lying ? 1f : 0.6f))
                {
                    _stuck = false;
                    Lie(new Vector2(_follow.StationX, _follow.StationZ));
                    return;
                }
                // On the flagship's own track only the next stretch matters: it bends with the land. Not on the stretch made up
                // astern of a new flagship, which nobody has sailed.
                if (_follow.State == FollowState.Track && _follow.Along is float along && FlotillaSea.Track.IsSailed(along))
                    look = Mathf.Min(look, Mathf.Max(120f, StopSeconds * _speed));
                // That heading already takes her out of the flagship's way.
                if (_follow.State == FollowState.Sheer)
                    _others.RemoveAll(o => o.X == ahead.X && o.Z == ahead.Z);
                side = TackSide(goal, from, limit, wear);
            }
            if (_stuck && _clock < _stuckUntil)
                return;

            _course.Update(goal, Heading, from, limit, wear, side);
            float wanted = _course.Steer, steer = KeepClear(me, wanted, from, limit, look, land, need, out bool stuck);
            if (stuck)
            {
                if (!_stuck)
                    FlotillaService.Tell(Key, "no clear water ahead, lying to");
                _stuck = true;
                _stuckUntil = _clock + LookAgainSeconds;
                Lie(null);
                Blocked();
                return;
            }
            _stuck = false;
            _blocked = 0;
            if (steer != wanted)
                _course.Update(steer, Heading, from, Mathf.Max(0f, limit - 0.1f), wear, RemoteCourse.Delta(steer, from) >= 0f ? 1 : -1);
            if (_under.kind == FlotillaOrderKind.HoldHeading && Mathf.Abs(RemoteCourse.Delta(wanted, steer)) > LostCause)
            {
                if (_offSince < 0f)
                    _offSince = _clock;
                if (_clock - _offSince > LostCauseSeconds)
                {
                    FlotillaService.GiveUp(Key, "she can't hold that heading for what lies in the way");
                    return;
                }
            }
            else
                _offSince = -1f;

            if (_lying)
            {
                _lying = false;
                _station = null;
                Sails.SetStruck(false);
            }
            _asked = speed;
            Sails.Keep(speed, _speed, _acceleration, _ahead.Push);
            FollowTack(RemoteCourse.Delta(Heading, from));
        }

        // Sails in, and kept at a place: the one given, or where she loses her way.
        private void Lie(Vector2? at)
        {
            if (!_lying)
            {
                _lying = true;
                _station = null;
                _helm.Release();
                Sails.SetStruck(true);
                _changingSince = -1f;
                _avoiding = null;
            }
            if (at.HasValue)
                _station = at;
        }

        // Her station moves about: she keeps the tack she is on unless it is well worth changing.
        private int TackSide(float goal, float windFrom, float limit, bool wear)
        {
            DestinationSteering.Decide(RemoteCourse.Delta(goal, windFrom), RemoteCourse.Delta(Heading, windFrom), limit, TackFor, wear,
                RemoteCourse.AheadBand, out int side, _clock < _tackUntil ? _tackSide : 0);
            if (side != _tackSide)
            {
                if (_tackSide != 0)
                    _tackUntil = _clock + TackCommitSeconds;
                _tackSide = side;
            }
            return side;
        }

        // ------------------------------------------------------------------ ships and shoals

        /// <summary>Cargo went aboard or ashore: how deep she lies is worked out anew.</summary>
        internal void Reweighed() => _draughtAt = float.NegativeInfinity;

        private float HalfBeam => FlotillaSea.Find(Top)?.HalfBeam ?? UnknownHalfBeam;

        private float WaterNeeded(float wind)
        {
            if (Time.time - _draughtAt > DraughtSeconds)
            {
                _draughtAt = Time.time;
                _draught = VesselHullOutline.Draught(Top) ?? UnknownDraught;
                CrewDebugLog.Debug("Flotilla", Key + " draws " + _draught.ToString("F1") + " m.");
            }
            return SeaRules.WaterNeeded(_draught, wind);
        }

        private static bool Deep(float x, float z, float need)
        {
            Vector3 at = FlotillaSea.World(x, z);
            return SeaBed.Depth(at.x, at.z) >= need;
        }

        private bool Straight(SeaShip me, float x, float z, float need)
        {
            float far = Mathf.Min(MostLook, SeaRules.Far(x - me.X, z - me.Z));
            return ClearRun(SeaRules.Bearing(x - me.X, z - me.Z), far, need) >= far;
        }

        // How far she can go that way before the water is too shallow. Where it is already, the sooner she is out the better.
        private float ClearRun(float heading, float look, float need)
        {
            Vector3 at = Here;
            float sin = Mathf.Sin(heading * Mathf.Deg2Rad), cos = Mathf.Cos(heading * Mathf.Deg2Rad), wide = _lane + HalfBeam;
            bool shoal = SeaBed.Depth(at.x, at.z) < need;
            for (float d = LookStep; d <= look; d += LookStep)
            {
                float x = at.x + sin * d, z = at.z + cos * d, off = Mathf.Min(wide, 5f + d * 0.5f);
                bool deep = SeaBed.Depth(x, z) >= need && SeaBed.Depth(x + cos * off, z - sin * off) >= need && SeaBed.Depth(x - cos * off, z + sin * off) >= need;
                if (shoal && deep)
                    return look - d;
                if (!shoal && !deep)
                    return d - LookStep;
            }
            return shoal ? 0f : look;
        }

        private float KeepClear(SeaShip me, float wanted, float from, float limit, float look, bool land, float need, out bool stuck)
        {
            stuck = false;
            _solid.Clear();
            Func<float, float> run = null;
            if (land)
                run = h => Mathf.Min(_solid.TryGetValue(h, out float solid) ? solid : look, ClearRun(h, look, need));
            // Docks are only there with the Captain near.
            bool docks = land && Metres < DocksLoaded;
            float Solid(float h) => _solid[h] = docks ? SeaBed.Solid(Here, h, HalfBeam + 5f, look) : look;

            // The way round chosen a moment ago, as long as it is still a good one.
            if (_avoiding != null && _clock < _avoidUntil)
            {
                if (land)
                    Solid(_avoidHeading);
                if (Mathf.Abs(RemoteCourse.Delta(_avoidHeading, from)) >= limit - 1f && SeaRules.Fault(me, _avoidHeading, _others, run, look) <= 0f)
                    return _avoidHeading;
            }
            float steer = wanted;
            bool clear = true;
            int last = _avoidSide;
            // Docks are only looked for on the heading chosen; one that meets any is left out of the next choice.
            for (int tries = 0; tries < 7; tries++)
            {
                _avoidSide = last;
                steer = SeaRules.Choose(me, wanted, _others, from, limit, run, look, ref _avoidSide, out clear);
                if (!land || _solid.ContainsKey(steer) || Solid(steer) >= look)
                    break;
            }
            if (land && !clear)
                stuck = SeaBed.Depth(Here.x, Here.z) >= need && run(steer) < StopMetres + StopSeconds * Mathf.Max(0f, _speed);
            if (steer == wanted)
                _avoiding = null;
            else
            {
                _avoiding = SeaRules.Fault(me, wanted, _others, null, 0f) > 0f ? "giving way to another ship" : "standing clear of shoal water";
                _avoidHeading = steer;
                _avoidUntil = _clock + KeepWaySeconds;
            }
            return steer;
        }

        // Through the wind: before it, just after it, and when she is settled on the new tack.
        private void FollowTack(float offWind)
        {
            if (GoesAbout)
                _postTack = false;
            else if (_wasTacking)
                _postTack = true;
            _wasTacking = GoesAbout;
            if (_postTack && Mathf.Abs(RemoteCourse.Delta(Heading, Steers)) < PostTackWithin)
                _postTack = false;
            if (!GoesAbout && !Wears && !_postTack)
                _changingSince = -1f;
            else if (_changingSince < 0f)
                _changingSince = _clock;
        }

        private float LocalHour => FlotillaShips.HourAt(Top);

        // A winch to a hand, and half of them asleep at night.
        private void Crew(out int hands, out float power)
        {
            if (Time.time >= _nextCrewCount || Time.time < _nextCrewCount - 1f)
            {
                _nextCrewCount = Time.time + 1f;
                CountCrew(out _hands, out _power);
            }
            hands = _hands;
            power = _power;
        }

        private float _nextCrewCount, _power;
        private int _hands;

        private void CountCrew(out int hands, out float power)
        {
            var deckhands = FlotillaShips.PostedTo(Key).Where(c => c.Role == ShipRole.Deckhand).ToList();
            hands = Mathf.Max(1, CrewRoster.ActiveShift(LocalHour) == CrewShift.Night ? deckhands.Count / 2 : deckhands.Count);
            power = 5f * (deckhands.Count > 0 ? (float)deckhands.Average(c => c.Strength) : 1f);
        }

        // ------------------------------------------------------------------ the anchor

        // True while the anchor is still coming up.
        private bool Weigh()
        {
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            if (!rope || rope.currentLength <= AnchorAweigh)
            {
                StopWeighing();
                return false;
            }
            if (!_weighing)
            {
                _weighing = _rig.AnchorWinches.FirstOrDefault(w => w && w.rope == rope);
                if (!_weighing)
                    return false;
                Crew(out _, out float power);
                RemoteWinches.Work(new WinchTarget(_weighing, 0f) { MaxPower = power });
            }
            return true;
        }

        private void StopWeighing()
        {
            if (_weighing)
                RemoteWinches.Release(_weighing);
            _weighing = null;
        }

        // ------------------------------------------------------------------ the quiet help

        internal void FixedTick()
        {
            // Before she is let go.
            _marks.FixedTick(Key);
            if (_mode == RemoteMode.Held)
                Wake();
            // Whatever she is doing, and while the Captain sleeps too.
            if (Body && !Body.isKinematic)
                HoldHeel(Top, Body, 1f);
            if (_mode != RemoteMode.Live || _under == null || !Body || Body.isKinematic || GameState.sleeping)
                return;
            float dt = Time.fixedDeltaTime, smooth = 1f - Mathf.Exp(-dt / SpeedSmoothing);
            Vector3 bow = Top.forward;
            bow.y = 0f;
            bow.Normalize();
            _drift = Vector3.Lerp(_drift, new Vector3(Body.velocity.x, 0f, Body.velocity.z), smooth);
            _speed = Vector3.Dot(_drift, bow);
            _moving = Vector3.Lerp(_moving, new Vector3(Body.velocity.x, 0f, Body.velocity.z), 1f - Mathf.Exp(-dt / AssistRules.HarbourSmoothing));

            if (Docking)
                DriveDocking(dt);
            else if (Sailing && !_weighing && !Anchored && !Moored(_ropes))
            {
                if (_away != Vector3.zero)
                    Body.AddForce(_away * _clear.Step(EaseAway, Vector3.Dot(_drift - _awayFrom, _away), dt), ForceMode.Acceleration);
                else
                    _clear.Reset();
                Body.AddForce(bow * _ahead.Step(_crowded ? 0f : AssistRules.Speed, _speed, dt), ForceMode.Acceleration);
                float help = AssistRules.TurnHelp(_speed);
                if (help > 0f)
                {
                    float want = AssistRules.TurnWanted(RemoteCourse.Delta(Top.eulerAngles.y, _course.Steer));
                    float push = _turn.Step(want, Body.angularVelocity.y * Mathf.Rad2Deg, dt);
                    Body.AddTorque(Vector3.up * push * help * Mathf.Deg2Rad, ForceMode.Acceleration);
                }
                else
                    _turn.Reset();
            }
            else if (!Sailing && !Anchored && !_weighing && !Moored(_ropes))
                KeepStation(dt);
        }

        // Lying to: once she has lost her way she keeps her place.
        private void KeepStation(float dt)
        {
            if (FlotillaSea.Shifting || !FlotillaSea.Known)
                return;
            Vector2 here = FlotillaSea.Place(Top.position);
            if (!_station.HasValue)
            {
                if (_drift.magnitude > AssistRules.Speed)
                    return;
                _station = here;
            }
            var off = new Vector3(_station.Value.x - here.x, 0f, _station.Value.y - here.y);
            if (off.magnitude > StationLost)
            {
                _station = null;
                return;
            }
            Vector3 want = off.normalized * AssistRules.SpeedToward(off.magnitude);
            Body.AddForce(new Vector3(_east.Step(want.x, _drift.x, dt), 0f, _north.Step(want.z, _drift.z, dt)), ForceMode.Acceleration);
        }

        /// <summary>
        /// Resists her heel as it nears the limit, and at full <paramref name="share"/> never lets her past
        /// <see cref="AssistRules.HeelClamp"/>: the heel is set back and the roll outward stopped. A smaller share fades the push
        /// out once the Captain is aboard, without the clamp.
        /// </summary>
        internal static void HoldHeel(Transform ship, Rigidbody body, float share)
        {
            float heel = HeelOf(ship), roll = Vector3.Dot(body.angularVelocity, ship.forward) * Mathf.Rad2Deg;
            float push = AssistRules.Righting(heel, roll);
            if (push != 0f)
                body.AddTorque(ship.forward * push * share * Mathf.Deg2Rad, ForceMode.Acceleration);
            if (share < 1f)
                return;
            float back = AssistRules.BackToClamp(heel);
            if (back != 0f)
                body.rotation = Quaternion.AngleAxis(back, ship.forward) * body.rotation;
            float allowed = AssistRules.RollAllowed(heel, roll);
            if (allowed != roll)
                body.angularVelocity += ship.forward * (allowed - roll) * Mathf.Deg2Rad;
        }

        /// <summary>A line of hers is fast to something ashore.</summary>
        internal static bool Moored(BoatMooringRopes ropes) => ropes && ropes.ropes != null && ropes.ropes.Any(r => r && r.IsMoored());

        // ------------------------------------------------------------------ letting go

        private void Forget()
        {
            _ahead.Reset();
            _turn.Reset();
            _east.Reset();
            _north.Reset();
            _clear.Reset();
            _acceleration = 0f;
            _drift = Body ? new Vector3(Body.velocity.x, 0f, Body.velocity.z) : Vector3.zero;
            _moving = _drift;
            _speed = Body ? Vector3.Dot(_drift, Top.forward) : 0f;
            _lastSpeed = _speed;
        }

        private void LetGo()
        {
            _helm.Release();
            Sails.CallOff();
            StopWeighing();
            StopDropping();
            ForgetLines(); // Lines that are ashore stay there: they are the Captain's now.
            ForgetDocking(5f);
            _anchorHere = false;
            _inHarbour = false;
        }

        /// <summary>She is nobody's to run any more: wheel, rudder and winches are the game's again.</summary>
        internal void Release()
        {
            _mode = RemoteMode.None;
            Smooth(true);
            LetGo();
        }
    }
}
