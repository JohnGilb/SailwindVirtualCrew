using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Kedging (docs/Kedging.md): a deckhand swims the anchor out to a spot the Captain points at (<see cref="KedgeSwimTask"/>)
    /// and the crew haul the ship to it on the anchor winch (<see cref="KedgeHaulTask"/>), for getting off a shoal, moving in a
    /// calm, or turning a ship still moored by one end. The operation owns the anchor while it is carried, works the winch
    /// while a hand is at it, holds the helm amidships, and says how it goes. The crew never give the haul up by
    /// themselves: only the Captain, an order for the anchor, or the anchor coming home ends it. While it lasts the set
    /// anchor doesn't count as lying at anchor (<see cref="IsKedge"/>). Driven every frame by
    /// <see cref="VirtualCrewManager.TrimTick"/>, after the tasks.
    /// </summary>
    internal sealed class KedgeOperation : Api.CrewOperation
    {
        internal const string LogPhase = "Kedge";

        internal enum Leg
        {
            /// <summary>Waiting for a deckhand, or they are on their way to the bow.</summary>
            Fetching,
            /// <summary>The anchor is in a deckhand's hands.</summary>
            Carrying,
            /// <summary>Let go: falling, until it sets.</summary>
            Settling,
            Hauling,
            Over,
        }

        /// <summary>Faster than this she isn't kedged: the anchor would snatch, and the swimmer be left behind.</summary>
        private const float StillSpeed = 0.7f;
        private const float SettleSeconds = 15f;
        /// <summary>Rope kept over the straight run while the anchor is carried: the game fixes a carried anchor in place, and a taut rope would tow her.</summary>
        private const float CarrySlack = 3f;
        // The rope's reach follows its length once a frame: this many frames let it grow before the anchor is out there.
        private const int FramesForTheRope = 3;
        /// <summary>The anchor let go this much before it had to: it dragged, or was plucked out.</summary>
        private const float DraggedBy = 3f;
        private const float ReportInterval = 2f;
        // A hand who stood aside for the lines isn't asked to again for this long.
        private const float AsideInterval = 20f;
        private const float AsideAfter = 2f;

        /// <summary>The kedge under way, or null (it runs as an operation: docs/CrewApi.md, First officer: operations).</summary>
        internal static KedgeOperation Current =>
            VirtualCrewManager.Instance?.Operations?.Running.OfType<KedgeOperation>().FirstOrDefault();

        public override string Id => "vc.kedge";
        public override string Label => "Kedging";
        // Kedging has its own lines (bark.kedge.*).
        protected override bool SpeaksForItself => true;
        // The anchor is the operation's while it runs: no other automation or mod works it meanwhile.
        public override IEnumerable<Api.ControlKey> Holds => new[] { Api.ControlKey.Anchor };
        // Ended by the Captain or all stop, not of itself.
        private bool _stopping;

        /// <summary>Harness: the anchor goes to the spot without the swim.</summary>
        internal static bool SkipSwim;

        internal KedgeSurvey Survey { get; }
        internal Leg At
        {
            get => _at;
            private set
            {
                _at = value;
                if (value != Leg.Over)
                    Stage = StageText(value);
            }
        }
        private Leg _at = Leg.Fetching;

        private static string StageText(Leg leg) =>
            leg == Leg.Fetching ? "taking the anchor out" : leg == Leg.Carrying ? "carrying the anchor out"
            : leg == Leg.Settling ? "letting the anchor bite" : "hauling her in";
        internal bool Over => At == Leg.Over;
        internal string Outcome { get; private set; }
        internal bool Carrying => At == Leg.Carrying;
        /// <summary>Still in a deckhand's hands and theirs to carry on: not let go, and not waiting for its rope to be.</summary>
        internal bool InHand => Carrying && !_dropAt.HasValue;
        internal bool AnchorIsOut => At == Leg.Settling || At == Leg.Hauling || At == Leg.Over;
        /// <summary>Stopped while the anchor was in hand: it goes back to the bow.</summary>
        internal bool CalledOff { get; private set; }
        internal bool Stalled => _strain.Stalled;
        internal KedgeSwimTask SwimTask { get; private set; }
        internal KedgeHaulTask HaulTask { get; private set; }
        internal Vector3 SpotWorld => FromShifting(_spot);
        internal float Distance => KedgeSurvey.Flat(Survey.BowPoint, Survey.Anchor.transform.position);
        /// <summary>The fastest she came in, for the harness (m/s).</summary>
        internal float TopSpeed { get; private set; }

        private readonly CommandSource _source;
        private readonly Vector3 _spot;
        private readonly float _depth;
        private readonly KedgeStrain _strain = new KedgeStrain();
        private readonly WinchTarget _pull;
        private Crewman _swimmer;
        private KedgeHaulTask _hand;
        private Vector3 _carriedAt;
        private int _ropeFrames;
        private Vector3? _dropAt;
        private float _settledSince, _startDistance, _lastDistance, _nextReport, _asideWanted, _asideUntil;
        private bool _wasSet, _saidSet;
        private float? _letGoAt;
        // Rope let run since the last report.
        private float _easedOut;
        private bool _holdHelm;
        private GameObject _marker;
        private WaveSampler _markerWaves;

        private KedgeOperation(KedgeSurvey survey, CommandSource source, Vector3 spotWorld, float depth)
        {
            Survey = survey;
            _source = source;
            _spot = ToShifting(spotWorld);
            _depth = depth;
            _pull = new WinchTarget(survey.Winch, 0f);
        }

        internal static Vector3 FromShifting(Vector3 p) => WorldRoots.Now(p);
        internal static Vector3 ToShifting(Vector3 p) => WorldRoots.Keep(p);

        internal static Quaternion Level(Quaternion rotation)
        {
            Vector3 ahead = rotation * Vector3.forward;
            ahead.y = 0f;
            return ahead.sqrMagnitude > 0.001f ? Quaternion.LookRotation(ahead.normalized, Vector3.up) : Quaternion.identity;
        }

        /// <summary>This anchor is out as a kedge: she is being hauled on it, not lying at anchor.</summary>
        internal static bool IsKedge(Anchor anchor) => anchor && Current != null && !Current.Over && Current.Survey.Anchor == anchor;

        /// <summary>This anchor is in a deckhand's hands: the game's own physics for it wait (<c>AnchorPatches</c>).</summary>
        internal static bool IsCarried(Anchor anchor) => Current != null && Current.Carrying && Current.Survey.Anchor == anchor;

        // ------------------------------------------------------------------ starting

        /// <summary>Whether a kedge could be ordered now, wherever to; the words say why not.</summary>
        /// <summary>
        /// Kedging works the anchor on its own once ordered, so it asks as the crew's automation, whoever ordered it:
        /// another mod's block on the anchor stops it (docs/CrewApi.md, Control holds).
        /// </summary>
        private static readonly CommandSource HoldSource = CommandSource.Crew("op:vc.kedge");   // as the runner gives it: its own hold is no block
        private bool _stoppedForHold;

        internal static bool CanStart(out KedgeSurvey survey, out string why)
        {
            survey = null;
            var mgr = VirtualCrewManager.Instance;
            if (Current != null && !Current.Over)
                why = "she's already being kedged";
            else if (mgr?.Tasks == null)
                why = "no task board";
            else if (!mgr.Crew.Any(mgr.IsDeckhandCapable))
                why = "no deckhand aboard";
            else if (ShoreLeave.Active)
                why = "the crew are ashore";
            else if (ManOverboardRescue.State != ManOverboardRescue.RescueState.Idle)
                why = "there's a man overboard";
            else if (!KedgeSurvey.TryCreate(out survey, out why))
                return false;
            else if (!survey.Stowed || survey.Anchor.held)
                why = "the anchor has to be up first";
            else if (mgr.HasPendingOrderFor(SailDimension.Of(survey.Winch)))
                why = "the anchor winch is being worked";
            else if (Api.CrewControls.BlockerFor(Api.ControlKey.Anchor, HoldSource) is Api.ControlHoldInfo held)
                why = Api.CrewControls.Describe(held);
            else if (LevelSpeed(survey.Body) >= StillSpeed && !MooringLocator.IsCurrentBoatMooredFast())
                why = "she has too much way on";
            else
                why = null;
            return why == null;
        }

        // Not the heave: lying still in a swell she bobs faster than that.
        private static float LevelSpeed(Rigidbody body) => new Vector2(body.velocity.x, body.velocity.z).magnitude;

        /// <summary>
        /// Orders the anchor taken to a spot on the water and her hauled to it; to the nearest that works on that bearing when
        /// it is too close or too far, or she has moved since it was picked. False, with the words for the
        /// Captain, when it can't be done; <paramref name="reason"/> is then the code of the crew's own line about it (fail.kedge),
        /// if they have one.
        /// </summary>
        internal static bool TryStart(CommandSource source, Vector3 spotWorld, out string reason, out string why)
        {
            reason = null;
            if (!CanStart(out var survey, out why))
                return false;
            var found = survey.NearestSpot(spotWorld, Vector3.zero, out Vector3 spot);
            reason = KedgeSurvey.Refusal(found.Refusal, out why);
            if (reason != null)
                return false;
            if (found.Limit != KedgeLimit.None)
                CrewDebugLog.Debug(LogPhase, "Asked for a spot " + KedgeSurvey.Flat(survey.BowPoint, spotWorld).ToString("0.0") + " m off: moved to "
                    + found.Distance.ToString("0.0") + " m (" + found.Limit + ")");

            var op = new KedgeOperation(survey, source, spot, found.Height - survey.HeightOver(0f));
            var runner = VirtualCrewManager.Instance?.Operations;
            if (runner == null)
            {
                why = "no task board";
                return false;
            }
            return runner.Run(op, source, out why);
        }

        protected override void OnStart()
        {
            Stage = StageText(At);
            MakeMarker();
            CrewDebugLog.Info(LogPhase, "Kedging to a spot " + F(KedgeSurvey.Flat(Survey.BowPoint, SpotWorld)) + " m off, " + F(_depth)
                + " m deep; rope " + F(Survey.Rope.maxLength) + " m, bow " + F(Survey.HeightOver(_depth)) + " m above the ground there");
            if (SkipSwim)
                PutOut(null);
            else
                PostSwim();
        }

        private void PostSwim() => SwimTask = VirtualCrewManager.Instance.Tasks.Submit(new KedgeSwimTask(this), _source);

        private string F(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ the anchor in hand (from the swim)

        /// <summary>A deckhand has the order and is on their way to the bow.</summary>
        internal void SwimmerSent(Crewman crewman)
        {
            if (!Over)
                Say(crewman, "bark.kedge.start");
        }

        /// <summary>The deckhand at the bow takes hold of it.</summary>
        internal void TakeAnchor()
        {
            if (At != Leg.Fetching)
                return;
            _swimmer = SwimTask?.AssignedCrewman;
            BeginCarry(Survey.StowPoint);
        }

        private void BeginCarry(Vector3 at)
        {
            At = Leg.Carrying;
            _ropeFrames = 0;
            _carriedAt = at;
            HoldAnchor();
        }

        /// <summary>Where the anchor is this frame, in the hands of <paramref name="holder"/> if it is to be gripped.</summary>
        internal void Carry(Vector3 world, KedgeSwimTask holder)
        {
            if (At != Leg.Carrying || _dropAt.HasValue)
                return;
            _carriedAt = world;
            if (holder != null)
                CrewNavigationCoordinator.Instance.HoldItemThisFrame(holder, Survey.Anchor.transform, Survey.Anchor.big);
        }

        // As when the Captain holds it: fixed where it is put, and passing through things.
        private void HoldAnchor()
        {
            float run = Vector3.Distance(Survey.BowPoint, _dropAt.HasValue ? FromShifting(_dropAt.Value) : _carriedAt);
            float rope = _dropAt.HasValue ? DropRope(FromShifting(_dropAt.Value)) : run + CarrySlack;
            Survey.Rope.currentLength = Mathf.Clamp(rope / Survey.Rope.maxLength, 0f, KedgeRules.UsableRopeShare);
            Survey.AnchorBody.isKinematic = true;
            Survey.AnchorBody.interpolation = RigidbodyInterpolation.None;
            if (Survey.AnchorCollider)
                Survey.AnchorCollider.isTrigger = true;
            // Not before the rope has let it.
            // Let go, it waits in their hands for the last of the rope.
            if (++_ropeFrames > FramesForTheRope || _dropAt.HasValue)
                PlaceAnchor(_carriedAt);
            else
                PlaceAnchor(Survey.StowPoint);
        }

        private void PlaceAnchor(Vector3 at)
        {
            Survey.Anchor.transform.position = at;
            Survey.AnchorBody.position = at;
            if (Survey.AnchorBody.isKinematic)
                return;
            Survey.AnchorBody.velocity = Vector3.zero;
            Survey.AnchorBody.angularVelocity = Vector3.zero;
        }

        private float DropRope(Vector3 at) =>
            KedgeRules.RopeToLetGo(KedgeSurvey.Flat(Survey.BowPoint, at), Survey.HeightOver(_depth), Survey.Rope.maxLength);

        /// <summary>The swimmer is as far out as the rope will go and still reach the ground.</summary>
        internal bool OutOfRope(Vector3 swimmer) =>
            KedgeSurvey.Flat(Survey.BowPoint, swimmer) >= KedgeRules.FurthestDistance(Survey.Rope.maxLength, Survey.HeightOver(_depth));

        /// <summary>The swimmer can go no further: they let go, unless she has drifted so near that it's no use hauling.</summary>
        internal void ReachedSpot(Vector3 swimmer, Crewman crewman)
        {
            float distance = KedgeSurvey.Flat(Survey.BowPoint, swimmer);
            if (distance < KedgeRules.NearestDistance(Survey.HeightOver(_depth)))
            {
                CrewDebugLog.Debug(LogPhase, "Only " + F(distance) + " m off at the spot: the anchor is brought back");
                CalledOff = true;
                Outcome = "too close to haul on";
                Refuse(crewman, "too_close");
                return;
            }
            LetGo(swimmer);
        }

        private void LetGo(Vector3 at)
        {
            at.y = _markerWaves != null ? _markerWaves.Height(at) : KedgeSurvey.SeaLevel();
            _dropAt = ToShifting(at);
            _ropeFrames = 0;
            Say(_swimmer, "bark.kedge.letgo", loud: true);
        }

        /// <summary>Without the swim: the anchor goes straight to the spot.</summary>
        internal void PutOut(Crewman crewman)
        {
            _swimmer = crewman;
            BeginCarry(Survey.StowPoint);
            LetGo(SpotWorld);
        }

        private void TickCarried()
        {
            if (!_dropAt.HasValue)
            {
                HoldAnchor();
                return;
            }
            // Held where it was until the rope has grown, then set down on the water and left to the game.
            HoldAnchor();
            if (_ropeFrames <= FramesForTheRope)
                return;
            Vector3 at = FromShifting(_dropAt.Value);
            _dropAt = null;
            GiveBack(at);
            At = Leg.Settling;
            _settledSince = Time.time;
            CrewDebugLog.Debug(LogPhase, "Anchor let go " + F(Distance) + " m off with " + F(Survey.RopeOut) + " m of rope");
        }

        // The game's own anchor again, from here.
        private void GiveBack(Vector3 at)
        {
            Survey.AnchorBody.isKinematic = false;
            if (Survey.AnchorCollider)
                Survey.AnchorCollider.isTrigger = false;
            PlaceAnchor(at);
        }

        /// <summary>The anchor back in its place at the bow: the kedge is over.</summary>
        internal void StowAnchor()
        {
            if (At != Leg.Carrying)
                return;
            End(Outcome ?? "called off");
        }

        /// <summary>The swim task has ended, whichever way.</summary>
        internal void SwimmerGone(KedgeSwimTask task)
        {
            if (task != SwimTask || Over)
                return;
            SwimTask = null;
            var result = task.Result;
            if (At == Leg.Fetching)
            {
                // Taken off to a rescue line, or gone off watch: the next deckhand goes. A withdrawn order ends it.
                if (result.HasValue && result.Value.Outcome == CrewTaskOutcome.Abandoned)
                    _repostSwim = true;
                else
                    End(result.HasValue ? result.Value.Reason ?? "called off" : "called off");
                return;
            }
            if (At != Leg.Carrying || _dropAt.HasValue)
                return;
            // Gone with the anchor in their hands: it drops where they were, or hangs at the bow again.
            if (task.InWater && !CalledOff)
                LetGo(task.SwimmerWorld);
            else
                End("the deckhand with the anchor is gone");
        }

        private bool _repostSwim;

        // ------------------------------------------------------------------ the haul (from the hand at the winch)

        internal void Man(KedgeHaulTask task)
        {
            if (Over || task != HaulTask)
                return;
            _hand = task;
            _pull.MaxPower = (task.AssignedCrewman != null ? task.AssignedCrewman.Strength : 3) * 5f;
            if (_saidSet || !Survey.Anchor.IsSet())
                return;
            _saidSet = true;
            Say(task.AssignedCrewman, "bark.kedge.set");
        }

        internal void Unman(KedgeHaulTask task)
        {
            if (_hand != task)
                return;
            _hand = null;
            StopWinch();
        }

        private void StopWinch()
        {
            var instructions = VirtualCrewManager.Instance?.crewWinchInstructions;
            if (instructions != null && Survey.Winch && instructions.TryGetValue(Survey.Winch, out var held) && held == _pull)
                instructions.Remove(Survey.Winch);
        }

        internal string HaulText =>
            At == Leg.Settling ? "waiting for the anchor to bite"
            : ManOverboardRescue.State != ManOverboardRescue.RescueState.Idle ? "holding on till the Captain is aboard"
            : Stalled ? "she won't come any closer (" + Distance.ToString("0") + " m)"
            : "hauling (" + Distance.ToString("0") + " m to the anchor)";

        internal double HaulProgress => _startDistance > 0f ? Mathf.Clamp01(1f - Distance / _startDistance) : 0.0;

        private void BeginHaul()
        {
            At = Leg.Hauling;
            _startDistance = _lastDistance = Distance;
            DestroyMarker();
            // A pilot would steer their old course against the haul. Let go alone isn't enough: the rudder swings hard over
            // and she sheers off. So the wheel is held amidships until it is over, or someone wants it.
            var pilot = Autopilot.Instance;
            if (pilot != null)
            {
                if (pilot.autopilotEngaged)
                    pilot.Disengage();
                if (!pilot.steeringWheel)
                    pilot.FindHelmComponents();
                _holdHelm = true;
            }
            CrewDebugLog.Debug(LogPhase, "Hauling from " + F(_startDistance) + " m; the anchor " + (Survey.Anchor.IsSet() ? "has set" : "has NOT set"));
        }

        private void TickHaul(float dt)
        {
            PostHaul();
            if (Over)
                return;
            float distance = Distance;
            float closing = dt > 0f ? (_lastDistance - distance) / dt : 0f;
            _lastDistance = distance;

            if (_holdHelm && !(Autopilot.Instance?.HoldAmidships() ?? false))
                _holdHelm = false;

            bool set = Survey.Anchor.IsSet();
            if (_wasSet && !set)
            {
                _letGoAt = distance;
                CrewDebugLog.Debug(LogPhase, "The anchor let go " + F(distance) + " m off, " + F(Survey.RopeOut) + " m of rope out");
            }
            else if (set)
                _letGoAt = null;
            _wasSet = set;

            if (_hand == null)
                return;
            // With the Captain in the water she isn't hauled about: the rope is held as it is till they are back aboard.
            if (ManOverboardRescue.State != ManOverboardRescue.RescueState.Idle)
            {
                StopWinch();
                return;
            }
            VirtualCrewManager.Instance.crewWinchInstructions[Survey.Winch] = _pull;
            if (_pull.IsAtTarget())
            {
                Home();
                return;
            }
            if (!set)
                return;

            float run = Vector3.Distance(Survey.BowPoint, Survey.Anchor.transform.position);
            // Her own speed toward the anchor: from one frame to the next the distance is too rough to judge by.
            Vector3 toward = Survey.Anchor.transform.position - Survey.BowPoint;
            toward.y = 0f;
            float speed = Vector3.Dot(Survey.Body.velocity, toward.normalized);
            TopSpeed = Mathf.Max(TopSpeed, speed);
            float eased = KedgeRules.EaseSurge(Survey.RopeOut, run, speed, Survey.Rope.maxLength);
            if (eased > Survey.RopeOut + 0.01f)
            {
                _easedOut += eased - Survey.RopeOut;
                Survey.Rope.currentLength = eased / Survey.Rope.maxLength;
            }

            switch (_strain.Update(dt, distance, run, Survey.RopeOut))
            {
                case KedgeHaulNews.Stalled:
                    CrewDebugLog.Debug(LogPhase, "Stalled " + F(distance) + " m off");
                    Say(_hand?.AssignedCrewman, "bark.kedge.stalled");
                    break;
                case KedgeHaulNews.StillStalled:
                    Say(_hand?.AssignedCrewman, "bark.kedge.stalled");
                    break;
                case KedgeHaulNews.Moving:
                    CrewDebugLog.Debug(LogPhase, "Coming again, " + F(distance) + " m off");
                    break;
            }

            if (Time.time >= _nextReport)
            {
                _nextReport = Time.time + ReportInterval;
                CrewDebugLog.Debug(LogPhase, "Hauling: " + F(distance) + " m off, run " + F(run) + " on " + F(Survey.RopeOut) + " m of rope, load "
                    + (Survey.Rope.currentResistance / 1000f).ToString("0.0") + " kN, " + F(speed) + " m/s (" + F(closing) + ")"
                    + (_easedOut > 0f ? ", " + F(_easedOut) + " m of rope let run as she came on" : "") + (Stalled ? ", stalled" : ""));
                _easedOut = 0f;
            }
        }

        private void Home()
        {
            var hand = _hand?.AssignedCrewman;
            float sure = KedgeRules.HoldDistance(Survey.HeightOver(_depth));
            if (!_everSet)
            {
                Say(hand, "bark.kedge.no_hold");
                End("the bottom didn't hold");
            }
            else if (_letGoAt.HasValue && _letGoAt.Value > sure + DraggedBy)
            {
                Say(hand, "bark.kedge.dragged");
                End("the anchor dragged");
            }
            else
            {
                Say(hand, "bark.kedge.home");
                End("home");
            }
        }

        private bool _everSet;

        // A hand at the winch, for as long as it lasts: whatever took the last one off it, the next comes when they can.
        private void PostHaul()
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board == null)
                return;
            if (HaulTask != null && HaulTask.Status == CrewTaskStatus.Finished)
            {
                var result = HaulTask.Result;
                HaulTask = null;
                if (result.HasValue && result.Value.Outcome == CrewTaskOutcome.Cancelled)
                {
                    // Struck off the work list, or the Captain wants the anchor for something else.
                    End(result.Value.Reason ?? "called off");
                    return;
                }
            }
            if (HaulTask == null)
                HaulTask = board.Submit(new KedgeHaulTask(this), _source);
            else
                StandAsideForTheLines(board);
        }

        // Mooring work ranks above the haul but never takes a hand off running work. With nobody else to do it, a haul that
        // may last for ever would keep the Captain from changing her lines, which is one way out of a stall.
        private void StandAsideForTheLines(TaskBoard board)
        {
            bool waiting = _hand != null && Time.time >= _asideUntil && board.Tasks.Any(t => t.Status == CrewTaskStatus.Open && !t.Cancelling && !t.AlreadyDone
                && (t is MooringTask || t is HeaveInTask h && h.Priority > KedgeHaulTask.PriorityHaul) && t.CanBeDoneBy(_hand.AssignedCrewman));
            if (!waiting)
            {
                _asideWanted = -1f;
                return;
            }
            if (_asideWanted < 0f)
                _asideWanted = Time.time;
            if (Time.time - _asideWanted < AsideAfter)
                return;
            _asideWanted = -1f;
            _asideUntil = Time.time + AsideInterval;
            CrewDebugLog.Debug(LogPhase, _hand.AssignedCrewman.Name + " leaves the winch for the lines; the rope is held");
            _hand.StandAside();
        }

        // ------------------------------------------------------------------ every frame

        protected override void OnFrame(double dtSeconds)
        {
            if (!Over)
                Update((float)dtSeconds);
        }

        /// <summary>Asked to stop from outside (the First Officer window, a mod): as by the Captain's word.</summary>
        protected override void OnStop(string why) => StopByOrder(why);

        /// <summary>Another game is being loaded: nothing of this one's is touched.</summary>
        protected override void OnDiscarded() => DestroyMarker();

        private void Update(float dt)
        {
            string gone = !Survey.Valid ? "the vessel is gone"
                : CrewBoatContextResolver.GetActiveTopBoat() != Survey.TopBoat ? "the Captain has another vessel"
                : GameState.currentlyLoading ? "loading"
                : GameState.recovering ? "she was recovered"
                : GameState.sleeping ? "the Captain is asleep"
                : GameState.currentShipyard != null ? "she's in the shipyard"
                : Survey.Anchor.held && !Carrying ? "the Captain has the anchor"
                : null;
            if (gone != null)
            {
                Abort(gone);
                return;
            }

            // Another mod holds the anchor (docs/CrewApi.md, Control holds): all stop, the anchor left to it.
            if (!_stoppedForHold && Api.CrewControls.BlockerFor(Api.ControlKey.Anchor, HoldSource) is Api.ControlHoldInfo hold)
            {
                _stoppedForHold = true;
                CrewDebugLog.Info(LogPhase, "Stopped: " + Api.CrewControls.Describe(hold) + ".");
                DropEverything(Api.CrewControls.Describe(hold));
                return;
            }

            if (_repostSwim)
            {
                _repostSwim = false;
                PostSwim();
            }
            // The Captain comes first: the anchor is let go wherever it has got to.
            if (Carrying && !_dropAt.HasValue && ManOverboardRescue.State != ManOverboardRescue.RescueState.Idle)
            {
                if (SwimTask != null && SwimTask.InWater)
                    LetGo(SwimTask.SwimmerWorld);
                else if (!CalledOff)
                    CallOff("man overboard");
            }

            _everSet |= AnchorIsOut && Survey.Anchor.IsSet();
            switch (At)
            {
                case Leg.Carrying:
                    TickCarried();
                    if (_endOnceDown != null && !Carrying)
                        End(_endOnceDown);
                    break;
                case Leg.Settling:
                    if (Survey.Anchor.IsSet() || Time.time - _settledSince >= SettleSeconds)
                        BeginHaul();
                    break;
                case Leg.Hauling:
                    TickHaul(dt);
                    break;
            }
            MoveMarker();
        }

        // ------------------------------------------------------------------ stopping

        /// <summary>
        /// The Captain calls it off. An anchor in hand comes back to the bow with the deckhand; one that is down stays there,
        /// an ordinary anchor again.
        /// </summary>
        internal void CallOff(string reason)
        {
            _stopping = true;
            if (Over || CalledOff)
                return;
            CrewDebugLog.Debug(LogPhase, "Stop (" + reason + ") while " + At);
            if (At == Leg.Carrying && !_dropAt.HasValue && SwimTask != null)
            {
                CalledOff = true;
                Outcome = reason;
                DestroyMarker();
                return;
            }
            End(reason);
        }

        /// <summary>Stopped by the Captain's own word: somebody answers.</summary>
        internal void StopByOrder(string why = "stopped by the Captain")
        {
            if (Over || CalledOff)
                return;
            Say(_hand?.AssignedCrewman ?? SwimTask?.AssignedCrewman, "bark.kedge.stopped", loud: SwimTask != null && SwimTask.InWater);
            CallOff(why);
        }

        /// <summary>All stop: an anchor in the water with the swimmer goes down where they are, and it's an ordinary anchor again.</summary>
        internal void DropEverything(string reason)
        {
            if (Carrying && !_dropAt.HasValue && SwimTask != null && SwimTask.InWater)
                LetGo(SwimTask.SwimmerWorld);
            if (Carrying && _dropAt.HasValue)
                _endOnceDown = reason;
            else
                CallOff(reason);
        }

        private string _endOnceDown;

        /// <summary>Ends it now: the anchor in hand back at the bow, the swimmer aboard.</summary>
        internal void Abort(string reason)
        {
            if (Over)
                return;
            var swim = SwimTask;
            End(reason);
            if (swim != null && swim.Status != CrewTaskStatus.Finished)
                swim.Abort(reason);
        }

        private void End(string outcome)
        {
            if (Over)
                return;
            bool carried = At == Leg.Carrying;
            At = Leg.Over;
            Outcome = outcome;
            StopWinch();
            DestroyMarker();
            if (_holdHelm)
                Autopilot.Instance?.ReleaseWheel();
            _holdHelm = false;
            if (carried && Survey.Valid)
            {
                GiveBack(Survey.StowPoint);
                Survey.Rope.ResetAnchor();
            }
            var board = VirtualCrewManager.Instance?.Tasks;
            if (board != null)
            {
                if (HaulTask != null && HaulTask.Status != CrewTaskStatus.Finished)
                    board.Cancel(HaulTask, outcome);
                // Not yet at the bow, there is nothing to bring back; from the water they come aboard by themselves.
                if (SwimTask != null && SwimTask.At == KedgeSwimTask.Step.ToBow && SwimTask.Status != CrewTaskStatus.Finished)
                    board.Cancel(SwimTask, outcome);
            }
            CrewDebugLog.Info(LogPhase, "Kedging over: " + outcome + (Survey.Valid ? "; " + F(Distance) + " m from the anchor, "
                + F(Survey.RopeOut) + " m of rope out" + (Survey.Anchor.IsSet() ? ", set" : "") + ", top speed " + F(TopSpeed) + " m/s" : ""));
            // The operation ends with it: its hold on the anchor goes.
            if (_stopping)
                StopNow(outcome);
            else
                Finish(outcome);
        }

        /// <summary>Harness: where it stands, in one line.</summary>
        internal string Describe() =>
            At + (CalledOff ? " (called off)" : "") + (SwimTask != null ? ", swimmer " + SwimTask.Status + "/" + SwimTask.At : "")
            + (HaulTask != null ? ", haul " + HaulTask.Status : "") + (Stalled ? ", stalled" : "")
            + (Survey.Valid ? ", " + F(Distance) + " m, rope " + F(Survey.RopeOut) + " m" : "") + (Outcome != null ? ": " + Outcome : "");

        // ------------------------------------------------------------------ what the crew say

        /// <summary>The line for an order that can't be carried out, by whoever is at hand.</summary>
        internal static void Refuse(Crewman speaker, string reason)
        {
            var mgr = VirtualCrewManager.Instance;
            speaker = speaker ?? mgr?.Crew.FirstOrDefault(c => mgr.IsDeckhandCapable(c) && !(c.CurrentTask?.IsRest ?? false));
            if (speaker != null)
                ChatterSystem.TrySay(speaker, "fail.kedge", new LineContext().Set("reason", reason), 1, null, 0, force: true);
        }

        private static void Say(Crewman crewman, string key, bool loud = false)
        {
            if (crewman == null)
                return;
            string said = ChatterSystem.TrySay(crewman, key, new LineContext(), 1, null, 0, force: true, loud: loud);
            CrewDebugLog.Debug(LogPhase, crewman.Name + " [" + key + "]: " + said);
        }

        // ------------------------------------------------------------------ the marker

        // A ring on the water at the spot until the anchor is down: from the deck, a degree of view is ten metres out there.
        private void MakeMarker()
        {
            const int points = 32;
            _markerWaves = new WaveSampler();
            _marker = new GameObject("VC_KedgeMarker");
            var line = _marker.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.loop = true;
            line.positionCount = points;
            line.widthMultiplier = 0.12f;
            line.material = new Material(Shader.Find("Sprites/Default"));
            line.startColor = line.endColor = new Color(1f, 0.8f, 0.3f, 0.9f);
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            for (int i = 0; i < points; i++)
            {
                float a = i * 2f * Mathf.PI / points;
                line.SetPosition(i, new Vector3(Mathf.Cos(a) * 1.2f, 0f, Mathf.Sin(a) * 1.2f));
            }
            MoveMarker();
        }

        private void MoveMarker()
        {
            if (!_marker)
                return;
            Vector3 at = SpotWorld;
            at.y = _markerWaves.Height(at) + 0.15f;
            _marker.transform.position = at;
        }

        private void DestroyMarker()
        {
            if (!_marker)
                return;
            var line = _marker.GetComponent<LineRenderer>();
            if (line)
                Object.Destroy(line.material);
            Object.Destroy(_marker);
            _marker = null;
        }
    }
}
