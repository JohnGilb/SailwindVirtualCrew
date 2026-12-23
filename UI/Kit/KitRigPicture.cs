using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew.UI
{
    /// <summary>Where the current vessel's sails and hull are, for <see cref="KitRigPicture"/>.</summary>
    internal sealed class RigLayout
    {
        public readonly List<ICommonSailActions> Sails = new List<ICommonSailActions>();
        public readonly List<RigSail> Shapes = new List<RigSail>();
        public readonly List<Vector2> Masts = new List<Vector2>(); // z, top
        public float Bow, Stern, HalfBeam, Deck;

        private static Transform _hullOf;
        private static float _bow, _stern, _halfBeam;

        internal static RigLayout Read(IEnumerable<ICommonSailActions> sails)
        {
            var layout = new RigLayout();
            var braces = new List<object>();
            float lowest = float.PositiveInfinity;
            Transform ship = null;
            foreach (var actions in sails)
            {
                var sail = actions.getRealSail();
                if (!sail || !sail.shipRigidbody || !sail.transform.parent)
                    continue;
                ship = sail.shipRigidbody.transform;
                // A sail hangs from its fitting down its mast or stay.
                var head = ship.InverseTransformPoint(sail.transform.position);
                var up = ship.InverseTransformDirection(sail.transform.parent.forward);
                float height = sail.GetScaledHeight();
                var foot = head - up * height;
                var shape = sail.category == SailCategory.staysail ? RigSailShape.Staysail
                    : sail.squareSail ? RigSailShape.Square
                    : sail.category == SailCategory.lateen ? RigSailShape.Lateen
                    : sail.category == SailCategory.other && RigPicture.IsLug(sail.sailName) ? RigSailShape.Lug : RigSailShape.Gaff;
                float chord = RigPicture.Chord(shape, sail.sailArea, height);
                if (shape == RigSailShape.Staysail)
                    chord /= Mathf.Max(0.5f, up.y); // measured square to the stay; drawn level
                int brace = 0;
                if (actions is DualSheetSail dual && dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square && dual.getPortSheetWinch())
                {
                    object winch = dual.getPortSheetWinch();
                    if (!braces.Contains(winch)) braces.Add(winch);
                    brace = braces.IndexOf(winch) + 1;
                }
                layout.Sails.Add(actions);
                layout.Shapes.Add(new RigSail
                {
                    Shape = shape, HeadZ = head.z, HeadY = head.y, FootZ = foot.z, FootY = foot.y, Chord = chord, Braces = brace,
                    Front = shape == RigSailShape.Lateen ? 0.35f : shape == RigSailShape.Lug ? 0.22f : sail.category == SailCategory.junk ? 0.12f : 0f,
                });
                lowest = Mathf.Min(lowest, foot.y);
                if (shape == RigSailShape.Staysail)
                    continue;
                int mast = layout.Masts.FindIndex(m => Mathf.Abs(m.x - foot.z) < 1.2f);
                if (mast < 0) layout.Masts.Add(new Vector2(foot.z, head.y + 0.8f));
                else layout.Masts[mast] = new Vector2(layout.Masts[mast].x, Mathf.Max(layout.Masts[mast].y, head.y + 0.8f));
            }
            if (layout.Sails.Count == 0)
                return layout;

            layout.Deck = Mathf.Clamp(lowest - 0.8f, 1.5f, 4f);
            if (_hullOf != ship)
            {
                _hullOf = ship;
                ReadHull(ship, layout);
            }
            layout.Bow = _bow;
            layout.Stern = _stern;
            layout.HalfBeam = _halfBeam;
            return layout;
        }

        // Once per vessel: it walks every vertex of the hull.
        private static void ReadHull(Transform ship, RigLayout layout)
        {
            try
            {
                var context = CrewBoatContextResolver.Resolve();
                if (context?.WorldBoat && context.TopBoat == ship && VesselHullOutline.TryCapture(context, out var vessel) && vessel.hullOutline.Length >= 6)
                {
                    float shift = Vector3.Dot(context.WorldBoat.position - ship.position, ship.forward);
                    var z = vessel.hullOutline.Where((v, i) => i % 2 == 1).ToList();
                    _bow = z.Max() + shift;
                    _stern = z.Min() + shift;
                    _halfBeam = vessel.hullOutline.Where((v, i) => i % 2 == 0).Max(v => Mathf.Abs(v));
                    return;
                }
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("SailPictures", "Could not read the hull for the boat picture: " + e.Message);
            }
            _bow = layout.Shapes.Max(s => s.FootZ) + 1f;
            _stern = layout.Shapes.Min(s => s.FootZ - s.Chord * 0.7f);
            _halfBeam = (_bow - _stern) * 0.13f;
        }
    }

    /// <summary>
    /// The whole boat's sails under one set of orders: from above, how each is sheeted (red to port, green to
    /// starboard), and below it from the side, how far each is set. Sails the orders leave alone are faint and dashed.
    /// Pointing at a sail names it; clicking one tells the window.
    /// </summary>
    internal sealed class KitRigPicture : KitElement
    {
        private readonly RigPictureGraphic _graphic;

        internal KitRigPicture(Transform parent, ShipPreviewSource source)
        {
            var rect = NewRect("Rig", parent);
            Go = rect.gameObject;
            _graphic = Go.AddComponent<RigPictureGraphic>();
            _graphic.State = source.State;
            _graphic.Marked = source.Marked;
            _graphic.Clicked = source.Clicked;
            _graphic.WindFrom = source.WindFrom;
        }

        internal override void ApplyTheme() => _graphic.SetVerticesDirty();

        /// <summary>What saved orders do to a sail. <paramref name="lee"/>: the side sails blow to, 0 for as they lie now.</summary>
        internal static RigSailState FromOrders(ICommonSailActions sail, StandingOrderTargets orders, int lee)
        {
            if (orders == null || !orders.HasAny)
                return null;
            if (lee == 0)
                lee = LeeNow(sail);
            var state = new RigSailState { Trim = orders.HasTrim };
            if (orders.HasHalyard)
                state.Set = orders.Halyard;
            if (sail is SimpleSail && orders.HasSimpleSheet)
                state.Angle = RigPicture.SheetAngle(orders.SimpleSheet, lee);
            else if (sail is DualSheetSail dual && (orders.HasPortSheet || orders.HasStarboardSheet))
            {
                if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                    state.Angle = RigPicture.JibAngle(orders.HasPortSheet ? orders.PortSheet : 1f, orders.HasStarboardSheet ? orders.StarboardSheet : 1f, lee);
                else if (orders.HasPortSheet && orders.HasStarboardSheet && SquareBrace.TrySwing(dual, out float min, out float max))
                {
                    SquareBrace.Fit(dual, orders.PortSheet, orders.StarboardSheet, out float port, out float starboard);
                    state.Angle = SailPictures.SquareAngle(port, starboard, min, max);
                }
            }
            return state;
        }

        /// <summary>How a sail is set and sheeted now.</summary>
        internal static RigSailState Now(ICommonSailActions sail)
        {
            float set = KitSailCommandPalette.HalyardSet(sail);
            return new RigSailState { Set = float.IsNaN(set) ? 1f : Mathf.Clamp01(set), Angle = AngleNow(sail) };
        }

        // A sail turns about its mast or stay, clockwise from above. That takes a yard's starboard arm aft, but the
        // clew of any other sail to port.
        private static float AngleNow(ICommonSailActions sail)
        {
            var real = sail.getRealSail();
            if (!real) return 0f;
            float turned = Mathf.DeltaAngle(0f, real.transform.localEulerAngles.z);
            return real.squareSail ? turned : -turned;
        }

        private static int LeeNow(ICommonSailActions sail)
        {
            var real = sail.getRealSail();
            return real && !real.squareSail && AngleNow(sail) < -2f ? -1 : 1;
        }

        /// <summary>
        /// The group to select when a sail is clicked: the smallest it is in, and on further clicks the next one up.
        /// </summary>
        internal static SailGroup NextGroup(VirtualCrewManager manager, ICommonSailActions sail, SailGroup selected)
        {
            var groups = manager.SailGroups.Where(g => g.Contains(sail)).OrderBy(g => g.GetMembers(manager.AllSails).Count()).ToList();
            return groups.Count == 0 ? selected : groups[(groups.IndexOf(selected) + 1) % groups.Count];
        }
    }

    internal sealed class RigPictureGraphic : MaskableGraphic, IPointerDownHandler, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
    {
        private const float PlanShare = 0.52f, Edge = 8f; // the view from above, over the view from the side
        private const float BeamStretch = 1.6f; // so that the hull reads as one under the sails
        private const float Seconds = 0.25f;

        internal Func<ICommonSailActions, RigSailState> State;
        internal Func<ICommonSailActions, bool> Marked;
        internal Action<ICommonSailActions> Clicked;
        internal Func<float?> WindFrom;

        private RigLayout _rig = new RigLayout();
        private List<RigSailState> _states = new List<RigSailState>();
        private float? _wind;
        private int _signature;
        private float _next;
        private bool _hovered;
        private int _pointed = -1;

        // What was drawn, for the pointer: lines from above, sails from the side.
        private readonly List<KeyValuePair<RigMark, List<Vector2>>> _lines = new List<KeyValuePair<RigMark, List<Vector2>>>();
        private readonly List<List<Vector2>> _cloths = new List<List<Vector2>>();

        // ------------------------------------------------------------------ keeping it true

        private void Update()
        {
            if (Time.unscaledTime >= _next)
                Sample();
            if (_hovered)
                Point();
        }

        internal void Sample()
        {
            _next = Time.unscaledTime + Seconds;
            _rig = RigLayout.Read(VirtualCrewManager.Instance.AllSails);
            _states = _rig.Sails.Select(s => State(s) ?? new RigSailState()).ToList();
            _wind = WindFrom();
            int signature = _rig.Sails.Count;
            unchecked
            {
                signature = signature * 31 + (_wind.HasValue ? Mathf.RoundToInt(_wind.Value) : 999);
                for (int i = 0; i < _rig.Sails.Count; i++)
                {
                    var s = _states[i];
                    signature = signature * 31 + _rig.Sails[i].GetHashCode();
                    signature = signature * 31 + (s.Set.HasValue ? Mathf.RoundToInt(s.Set.Value * 50f) : -1);
                    signature = signature * 31 + (s.Angle.HasValue ? Mathf.RoundToInt(s.Angle.Value) : 999);
                    signature = signature * 31 + (s.Trim ? 1 : 0) + (Marked != null && Marked(_rig.Sails[i]) ? 2 : 0);
                }
            }
            if (signature == _signature)
                return;
            _signature = signature;
            SetVerticesDirty();
        }

        // ------------------------------------------------------------------ the pointer

        public void OnPointerEnter(PointerEventData e) => _hovered = true;

        public void OnPointerExit(PointerEventData e)
        {
            _hovered = false;
            _pointed = -1;
            KitTooltip.Hide(this);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            _hovered = false;
            _pointed = -1;
            KitTooltip.Hide(this);
        }

        // Taken here, or the window's frame would take the press and the click would never come.
        public void OnPointerDown(PointerEventData e) { }

        public void OnPointerClick(PointerEventData e)
        {
            int sail = Under(e.position);
            if (sail >= 0)
                Clicked?.Invoke(_rig.Sails[sail]);
        }

        private void Point()
        {
            int sail = Under(Input.mousePosition);
            if (sail == _pointed)
                return;
            _pointed = sail;
            if (sail < 0) KitTooltip.Hide(this);
            else KitTooltip.Show(this, Describe(sail));
        }

        private int Under(Vector2 screen)
        {
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screen, null, out var at))
                return -1;
            // The smallest sail under the pointer: one behind a bigger one can still be picked.
            int best = -1;
            float least = float.PositiveInfinity;
            for (int i = 0; i < _cloths.Count && i < _rig.Sails.Count; i++)
            {
                float area = Mathf.Abs(Area(_cloths[i]));
                if (area < least && Inside(_cloths[i], at)) { best = i; least = area; }
            }
            if (best >= 0)
                return best;
            float nearest = 7f;
            foreach (var line in _lines)
                for (int i = 1; i < line.Value.Count; i++)
                {
                    float d = Distance(at, line.Value[i - 1], line.Value[i]);
                    if (d < nearest && line.Key.Sails[0] < _rig.Sails.Count) { nearest = d; best = line.Key.Sails[0]; }
                }
            return best;
        }

        private string Describe(int i)
        {
            var s = _states[i];
            var parts = new List<string>();
            if (s.Set.HasValue)
                parts.Add(s.Reefed ? "reefed" : s.Set.Value > 0.97f ? "fully set" : Mathf.RoundToInt(s.Set.Value * 100f) + "% set");
            if (s.Trim)
                parts.Add("trimmed");
            if (s.Angle.HasValue)
            {
                int degrees = Mathf.RoundToInt(Mathf.Abs(s.Angle.Value));
                string side = s.Angle.Value < 0f ? "port" : "starboard";
                parts.Add(_rig.Shapes[i].Shape == RigSailShape.Square
                    ? degrees == 0 ? "yard square" : "yard braced " + degrees + "° to " + side
                    : "out to " + side + " " + degrees + "°");
            }
            return _rig.Sails[i].getSailName() + ": " + (parts.Count == 0 ? "no order" : string.Join(", ", parts.ToArray()));
        }

        // ------------------------------------------------------------------ drawing

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            _lines.Clear();
            _cloths.Clear();
            var rect = rectTransform.rect;
            if (_rig.Sails.Count == 0 || rect.width < 40f || rect.height < 40f)
                return;
            SailDrawing.Block(vh, rect.xMin, rect.yMin, rect.xMax, rect.yMax, KitTheme.Button);

            float fore = _rig.Bow, aft = _rig.Stern;
            foreach (var s in _rig.Shapes)
            {
                fore = Mathf.Max(fore, s.FootZ + s.Chord * s.Front);
                aft = Mathf.Min(aft, s.FootZ - (s.Shape == RigSailShape.Square ? 0f : s.Chord * (1f - s.Front)));
            }
            float below = rect.height * (1f - PlanShare);
            var plan = new Rect(rect.xMin, rect.yMin + below, rect.width, rect.height - below);
            var side = new Rect(rect.xMin, rect.yMin, rect.width, below);
            FromAbove(vh, Inset(plan), fore, aft);
            FromTheSide(vh, Inset(side), fore, aft);
        }

        private static Rect Inset(Rect r) => new Rect(r.x + Edge, r.y + Edge, r.width - 2f * Edge, r.height - 2f * Edge);

        private bool IsMarked(int i) => Marked != null && Marked(_rig.Sails[i]);

        /// <summary>How far forward her bowsprit reaches: to whatever is carried beyond the bow. The bow itself for none.</summary>
        private float Bowsprit
        {
            get
            {
                float beyond = _rig.Shapes.Max(s => s.AnchorZ);
                return beyond > _rig.Bow + 0.3f ? beyond : _rig.Bow;
            }
        }

        private void FromAbove(VertexHelper vh, Rect r, float fore, float aft)
        {
            float widest = Mathf.Max(_rig.HalfBeam * BeamStretch, _rig.Shapes.Max(s => s.Shape == RigSailShape.Square ? s.Chord / 2f : s.Chord * 0.8f));
            // A yard reaches fore and aft when it is braced round, which matters for one on the bowsprit.
            foreach (var s in _rig.Shapes)
                if (s.Shape == RigSailShape.Square)
                {
                    fore = Mathf.Max(fore, s.HeadZ + s.Chord * 0.45f);
                    aft = Mathf.Min(aft, s.HeadZ - s.Chord * 0.45f);
                }
            float scale = Mathf.Min((r.height - 4f) / (fore - aft), r.width / 2f / widest);
            float middle = r.center.x, top = r.center.y - 2f + (fore - aft) * scale / 2f;
            Func<float, float> y = z => top - (fore - z) * scale;

            float beam = _rig.HalfBeam * BeamStretch * scale;
            var hull = new List<Vector2>();
            for (int side = 1; side >= -1; side -= 2)
                for (int i = 0; i <= 10; i++)
                {
                    float t = (side > 0 ? i : 10 - i) / 10f;
                    // Full at the beam a third of the way back, a little narrower at the transom.
                    float half = beam * (t < 0.45f ? Mathf.Sin(t / 0.45f * Mathf.PI / 2f) : 1f - 0.12f * (t - 0.45f) / 0.55f);
                    if (t == 0f && side < 0) continue;
                    hull.Add(new Vector2(middle + side * half, y(Mathf.Lerp(_rig.Bow, _rig.Stern, t))));
                }
            SailDrawing.Fill(vh, hull, SailPictureGraphic.Deck);
            SailDrawing.Stroke(vh, hull, 1.5f, SailPictureGraphic.Ink, closed: true);
            if (Bowsprit > _rig.Bow)
                SailDrawing.Line(vh, new Vector2(middle, y(_rig.Bow - (_rig.Bow - _rig.Stern) * 0.08f)), new Vector2(middle, y(Bowsprit)), 2.5f, SailPictureGraphic.Ink);
            foreach (var mast in _rig.Masts)
                SailDrawing.Dot(vh, new Vector2(middle, y(mast.x)), 3f, SailPictureGraphic.Ink);

            foreach (var mark in RigPicture.Marks(_rig.Shapes, _states))
            {
                float a = (mark.Angle ?? 0f) * Mathf.Deg2Rad;
                bool square = mark.Shape == RigSailShape.Square;
                var at = new Vector2(middle, y(mark.Z) + (square ? 4f : mark.Shape == RigSailShape.Staysail ? 0f : -3f));
                Vector2 from, bend, to;
                if (square)
                {
                    float half = Mathf.Max(12f, mark.Length * scale / 2f);
                    var arm = new Vector2(Mathf.Cos(a), -Mathf.Sin(a)) * half;
                    from = at - arm;
                    to = at + arm;
                    bend = at + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * half * 0.5f;
                }
                else
                {
                    float length = Mathf.Max(14f, mark.Length * scale);
                    var along = new Vector2(Mathf.Sin(a), -Mathf.Cos(a));
                    var lee = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * (a < 0f ? -1f : 1f);
                    from = at - along * length * mark.Front;
                    to = at + along * length * (1f - mark.Front);
                    bend = (from + to) / 2f + lee * (mark.Angle.HasValue ? length * 0.2f : 0f);
                }
                var line = SailDrawing.Curve(from, bend, to);
                _lines.Add(new KeyValuePair<RigMark, List<Vector2>>(mark, line));
                if (mark.Sails.Any(IsMarked))
                    SailDrawing.Stroke(vh, line, 8f, Faded(KitTheme.ButtonSelected, 0.6f), closed: false);
                if (mark.Reefed)
                    SailDrawing.Stroke(vh, line, 1.5f, Faded(SailPictureGraphic.Ink, 0.55f), closed: false);
                else if (mark.Angle.HasValue)
                    SailDrawing.Stroke(vh, line, 3f, SailPictureGraphic.SideColour(mark.Angle.Value), closed: false);
                else
                    SailDrawing.Dashes(vh, line, 1.5f, Faded(SailPictureGraphic.Ink, 0.7f));
            }
            var arrow = _wind.HasValue ? WindArrow(vh, r, beam) : (Vector2?)null;

            // Last, so that nothing is drawn over them and all the lines they must keep clear of are known.
            var taken = new List<Vector2>();
            foreach (var line in _lines)
                if (line.Key.Trim || line.Key.Count > 1)
                {
                    var at = ClearSpot(line.Key, line.Value, hull, arrow, taken, r);
                    taken.Add(at);
                    if (line.Key.Trim)
                    {
                        SailDrawing.Glyph(vh, 'T', at, 9f, SailPictureGraphic.Ink);
                        continue;
                    }
                    SailDrawing.Glyph(vh, 'x', at + new Vector2(-4f, -1f), 6f, SailPictureGraphic.Ink);
                    SailDrawing.Glyph(vh, (char)('0' + Mathf.Min(9, line.Key.Count)), at + new Vector2(4f, 0f), 8f, SailPictureGraphic.Ink);
                }
        }

        // Where to write a line's mark: beside one of its ends or its middle, closer to it than to any other line, and
        // clear of everything drawn. The first such place, or else the clearest.
        private Vector2 ClearSpot(RigMark mark, List<Vector2> line, List<Vector2> hull, Vector2? arrow, List<Vector2> taken, Rect r)
        {
            const float room = 9f, inset = 7f;
            Vector2 from = line[0], to = line[line.Count - 1], along = (to - from).normalized;
            var ends = new List<KeyValuePair<Vector2, Vector2>> { new KeyValuePair<Vector2, Vector2>(to, along) };
            if (mark.Shape == RigSailShape.Square)
                ends.Add(new KeyValuePair<Vector2, Vector2>(from, -along));
            ends.Add(new KeyValuePair<Vector2, Vector2>(line[line.Count / 2], new Vector2(-along.y, along.x)));

            var best = to + along * room;
            float most = float.NegativeInfinity;
            for (float away = 10f; away <= 18f; away += 4f)
                foreach (var end in ends)
                    for (int turn = 0; turn < 8; turn++)
                    {
                        // Straight on first, then ever further to either side.
                        float a = ((turn + 1) / 2) * (turn % 2 == 0 ? 45f : -45f) * Mathf.Deg2Rad;
                        var way = new Vector2(end.Value.x * Mathf.Cos(a) - end.Value.y * Mathf.Sin(a), end.Value.x * Mathf.Sin(a) + end.Value.y * Mathf.Cos(a));
                        var spot = end.Key + way * away;
                        if (spot.x < r.xMin + inset || spot.x > r.xMax - inset || spot.y < r.yMin + inset || spot.y > r.yMax - inset)
                            continue;
                        float own = Distance(spot, line, false), clear = Distance(spot, hull, true);
                        foreach (var other in _lines)
                            if (other.Key != mark)
                                clear = Mathf.Min(clear, Distance(spot, other.Value, false) - Mathf.Max(0f, own - room));
                        foreach (var other in taken)
                            clear = Mathf.Min(clear, (spot - other).magnitude - room);
                        if (arrow.HasValue)
                            clear = Mathf.Min(clear, (spot - arrow.Value).magnitude - 20f);
                        clear = Mathf.Min(clear, own);
                        if (clear >= room)
                            return spot;
                        if (clear > most) { most = clear; best = spot; }
                    }
            return best;
        }

        // The wind, blowing in from the edge towards the ship, clear of her hull.
        private Vector2 WindArrow(VertexHelper vh, Rect r, float beam)
        {
            const float length = 40f, head = 11f, margin = 18f;
            float a = _wind.Value * Mathf.Deg2Rad;
            var from = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
            float x = r.width / 2f - margin, y = r.height / 2f - margin;
            var at = from * Mathf.Min(x / Mathf.Max(0.001f, Mathf.Abs(from.x)), y / Mathf.Max(0.001f, Mathf.Abs(from.y)));
            at.x = Mathf.Sign(at.x) * Mathf.Max(Mathf.Abs(at.x), Mathf.Min(x, beam + 26f));
            at += r.center;
            Vector2 tail = at + from * length / 2f, tip = at - from * length / 2f, across = new Vector2(from.y, -from.x);
            SailDrawing.Line(vh, tail, tip + from * head * 0.8f, 4f, SailPictureGraphic.Wind);
            SailDrawing.Fill(vh, new[] { tip, tip + from * head + across * head * 0.7f, tip + from * head - across * head * 0.7f }, SailPictureGraphic.Wind);
            return at;
        }

        private void FromTheSide(VertexHelper vh, Rect r, float fore, float aft)
        {
            const float keel = -1.6f;
            float high = Mathf.Max(_rig.Masts.Count > 0 ? _rig.Masts.Max(m => m.y) : 0f, _rig.Shapes.Max(s => s.HeadY + (s.Shape == RigSailShape.Lug ? (s.HeadY - s.FootY) * LugPeak : 0f)) + 0.8f);
            foreach (var s in _rig.Shapes)
                if (s.Shape == RigSailShape.Square)
                    fore = Mathf.Max(fore, Mathf.Max(s.HeadZ, s.FootZ) + 0.3f + (s.HeadY - s.FootY) * Belly);
            float scale = Mathf.Min(r.width / (fore - aft), r.height / (high - keel));
            float left = r.center.x - (fore - aft) * scale / 2f, bottom = r.center.y - (high - keel) * scale / 2f;
            Func<float, float, Vector2> at = (z, y) => new Vector2(left + (z - aft) * scale, bottom + (y - keel) * scale);

            float bow = _rig.Bow, stern = _rig.Stern, length = bow - stern, deck = _rig.Deck;
            var hull = new List<Vector2>
            {
                at(stern, deck + 0.4f), at(bow, deck + 0.6f), at(bow - length * 0.05f, deck * 0.4f), at(bow - length * 0.13f, keel * 0.6f),
                at(bow - length * 0.26f, keel), at(stern + length * 0.04f, keel * 0.75f),
            };
            SailDrawing.Fill(vh, hull, SailPictureGraphic.Deck);
            SailDrawing.Stroke(vh, hull, 1.5f, SailPictureGraphic.Ink, closed: true);
            foreach (var mast in _rig.Masts)
                if (mast.x < bow) SailDrawing.Line(vh, at(mast.x, deck), at(mast.x, mast.y), 1.8f, SailPictureGraphic.Ink);
            float beyond = Bowsprit;
            if (beyond > bow)
            {
                var end = _rig.Shapes.First(s => s.AnchorZ == beyond);
                SailDrawing.Line(vh, at(bow - length * 0.05f, deck + 0.5f), at(beyond, end.AnchorY), 1.8f, SailPictureGraphic.Ink);
            }
            for (int i = 0; i < _rig.Shapes.Count; i++)
                if (_rig.Shapes[i].Shape == RigSailShape.Staysail)
                    SailDrawing.Line(vh, at(_rig.Shapes[i].FootZ, _rig.Shapes[i].FootY), at(_rig.Shapes[i].HeadZ, _rig.Shapes[i].HeadY), 1.2f, Faded(SailPictureGraphic.Ink, 0.7f));

            for (int i = 0; i < _rig.Shapes.Count; i++)
            {
                var state = _states[i];
                bool set = state.Set.HasValue && !state.Reefed;
                var cloth = Cloth(_rig.Shapes[i], Mathf.Max(0.07f, state.Set ?? 1f), at);
                _cloths.Add(cloth);
                if (IsMarked(i))
                    SailDrawing.Stroke(vh, cloth, 5f, KitTheme.ButtonSelected, closed: true);
                if (state.Set.HasValue)
                {
                    SailDrawing.Fill(vh, cloth, Faded(SailPictureGraphic.Plain, set ? 0.38f : 0.15f));
                    SailDrawing.Stroke(vh, cloth, 1.6f, SailPictureGraphic.Plain, closed: true);
                }
                else
                    SailDrawing.Dashes(vh, cloth, 1.2f, Faded(SailPictureGraphic.Ink, 0.6f), closed: true);
            }
        }

        /// <summary>How far a lug's yard peaks above where it hangs, as a share of the drop from there to the foot.</summary>
        private const float LugPeak = 0.55f;

        /// <summary>How far a set square bellies forward, as a share of its drop.</summary>
        private const float Belly = 0.3f;

        // A sail from the side, set this far. A halyard hoists a fore-and-aft sail from its foot and drops a square from its yard.
        private static List<Vector2> Cloth(RigSail s, float set, Func<float, float, Vector2> at)
        {
            var head = new Vector2(s.HeadZ, s.HeadY);
            var foot = new Vector2(s.FootZ, s.FootY);
            var points = new List<Vector2>();
            switch (s.Shape)
            {
                case RigSailShape.Square:
                    // A circular arc from the yard to the foot, bellied forward, as in the halyard pictures.
                    foreach (var p in Arc(head, Vector2.Lerp(head, foot, set), Belly)) points.Add(at(p.x + 0.3f, p.y));
                    break;
                case RigSailShape.Staysail:
                {
                    // Head and tack stay on the stay; the clew comes aft and down as it is let out.
                    var clew = Vector2.Lerp((head + foot) / 2f, new Vector2(foot.x - s.Chord, foot.y + 0.5f), set);
                    points.Add(at(head.x, head.y));
                    points.Add(at(foot.x, foot.y));
                    points.Add(at(clew.x, clew.y));
                    break;
                }
                case RigSailShape.Lateen:
                {
                    float front = foot.x + s.Chord * s.Front, back = foot.x - s.Chord * (1f - s.Front), tall = head.y - foot.y;
                    points.Add(at(front, foot.y));
                    points.Add(at(Mathf.Lerp(front, back + s.Chord * 0.15f, set), foot.y + tall * 1.15f * set));
                    points.Add(at(back, foot.y));
                    break;
                }
                case RigSailShape.Lug:
                {
                    // The yard slants up across the mast, from its lower end forward to a peak aft.
                    float tall = (head.y - foot.y) * set, front = foot.x + s.Chord * s.Front, back = foot.x - s.Chord * (1f - s.Front);
                    points.Add(at(front, foot.y));
                    points.Add(at(front, foot.y + tall));
                    points.Add(at(foot.x - s.Chord * 0.42f, foot.y + tall * (1f + LugPeak)));
                    points.Add(at(back, foot.y + tall * 0.2f));
                    break;
                }
                default:
                {
                    var luff = Vector2.Lerp(foot, head, set);
                    float front = s.Chord * s.Front, back = s.Chord * (1f - s.Front);
                    points.Add(at(foot.x + front, foot.y));
                    points.Add(at(luff.x + front, luff.y - (head.y - foot.y) * 0.1f * set));
                    points.Add(at(luff.x - back * 0.75f, luff.y));
                    points.Add(at(foot.x - back, foot.y));
                    break;
                }
            }
            return points;
        }

        /// <summary>Points along the circular arc from one point to another below it, bulging forward by a share of its chord.</summary>
        private static IEnumerable<Vector2> Arc(Vector2 from, Vector2 to, float bulge)
        {
            const int segments = 14;
            float chord = (to - from).magnitude;
            var down = (to - from) / Mathf.Max(0.001f, chord);
            var forward = new Vector2(-down.y, down.x); // z runs right, y up
            if (forward.x < 0f) forward = -forward;
            float sagitta = chord * bulge, radius = (chord * chord / 4f + sagitta * sagitta) / (2f * Mathf.Max(0.001f, sagitta));
            var centre = (from + to) / 2f - forward * (radius - sagitta);
            float half = Mathf.Asin(Mathf.Clamp01(chord / 2f / radius));
            for (int i = 0; i <= segments; i++)
            {
                float a = Mathf.Lerp(-half, half, i / (float)segments);
                yield return centre + forward * Mathf.Cos(a) * radius + down * Mathf.Sin(a) * radius;
            }
        }

        private static Color Faded(Color c, float alpha) { c.a *= alpha; return c; }

        // ------------------------------------------------------------------ measuring

        private static float Area(List<Vector2> shape)
        {
            float sum = 0f;
            for (int i = 0, k = shape.Count - 1; i < shape.Count; k = i++)
                sum += shape[k].x * shape[i].y - shape[i].x * shape[k].y;
            return sum / 2f;
        }

        private static bool Inside(List<Vector2> shape, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, k = shape.Count - 1; i < shape.Count; k = i++)
                if (shape[i].y > p.y != shape[k].y > p.y
                    && p.x < (shape[k].x - shape[i].x) * (p.y - shape[i].y) / (shape[k].y - shape[i].y) + shape[i].x)
                    inside = !inside;
            return inside;
        }

        private static float Distance(Vector2 p, List<Vector2> line, bool closed)
        {
            float least = closed ? Distance(p, line[line.Count - 1], line[0]) : float.PositiveInfinity;
            for (int i = 1; i < line.Count; i++)
                least = Mathf.Min(least, Distance(p, line[i - 1], line[i]));
            return least;
        }

        private static float Distance(Vector2 p, Vector2 a, Vector2 b)
        {
            var along = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, along) / Mathf.Max(0.001f, along.sqrMagnitude));
            return (p - a - along * t).magnitude;
        }
    }
}
