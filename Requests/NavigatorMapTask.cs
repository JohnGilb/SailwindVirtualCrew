using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A navigator walks to a navigator map on display and works on it (docs/NavigatorMaps.md section 3):
    /// <list type="bullet">
    /// <item>an <b>update</b> inks the fixes and islands new since it was drawn, 5 s each at Dexterity 3;</item>
    /// <item>a <b>redraw</b> rebuilds it from what is known now (60 s at Dexterity 3), clearing track days from before
    /// its history window and moving islands to their charted positions.</item>
    /// </list>
    /// Any navigator aboard may do it (the posted one takes the fixes). It ranks below a navigation reading, which
    /// preempts it, and below all deck work; during a panic no navigator takes it. If the map stops being on display
    /// (picked up, folded, stowed, left the vessel) the work is dropped and the map left as it was; preempted, the
    /// update keeps what it inked and a redraw keeps its time, and the service offers the rest again.
    /// </summary>
    public sealed class NavigatorMapTask : CrewTask
    {
        /// <summary>Below NavigateTask (0): a reading waiting for the navigator preempts map work.</summary>
        internal const int PriorityMapWork = -10;
        private const float PositioningGraceSeconds = 8f;
        private const float PreviewInterval = 1.5f;

        private readonly NavigatorMapItem _map;
        private float _positioningStart, _positioningTotal;
        private bool _concretePositioning;

        // Update: what is inked, one item at a time, onto a working copy committed at the end (or when preempted).
        private List<object> _toInk;
        private int _inked;
        private float _perItem;
        private int _handledThroughDay;
        private double _handledThroughHours;
        // Redraw: the new drawing, revealed as the time passes.
        private NavigatorMapSaveData _newDrawing;
        private float _redrawTotal, _redrawDone, _workStart, _nextPreview;

        internal NavigatorMapTask(NavigatorMapItem map, bool redraw)
        {
            _map = map;
            IsRedraw = redraw;
        }

        internal NavigatorMapItem Map => _map;
        internal bool IsRedraw { get; }
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override string Label => (IsRedraw ? "Redraw chart" : "Update chart") + (_map ? " #" + _map.InstanceId : "");
        public override int Priority => PriorityMapWork;
        public override IEnumerable<object> Claims => _map ? new object[] { _map } : System.Array.Empty<object>();

        public override string StatusText =>
            Status == CrewTaskStatus.Working
                ? (IsRedraw ? "redrawing the chart" : "inking " + Mathf.Min(_inked + 1, _toInk?.Count ?? 0) + " of " + (_toInk?.Count ?? 0))
                : null;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.Navigator && !VirtualCrewManager.Instance.IsPanicActive;

        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && _map ? CrewLanternService.EstimateDistanceToItem(c, _map) : double.MaxValue;

        public override double? Progress
        {
            get
            {
                if (Status == CrewTaskStatus.Positioning)
                    return _concretePositioning ? CrewNavigationCoordinator.Instance.GetPositioningProgress(this) / 100.0 : (double?)null;
                if (Status != CrewTaskStatus.Working)
                    return null;
                if (IsRedraw)
                    return _redrawTotal <= 0f ? 1.0 : Mathf.Clamp01((_redrawDone + Time.time - _workStart) / _redrawTotal);
                int n = _toInk?.Count ?? 0;
                return n == 0 ? 1.0 : Mathf.Clamp01((_inked + (Time.time - _workStart) / Mathf.Max(0.01f, _perItem)) / n);
            }
        }

        protected override void OnWaiting(double dtSeconds)
        {
            if (!_map || !_map.IsOnDisplay)
                Fail("the map is not on display");
            else if (!NavigatorMapService.Navigators().Any())
                Fail("no navigator aboard");
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            _positioningStart = Time.time;
            _positioningTotal = Mathf.Max(2f, 8f - crewman.Dexterity);
            _concretePositioning = false;
            if (CrewLanternService.TryGetItemServicePose(_map, out var local, out var rotation))
                _concretePositioning = CrewNavigationCoordinator.Instance.TryBeginRolePositioning(
                    this, crewman, local, rotation, IsRedraw ? "redraw chart" : "update chart");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (!_map || !_map.IsOnDisplay)
            {
                // Picked up, folded, stowed or gone: the map stays as it was.
                Fail("the map was moved");
                return;
            }

            if (Status == CrewTaskStatus.Positioning)
            {
                bool arrived = _concretePositioning
                    ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this)
                    : Time.time >= _positioningStart + _positioningTotal;
                bool timedOut = Time.time >= _positioningStart + _positioningTotal + PositioningGraceSeconds + 20f;
                if (!arrived && !timedOut)
                    return;
                BeginWork();
                return;
            }

            // Talking with the Captain (a report, the chart conversation): the work waits.
            var crewman = AssignedCrewman;
            if (NavigatorReports.IsTalkingTo(crewman) || NavigatorMapDialog.IsWith(crewman))
            {
                _workStart += (float)dtSeconds;
                _nextPreview += (float)dtSeconds;
                return;
            }

            if (IsRedraw)
                TickRedraw();
            else
                TickUpdate();
        }

        private void BeginWork()
        {
            var crewman = AssignedCrewman;
            var service = NavigatorMapService.Instance;
            if (service == null || _map.Record == null)
            {
                Fail("no record");
                return;
            }
            _workStart = Time.time;
            _nextPreview = 0f;
            if (IsRedraw)
            {
                _newDrawing = CloneFrame(_map.Record);
                service.DrawFully(_newDrawing, crewman.Name);
                _redrawTotal = NavigatorMapRules.RedrawSeconds(crewman.Dexterity);
                _redrawDone = Mathf.Min(service.RedrawSecondsDone(_map), _redrawTotal * 0.95f);
            }
            else
            {
                var add = service.PendingAdditions(_map.Record);
                _handledThroughDay = add.HandledThroughDay;
                _handledThroughHours = add.HandledThroughHours;
                _toInk = new List<object>();
                _toInk.AddRange(add.Islands.Cast<object>());
                _toInk.AddRange(add.Fixes.Cast<object>());
                // A dead-reckoning chain is one item however many legs it has grown by.
                _toInk.AddRange(add.Reckonings.Cast<object>());
                _inked = 0;
                _perItem = NavigatorMapRules.ScaleByDexterity(NavigatorMapRules.AppendSecondsAtDex3, crewman.Dexterity);
                if (_toInk.Count == 0)
                {
                    _map.Record.trackHandledThroughDay = System.Math.Max(_map.Record.trackHandledThroughDay, _handledThroughDay);
                    _map.Record.trackHandledThroughHours = System.Math.Max(_map.Record.trackHandledThroughHours, _handledThroughHours);
                    Complete();
                    return;
                }
            }
            StartWorking();
            HoldKit(crewman);
            ChatterSystem.TrySay(crewman, IsRedraw ? "bark.navmap.redraw" : "bark.navmap.update", CrewChats.Situation(), 0.5, "bark.navmap", 120);
        }

        private void TickUpdate()
        {
            float elapsed = Time.time - _workStart;
            int due = Mathf.Min(_toInk.Count, Mathf.FloorToInt(elapsed / Mathf.Max(0.01f, _perItem)));
            if (due > _inked)
            {
                _inked = due;
                _map.RenderPreview(Working(), 1f);
            }
            if (_inked >= _toInk.Count)
            {
                Commit();
                Complete();
            }
        }

        private void TickRedraw()
        {
            float done = _redrawDone + (Time.time - _workStart);
            if (Time.time >= _nextPreview)
            {
                _nextPreview = Time.time + PreviewInterval;
                _map.RenderPreview(_newDrawing, Mathf.Clamp01(done / Mathf.Max(0.01f, _redrawTotal)));
            }
            if (done < _redrawTotal)
                return;
            // Bring the drawing up to now (a fix may have come in while drawing) and put it on the record.
            var service = NavigatorMapService.Instance;
            var record = _map.Record;
            service.DrawFully(record, AssignedCrewman?.Name);
            _map.MarkDirty();
            Complete();
        }

        // The record with what has been inked so far added (a copy: the record changes only when it's committed).
        private NavigatorMapSaveData Working()
        {
            var copy = CloneFrame(_map.Record);
            copy.islands.AddRange(_map.Record.islands);
            copy.fixes.AddRange(_map.Record.fixes);
            if (_map.Record.reckoning != null)
                copy.reckoning.AddRange(_map.Record.reckoning);
            copy.drawnBy = _map.Record.drawnBy;
            copy.drawnHours = _map.Record.drawnHours;
            for (int i = 0; i < _inked && i < _toInk.Count; i++)
            {
                if (_toInk[i] is NavigatorMapDrawnIsland island) NavigatorMapRules.Apply(copy, island);
                else if (_toInk[i] is NavigatorMapDrawnFix fix) NavigatorMapRules.Apply(copy, fix);
                else if (_toInk[i] is NavigatorMapDrawnReckoning chain) NavigatorMapRules.Apply(copy, chain);
            }
            return copy;
        }

        private void Commit()
        {
            var record = _map.Record;
            int maxDay = record.trackHandledThroughDay;
            double maxHours = record.trackHandledThroughHours;
            for (int i = 0; i < _inked && i < _toInk.Count; i++)
            {
                if (_toInk[i] is NavigatorMapDrawnIsland island) NavigatorMapRules.Apply(record, island);
                else if (_toInk[i] is NavigatorMapDrawnReckoning chain) NavigatorMapRules.Apply(record, chain);
                else if (_toInk[i] is NavigatorMapDrawnFix fix)
                {
                    NavigatorMapRules.Apply(record, fix);
                    maxDay = System.Math.Max(maxDay, fix.localDay);
                    maxHours = System.Math.Max(maxHours, fix.hours);
                }
            }
            // Finished: every fix considered is handled; interrupted: only up to what was inked.
            record.trackHandledThroughDay = _inked >= _toInk.Count ? System.Math.Max(maxDay, _handledThroughDay) : maxDay;
            record.trackHandledThroughHours = _inked >= _toInk.Count ? System.Math.Max(maxHours, _handledThroughHours) : maxHours;
            _map.MarkDirty();
        }

        private static NavigatorMapSaveData CloneFrame(NavigatorMapSaveData r) => new NavigatorMapSaveData
        {
            instanceId = r.instanceId,
            settings = r.settings.Clone(),
            centerLatitude = r.centerLatitude,
            centerLongitude = r.centerLongitude,
            spanDegrees = r.spanDegrees,
            trackHandledThroughDay = r.trackHandledThroughDay,
            trackHandledThroughHours = r.trackHandledThroughHours,
            drawnBy = r.drawnBy,
            drawnHours = r.drawnHours,
            sketchReference = r.sketchReference,
            depth = r.depth, // a depth chart's island and vessel (docs/NavigatorMaps.md 12): kept by a redraw
        };

        private void HoldKit(Crewman crewman)
        {
            var kit = NavigatorMapService.ChartingKitAboard();
            var prefab = kit ? CrewTemporaryItems.PrefabFor(kit) : null;
            if (prefab)
                CrewNavigationCoordinator.Instance.HoldTemporaryItem(crewman, this, prefab, NavigatorMapService.ChartingKitItemName);
        }

        protected override void OnFinished()
        {
            var outcome = Result?.Outcome ?? CrewTaskOutcome.Completed;
            // Preempted: an update keeps what it inked.
            if (!IsRedraw && outcome == CrewTaskOutcome.Abandoned && _toInk != null && _inked > 0 && _map && _map.Record != null)
                Commit();
            // Seconds of drawing done, for a redraw that is offered again: what this one did, or (stopped before it
            // started drawing) what the last one had done.
            float redrawDone = !IsRedraw ? 0f
                : _redrawTotal > 0f ? _redrawDone + (Time.time - _workStart)
                : (_map ? NavigatorMapService.Instance?.RedrawSecondsDone(_map) ?? 0f : 0f);
            if (_map)
                _map.MarkDirty(); // back to the record's own drawing
            var crewman = AssignedCrewman;
            if (crewman != null)
                CrewNavigationCoordinator.Instance.ReleaseTemporaryItem(crewman, this);
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewNavigationCoordinator.Instance.Complete(this);
            NavigatorMapService.Instance?.OnTaskEnded(this, Result ?? CrewTaskResult.Completed, redrawDone);
        }
    }
}
