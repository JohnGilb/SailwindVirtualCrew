using System;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship the game won't sail (docs/Flotilla.md, Near and far): too far off, or with the Captain asleep. Her
    /// hull is held frozen and moved along, on the same course the same captain would steer. Near and awake again, she is floated
    /// on the waves for a moment, let go, and given back her way.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>Physics steps longer than this (seconds): the Captain sleeps, or is letting time run.</summary>
        private const float LongStep = 0.05f;
        /// <summary>Found this far from where she was left (metres), something else has moved her.</summary>
        private const float MovedBy = 5f;
        /// <summary>Docks and walls are only loaded within this of the Captain (metres).</summary>
        private const float DocksLoaded = 1500f;
        /// <summary>Nearer than this to another hull (metres) she isn't let go, and is reckoned no closer.</summary>
        private const float RoomToWake = 5f, RoomToReckon = 45f;
        private const float FloatRate = 3f, SettleRate = 0.5f, FloatWithin = 0.15f;
        private const float OverdueSeconds = 15f;

        private static readonly AccessTools.FieldRef<BoatHorizon, float> NextCheck = AccessTools.FieldRefAccess<BoatHorizon, float>("updateCooldown");
        private static readonly AccessTools.FieldRef<BoatLocalItems, bool> CargoOut = AccessTools.FieldRefAccess<BoatLocalItems, bool>("itemsLoaded");

        private readonly SpeedTable _speeds = new SpeedTable();
        private readonly Reckoning _reckoned = new Reckoning();
        private readonly SailingClock _sun = new SailingClock();
        private readonly HullFloat _float;
        private readonly BoatPhysicsSwitcher _switcher;
        private readonly BoatLocalItems _items;
        private readonly BoatHorizon _horizon;
        private Task<float[][]> _working;

        private RemoteMode _mode;
        // Seconds of sailing, live and reckoned alike: what the rules of her course go by.
        // While time is made up: how long ago it is that she is sailing now.
        private float _late;
        private float _clock, _sinceLook, _heldSince, _y, _rise, _heel;
        private float? _asked;
        private bool _placed, _overdue;
        private LostTrail _lost;
        private bool _seen;
        private float _nextSight;

        internal RemoteMode Mode => _mode;
        /// <summary>Frozen by us: the game is not to let her go.</summary>
        internal bool Holds => _mode == RemoteMode.Reckoned || _mode == RemoteMode.Held;
        /// <summary>The Captain can see her, and she the Captain.</summary>
        internal bool InSight => _seen;
        /// <summary>She has lost the flagship.</summary>
        internal bool Lost => _lost != null;
        internal Vector2 Velocity => new Vector2(_drift.x, _drift.z);
        internal SpeedTable Speeds => _speeds;

        internal FlotillaStateSaveData State
        {
            get
            {
                var record = VirtualCrewManager.Instance.Vessels.GetOrCreate(Key);
                return record.flotillaState ?? (record.flotillaState = new FlotillaStateSaveData());
            }
        }

        private float Metres => FlotillaService.DistanceTo(Top);
        private static bool Asleep => GameState.sleeping || Time.fixedDeltaTime > LongStep;
        /// <summary>Where she is in the world; ahead of her hull while several steps are reckoned at once.</summary>
        private Vector3 Here => Holds && _placed ? new Vector3((float)(FlotillaSea.Origin.position.x + _reckoned.X), Top.position.y, (float)(FlotillaSea.Origin.position.z + _reckoned.Z)) : Top.position;

        // ------------------------------------------------------------------ which way she is moved

        private void Settle()
        {
            if (!Top.gameObject.activeSelf)
                Top.gameObject.SetActive(true);
            bool able = Body && !(_damage && _damage.sunk) && GameState.playing && !GameState.currentlyLoading && !GameState.justStarted
                && !GameState.recovering && !GameState.changingStartRegion;
            if (!able)
            {
                Become(RemoteMode.None);
                return;
            }
            if (FlotillaOrderRules.UnderWay(Order) && !ThereAlready())
                CastOff();
            // Made fast, or at anchor and staying there: the game has nothing to get wrong.
            // Not with only her first lines ashore, on her way in.
            if (Moored(_ropes) && !(_ashore && _dock != DockStage.None) || Anchored && !FlotillaOrderRules.UnderWay(Order))
            {
                Become(Body.isKinematic || GameState.sleeping ? RemoteMode.None : RemoteMode.Live);
                return;
            }
            bool asleep = Asleep;
            if (!Body.isKinematic)
                _lastLive = Time.time;
            var now = _mode;
            if (now == RemoteMode.None && !Body.isKinematic)
                now = RemoteMode.Live;
            // The game stills her for an instant when it moves its origin, and while it is paused.
            else if (now == RemoteMode.Live && Body.isKinematic && Time.time - _lastLive >= FrozenAfter)
                now = RemoteMode.Reckoned;
            Become(WakeRules.Next(now, Metres, asleep));
        }

        private void Become(RemoteMode mode)
        {
            if (mode == _mode)
                return;
            bool held = Holds, wasLive = _mode == RemoteMode.Live;
            _mode = mode;
            Smooth(!Holds);
            if (mode == RemoteMode.Live)
            {
                Forget();
                ThawDocking();
                Sails.PlanNow();
                return;
            }
            if (wasLive && Holds && GoesOnFrozen)
                FreezeDocking();
            else if (wasLive || held && !Holds && _dock != DockStage.None)
                LetGo();
            else if (held && !Holds)
                Sails.CallOff();
            if (mode == RemoteMode.Held)
            {
                _heldSince = Time.time;
                _overdue = false;
            }
            if (!Holds || held)
                return;
            // Frozen: she keeps her way.
            if (!wasLive)
                _speed = State.speed;
            _heel = Asleep ? 0f : Mathf.Clamp(Heel, -20f, 20f);
            Body.isKinematic = true;
            if (_switcher)
                _switcher.paused = false;
            _placed = false;
            _sinceLook = 1f;
            _sun.Start(CrewReactions.GameHoursNow);
            CrewDebugLog.Debug("Flotilla", Key + " is reckoned from here: " + _speed.ToString("F1") + " m/s, " + Metres.ToString("F0") + " m off.");
        }

        // Between physics steps a hull is drawn part way to where it was, and one that is set down anew each frame would be read there.
        // The game's switcher asks for that every frame; it has nothing to do for a frozen ship.
        private void Smooth(bool on)
        {
            if (_switcher)
                _switcher.enabled = on;
            if (Body && !on)
                Body.interpolation = RigidbodyInterpolation.None;
        }

        // ------------------------------------------------------------------ reckoning

        private void Reckon()
        {
            // The hours stay owed while the game moves its origin.
            if (FlotillaSea.Shifting || !FlotillaSea.Known || !FlotillaSea.Origin)
                return;
            TakePlace();
            Vector3 wind = Wind.currentWind;
            float from = RemoteCourse.Compass(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg);
            for (double owed = _sun.Take(CrewReactions.GameHoursNow); owed > 1e-6;)
            {
                float dt = (float)Math.Min(owed, Reckoning.LongestStep);
                owed -= dt;
                _late = (float)owed;
                _clock += dt;
                _sinceLook += dt;
                if (_sinceLook >= 1f)
                {
                    _sinceLook = 0f;
                    SeaBed.Refill();
                    LookRound(out var me);
                    WatchWind();
                    if (FlotillaOrderRules.UnderWay(_under) || _dock >= DockStage.Weighing)
                        StowAnchor();
                    bool docks = Dock();
                    // Made fast: she is where she was going.
                    if (Moored(_ropes) && _dock == DockStage.None)
                        break;
                    if (!docks && _anchorHere)
                    {
                        _anchorNow = true;
                        break;
                    }
                    if (!docks && FlotillaOrderRules.UnderWay(_under))
                        SetCourse(me);
                    if (!ReferenceEquals(_under, Order))
                        TakeOrder();
                    if (_anchorNow)
                        break;
                }
                if (!MoveOnRails(dt, from, wind.magnitude))
                    Move(dt, from, wind.magnitude);
            }
            _late = 0f;
            Pose();
            StrikeFrozen();
            if (!_anchorNow)
                return;
            AnchorFrozen();
            if (_anchorHere)
                LiesHere();
        }

        // Where she is now is where she goes on from, unless it is where she was left.
        private void TakePlace()
        {
            Vector2 at = FlotillaSea.Place(Top.position);
            if (_placed && (at - new Vector2((float)_reckoned.X, (float)_reckoned.Z)).magnitude < MovedBy)
                return;
            _placed = true;
            _reckoned.X = at.x;
            _reckoned.Z = at.y;
            _reckoned.Heading = Top.eulerAngles.y;
            _reckoned.Speed = Mathf.Max(0f, _speed);
            _y = Top.position.y;
            _rise = 0f;
        }

        private void Move(float dt, float windFrom, float wind)
        {
            double x = _reckoned.X, z = _reckoned.Z;
            float wanted = !Sailing ? 0f : _asked ?? float.PositiveInfinity;
            // Following, she is given whatever the flagship gets beyond her figures; never less than her own.
            float boost = Sailing && _under.kind == FlotillaOrderKind.Follow && _lost == null ? FlagshipFigures.Boost : 1f;
            _reckoned.Step(dt, Sailing ? _course.Steer : _reckoned.Heading, wanted, windFrom, wind, _speeds, boost);
            if (!Sailing && _station.HasValue && _reckoned.Speed < AssistRules.Speed)
            {
                var off = new Vector2((float)(_station.Value.x - _reckoned.X), (float)(_station.Value.y - _reckoned.Z));
                Vector2 step = off.normalized * Mathf.Min(off.magnitude, AssistRules.SpeedToward(off.magnitude) * dt);
                _reckoned.X += step.x;
                _reckoned.Z += step.y;
            }
            // A frozen hull shoves a live one aside: never that near.
            if (Crowds(x, z))
            {
                _reckoned.X = x;
                _reckoned.Z = z;
                _reckoned.Speed = 0f;
            }
            _speed = _reckoned.Speed;
            _drift = Quaternion.Euler(0f, _reckoned.Heading, 0f) * Vector3.forward * _speed;
        }

        private bool Crowds(double x, double z)
        {
            var me = new SeaShip { X = (float)_reckoned.X, Z = (float)_reckoned.Z, HalfLength = FlotillaSea.Find(Top)?.Ship.HalfLength ?? 12f };
            var was = me;
            was.X = (float)x;
            was.Z = (float)z;
            foreach (var other in _others)
            {
                float room = SeaRules.Between(me, other);
                if (room < RoomToReckon && room < SeaRules.Between(was, other))
                    return true;
            }
            return false;
        }

        private void StowAnchor()
        {
            var rope = _ropes ? _ropes.GetAnchorController() : null;
            if (!rope || rope.currentLength <= AnchorAweigh && !Anchored)
                return;
            if (Anchored)
                AccessTools.Method(typeof(Anchor), "ReleaseAnchor").Invoke(_ropes.anchor, null);
            rope.ResetAnchor();
            rope.joint.transform.position = rope.transform.position;
            BodyMonitor.Moved(rope.joint);
        }

        // ------------------------------------------------------------------ her hull

        // The game sets her cargo down by where she lies, and it only belongs to her some physics steps later: moved in between,
        // all of it ends up aft, a third of a metre each time she is met. The game itself counts ten steps before it trusts it.
        private bool CargoSettling => _items && CargoOut(_items) && !_items.SafeToEnableBoatPhysics();

        private void Pose()
        {
            if (CargoSettling)
            {
                _ready = false;
                return;
            }
            Vector3 at = Here;
            float dt = Time.deltaTime, y = DockingSurvey.SeaNow();
            var level = Quaternion.Euler(0f, _reckoned.Heading, 0f);
            Quaternion tilt = level;
            if (_mode == RemoteMode.Held)
                y = _float.Sea(at, level, y, out tilt);
            y += _float.Ride;
            float rate = 1f - Mathf.Exp(-dt * (_mode == RemoteMode.Held ? FloatRate : SettleRate)), was = _y;
            _y = Mathf.Lerp(_y, y, rate);
            if (dt > 1e-4f)
                _rise = Mathf.Lerp(_rise, (_y - was) / dt, rate);
            if (Asleep)
                _heel = 0f;
            at.y = _y;
            tilt *= Quaternion.AngleAxis(_heel, Vector3.forward);
            // Her heading is the reckoning's; only how she lies is eased.
            var lies = Quaternion.Euler(0f, _reckoned.Heading - Top.eulerAngles.y, 0f) * Top.rotation;
            MoveHull(at, Quaternion.Slerp(lies, tilt, rate));
            _ready = _mode == RemoteMode.Held && Ready(y);
        }

        // Hull and anchor together: it is no part of her, and would be left behind.
        private void MoveHull(Vector3 to, Quaternion turned)
        {
            var anchor = _ropes && _ropes.GetAnchorController() ? _ropes.GetAnchorController().joint : null;
            Vector3 was = Top.position;
            var turn = turned * Quaternion.Inverse(Top.rotation);
            Top.SetPositionAndRotation(to, turned);
            if (!anchor)
                return;
            anchor.transform.position = to + turn * (anchor.transform.position - was);
            BodyMonitor.Moved(anchor);
        }

        // ------------------------------------------------------------------ letting her go

        private bool _ready;

        private bool Ready(float floats)
        {
            // Her cargo is only brought aboard once the game has seen that she is near, and that may take it 20 s.
            if (_horizon && !_horizon.closeToPlayer)
                NextCheck(_horizon) = 0f;
            float held = Time.time - _heldSince;
            string waits = held < WakeRules.HeldAtLeast ? "time" : _horizon && !_horizon.closeToPlayer ? "the game to see her" : _items && !_items.SafeToEnableBoatPhysics() || GameState.loadingBoatLocalItems ? "her cargo"
                : GameState.justWokeUp || Asleep ? "the Captain's waking" : Mathf.Abs(_y - floats) > FloatWithin ? "the waves"
                : _others.Any(o => SeaRules.Between(new SeaShip { X = (float)_reckoned.X, Z = (float)_reckoned.Z, HalfLength = FlotillaSea.Find(Top)?.Ship.HalfLength ?? 12f }, o) < RoomToWake)
                    ? "room" : null;
            if (waits != null && held > OverdueSeconds && !_overdue)
            {
                _overdue = true;
                CrewDebugLog.Info("Flotilla", Key + " is still held, waiting for " + waits + ".");
            }
            return waits == null;
        }

        // In a physics step, so that hull, sails and rudder start with the same way on.
        private void Wake()
        {
            if (!_ready || FlotillaSea.Shifting || Time.timeScale == 0f)
                return;
            _ready = false;
            if (_switcher)
                _switcher.paused = false;
            Body.isKinematic = false;
            Vector3 way = _drift + Vector3.up * _rise;
            foreach (var part in Top.GetComponentsInChildren<Rigidbody>())
                Start(part, way);
            var anchor = _ropes && _ropes.GetAnchorController() ? _ropes.GetAnchorController().joint : null;
            if (anchor)
                Start(anchor.GetComponent<Rigidbody>(), way);
            CrewDebugLog.Debug("Flotilla", Key + " sails again: " + _speed.ToString("F1") + " m/s, rising " + _rise.ToString("F2") + ", held " + (Time.time - _heldSince).ToString("F1") + " s.");
            _lastLive = Time.time;
            Become(RemoteMode.Live);
        }

        private static void Start(Rigidbody part, Vector3 way)
        {
            if (!part || part.isKinematic)
                return;
            part.velocity = way;
            part.angularVelocity = Vector3.zero;
        }

        // ------------------------------------------------------------------ her figures

        // Read here, worked out on another thread: some tens of milliseconds.
        private void WorkOutSpeeds()
        {
            _speeds.Load(State.speeds, State.speedFactor);
            try
            {
                var model = ShipReader.Read(new CrewBoatContext { TopBoat = Top }, out string why, Sails.All.Select(s => s.getRealSail()).Where(s => s).ToList());
                if (model == null)
                    CrewDebugLog.Info("Flotilla", Key + "'s speeds can't be worked out: " + why + ".");
                else
                    _working = Task.Run(() =>
                    {
                        var ship = new DockingShip();
                        ShipFigures.Work(model, 8f, ship);
                        return ship.Speeds;
                    });
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Flotilla", Key + "'s speeds can't be worked out: " + e.Message);
            }
        }

        private void TakeSpeeds()
        {
            if (_working == null || !_working.IsCompleted)
                return;
            if (_working.Status == TaskStatus.RanToCompletion)
            {
                _speeds.Set(_working.Result);
                State.speeds = _speeds.Save();
            }
            else
                CrewDebugLog.Warn("Flotilla", Key + "'s speeds can't be worked out: " + _working.Exception?.GetBaseException().Message);
            _working = null;
        }

        // ------------------------------------------------------------------ sight

        private static Vector3 Real(Vector3 world) => FloatingOriginManager.instance.ShiftingPosToRealPos(world);

        private void WatchSight()
        {
            if (Time.unscaledTime < _nextSight || FlotillaSea.Shifting)
                return;
            _nextSight = Time.unscaledTime + 1f;
            var state = State;
            state.speed = _speed;
            state.speedFactor = _speeds.Factor;
            if (GameState.sleeping || _mode == RemoteMode.None && Body && Body.isKinematic && !Anchored && !Moored(_ropes))
                return;
            bool first = state.seenAtHours <= 0, was = _seen;
            _seen = SightRules.InSight(was, Metres);
            string name = VirtualCrewManager.Instance.Vessels.DisplayName(Key);
            if (_seen)
            {
                if (!was && (_met || state.news != null) && !first)
                    FlotillaService.Say(name + " is in sight again." + (state.news == null ? "" : " She has news: " + state.news + "."));
                state.news = null;
                state.seenAtHours = CrewReactions.GameHoursNow;
                Vector3 at = Real(Top.position);
                state.seenX = at.x;
                state.seenZ = at.z;
                state.seenOrder = FlotillaService.Describe(Order);
                state.seenKind = Order?.kind ?? FlotillaOrderKind.None;
                state.seenPlace = Order?.placeKey;
            }
            else if (was)
                FlotillaService.Say(name + " has dropped out of sight.");
            _met = true;
        }

        private bool _met;

        /// <summary>Kept for when the Captain sees her again, if they don't now.</summary>
        internal bool Tells(string what)
        {
            if (_seen && !GameState.sleeping)
                return true;
            State.news = what;
            return false;
        }

        // Whether she still has the flagship to follow; sets or clears where it was last seen.
        private bool KeepsSight(SeaShip me, SeaShip? flagship)
        {
            float off = flagship.HasValue ? SeaRules.Far(flagship.Value.X - me.X, flagship.Value.Z - me.Z) : float.MaxValue;
            var state = State;
            if (_lost == null && state.lostAtHours > 0)
            {
                // Lost before the game was loaded.
                Vector2 last = FlotillaSea.Place(FloatingOriginManager.instance.RealPosToShiftingPos(new Vector3(state.lostX, 0f, state.lostZ)));
                _lost = new LostTrail(last.x, last.y);
            }
            if (SightRules.InSight(_lost == null, off))
            {
                if (_lost != null)
                {
                    _lost = null;
                    state.lostAtHours = 0;
                    _follow.Reset();
                    CrewDebugLog.Info("Flotilla", Key + " sees the flagship again.");
                }
                return true;
            }
            // Two days without a sight of it, and she makes for home.
            if (_lost != null && _lost.Arrived && CrewReactions.GameHoursNow > state.lostAtHours + OutOfSightRules.WaitHours && FlotillaHomes.Known(Key))
            {
                var order = FlotillaOrderRules.Waiting(state.lostAtHours, FlotillaOrderKind.Follow, "she lost sight of you");
                order.place = _under.place;
                order.lostSight = true;
                VirtualCrewManager.Instance.Vessels.GetOrCreate(Key).flotillaOrder = order;
                return false;
            }
            if (_lost == null)
            {
                _lost = FlotillaSea.Track.Count > 0 ? new LostTrail(FlotillaSea.Track) : new LostTrail(me.X, me.Z);
                Vector3 last = Real(FlotillaSea.World(_lost.X, _lost.Z));
                state.lostAtHours = CrewReactions.GameHoursNow;
                state.lostX = last.x;
                state.lostZ = last.z;
                FlotillaService.Tell(Key, "she lost sight of you, and made for where she saw you last");
            }
            return false;
        }
    }

    /// <summary>How a hull lies on the waves: the sea's height at her ends and sides, and how high she rides over it.</summary>
    internal sealed class HullFloat
    {
        private const float SolveSeconds = 5f, Accuracy = 0.75f;
        private static readonly Type Helper = AccessTools.TypeByName("Crest.SampleHeightHelper");
        private static readonly System.Reflection.MethodInfo Height =
            Helper == null ? null : typeof(OceanHeight).GetMethod("GetHeight", new[] { Helper, typeof(Vector3), typeof(float) });

        private readonly Transform _top;
        // One to a place: each remembers what it asked for.
        private readonly object[] _helpers = new object[4];
        private float _ride, _solveAt;
        private readonly float _halfLength, _halfBeam;

        internal HullFloat(Transform top)
        {
            _top = top;
            var size = DockingSurvey.ReadVessel(top, Vector3.zero);
            _halfLength = Mathf.Max(3f, 0.6f * size.HalfLength);
            _halfBeam = Mathf.Max(1f, 0.6f * size.HalfWidth);
            _ride = top.position.y - DockingSurvey.SeaNow();
        }

        /// <summary>Her own place above the water she rests in, as loaded now (metres).</summary>
        internal float Ride
        {
            get
            {
                if (Time.unscaledTime < _solveAt)
                    return _ride;
                _solveAt = Time.unscaledTime + SolveSeconds;
                if (VesselFlotation.TrySolve(_top, out var rest))
                    _ride = -rest.Depth(_top.position);
                return _ride;
            }
        }

        internal float Sea(Vector3 at, Quaternion heading, float calm, out Quaternion lies)
        {
            Vector3 ahead = heading * Vector3.forward, aside = heading * Vector3.right;
            float bow = At(0, at + ahead * _halfLength, calm), stern = At(1, at - ahead * _halfLength, calm);
            float right = At(2, at + aside * _halfBeam, calm), left = At(3, at - aside * _halfBeam, calm);
            Vector3 along = ahead * 2f * _halfLength + Vector3.up * (bow - stern), across = aside * 2f * _halfBeam + Vector3.up * (right - left);
            lies = Quaternion.LookRotation(along, Vector3.Cross(along, across));
            return (bow + stern + right + left) / 4f;
        }

        private float At(int i, Vector3 at, float calm)
        {
            if (Height == null)
                return calm;
            if (_helpers[i] == null)
                _helpers[i] = Activator.CreateInstance(Helper);
            float height = (float)Height.Invoke(null, new[] { _helpers[i], at, Accuracy });
            // What it gives when it has no answer yet.
            return height == 0f ? calm : height;
        }
    }

    /// <summary>The game puts back a loose body that leaps; this tells it that the leap was meant.</summary>
    internal static class BodyMonitor
    {
        private static readonly Type Monitor = AccessTools.TypeByName("RigidbodySafetyMonitor");
        private static readonly System.Reflection.MethodInfo Reset = Monitor == null ? null : AccessTools.Method(Monitor, "ResetSafeState");

        internal static void Moved(Component body)
        {
            var monitor = Reset != null && body ? body.GetComponent(Monitor) : null;
            if (monitor)
                Reset.Invoke(monitor, null);
        }
    }
}
