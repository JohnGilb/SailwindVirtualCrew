using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// What to steer on the way out of harbour (docs/Departure.md). From a standing start the route's orders go by the clock, as
    /// she hardly answers her helm; once she has steerage way she follows the route as she would to a berth
    /// (<see cref="DockingHelm"/>). Step it with her place and speed, in metres from the island and compass degrees.
    /// </summary>
    public sealed class DepartureHelm
    {
        /// <summary>Less way than planned will do to begin following the route.</summary>
        private const float EnoughWay = DeparturePlanner.Steerage * 0.8f;
        /// <summary>This long after the opening should be over she ought to have steerage way.</summary>
        private const float Patience = 45f;
        private const float TrackEvery = 2f;
        /// <summary>On the heading ordered within so many degrees (as the planner's openings end).</summary>
        private const float OnHeading = 6f;
        /// <summary>She is slow to gather way at the best of times, and the chart has her nearer the bottom than she is.</summary>
        private const float AgroundSeconds = 25f;
        /// <summary>Out: at the end of the route, or in open water near it, or well out wherever that is.</summary>
        private const float AtTheEnd = 20f, NearTheEnd = 150f, WellOut = 100f;

        private readonly DepartureRoute _route;
        private float _aground, _last;

        /// <summary>The heading to steer.</summary>
        public float Order { get; private set; }
        /// <summary>She is still gathering way, steered by the clock.</summary>
        public bool Opening { get; private set; } = true;
        /// <summary>Follows the route once she has way on.</summary>
        public DockingHelm Route { get; }
        /// <summary>She is out in open water.</summary>
        public bool Out { get; private set; }
        public DockingFailure Failure { get; private set; }
        /// <summary>Metres from where she should be, by the clock while the opening lasts, afterwards from the route.</summary>
        public float Off { get; private set; }
        public float Remaining => Opening ? _route.Length : Route.Remaining;

        public DepartureHelm(DepartureRoute route)
        {
            _route = route;
            Route = new DockingHelm(route);
            Order = route.Opening[0].Heading;
        }

        public void SetWind(DockingWind wind) => Route.SetWind(wind);

        /// <summary>One step, <paramref name="time"/> seconds since the start.</summary>
        public void Step(float time, float x, float z, float yaw, float speed)
        {
            if (Out || Failure != DockingFailure.None) return;
            float dt = time - _last;
            _last = time;
            if (Opening)
            {
                foreach (var o in _route.Opening)
                    if (o.At <= time + 0.001f) Order = o.Heading;
                var p = _route.Points[Math.Min(Math.Max(0, _route.OpeningPoints - 1), (int)(time / TrackEvery + 0.5f))];
                Off = (float)Math.Sqrt((p.X - x) * (p.X - x) + (p.Z - z) * (p.Z - z));
                _aground = Math.Abs(speed) < 0.3f && _route.Harbour.HullClearance(x, z, yaw * (float)(Math.PI / 180)) < 0f ? _aground + dt : 0f;
                var last = _route.Opening[_route.Opening.Count - 1];
                if (_aground > AgroundSeconds) Failure = DockingFailure.Aground;
                else if (_route.Harbour.Clearance(x, z) >= DeparturePlanner.OpenWater + WellOut)
                {
                    // Well out already, however the opening went.
                    Opening = false;
                    Out = true;
                    return;
                }
                else if (time >= _route.OpeningSeconds && speed >= EnoughWay) Opening = false;
                // She came round sooner than the model said (the game's ship turns faster): on the last order's heading with way
                // on, the opening has done its work.
                else if (time >= last.At && speed >= EnoughWay && Math.Abs(DockingHelm.Delta(yaw, last.Heading)) <= OnHeading) Opening = false;
                else if (time > _route.OpeningSeconds + Patience) Failure = DockingFailure.StoppedShort;
                if (Opening) return;
            }
            Route.Step(time, x, z, yaw, speed);
            Order = Route.Order;
            Off = Route.OffRoute;
            Failure = Route.Failure;
            float clear = _route.Harbour.Clearance(x, z);
            if (Route.Tacking) return;
            Out = Route.Remaining < AtTheEnd || clear >= DeparturePlanner.OpenWater && Route.Remaining < NearTheEnd || clear >= DeparturePlanner.OpenWater + WellOut;
            if (Out) Failure = DockingFailure.None;
        }
    }
}
