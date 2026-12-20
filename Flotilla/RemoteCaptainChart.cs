using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The captain of a ship going in or out of harbour, drawn for the docking chart (docs/Flotilla.md, Docking): the way
    /// planned to her berth, sailed or crept, and the way she goes.
    /// </summary>
    internal sealed partial class RemoteCaptain
    {
        /// <summary>By ship, her latest docking or departure. It stays when she is done, and when the Captain boards her.</summary>
        internal static readonly Dictionary<string, DockingChart> Charts = new Dictionary<string, DockingChart>();

        private DockingChart _chart;

        /// <summary>The heading she steers going in or out; NaN: she isn't.</summary>
        internal float HarbourHeading => !Docking ? float.NaN : UnderSail ? _passage.Order : _wish.Heading;

        private void DrawWay()
        {
            if (_chart == null || _chart.Ended)
                Charts[Key] = _chart = new DockingChart(VirtualCrewManager.Instance.Vessels.DisplayName(Key) + (_dockOut ? " out of " : " to ") + IslandNaming.DisplayName(_dockAt), _dockAt.transform, Top);
            var sailed = _dockPlan.In?.Points ?? _dockPlan.Out?.Points;
            var berth = _dockPlan.Berth;
            var points = sailed != null ? sailed.ToList() : _dockPlan.Path.Select(p => new RoutePoint { X = p.X, Z = p.Z, Heading = p.Heading }).ToList();
            // The last of it, sideways to the quay.
            if (berth != null)
                points.Add(new RoutePoint { X = berth.LieX, Z = berth.LieZ, Heading = berth.LieHeading });
            _chart.Planned(_dockPlan.Picture, new DockingRoute
            {
                Points = points, Berth = berth, Ship = _dockPlan.Ship, Wind = _dockPlan.In?.Wind ?? _dockPlan.Out?.Wind ?? default(DockingWind),
                LeastClearance = _dockPlan.In?.LeastClearance ?? _dockPlan.Out?.LeastClearance ?? 0f,
            }, _dockPlan.Log);
        }

        private void EndChart()
        {
            if (_chart != null && !_chart.Ended)
                _chart.End("Ended: " + _chart.News);
            _chart = null;
        }
    }
}
