using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// Draws the command wheel (docs/CommandWheelExtensions.md): a ring of slices with Cancel in the middle, a title above
    /// (what the order is for) and a caption below (the highlighted order); smaller slices outside the ring for an order's
    /// variants; and secondary wheels over the main one, which fades behind them. One screen-space canvas on the runtime
    /// host, laid out in 1920x1080 reference units. It only draws; <see cref="CommandWheelSession"/> decides what is
    /// picked and <see cref="CommandWheelController"/> owns input.
    /// </summary>
    internal sealed class CommandWheelOverlay
    {
        // Geometry, in canvas units (1080 tall). The radii are CommandWheel's.
        private const float OpenSeconds = 0.12f;
        /// <summary>A wheel behind the one in use is this visible.</summary>
        private const float BehindAlpha = 0.22f;
        /// <summary>The caption stays this far from the middle of the screen at most, so it isn't cut off below a low wheel.</summary>
        private const float CaptionLimit = 518f;

        private static readonly Color Fill = new Color(0.055f, 0.086f, 0.118f, 0.78f);
        /// <summary>A slice worked by holding the cursor on it, while the cursor is there.</summary>
        private static readonly Color HoldFill = new Color(0.16f, 0.2f, 0.25f, 0.88f);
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
        private Text _title, _caption;
        private readonly List<View> _views = new List<View>();

        internal bool IsShown => _root != null && _root.activeSelf;

        /// <summary>Screen pixels per canvas unit.</summary>
        internal float ScaleFactor => _canvas != null ? _canvas.scaleFactor : Screen.height / 1080f;

        private View Top => _views.Count > 0 ? _views[_views.Count - 1] : null;

        /// <summary>The main wheel, alone. With <paramref name="pictured"/> the orders are for that sail, and shown as pictures of it.</summary>
        internal void Show(string title, WheelLevel level, ICollection<string> currentIds, ICommonSailActions pictured = null)
        {
            EnsureRoot();
            Clear();
            _title.text = title ?? "";
            ((RectTransform)_title.transform).anchoredPosition = new Vector2(0f, level.OuterRadius + 34f);
            _root.SetActive(true);
            Add(level, currentIds, pictured);
        }

        /// <summary>A secondary wheel over the ones shown.</summary>
        internal void Push(WheelLevel level) => Add(level, null, null);

        /// <summary>The secondary wheel closes; the one behind it is in use again.</summary>
        internal void Pop()
        {
            if (_views.Count < 2)
                return;
            Top.Destroy();
            _views.RemoveAt(_views.Count - 1);
            PlaceCaption();
            Animate();
        }

        private void Add(WheelLevel level, ICollection<string> currentIds, ICommonSailActions pictured)
        {
            _views.Add(new View(_root.transform, level, currentIds, pictured));
            // The title and caption stay in front of the wheels.
            _title.transform.SetAsLastSibling();
            _caption.transform.SetAsLastSibling();
            _caption.text = level.Options.Count == 0 ? "No orders available" : "";
            PlaceCaption();
            Animate();
        }

        private void PlaceCaption()
        {
            var level = Top.Level;
            float y = Mathf.Max(level.CentreY - level.OuterRadius - 38f, -CaptionLimit);
            ((RectTransform)_caption.transform).anchoredPosition = new Vector2(level.CentreX, y);
        }

        /// <summary>
        /// Marks a slice of the wheel in use (or <see cref="CommandWheel.Cancel"/>), or one of its outer slices when
        /// <paramref name="outer"/> is not -1.
        /// </summary>
        internal void SetHighlight(int index, int outer) => Top?.SetHighlight(index, outer);

        internal void SetCaption(string text)
        {
            if (_caption != null)
                _caption.text = text ?? "";
        }

        /// <summary>Each frame while shown: the short scale-and-fade as a wheel opens, and the slices that fill.</summary>
        internal void Animate()
        {
            if (!IsShown)
                return;
            for (int i = 0; i < _views.Count; i++)
                _views[i].Animate(behind: i < _views.Count - 1);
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
            _views.Clear();
        }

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

            _title = NewText("VC_WheelTitle", "", 28, Vector2.zero, _root.transform);
            _caption = NewText("VC_WheelCaption", "", 30, Vector2.zero, _root.transform);
            _root.SetActive(false);
        }

        private void Clear()
        {
            foreach (var view in _views)
                view.Destroy();
            _views.Clear();
        }

        // ------------------------------------------------------------------ one wheel

        /// <summary>One wheel on the canvas, drawn about its own centre.</summary>
        private sealed class View
        {
            private const float LabelShare = 178f / 270f; // the labels' distance out, as a share of the radius
            /// <summary>The most a sail picture takes up, and how much smaller it is over a word.</summary>
            private const float PictureSize = 96f, CaptionedShare = 0.8f;
            private const float RimWidth = 11f;
            private const float GapDegrees = 1.4f;
            /// <summary>Gap between two groups' slices: room for both borders and a little sea between.</summary>
            private const float GroupGapDegrees = 7f;
            /// <summary>A group's border, just outside its slices: a dark band so it shows on a bright sky, with a light line along its middle.</summary>
            private const float BorderBackWidth = 6f;
            private const float BorderLineWidth = 2.5f;
            /// <summary>Outer slices: the gap to the rim and their depth.</summary>
            private const float OuterGap = 7f, OuterDepth = 104f;

            private sealed class Slice
            {
                public WheelRingGraphic Body;
                /// <summary>The highlight growing from the middle out, on a slice that is held.</summary>
                public WheelRingGraphic Progress;
                public float A0, A1;
                public Text Top, Sub;
                /// <summary>The sail as this order leaves it, in place of the words.</summary>
                public SailPictureGraphic Picture;
                public Image Marker;
                public WheelOption Option;
                /// <summary>The group border round this slice, if any.</summary>
                public WheelOutlineGraphic Border;
                public readonly List<Slice> Outer = new List<Slice>();
            }

            public readonly WheelLevel Level;
            private readonly RectTransform _wheel;
            private readonly CanvasGroup _group;
            private readonly List<Slice> _slices = new List<Slice>();
            private readonly List<WheelOutlineGraphic> _borders = new List<WheelOutlineGraphic>();
            private readonly WheelRingGraphic _cancel;
            private readonly Image _crossA, _crossB;
            private readonly Text _cancelText;
            private readonly float _labelRadius;
            private readonly float _shownAt;
            private int _highlight = int.MinValue, _outer = -1;

            public View(Transform parent, WheelLevel level, ICollection<string> currentIds, ICommonSailActions pictured)
            {
                Level = level;
                var options = level.Options;
                float InnerRadius = CommandWheel.InnerRadius, OuterRadius = level.OuterRadius;
                _labelRadius = OuterRadius * LabelShare;

                var wheelGo = new GameObject("VC_Wheel", typeof(RectTransform));
                _wheel = (RectTransform)wheelGo.transform;
                _wheel.SetParent(parent, false);
                _wheel.anchorMin = _wheel.anchorMax = new Vector2(0.5f, 0.5f);
                _wheel.sizeDelta = new Vector2(OuterRadius * 2f, OuterRadius * 2f);
                _wheel.anchoredPosition = new Vector2(level.CentreX, level.CentreY);
                _group = wheelGo.AddComponent<CanvasGroup>();
                _group.interactable = false;
                _group.blocksRaycasts = false;

                int n = options.Count;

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
                for (int r = 0; r < runs.Count; r++)
                {
                    int first = runs[r].Start, last = (runs[r].Start + runs[r].Count - 1) % n;
                    float b0 = level.SliceCentre(first) - level.SliceSpan(first) / 2f + HalfGapBefore(first);
                    float b1 = level.SliceCentre(last) + level.SliceSpan(last) / 2f - HalfGapBefore((last + 1) % n);
                    if (b1 < b0) b1 += 360f; // the run goes over the top
                    NewOutline("VC_WheelGroupBack_" + runs[r].Group, b0, b1, InnerRadius + 3f, OuterRadius, 0f, BorderBackWidth).color = GroupBorderBack;
                    _borders.Add(NewOutline("VC_WheelGroup_" + runs[r].Group, b0, b1, InnerRadius + 3f, OuterRadius,
                        (BorderBackWidth - BorderLineWidth) / 2f, BorderLineWidth));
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
                    float centre = level.SliceCentre(i), step = level.SliceSpan(i);
                    var slice = new Slice
                    {
                        Option = option, Border = runOf[i] >= 0 ? _borders[runOf[i]] : null,
                        A0 = n == 1 ? 0f : centre - step / 2f + HalfGapBefore(i),
                        A1 = n == 1 ? 360f : centre + step / 2f - HalfGapBefore((i + 1) % n),
                    };
                    slice.Body = NewRing("VC_WheelSlice_" + option.Id, slice.A0, slice.A1, InnerRadius + 3f, OuterRadius);
                    if (option.Hold)
                    {
                        slice.Progress = NewRing("VC_WheelProgress_" + option.Id, slice.A0, slice.A1, InnerRadius + 3f, OuterRadius);
                        slice.Progress.color = Highlight;
                    }
                    Color? rim = RimColor(option);
                    if (rim.HasValue)
                        NewRing("VC_WheelRim_" + option.Id, slice.A0, slice.A1, OuterRadius - RimWidth, OuterRadius).color = rim.Value;

                    // A single option fills the ring: its label sits at the top.
                    // The game's font is wide: narrow slices (nine or ten round the wheel) shrink their words to fit.
                    float room = n <= 2 ? 300f * level.Scale : 2f * _labelRadius * Mathf.Sin(step * 0.5f * Mathf.Deg2Rad) * 0.88f;
                    var at = Polar(_labelRadius, n == 1 ? 0f : centre);
                    if (pictured != null && KitSailCommandPalette.TryWheelPicture(pictured, option, out var kind, out float value))
                        Picture(slice, at, room, kind, value);
                    else
                        Label(slice, at, room);
                    if (currentIds != null && currentIds.Contains(option.Id))
                        slice.Marker = NewImage("VC_WheelCurrent", Polar(OuterRadius - 26f, n == 1 ? 0f : centre), new Vector2(10f, 10f), 45f);

                    int outers = option.Outer?.Count ?? 0;
                    float span = CommandWheel.OuterSpanDegrees(n), each = outers > 0 ? span / outers : 0f;
                    for (int k = 0; k < outers; k++)
                    {
                        float o0 = centre - span / 2f + k * each;
                        var outer = new Slice { Option = option.Outer[k], A0 = o0 + GapDegrees / 2f, A1 = o0 + each - GapDegrees / 2f };
                        outer.Body = NewRing("VC_WheelOuter_" + outer.Option.Id, outer.A0, outer.A1, OuterRadius + OuterGap, OuterRadius + OuterGap + OuterDepth);
                        float middle = OuterRadius + OuterGap + OuterDepth / 2f;
                        Label(outer, Polar(middle, o0 + each / 2f), 2f * middle * Mathf.Sin(each * 0.5f * Mathf.Deg2Rad) * 0.8f);
                        slice.Outer.Add(outer);
                    }
                    _slices.Add(slice);
                }

                // Cancel sits on top of the slices.
                _cancel = NewRing("VC_WheelCancel", 0f, 360f, 0f, InnerRadius);
                _crossA = NewImage("VC_WheelCrossA", new Vector2(0f, 12f), new Vector2(26f, 3.5f), 45f);
                _crossB = NewImage("VC_WheelCrossB", new Vector2(0f, 12f), new Vector2(26f, 3.5f), -45f);
                _cancelText = NewText("VC_WheelCancelText", "CANCEL", 19, new Vector2(0f, -20f), _wheel);

                SetHighlight(CommandWheel.Cancel - 1, -1);
                _shownAt = Time.unscaledTime;
            }

            // The caption names the order pointed at. Reefing and setting keep their word: a bare mast alone could as
            // well mean that the sail is reefed now.
            private void Picture(Slice slice, Vector2 at, float room, SailPictureKind kind, float value)
            {
                bool word = slice.Option.Action == WheelAction.Halyard;
                float size = Mathf.Min(PictureSize * Level.Scale, room * 1.1f) * (word ? CaptionedShare : 1f);
                var go = new GameObject("VC_WheelPicture", typeof(RectTransform));
                var rt = (RectTransform)go.transform;
                rt.SetParent(_wheel, false);
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(size, size);
                rt.anchoredPosition = at + new Vector2(0f, word ? size * 0.18f : 0f);
                slice.Picture = go.AddComponent<SailPictureGraphic>();
                slice.Picture.raycastTarget = false;
                slice.Picture.Show(kind, value);
                if (!word)
                    return;
                slice.Top = NewText("VC_WheelTop", slice.Option.Top, Mathf.RoundToInt(24f * Level.Scale), at - new Vector2(0f, size * 0.5f), _wheel);
                FitWidth(slice.Top, room * 0.85f);
            }

            private void Label(Slice slice, Vector2 at, float room)
            {
                var option = slice.Option;
                bool one = string.IsNullOrEmpty(option.Sub);
                bool value = option.Top.Contains("/");
                int topSize = option.EvenLines || one ? 30 : value ? 44 : 30;
                int subSize = option.EvenLines ? 30 : 20;
                float topY = one ? 0f : option.EvenLines ? 17f : value ? 10f : 8f;
                float subY = option.EvenLines ? -17f : value ? -24f : -20f;
                if (Level.Scale < 1f)
                {
                    topSize = Mathf.RoundToInt(topSize * Level.Scale);
                    subSize = Mathf.RoundToInt(subSize * Level.Scale);
                    topY *= Level.Scale;
                    subY *= Level.Scale;
                }
                slice.Top = NewText("VC_WheelTop", option.Top, topSize, at + new Vector2(0f, topY), _wheel);
                slice.Sub = NewText("VC_WheelSub", option.Sub ?? "", subSize, at + new Vector2(0f, subY), _wheel);
                FitWidth(slice.Top, room);
                FitWidth(slice.Sub, room);
                if (option.EvenLines)
                    slice.Top.fontSize = slice.Sub.fontSize = Mathf.Min(slice.Top.fontSize, slice.Sub.fontSize);
            }

            /// <summary>Marks a slice (or <see cref="CommandWheel.Cancel"/>); anything below Cancel marks nothing.</summary>
            public void SetHighlight(int index, int outer)
            {
                if (index == _highlight && outer == _outer)
                    return;
                _highlight = index;
                _outer = outer;
                // The highlighted slice's group lights its border.
                foreach (var border in _borders)
                    border.color = GroupBorder;
                if (index >= 0 && index < _slices.Count && _slices[index].Border != null)
                    _slices[index].Border.color = Highlight;
                for (int i = 0; i < _slices.Count; i++)
                {
                    Paint(_slices[i], i == index && outer < 0);
                    for (int k = 0; k < _slices[i].Outer.Count; k++)
                        Paint(_slices[i].Outer[k], i == index && k == outer);
                }
                bool cancel = index == CommandWheel.Cancel;
                _cancel.color = cancel ? CancelHighlight : Fill;
                _crossA.color = _crossB.color = _cancelText.color = cancel ? HighlightText : TextColor;
            }

            private static void Paint(Slice s, bool on)
            {
                // A slice that is held lights up as it fills (Animate), not all at once.
                s.Body.color = !on ? Fill : s.Option.Hold ? HoldFill : Highlight;
                if (!s.Option.Hold)
                    PaintText(s, on);
                if (s.Marker != null)
                    s.Marker.color = on ? HighlightText : TextColor;
            }

            private static void PaintText(Slice s, bool dark)
            {
                if (s.Top != null)
                    s.Top.color = dark ? HighlightText : TextColor;
                if (s.Sub != null)
                    s.Sub.color = dark ? HighlightText : s.Option.EvenLines ? TextColor : SubTextColor;
                // The wheel is dark by day too, and the highlight light by night.
                if (s.Picture != null)
                    s.Picture.NightColours = !dark;
            }

            public void Animate(bool behind)
            {
                float t = Mathf.Clamp01((Time.unscaledTime - _shownAt) / OpenSeconds);
                _group.alpha = behind ? BehindAlpha : t;
                float scale = Mathf.Lerp(0.92f, 1f, t);
                _wheel.localScale = new Vector3(scale, scale, 1f);

                for (int i = 0; i < _slices.Count; i++)
                {
                    var s = _slices[i];
                    if (s.Progress == null)
                        continue;
                    float inner = CommandWheel.InnerRadius + 3f;
                    float front = Mathf.Lerp(inner, Level.OuterRadius, Level.Fill[i]);
                    s.Progress.SetShape(s.A0, s.A1, inner, front);
                    PaintText(s, dark: front >= _labelRadius);
                }
            }

            public void Destroy()
            {
                _wheel.gameObject.SetActive(false); // gone this frame; Destroy waits for its end
                Object.Destroy(_wheel.gameObject);
            }

            // ------------------------------------------------------------------ building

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
