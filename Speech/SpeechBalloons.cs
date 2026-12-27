using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>When the speech balloons use their dark colours (the [Chatter] DarkBalloons setting).</summary>
    internal enum DarkBalloonMode
    {
        AtNight,
        Never,
        Always
    }

    /// <summary>
    /// A balloon's colours: dark ink on parchment by day, muted tan on near-black by night. The balloons are drawn over
    /// the finished frame, so the game's night grading never dims them: by night the parchment glares.
    /// </summary>
    internal sealed class BalloonPalette
    {
        internal static readonly BalloonPalette Day = new BalloonPalette(
            fill: new Color(0.99f, 0.97f, 0.91f, 0.96f),
            edge: new Color(0.12f, 0.1f, 0.08f, 0.95f),
            text: new Color(0.1f, 0.08f, 0.06f, 1f));

        // The text is tan, not white (which seems to glow on black), and the outline is lighter than the box, so box and
        // tail still show against a night sea.
        internal static readonly BalloonPalette Night = new BalloonPalette(
            fill: new Color(0.09f, 0.1f, 0.13f, 0.96f),
            edge: new Color(0.43f, 0.385f, 0.3f, 0.95f),
            text: new Color(0.78f, 0.7f, 0.56f, 1f));

        /// <summary>How far into the game's own nightfall (0 day, 1 night) the balloons turn dark.</summary>
        private const float DarkFrom = 0.5f;

        internal readonly Color Fill, Edge, Text;

        private BalloonPalette(Color fill, Color edge, Color text)
        {
            Fill = fill;
            Edge = edge;
            Text = text;
        }

        /// <summary>The colours for a balloon opening now.</summary>
        internal static BalloonPalette Current
        {
            get
            {
                switch (Plugin.ChatterDarkBalloons != null ? Plugin.ChatterDarkBalloons.Value : DarkBalloonMode.AtNight)
                {
                    case DarkBalloonMode.Never: return Day;
                    case DarkBalloonMode.Always: return Night;
                    default: return Sun.sun && Sun.sun.GetNightLerp() >= DarkFrom ? Night : Day;
                }
            }
        }
    }

    /// <summary>
    /// A comic speech balloon over someone's head, drawn on screen on top of the world (so masts, sails and walls never
    /// hide it): a rounded box holding the lines, with a tail pointing at the speaker's head wherever the box ends up.
    /// The <see cref="BalloonLayer"/> places every balloon each frame: centred above its speaker, sliding apart from the
    /// others (<see cref="BalloonLayout"/>) and easing smoothly to its new place.
    ///
    /// The lines inside read top to bottom, oldest first; each can be revealed letter by letter (laid out in full from
    /// the start, the unrevealed tail drawn transparent, so nothing re-wraps), faded and collapsed.
    /// </summary>
    internal sealed class SpeechBalloon
    {
        internal const float Padding = 12f;
        internal const float LineGap = 5f;
        internal const float MinWidth = 36f;
        internal const int FontSize = 25;
        /// <summary>Below this background opacity the words get an outline in the background's colour.</summary>
        private const float HaloBelow = 0.98f;

        /// <summary>The [Chatter] BalloonTextSize setting.</summary>
        internal static int TextSize => Plugin.ChatterBalloonTextSize != null ? Plugin.ChatterBalloonTextSize.Value : FontSize;

        /// <summary>The [Chatter] BalloonOpacity setting: how solid the box and its outline are.</summary>
        internal static float Opacity => Plugin.ChatterBalloonOpacity != null ? Mathf.Clamp01(Plugin.ChatterBalloonOpacity.Value) : 1f;
        private const string HiddenOpen = "<color=#00000000>";
        private const string HiddenClose = "</color>";

        internal sealed class Line
        {
            internal Text Text;
            /// <summary>Outline in the box's colour, on while the box is see-through, so the words read over the sea.</summary>
            internal Outline Halo;
            internal string Plain = "";
            internal int Revealed = -1;
            internal float Alpha = 1f;
            internal Color Ink;
            /// <summary>1 normally; shrinks to 0 as the line collapses out of the balloon.</summary>
            internal float HeightScale = 1f;
            /// <summary>Centre of the line from the balloon's bottom, after the last layout (for the harness).</summary>
            internal float Y;

            internal void Reveal(int count)
            {
                count = Mathf.Clamp(count, 0, Plain.Length);
                if (count == Revealed) return;
                Revealed = count;
                Text.text = count >= Plain.Length ? Plain
                    : Plain.Substring(0, count) + HiddenOpen + Plain.Substring(count) + HiddenClose;
            }

            internal void SetAlpha(float alpha)
            {
                Alpha = alpha;
                Text.color = new Color(Ink.r, Ink.g, Ink.b, alpha);
            }
        }

        private readonly List<Line> _lines = new List<Line>();
        private readonly CanvasGroup _group;
        internal readonly BalloonGraphic Graphic;
        internal readonly RectTransform Rect;

        internal GameObject Root { get; }
        internal string Name { get; }
        /// <summary>The speaker's head, in the world (the tail points here).</summary>
        internal Vector3 Head;
        internal bool Active;
        /// <summary>
        /// Holds a yelled line: shown whatever the distance and whichever way the camera faces, held at the screen's
        /// edge on the speaker's side when they are off the screen or behind the camera.
        /// </summary>
        internal bool Loud;
        /// <summary>Whole balloon fade (the recruits' speech fades in).</summary>
        internal float Alpha = 1f;
        private BalloonPalette _palette = BalloonPalette.Day;

        // Layout state, kept by the layer.
        internal Vector2 Size;
        internal Vector2 Spot;
        internal Vector2 Anchor;
        internal bool Placed;
        internal bool Shown;

        private SpeechBalloon(string name)
        {
            Name = name;
            Root = new GameObject(name, typeof(RectTransform));
            Rect = (RectTransform)Root.transform;
            Rect.SetParent(BalloonLayer.Canvas, false);
            Rect.anchorMin = Rect.anchorMax = Vector2.zero;
            Rect.pivot = Vector2.zero;
            _group = Root.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;
            Graphic = Root.AddComponent<BalloonGraphic>();
            Graphic.raycastTarget = false;
            Root.SetActive(false);
        }

        /// <summary>A balloon named <paramref name="name"/> (keep the VC_ prefix so teardown sweeps it).</summary>
        internal static SpeechBalloon Create(string name)
        {
            var b = new SpeechBalloon(name);
            BalloonLayer.Register(b);
            return b;
        }

        internal IReadOnlyList<Line> Lines => _lines;

        /// <summary>
        /// Takes the colours for the time of day. Called by the layer as the balloon appears, never while it shows: a
        /// balloon keeps its colours until it goes, as a fade between them would pass through text as bright as its box.
        /// </summary>
        internal void TakePalette()
        {
            var palette = BalloonPalette.Current;
            if (palette == _palette) return;
            _palette = palette;
            Graphic.SetPalette(palette);
            foreach (var l in _lines)
            {
                l.Ink = palette.Text;
                l.SetAlpha(l.Alpha);
            }
        }

        /// <summary>A line at the bottom of the balloon, laid out in full; <paramref name="hidden"/> to reveal it later.</summary>
        internal Line AddLine(string text, bool hidden)
        {
            var go = new GameObject(Name + "_Line", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(Rect, false);
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
            var t = go.AddComponent<Text>();
            t.font = BalloonLayer.Font;
            t.fontSize = TextSize;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = true;
            t.raycastTarget = false;
            t.lineSpacing = 0.95f;
            var halo = go.AddComponent<Outline>();
            halo.effectDistance = new Vector2(1.5f, -1.5f);
            halo.enabled = false;
            var line = new Line { Text = t, Halo = halo, Plain = Sanitize(text), Ink = _palette.Text };
            line.SetAlpha(1f);
            line.Reveal(hidden ? 0 : line.Plain.Length);
            _lines.Add(line);
            return line;
        }

        internal void RemoveLine(Line line)
        {
            if (line == null || !_lines.Remove(line)) return;
            if (line.Text) Object.Destroy(line.Text.gameObject);
        }

        internal void ClearLines()
        {
            foreach (var l in _lines)
                if (l.Text) Object.Destroy(l.Text.gameObject);
            _lines.Clear();
        }

        // ---------------------------------------------------------------- one text (the recruits' speech)

        internal string Text => _lines.Count > 0 ? _lines[0].Plain : "";
        internal int Revealed => _lines.Count > 0 ? _lines[0].Revealed : 0;

        internal void SetText(string text, bool hidden = false)
        {
            ClearLines();
            AddLine(text, hidden);
        }

        internal void Reveal(int count)
        {
            if (_lines.Count > 0) _lines[0].Reveal(count);
        }

        internal void SetAlpha(float alpha) => Alpha = alpha;

        internal void Place(Vector3 head) => Head = head;

        // ---------------------------------------------------------------- layout (by the layer)

        /// <summary>Measures the lines and the box around them; false when there is nothing to show.</summary>
        internal bool Measure()
        {
            float width = 0f, height = 0f;
            int shown = 0;
            int size = TextSize;
            foreach (var l in _lines)
            {
                if (l.Text.fontSize != size) l.Text.fontSize = size;
                if (l.HeightScale <= 0.001f) continue;
                width = Mathf.Max(width, l.Text.preferredWidth);
                height += l.Text.preferredHeight * l.HeightScale + (shown > 0 ? LineGap * l.HeightScale : 0f);
                shown++;
            }
            if (shown == 0) return false;
            Size = new Vector2(Mathf.Max(MinWidth, width) + Padding * 2f, height + Padding * 2f);
            return true;
        }

        /// <summary>Puts the box at <see cref="Spot"/> (centre x, bottom y), the lines inside, and the tail at the head.</summary>
        internal void Apply()
        {
            Rect.anchoredPosition = new Vector2(Spot.x - Size.x / 2f, Spot.y);
            Rect.sizeDelta = Size;
            _group.alpha = Alpha;
            float opacity = Opacity;
            bool halo = opacity < HaloBelow;
            var haloColor = _palette.Fill;
            haloColor.a = Mathf.Clamp01((1f - opacity) * 1.5f);
            float y = Size.y - Padding;
            bool first = true;
            foreach (var l in _lines)
            {
                var rt = l.Text.rectTransform;
                float h = l.Text.preferredHeight * l.HeightScale;
                if (!first) y -= LineGap * l.HeightScale;
                first = false;
                l.Y = y - h / 2f;
                rt.sizeDelta = new Vector2(Size.x - Padding * 2f, l.Text.preferredHeight);
                rt.anchoredPosition = new Vector2(Size.x / 2f, l.Y);
                // A collapsing line fades out as it shrinks, so its text never spills over its neighbours.
                l.Text.canvasRenderer.SetAlpha(l.HeightScale < 1f ? l.HeightScale * l.HeightScale : 1f);
                if (l.Halo.enabled != halo) l.Halo.enabled = halo;
                if (halo && l.Halo.effectColor != haloColor) l.Halo.effectColor = haloColor;
                y -= h;
            }
            Graphic.Set(Size, Anchor - new Vector2(Spot.x - Size.x / 2f, Spot.y), opacity);
        }

        /// <summary>Box and tail, for the harness: "x,y w×h tail→head".</summary>
        internal string Describe() =>
            Shown ? Spot.x.ToString("0") + "," + Spot.y.ToString("0") + " " + Size.x.ToString("0") + "x" + Size.y.ToString("0")
                    + " head " + Anchor.x.ToString("0") + "," + Anchor.y.ToString("0") + " tip " + Graphic.TipDescribe() : "hidden";

        internal void Destroy()
        {
            BalloonLayer.Unregister(this);
            _lines.Clear();
            if (Root) Object.Destroy(Root);
        }

        // Rich text is on for the reveal, so angle brackets in a line would be read as tags.
        private static string Sanitize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.IndexOf('<') < 0 && text.IndexOf('>') < 0 ? text : text.Replace('<', '(').Replace('>', ')');
        }
    }

    /// <summary>
    /// The balloon's shape as one mesh: a rounded box with a tail in the outline's colour, then the same in the fill's
    /// a border's width inside it, so the outline runs round box and tail as one. The tail leaves the edge facing the
    /// head and stops a little short of it.
    /// </summary>
    internal sealed class BalloonGraphic : MaskableGraphic
    {
        private const float Radius = 12f;
        private const float Border = 2.5f;
        private const float TailHalfWidth = 10f;
        private const float TipGap = 4f;
        private const int CornerSegments = 6;

        private BalloonPalette _palette = BalloonPalette.Day;
        private Vector2 _size;
        private Vector2 _head;
        private Vector2 _base, _tip;
        private bool _tail;
        private float _opacity = 1f;

        internal void Set(Vector2 size, Vector2 headLocal, float opacity)
        {
            if (size == _size && headLocal == _head && opacity == _opacity) return;
            _size = size;
            _head = headLocal;
            _opacity = opacity;
            SetVerticesDirty();
        }

        internal void SetPalette(BalloonPalette palette)
        {
            _palette = palette;
            SetVerticesDirty();
        }

        internal string TipDescribe() => _tail ? (_tip.x + rectTransform.anchoredPosition.x).ToString("0") + "," + (_tip.y + rectTransform.anchoredPosition.y).ToString("0") : "none";

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (_size.x <= 0f || _size.y <= 0f) return;

            BalloonLayout.TailBase(_size.x, _size.y, _head.x, _head.y, Radius + TailHalfWidth, out float bx, out float by, out int edge);
            Vector2 inward = edge == 0 ? Vector2.up : edge == 1 ? Vector2.down : edge == 2 ? Vector2.right : Vector2.left;
            Vector2 along = new Vector2(inward.y, -inward.x);
            _base = new Vector2(bx, by);
            Vector2 toHead = _head - _base;
            float reach = Vector2.Dot(toHead, -inward);
            _tail = reach > TipGap + 2f;
            _tip = _tail ? _head - toHead.normalized * TipGap : _base;

            // Solid, the fill is laid over a grown copy of the shape in the outline's colour. See-through, that copy
            // would tint the box, so the pieces must not overlap: the outline is a ring round the box, open where
            // the tail leaves it, plus the tail's two sides. The outline fades slower than the fill, so a faint
            // box still reads as a balloon.
            var edgeColor = _palette.Edge;
            edgeColor.a *= Mathf.Sqrt(_opacity);
            var fill = _palette.Fill;
            fill.a *= _opacity;
            if (_opacity >= 0.999f)
            {
                AddBox(vh, Border, edgeColor);
                if (_tail) AddTail(vh, inward, along, Border, edgeColor);
                AddBox(vh, 0f, fill);
                if (_tail) AddTail(vh, inward, along, 0f, fill);
            }
            else
            {
                AddBox(vh, 0f, fill);
                if (!_tail)
                {
                    AddRing(vh, edgeColor, -1, Vector2.zero, Vector2.zero);
                    return;
                }
                float h = TailHalfWidth, H = TailHalfWidth + Border * 1.6f;
                Vector2 dir = (_tip - _base).normalized;
                Vector2 a = _base - along * h, b = _base + along * h, a2 = _base - along * H, b2 = _base + along * H;
                Vector2 tip2 = _tip + dir * Border * 1.6f;
                AddRing(vh, edgeColor, edge == 0 ? 2 : edge == 1 ? 0 : edge == 2 ? 1 : 3, a2, b2);
                AddTriangle(vh, a, b, _tip, fill);
                AddQuad(vh, a2, a, _tip, tip2, edgeColor);
                AddQuad(vh, b, b2, tip2, _tip, edgeColor);
            }
        }

        private void AddBox(VertexHelper vh, float grow, Color c)
        {
            float r = Radius + grow;
            float x0 = -grow, y0 = -grow, x1 = _size.x + grow, y1 = _size.y + grow;
            int center = vh.currentVertCount;
            vh.AddVert(new Vector3((x0 + x1) / 2f, (y0 + y1) / 2f), c, Vector2.zero);
            var corners = new[]
            {
                new Vector2(x1 - r, y1 - r), new Vector2(x0 + r, y1 - r), new Vector2(x0 + r, y0 + r), new Vector2(x1 - r, y0 + r),
            };
            int first = vh.currentVertCount;
            for (int k = 0; k < 4; k++)
                for (int s = 0; s <= CornerSegments; s++)
                {
                    float a = (k * 90f + s * 90f / CornerSegments) * Mathf.Deg2Rad;
                    vh.AddVert(corners[k] + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r, c, Vector2.zero);
                }
            int count = vh.currentVertCount - first;
            for (int i = 0; i < count; i++)
                vh.AddTriangle(center, first + i, first + (i + 1) % count);
        }

        /// <summary>
        /// The outline as a band a border wide round the box, without covering it. <paramref name="gapSide"/> (0 top,
        /// 1 left, 2 bottom, 3 right; -1 none) leaves it open between <paramref name="gapA"/> and
        /// <paramref name="gapB"/>, points on that side where the tail joins.
        /// </summary>
        private void AddRing(VertexHelper vh, Color c, int gapSide, Vector2 gapA, Vector2 gapB)
        {
            float r = Radius;
            var corners = new[]
            {
                new Vector2(_size.x - r, _size.y - r), new Vector2(r, _size.y - r), new Vector2(r, r), new Vector2(_size.x - r, r),
            };
            var inner = new List<Vector2>();
            var normal = new List<Vector2>();
            var open = new List<bool>(); // no band from this point to the next
            for (int k = 0; k < 4; k++)
            {
                for (int s = 0; s <= CornerSegments; s++)
                {
                    float ang = (k * 90f + s * 90f / CornerSegments) * Mathf.Deg2Rad;
                    var n = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
                    inner.Add(corners[k] + n * r);
                    normal.Add(n);
                    open.Add(false);
                }
                // The straight side from this corner to the next: k 0 top, 1 left, 2 bottom, 3 right.
                if (k == gapSide)
                {
                    Vector2 start = inner[inner.Count - 1], n = normal[normal.Count - 1];
                    // Near a corner the tail's root reaches into the curve: the gap stops where the side does.
                    Vector2 end = corners[(k + 1) % 4] + n * r;
                    gapA = ClampTo(gapA, start, end);
                    gapB = ClampTo(gapB, start, end);
                    bool aFirst = (gapA - start).sqrMagnitude <= (gapB - start).sqrMagnitude;
                    inner.Add(aFirst ? gapA : gapB);
                    normal.Add(n);
                    open.Add(true);
                    inner.Add(aFirst ? gapB : gapA);
                    normal.Add(n);
                    open.Add(false);
                }
            }
            int count = inner.Count;
            for (int i = 0; i < count; i++)
            {
                if (open[i]) continue;
                int j = (i + 1) % count;
                AddQuad(vh, inner[i], inner[i] + normal[i] * Border, inner[j] + normal[j] * Border, inner[j], c);
            }
        }

        private static Vector2 ClampTo(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float len2 = ab.sqrMagnitude;
            return len2 < 1e-6f ? a : a + ab * Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
        }

        private static void AddTriangle(VertexHelper vh, Vector2 p0, Vector2 p1, Vector2 p2, Color c)
        {
            int i0 = vh.currentVertCount;
            vh.AddVert(p0, c, Vector2.zero);
            vh.AddVert(p1, c, Vector2.zero);
            vh.AddVert(p2, c, Vector2.zero);
            vh.AddTriangle(i0, i0 + 1, i0 + 2);
        }

        private static void AddQuad(VertexHelper vh, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Color c)
        {
            int i0 = vh.currentVertCount;
            vh.AddVert(p0, c, Vector2.zero);
            vh.AddVert(p1, c, Vector2.zero);
            vh.AddVert(p2, c, Vector2.zero);
            vh.AddVert(p3, c, Vector2.zero);
            vh.AddTriangle(i0, i0 + 1, i0 + 2);
            vh.AddTriangle(i0, i0 + 2, i0 + 3);
        }

        private void AddTail(VertexHelper vh, Vector2 inward, Vector2 along, float grow, Color c)
        {
            float half = TailHalfWidth + grow * 1.6f;
            // The base sits inside the box, so the join is covered; the tip reaches a little further for the outline.
            Vector2 b = _base + inward * (grow > 0f ? 1f : Border + 1f);
            Vector2 dir = (_tip - _base).normalized;
            Vector2 tip = _tip + dir * grow * 1.6f;
            int i0 = vh.currentVertCount;
            vh.AddVert(b - along * half, c, Vector2.zero);
            vh.AddVert(b + along * half, c, Vector2.zero);
            vh.AddVert(tip, c, Vector2.zero);
            vh.AddTriangle(i0, i0 + 1, i0 + 2);
        }
    }

    /// <summary>
    /// The screen layer the speech balloons live on: a screen-space canvas over the world, scaled to the screen like a
    /// 1080p one. Each frame, after the camera has moved, it finds each balloon's speaker's head on screen, lays the
    /// balloons out (<see cref="BalloonLayout"/>) and eases each to its spot. A speaker behind the camera, or further
    /// than <see cref="MaxDistance"/>, shows no balloon.
    /// </summary>
    internal sealed class BalloonLayer : MonoBehaviour
    {
        internal const float MaxDistance = 45f;
        /// <summary>How far off the screen (as a share of its size) a head may be and still get a balloon.</summary>
        internal const float OffScreenSlack = 0.15f;
        private const float EaseRate = 9f;
        private const string Name = "VC_SpeechBalloons";

        private static BalloonLayer _layer;
        private static Font _font, _fallbackFont;
        private static readonly List<SpeechBalloon> _balloons = new List<SpeechBalloon>();
        private RectTransform _canvas;
        private CanvasScaler _scaler;
        private float _scale;

        internal static RectTransform Canvas => Ensure()._canvas;

        internal static Font Font
        {
            get
            {
                if (_font) return _font;
                var look = FindObjectOfType<LookUI>();
                var controls = look ? AccessTools.Field(typeof(LookUI), "controlsText")?.GetValue(look) as TextMesh : null;
                if (controls && controls.font)
                    return _font = controls.font;
                // Not cached: a bark before the game's UI is up (during load) would otherwise pin Arial for the whole
                // session. The next bark looks for the game's font again.
                if (!_fallbackFont)
                {
                    try { _fallbackFont = Resources.GetBuiltinResource<Font>("Arial.ttf"); }
                    catch { _fallbackFont = Font.CreateDynamicFontFromOSFont("Arial", SpeechBalloon.FontSize); }
                }
                return _fallbackFont;
            }
        }

        internal static void Register(SpeechBalloon b)
        {
            if (!_balloons.Contains(b)) _balloons.Add(b);
        }

        internal static void Unregister(SpeechBalloon b) => _balloons.Remove(b);

        /// <summary>Harness: every balloon showing, "name: x,y w×h head … tip …".</summary>
        internal static List<string> DescribeAll()
        {
            var list = new List<string>();
            foreach (var b in _balloons)
                if (b.Shown) list.Add(b.Name + ": " + b.Describe());
            return list;
        }

        private static BalloonLayer Ensure()
        {
            if (_layer) return _layer;
            var go = new GameObject(Name, typeof(RectTransform));
            DontDestroyOnLoad(go);
            var canvas = go.AddComponent<UnityEngine.Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Under the game's own screen UI (notifications, menus): those matter more than chatter.
            canvas.sortingOrder = -1;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 1f;
            _layer = go.AddComponent<BalloonLayer>();
            _layer._canvas = (RectTransform)go.transform;
            _layer._scaler = scaler;
            _layer.ApplyScale();
            return _layer;
        }

        private readonly List<SpeechBalloon> _laid = new List<SpeechBalloon>();
        private readonly List<BalloonItem> _items = new List<BalloonItem>();

        /// <summary>
        /// The [Chatter] BalloonScale setting, as the canvas's reference height: a smaller canvas shows everything on it
        /// larger. The layout works in canvas units, so it follows.
        /// </summary>
        private void ApplyScale()
        {
            float s = Plugin.ChatterBalloonScale != null ? Mathf.Clamp(Plugin.ChatterBalloonScale.Value, 0.5f, 1.5f) : 1f;
            if (s == _scale) return;
            _scale = s;
            _scaler.referenceResolution = new Vector2(1920f, 1080f) / s;
        }

        // Something to draw, or to put away.
        private bool Busy()
        {
            foreach (var b in _balloons)
                if (b.Active || b.Shown || b.Placed || b.Root && b.Root.activeSelf)
                    return true;
            return false;
        }

        private void LateUpdate()
        {
            if (!Busy())
                return;
            ApplyScale();
            var cam = Camera.main;
            float scale = _canvas.lossyScale.x > 0f ? _canvas.lossyScale.x : 1f;
            Vector2 screen = _canvas.rect.size;
            _laid.Clear();
            _items.Clear();
            bool gameBookOpen = GameBookOpen;
            foreach (var b in _balloons)
            {
                bool show = !gameBookOpen && b.Active && b.Alpha > 0.001f && cam && b.Measure();
                if (show)
                {
                    // A head just off the screen still gets its balloon (held at the edge, tail pointing out); one well
                    // outside it, or beside the camera (where the projection runs wild), doesn't.
                    Vector3 p = cam.WorldToScreenPoint(b.Head);
                    float slackX = Screen.width * OffScreenSlack, slackY = Screen.height * OffScreenSlack;
                    if (b.Loud)
                        p = HoldOnScreen(cam, b.Head, p);
                    else
                        show = p.z > 0.5f && p.z < MaxDistance
                               && p.x > -slackX && p.x < Screen.width + slackX && p.y > -slackY && p.y < Screen.height + slackY;
                    if (show)
                    {
                        b.Anchor = new Vector2(p.x / scale, p.y / scale);
                        _laid.Add(b);
                        _items.Add(new BalloonItem(b.Anchor.x, b.Anchor.y, b.Size.x, b.Size.y));
                    }
                }
                if (!show)
                {
                    b.Shown = false;
                    b.Placed = false;
                    if (b.Root && b.Root.activeSelf) b.Root.SetActive(false);
                }
            }

            var spots = BalloonLayout.Solve(_items, screen.x, screen.y);
            float ease = 1f - Mathf.Exp(-Time.unscaledDeltaTime * EaseRate);
            for (int i = 0; i < _laid.Count; i++)
            {
                var b = _laid[i];
                if (!b.Placed) b.TakePalette();
                var target = new Vector2(spots[i].X, spots[i].Y);
                b.Spot = b.Placed ? Vector2.Lerp(b.Spot, target, ease) : target;
                b.Placed = true;
                b.Shown = true;
                if (!b.Root.activeSelf) b.Root.SetActive(true);
                b.Apply();
            }

            // Lower balloons draw over higher ones, so a long tail from a balloon pushed up passes behind the one below
            // instead of across its words.
            _laid.Sort((x, y) => y.Spot.y.CompareTo(x.Spot.y));
            for (int i = 0; i < _laid.Count; i++)
                _laid[i].Rect.SetSiblingIndex(i);
        }

        /// <summary>
        /// The trade book, the port's mission list or the currency exchange is open. Those are drawn in the world just
        /// in front of the camera, so an overlay canvas can't sort under them whatever its order: the balloons hide
        /// instead, and come back where they were when the book closes.
        /// </summary>
        internal static bool GameBookOpen =>
            (EconomyUI.instance && EconomyUI.instance.uiActive)
            || GameState.inPortMissionList
            || (CurrencyExchangeUI.instance && CurrencyExchangeUI.instance.uiActive);

        /// <summary>
        /// A loud balloon's anchor (screen pixels): the head itself when it is on the screen, else the point on the
        /// screen's edge (inset a little) in the head's direction from the centre. The direction comes from the camera's
        /// own frame, so a speaker behind the camera lands on the correct side rather than mirrored.
        /// </summary>
        private static Vector3 HoldOnScreen(Camera cam, Vector3 head, Vector3 projected)
        {
            float w = Screen.width, h = Screen.height;
            float inset = h * 0.08f;
            if (projected.z > 0.5f && projected.x >= inset && projected.x <= w - inset && projected.y >= inset && projected.y <= h - inset)
                return projected;

            Vector3 local = cam.transform.InverseTransformPoint(head);
            var dir = new Vector2(local.x, local.y);
            if (dir.sqrMagnitude < 1e-6f)
                dir = Vector2.down; // straight behind: the bottom edge
            float halfW = w / 2f - inset, halfH = h / 2f - inset;
            float t = Mathf.Min(Mathf.Abs(dir.x) > 1e-6f ? halfW / Mathf.Abs(dir.x) : float.MaxValue,
                                Mathf.Abs(dir.y) > 1e-6f ? halfH / Mathf.Abs(dir.y) : float.MaxValue);
            return new Vector3(w / 2f + dir.x * t, h / 2f + dir.y * t, 1f);
        }

        /// <summary>Teardown: the layer and every balloon go, and the cached font is forgotten.</summary>
        internal static void Shutdown()
        {
            foreach (var b in _balloons.ToArray())
                if (b.Root) Destroy(b.Root);
            _balloons.Clear();
            if (_layer) Destroy(_layer.gameObject);
            _layer = null;
            _font = null;
            _fallbackFont = null;
        }
    }
}
