using System.Collections.Generic;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// The developers' docking chart, north up: the harbour as the planner sees it, the routes, the track and the ship to
    /// scale. The wheel zooms about the pointer and a left-drag pans. The harbour is a texture made once per plan; the lines
    /// are one mesh, rebuilt after each <see cref="Show"/> and when the view changes. The colours are a sea chart's, whatever
    /// the theme. The window wraps it with <see cref="KitCustom"/>.
    /// </summary>
    internal sealed class KitDockingChart : MaskableGraphic, IPointerDownHandler, IInitializePotentialDragHandler,
        IBeginDragHandler, IDragHandler, IEndDragHandler, IScrollHandler
    {
        private static readonly Color32 Sea = new Color32(206, 226, 236, 255), Shoal = new Color32(128, 178, 204, 255),
            Ground = new Color32(214, 196, 150, 255), Other = new Color32(120, 110, 120, 255), Ink = new Color32(30, 34, 44, 255),
            Planned = new Color32(112, 48, 190, 255), Old = new Color32(112, 48, 190, 90), Sailed = new Color32(20, 110, 60, 255),
            Hull = new Color32(205, 40, 40, 255), Steer = new Color32(205, 40, 40, 150);

        private const float LeastScale = 0.05f, MostScale = 40f, ZoomPerNotch = 1.25f;
        /// <summary>The ship is never drawn shorter than this many pixels.</summary>
        private const float LeastShip = 14f;
        private const int FontSize = 12, MostVertices = 60000;

        private struct Key
        {
            internal string Text;
            internal Color32 Colour;
            internal float Thick;
        }

        private const float LegendWidth = 104f;
        private static readonly Key[] Legend =
        {
            new Key { Text = "Planned", Colour = Planned, Thick = 2.5f },
            new Key { Text = "Earlier plan", Colour = Old, Thick = 2f },
            new Key { Text = "Sailed", Colour = Sailed, Thick = 2.5f },
            new Key { Text = "Steering", Colour = Steer, Thick = 2f },
            new Key { Text = "Too shallow", Colour = Shoal, Thick = 9f },
            new Key { Text = "Land, quay", Colour = Ground, Thick = 9f },
            new Key { Text = "Other vessel", Colour = Other, Thick = 9f },
        };

        // ---- what to draw
        private DockingChart _chart;
        private bool _hasShip;
        private Vector2 _ship;
        private float _heading, _wind = float.NaN, _order = float.NaN;
        private string _windText = "", _empty = "";

        // ---- the view: metres at the middle, and metres per pixel
        private enum View { Fit, Follow, Free }
        private View _view = View.Fit;
        private Vector2 _middle;
        private float _scale = 2f;

        private RawImage _water;
        private Texture2D _texture;
        private HarbourPicture _drawn;
        private Lines _lines;
        private readonly List<Text> _labels = new List<Text>();
        private int _labelsUsed;
        private bool _dirty = true, _panning;

        internal static KitDockingChart Create(Transform parent)
        {
            var rect = KitElement.NewRect("DockingChart", parent);
            var chart = rect.gameObject.AddComponent<KitDockingChart>();
            chart.color = Sea;
            rect.gameObject.AddComponent<RectMask2D>();

            var water = KitElement.NewRect("Harbour", rect);
            water.anchorMin = water.anchorMax = water.pivot = Vector2.zero;
            chart._water = water.gameObject.AddComponent<RawImage>();
            chart._water.raycastTarget = false;
            chart._water.enabled = false;

            var lines = KitElement.NewRect("Lines", rect);
            lines.anchorMin = Vector2.zero;
            lines.anchorMax = Vector2.one;
            lines.offsetMin = lines.offsetMax = Vector2.zero;
            chart._lines = lines.gameObject.AddComponent<Lines>();
            chart._lines.raycastTarget = false;
            chart._lines.Owner = chart;
            return chart;
        }

        // ------------------------------------------------------------------ for the window

        internal bool Following => _view == View.Follow;

        /// <summary>The chart to draw (null for none, with a word why), the heading ordered and where the wind is from (NaN: not drawn).</summary>
        internal void Show(DockingChart chart, string empty, float order, float windFrom, string windText)
        {
            if (chart != _chart) _view = View.Fit;
            _chart = chart;
            _empty = empty;
            _order = order;
            _wind = windFrom;
            _windText = windText;
            _hasShip = false;
            if (chart != null) _hasShip = chart.TryShip(out _ship, out _heading);
            _dirty = true;
        }

        internal void Fit() => SetView(View.Fit);

        internal void Follow() => SetView(View.Follow);

        private void SetView(View view)
        {
            _view = view;
            _dirty = true;
        }

        // ------------------------------------------------------------------ Unity

        private void LateUpdate()
        {
            if (!_dirty) return;
            _dirty = false;
            _labelsUsed = 0;
            PlaceView();
            PlaceWater();
            PlaceLabels();
            for (int i = _labelsUsed; i < _labels.Count; i++)
                if (_labels[i].gameObject.activeSelf) _labels[i].gameObject.SetActive(false);
            _lines.SetVerticesDirty();
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            _dirty = true;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            if (_texture) Destroy(_texture);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            _panning = false;
        }

        // ------------------------------------------------------------------ the view

        private Vector2 Size => rectTransform.rect.size;

        /// <summary>Metres to pixels from the bottom left.</summary>
        private Vector2 ToPixels(Vector2 metres) => (metres - _middle) / _scale + Size * 0.5f;

        private void PlaceView()
        {
            if (_view == View.Follow && _hasShip) _middle = _ship;
            if (_view != View.Fit || _chart == null) return;
            bool any = false;
            Vector2 low = Vector2.zero, high = Vector2.zero;
            void Include(Vector2 p)
            {
                low = any ? Vector2.Min(low, p) : p;
                high = any ? Vector2.Max(high, p) : p;
                any = true;
            }
            if (_chart.Route != null)
                foreach (var p in _chart.Route.Points) Include(new Vector2(p.X, p.Z));
            foreach (var p in _chart.Track) Include(p);
            // After the docking she may be anywhere.
            if (_hasShip && !_chart.Ended) Include(_ship);
            var picture = _chart.Harbour;
            if (picture != null && _chart.Route == null)
            {
                Include(new Vector2(picture.X0, picture.Z0));
                Include(new Vector2(picture.X0 + picture.Width * picture.Cell, picture.Z0 + picture.Height * picture.Cell));
            }
            if (!any) return;
            var room = Size - new Vector2(50f, 70f);
            if (room.x < 20f || room.y < 20f) return;
            _middle = (low + high) * 0.5f;
            _scale = Mathf.Clamp(Mathf.Max((high.x - low.x) / room.x, (high.y - low.y) / room.y), 0.25f, MostScale);
        }

        private void PlaceWater()
        {
            var picture = _chart?.Harbour;
            _water.enabled = picture != null;
            if (picture == null) return;
            if (picture != _drawn)
            {
                _drawn = picture;
                if (_texture) Destroy(_texture);
                var pixels = new Color32[picture.Cells.Length];
                for (int i = 0; i < pixels.Length; i++)
                    switch (picture.Cells[i])
                    {
                        case HarbourGround.Land: pixels[i] = Ground; break;
                        case HarbourGround.Shallow: pixels[i] = Shoal; break;
                        case HarbourGround.Vessel: pixels[i] = Other; break;
                        default: pixels[i] = Sea; break;
                    }
                _texture = new Texture2D(picture.Width, picture.Height, TextureFormat.RGBA32, false)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                _texture.SetPixels32(pixels);
                _texture.Apply(false, true);
                _water.texture = _texture;
            }
            var rect = _water.rectTransform;
            rect.anchoredPosition = ToPixels(new Vector2(picture.X0, picture.Z0));
            rect.sizeDelta = new Vector2(picture.Width, picture.Height) * picture.Cell / _scale;
        }

        // ------------------------------------------------------------------ the lines

        private sealed class Lines : MaskableGraphic
        {
            internal KitDockingChart Owner;

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                if (Owner && Owner._chart != null) Owner.Draw(vh, rectTransform.rect.min);
            }
        }

        private void Draw(VertexHelper vh, Vector2 origin)
        {
            foreach (var route in _chart.Earlier) DrawRoute(vh, origin, route, Old, 1.5f);
            if (_chart.Route != null)
            {
                DrawRoute(vh, origin, _chart.Route, Planned, 2.5f);
                var berth = _chart.Route.Berth;
                if (berth != null) DrawHull(vh, origin, new Vector2(berth.LieX, berth.LieZ), berth.LieHeading, Planned, false);
            }
            var track = _chart.Track;
            for (int i = 1, from = 0; i < track.Count; i++)
            {
                // Points closer than the eye can tell are skipped.
                if (i < track.Count - 1 && (track[i] - track[from]).sqrMagnitude < 4f * _scale * _scale) continue;
                Line(vh, origin + ToPixels(track[from]), origin + ToPixels(track[i]), 2f, Sailed);
                from = i;
            }
            if (_hasShip)
            {
                var at = origin + ToPixels(_ship);
                if (!_chart.Ended && track.Count > 0) Line(vh, origin + ToPixels(track[track.Count - 1]), at, 2f, Sailed);
                if (!float.IsNaN(_order)) Line(vh, at, at + Towards(_order) * 60f, 1.5f, Steer);
                DrawHull(vh, origin, _ship, _heading, Hull, true);
            }

            // The wind in the top left corner, the scale in the bottom left one, the key in the top right one.
            var size = Size;
            if (!float.IsNaN(_wind))
            {
                var blows = Towards(_wind + 180f);
                var middle = origin + new Vector2(26f, size.y - 26f);
                var tip = middle + blows * 18f;
                Line(vh, middle - blows * 18f, tip, 2f, Ink);
                Line(vh, tip, tip - Towards(_wind + 180f + 28f) * 10f, 2f, Ink);
                Line(vh, tip, tip - Towards(_wind + 180f - 28f) * 10f, 2f, Ink);
            }
            float bar = ScaleMetres() / _scale;
            var left = origin + new Vector2(12f, 12f);
            Line(vh, left, left + new Vector2(bar, 0f), 2f, Ink);
            Line(vh, left, left + new Vector2(0f, 6f), 2f, Ink);
            Line(vh, left + new Vector2(bar, 0f), left + new Vector2(bar, 6f), 2f, Ink);
            for (int i = 0; i < Legend.Length; i++)
            {
                var p = origin + new Vector2(size.x - LegendWidth + 4f, size.y - 14f - i * 15f);
                Line(vh, p, p + new Vector2(16f, 0f), Legend[i].Thick, Legend[i].Colour);
            }
        }

        private void DrawRoute(VertexHelper vh, Vector2 origin, DockingRoute route, Color32 colour, float width)
        {
            var points = route.Points;
            for (int i = 1; i < points.Count; i++)
            {
                var b = origin + ToPixels(new Vector2(points[i].X, points[i].Z));
                Line(vh, origin + ToPixels(new Vector2(points[i - 1].X, points[i - 1].Z)), b, width, colour);
                // A square where a tack begins.
                if (points[i].Tack && !points[i - 1].Tack) Quad(vh, b, new Vector2(4f, 0f), new Vector2(0f, 4f), colour);
            }
        }

        // To scale from the hull that was planned for, until she would be too small to see.
        private void DrawHull(VertexHelper vh, Vector2 origin, Vector2 at, float heading, Color32 colour, bool filled)
        {
            var ship = _chart.Route?.Ship ?? new DockingShip();
            float pixelsPerMetre = Mathf.Max(1f / _scale, LeastShip / (ship.Bow + ship.Stern));
            Vector2 ahead = Towards(heading) * pixelsPerMetre, aside = new Vector2(ahead.y, -ahead.x) * ship.HalfBeam, p = origin + ToPixels(at);
            Vector2 bow = p + ahead * ship.Bow, shoulder = p + ahead * (ship.Bow * 0.45f), stern = p - ahead * ship.Stern;
            if (filled)
            {
                int n = vh.currentVertCount;
                if (n > MostVertices) return;
                foreach (var v in new[] { bow, shoulder + aside, stern + aside, stern - aside, shoulder - aside })
                    vh.AddVert(v, colour, Vector2.zero);
                vh.AddTriangle(n, n + 1, n + 4);
                vh.AddTriangle(n + 1, n + 2, n + 3);
                vh.AddTriangle(n + 1, n + 3, n + 4);
                return;
            }
            Line(vh, bow, shoulder + aside, 1.5f, colour);
            Line(vh, shoulder + aside, stern + aside, 1.5f, colour);
            Line(vh, stern + aside, stern - aside, 1.5f, colour);
            Line(vh, stern - aside, shoulder - aside, 1.5f, colour);
            Line(vh, shoulder - aside, bow, 1.5f, colour);
        }

        private static Vector2 Towards(float heading) => new Vector2(Mathf.Sin(heading * Mathf.Deg2Rad), Mathf.Cos(heading * Mathf.Deg2Rad));

        private static void Line(VertexHelper vh, Vector2 a, Vector2 b, float width, Color32 colour)
        {
            var along = b - a;
            float length = along.magnitude;
            if (length < 0.01f) return;
            var across = new Vector2(-along.y, along.x) * (width * 0.5f / length);
            // A little longer than asked, so that the pieces of a bend meet.
            Quad(vh, (a + b) * 0.5f, along * ((length * 0.5f + width * 0.25f) / length), across, colour);
        }

        private static void Quad(VertexHelper vh, Vector2 middle, Vector2 half, Vector2 side, Color32 colour)
        {
            int n = vh.currentVertCount;
            if (n > MostVertices) return; // a mesh holds 65000
            vh.AddVert(middle - half - side, colour, Vector2.zero);
            vh.AddVert(middle - half + side, colour, Vector2.zero);
            vh.AddVert(middle + half + side, colour, Vector2.zero);
            vh.AddVert(middle + half - side, colour, Vector2.zero);
            vh.AddTriangle(n, n + 1, n + 2);
            vh.AddTriangle(n + 2, n + 3, n);
        }

        // ------------------------------------------------------------------ the words

        /// <summary>The longest round distance that fits in 120 pixels.</summary>
        private float ScaleMetres()
        {
            float most = 120f * _scale, ten = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(most)));
            return most >= 5f * ten ? 5f * ten : most >= 2f * ten ? 2f * ten : ten;
        }

        private void PlaceLabels()
        {
            var size = Size;
            if (_chart == null)
            {
                Write(new Vector2(10f, size.y * 0.5f - 10f), size.x - 20f, _empty, TextAnchor.MiddleCenter);
                return;
            }
            Write(new Vector2(50f, size.y - 34f), 130f, _windText, TextAnchor.MiddleLeft);
            Write(new Vector2(18f, 16f), 130f, ScaleMetres().ToString("0.##") + " m", TextAnchor.MiddleLeft);
            for (int i = 0; i < Legend.Length; i++)
                Write(new Vector2(size.x - LegendWidth + 24f, size.y - 22f - i * 15f), LegendWidth - 24f, Legend[i].Text, TextAnchor.MiddleLeft);
        }

        private void Write(Vector2 at, float width, string value, TextAnchor anchor)
        {
            Text label;
            if (_labelsUsed < _labels.Count)
                label = _labels[_labelsUsed];
            else
            {
                var rect = KitElement.NewRect("Label", transform);
                rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
                label = rect.gameObject.AddComponent<Text>();
                label.raycastTarget = false;
                label.fontSize = FontSize;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.verticalOverflow = VerticalWrapMode.Overflow;
                label.supportRichText = false;
                label.color = Ink;
                _labels.Add(label);
            }
            _labelsUsed++;
            if (!label.gameObject.activeSelf) label.gameObject.SetActive(true);
            var font = KitTheme.ButtonFont;
            if (label.font != font) label.font = font;
            if (label.text != value) label.text = value;
            if (label.alignment != anchor) label.alignment = anchor;
            label.rectTransform.anchoredPosition = at;
            label.rectTransform.sizeDelta = new Vector2(width, 16f);
        }

        // ------------------------------------------------------------------ the mouse

        public void OnScroll(PointerEventData e)
        {
            if (_chart == null || Mathf.Approximately(e.scrollDelta.y, 0f)
                || !RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position, e.enterEventCamera, out var local)) return;
            var fromMiddle = local - rectTransform.rect.center;
            float was = _scale;
            _scale = Mathf.Clamp(_scale * Mathf.Pow(ZoomPerNotch, -e.scrollDelta.y), LeastScale, MostScale);
            if (_view != View.Follow)
            {
                _middle += fromMiddle * (was - _scale);
                _view = View.Free;
            }
            _dirty = true;
        }

        public void OnPointerDown(PointerEventData e)
        {
            // The window raises itself on a click in its body.
            if (transform.parent) ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, e, ExecuteEvents.pointerDownHandler);
        }

        public void OnInitializePotentialDrag(PointerEventData e) => e.useDragThreshold = false;

        public void OnBeginDrag(PointerEventData e) => _panning = e.button == PointerEventData.InputButton.Left && _chart != null;

        public void OnDrag(PointerEventData e)
        {
            if (!_panning
                || !RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position, e.pressEventCamera, out var now)
                || !RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position - e.delta, e.pressEventCamera, out var last)) return;
            _middle -= (now - last) * _scale;
            _view = View.Free;
            _dirty = true;
        }

        public void OnEndDrag(PointerEventData e) => _panning = false;
    }
}
