using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Man overboard. When the Captain has been swimming for a few seconds well away from land, a deckhand takes the
    /// mooring line on that side nearest the Captain and throws it. The loop floats where it lands; the ship drags it
    /// once the line is taut, so the deckhand pays out to keep it near the Captain. When the line is all out and the
    /// loop still out of reach, the crew stop the ship (furl everything, drop the anchor). The Captain clicks the loop
    /// to hold on, the deckhand hauls in, and the last stretch is a jump over the rail onto the deck. Left click lets go.
    ///
    /// The rescue's state lives here, not in the deckhand's task: a lone deckhand leaves the line belayed (its length
    /// fixed, the loop still floating) to stop the ship, then comes back to it. The rope is never moored: a mooring is
    /// a spring joint that would tow the ship by the loop. Instead the rope is parked in the shifting world and this
    /// class keeps it on the water and within the line's length of its cleat.
    ///
    /// The Captain can tell the crew they're going for a swim (the command wheel, looking at the sea): then nobody
    /// cries overboard or throws a line for <see cref="SwimLeaveSeconds"/> in the water. Still swimming after that, the
    /// crew get worried (react.swim_overdue) and the rescue starts as usual.
    /// </summary>
    internal static class ManOverboardRescue
    {
        private const string Phase = "Rescue";

        internal const float SwimSecondsBeforeRescue = 3f;
        /// <summary>The loop is near enough the Captain within this horizontal distance; the deckhand leaves it be.</summary>
        internal const float ReachRadius = 10f;
        internal const float MaxLineLength = 60f;
        /// <summary>Hauled in to this, the Captain jumps the rest of the way aboard.</summary>
        internal const float JumpAtLineLength = 3.5f;
        /// <summary>How long the Captain may swim, once in the water, before the crew come for them anyway.</summary>
        internal const float SwimLeaveSeconds = 60f;

        // A swimmer further than this from the ship didn't fall off it; past the second the rescue is given up.
        private const float MaxStartDistance = 150f;
        private const float MaxRescueDistance = 300f;
        private const float GiveUpOutOfWaterSeconds = 5f;
        // Touching the hull from the water embarks the Captain for a few frames before the game notices they're still
        // swimming; only this long aboard counts as having climbed aboard.
        private const float AboardConfirmSeconds = 1.5f;
        private const float SideTieTolerance = 0.25f;
        private const float ThrowSlack = 1f;
        private const float GrabSlack = 0.5f;
        private const float TautTolerance = 0.3f;
        private const float LoopFloatOffset = 0.05f;
        private const float JumpDuration = 0.9f;
        private const float JumpArcHeight = 1.6f;
        private const float JumpInboard = 1.0f;
        private const float SettleSeconds = 2f;
        private const int WalkColLayerMask = 1 << 8;

        internal enum RescueState
        {
            Idle,
            /// <summary>A line is (or is about to be) out to the Captain.</summary>
            LineOut,
            /// <summary>The Captain is in the air, over the rail.</summary>
            Jumping,
            /// <summary>On deck, waiting for the game to embark the Captain.</summary>
            Settling,
        }

        private static readonly FieldInfo InitialParentField =
            AccessTools.Field(typeof(PickupableBoatMooringRope), "initialParent");

        internal static RescueState State { get; private set; }
        internal static PickupableBoatMooringRope Rope { get; private set; }
        internal static MooringSide Side { get; private set; }
        internal static float LineLength { get; private set; }
        internal static bool LoopInWater { get; private set; }
        internal static bool Throwing { get; private set; }
        internal static bool Grabbed { get; private set; }
        internal static bool StopShipOrdered { get; private set; }
        /// <summary>The only deckhand left the line to stop the ship; it is belayed until that work is done.</summary>
        internal static bool LineHandedOff { get; private set; }
        internal static OverboardLineTask LineTask => _lineTask;
        internal static string LastEndReason { get; private set; }

        private static Transform _topBoat;
        private static RopeEffect _ropeEffect;
        private static OverboardLineTask _lineTask;
        private static readonly List<CrewTask> _stopShipTasks = new List<CrewTask>();
        private static float _swimmingSince = -1f;
        private static float _outOfWaterSince = -1f;
        private static float _aboardSince = -1f;
        private static float _nextDecision;
        private static string _lastWaitReason;
        private static Vector3 _jumpFromWorld;
        private static Vector3 _jumpToLocal;
        private static float _jumpStart;
        private static float _settleUntil;
        private static Crewman _lastTender;

        // The Captain's swim: when it was announced, when they went in (-1: not yet), when they came out (-1: in).
        private static float _swimLeaveGrantedAt = -1f;
        private static float _swimLeaveInWaterAt = -1f;
        private static float _swimLeaveOutSince = -1f;
        // The swim ran out with the Captain still in the water: the rescue that starts opens with the crew's worry.
        private static bool _swimOverdue;

        /// <summary>The Captain is on a swim they announced: no overboard cry, no rescue.</summary>
        internal static bool SwimLeaveActive => _swimLeaveGrantedAt >= 0f;

        /// <summary>Harness: seconds of the swim left in the water (the full leave before going in), or -1 with none.</summary>
        internal static float SwimLeaveRemaining =>
            !SwimLeaveActive ? -1f
            : _swimLeaveInWaterAt < 0f ? SwimLeaveSeconds
            : Mathf.Max(0f, SwimLeaveSeconds - (Time.time - _swimLeaveInWaterAt));

        internal static bool SwimOverdue => _swimOverdue;

        /// <summary>
        /// "I'm going for a swim": holds the rescue off for <see cref="SwimLeaveSeconds"/> once the Captain is in the
        /// water (counted from now if they already are). Not going in within that long lets it lapse; coming out ends it.
        /// A rescue already under way carries on.
        /// </summary>
        internal static void GrantSwimLeave()
        {
            _swimLeaveGrantedAt = Time.time;
            _swimLeaveInWaterAt = PlayerSwimming.swimming ? Time.time : -1f;
            _swimLeaveOutSince = -1f;
            _swimOverdue = false;
            CrewDebugLog.Debug(Phase, "Captain going for a swim: no rescue for " + SwimLeaveSeconds.ToString("0") + " s in the water");
        }

        private static void EndSwimLeave(string why)
        {
            if (!SwimLeaveActive)
                return;
            _swimLeaveGrantedAt = -1f;
            _swimLeaveInWaterAt = -1f;
            _swimLeaveOutSince = -1f;
            CrewDebugLog.Debug(Phase, "Captain's swim over: " + why);
        }

        private static void TickSwimLeave()
        {
            if (!SwimLeaveActive)
            {
                if (_swimOverdue && !PlayerSwimming.swimming)
                    _swimOverdue = false;
                return;
            }
            float now = Time.time;
            if (PlayerSwimming.swimming)
            {
                _swimLeaveOutSince = -1f;
                if (_swimLeaveInWaterAt < 0f)
                    _swimLeaveInWaterAt = now;
                else if (now - _swimLeaveInWaterAt >= SwimLeaveSeconds)
                {
                    EndSwimLeave("still in the water after " + SwimLeaveSeconds.ToString("0") + " s");
                    _swimOverdue = true;
                }
            }
            else if (_swimLeaveInWaterAt >= 0f)
            {
                // Touching the hull embarks the Captain for a few frames; only a while out of the water counts.
                if (_swimLeaveOutSince < 0f)
                    _swimLeaveOutSince = now;
                else if (now - _swimLeaveOutSince >= AboardConfirmSeconds)
                    EndSwimLeave("out of the water");
            }
            else if (now - _swimLeaveGrantedAt >= SwimLeaveSeconds)
                EndSwimLeave("never went in");
        }

        internal static bool IsRescueRope(PickupableBoatMooringRope rope) =>
            rope && State != RescueState.Idle && rope == Rope;

        // ------------------------------------------------------------------ frame

        internal static void Tick()
        {
            if (GameState.currentlyLoading)
            {
                if (State != RescueState.Idle)
                    End("loading", stowNow: true);
                EndSwimLeave("loading");
                _swimOverdue = false;
                return;
            }
            if (!GameState.playing)
                return;
            TickSwimLeave();
            if (_parkedForSave)
            {
                // Saves finish within a frame or two; never leave the rope parked if the resume never came.
                if (Time.realtimeSinceStartup - _parkedAt > 5f)
                    ResumeAfterSave();
                return;
            }

            switch (State)
            {
                case RescueState.Idle:
                    WatchForOverboard();
                    return;
                case RescueState.Jumping:
                    TickJump();
                    return;
                case RescueState.Settling:
                    TickSettle();
                    return;
            }

            if (!ValidateLineOut())
                return;

            if (LoopInWater && !Throwing)
            {
                if (Grabbed)
                    TowPlayer();
                else
                    FloatLoop();
                UpdateRopeSlack();
                if (State != RescueState.LineOut)
                    return;
            }

            if (Time.time >= _nextDecision)
            {
                _nextDecision = Time.time + 1f;
                Decide();
            }
        }

        // ------------------------------------------------------------------ starting

        private static void WatchForOverboard()
        {
            if (!PlayerSwimming.swimming)
            {
                _swimmingSince = -1f;
                return;
            }
            if (_swimmingSince < 0f)
                _swimmingSince = Time.time;
            if (SwimLeaveActive)
            {
                Wait("the Captain is having a swim");
                return;
            }
            if (Time.time - _swimmingSince < SwimSecondsBeforeRescue || Time.time < _nextDecision)
                return;
            _nextDecision = Time.time + 1f;

            // In a bed the game has taken the Captain's controls (and the camera stays at the bed): not overboard.
            if (GameState.inBed || GameState.sleeping)
            {
                Wait("in bed");
                return;
            }
            // Not GameState.distanceToLand: that is to the island's centre, hundreds of metres from a big island's quay.
            if (ShoreProximity.IsNearLand(PlayerWorld(), out string land))
            {
                Wait("near land (" + land + ")");
                return;
            }
            TryStart();
        }

        private static void TryStart()
        {
            var mgr = VirtualCrewManager.Instance;
            var context = CrewBoatContextResolver.Resolve();
            if (mgr == null || mgr.Tasks == null || context == null)
            {
                Wait("no vessel");
                return;
            }
            if (ActiveDeckhandCount() == 0)
            {
                Wait("no deckhand awake");
                return;
            }
            if (!MooringLocator.TryScan(out var scan) || scan.SideMap == null)
            {
                Wait("no mooring lines");
                return;
            }

            Vector3 player = PlayerWorld();
            float fromShip = Horizontal(player - context.WorldBoat.position).magnitude;
            if (fromShip > MaxStartDistance)
            {
                Wait("too far from the ship (" + fromShip.ToString("0") + " m)");
                return;
            }

            Vector3 local = context.WorldBoat.InverseTransformPoint(player);
            var side = Mathf.Abs(scan.SideMap.AxisValue(local)) < SideTieTolerance
                ? MooringSide.Port
                : scan.SideMap.Classify(local);

            var rope = scan.Ropes
                .Where(r => r.Rope && r.Side == side && !r.IsMoored && !r.Rope.held && r.Rope.IsAtInitialPos())
                .OrderBy(r => Horizontal(r.AnchorWorld - player).magnitude)
                .FirstOrDefault();
            if (rope == null)
            {
                Wait("no free " + side + " line");
                return;
            }

            MeasureHull(context, scan, side);

            State = RescueState.LineOut;
            Rope = rope.Rope;
            Side = side;
            _topBoat = context.TopBoat;
            _ropeEffect = Rope.GetComponent<RopeEffect>();
            LineLength = 0f;
            LoopInWater = false;
            Throwing = false;
            Grabbed = false;
            StopShipOrdered = false;
            LineHandedOff = false;
            _stopShipTasks.Clear();
            _outOfWaterSince = -1f;
            _lastWaitReason = null;
            _lastTender = null;
            LastEndReason = null;

            CrewDebugLog.Debug(Phase, "Captain overboard " + fromShip.ToString("0.0") + " m off the " + side
                + " side; rescue line '" + Rope.name + "'");
            if (_swimOverdue)
            {
                // The swim ran long: the crew decide to fetch the Captain. Loud: they're out in the water.
                _swimOverdue = false;
                string said = CrewReactions.Fire("react.swim_overdue", new LineContext(), loud: true);
                CrewDebugLog.Debug(Phase, "Swim overdue: " + said);
            }
            PostLineTask();
        }

        private static void Wait(string reason)
        {
            if (reason == _lastWaitReason)
                return;
            _lastWaitReason = reason;
            CrewDebugLog.Debug(Phase, "Captain swimming; no rescue yet: " + reason);
        }

        // ------------------------------------------------------------------ line out

        private static bool ValidateLineOut()
        {
            if (!Rope || !_topBoat)
            {
                End("rope or vessel gone");
                return false;
            }
            if (CrewBoatContextResolver.GetActiveTopBoat() != _topBoat)
            {
                End("vessel changed");
                return false;
            }
            if (IsPlayerAboard())
            {
                // Held against the hull by the line: the game's touch-embark is the moment to go over the rail.
                if (Grabbed && LoopInWater)
                {
                    BeginJump();
                    return false;
                }
                if (_aboardSince < 0f)
                    _aboardSince = Time.time;
                else if (Time.time - _aboardSince >= AboardConfirmSeconds)
                {
                    End("the Captain is aboard");
                    return false;
                }
            }
            else
                _aboardSince = -1f;
            if (!PlayerSwimming.swimming)
            {
                if (_outOfWaterSince < 0f)
                    _outOfWaterSince = Time.time;
                else if (Time.time - _outOfWaterSince > GiveUpOutOfWaterSeconds)
                {
                    End("the Captain is out of the water");
                    return false;
                }
            }
            else
                _outOfWaterSince = -1f;

            if (Horizontal(PlayerWorld() - _topBoat.position).magnitude > MaxRescueDistance)
            {
                End("the Captain is out of sight");
                return false;
            }
            return true;
        }

        /// <summary>Once a second: stop the ship when the line is all out, and keep someone on the line.</summary>
        private static void Decide()
        {
            _stopShipTasks.RemoveAll(t => t == null || t.Status == CrewTaskStatus.Finished);

            if (LoopInWater && !Throwing && !Grabbed && !StopShipOrdered
                && LineLength >= MaxLineLength - 0.01f
                && Horizontal(Rope.transform.position - PlayerWorld()).magnitude > ReachRadius)
            {
                OrderStopShip();
            }

            UpdateLineHandOff();

            if (!LineHandedOff && (_lineTask == null || _lineTask.Status == CrewTaskStatus.Finished)
                && ActiveDeckhandCount() > 0)
            {
                PostLineTask();
            }
        }

        private static void PostLineTask()
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null || !Rope)
                return;
            _lineTask = board.Submit(new OverboardLineTask(Rope, Side), CommandSource.Crew("Deckhand"));
        }

        private static void OrderStopShip()
        {
            StopShipOrdered = true;
            Say(_lineTask?.AssignedCrewman ?? _lastTender ?? FirstActiveDeckhand(), "bark.rescue.stop_ship");
            var submitted = CrewCommands.StopShip(CommandSource.Crew("Deckhand"));
            _stopShipTasks.AddRange(submitted);
            CrewDebugLog.Debug(Phase, "Line all out (" + LineLength.ToString("0") + " m) and the Captain out of reach: "
                + "stopping the ship (" + submitted.Count + " tasks)");
        }

        /// <summary>
        /// Once the ship is being stopped, a lone deckhand belays the line and does every halyard (and the anchor)
        /// first, then comes back to it. Checked every decision, not only when the stop is ordered: a halyard order
        /// already on the board (or one that replaces ours) is work the deckhand must finish too, and the rope must
        /// not be reposted while any of it is left.
        /// </summary>
        private static void UpdateLineHandOff()
        {
            bool stopWorkLeft = StopShipOrdered && StopShipWorkPending();
            if (!LineHandedOff && stopWorkLeft && ActiveDeckhandCount() <= 1)
            {
                LineHandedOff = true;
                if (_lineTask != null && _lineTask.Status != CrewTaskStatus.Finished)
                    VirtualCrewManager.Instance.Tasks?.Cancel(_lineTask, "stopping the ship");
                CrewDebugLog.Debug(Phase, "Only one deckhand: the line is belayed while they stop the ship");
            }
            else if (LineHandedOff && !stopWorkLeft)
            {
                LineHandedOff = false;
                CrewDebugLog.Debug(Phase, "Ship stopped; back to the rescue line");
            }
        }

        // Stop-ship work not yet done: the orders it gave, or any other unfinished order on a halyard or anchor winch.
        private static bool StopShipWorkPending()
        {
            if (_stopShipTasks.Count > 0)
                return true;
            var mgr = VirtualCrewManager.Instance;
            var board = mgr?.Tasks;
            if (board == null)
                return false;
            var anchors = mgr.AnchorWinches;
            foreach (var task in board.Tasks)
            {
                if (!(task is SailWorkTask work) || work.Status == CrewTaskStatus.Finished || work.Targets == null)
                    continue;
                var halyard = work.Sail?.getHalyardWinch();
                foreach (var target in work.Targets)
                {
                    var winch = target?.Winch;
                    if (winch != null && (winch == halyard || (anchors != null && anchors.Contains(winch))))
                        return true;
                }
            }
            return false;
        }

        /// <summary>The deckhand on the line, every frame while at work: throw, pay out, or haul in.</summary>
        internal static void Tend(OverboardLineTask task, Crewman crewman, float dt)
        {
            if (State != RescueState.LineOut || task != _lineTask || Throwing || !Rope)
                return;
            _lastTender = crewman;

            if (!LoopInWater)
            {
                BeginThrow(crewman);
                return;
            }

            if (Grabbed)
            {
                LineLength = Mathf.Max(0f, LineLength - HaulRate(crewman) * dt);
                return;
            }

            Vector3 loop = Rope.transform.position;
            if (Horizontal(loop - PlayerWorld()).magnitude <= ReachRadius)
                return;
            if (LineLength < MaxLineLength && IsTaut(loop))
                LineLength = Mathf.Min(MaxLineLength, LineLength + PayOutRate(crewman) * dt);
        }

        internal static string StatusText()
        {
            if (State == RescueState.Idle) return null;
            if (Throwing) return "throwing the line";
            if (!LoopInWater) return "readying the line";
            if (Grabbed) return "hauling the Captain in (" + LineLength.ToString("0") + " m)";
            return "tending the line (" + LineLength.ToString("0") + " m out)";
        }

        // Paying out is only letting line run into the water: as fast as the ship drags it, far quicker than hauling.
        // Fast enough to keep up with a ship under full sail; a nimble deckhand a little faster still.
        private static float PayOutRate(Crewman c) => 8f + 0.5f * (c != null ? c.Dexterity : 3);
        private static float HaulRate(Crewman c) => 0.5f + 0.1f * (c != null ? c.Strength : 3);

        // ------------------------------------------------------------------ the throw

        private static void BeginThrow(Crewman crewman)
        {
            Vector3 cleat = CleatWorld();
            Vector3 toPlayer = Horizontal(PlayerWorld() - cleat);
            float distance = Mathf.Min(toPlayer.magnitude, MaxLineLength - ThrowSlack);
            Vector3 direction = toPlayer.sqrMagnitude > 0.01f ? toPlayer.normalized : OutboardWorld();
            Vector3 target = cleat + direction * distance;
            target.y = WaterHeight(target) + LoopFloatOffset;
            Vector3 targetInWorld = Refs.shiftingWorld ? Refs.shiftingWorld.InverseTransformPoint(target) : target;

            Throwing = true;
            Say(crewman, "bark.rescue.throw");
            CrewDebugLog.Debug(Phase, (crewman != null ? crewman.Name : "?") + " throws the line "
                + distance.ToString("0.0") + " m");
            MooringRopeThrowAnimator.ThrowToWater(
                Rope,
                () => Refs.shiftingWorld ? Refs.shiftingWorld.TransformPoint(targetInWorld) : targetInWorld,
                () => State != RescueState.LineOut,
                landed =>
                {
                    Throwing = false;
                    if (!landed || State != RescueState.LineOut || !Rope)
                        return;
                    if (Refs.shiftingWorld)
                        Rope.transform.SetParent(Refs.shiftingWorld, true);
                    LoopInWater = true;
                    LineLength = Mathf.Min(MaxLineLength, (Rope.transform.position - CleatWorld()).magnitude + ThrowSlack);
                });
        }

        // ------------------------------------------------------------------ the loop

        /// <summary>The loop rides the water where it lies; past the line's length the ship drags it along.</summary>
        private static void FloatLoop()
        {
            Vector3 p = Rope.transform.position;
            p.y = WaterHeight(p) + LoopFloatOffset;
            Rope.transform.position = ClampToLine(CleatWorld(), p, LineLength);
        }

        /// <summary>The Captain holds the loop: the line drags (or hauls) them toward the cleat.</summary>
        private static void TowPlayer()
        {
            Vector3 player = PlayerWorld();
            Vector3 limited = ClampToLine(CleatWorld(), KeepClearOfHull(player, Time.deltaTime), LineLength);
            Vector3 delta = limited - player;
            if (delta.sqrMagnitude > 0.000001f)
                MovePlayerWorld(delta);

            if (LineLength <= JumpAtLineLength)
                BeginJump();
        }

        // ------------------------------------------------------------------ keeping clear of the hull
        // A ship under way drags a Captain on the line astern, and hauling in from there pulls them straight through the
        // stern. Alongside or astern of the hull, the tow eases them out to the rescue side, clear of the planking, so
        // the line runs down the ship's side instead. The hull's extent is the walk collider's parts that reach down to
        // the waterline (the cleats alone miss a long stern overhang: on the large dhow the stern is 11 m aft of the aft
        // cleats); boat-local, on the beam axis the mooring side map uses.

        private const float HullClearance = 1.5f;
        private const float HullPushRate = 3f;
        private const float AftClearanceZone = 8f;
        private const float ForeClearanceZone = 3f;

        private static bool _hullKnown;
        private static bool _beamIsX;
        private static float _sideSign;
        private static float _halfBeam;
        private static float _foreMin, _foreMax;
        /// <summary>+1 when the stern is at the high end of the fore-aft axis, -1 at the low end, 0 when unknown.</summary>
        private static float _sternSign;

        private const float HullPartMaxBottom = 0.5f;

        private static void MeasureHull(CrewBoatContext context, MooringScan scan, MooringSide side)
        {
            _hullKnown = false;
            var anchors = scan.Ropes.Where(r => r.Rope).Select(r => r.AnchorLocal).ToList();
            var sideAnchors = scan.Ropes.Where(r => r.Rope && r.Side == side).Select(r => r.AnchorLocal).ToList();
            if (anchors.Count == 0 || sideAnchors.Count == 0)
                return;

            _beamIsX = scan.SideMap.Axis == MooringBeamAxis.LocalX;
            _sideSign = Mathf.Sign(scan.SideMap.AxisValue(sideAnchors[0]));
            if (_sideSign == 0f)
                _sideSign = 1f;
            _halfBeam = sideAnchors.Max(a => Mathf.Abs(scan.SideMap.AxisValue(a)));
            _foreMin = anchors.Min(Fore);
            _foreMax = anchors.Max(Fore);
            string source = "cleats";

            if (context.WalkCol && TryMeasureWalkCol(context.WalkCol, out float outMax, out float foreMin, out float foreMax))
            {
                _halfBeam = Mathf.Max(_halfBeam, outMax);
                _foreMin = Mathf.Min(_foreMin, foreMin);
                _foreMax = Mathf.Max(_foreMax, foreMax);
                source = "walk collider";
            }
            // The game names its lines by end ("mooring_rope_back_left"): the stern is where the "back" lines are.
            var back = scan.Ropes.Where(r => r.Rope && r.Rope.name.IndexOf("back", StringComparison.OrdinalIgnoreCase) >= 0).Select(r => Fore(r.AnchorLocal)).ToList();
            var front = scan.Ropes.Where(r => r.Rope && r.Rope.name.IndexOf("front", StringComparison.OrdinalIgnoreCase) >= 0).Select(r => Fore(r.AnchorLocal)).ToList();
            _sternSign = back.Count > 0 && front.Count > 0 && Mathf.Abs(back.Average() - front.Average()) > 0.5f
                ? Mathf.Sign(back.Average() - front.Average())
                : 0f;
            _hullKnown = true;
            CrewDebugLog.Debug(Phase, "Hull for the tow (" + source + "): half beam " + _halfBeam.ToString("0.0") + " m, ends "
                + _foreMin.ToString("0.0") + ".." + _foreMax.ToString("0.0") + " m along "
                + (_beamIsX ? "Z" : "X") + ", rescue side " + (_sideSign > 0 ? "+" : "-") + (_beamIsX ? "X" : "Z")
                + ", stern " + (_sternSign > 0 ? "+" : _sternSign < 0 ? "-" : "?") + (_beamIsX ? "Z" : "X"));
        }

        private static float Fore(Vector3 local) => _beamIsX ? local.z : local.x;

        /// <summary>
        /// The walk collider's parts near the waterline (bottom at most <see cref="HullPartMaxBottom"/> boat-local, so
        /// no yards or spars): how far they reach out on the rescue side, and their fore-aft ends.
        /// </summary>
        private static bool TryMeasureWalkCol(Transform walkCol, out float outMax, out float foreMin, out float foreMax)
        {
            outMax = float.MinValue;
            foreMin = float.MaxValue;
            foreMax = float.MinValue;
            int parts = 0;
            foreach (var c in walkCol.GetComponentsInChildren<Collider>())
            {
                if (!c || c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy)
                    continue;
                var bounds = c.bounds;
                if (walkCol.InverseTransformPoint(bounds.min).y > HullPartMaxBottom)
                    continue;
                parts++;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(
                        (i & 1) == 0 ? bounds.min.x : bounds.max.x,
                        (i & 2) == 0 ? bounds.min.y : bounds.max.y,
                        (i & 4) == 0 ? bounds.min.z : bounds.max.z);
                    Vector3 local = walkCol.InverseTransformPoint(corner);
                    outMax = Mathf.Max(outMax, (_beamIsX ? local.x : local.z) * _sideSign);
                    foreMin = Mathf.Min(foreMin, Fore(local));
                    foreMax = Mathf.Max(foreMax, Fore(local));
                }
            }
            return parts > 0 && outMax > 0f;
        }

        /// <summary>
        /// <paramref name="world"/> eased outboard (at most <see cref="HullPushRate"/> m/s) when it is alongside or
        /// astern of the hull and closer to the centreline than the rail plus <see cref="HullClearance"/>.
        /// </summary>
        private static Vector3 KeepClearOfHull(Vector3 world, float dt)
        {
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!_hullKnown || !worldBoat)
                return world;

            Vector3 local = worldBoat.InverseTransformPoint(world);
            float fore = Fore(local);
            // The zone reaches past both ends, further astern (where the ship's way puts the Captain). The stern comes
            // from the lines' names; failing that, from which way the ship is moving.
            float sternSign = _sternSign;
            if (sternSign == 0f)
            {
                Vector3 velocity = worldBoat.InverseTransformDirection(BoatVelocity(worldBoat));
                sternSign = (_beamIsX ? velocity.z : velocity.x) >= 0f ? -1f : 1f;
            }
            float behindMin = sternSign < 0f ? _foreMin - AftClearanceZone : _foreMin - ForeClearanceZone;
            float behindMax = sternSign < 0f ? _foreMax + ForeClearanceZone : _foreMax + AftClearanceZone;
            if (fore < behindMin || fore > behindMax)
                return world;

            float outward = (_beamIsX ? local.x : local.z) * _sideSign;
            float wanted = _halfBeam + HullClearance;
            if (outward >= wanted)
                return world;

            float eased = Mathf.Min(wanted, outward + HullPushRate * dt) * _sideSign;
            if (_beamIsX) local.x = eased; else local.z = eased;
            Vector3 result = worldBoat.TransformPoint(local);
            result.y = world.y;
            return result;
        }

        private static Vector3 BoatVelocity(Transform worldBoat)
        {
            var body = _topBoat ? _topBoat.GetComponent<Rigidbody>() : null;
            return body ? body.velocity : Vector3.zero;
        }

        private static Vector3 ClampToLine(Vector3 cleat, Vector3 point, float length)
        {
            float dy = cleat.y - point.y;
            float reach = Mathf.Sqrt(Mathf.Max(0f, length * length - dy * dy));
            Vector3 h = Horizontal(point - cleat);
            if (h.magnitude <= reach)
                return point;
            h = h.normalized * reach;
            return new Vector3(cleat.x + h.x, point.y, cleat.z + h.z);
        }

        private static bool IsTaut(Vector3 loop)
        {
            Vector3 cleat = CleatWorld();
            float dy = cleat.y - loop.y;
            float reach = Mathf.Sqrt(Mathf.Max(0f, LineLength * LineLength - dy * dy));
            return Horizontal(loop - cleat).magnitude >= reach - TautTolerance;
        }

        private static void UpdateRopeSlack()
        {
            if (!_ropeEffect || LineLength <= 0f)
                return;
            float d2 = (Rope.transform.position - CleatWorld()).sqrMagnitude;
            _ropeEffect.currentRopeLength = Mathf.InverseLerp(LineLength * LineLength, 0f, d2);
        }

        // ------------------------------------------------------------------ grabbing (from the rope patches)

        internal static void OnGrabbed()
        {
            if (State != RescueState.LineOut || !LoopInWater)
                return;
            Grabbed = true;
            Vector3 cleat = CleatWorld();
            LineLength = Mathf.Min(LineLength, (PlayerWorld() - cleat).magnitude + GrabSlack);
            CrewDebugLog.Debug(Phase, "The Captain has the line; " + LineLength.ToString("0.0") + " m to haul");
            Say(_lineTask?.AssignedCrewman ?? _lastTender, "bark.rescue.haul");
        }

        internal static void OnReleased()
        {
            if (!Grabbed)
                return;
            Grabbed = false;
            CrewDebugLog.Debug(Phase, "The Captain let go of the line at " + LineLength.ToString("0.0") + " m");
        }

        // ------------------------------------------------------------------ over the rail

        private static void BeginJump()
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null)
            {
                End("no vessel for the jump");
                return;
            }

            Vector3 cleatLocal = context.WorldBoat.InverseTransformPoint(CleatWorld());
            Vector3 deckLocal = cleatLocal + InboardLocal(cleatLocal) * JumpInboard;
            if (context.WalkCol)
            {
                Vector3 from = context.WalkCol.TransformPoint(deckLocal + Vector3.up * 3f);
                if (Physics.Raycast(from, -context.WalkCol.up, out var hit, 8f, WalkColLayerMask, QueryTriggerInteraction.Ignore))
                    deckLocal = context.WalkCol.InverseTransformPoint(hit.point);
            }

            Grabbed = false;
            StowRope(animate: true);
            FinishLineTask("the Captain is aboard");

            _jumpFromWorld = PlayerWorld();
            _jumpToLocal = deckLocal + Vector3.up * 0.15f;
            _jumpStart = Time.time;
            State = RescueState.Jumping;
            CrewDebugLog.Debug(Phase, "Hauled alongside; the Captain jumps aboard");
        }

        private static void TickJump()
        {
            if (!_topBoat)
            {
                End("vessel gone mid-jump");
                return;
            }
            float raw = Mathf.Clamp01((Time.time - _jumpStart) / JumpDuration);
            float t = raw * raw * (3f - 2f * raw);
            Vector3 to = DeckWorld();
            Vector3 position = Vector3.Lerp(_jumpFromWorld, to, t) + Vector3.up * (Mathf.Sin(raw * Mathf.PI) * JumpArcHeight);
            PlacePlayerWorld(position);
            if (raw >= 1f)
            {
                State = RescueState.Settling;
                _settleUntil = Time.time + SettleSeconds;
            }
        }

        private static void TickSettle()
        {
            if (IsPlayerAboard())
            {
                string said = CrewReactions.Fire("react.player_rescued", new LineContext(), opener: _lastTender, loud: true);
                CrewDebugLog.Debug(Phase, said);
                End("rescued");
                return;
            }
            if (Time.time > _settleUntil)
            {
                CrewDebugLog.Warn(Phase, "The Captain landed on deck but the game did not embark them");
                End("did not embark");
                return;
            }
            PlacePlayerWorld(DeckWorld());
        }

        private static Vector3 DeckWorld()
        {
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            return worldBoat ? worldBoat.TransformPoint(_jumpToLocal) : _jumpFromWorld;
        }

        // ------------------------------------------------------------------ ending

        private static void End(string reason, bool stowNow = false)
        {
            if (State == RescueState.Idle)
                return;
            CrewDebugLog.Debug(Phase, "Rescue over: " + reason);
            LastEndReason = reason;

            if (Rope && !Rope.IsAtInitialPos() && !Rope.IsMoored())
                StowRope(animate: !stowNow);
            FinishLineTask(reason);

            State = RescueState.Idle;
            Rope = null;
            _topBoat = null;
            _ropeEffect = null;
            LoopInWater = false;
            Throwing = false;
            Grabbed = false;
            StopShipOrdered = false;
            LineHandedOff = false;
            _stopShipTasks.Clear();
            _swimmingSince = -1f;
            _outOfWaterSince = -1f;
            _aboardSince = -1f;
            _parkedForSave = false;
            _nextDecision = Time.time + 1f;
        }

        private static void FinishLineTask(string reason)
        {
            if (_lineTask != null && _lineTask.Status != CrewTaskStatus.Finished)
            {
                if (_lineTask.Status == CrewTaskStatus.Open)
                    VirtualCrewManager.Instance?.Tasks?.Cancel(_lineTask, reason);
                else
                    _lineTask.Release(reason);
            }
            _lineTask = null;
        }

        /// <summary>The rope goes back to its place aboard (out of the Captain's hand first).</summary>
        private static void StowRope(bool animate)
        {
            var rope = Rope;
            if (!rope)
                return;
            if (rope.held)
                rope.held.DropItem();
            if (_ropeEffect)
                _ropeEffect.currentRopeLength = 0f;

            var parent = InitialParentField?.GetValue(rope) as Transform;
            if (parent && rope.transform.parent != parent)
                rope.transform.SetParent(parent, true);

            // Mid-throw the throw's own coroutine still owns the colliders: put it straight back instead.
            if (animate && !Throwing && Plugin.Instance != null)
                MooringRopeThrowAnimator.ThrowBackToVessel(rope, null, _ => { });
            else
                rope.ResetRopePos();
        }

        // ------------------------------------------------------------------ saving
        // The game saves the rope where it lies; a rope in the water would load out in the sea. For the save it goes
        // back to its place aboard, and returns to the water right after, so an autosave doesn't interrupt a rescue.

        private static bool _parkedForSave;
        private static Vector3 _parkedWorld;
        private static float _parkedAt;

        internal static void ParkForSave()
        {
            _parkedForSave = false;
            if (State != RescueState.LineOut || !LoopInWater || Throwing || !Rope)
                return;
            var parent = InitialParentField?.GetValue(Rope) as Transform;
            if (!parent)
                return;
            _parkedWorld = Rope.transform.position;
            _parkedAt = Time.realtimeSinceStartup;
            Rope.transform.SetParent(parent, true);
            Rope.ResetRopePos();
            _parkedForSave = true;
        }

        internal static void ResumeAfterSave()
        {
            if (!_parkedForSave)
                return;
            _parkedForSave = false;
            if (State != RescueState.LineOut || !Rope)
                return;
            if (Refs.shiftingWorld)
                Rope.transform.SetParent(Refs.shiftingWorld, true);
            Rope.transform.position = _parkedWorld;
        }

        /// <summary>Loading or tearing down: no rope may stay in the water.</summary>
        internal static void Abort(string reason)
        {
            if (State != RescueState.Idle)
                End(reason, stowNow: true);
        }

        // ------------------------------------------------------------------ crew

        internal static int ActiveDeckhandCount()
        {
            var mgr = VirtualCrewManager.Instance;
            return mgr == null ? 0 : mgr.Crew.Count(IsActiveDeckhand);
        }

        private static Crewman FirstActiveDeckhand() =>
            VirtualCrewManager.Instance?.Crew.FirstOrDefault(IsActiveDeckhand);

        // Awake: a deckhand asleep in a bed is not woken for this.
        private static bool IsActiveDeckhand(Crewman c) =>
            c != null && VirtualCrewManager.Instance.IsDeckhandCapable(c) && !(c.CurrentTask?.IsRest ?? false);

        private static void Say(Crewman crewman, string key)
        {
            if (crewman == null)
                return;
            string said = ChatterSystem.TrySay(crewman, key, new LineContext(), 1, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, crewman.Name + " [" + key + "]: " + said);
        }

        // ------------------------------------------------------------------ geometry

        private static Vector3 CleatWorld() => MooringLocator.GetRopeAnchorWorld(Rope);

        /// <summary>Boat-local unit vector from the cleat toward the centreline, on the boat's beam axis.</summary>
        private static Vector3 InboardLocal(Vector3 cleatLocal)
        {
            if (MooringLocator.TryScan(out var scan) && scan.SideMap != null)
            {
                float v = scan.SideMap.AxisValue(cleatLocal);
                float sign = v > 0f ? -1f : 1f;
                return scan.SideMap.Axis == MooringBeamAxis.LocalX ? new Vector3(sign, 0f, 0f) : new Vector3(0f, 0f, sign);
            }
            Vector3 h = new Vector3(-cleatLocal.x, 0f, -cleatLocal.z);
            return h.sqrMagnitude > 0.0001f ? h.normalized : Vector3.zero;
        }

        private static Vector3 OutboardWorld()
        {
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!worldBoat || !Rope)
                return Vector3.forward;
            Vector3 cleatLocal = worldBoat.InverseTransformPoint(CleatWorld());
            Vector3 outboard = Horizontal(worldBoat.TransformDirection(-InboardLocal(cleatLocal)));
            return outboard.sqrMagnitude > 0.0001f ? outboard.normalized : Vector3.forward;
        }

        private static Vector3 Horizontal(Vector3 v) => new Vector3(v.x, 0f, v.z);

        // The waves as drawn: Crest's own sampler (OceanHeight.GetHeight, as the game's oars and splashes use). The old
        // Ocean.GetWaterHeightAtLocation2 is a rough model the loop visibly sank under and floated above. Crest
        // answers queries a frame late, so one helper per thing tracked: the loop moves smoothly.
        private static object _crestHelper;
        private static MethodInfo _crestGetHeight;
        private static bool _crestTried;
        private static float _lastWaterHeight;
        private static bool _hasLastWaterHeight;

        private static float WaterHeight(Vector3 position)
        {
            if (!_crestTried)
            {
                _crestTried = true;
                try
                {
                    var helperType = AccessTools.TypeByName("Crest.SampleHeightHelper");
                    var oceanHeightType = AccessTools.TypeByName("OceanHeight");
                    if (helperType != null && oceanHeightType != null)
                    {
                        _crestHelper = Activator.CreateInstance(helperType);
                        _crestGetHeight = oceanHeightType.GetMethod("GetHeight", BindingFlags.Public | BindingFlags.Static,
                            null, new[] { helperType, typeof(Vector3), typeof(float) }, null);
                    }
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn(Phase, "Crest height sampler unavailable: " + e.Message);
                }
            }

            if (_crestHelper != null && _crestGetHeight != null)
            {
                try
                {
                    // 0 means no answer yet (OceanHeight.GetHeight's fallback): keep the last good height.
                    float h = (float)_crestGetHeight.Invoke(null, new object[] { _crestHelper, position, 0.2f });
                    if (h != 0f)
                        _lastWaterHeight = h;
                    else if (_hasLastWaterHeight)
                        return _lastWaterHeight;
                    _hasLastWaterHeight = true;
                    return h;
                }
                catch (Exception e)
                {
                    CrewDebugLog.Warn(Phase, "Crest height sample failed: " + e.Message);
                    _crestHelper = null;
                }
            }

            try
            {
                if (Ocean.Singleton != null)
                    return Ocean.Singleton.GetWaterHeightAtLocation2(position.x, position.z);
            }
            catch (Exception)
            {
            }
            return 0f;
        }

        // ------------------------------------------------------------------ the player
        // Swimming beside a small boat the game may keep the Captain embarked, with the controller on the boat's
        // walk-col copy; otherwise the controller is in the shifting world. These map between the two.

        private static bool IsControllerOnWalkCol(out Transform walkCol, out Transform worldBoat)
        {
            walkCol = null;
            worldBoat = GameState.currentBoat;
            var cc = Refs.charController;
            if (!cc || !worldBoat)
                return false;
            walkCol = cc.transform.parent;
            return walkCol && walkCol != Refs.shiftingWorld;
        }

        internal static Vector3 PlayerWorld()
        {
            var cc = Refs.charController;
            if (!cc)
                return Camera.main ? Camera.main.transform.position : Vector3.zero;
            Vector3 p = cc.transform.position;
            return IsControllerOnWalkCol(out var walkCol, out var worldBoat)
                ? worldBoat.TransformPoint(walkCol.InverseTransformPoint(p))
                : p;
        }

        private static void MovePlayerWorld(Vector3 worldDelta)
        {
            PlacePlayerWorld(PlayerWorld() + worldDelta);
        }

        private static void PlacePlayerWorld(Vector3 world)
        {
            var cc = Refs.charController;
            if (!cc)
                return;
            Vector3 target = IsControllerOnWalkCol(out var walkCol, out var worldBoat)
                ? walkCol.TransformPoint(worldBoat.InverseTransformPoint(world))
                : world;
            bool enabled = cc.enabled;
            cc.enabled = false;
            cc.transform.position = target;
            cc.enabled = enabled;
        }

        private static bool IsPlayerAboard() =>
            GameState.currentBoat != null && !PlayerSwimming.swimming && IsControllerOnWalkCol(out _, out _);
    }
}
