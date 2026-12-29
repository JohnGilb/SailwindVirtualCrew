using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A First Officer walks to a docking chart set out aboard and sketches the way in or out they have ordered
    /// (docs/DockingChart.md). A way that changes while they draw is the one they finish with. If the chart is taken away it
    /// stays as it was.
    /// </summary>
    public sealed class DockingChartTask : CrewTask
    {
        internal const float SecondsAtDex3 = 10f;
        private const float WalkSeconds = 25f, PreviewInterval = 0.5f;

        private readonly NavigatorMapItem _chart;
        private DockingSketch _drawing;
        private bool _walking;
        private float _began, _total, _nextPreview;

        internal DockingChartTask(NavigatorMapItem chart) { _chart = chart; }

        internal NavigatorMapItem Chart => _chart;
        private Crewman Officer => Assigned.FirstOrDefault() as Crewman;

        public override string Label => "Draw Docking Chart";
        public override int Priority => 0;
        public override IEnumerable<object> Claims => _chart ? new object[] { _chart } : System.Array.Empty<object>();
        public override string StatusText => Status == CrewTaskStatus.Working ? "drawing the docking chart" : null;

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.ChiefOfficer && !VirtualCrewManager.Instance.IsPanicActive;

        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && _chart ? CrewLanternService.EstimateDistanceToItem(c, _chart) : double.MaxValue;

        public override double? Progress => Status == CrewTaskStatus.Working ? Mathf.Clamp01((Time.time - _began) / _total) : (double?)null;

        protected override void OnWaiting(double dtSeconds)
        {
            if (!_chart || !_chart.IsOnDisplay) Fail("the chart is not on display");
            else if (DockingSketches.Latest == null) Fail("the order is over");
        }

        protected override void OnBegin()
        {
            _began = Time.time;
            _walking = CrewLanternService.TryGetItemServicePose(_chart, out var local, out var rotation)
                && CrewNavigationCoordinator.Instance.TryBeginRolePositioning(this, Officer, local, rotation, "draw the docking chart");
        }

        protected override void OnTick(double dtSeconds)
        {
            if (!_chart || !_chart.IsOnDisplay || _chart.Record == null)
            {
                Fail("the chart was moved");
                return;
            }
            if (Status == CrewTaskStatus.Positioning)
            {
                float waited = Time.time - _began;
                bool there = _walking ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this) : waited > Mathf.Max(2f, 8f - Officer.Dexterity);
                if (!there && waited < WalkSeconds) return;
                StartWorking();
                _began = Time.time;
                _total = NavigatorMapRules.ScaleByDexterity(SecondsAtDex3, Officer.Dexterity);
                var kit = NavigatorMapService.ChartingKitAboard();
                var prefab = kit ? CrewTemporaryItems.PrefabFor(kit) : null;
                if (prefab) CrewNavigationCoordinator.Instance.HoldTemporaryItem(Officer, this, prefab, NavigatorMapService.ChartingKitItemName);
                _drawing = DockingSketches.Latest;
                ChatterSystem.TrySay(Officer, "bark.fo.docking_chart", CrewChats.Situation().Set("way", (DockingSketches.Latest?.outward ?? false) ? "out" : "in"), 0.5, "bark.fo.docking_chart", 60);
            }
            _drawing = DockingSketches.Latest ?? _drawing;
            if (_drawing == null)
            {
                Fail("the order is over");
                return;
            }
            float done = (Time.time - _began) / _total;
            if (done >= 1f)
            {
                _chart.Record.docking = _drawing;
                _chart.Record.drawnHours = CrewReactions.GameHoursNow;
                _chart.Record.drawnBy = Officer.Name;
                Complete();
                return;
            }
            if (Time.time < _nextPreview) return;
            _nextPreview = Time.time + PreviewInterval;
            _chart.RenderPreview(new NavigatorMapSaveData
            {
                instanceId = _chart.Record.instanceId, settings = _chart.Record.settings, docking = _drawing, drawnBy = Officer.Name, drawnHours = CrewReactions.GameHoursNow,
            }, done);
        }

        protected override void OnFinished()
        {
            if (_chart) _chart.MarkDirty();
            if ((Result?.Outcome ?? CrewTaskOutcome.Completed) != CrewTaskOutcome.Completed) DockingSketches.Failed();
            if (Officer != null) CrewNavigationCoordinator.Instance.ReleaseTemporaryItem(Officer, this);
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewNavigationCoordinator.Instance.Complete(this);
        }
    }
}
