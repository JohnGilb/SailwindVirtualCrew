using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// Draws the command wheel: a ring of slices centred on the screen with Cancel in the middle, a title above (what
    /// the order is for) and a caption below (the highlighted order). One screen-space canvas on the runtime host,
    /// laid out in 1920x1080 reference units. It only draws; <see cref="CommandWheelController"/> owns input.
    /// </summary>
    internal sealed class CommandWheelOverlay
    {
        // Geometry, in canvas units (1080 tall).
        internal const float InnerRadius = 74f;
        private const float BaseOuterRadius = 270f;
        private const float BaseLabelRadius = 178f;
        /// <summary>A wheel of more slices than this is drawn larger (a Breathing Lateens lateen has sixteen).</summary>
        private const int LargeWheelSlices = 12;
        private const float LargeWheelScale = 1.3f;
        private const float RimWidth = 11f;
        private const float GapDegrees = 1.4f;
        /// <summary>Gap between two groups' slices: room for both borders and a little sea between.</summary>
        private const float GroupGapDegrees = 7f;
        /// <summary>A group's border, just outside its slices: a dark band so it shows on a bright sky, with a light line along its middle.</summary>
        private const float BorderBackWidth = 6f;
        private const float BorderLineWidth = 2.5f;
        private const float OpenSeconds = 0.12f;

        private static readonly Color Fill = new Color(0.055f, 0.086f, 0.118f, 0.78f);
        private static readonly Color Highlight = new Color(0.878f, 0.667f, 0.29f, 0.95f);
        private static readonly Color TextColor = new Color(0.933f, 0.949f, 0.957f, 1f);
        private static readonly Color SubTextColor = new Color(0.933f, 0.949f, 0.957f, 0.66f);
        private static readonly Color HighlightText = new Color(0.10f, 0.08f, 0.035f, 1f);
        private static readonly Color CancelHighlight = new Color(1f, 1f, 1f, 0.9f);
        private static readonly Color PortRim = new Color(0.816f, 0.275f, 0.235f, 1f);
        private static readonly Color StarboardRim = new Color(0.243f, 0.65f, 0.353f, 1f);
        private static readonly Color GroupBorder = new Color(0.933f, 0.949f, 0.957f, 0.9f);
        private static readonly Color GroupBorderBack = new Color(0.055f, 0.086f, 0.118f, 0.85f);

        private GameObject _root;
        private Canvas _canvas;
        private CanvasGroup _group;
        private RectTransform _wheel;
        private Text _title, _caption;
        private WheelRingGraphic _cancel;
        private Image _crossA, _crossB;
        private Text _cancelText;
        private readonly List<Slice> _slices = new List<Slice>();
        private readonly List<Border> _borders = new List<Border>();
        private float _shownAt;
        private int _highlight = int.MinValue;

        private sealed class Slice
        {
            public WheelRingGraphic Body;
            public Text Top, Sub;
            public Image Marker;
            public WheelOption Option;
            /// <summary>The group border round this slice, if any.</summary>
            public Border Border;
        }

        private sealed class Border
        {
            public WheelOutlineGraphic Outline;
        }

        internal bool IsShown => _root != null && _root.activeSelf;

        /// <summary>Screen pixels per canvas unit.</summary>
        internal float ScaleFactor => _canvas != null ? _canvas.scaleFactor : Screen.height / 1080f;

        internal void Show(string title, IList<WheelOption> options, ICollection<string> currentIds)
        {
            EnsureRoot();
            Clear();
            _title.text = title ?? "";
            _caption.text = options.Count == 0 ? "No orders available" : "";

            int n = options.Count;
            float step = CommandWheel.SliceDegrees(n);
            float size = n > LargeWheelSlices ? LargeWheelScale : 1f;
            float OuterRadius = BaseOuterRadius * size, LabelRadius = BaseLabelRadius * size;
            _wheel.sizeDelta = new Vector2(OuterRadius * 2f, OuterRadius * 2f);
            ((RectTransform)_title.transform).anchoredPosition = new Vector2(0f, OuterRadius + 34f);
            ((RectTransform)_caption.transform).anchoredPosition = new Vector2(0f, -OuterRadius - 38f);

            // Groups: each run of related slices sits a little apart from its neighbours inside one border.
            var runs = CommandWheel.GroupRuns(options);
            var runOf = new int[n];
            for (int i = 0; i < n; i++)
                runOf[i] = -1;
            for (int r = 0; r < runs.Count; r++)
                for (int k = 0; k < runs[r].Count; k++)
                    runOf[(runs[r].Start + k) % n] = r;
            // Half the gap at the edge before slice i (between slice i-1 and i).
            float HalfGapBefore(int i) => (runOf[i] != runOf[(i + n - 1) % n] ? GroupGapDegrees : GapDegrees) / 2f;
            var borders = new Border[runs.Count];
            for (int r = 0; r < runs.Count; r++)
            {
                int first = runs[r].Start, last = (runs[r].Start + runs[r].Count - 1) % n;
                float b0 = CommandWheel.SliceCenterDegrees(first, n) - step / 2f + HalfGapBefore(first);
                float b1 = CommandWheel.SliceCenterDegrees(first, n) + (runs[r].Count - 0.5f) * step - HalfGapBefore((last + 1) % n);
                NewOutline("VC_WheelGroupBack_" + runs[r].Group, b0, b1, InnerRadius + 3f, OuterRadius, 0f, BorderBackWidth).color = GroupBorderBack;
                var outline = NewOutline("VC_WheelGroup_" + runs[r].Group, b0, b1, InnerRadius + 3f, OuterRadius,
                    (BorderBackWidth - BorderLineWidth) / 2f, BorderLineWidth);
                borders[r] = new Border { Outline = outline };
                _borders.Add(borders[r]);
            }

            if (n == 0)
            {
                // Only Cancel: a faint outline shows where the orders would be.
                var outline = NewRing("VC_WheelEmpty", 0f, 360f, OuterRadius - 2f, OuterRadius);
                outline.color = new Color(1f, 1f, 1f, 0.3f);
            }
            for (int i = 0; i < n; i++)
            {
                var option = options[i];
                float centre = CommandWheel.SliceCenterDegrees(i, n);
                float a0 = n == 1 ? 0f : centre - step / 2f + HalfGapBefore(i);
                float a1 = n == 1 ? 360f : centre + step / 2f - HalfGapBefore((i + 1) % n);
                var slice = new Slice { Option = option, Border = runOf[i] >= 0 ? borders[runOf[i]] : null };
                slice.Body = NewRing("VC_WheelSlice_" + option.Id, a0, a1, InnerRadius + 3f, OuterRadius);
                Color? rim = RimColor(option);
                if (rim.HasValue)
                    NewRing("VC_WheelRim_" + option.Id, a0, a1, OuterRadius - RimWidth, OuterRadius).color = rim.Value;

                // A single option fills the ring: its label sits at the top.
                Vector2 at = Polar(LabelRadius, n == 1 ? 0f : centre);
                bool value = option.Top.Contains("/");
                int topSize = option.EvenLines ? 30 : value ? 44 : 30;
                int subSize = option.EvenLines ? 30 : 20;
                float topY = option.EvenLines ? 17f : value ? 10f : 8f;
                float subY = option.EvenLines ? -17f : value ? -24f : -20f;
                slice.Top = NewText("VC_WheelTop", option.Top, topSize, at + new Vector2(0f, topY), _wheel);
                slice.Sub = NewText("VC_WheelSub", option.Sub, subSize, at + new Vector2(0f, subY), _wheel);
                // The game's font is wide: narrow slices (nine or ten round the wheel) shrink their words to fit.
                float room = n <= 2 ? 300f : 2f * LabelRadius * Mathf.Sin(step * 0.5f * Mathf.Deg2Rad) * 0.88f;
                FitWidth(slice.Top, room);
                FitWidth(slice.Sub, room);
                if (option.EvenLines)
                    slice.Top.fontSize = slice.Sub.fontSize = Mathf.Min(slice.Top.fontSize, slice.Sub.fontSize);
                if (currentIds != null && currentIds.Contains(option.Id))
                {
                    slice.Marker = NewImage("VC_WheelCurrent", Polar(OuterRadius - 26f, n == 1 ? 0f : centre), new Vector2(10f, 10f), 45f);
                }
                _slices.Add(slice);
            }

            // Cancel sits on top of the slices.
            _cancel = NewRing("VC_WheelCancel", 0f, 360f, 0f, InnerRadius);
            _crossA = NewImage("VC_WheelCrossA", new Vector2(0f, 12f), new Vector2(26f, 3.5f), 45f);
            _crossB = NewImage("VC_WheelCrossB", new Vector2(0f, 12f), new Vector2(26f, 3.5f), -45f);
            _cancelText = NewText("VC_WheelCancelText", "CANCEL", 19, new Vector2(0f, -20f), _wheel);

            _highlight = int.MinValue;
            SetHighlight(CommandWheel.Cancel - 1);
            _shownAt = Time.unscaledTime;
            _root.SetActive(true);
            Animate();
        }

        /// <summary>Marks a slice (or <see cref="CommandWheel.Cancel"/>); anything below Cancel marks nothing.</summary>
        internal void SetHighlight(int index)
        {
            if (index == _highlight)
                return;
            _highlight = index;
            // The highlighted slice's group lights its border.
            foreach (var border in _borders)
                border.Outline.color = GroupBorder;
            if (index >= 0 && index < _slices.Count && _slices[index].Border != null)
                _slices[index].Border.Outline.color = Highlight;
            for (int i = 0; i < _slices.Count; i++)
            {
                bool on = i == index;
                var s = _slices[i];
                s.Body.color = on ? Highlight : Fill;
                s.Top.color = on ? HighlightText : TextColor;
                s.Sub.color = on ? HighlightText : s.Option.EvenLines ? TextColor : SubTextColor;
                if (s.Marker != null)
                    s.Marker.color = on ? HighlightText : TextColor;
            }
            bool cancel = index == CommandWheel.Cancel;
            if (_cancel != null)
            {
                _cancel.color = cancel ? CancelHighlight : Fill;
                _crossA.color = _crossB.color = _cancelText.color = cancel ? HighlightText : TextColor;
            }
        }

        internal void SetCaption(string text)
        {
            if (_caption != null)
                _caption.text = text ?? "";
        }

        /// <summary>Each frame while shown: the short scale-and-fade as the wheel opens.</summary>
        internal void Animate()
        {
            if (!IsShown)
                return;
            float t = Mathf.Clamp01((Time.unscaledTime - _shownAt) / OpenSeconds);
            _group.alpha = t;
            float scale = Mathf.Lerp(0.92f, 1f, t);
            _wheel.localScale = new Vector3(scale, scale, 1f);
        }

        internal void Hide()
        {
            if (_root != null)
                _root.SetActive(false);
        }

        internal void Destroy()
        {
            if (_root != null)
                Object.Destroy(_root);
            _root = null;
            _slices.Clear();
            _borders.Clear();
        }

        // ------------------------------------------------------------------ building

        private void EnsureRoot()
        {
            if (_root != null)
                return;
            _root = new GameObject("VC_CommandWheel");
            var host = CrewRuntime.Current?.Host;
            if (host != null)
                _root.transform.SetParent(host.transform, false);
            else
                Object.DontDestroyOnLoad(_root);
            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 2500;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            _group = _root.AddComponent<CanvasGroup>();
            _group.interactable = false;
            _group.blocksRaycasts = false;

            var wheelGo = new GameObject("VC_Wheel", typeof(RectTransform));
            _wheel = (RectTransform)wheelGo.transform;
            _wheel.SetParent(_root.transform, false);
            _wheel.anchorMin = _wheel.anchorMax = new Vector2(0.5f, 0.5f);
            _wheel.sizeDelta = new Vector2(BaseOuterRadius * 2f, BaseOuterRadius * 2f);
            _wheel.anchoredPosition = Vector2.zero;

            _title = NewText("VC_WheelTitle", "", 28, new Vector2(0f, BaseOuterRadius + 34f), _root.transform);
            _caption = NewText("VC_WheelCaption", "", 30, new Vector2(0f, -BaseOuterRadius - 38f), _root.transform);
            _root.SetActive(false);
        }

        private void Clear()
        {
            _slices.Clear();
            _borders.Clear();
            for (int i = _wheel.childCount - 1; i >= 0; i--)
                Object.Destroy(_wheel.GetChild(i).gameObject);
            _cancel = null;
        }

        private static void FitWidth(Text text, float room)
        {
            while (text.fontSize > 14 && text.preferredWidth > room)
                text.fontSize--;
        }

        private static Color? RimColor(WheelOption option)
        {
            switch (option.Rim)
            {
                case WheelRim.Port: return PortRim;
                case WheelRim.Starboard: return StarboardRim;
                case WheelRim.Shade: return new Color(option.Shade, option.Shade, option.Shade, 1f);
                default: return null;
            }
        }

        private static Vector2 Polar(float radius, float degreesClockwiseFromUp)
        {
            float a = degreesClockwiseFromUp * Mathf.Deg2Rad;
            return new Vector2(radius * Mathf.Sin(a), radius * Mathf.Cos(a));
        }

        private WheelRingGraphic NewRing(string name, float a0, float a1, float inner, float outer)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(_wheel, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(outer * 2f, outer * 2f);
            var ring = go.AddComponent<WheelRingGraphic>();
            ring.raycastTarget = false;
            ring.SetShape(a0, a1, inner, outer);
            ring.color = Fill;
            return ring;
        }

        private WheelOutlineGraphic NewOutline(string name, float a0, float a1, float inner, float outer, float offset, float width)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(_wheel, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2((outer + offset + width) * 2f, (outer + offset + width) * 2f);
            var outline = go.AddComponent<WheelOutlineGraphic>();
            outline.raycastTarget = false;
            outline.SetShape(a0, a1, inner, outer, offset, width);
            outline.color = GroupBorder;
            return outline;
        }

        private Image NewImage(string name, Vector2 at, Vector2 size, float rotation)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(_wheel, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = size;
            rt.anchoredPosition = at;
            rt.localRotation = Quaternion.Euler(0f, 0f, rotation);
            var image = go.AddComponent<Image>();
            image.raycastTarget = false;
            image.color = TextColor;
            return image;
        }

        private static Text NewText(string name, string value, int size, Vector2 at, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(600f, size * 1.4f);
            rt.anchoredPosition = at;
            var text = go.AddComponent<Text>();
            text.font = KitTheme.ButtonFont;
            text.fontSize = size;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.color = TextColor;
            text.text = value;
            var shadow = go.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.55f);
            shadow.effectDistance = new Vector2(1.5f, -1.5f);
            return text;
        }
    }

    /// <summary>An annular sector (or a full ring, or a disc with inner radius 0), angles clockwise from up.</summary>
    public sealed class WheelRingGraphic : MaskableGraphic
    {
        private float _a0, _a1 = 360f, _inner, _outer = 100f;

        public void SetShape(float startDegrees, float endDegrees, float inner, float outer)
        {
            _a0 = startDegrees;
            _a1 = endDegrees;
            _inner = inner;
            _outer = outer;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            float span = _a1 - _a0;
            if (span <= 0f || _outer <= _inner)
                return;
            int segments = Mathf.Max(2, Mathf.CeilToInt(span / 2.5f));
            Color32 c = color;
            for (int i = 0; i <= segments; i++)
            {
                float a = (_a0 + span * i / segments) * Mathf.Deg2Rad;
                var dir = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
                vh.AddVert(dir * _inner, c, Vector2.zero);
                vh.AddVert(dir * _outer, c, Vector2.zero);
            }
            for (int i = 0; i < segments; i++)
            {
                int k = i * 2;
                vh.AddTriangle(k, k + 1, k + 3);
                vh.AddTriangle(k, k + 3, k + 2);
            }
        }
    }
}

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// The border of an annular sector (angles clockwise from up): a stroke <c>width</c> wide, <c>offset</c> out from
    /// the sector's edge, outside its outer arc, inside its inner arc and beyond its two straight edges, so a group of
    /// slices reads as one shape.
    /// </summary>
    public sealed class WheelOutlineGraphic : MaskableGraphic
    {
        private float _a0, _a1 = 90f, _inner, _outer = 100f, _offset, _width = 3f;

        public void SetShape(float startDegrees, float endDegrees, float inner, float outer, float offset, float width)
        {
            _a0 = startDegrees;
            _a1 = endDegrees;
            _inner = inner;
            _outer = outer;
            _offset = offset;
            _width = width;
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (_a1 <= _a0 || _outer <= _inner || _width <= 0f)
                return;
            Color32 c = color;
            float far = _offset + _width;
            float rOut0 = _outer + _offset, rOut1 = _outer + far;
            float rIn1 = Mathf.Max(0f, _inner - _offset), rIn0 = Mathf.Max(0f, _inner - far);
            // Each arc runs from the middle of one straight edge's stroke to the other's, closing the corners.
            float mid = _offset + _width / 2f;
            float outerPad = mid / rOut0 * Mathf.Rad2Deg;
            float innerPad = mid / Mathf.Max(rIn1, 1f) * Mathf.Rad2Deg;
            Arc(vh, c, _a0 - outerPad, _a1 + outerPad, rOut0, rOut1);
            Arc(vh, c, _a0 - innerPad, _a1 + innerPad, rIn0, rIn1);
            Edge(vh, c, _a0, -1f, rIn0, rOut1);
            Edge(vh, c, _a1, 1f, rIn0, rOut1);
        }

        private static Vector2 Dir(float degrees)
        {
            float a = degrees * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(a), Mathf.Cos(a));
        }

        private static void Arc(VertexHelper vh, Color32 c, float a0, float a1, float inner, float outer)
        {
            float span = a1 - a0;
            int segments = Mathf.Max(2, Mathf.CeilToInt(span / 2.5f));
            int start = vh.currentVertCount;
            for (int i = 0; i <= segments; i++)
            {
                var dir = Dir(a0 + span * i / segments);
                vh.AddVert(dir * inner, c, Vector2.zero);
                vh.AddVert(dir * outer, c, Vector2.zero);
            }
            for (int i = 0; i < segments; i++)
            {
                int k = start + i * 2;
                vh.AddTriangle(k, k + 1, k + 3);
                vh.AddTriangle(k, k + 3, k + 2);
            }
        }

        // A straight edge at angle a, offset outward (side -1: anticlockwise of the sector, +1: clockwise of it).
        private void Edge(VertexHelper vh, Color32 c, float a, float side, float r0, float r1)
        {
            var dir = Dir(a);
            var clockwise = new Vector2(dir.y, -dir.x);
            var near = clockwise * (side * _offset);
            var far = clockwise * (side * (_offset + _width));
            int k = vh.currentVertCount;
            vh.AddVert(dir * r0 + near, c, Vector2.zero);
            vh.AddVert(dir * r1 + near, c, Vector2.zero);
            vh.AddVert(dir * r1 + far, c, Vector2.zero);
            vh.AddVert(dir * r0 + far, c, Vector2.zero);
            vh.AddTriangle(k, k + 1, k + 2);
            vh.AddTriangle(k, k + 2, k + 3);
        }
    }
}
