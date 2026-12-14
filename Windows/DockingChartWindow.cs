using System.Globalization;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Developer mode only, opened from Developer Tools: the crew docking the ship, seen from above. The harbour as the planner
    /// sees it, its route, the way she has gone and how the run in is going (docs/AutoDocking.md). The last docking stays up
    /// after it has ended.
    /// </summary>
    public sealed class DockingChartWindow : KitWindow
    {
        // The button row, four lines of text (the last may wrap) and the gaps between.
        private const float OtherHeight = 26f + 5f * 18f + 6f * 4f + 4f;

        private bool _requested, _applied;
        private KitDockingChart _chart;
        private KitCustom _chartElement;
        private KitButton _follow;
        private KitLabel _stage, _helm, _wind, _news;
        private float _chartHeight = -1f;

        public override string WindowKey => "DockingChartWindow";
        protected override string Title => "Docking Chart";
        protected override Rect DefaultRect => new Rect(340, 60, 620, 560);
        protected override float MinWidth => 340f;
        protected override float MinHeight => 300f;
        protected override float RefreshSeconds => 0.2f;

        /// <summary>The Developer Tools button: open or close this window.</summary>
        internal void ToggleRequested() => _requested = !_requested;

        protected override void Update()
        {
            // Closed with its own x (or hidden by anything else) while shown: forget the request.
            if (_applied && !showWindow) _requested = false;
            bool want = _requested && DeveloperMode.IsEnabled;
            if (showWindow != want) SetVisible(want);
            _applied = want;
            base.Update();
        }

        protected override void Build(KitPanel body)
        {
            var row = body.Row();
            row.Button("Fit the Route", () => _chart?.Fit());
            _follow = row.Button("Follow the Ship", () => _chart?.Follow());
            _chartElement = body.Add(parent =>
            {
                _chart = KitDockingChart.Create(parent);
                return new KitCustom(_chart.gameObject);
            });
            _stage = body.Label("", KitTextStyle.Small);
            _helm = body.Label("", KitTextStyle.Small);
            _wind = body.Label("", KitTextStyle.Small);
            _news = body.Label("", KitTextStyle.Small);
            _chartHeight = -1f;
            FillHeight();
        }

        protected override void OnResized() => FillHeight();

        private void FillHeight()
        {
            if (_chartElement == null) return;
            float height = Mathf.Floor(Mathf.Max(140f, BodyHeight - OtherHeight));
            if (Mathf.Approximately(height, _chartHeight)) return;
            _chartHeight = height;
            _chartElement.Size(height: height, flexibleWidth: 1f);
        }

        protected override void Refresh()
        {
            var order = DockingOrder.Current;
            var chart = order?.Chart;
            var helm = order?.Helm;
            bool sailing = helm != null && chart != null && !chart.Ended;

            var wind = Wind.currentWind;
            float from = Mathf.Repeat(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg, 360f), speed = new Vector2(wind.x, wind.z).magnitude;
            _chart.Show(chart, order == null || order.Now == DockingOrder.Stage.None
                    ? "No docking yet: choose to dock when ordering a destination."
                    : "Ordered to dock; drawn when the way in is planned.",
                sailing ? helm.Order : float.NaN, speed > 0.05f ? from : float.NaN, F(from, "0") + "°, " + F(speed, "0.0") + " m/s");
            _follow.Selected = _chart.Following;

            if (chart == null)
            {
                _stage.Set(order == null ? "" : "Stage: " + order.Now);
                _helm.Set("");
                _wind.Set("");
                _news.Set("");
                return;
            }
            string stage = chart.Ended ? "ended" : order.Now.ToString();
            if (sailing)
                stage += helm.Struck ? ", sails struck" : helm.Tacking ? ", tacking" : helm.Joined ? ", on the route" : ", coming on to the route";
            _stage.Set(chart.Name + ": " + stage + "; planned " + chart.Plans + (chart.Plans == 1 ? " time" : " times"));
            _helm.Set(!sailing ? "" : F(helm.Remaining, "0") + " m to go, " + F(helm.OffRoute, "0.0") + " m off the route (most " + F(helm.MostOff, "0")
                + "), steering " + F(Mathf.Repeat(helm.Order, 360f), "0") + "°");
            var route = chart.Route;
            _wind.Set(route == null ? "" : "Planned for wind from " + F(route.Wind.From, "0") + "° at " + F(route.Wind.Speed, "0.0")
                + " m/s, no closer than " + F(route.Wind.Limit, "0") + "°; least clearance " + F(route.LeastClearance, "0.0") + " m");
            _news.Set(chart.News);
        }

        private static string F(float v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
    }
}
