using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// The Navigator Map's chart (architecture step 10): a square lat/lon plot with a one-degree grid, the charted
    /// islands (circles) and the ship's fixes (crosses, the latest in red), with wheel zoom about the pointer and
    /// left-drag pan. The lines are one mesh built in <see cref="OnPopulateMesh"/> and the labels are pooled Texts;
    /// both are rebuilt only when the data, the view, the size or the theme change, never per frame.
    /// The window wraps it with <see cref="KitCustom"/>.
    /// </summary>
    public sealed class KitNavigatorChart : MaskableGraphic, IPointerDownHandler, IPointerUpHandler,
        IInitializePotentialDragHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
    {
        public struct ShipPoint
        {
            public float Lon;
            public float Lat;
            public string Label;
        }

        public struct IslandPoint
        {
            public float Lon;
            public float Lat;
            public string Label;
        }

        private const float DefaultViewSpanDegrees = 4f;
        private const float ZoomFactorPerWheelStep = 1.2f;
        // IMGUI reported a wheel notch as a delta of 3 (lines); uGUI reports 1 per notch, scrolling up positive.
        private const float ImguiWheelDeltaPerNotch = 3f;
        private const float GridStepDegrees = 1f;
        // A guard against zooming far out building thousands of grid lines and labels.
        private const int MaxGridLinesPerAxis = 400;

        // The smallest of 1, 2, 5, 10, 20, ... degrees whose labels are at least minPixels apart.
        private static int LabelEvery(float pixelsPerDegree, float minPixels)
        {
            int[] steps = { 1, 2, 5, 10, 20, 50, 100 };
            foreach (int step in steps)
                if (step * pixelsPerDegree >= minPixels)
                    return step;
            return 100;
        }
        private const int LabelFontSize = 13;

        private readonly List<ShipPoint> _ships = new List<ShipPoint>();
        private readonly List<IslandPoint> _islands = new List<IslandPoint>();

        // The view (the old window's _hasCustomView/_viewCenter*/_viewSpan*; the span is square).
        private bool _hasCustomView;
        private float _viewCenterLon;
        private float _viewCenterLat;
        private float _viewSpan;
        private bool _panning;
        private bool _forwardingDrag;

        // The last layout, in "top-left" space (x right, y down, from the rect's top-left corner, as IMGUI drew it).
        private bool _dirty = true;
        private bool _interactive;
        private Rect _plot;
        private MapBounds _bounds;
        private bool _hasFrame;
        private Rect _frame;
        private Color _frameColor;
        private readonly List<Segment> _segments = new List<Segment>();
        private readonly List<Text> _labels = new List<Text>();
        private int _labelsUsed;

        private struct Segment
        {
            public Vector2 A;
            public Vector2 B;
            public float Thickness;
            public Color32 Color;
        }

        /// <summary>Makes a chart under <paramref name="parent"/> (wrap its GameObject with KitCustom).</summary>
        public static KitNavigatorChart Create(Transform parent)
        {
            var rect = KitElement.NewRect("NavigatorChart", parent);
            var chart = rect.gameObject.AddComponent<KitNavigatorChart>();
            chart.raycastTarget = true;
            return chart;
        }

        // ------------------------------------------------------------------ for the window

        /// <summary>The fixes to draw (oldest first; the last is the latest) and the islands. Copied.</summary>
        public void SetData(List<ShipPoint> ships, List<IslandPoint> islands)
        {
            _ships.Clear();
            if (ships != null) _ships.AddRange(ships);
            _islands.Clear();
            if (islands != null) _islands.AddRange(islands);
            _dirty = true;
        }

        public void ZoomTo(float lon, float lat)
        {
            _hasCustomView = true;
            _viewCenterLon = lon;
            _viewCenterLat = lat;
            _viewSpan = DefaultViewSpanDegrees;
            _dirty = true;
        }

        public void FitAll()
        {
            _hasCustomView = false;
            _dirty = true;
        }

        /// <summary>The theme changed: recolour on the next frame.</summary>
        public void ApplyTheme() => _dirty = true;

        // ------------------------------------------------------------------ Unity

        private void LateUpdate()
        {
            if (!_dirty)
                return;
            _dirty = false;
            Relayout();
            SetVerticesDirty();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            _dirty = true;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = rectTransform.rect;
            if (_hasFrame)
            {
                Color32 c = _frameColor;
                Vector2 tl = ToLocal(r, new Vector2(_frame.xMin, _frame.yMin));
                Vector2 br = ToLocal(r, new Vector2(_frame.xMax, _frame.yMax));
                AddQuad(vh, new Vector2(tl.x, br.y), tl, new Vector2(br.x, tl.y), br, c);
            }

            for (int i = 0; i < _segments.Count; i++)
            {
                var s = _segments[i];
                Vector2 a = ToLocal(r, s.A);
                Vector2 b = ToLocal(r, s.B);
                Vector2 d = b - a;
                float length = d.magnitude;
                if (length <= 0f)
                    continue;
                Vector2 n = new Vector2(-d.y, d.x) / length * (s.Thickness * 0.5f);
                AddQuad(vh, a - n, a + n, b + n, b - n, s.Color);
            }
        }

        private static Vector2 ToLocal(Rect r, Vector2 topLeft) => new Vector2(r.xMin + topLeft.x, r.yMax - topLeft.y);

        private static void AddQuad(VertexHelper vh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color32 color)
        {
            int i = vh.currentVertCount;
            vh.AddVert(a, color, Vector2.zero);
            vh.AddVert(b, color, Vector2.zero);
            vh.AddVert(c, color, Vector2.zero);
            vh.AddVert(d, color, Vector2.zero);
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i + 2, i + 3, i);
        }

        // ------------------------------------------------------------------ layout (the old DrawChart)

        private void Relayout()
        {
            _segments.Clear();
            _labelsUsed = 0;
            _hasFrame = false;
            _interactive = false;

            Rect rect = rectTransform.rect;
            float availableWidth = rect.width - 96f;
            float availableHeight = rect.height - 78f;
            float plotSize = Mathf.Min(availableWidth, availableHeight);
            _plot = new Rect(
                68f + (availableWidth - plotSize) * 0.5f,
                30f + (availableHeight - plotSize) * 0.5f,
                plotSize,
                plotSize);
            if (_plot.width <= 40f || _plot.height <= 40f)
            {
                HideUnusedLabels();
                return;
            }

            bool dark = KitTheme.Dark;
            Color text = KitTheme.Text;
            _frame = new Rect(_plot.x - 58f, _plot.y - 24f, _plot.width + 82f, _plot.height + 64f);
            _frameColor = KitTheme.Field;
            _hasFrame = true;

            if (_ships.Count == 0 && _islands.Count == 0)
            {
                PlaceLabel(_plot, "No map fixes yet.", TextAnchor.MiddleCenter, false, text);
                HideUnusedLabels();
                return;
            }

            _bounds = GetViewBounds(CalculateBounds());
            _interactive = true;
            DrawGrid(dark, text);

            Color islandColor = GetIslandColor(dark);
            for (int i = 0; i < _islands.Count; i++)
            {
                var island = _islands[i];
                if (!_bounds.Contains(island.Lon, island.Lat))
                    continue;
                Vector2 point = Project(_plot, _bounds, island.Lon, island.Lat);
                if (!IsPointVisible(_plot, point, 24f))
                    continue;
                AddCircle(point, 6f, islandColor, 2f);
                PlaceLabel(new Rect(point.x + 8f, point.y - 10f, 150f, 20f), island.Label, TextAnchor.MiddleLeft, true, text);
            }

            Color shipColor = GetShipFixColor(dark);
            Color latestColor = GetLatestShipFixColor();
            for (int i = 0; i < _ships.Count; i++)
            {
                var fix = _ships[i];
                if (!_bounds.Contains(fix.Lon, fix.Lat))
                    continue;
                Vector2 point = Project(_plot, _bounds, fix.Lon, fix.Lat);
                if (!IsPointVisible(_plot, point, 24f))
                    continue;
                bool isLatest = i == _ships.Count - 1;
                AddX(point, 6f, isLatest ? latestColor : shipColor, 2f);
                PlaceLabel(new Rect(point.x + 8f, point.y - 10f, 110f, 20f), fix.Label, TextAnchor.MiddleLeft, true,
                           isLatest ? latestColor : text);
            }

            PlaceLabel(new Rect(_plot.x, _plot.yMax + 34f, _plot.width, 20f), "Longitude", TextAnchor.MiddleCenter, false, text);
            PlaceLabel(new Rect(8f, _plot.y - 26f, 58f, 20f), "Latitude", TextAnchor.MiddleCenter, false, text);
            HideUnusedLabels();
        }

        private void DrawGrid(bool dark, Color text)
        {
            Color grid = GetGridColor(dark);
            Color axis = GetAxisColor(dark);

            // Every grid line is drawn, but only every n-th is labelled, so labels keep their distance when zoomed out.
            int lonLabelEvery = LabelEvery(_plot.width / Mathf.Max(0.001f, _bounds.MaxLon - _bounds.MinLon), 34f);
            int latLabelEvery = LabelEvery(_plot.height / Mathf.Max(0.001f, _bounds.MaxLat - _bounds.MinLat), 18f);

            int lines = 0;
            for (float lon = Mathf.Ceil(_bounds.MinLon); lon <= _bounds.MaxLon + 0.001f && lines < MaxGridLinesPerAxis; lon += GridStepDegrees, lines++)
            {
                float x = Project(_plot, _bounds, lon, _bounds.MinLat).x;
                AddLine(new Vector2(x, _plot.yMin), new Vector2(x, _plot.yMax), grid, 1f);
                if (Mathf.RoundToInt(lon) % lonLabelEvery == 0)
                    PlaceLabel(new Rect(x - 30f, _plot.yMax + 8f, 60f, 20f), FormatCoord(lon), TextAnchor.MiddleCenter, false, text);
            }

            lines = 0;
            for (float lat = Mathf.Ceil(_bounds.MinLat); lat <= _bounds.MaxLat + 0.001f && lines < MaxGridLinesPerAxis; lat += GridStepDegrees, lines++)
            {
                float y = Project(_plot, _bounds, _bounds.MinLon, lat).y;
                AddLine(new Vector2(_plot.xMin, y), new Vector2(_plot.xMax, y), grid, 1f);
                if (Mathf.RoundToInt(lat) % latLabelEvery == 0)
                    PlaceLabel(new Rect(_plot.xMin - 62f, y - 10f, 54f, 20f), FormatCoord(lat), TextAnchor.MiddleCenter, false, text);
            }

            if (_bounds.MinLon <= 0f && _bounds.MaxLon >= 0f)
            {
                float axisX = Project(_plot, _bounds, 0f, _bounds.MinLat).x;
                AddLine(new Vector2(axisX, _plot.yMin), new Vector2(axisX, _plot.yMax), axis, 2f);
            }

            if (_bounds.MinLat <= 0f && _bounds.MaxLat >= 0f)
            {
                float axisY = Project(_plot, _bounds, _bounds.MinLon, 0f).y;
                AddLine(new Vector2(_plot.xMin, axisY), new Vector2(_plot.xMax, axisY), axis, 2f);
            }
        }

        private void AddLine(Vector2 a, Vector2 b, Color color, float thickness)
        {
            _segments.Add(new Segment { A = a, B = b, Thickness = thickness, Color = color });
        }

        private void AddX(Vector2 center, float radius, Color color, float thickness)
        {
            AddLine(new Vector2(center.x - radius, center.y - radius), new Vector2(center.x + radius, center.y + radius), color, thickness);
            AddLine(new Vector2(center.x - radius, center.y + radius), new Vector2(center.x + radius, center.y - radius), color, thickness);
        }

        private void AddCircle(Vector2 center, float radius, Color color, float thickness)
        {
            const int segments = 24;
            Vector2 previous = center + new Vector2(radius, 0f);
            for (int i = 1; i <= segments; i++)
            {
                float angle = i * Mathf.PI * 2f / segments;
                Vector2 next = center + new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
                AddLine(previous, next, color, thickness);
                previous = next;
            }
        }

        // ------------------------------------------------------------------ labels (pooled)

        private void PlaceLabel(Rect r, string value, TextAnchor anchor, bool bold, Color color)
        {
            Text label;
            if (_labelsUsed < _labels.Count)
            {
                label = _labels[_labelsUsed];
            }
            else
            {
                var labelRect = KitElement.NewRect("Label", transform);
                labelRect.anchorMin = labelRect.anchorMax = labelRect.pivot = new Vector2(0f, 1f);
                label = labelRect.gameObject.AddComponent<Text>();
                label.raycastTarget = false;
                label.fontSize = LabelFontSize;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.verticalOverflow = VerticalWrapMode.Overflow;
                label.supportRichText = false;
                _labels.Add(label);
            }
            _labelsUsed++;

            if (!label.gameObject.activeSelf) label.gameObject.SetActive(true);
            var font = KitTheme.ButtonFont;
            if (label.font != font) label.font = font;
            if (label.text != value) label.text = value;
            if (label.alignment != anchor) label.alignment = anchor;
            var style = bold ? FontStyle.Bold : FontStyle.Normal;
            if (label.fontStyle != style) label.fontStyle = style;
            if (label.color != color) label.color = color;
            var rt = label.rectTransform;
            var position = new Vector2(r.x, -r.y);
            if (rt.anchoredPosition != position) rt.anchoredPosition = position;
            if (rt.sizeDelta != r.size) rt.sizeDelta = r.size;
        }

        private void HideUnusedLabels()
        {
            for (int i = _labelsUsed; i < _labels.Count; i++)
                if (_labels[i].gameObject.activeSelf)
                    _labels[i].gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ input (the old HandleMapInput)

        private bool TryGetTopLeft(Vector2 screen, Camera eventCamera, out Vector2 topLeft)
        {
            topLeft = default(Vector2);
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screen, eventCamera, out var local))
                return false;
            Rect r = rectTransform.rect;
            topLeft = new Vector2(local.x - r.xMin, r.yMax - local.y);
            return true;
        }

        public void OnScroll(PointerEventData e)
        {
            if (!_interactive || !TryGetTopLeft(e.position, e.enterEventCamera, out var mouse) || !_plot.Contains(mouse))
            {
                // Off the plot the wheel scrolls the window, as anywhere else in it.
                if (transform.parent)
                    ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.scrollHandler);
                return;
            }

            float wheel = -e.scrollDelta.y * ImguiWheelDeltaPerNotch;
            if (Mathf.Approximately(wheel, 0f))
                return;
            Vector2 before = Unproject(_plot, _bounds, mouse);
            float zoomFactor = Mathf.Pow(ZoomFactorPerWheelStep, wheel);
            _hasCustomView = true;
            float span = Mathf.Max(float.Epsilon, _bounds.LonSpan * zoomFactor);
            _viewSpan = span;

            MapBounds zoomed = BoundsFromCenter(_viewCenterLon, _viewCenterLat, span);
            Vector2 after = Unproject(_plot, zoomed, mouse);
            _viewCenterLon += before.x - after.x;
            _viewCenterLat += before.y - after.y;
            _dirty = true;
        }

        public void OnPointerDown(PointerEventData e)
        {
            // The window raises itself on a click in its body; pass the press on so clicking the chart does too.
            if (transform.parent)
                ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.pointerDownHandler);

            if (e.button != PointerEventData.InputButton.Left || !_interactive
                || !TryGetTopLeft(e.position, e.pressEventCamera, out var mouse) || !_plot.Contains(mouse))
                return;
            _panning = true;
            _hasCustomView = true;
        }

        public void OnPointerUp(PointerEventData e)
        {
            if (e.button == PointerEventData.InputButton.Left)
                _panning = false;
        }

        public void OnInitializePotentialDrag(PointerEventData e)
        {
            if (_panning)
                e.useDragThreshold = false;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            _forwardingDrag = !_panning;
            if (_forwardingDrag && transform.parent)
                ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.beginDragHandler);
        }

        public void OnDrag(PointerEventData e)
        {
            if (_forwardingDrag)
            {
                if (transform.parent)
                    ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.dragHandler);
                return;
            }
            if (!_panning || e.button != PointerEventData.InputButton.Left)
                return;
            if (!TryGetTopLeft(e.position, e.pressEventCamera, out var now)
                || !TryGetTopLeft(e.position - e.delta, e.pressEventCamera, out var last))
                return;
            Vector2 delta = now - last;
            if (_plot.width <= 0f || _plot.height <= 0f)
                return;
            _viewCenterLon -= delta.x / _plot.width * _bounds.LonSpan;
            _viewCenterLat += delta.y / _plot.height * _bounds.LatSpan;
            _dirty = true;
        }

        public void OnEndDrag(PointerEventData e)
        {
            if (_forwardingDrag && transform.parent)
                ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.endDragHandler);
            _forwardingDrag = false;
            if (e.button == PointerEventData.InputButton.Left)
                _panning = false;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            _panning = false;
            _forwardingDrag = false;
        }

        // ------------------------------------------------------------------ view maths (unchanged from the IMGUI window)

        private MapBounds CalculateBounds()
        {
            float minLon = 0f, maxLon = 0f, minLat = 0f, maxLat = 0f;
            bool hasPoint = false;
            for (int i = 0; i < _ships.Count; i++)
                IncludePoint(_ships[i].Lon, _ships[i].Lat, ref minLon, ref maxLon, ref minLat, ref maxLat, ref hasPoint);
            for (int i = 0; i < _islands.Count; i++)
                IncludePoint(_islands[i].Lon, _islands[i].Lat, ref minLon, ref maxLon, ref minLat, ref maxLat, ref hasPoint);
            ExpandRange(ref minLon, ref maxLon);
            ExpandRange(ref minLat, ref maxLat);
            return new MapBounds(minLon, maxLon, minLat, maxLat);
        }

        private static void IncludePoint(float lon, float lat, ref float minLon, ref float maxLon, ref float minLat, ref float maxLat, ref bool hasPoint)
        {
            if (!hasPoint)
            {
                minLon = maxLon = lon;
                minLat = maxLat = lat;
                hasPoint = true;
                return;
            }
            minLon = Mathf.Min(minLon, lon);
            maxLon = Mathf.Max(maxLon, lon);
            minLat = Mathf.Min(minLat, lat);
            maxLat = Mathf.Max(maxLat, lat);
        }

        private static void ExpandRange(ref float min, ref float max)
        {
            float span = max - min;
            if (span < DefaultViewSpanDegrees)
            {
                float mid = (min + max) * 0.5f;
                min = mid - DefaultViewSpanDegrees * 0.5f;
                max = mid + DefaultViewSpanDegrees * 0.5f;
            }
            else
            {
                float padding = Mathf.Max(1f, span * 0.1f);
                min -= padding;
                max += padding;
            }
            min = Mathf.Floor(min);
            max = Mathf.Ceil(max);
        }

        private MapBounds GetViewBounds(MapBounds dataBounds)
        {
            if (!_hasCustomView)
            {
                _viewCenterLon = (dataBounds.MinLon + dataBounds.MaxLon) * 0.5f;
                _viewCenterLat = (dataBounds.MinLat + dataBounds.MaxLat) * 0.5f;
                _viewSpan = Mathf.Max(DefaultViewSpanDegrees, dataBounds.LonSpan, dataBounds.LatSpan);
            }
            _viewSpan = Mathf.Max(float.Epsilon, _viewSpan);
            return BoundsFromCenter(_viewCenterLon, _viewCenterLat, _viewSpan);
        }

        private static MapBounds BoundsFromCenter(float centerLon, float centerLat, float span)
        {
            span = Mathf.Max(float.Epsilon, span);
            return new MapBounds(centerLon - span * 0.5f, centerLon + span * 0.5f, centerLat - span * 0.5f, centerLat + span * 0.5f);
        }

        private static Vector2 Project(Rect plot, MapBounds bounds, float lon, float lat)
        {
            float x = Mathf.Lerp(plot.xMin, plot.xMax, Mathf.InverseLerp(bounds.MinLon, bounds.MaxLon, lon));
            float y = Mathf.Lerp(plot.yMax, plot.yMin, Mathf.InverseLerp(bounds.MinLat, bounds.MaxLat, lat));
            return new Vector2(x, y);
        }

        private static Vector2 Unproject(Rect plot, MapBounds bounds, Vector2 point)
        {
            float lon = Mathf.Lerp(bounds.MinLon, bounds.MaxLon, Mathf.InverseLerp(plot.xMin, plot.xMax, point.x));
            float lat = Mathf.Lerp(bounds.MaxLat, bounds.MinLat, Mathf.InverseLerp(plot.yMin, plot.yMax, point.y));
            return new Vector2(lon, lat);
        }

        private static bool IsPointVisible(Rect plot, Vector2 point, float padding)
        {
            return point.x >= plot.xMin - padding
                && point.x <= plot.xMax + padding
                && point.y >= plot.yMin - padding
                && point.y <= plot.yMax + padding;
        }

        private static string FormatCoord(float value) => value.ToString("0");

        private static Color GetShipFixColor(bool dark) =>
            dark ? new Color(0.58f, 0.92f, 1f) : new Color(0.05f, 0.34f, 0.68f);

        private static Color GetLatestShipFixColor() => Color.red;

        private static Color GetIslandColor(bool dark) =>
            dark ? new Color(1f, 0.82f, 0.35f) : new Color(0.46f, 0.22f, 0.04f);

        private static Color GetGridColor(bool dark) =>
            dark ? new Color(0.75f, 0.68f, 0.56f, 0.28f) : new Color(0f, 0f, 0f, 0.2f);

        private static Color GetAxisColor(bool dark) =>
            dark ? new Color(0.86f, 0.8f, 0.68f, 0.65f) : new Color(0f, 0f, 0f, 0.45f);

        private struct MapBounds
        {
            internal readonly float MinLon;
            internal readonly float MaxLon;
            internal readonly float MinLat;
            internal readonly float MaxLat;
            internal float LonSpan => MaxLon - MinLon;
            internal float LatSpan => MaxLat - MinLat;

            internal bool Contains(float lon, float lat) =>
                lon >= MinLon && lon <= MaxLon && lat >= MinLat && lat <= MaxLat;

            internal MapBounds(float minLon, float maxLon, float minLat, float maxLat)
            {
                MinLon = minLon;
                MaxLon = maxLon;
                MinLat = minLat;
                MaxLat = maxLat;
            }
        }
    }
}
