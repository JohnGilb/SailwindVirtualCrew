using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// A place to work (docs/CrewApi.md, Stations): where to stand, which way to face, and what the hands go to.
    /// Step D adds providers, saved custom spots and the Workstation Customizer; these are the plain kinds.
    /// </summary>
    public sealed class CrewStationRef
    {
        private const float NearDistance = 0.8f;
        private const float NavSearch = 2.5f;

        private readonly Vector3[] _standOffsets;
        private readonly Vector3 _faceLocal;
        private Vector3[] _placeFaces;
        private string[] _placeNames;
        private bool[] _placeOptional;
        private readonly bool _near;

        private readonly Transform _anchor;
        private readonly bool _keyed;
        private bool _captain;

        private CrewStationRef(string key, Transform anchor, Vector3[] standOffsets, Vector3 faceLocal, bool near, bool randomDeck, bool lowestDeck, bool keyed = false)
        {
            Key = key;
            _anchor = anchor;
            _keyed = keyed;
            _standOffsets = standOffsets;
            _faceLocal = faceLocal;
            _near = near;
            IsRandomDeckSpot = randomDeck;
            LowestDeck = lowestDeck;
            HadAnchor = anchor;
        }

        /// <summary>
        /// Two tasks with the same key never run at once (a claim). Null: no claim. Mods prefix theirs: "dw.gun@3.1,0.4".
        /// </summary>
        public string Key { get; }
        /// <summary>The object worked at; the stand point follows it. Null for a random deck spot (or a keyed station not on this boat).</summary>
        public Transform Anchor
        {
            get
            {
                if (!_keyed) return _anchor;
                var nav = CrewNavigationCoordinator.Instance;
                return nav != null && nav.TryResolveKeyedStation(Key, 0, out _, out _, out var anchor, out _) ? anchor : null;
            }
        }

        /// <summary>A station from the boat's station list by key (<see cref="CrewStations.Get"/>).</summary>
        public bool IsKeyed => _keyed;
        /// <summary>Stand points of its own, one per place (not a spot near an object or on deck).</summary>
        internal bool HasOwnPlaces => _keyed || _standOffsets != null;
        /// <summary>A fresh spot on deck each time someone walks here.</summary>
        public bool IsRandomDeckSpot { get; }
        /// <summary>With <see cref="IsRandomDeckSpot"/>: only on the boat's lowest floor (the hold).</summary>
        public bool LowestDeck { get; }

        /// <summary>The anchor was destroyed (a gun picked up), or a keyed station is no longer given: tasks on it end as abandoned.</summary>
        public bool IsGone
        {
            get
            {
                if (!_keyed) return HadAnchor && !_anchor;
                var nav = CrewNavigationCoordinator.Instance;
                bool gone = false;
                if (nav != null) nav.TryResolveKeyedStation(Key, 0, out _, out _, out _, out gone);
                return gone;
            }
        }
        private bool HadAnchor { get; }

        /// <summary>
        /// Stand at <paramref name="standOffsets"/> (anchor-local, one per team slot) facing
        /// <paramref name="faceTowardLocal"/> (anchor-local).
        /// </summary>
        public static CrewStationRef At(Transform anchor, Vector3[] standOffsets, Vector3 faceTowardLocal, string key = null)
        {
            if (!anchor) throw new ArgumentNullException(nameof(anchor));
            if (standOffsets == null || standOffsets.Length == 0) throw new ArgumentException("give at least one stand offset", nameof(standOffsets));
            return new CrewStationRef(key, anchor, standOffsets.ToArray(), faceTowardLocal, false, false, false);
        }

        /// <summary>
        /// Named team places at <paramref name="anchor"/> (docs/CrewApi.md, Teams and moving guns): the first is the
        /// lead's. Stages name them in <see cref="WorkStage.Slot"/> and <see cref="SlotWork.Slot"/>.
        /// </summary>
        public static CrewStationRef At(Transform anchor, StationSlot[] slots, string key = null)
        {
            if (!anchor) throw new ArgumentNullException(nameof(anchor));
            string problem = StationSlot.Check(slots);
            if (problem != null) throw new ArgumentException(problem, nameof(slots));
            return new CrewStationRef(key, anchor, slots.Select(s => s.Offset).ToArray(), slots[0].FaceTowardLocal, false, false, false)
            {
                _placeFaces = slots.Select(s => s.FaceTowardLocal).ToArray(),
                _placeNames = slots.Select(s => s.Name).ToArray(),
                _placeOptional = slots.Select(s => s.Optional).ToArray(),
            };
        }

        /// <summary>One stand point, facing the anchor's origin.</summary>
        public static CrewStationRef At(Transform anchor, Vector3 standOffset, string key = null) =>
            At(anchor, new[] { standOffset }, Vector3.zero, key);

        /// <summary>Within arm's reach of <paramref name="target"/>, wherever there's deck to stand on, facing it.</summary>
        public static CrewStationRef Near(Transform target, string key = null)
        {
            if (!target) throw new ArgumentNullException(nameof(target));
            return new CrewStationRef(key, target, null, Vector3.zero, true, false, false);
        }

        /// <summary>A station from the boat's list by its key; see <see cref="CrewStations.Get"/>.</summary>
        internal static CrewStationRef Keyed(string key)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("give the station's key", nameof(key));
            return new CrewStationRef(key, null, null, Vector3.zero, false, false, false, keyed: true);
        }

        /// <summary>Somewhere on deck, a different spot each time: roaming work like caulking or sweeping.</summary>
        public static CrewStationRef RandomDeckSpot(bool lowestDeck = false) =>
            new CrewStationRef(null, null, null, Vector3.zero, false, true, lowestDeck);

        /// <summary>Beside the Captain (the player), where they stand as the walk there begins: to bring them something.</summary>
        public static CrewStationRef Captain() =>
            new CrewStationRef(null, null, null, Vector3.zero, false, false, false) { _captain = true };

        public override string ToString() =>
            _captain ? "the Captain" : Key ?? (IsRandomDeckSpot ? (LowestDeck ? "random spot in the hold" : "random deck spot") : _anchor ? _anchor.name : "gone");

        /// <summary>
        /// The team places here: named (null names: numbered) and how many. <paramref name="crew"/> sizes the places of
        /// stations that have none of their own (near an object, a deck spot), where each man gets his own.
        /// </summary>
        internal void GetPlaces(int crew, out string[] names, out bool[] optional)
        {
            names = null;
            optional = null;
            int count;
            if (_keyed)
            {
                var nav = CrewNavigationCoordinator.Instance;
                if (nav == null || !nav.TryGetKeyedStationPlaces(Key, out names, out optional, out count))
                    count = Math.Max(1, crew);
            }
            else if (_placeNames != null)
            {
                names = _placeNames;
                optional = _placeOptional;
                count = names.Length;
            }
            else
            {
                count = _standOffsets != null ? _standOffsets.Length : Math.Max(1, crew);
            }
            if (names == null)
                names = Enumerable.Range(0, count).Select(i => i.ToString()).ToArray();
        }

        /// <summary>Boat-local stand point and facing for team slot <paramref name="slot"/>.</summary>
        internal bool TryResolve(int slot, out Vector3 standLocal, out Quaternion rotationLocal)
        {
            standLocal = Vector3.zero;
            rotationLocal = Quaternion.identity;
            var nav = CrewNavigationCoordinator.Instance;
            if (_keyed)
                return nav != null && nav.TryResolveKeyedStation(Key, slot, out standLocal, out rotationLocal, out _, out _);
            if (_captain)
                return StewardRequestNavigation.TryGetNearPlayerLocalPose(out standLocal, out rotationLocal);
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            var Anchor = _anchor;
            if (!boat || nav == null || !Anchor || IsRandomDeckSpot)
                return false;

            Vector3 faceLocal = boat.InverseTransformPoint(Anchor.TransformPoint(_faceLocal));
            if (_near)
            {
                Vector3 anchorLocal = boat.InverseTransformPoint(Anchor.position);
                Vector3 inboard = -anchorLocal;
                inboard.y = 0f;
                inboard = inboard.sqrMagnitude < 0.001f ? Vector3.back : inboard.normalized;
                Vector3 side = Vector3.Cross(Vector3.up, inboard);
                // Team slots stand side by side along the inboard side.
                float along = slot == 0 ? 0f : ((slot + 1) / 2) * 0.7f * (slot % 2 == 1 ? 1f : -1f);
                Vector3[] candidates =
                {
                    anchorLocal + inboard * NearDistance + side * along,
                    anchorLocal - inboard * NearDistance + side * along,
                    anchorLocal + side * (NearDistance + Math.Abs(along)),
                    anchorLocal - side * (NearDistance + Math.Abs(along)),
                    anchorLocal,
                };
                foreach (var c in candidates)
                    if (nav.TryProjectLocalToNavMeshQuiet(c, NavSearch, out standLocal))
                        return Face(standLocal, faceLocal, out rotationLocal);
                return false;
            }

            int place = slot % _standOffsets.Length;
            Vector3 wanted = boat.InverseTransformPoint(Anchor.TransformPoint(_standOffsets[place]));
            if (!nav.TryProjectLocalToNavMeshQuiet(wanted, NavSearch, out standLocal))
                return false;
            if (_placeFaces != null)
                faceLocal = boat.InverseTransformPoint(Anchor.TransformPoint(_placeFaces[place]));
            return Face(standLocal, faceLocal, out rotationLocal);
        }

        private static bool Face(Vector3 from, Vector3 toward, out Quaternion rotation)
        {
            Vector3 look = toward - from;
            look.y = 0f;
            rotation = look.sqrMagnitude >= 0.001f ? Quaternion.LookRotation(look.normalized, Vector3.up) : Quaternion.identity;
            return true;
        }
    }

    /// <summary>One piece of a <see cref="StationTask"/>'s work (docs/CrewApi.md, Tasks).</summary>
    public sealed class WorkStage
    {
        /// <summary>Work Requests status text and the trace: "sponging", "loading powder".</summary>
        public string Label;
        /// <summary>Base time once at the station, before the stat curve. Zero: the action runs on arrival. Ignored with <see cref="Until"/>.</summary>
        public GameSeconds Duration;
        public CrewPose Pose = CrewPose.Work;
        /// <summary>Walk here first. Null: stay where the last stage left the crew.</summary>
        public CrewStationRef MoveTo;
        /// <summary>
        /// Walk to this item first and pick up a copy of it (the original stays put; the mod decides what is used up).
        /// The copy stays in hand until a later stage holds something else or <see cref="DropHeld"/>.
        /// </summary>
        public GameObject Fetch;
        /// <summary>A copy of this is held from the start of the stage. Null: keep whatever is in hand.</summary>
        public GameObject HeldPrefab;
        /// <summary>Put away whatever is held at the start of the stage.</summary>
        public bool DropHeld;
        /// <summary>The game-side effect, at the end of the stage. May call <see cref="WorkContext.Fail"/> or Complete.</summary>
        public Action<WorkContext> OnDone;
        /// <summary>This stage's own curve, in place of the task's <see cref="StationTask.Speed"/>.</summary>
        public StatCurve Speed;

        /// <summary>
        /// The stage ends when this is true (the gun bears, it has run out), not after <see cref="Duration"/>. Asked once
        /// a second, as the board ticks, from when the crew are in place.
        /// </summary>
        /// <remarks>Cost: called once a second while the stage runs. Keep it to a few field reads and comparisons.</remarks>
        public Func<bool> Until;
        /// <summary>With <see cref="Until"/>: give up after this much play time. Null: wait as long as it takes.</summary>
        public RealSeconds? Timeout;
        /// <summary>
        /// Called when <see cref="Timeout"/> passes first (<see cref="WorkContext.TimedOut"/> is true); the next stage
        /// then runs unless it calls Fail or Complete. Without it, a timeout fails the task: "timed out".
        /// </summary>
        public Action<WorkContext> OnTimeout;

        /// <summary>
        /// Only the man in this place of the station's team does the stage (and walks, fetches and holds for it); the
        /// others stand by where they are. A place nobody took is covered by the lead, who walks there first.
        /// </summary>
        public string Slot;
        /// <summary>What each place does during the stage. Places left out use the stage's own values.</summary>
        public SlotWork[] Team;
        /// <summary>What the hands go to. Null: the station's anchor.</summary>
        public Transform HandsOn;
        /// <summary>Face the station while walking to it, rather than the way he walks: a step or two back from a gun.</summary>
        public bool KeepFacing;
        /// <summary>
        /// Keep each man's place as the anchor moves or turns during the stage (a swivel gun, running out a carriage):
        /// the anchor leads and he follows at up to a walk, stopping at the edge of the deck.
        /// </summary>
        /// <remarks>Cost: per frame, per man at work: one NavMesh query.</remarks>
        public bool StayWithAnchor;
        /// <summary>
        /// A pose registered with <see cref="CrewFigures.RegisterPose"/>, shown in place of <see cref="Pose"/>. Not
        /// registered, or no Player Model: <see cref="Pose"/> is shown.
        /// </summary>
        public string PoseId;
        /// <summary>
        /// Where his head turns during the stage (a world point; null: straight ahead), within a neck's reach. Needs
        /// Player Model.
        /// </summary>
        /// <remarks>Cost: called every frame, per man at work. Return a point you already have.</remarks>
        public Func<Vector3?> LookAt;
        /// <summary>
        /// An aiming stage (hand weapons): he turns to the target and presents, and the stage ends when he has held his
        /// aim or given up (<see cref="WorkContext.Aim"/>). Duration and Until are ignored. See <see cref="Aim"/>.
        /// </summary>
        public AimSpec Aiming;

        public static WorkStage Work(string label, double seconds, CrewPose pose = CrewPose.Work, Action<WorkContext> onDone = null) =>
            new WorkStage { Label = label, Duration = new GameSeconds(seconds), Pose = pose, OnDone = onDone };

        public static WorkStage Walk(string label, CrewStationRef to) =>
            new WorkStage { Label = label, MoveTo = to, Pose = CrewPose.Stand };

        public static WorkStage FetchItem(string label, GameObject item) =>
            new WorkStage { Label = label, Fetch = item, Pose = CrewPose.Carry };

        /// <summary>A stage that lasts until <paramref name="until"/> is true, or fails the task after <paramref name="timeoutSeconds"/> of play time.</summary>
        public static WorkStage WaitUntil(string label, Func<bool> until, double timeoutSeconds, CrewPose pose = CrewPose.Work, Action<WorkContext> onDone = null) =>
            new WorkStage { Label = label, Until = until ?? throw new ArgumentNullException(nameof(until)), Timeout = new RealSeconds(timeoutSeconds), Pose = pose, OnDone = onDone };

        /// <summary>
        /// A stage that aims at <paramref name="target"/> (a world point, asked every frame; null while it is lost):
        /// he turns toward it, up to <paramref name="arcDegrees"/> either side of the station's facing, presents the
        /// weapon (<paramref name="poseId"/>: <see cref="CrewFigures.MusketPoseId"/> or <see cref="CrewFigures.PistolPoseId"/>),
        /// and the stage ends once he has been within <paramref name="toleranceDegrees"/> for
        /// <paramref name="holdSeconds"/>, or after <paramref name="giveUpSeconds"/>. Fire in <paramref name="onDone"/>
        /// when <see cref="WorkContext.Aim"/> is <see cref="AimResult.OnAim"/>; spread, the shot and its effects are yours.
        /// </summary>
        public static WorkStage Aim(string label, Func<Vector3?> target, float toleranceDegrees = 3f, float arcDegrees = 60f,
            double holdSeconds = 0.6, double giveUpSeconds = 10, string poseId = CrewFigures.MusketPoseId, Action<WorkContext> onDone = null) =>
            new WorkStage
            {
                Label = label,
                Pose = CrewPose.Stand,
                PoseId = poseId,
                OnDone = onDone,
                Aiming = new AimSpec
                {
                    Target = target ?? throw new ArgumentNullException(nameof(target)),
                    ToleranceDegrees = toleranceDegrees,
                    ArcDegrees = arcDegrees,
                    HoldSeconds = new RealSeconds(holdSeconds),
                    GiveUpSeconds = new RealSeconds(giveUpSeconds),
                },
            };

        public override string ToString() => Label ?? "stage";
    }

    /// <summary>How an aiming stage aims (<see cref="WorkStage.Aiming"/>, <see cref="WorkStage.Aim"/>).</summary>
    public sealed class AimSpec
    {
        /// <summary>
        /// The world point to aim at, asked every frame (lead a moving target here); null while it is lost. The held
        /// item is placed with its origin at the right hand and its +z along the aim, so put the muzzle on +z.
        /// </summary>
        /// <remarks>Cost: called every frame while the stage runs (once a frame, whatever the team's size). Return a
        /// point you already have.</remarks>
        public Func<Vector3?> Target;
        /// <summary>How close counts as on aim, in degrees of turn.</summary>
        public float ToleranceDegrees = 3f;
        /// <summary>How far he may turn from the station's facing, either side.</summary>
        public float ArcDegrees = 60f;
        /// <summary>How long he must stay on aim.</summary>
        public RealSeconds HoldSeconds = new RealSeconds(0.6);
        /// <summary>When he gives up, from the start of the stage.</summary>
        public RealSeconds GiveUpSeconds = new RealSeconds(10);
    }

    /// <summary>What one place of a station's team does during a stage (<see cref="WorkStage.Team"/>).</summary>
    public sealed class SlotWork
    {
        /// <summary>The place's name, as in <see cref="StationSlot.Name"/>.</summary>
        public string Slot;
        /// <summary>Null: the stage's pose.</summary>
        public CrewPose? Pose;
        /// <summary>Null: the stage's held item (or whatever is in hand).</summary>
        public GameObject HeldPrefab;
        /// <summary>Null: the stage's <see cref="WorkStage.HandsOn"/>, or the station's anchor.</summary>
        public Transform HandsOn;
        /// <summary>Null: the stage's <see cref="WorkStage.PoseId"/>.</summary>
        public string PoseId;

        public SlotWork() { }

        public SlotWork(string slot, CrewPose? pose = null, GameObject heldPrefab = null, Transform handsOn = null)
        {
            Slot = slot;
            Pose = pose;
            HeldPrefab = heldPrefab;
            HandsOn = handsOn;
        }

        public override string ToString() => Slot + (Pose.HasValue ? " " + Pose.Value : "");
    }

    /// <summary>What a stage's action can see and do.</summary>
    public sealed class WorkContext
    {
        private readonly AimResult?[] _aims;

        internal WorkContext(StationTask task, WorkStage stage, int index, bool timedOut = false, double waited = 0, AimResult?[] aims = null)
        {
            Task = task;
            Stage = stage;
            StageIndex = index;
            TimedOut = timedOut;
            WaitedSeconds = waited;
            _aims = aims;
        }

        public StationTask Task { get; }
        public WorkStage Stage { get; }
        /// <summary>0 for the first stage.</summary>
        public int StageIndex { get; }
        /// <summary>The crew doing it, slot 0 first.</summary>
        public IReadOnlyList<ICrewMember> Crew => Task.Assigned;
        /// <summary>How many are at work: fewer than the station has places when the team is short.</summary>
        public int CrewAtWork => Task.Assigned.Count;
        /// <summary>In <see cref="WorkStage.OnTimeout"/>: the stage's <see cref="WorkStage.Until"/> never came true.</summary>
        public bool TimedOut { get; }
        /// <summary>Play seconds a stage with <see cref="WorkStage.Until"/> waited.</summary>
        public double WaitedSeconds { get; }

        /// <summary>
        /// After an aiming stage: how it ended for the first man who aimed (on aim, gave up, lost). Null for other stages.
        /// </summary>
        public AimResult? Aim
        {
            get
            {
                if (_aims != null)
                    foreach (var a in _aims)
                        if (a.HasValue)
                            return a;
                return null;
            }
        }

        /// <summary>After an aiming stage: how it ended for this man; null if he didn't aim.</summary>
        public AimResult? AimOf(ICrewMember member)
        {
            if (_aims == null)
                return null;
            for (int i = 0; i < Crew.Count && i < _aims.Length; i++)
                if (ReferenceEquals(Crew[i], member))
                    return _aims[i];
            return null;
        }

        /// <summary>The item in this man's hands (a copy made for the task), to find its muzzle; null when empty.</summary>
        public Transform HeldItem(ICrewMember member) =>
            member is Crewman c ? CrewNavigationCoordinator.Instance?.HeldItemOf(c, Task) : null;

        /// <summary>The man in this place, or null when nobody took it (the lead covers it).</summary>
        public ICrewMember At(string place) => Task.CrewAtPlace(place);
        /// <summary>The name of the place this man took, or null if he isn't on the team.</summary>
        public string PlaceOf(ICrewMember member) => Task.PlaceNameOf(member);

        /// <summary>The work can't go on ("no shot aboard"): the task ends as failed.</summary>
        public void Fail(string reason) => Task.FailFromStage(reason);
        /// <summary>Done early: the task completes and no further stage runs.</summary>
        public void Complete() => Task.CompleteFromStage();
    }

    /// <summary>
    /// "Go there, take this pose, hold this, work in stages" (docs/CrewApi.md, Tasks). The crew walk to
    /// <see cref="Station"/>, then the <see cref="Stages"/> run in order; the task completes after the last one.
    /// Stages are read lazily, so an endless generator is fine for open-ended work (stop with Complete).
    /// </summary>
    /// <remarks>
    /// Teams: override <see cref="CrewTask.CrewNeeded"/> (the fewest that will do) and <see cref="CrewTask.CrewWanted"/>
    /// (the full team). At a station with named places (<see cref="StationSlot"/>) the team fills required places
    /// first, then optional ones in order.
    /// </remarks>
    public abstract class StationTask : CrewTask
    {
        /// <summary>A walk that hasn't arrived by then goes on as if it had (the movement code may teleport).</summary>
        private const double WalkTimeoutSeconds = 30;
        /// <summary>Following a moving anchor: no faster than a brisk walk, so recoil can't drag a man along.</summary>
        internal const float FollowSpeed = 1.4f;
        /// <summary>Moves smaller than this are ignored, so the feet don't jitter.</summary>
        internal const float FollowDeadband = 0.03f;
        /// <summary>A followed point further than this from the deck is off its edge: he stops.</summary>
        private const float FollowEdge = 0.2f;
        /// <summary>A followed point this much higher or lower than where he stands is another deck: he stops.</summary>
        private const float FollowStepUp = 0.3f;

        private enum Phase { NotStarted, Walking, Working, Done }

        private readonly List<object> _owners = new List<object>();
        private IEnumerator<WorkStage> _stages;
        private WorkStage _stage;
        private int _stageIndex = -1;
        private Phase _phase;
        private CrewStationRef _at;
        private bool _arrivedOnce;
        private bool _concrete;
        private double _walkElapsed, _walkTimeout;
        private double _elapsed, _duration;
        private StageWait _wait;
        private double _lastReal;

        private TeamPlaces _places;
        private bool[] _walking = new bool[0];
        private int[] _standingAt = new int[0];
        private CrewStationRef[] _standingRef = new CrewStationRef[0];
        private GameObject[] _held = new GameObject[0];
        private CustomPoseRequest[] _poses = new CustomPoseRequest[0];
        private Follow[] _follow;
        // An aiming stage under way: each man's aim (null when he isn't aiming), where he stands and which way the
        // station faced him when it began (boat-local).
        private AimTracker[] _aims;
        private Vector3[] _aimLocal;
        private Quaternion[] _aimFacing;
        private readonly HashSet<string> _warned = new HashSet<string>();

        protected StationTask(CrewStationRef station)
        {
            Station = station ?? throw new ArgumentNullException(nameof(station));
        }

        public CrewStationRef Station { get; }

        /// <summary>The stages, run in order once the crew arrive. Read once, lazily.</summary>
        protected abstract IEnumerable<WorkStage> Stages { get; }

        /// <summary>How the crew's stats change each stage's time. Null: stats don't matter.</summary>
        protected virtual StatCurve Speed => null;

        /// <summary>Who can do it. By default anyone who takes deckhand work.</summary>
        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && VirtualCrewManager.Instance != null && VirtualCrewManager.Instance.IsDeckhandCapable(c);

        public override IEnumerable<object> Claims =>
            Station.Key != null ? new object[] { "station:" + Station.Key } : Array.Empty<object>();

        /// <summary>Walking distance to the station; the nearest crewman goes.</summary>
        public override double EstimateCost(ICrewMember member, int slot)
        {
            if (!(member is Crewman c) || Station.IsRandomDeckSpot)
                return 0;
            if (!Station.TryResolve(slot, out var stand, out _))
                return double.MaxValue;
            return CrewNavigationCoordinator.Instance.EstimateDistanceToLocalPosition(c, stand);
        }

        public override double EstimateCost(ICrewMember member) => EstimateCost(member, 0);

        public override string StatusText =>
            _phase == Phase.Walking
                ? (_stage != null && (_stage.Fetch || _stage.MoveTo != null || _stage.Slot != null) ? _stage.Label ?? "walking" : _arrivedOnce ? "walking" : null)
            : _phase == Phase.Working ? _stage?.Label
            : null;

        public override double? Progress =>
            _phase == Phase.Working ? (_aims != null ? AimProgress() : _wait != null ? _wait.Progress : _duration <= 0 ? 1.0 : Math.Min(1.0, _elapsed / _duration))
            : _phase == Phase.Walking && _concrete && _owners.Count > 0
                ? 1.0 - CrewNavigationCoordinator.Instance.GetPositioningProgress(FirstWalker()) / 100.0
            : (double?)null;

        /// <summary>The stage running now (null before the first and after the last).</summary>
        public WorkStage CurrentStage => _phase == Phase.Working || _phase == Phase.Walking ? _stage : null;

        /// <summary>Called each board tick once the crew have first arrived, walking or working: continuous effects.</summary>
        protected virtual void OnWorking(GameSeconds dt) { }

        protected override void OnBegin()
        {
            _owners.Clear();
            int n = Assigned.Count;
            for (int i = 0; i < n; i++)
                _owners.Add(i == 0 ? (object)this : new SlotOwner(this, i));
            Station.GetPlaces(n, out var names, out var optional);
            _places = TeamPlaces.Fill(names, optional, n);
            _walking = new bool[n];
            _standingAt = Enumerable.Repeat(-1, n).ToArray();
            _standingRef = new CrewStationRef[n];
            _held = new GameObject[n];
            _poses = new CustomPoseRequest[n];
            _stages = Stages?.GetEnumerator();
            WalkTo(Station, null);
        }

        protected override void OnTick(double dtSeconds)
        {
            if (Station.IsGone || (_at != null && _at.IsGone))
            {
                Finish(CrewTaskResult.Abandoned("station gone"));
                return;
            }

            if (_arrivedOnce)
            {
                OnWorking(new GameSeconds(dtSeconds));
                if (Status == CrewTaskStatus.Finished)
                    return;
            }

            if (_phase == Phase.Walking)
            {
                _walkElapsed += dtSeconds;
                if (!Arrived() && _walkElapsed < _walkTimeout)
                    return;
                Arrive();
                if (Status == CrewTaskStatus.Finished)
                    return;
            }

            if (_phase == Phase.Working)
            {
                if (_aims != null)
                    return;   // every frame (OnFrame)
                if (_wait != null)
                {
                    TickWait();
                    return;
                }
                _elapsed += dtSeconds;
                if (_elapsed < _duration)
                    return;
                EndStage();
            }
        }

        /// <summary>Every frame while the task runs; station tasks use <see cref="OnEachFrame"/>.</summary>
        protected sealed override void OnFrame(double dtSeconds)
        {
            if (_follow != null && _phase == Phase.Working)
                TickFollow((float)dtSeconds);
            if (_aims != null && _phase == Phase.Working)
            {
                TickAim(dtSeconds);
                if (Status == CrewTaskStatus.Finished)
                    return;
            }
            OnEachFrame(dtSeconds);
        }

        /// <summary>Every frame while Positioning or Working: only what must follow the frame.</summary>
        /// <remarks>Cost: every frame, for every running task of this kind. Put the rest in <see cref="OnWorking"/>.</remarks>
        protected virtual void OnEachFrame(double dtSeconds) { }

        protected override void OnFinished()
        {
            EndFollow();
            EndAim();
            _phase = Phase.Done;
            var nav = CrewNavigationCoordinator.Instance;
            foreach (var owner in _owners)
                nav?.Cancel(owner);
            foreach (var c in Assigned.OfType<Crewman>())
                nav?.ReleaseTemporaryItem(c, this);
            _stages?.Dispose();
        }

        internal void FailFromStage(string reason)
        {
            if (Status != CrewTaskStatus.Finished)
                Fail(reason);
        }

        internal void CompleteFromStage()
        {
            if (Status != CrewTaskStatus.Finished)
                Complete();
        }

        internal ICrewMember CrewAtPlace(string place)
        {
            if (_places == null)
                return null;
            int at = _places.CrewAt(_places.IndexOf(place));
            return at >= 0 && at < Assigned.Count ? Assigned[at] : null;
        }

        internal string PlaceNameOf(ICrewMember member)
        {
            if (_places == null)
                return null;
            for (int i = 0; i < Assigned.Count && i < _places.CrewCount; i++)
                if (ReferenceEquals(Assigned[i], member))
                    return _places.NameOf(_places.PlaceOf(i));
            return null;
        }

        // ------------------------------------------------------------------ stages

        private void NextStage()
        {
            while (Status != CrewTaskStatus.Finished)
            {
                WorkStage next;
                try
                {
                    next = _stages != null && _stages.MoveNext() ? _stages.Current : null;
                }
                catch (Exception ex)
                {
                    Report(ex);
                    Fail("mod error reading stages");
                    return;
                }
                if (next == null)
                {
                    _stage = null;
                    Complete();
                    return;
                }

                _stage = next;
                _stageIndex++;
                CheckNames(next);
                for (int i = 0; i < _owners.Count; i++)
                {
                    var work = WorkFor(i, next);
                    if (!work.Active)
                        continue;
                    if (next.DropHeld)
                        Hold(i, null);
                    if (work.Held)
                        Hold(i, work.Held);
                }

                if (next.Fetch)
                {
                    WalkTo(CrewStationRef.Near(next.Fetch.transform), next);
                    return;
                }
                if (next.MoveTo != null)
                {
                    WalkTo(next.MoveTo, next);
                    return;
                }
                // A place's stage with nobody there: the lead goes to stand where that man would.
                int place = SlotPlace(next);
                if (place >= 0 && _at != null && _at.HasOwnPlaces)
                {
                    int doer = _places.DoerOf(place);
                    if (doer >= 0 && (_standingAt[doer] != place || _standingRef[doer] != _at))
                    {
                        WalkTo(_at, next);
                        return;
                    }
                }
                StartStageWork();
                if (_phase == Phase.Working)
                    return;   // a zero-length stage ran its action at once: carry on to the next
            }
        }

        private void StartStageWork()
        {
            _phase = Phase.Working;
            _elapsed = 0;
            _wait = _stage.Until != null ? new StageWait(_stage.Timeout?.Value) : null;
            _lastReal = RealSeconds.Now.Value;
            _duration = _wait != null ? 0 : ScaledDuration(_stage);
            ApplyBodies(_stage);
            if (_stage.StayWithAnchor)
                BeginFollow();
            if (_stage.Aiming != null)
            {
                _wait = null;
                BeginAim();
                if (_aims != null)
                    return;
            }
            if (_wait == null && _duration <= 0)
                EndStage();
        }

        private void TickWait()
        {
            var stage = _stage;
            double now = RealSeconds.Now.Value;
            double dt = Math.Max(0, now - _lastReal);
            _lastReal = now;
            bool met;
            try
            {
                met = stage.Until();
            }
            catch (Exception ex)
            {
                Report(ex);
                FailFromStage("mod error in '" + stage.Label + "'");
                return;
            }
            switch (_wait.Tick(dt, met))
            {
                case StageWaitResult.Done:
                    EndStage();
                    break;
                case StageWaitResult.TimedOut:
                    TimeOut();
                    break;
            }
        }

        private void TimeOut()
        {
            var stage = _stage;
            double waited = _wait?.Elapsed ?? 0;
            EndFollow();
            EndAim();
            _phase = Phase.NotStarted;
            _wait = null;
            if (stage.OnTimeout == null)
            {
                FailFromStage("timed out: " + (stage.Label ?? "stage"));
                return;
            }
            try
            {
                stage.OnTimeout(new WorkContext(this, stage, _stageIndex, timedOut: true, waited: waited));
            }
            catch (Exception ex)
            {
                Report(ex);
                FailFromStage("mod error in '" + stage.Label + "'");
            }
            if (Status != CrewTaskStatus.Finished)
                NextStage();
        }

        private void EndStage()
        {
            var stage = _stage;
            double waited = _wait?.Elapsed ?? 0;
            var aims = _aims?.Select(a => a?.Result).ToArray();
            EndFollow();
            EndAim();
            _phase = Phase.NotStarted;
            _wait = null;
            if (stage?.OnDone != null)
            {
                try
                {
                    stage.OnDone(new WorkContext(this, stage, _stageIndex, waited: waited, aims: aims));
                }
                catch (Exception ex)
                {
                    Report(ex);
                    FailFromStage("mod error in '" + stage.Label + "'");
                }
            }
            if (Status != CrewTaskStatus.Finished)
                NextStage();
        }

        private double ScaledDuration(WorkStage stage)
        {
            var curve = stage.Speed ?? Speed;
            if (curve == null || Assigned.Count == 0)
                return stage.Duration.Value;
            // A team works at its members' mean pace.
            double total = 0;
            foreach (var c in Assigned.OfType<Crewman>())
            {
                total += StatCurves.Scale(curve, CrewQueryService.StatsOf(c), stage.Duration, out string problem).Value;
                if (problem != null)
                    CrewDebugLog.WarnKeyed("Api", "StationTask", Label + ": " + problem);
            }
            int n = Assigned.OfType<Crewman>().Count();
            return n > 0 ? total / n : stage.Duration.Value;
        }

        // ------------------------------------------------------------------ who does what

        private struct ManWork
        {
            public bool Active;
            public CrewPose Pose;
            public string PoseId;
            public Transform HandsOn;
            public GameObject Held;
        }

        /// <summary>The stage's place (<see cref="WorkStage.Slot"/>) as an index, or -1 for the whole team.</summary>
        private int SlotPlace(WorkStage stage) =>
            stage?.Slot == null || _places == null ? -1 : _places.IndexOf(stage.Slot);

        private ManWork WorkFor(int crew, WorkStage stage)
        {
            if (stage == null)
                return new ManWork { Active = true, Pose = CrewPose.Stand };
            int slotPlace = SlotPlace(stage);
            if (slotPlace >= 0 && _places.DoerOf(slotPlace) != crew)
                return new ManWork { Active = false, Pose = CrewPose.Stand };

            SlotWork own = null;
            if (stage.Team != null && _places != null && crew < _places.CrewCount)
            {
                string name = _places.NameOf(_places.PlaceOf(crew));
                foreach (var w in stage.Team)
                    if (w != null && w.Slot == name) { own = w; break; }
            }
            return new ManWork
            {
                Active = true,
                Pose = own?.Pose ?? stage.Pose,
                PoseId = own?.PoseId ?? stage.PoseId,
                HandsOn = own?.HandsOn ? own.HandsOn : stage.HandsOn,
                Held = own?.HeldPrefab ? own.HeldPrefab : stage.HeldPrefab,
            };
        }

        private void CheckNames(WorkStage stage)
        {
            if (_places == null)
                return;
            if (stage.Slot != null && _places.IndexOf(stage.Slot) < 0)
                WarnOnce("slot:" + stage.Slot, "stage '" + stage.Label + "' names place '" + stage.Slot + "', which the station doesn't have: the whole team does it");
            if (stage.Team != null)
                foreach (var w in stage.Team)
                    if (w != null && _places.IndexOf(w.Slot) < 0)
                        WarnOnce("team:" + w.Slot, "stage '" + stage.Label + "' gives work to place '" + w.Slot + "', which the station doesn't have");
        }

        private void WarnOnce(string key, string message)
        {
            if (_warned.Add(key))
                CrewDebugLog.WarnKeyed("Api", "StationTask:" + GetType().FullName + ":" + key, Label + ": " + message);
        }

        // ------------------------------------------------------------------ movement and body

        private void WalkTo(CrewStationRef where, WorkStage stage)
        {
            EndFollow();
            _at = where;
            _phase = Phase.Walking;
            _walkElapsed = 0;
            var lead = Assigned.FirstOrDefault() as Crewman;
            _walkTimeout = WalkTimeoutSeconds + (lead != null ? Math.Max(1, 7 - lead.Dexterity) : 6);
            var nav = CrewNavigationCoordinator.Instance;
            _concrete = nav != null;
            string label = (stage?.Label ?? Label).ToLowerInvariant();
            int slotPlace = SlotPlace(stage);
            int ordinal = 0;
            for (int i = 0; i < _owners.Count; i++)
            {
                _walking[i] = stage == null || WorkFor(i, stage).Active;
                if (!_walking[i] || !_concrete)
                    continue;
                var crewman = Assigned[i] as Crewman;
                int place = slotPlace >= 0 ? slotPlace : _places.PlaceOf(i);
                int resolveAs = where.HasOwnPlaces ? place : ordinal;
                ordinal++;
                bool started;
                if (where.IsRandomDeckSpot)
                {
                    started = nav.TryBeginRandomDeckMovement(_owners[i], crewman, label, where.LowestDeck);
                }
                else if (where.TryResolve(resolveAs, out var stand, out var rotation))
                {
                    started = nav.TryRetargetRolePositioning(_owners[i], stand, rotation, label)
                        || nav.TryBeginRolePositioning(_owners[i], crewman, stand, rotation, label);
                    if (started && stage != null && stage.KeepFacing)
                        nav.TrySetWalkFacing(_owners[i], rotation);
                }
                else
                {
                    started = false;
                }
                _standingAt[i] = place;
                _standingRef[i] = where;
                _concrete &= started;
            }
            if (!_concrete)
                _walkTimeout = 1 + (lead != null ? Math.Max(1, 7 - lead.Dexterity) : 6);   // walked off-screen
            ApplyBodies(stage, walking: true);
        }

        private object FirstWalker()
        {
            for (int i = 0; i < _owners.Count; i++)
                if (_walking[i])
                    return _owners[i];
            return _owners[0];
        }

        private bool Arrived()
        {
            if (!_concrete)
                return false;   // the timer decides
            var nav = CrewNavigationCoordinator.Instance;
            for (int i = 0; i < _owners.Count; i++)
                if (_walking[i] && !nav.IsPositioningComplete(_owners[i]))
                    return false;
            return true;
        }

        private void Arrive()
        {
            if (!_arrivedOnce)
            {
                _arrivedOnce = true;
                if (Status == CrewTaskStatus.Positioning || Status == CrewTaskStatus.Open)
                    StartWorking();
            }

            if (_stage == null)
            {
                NextStage();   // at the station: the first stage
                return;
            }
            if (_stage.Fetch)
            {
                for (int i = 0; i < _owners.Count; i++)
                {
                    var work = WorkFor(i, _stage);
                    if (work.Active)
                        Hold(i, work.Held ? work.Held : CopyOf(_stage.Fetch));
                }
            }
            StartStageWork();
        }

        /// <summary>Each man's pose and hands for the stage; while walking, only the walkers', standing.</summary>
        private void ApplyBodies(WorkStage stage, bool walking = false)
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null)
                return;
            Transform anchor = _at?.Anchor;
            for (int i = 0; i < _owners.Count; i++)
            {
                if (walking && !_walking[i])
                    continue;   // standing by where they are, as they were
                var work = WorkFor(i, stage);
                Transform hands = work.HandsOn ? work.HandsOn : anchor;
                var pose = work.Active && !walking ? CrewFigures.PoseFor(work.PoseId, work.Pose) : null;
                var shown = pose != null ? pose.Fallback : work.Pose;
                // A pose that takes an arm leaves the hands to its writer: the body's own reach for the control
                // would step it toward the anchor too.
                bool armsTaken = pose != null && (pose.Parts & CrewBodyParts.Arms) != 0;
                var action = work.Active && !armsTaken ? ToBodyAction(shown) : CrewBodyAction.None;
                nav.TrySetBodyAction(_owners[i], hands ? action : CrewBodyAction.None, hands);
                string crewId = (Assigned[i] as Crewman)?.Id;
                var request = pose != null ? new CustomPoseRequest(pose, new CrewPoseFrame(crewId, hands)) : null;
                // A weapon pose outside an aiming stage still holds the weapon along its arms (straight ahead).
                if (request != null && (pose.Id == CrewFigures.MusketPoseId || pose.Id == CrewFigures.PistolPoseId))
                    request.EveryFrame = true;
                if (i < _poses.Length)
                    _poses[i] = request;
                nav.TrySetCustomPose(_owners[i], request);
                var look = stage?.LookAt ?? stage?.Aiming?.Target;
                nav.TrySetLookAt(_owners[i], work.Active && !walking ? look : null);
            }
        }

        internal static CrewBodyAction ToBodyAction(CrewPose pose)
        {
            switch (pose)
            {
                case CrewPose.Stand:
                case CrewPose.Carry: return CrewBodyAction.None;
                case CrewPose.Heave: return CrewBodyAction.Rope;
                case CrewPose.Crank: return CrewBodyAction.Crank;
                default: return CrewBodyAction.Push;   // Work (Crouch and Ram are built-in poses: CrewFigures.PoseFor)
            }
        }

        /// <summary>
        /// Puts a copy of <paramref name="prefab"/> in the crew's hands now (null: empty hands), outside any stage:
        /// to carry something on the way to the station. The next stage that holds or drops replaces it.
        /// </summary>
        protected void HoldItem(GameObject prefab)
        {
            for (int i = 0; i < _held.Length; i++)
                Hold(i, prefab);
        }

        private void Hold(int crew, GameObject prefab)
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null || crew >= _held.Length || prefab == _held[crew] || !(Assigned[crew] is Crewman c))
                return;
            nav.ReleaseTemporaryItem(c, this);
            if (prefab)
                nav.HoldTemporaryItem(c, this, prefab, (_stage?.Label ?? "item").Replace(' ', '_'));
            _held[crew] = prefab;
        }

        private static GameObject CopyOf(GameObject item)
        {
            var shipItem = item.GetComponent<ShipItem>();
            return shipItem ? CrewTemporaryItems.PrefabFor(shipItem) ?? item : item;
        }

        // ------------------------------------------------------------------ aiming

        private void BeginAim()
        {
            var nav = CrewNavigationCoordinator.Instance;
            var spec = _stage.Aiming;
            if (nav == null || spec?.Target == null || !_concrete)
            {
                _aims = null;
                return;
            }
            int n = _owners.Count;
            _aims = new AimTracker[n];
            _aimLocal = new Vector3[n];
            _aimFacing = new Quaternion[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                if (!WorkFor(i, _stage).Active || !nav.TryGetOwnerLocalPose(_owners[i], out var local, out var rotation))
                    continue;
                _aims[i] = new AimTracker(spec.HoldSeconds.Value, spec.GiveUpSeconds.Value, spec.ToleranceDegrees, spec.ArcDegrees);
                _aimLocal[i] = local;
                _aimFacing[i] = Level(rotation);
                if (i < _poses.Length && _poses[i] != null)
                    _poses[i].EveryFrame = true;
                any = true;
            }
            if (!any)
                _aims = null;
        }

        private double AimProgress()
        {
            double p = 0;
            foreach (var a in _aims)
                if (a != null)
                    p = Math.Max(p, a.Progress);
            return p;
        }

        private void TickAim(double dt)
        {
            var stage = _stage;
            Vector3? target;
            try
            {
                target = stage.Aiming.Target();
            }
            catch (Exception ex)
            {
                Report(ex);
                FailFromStage("mod error in '" + stage.Label + "'");
                return;
            }
            var nav = CrewNavigationCoordinator.Instance;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (nav == null || !boat)
                return;
            Vector3? targetLocal = target.HasValue ? boat.InverseTransformPoint(target.Value) : (Vector3?)null;
            bool allDone = true;
            for (int i = 0; i < _aims.Length; i++)
            {
                var aim = _aims[i];
                if (aim == null)
                    continue;
                if (i < _poses.Length && _poses[i] != null)
                    _poses[i].Frame.AimAt = target;
                if (!aim.Result.HasValue)
                {
                    float? yaw = null;
                    if (targetLocal.HasValue)
                    {
                        Vector3 forward = _aimFacing[i] * Vector3.forward;
                        Vector3 to = targetLocal.Value - _aimLocal[i];
                        yaw = TurnToward.Yaw(forward.x, forward.z, to.x, to.z, 180f);
                    }
                    aim.Tick(dt, yaw);
                    nav.TrySetFollowPose(_owners[i], _aimLocal[i], _aimFacing[i] * Quaternion.Euler(0f, aim.Yaw, 0f));
                }
                if (!aim.Result.HasValue)
                    allDone = false;
            }
            if (allDone)
                EndStage();
        }

        /// <summary>Ends an aim: each man stays turned the way he aimed, his walking agent with him.</summary>
        private void EndAim()
        {
            var aims = _aims;
            _aims = null;
            if (aims == null)
                return;
            var nav = CrewNavigationCoordinator.Instance;
            for (int i = 0; i < aims.Length; i++)
            {
                if (aims[i] == null)
                    continue;
                if (i < _poses.Length && _poses[i] != null)
                {
                    _poses[i].Frame.AimAt = null;
                    _poses[i].EveryFrame = false;
                }
                nav?.TrySettleAt(_owners[i], _aimLocal[i], _aimFacing[i] * Quaternion.Euler(0f, aims[i].Yaw, 0f));
            }
        }

        // ------------------------------------------------------------------ keeping place at a moving anchor

        private sealed class Follow
        {
            public object Owner;
            public Transform Anchor;
            public Vector3 StandInAnchor;
            public Quaternion FacingInAnchor;
            public Vector3 Local;
            public Quaternion Rotation;
            public bool Moved;
        }

        private void BeginFollow()
        {
            var nav = CrewNavigationCoordinator.Instance;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            Transform anchor = _at?.Anchor;
            if (nav == null || !boat || !anchor || !_concrete)
                return;
            var follow = new List<Follow>();
            for (int i = 0; i < _owners.Count; i++)
            {
                if (!WorkFor(i, _stage).Active || !nav.TryGetOwnerLocalPose(_owners[i], out var local, out var rotation))
                    continue;
                Vector3 world = boat.TransformPoint(local);
                Quaternion worldRotation = boat.rotation * rotation;
                follow.Add(new Follow
                {
                    Owner = _owners[i],
                    Anchor = anchor,
                    StandInAnchor = anchor.InverseTransformPoint(world),
                    FacingInAnchor = Quaternion.Inverse(anchor.rotation) * worldRotation,
                    Local = local,
                    Rotation = rotation,
                });
            }
            _follow = follow.Count > 0 ? follow.ToArray() : null;
        }

        private void TickFollow(float dt)
        {
            var nav = CrewNavigationCoordinator.Instance;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (nav == null || !boat || dt <= 0f)
                return;
            Quaternion toBoat = Quaternion.Inverse(boat.rotation);
            foreach (var f in _follow)
            {
                if (!f.Anchor)
                    continue;   // gone: the tick ends the task
                Vector3 wanted = boat.InverseTransformPoint(f.Anchor.TransformPoint(f.StandInAnchor));
                Quaternion facing = Level(toBoat * (f.Anchor.rotation * f.FacingInAnchor));
                if (!FollowStep(f.Local, wanted, dt, out var next))
                {
                    if (Quaternion.Angle(facing, f.Rotation) < 3f)
                        continue;
                    next = f.Local;
                }
                else if (!nav.TryProjectLocalToNavMeshQuiet(next, 0.5f, out var onDeck) || Horizontal(onDeck - next) > FollowEdge
                         || Math.Abs(onDeck.y - f.Local.y) > FollowStepUp)
                {
                    next = f.Local;   // the edge of the deck, or another deck: he stops, turning only
                }
                else
                {
                    next = onDeck;
                }
                f.Local = next;
                f.Rotation = facing;
                f.Moved = true;
                nav.TrySetFollowPose(f.Owner, next, facing);
            }
        }

        /// <summary>
        /// One frame's step after a moving point: up to <see cref="FollowSpeed"/>, and nothing under the dead band.
        /// False when he stays put.
        /// </summary>
        internal static bool FollowStep(Vector3 from, Vector3 to, float dt, out Vector3 next)
        {
            next = from;
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            if (distance < FollowDeadband)
                return false;
            float step = Math.Min(distance, FollowSpeed * dt);
            next = from + delta * (step / distance);
            return true;
        }

        private static float Horizontal(Vector3 v) => new Vector3(v.x, 0f, v.z).magnitude;

        private static Quaternion Level(Quaternion rotation)
        {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            return forward.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(forward.normalized, Vector3.up) : Quaternion.identity;
        }

        /// <summary>Stops following: each man's walking agent is moved to where he stands, so he doesn't jump back.</summary>
        private void EndFollow()
        {
            var follow = _follow;
            _follow = null;
            if (follow == null)
                return;
            var nav = CrewNavigationCoordinator.Instance;
            foreach (var f in follow)
                if (f.Moved)
                    nav?.TrySettleAt(f.Owner, f.Local, f.Rotation);
        }

        private void Report(Exception ex) => ApiHost.ReportFailure(GetType().Assembly.GetName().Name, ex);

        /// <summary>Moves a team member other than the first (each needs its own movement owner).</summary>
        private sealed class SlotOwner
        {
            private readonly StationTask _task;
            private readonly int _slot;
            public SlotOwner(StationTask task, int slot) { _task = task; _slot = slot; }
            public override string ToString() => _task.Label + " slot " + _slot;
        }
    }
}
