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

            Vector3 wanted = boat.InverseTransformPoint(Anchor.TransformPoint(_standOffsets[slot % _standOffsets.Length]));
            if (!nav.TryProjectLocalToNavMeshQuiet(wanted, NavSearch, out standLocal))
                return false;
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
        /// <summary>Base time once at the station, before the stat curve. Zero: the action runs on arrival.</summary>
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

        public static WorkStage Work(string label, double seconds, CrewPose pose = CrewPose.Work, Action<WorkContext> onDone = null) =>
            new WorkStage { Label = label, Duration = new GameSeconds(seconds), Pose = pose, OnDone = onDone };

        public static WorkStage Walk(string label, CrewStationRef to) =>
            new WorkStage { Label = label, MoveTo = to, Pose = CrewPose.Stand };

        public static WorkStage FetchItem(string label, GameObject item) =>
            new WorkStage { Label = label, Fetch = item, Pose = CrewPose.Carry };

        public override string ToString() => Label ?? "stage";
    }

    /// <summary>What a stage's action can see and do.</summary>
    public sealed class WorkContext
    {
        internal WorkContext(StationTask task, WorkStage stage, int index)
        {
            Task = task;
            Stage = stage;
            StageIndex = index;
        }

        public StationTask Task { get; }
        public WorkStage Stage { get; }
        /// <summary>0 for the first stage.</summary>
        public int StageIndex { get; }
        /// <summary>The crew doing it, slot 0 first.</summary>
        public IReadOnlyList<ICrewMember> Crew => Task.Assigned;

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
    public abstract class StationTask : CrewTask
    {
        /// <summary>A walk that hasn't arrived by then goes on as if it had (the movement code may teleport).</summary>
        private const double WalkTimeoutSeconds = 30;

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
        private GameObject _held;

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
                ? (_stage != null && (_stage.Fetch || _stage.MoveTo != null) ? _stage.Label ?? "walking" : _arrivedOnce ? "walking" : null)
            : _phase == Phase.Working ? _stage?.Label
            : null;

        public override double? Progress =>
            _phase == Phase.Working ? (_duration <= 0 ? 1.0 : Math.Min(1.0, _elapsed / _duration))
            : _phase == Phase.Walking && _concrete && _owners.Count > 0
                ? 1.0 - CrewNavigationCoordinator.Instance.GetPositioningProgress(_owners[0]) / 100.0
            : (double?)null;

        /// <summary>The stage running now (null before the first and after the last).</summary>
        public WorkStage CurrentStage => _phase == Phase.Working || _phase == Phase.Walking ? _stage : null;

        /// <summary>Called each board tick once the crew have first arrived, walking or working: continuous effects.</summary>
        protected virtual void OnWorking(GameSeconds dt) { }

        protected override void OnBegin()
        {
            _owners.Clear();
            for (int i = 0; i < Assigned.Count; i++)
                _owners.Add(i == 0 ? (object)this : new SlotOwner(this, i));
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
                _elapsed += dtSeconds;
                if (_elapsed < _duration)
                    return;
                EndStage();
            }
        }

        protected override void OnFinished()
        {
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
                if (next.DropHeld)
                    Hold(null);
                if (next.HeldPrefab)
                    Hold(next.HeldPrefab);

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
                StartStageWork();
                if (_phase == Phase.Working)
                    return;   // a zero-length stage ran its action at once: carry on to the next
            }
        }

        private void StartStageWork()
        {
            _phase = Phase.Working;
            _elapsed = 0;
            _duration = ScaledDuration(_stage);
            Pose(_stage.Pose, _at?.Anchor);
            if (_duration <= 0)
                EndStage();
        }

        private void EndStage()
        {
            var stage = _stage;
            _phase = Phase.NotStarted;
            if (stage?.OnDone != null)
            {
                try
                {
                    stage.OnDone(new WorkContext(this, stage, _stageIndex));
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

        // ------------------------------------------------------------------ movement and body

        private void WalkTo(CrewStationRef where, WorkStage stage)
        {
            _at = where;
            _phase = Phase.Walking;
            _walkElapsed = 0;
            var lead = Assigned.FirstOrDefault() as Crewman;
            _walkTimeout = WalkTimeoutSeconds + (lead != null ? Math.Max(1, 7 - lead.Dexterity) : 6);
            var nav = CrewNavigationCoordinator.Instance;
            _concrete = nav != null;
            string label = (stage?.Label ?? Label).ToLowerInvariant();
            for (int i = 0; i < _owners.Count && _concrete; i++)
            {
                var crewman = Assigned[i] as Crewman;
                bool started;
                if (where.IsRandomDeckSpot)
                {
                    started = nav.TryBeginRandomDeckMovement(_owners[i], crewman, label, where.LowestDeck);
                }
                else if (where.TryResolve(i, out var stand, out var rotation))
                {
                    started = nav.TryRetargetRolePositioning(_owners[i], stand, rotation, label)
                        || nav.TryBeginRolePositioning(_owners[i], crewman, stand, rotation, label);
                }
                else
                {
                    started = false;
                }
                _concrete &= started;
            }
            if (!_concrete)
                _walkTimeout = 1 + (lead != null ? Math.Max(1, 7 - lead.Dexterity) : 6);   // walked off-screen
            Pose(stage?.Pose ?? CrewPose.Stand, where.Anchor);
        }

        private bool Arrived()
        {
            if (!_concrete)
                return false;   // the timer decides
            var nav = CrewNavigationCoordinator.Instance;
            return _owners.All(o => nav.IsPositioningComplete(o));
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
                Hold(_stage.HeldPrefab ? _stage.HeldPrefab : CopyOf(_stage.Fetch));
            StartStageWork();
        }

        private void Pose(CrewPose pose, Transform target)
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null)
                return;
            var action = ToBodyAction(pose);
            foreach (var owner in _owners)
                nav.TrySetBodyAction(owner, target ? action : CrewBodyAction.None, target);
        }

        internal static CrewBodyAction ToBodyAction(CrewPose pose)
        {
            switch (pose)
            {
                case CrewPose.Stand:
                case CrewPose.Carry: return CrewBodyAction.None;
                case CrewPose.Heave: return CrewBodyAction.Rope;
                case CrewPose.Crank: return CrewBodyAction.Crank;
                default: return CrewBodyAction.Push;   // Work, and the poses not shown yet (Crouch, Ram)
            }
        }

        /// <summary>
        /// Puts a copy of <paramref name="prefab"/> in the crew's hands now (null: empty hands), outside any stage:
        /// to carry something on the way to the station. The next stage that holds or drops replaces it.
        /// </summary>
        protected void HoldItem(GameObject prefab) => Hold(prefab);

        private void Hold(GameObject prefab)
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null || prefab == _held)
                return;
            foreach (var c in Assigned.OfType<Crewman>())
            {
                nav.ReleaseTemporaryItem(c, this);
                if (prefab)
                    nav.HoldTemporaryItem(c, this, prefab, (_stage?.Label ?? "item").Replace(' ', '_'));
            }
            _held = prefab;
        }

        private static GameObject CopyOf(GameObject item)
        {
            var shipItem = item.GetComponent<ShipItem>();
            return shipItem ? CrewTemporaryItems.PrefabFor(shipItem) ?? item : item;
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
