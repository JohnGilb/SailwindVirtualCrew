using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    public enum SailPictureKind
    {
        /// <summary>From above, the bow up: a jib or staysail, tacked at the bow.</summary>
        JibSheet,
        /// <summary>From above: a sail hinged at the mast (gaff, lateen, junk).</summary>
        SingleSheet,
        /// <summary>From above: a yard across the mast.</summary>
        SquareSheet,
        /// <summary>From the side, the bow to the right: how far the sail is set.</summary>
        JibHalyard,
        SingleHalyard,
        SquareHalyard,
        /// <summary>A gaff that carries a topsail, and one with a ringtail as well (MoreSailwindSails).</summary>
        TopsailGaffHalyard,
        RingtailGaffHalyard,
    }

    /// <summary>
    /// The ship and one sail as a few thick lines, filling a <see cref="KitButton"/>. Sheets are seen from above with
    /// the sail red to port and green to starboard; halyards from the side. Drawn as a mesh, so it stays sharp at any
    /// size, with a soft edge because the canvas has no anti-aliasing.
    /// </summary>
    public sealed class SailPictureGraphic : MaskableGraphic
    {
        // The drawing is laid out in a box this size, y down from the top, and scaled to fit the button.
        private const float Box = 40f;
        private const float MostScale = 1f;

        private static readonly Vector2[] Hull = BuildHull();
        private static readonly Vector2[] Side =
        {
            new Vector2(4f, 31f), new Vector2(37f, 31f), new Vector2(35.5f, 34.5f), new Vector2(32.5f, 37.2f),
            new Vector2(28f, 38.5f), new Vector2(4.5f, 37.5f),
        };

        private SailPictureKind _kind;
        private float _value;
        private bool _current;
        private float _scale = 1f;
        private Vector2 _middle;
        private readonly List<Vector2> _points = new List<Vector2>();

        /// <summary>
        /// What to draw. A sheet: the angle the sail is swung, in degrees, positive to starboard for a jib or single
        /// sheet; for a yard, positive turns it clockwise seen from above (the port yardarm forward). A halyard: how
        /// far the sail is set, 0 to 1.
        /// </summary>
        public void Show(SailPictureKind kind, float value)
        {
            if (kind == _kind && Mathf.Abs(value - _value) < 0.05f)
                return;
            _kind = kind;
            _value = value;
            SetVerticesDirty();
        }

        /// <summary>Frames the picture: the sail is set this way now.</summary>
        public bool Current
        {
            get => _current;
            set { if (_current != value) { _current = value; SetVerticesDirty(); } }
        }

        /// <summary>Draws with the night colours (true) or the day ones (false) whatever the theme; null follows it.</summary>
        internal bool? NightColours
        {
            get => _nightColours;
            set { if (_nightColours != value) { _nightColours = value; SetVerticesDirty(); } }
        }
        private bool? _nightColours;

        /// <summary><see cref="NightColours"/> of the picture being drawn just now.</summary>
        private static bool? _drawingNight;
        private static bool Night => _drawingNight ?? KitTheme.Dark;

        internal static Color Ink => Night ? new Color(0.84f, 0.77f, 0.67f) : new Color(0.17f, 0.11f, 0.08f);
        internal static Color Deck => Night ? new Color(0.20f, 0.15f, 0.12f) : new Color(0.97f, 0.89f, 0.81f);
        internal static Color Port => Night ? new Color(1f, 0.46f, 0.40f) : new Color(0.70f, 0.13f, 0.10f);
        internal static Color Starboard => Night ? new Color(0.44f, 0.82f, 0.55f) : new Color(0.09f, 0.39f, 0.18f);
        internal static Color Wind => Night ? new Color(0.55f, 0.78f, 1f) : new Color(0.10f, 0.33f, 0.62f);
        internal static Color Plain => Night ? new Color(0.95f, 0.78f, 0.55f) : new Color(0.55f, 0.22f, 0.07f);

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            _drawingNight = _nightColours;
            try { Draw(vh); }
            finally { _drawingNight = null; }
        }

        private void Draw(VertexHelper vh)
        {
            vh.Clear();
            var rect = rectTransform.rect;
            if (rect.width < 4f || rect.height < 4f)
                return;
            _scale = Mathf.Min(MostScale * rect.height / 44f, Mathf.Min((rect.width - 2f) / Box, (rect.height - 4f) / Box));
            _middle = rect.center;
            if (_current)
                Frame(vh, rect, 2.5f, KitTheme.ButtonSelected);

            switch (_kind)
            {
                case SailPictureKind.JibSheet:
                case SailPictureKind.SingleSheet:
                    FromAbove(vh);
                    ForeAndAft(vh);
                    break;
                case SailPictureKind.SquareSheet:
                    FromAbove(vh);
                    Yard(vh);
                    break;
                case SailPictureKind.TopsailGaffHalyard:
                case SailPictureKind.RingtailGaffHalyard:
                    Staged(vh, _kind == SailPictureKind.RingtailGaffHalyard ? StagedGaff.Ringtail : StagedGaff.Topsail);
                    break;
                default:
                    FromTheSide(vh);
                    break;
            }
        }

        // ------------------------------------------------------------------ from above

        private void FromAbove(VertexHelper vh)
        {
            Fill(vh, Hull, Deck);
            Stroke(vh, Hull, 1.5f, Ink, closed: true);
            Dot(vh, new Vector2(20f, 20f), 1.8f, Ink);
        }

        private void ForeAndAft(VertexHelper vh)
        {
            bool jib = _kind == SailPictureKind.JibSheet;
            var tack = new Vector2(20f, jib ? 5f : 20f);
            float a = _value * Mathf.Deg2Rad, length = jib ? 18f : 19f;
            float side = _value < 0f ? -1f : 1f;
            // Swung out from dead aft, bellied to leeward (away from the ship's middle).
            var along = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
            var leeward = new Vector2(Mathf.Cos(a), -Mathf.Sin(a)) * side;
            var clew = tack + along * length;
            Curve(tack, (tack + clew) / 2f + leeward * (jib ? 5f : 3f), clew);
            Stroke(vh, _points, 3f, jib ? SideColour(_value) : Plain, closed: false);
        }

        private void Yard(VertexHelper vh)
        {
            float a = _value * Mathf.Deg2Rad;
            var starboardArm = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 14f; // y runs down, so clockwise takes it aft
            var ahead = new Vector2(Mathf.Sin(a), -Mathf.Cos(a));
            var mast = new Vector2(20f, 20f);
            Curve(mast - starboardArm, mast + ahead * 9f, mast + starboardArm);
            Stroke(vh, _points, 3f, SideColour(_value), closed: false);
        }

        internal static Color SideColour(float angle) => Mathf.Abs(angle) < 1f ? Plain : angle < 0f ? Port : Starboard;

        // ------------------------------------------------------------------ from the side

        private void FromTheSide(VertexHelper vh)
        {
            Fill(vh, Side, Deck);
            Stroke(vh, Side, 1.5f, Ink, closed: true);
            float set = Mathf.Clamp01(_value);
            bool jib = _kind == SailPictureKind.JibHalyard, single = _kind == SailPictureKind.SingleHalyard;
            float mast = single ? 23f : jib ? 15f : 17f;
            Line(vh, new Vector2(mast, 31f), new Vector2(mast, 2f), 1.8f, Ink);
            if (jib) Line(vh, new Vector2(mast, 3f), new Vector2(35f, 30f), 1.5f, Ink);
            if (single) Line(vh, new Vector2(mast, 26f), new Vector2(5f, 26f), 1.8f, Ink);
            if (set <= 0.01f)
                return;

            _points.Clear();
            if (jib)
            {
                // Head and tack stay on the stay; the clew comes aft and down as it is let out.
                _points.Add(new Vector2(mast + 1f, 4f));
                _points.Add(new Vector2(34f, 29f));
                _points.Add(Vector2.Lerp(new Vector2(25f, 16f), new Vector2(mast + 1f, 27f), set));
            }
            else if (single)
            {
                _points.Add(new Vector2(mast - 1f, 25f));
                _points.Add(new Vector2(6f, 25f));
                _points.Add(new Vector2(6f + 3f * set, 25f - 20f * set));
                _points.Add(new Vector2(mast - 1f, 25f - 22f * set));
            }
            else
            {
                // Dropped from the yard at the masthead, bellied forward.
                var foot = new Vector2(mast + 1f, 4f + 25f * set);
                Curve(new Vector2(mast + 1f, 4f), new Vector2(mast + 9f + 15f * set, 4f + 13f * set), foot);
            }
            Panel(vh, _points, 2f);
        }

        private void Panel(VertexHelper vh, IList<Vector2> shape, float line)
        {
            var cloth = Plain;
            cloth.a = 0.35f;
            Fill(vh, shape, cloth);
            Stroke(vh, shape, line, Plain, closed: true);
        }

        // A gaff in panels: the topsail fills the corner between the gaff and the mast, the ringtail hangs abaft the
        // mainsail. A panel that is down is left out, and the mainsail sinks only once they all are.
        private void Staged(VertexHelper vh, StagedGaff gaff)
        {
            const float line = 1.6f;
            Fill(vh, Side, Deck);
            Stroke(vh, Side, 1.5f, Ink, closed: true);
            bool ringtail = gaff == StagedGaff.Ringtail;
            float main = StagedGaffs.Main(gaff, _value), leech = ringtail ? 11f : 6f;
            Line(vh, new Vector2(24f, 31f), new Vector2(24f, 1f), 1.8f, Ink);
            Line(vh, new Vector2(24f, 27.5f), new Vector2(leech - 1f, 27.5f), 1.8f, Ink);
            if (main <= 0f)
                return;
            var throat = new Vector2(23f, 26f - 13f * main);
            var peak = new Vector2(leech + 2f * main, 26f - 18.5f * main);
            Panel(vh, new[] { new Vector2(23f, 26f), new Vector2(leech, 26f), peak, throat }, line);
            if (StagedGaffs.TopsailSet(gaff, _value))
                Panel(vh, new[] { new Vector2(23f, 10.5f), new Vector2(peak.x + 1.5f, 5.5f), new Vector2(23f, 1.5f) }, line);
            if (StagedGaffs.RingtailSet(gaff, _value))
                Panel(vh, new[] { new Vector2(leech - 2.5f, 26f), new Vector2(2.5f, 26f), new Vector2(6f, 10f), new Vector2(peak.x - 2.2f, 8.5f) }, line);
        }

        // ------------------------------------------------------------------ shapes

        private static Vector2[] BuildHull()
        {
            var points = new List<Vector2>();
            // Down the starboard side from the stem, across the transom, back up to port.
            for (int i = 0; i <= 10; i++) points.Add(Bezier(new Vector2(20f, 1f), new Vector2(27f, 9f), new Vector2(31f, 20f), new Vector2(30f, 39f), i / 10f));
            for (int i = 10; i > 0; i--) points.Add(Bezier(new Vector2(20f, 1f), new Vector2(13f, 9f), new Vector2(9f, 20f), new Vector2(10f, 39f), i / 10f));
            return points.ToArray();
        }

        private static Vector2 Bezier(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
        {
            float u = 1f - t;
            return u * u * u * a + 3f * u * u * t * b + 3f * u * t * t * c + t * t * t * d;
        }

        private void Curve(Vector2 from, Vector2 bend, Vector2 to)
        {
            _points.Clear();
            const int segments = 12;
            for (int i = 0; i <= segments; i++)
            {
                float t = i / (float)segments, u = 1f - t;
                _points.Add(u * u * from + 2f * u * t * bend + t * t * to);
            }
        }

        private Vector2 Place(Vector2 p) => _middle + new Vector2(p.x - Box / 2f, Box / 2f - p.y) * _scale;

        private void Fill(VertexHelper vh, IList<Vector2> shape, Color32 colour) => SailDrawing.Fill(vh, Placed(shape), colour);

        private void Dot(VertexHelper vh, Vector2 at, float radius, Color32 colour) => SailDrawing.Dot(vh, Place(at), radius * _scale, colour);

        private void Line(VertexHelper vh, Vector2 a, Vector2 b, float width, Color32 colour) => SailDrawing.Line(vh, Place(a), Place(b), width * _scale, colour);

        private void Stroke(VertexHelper vh, IList<Vector2> points, float width, Color32 colour, bool closed) =>
            SailDrawing.Stroke(vh, Placed(points), width * _scale, colour, closed);

        private List<Vector2> Placed(IList<Vector2> points)
        {
            var placed = new List<Vector2>(points.Count);
            for (int i = 0; i < points.Count; i++) placed.Add(Place(points[i]));
            return placed;
        }

        private static void Frame(VertexHelper vh, Rect r, float width, Color32 colour)
        {
            SailDrawing.Block(vh, r.xMin, r.yMin, r.xMax, r.yMin + width, colour);
            SailDrawing.Block(vh, r.xMin, r.yMax - width, r.xMax, r.yMax, colour);
            SailDrawing.Block(vh, r.xMin, r.yMin + width, r.xMin + width, r.yMax - width, colour);
            SailDrawing.Block(vh, r.xMax - width, r.yMin + width, r.xMax, r.yMax - width, colour);
        }
    }

    /// <summary>
    /// A row of pictures running from port to starboard, all on one line while they fit. When they don't, the port
    /// ones, the middle one (if there is one) centred, and the starboard ones each take a line.
    /// </summary>
    public sealed class KitFanLayout : LayoutGroup
    {
        public float Spacing = 4f;

        private bool _oneLine = true;
        private float _height;

        private int Sides => rectChildren.Count / 2;
        private int Middle => rectChildren.Count % 2;

        public override void CalculateLayoutInputHorizontal()
        {
            base.CalculateLayoutInputHorizontal();
            SetLayoutInputForAxis(0f, 0f, 1f, 0);
        }

        public override void CalculateLayoutInputVertical()
        {
            int n = rectChildren.Count;
            _oneLine = SailPictures.OneLine(n, rectTransform.rect.width, Spacing);
            _height = 0f;
            for (int i = 0; i < n; i++)
                _height = Mathf.Max(_height, LayoutUtility.GetPreferredHeight(rectChildren[i]));
            int lines = _oneLine ? 1 : 2 + Middle;
            float total = n == 0 ? 0f : lines * _height + (lines - 1) * Spacing;
            SetLayoutInputForAxis(total, total, 0f, 1);
        }

        public override void SetLayoutHorizontal()
        {
            int n = rectChildren.Count;
            if (n == 0)
                return;
            float width = rectTransform.rect.width;
            int perLine = SailPictures.OneLine(n, width, Spacing) ? n : Mathf.Max(1, Sides);
            float w = (width - (perLine - 1) * Spacing) / perLine;
            for (int i = 0; i < n; i++)
            {
                float x;
                if (perLine == n) x = i * (w + Spacing);
                else if (i < Sides) x = i * (w + Spacing);
                else if (Middle == 1 && i == Sides) x = (width - w) / 2f;
                else x = (n - 1 - i) * (w + Spacing); // mirrored, so each is under the port one with its sheet hauled as far
                SetChildAlongAxis(rectChildren[i], 0, x, w);
            }
        }

        public override void SetLayoutVertical()
        {
            for (int i = 0; i < rectChildren.Count; i++)
            {
                int line = _oneLine || i < Sides ? 0 : Middle == 1 && i == Sides ? 1 : 1 + Middle;
                SetChildAlongAxis(rectChildren[i], 1, line * (_height + Spacing), _height);
            }
        }
    }

    /// <summary>Keeps a row of sail pictures true while it is on screen: the side a sail is on, its swing, its present setting.</summary>
    internal sealed class SailPictureUpdater : MonoBehaviour
    {
        private const float Seconds = 0.25f;

        internal Action Refresh;
        private float _next;

        private void OnEnable() => _next = 0f;

        private void Update()
        {
            if (Refresh == null || Time.unscaledTime < _next)
                return;
            _next = Time.unscaledTime + Seconds;
            Refresh();
        }
    }
}
