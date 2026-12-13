using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The shape of a moored vessel against its dock, for Heave In: the hull's outline (from its walk collider, which
    /// is far truer than the single capsule the boat collides with), which way the dock lies, and the gap between hull
    /// and dock at each end, measured by rays from the hull's side toward the dock. Also the game's line handling:
    /// fairlead and cleat positions, a line's length, and changing it the way the player's scroll wheel does.
    /// </summary>
    internal sealed class HeaveInSurvey
    {
        // Walk colliders (8), the player (11), ignore-raycast (2) and the player-only hull copies (12, which a hull
        // passes straight through) never count as the dock.
        private const int DockRayMask = ~((1 << 2) | (1 << 8) | (1 << 11) | (1 << 12));
        private const int WalkColLayer = 8;
        private const float DockRayLength = 15f;
        private const int SamplesPerHalf = 4;

        private static readonly FieldInfo LengthAdjusterField =
            AccessTools.Field(typeof(PickupableBoatMooringRope), "lengthAdjuster");

        internal Transform WorldBoat { get; private set; }
        internal Transform WalkCol { get; private set; }
        internal Rigidbody Body { get; private set; }
        internal BoatMooringRopes MooringRopes { get; private set; }

        /// <summary>Middle of the hull, in the vessel's frame.</summary>
        internal Vector3 CenterLocal { get; private set; }
        /// <summary>Half the hull's size along each local axis.</summary>
        internal Vector3 ExtentsLocal { get; private set; }
        internal float TopLocal { get; private set; }
        internal float BottomLocal { get; private set; }

        /// <summary>Unit axis toward the dock, in the vessel's frame (horizontal).</summary>
        internal Vector3 TowardDockLocal { get; private set; }
        /// <summary>Unit axis along the dock (the one the halves are split on), in the vessel's frame.</summary>
        internal Vector3 AlongDockLocal { get; private set; }
        internal bool EndOn { get; private set; }

        private readonly List<Collider> _hull = new List<Collider>();

        internal Vector3 TowardDockWorld => Flat(WorldBoat.TransformDirection(TowardDockLocal));
        internal Vector3 AlongDockWorld => Flat(WorldBoat.TransformDirection(AlongDockLocal));

        /// <summary>The current vessel's survey, or null (for tools: no out parameters).</summary>
        internal static HeaveInSurvey Survey() => TryCreate(out var survey, out _) ? survey : null;

        /// <summary>Surveys the current vessel against the cleats its moored lines are made fast to.</summary>
        internal static bool TryCreate(out HeaveInSurvey survey, out string why)
        {
            survey = null;
            why = null;
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.WorldBoat || !context.WalkCol)
            {
                why = "no vessel";
                return false;
            }

            var ropes = context.TopBoat.GetComponent<BoatMooringRopes>()
                ?? context.WorldBoat.GetComponentInParent<BoatMooringRopes>();
            if (ropes == null || ropes.ropes == null)
            {
                why = "this vessel has no mooring lines";
                return false;
            }

            var moored = ropes.ropes.Where(r => r && r.IsMoored()).ToList();
            if (moored.Count == 0)
            {
                why = "no line is made fast";
                return false;
            }

            var s = new HeaveInSurvey
            {
                WorldBoat = context.WorldBoat,
                WalkCol = context.WalkCol,
                Body = moored[0].GetBoatRigidbody(),
                MooringRopes = ropes,
            };
            if (!s.MeasureHull())
            {
                why = "couldn't make out the hull";
                return false;
            }

            var cleats = moored
                .Select(r => s.WorldBoat.InverseTransformPoint(CleatWorld(r)) - s.CenterLocal)
                .ToList();
            bool longX = s.ExtentsLocal.x >= s.ExtentsLocal.z;
            Vector3 longAxis = longX ? Vector3.right : Vector3.forward;
            Vector3 beamAxis = longX ? Vector3.forward : Vector3.right;
            float halfLength = longX ? s.ExtentsLocal.x : s.ExtentsLocal.z;
            float halfBeam = longX ? s.ExtentsLocal.z : s.ExtentsLocal.x;
            var cleatOffsets = cleats.Select(c => (Vector3.Dot(c, beamAxis), Vector3.Dot(c, longAxis))).ToList();
            var facing = MooringHeaveRules.ChooseFacing(cleatOffsets, halfBeam, halfLength);
            s.Face(facing, longAxis, beamAxis);

            // The cleats can mislead: a hull that has surged along the dock past the cleats it is made fast to has them
            // all off one end, and looks moored end-on. When no dock shows that way, look across the other axis.
            if (!s.SeesDock())
            {
                var other = MooringHeaveRules.Facing(cleatOffsets, !facing.Beam);
                s.Face(other, longAxis, beamAxis);
                if (s.SeesDock())
                {
                    CrewDebugLog.Debug("HeaveIn", "No dock " + (facing.Beam ? "abeam" : "ahead or astern")
                        + " where the cleats lie; found it " + (other.Beam ? "abeam" : "ahead or astern") + " instead");
                    facing = other;
                }
                else
                    s.Face(facing, longAxis, beamAxis);
            }

            // Made fast to both sides (a slip, or a dock on each hand): heave in to whichever side is nearer.
            if (facing.Beam
                && cleats.Any(c => Vector3.Dot(c, beamAxis) > halfBeam)
                && cleats.Any(c => Vector3.Dot(c, beamAxis) < -halfBeam))
            {
                float here = s.WorstGap();
                s.TowardDockLocal = -s.TowardDockLocal;
                s.BuildStations();
                float there = s.WorstGap();
                CrewDebugLog.Debug("HeaveIn", "Lines to both sides: worst gap " + here.ToString("0.00") + " m to "
                    + (facing.Sign > 0 ? "+" : "-") + ", " + there.ToString("0.00") + " m to the other side");
                if (there >= here)
                {
                    s.TowardDockLocal = -s.TowardDockLocal;
                    s.BuildStations();
                }
            }
            if (s._stations.Count == 0)
            {
                why = "couldn't make out the hull's side";
                return false;
            }
            survey = s;
            return true;
        }

        // The hull's walk colliders (no items, no player) and their extent in the vessel's frame.
        private bool MeasureHull()
        {
            _hull.Clear();
            foreach (var c in WalkCol.GetComponentsInChildren<Collider>())
            {
                if (!c || !c.enabled || c.isTrigger || c.gameObject.layer != WalkColLayer || c is CharacterController)
                    continue;
                _hull.Add(c);
            }
            if (_hull.Count == 0)
                return false;

            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            foreach (var c in _hull)
            {
                var b = c.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(
                        (i & 1) == 0 ? b.min.x : b.max.x,
                        (i & 2) == 0 ? b.min.y : b.max.y,
                        (i & 4) == 0 ? b.min.z : b.max.z);
                    var local = WalkCol.InverseTransformPoint(corner);
                    min = Vector3.Min(min, local);
                    max = Vector3.Max(max, local);
                }
            }
            CenterLocal = new Vector3((min.x + max.x) * 0.5f, 0f, (min.z + max.z) * 0.5f);
            ExtentsLocal = (max - min) * 0.5f;
            TopLocal = max.y;
            BottomLocal = min.y;
            return true;
        }

        // ------------------------------------------------------------------ the gap

        /// <summary>Which half of the hull (0 or 1, split along the dock) a point in the vessel's frame is in.</summary>
        internal int HalfOf(Vector3 local)
        {
            return Vector3.Dot(local - CenterLocal, AlongDockLocal) < 0f ? 0 : 1;
        }

        private sealed class Station
        {
            internal int Half;
            internal float Along;
            internal float Gunwale;
            internal Vector3 DeckEdge;
        }

        private readonly List<Station> _stations = new List<Station>();

        // Where the gap is measured: a few places along each half, each with the hull's own gunwale height there.
        private void BuildStations()
        {
            _stations.Clear();
            float halfSpan = Mathf.Abs(Vector3.Dot(ExtentsLocal, Abs(AlongDockLocal)));
            for (int half = 0; half < 2; half++)
            {
                for (int k = 0; k < SamplesPerHalf; k++)
                {
                    // From near the middle out toward the end of the half, keeping off the very tip of bow or stern.
                    float f = (k + 0.5f) / SamplesPerHalf * 0.9f;
                    float along = (half == 0 ? -1f : 1f) * f * halfSpan;
                    if (!TryGunwale(along, out float gunwale, out var edge))
                        continue;
                    _stations.Add(new Station { Half = half, Along = along, Gunwale = gunwale, DeckEdge = edge });
                }
            }
        }

        /// <summary>
        /// The top of the hull's side at a place along the dock: the walk collider's highest point is a mast or a
        /// canopy, so the side is traced upward from the keel, and the gunwale is where it stops standing out.
        /// </summary>
        internal bool TryGunwale(float along, out float gunwale, out Vector3 deckEdge)
        {
            gunwale = 0f;
            deckEdge = Vector3.zero;
            const float Step = 0.1f;
            float top = Mathf.Min(TopLocal, BottomLocal + 7f);
            var profile = new List<(float height, float outboard, Vector3 edge)>();
            for (float h = BottomLocal + Step; h <= top; h += Step)
                if (TryHullEdge(along, h, out var e))
                    profile.Add((h, Vector3.Dot(e - CenterLocal, TowardDockLocal), e));
            if (profile.Count == 0)
                return false;

            float widest = profile.Max(p => p.outboard);
            int start = profile.FindIndex(p => p.outboard >= widest - 0.001f);
            int last = start;
            for (int i = start + 1; i < profile.Count; i++)
            {
                if (profile[i].outboard < widest - 0.35f || profile[i].height - profile[i - 1].height > Step * 1.5f)
                    break;
                last = i;
            }
            gunwale = profile[last].height;
            deckEdge = profile[Mathf.Max(start, last - 1)].edge;
            return true;
        }

        /// <summary>
        /// The smallest gap between hull and dock along one half of the hull, from rays cast toward the dock off the
        /// hull's side at several heights (the dock may stand above the deck or below it, on piles or solid). Null when
        /// nothing lies within reach of that half.
        /// </summary>
        // The larger of the two halves' gaps, a side with no dock in reach counting as very far.
        private void Face(DockFacing facing, Vector3 longAxis, Vector3 beamAxis)
        {
            EndOn = !facing.Beam;
            TowardDockLocal = (facing.Beam ? beamAxis : longAxis) * facing.Sign;
            AlongDockLocal = facing.Beam ? longAxis : beamAxis;
            BuildStations();
        }

        /// <summary>True when the rays from the hull's side find the dock from either half.</summary>
        private bool SeesDock() => MeasureGap(0, out _) != null || MeasureGap(1, out _) != null;

        private float WorstGap()
        {
            float worst = 0f;
            for (int half = 0; half < 2; half++)
                worst = Mathf.Max(worst, MeasureGap(half, out _) ?? 1000f);
            return worst;
        }

        internal float? MeasureGap(int half, out string obstacle)
        {
            obstacle = null;
            float? best = null;
            foreach (var station in _stations)
            {
                if (station.Half != half)
                    continue;
                foreach (float drop in new[] { -0.4f, 0.15f, 0.7f, 1.3f })
                {
                    float height = station.Gunwale - drop;
                    if (height < BottomLocal + 0.15f)
                        continue;
                    Vector3 edge = station.DeckEdge;
                    if (drop > 0.2f && !TryHullEdge(station.Along, height, out edge))
                        continue;
                    edge.y = height;
                    if (TryDockDistance(WorldBoat.TransformPoint(edge), out float d, out string what) && (best == null || d < best))
                    {
                        best = d;
                        obstacle = what;
                    }
                }
            }
            return best;
        }

        /// <summary>
        /// Where the hull's side facing the dock is, at a place along the dock and a height (vessel frame): a ray from
        /// well outboard back toward the centreline, against the walk colliders only.
        /// </summary>
        internal bool TryHullEdge(float along, float height, out Vector3 edgeLocal)
        {
            edgeLocal = Vector3.zero;
            float outboard = Mathf.Abs(Vector3.Dot(ExtentsLocal, Abs(TowardDockLocal))) + 3f;
            Vector3 startLocal = CenterLocal + AlongDockLocal * along + TowardDockLocal * outboard;
            startLocal.y = height;
            var ray = new Ray(WalkCol.TransformPoint(startLocal), WalkCol.TransformDirection(-TowardDockLocal));
            float bestDistance = float.MaxValue;
            foreach (var c in _hull)
            {
                if (c && c.Raycast(ray, out var hit, outboard + 1f) && hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    edgeLocal = WalkCol.InverseTransformPoint(hit.point);
                }
            }
            return bestDistance < float.MaxValue;
        }

        // The nearest solid thing (not this vessel, not loose cargo, not a person) straight out from the hull.
        private bool TryDockDistance(Vector3 fromWorld, out float distance, out string what)
        {
            distance = float.MaxValue;
            what = null;
            Vector3 dir = TowardDockWorld;
            var hits = Physics.RaycastAll(fromWorld - dir * 0.05f, dir, DockRayLength, DockRayMask, QueryTriggerInteraction.Ignore);
            foreach (var hit in hits)
            {
                var body = hit.collider.attachedRigidbody;
                if (body == Body || (body && !body.isKinematic && body.mass < 200f) || hit.collider is CharacterController)
                    continue;
                float d = Mathf.Max(0f, hit.distance - 0.05f);
                if (d < distance)
                {
                    distance = d;
                    what = hit.collider.name;
                }
            }
            return distance < float.MaxValue;
        }

        /// <summary>
        /// A stand-in for the gap when no ray finds the dock (a cleat on a post, or a dock face the rays slip under):
        /// how far the cleat lies out from the hull's side, toward the dock. Null when the cleat is too far along the dock
        /// from its line to say.
        /// </summary>
        internal float? CleatGap(PickupableBoatMooringRope rope)
        {
            Vector3 local = WorldBoat.InverseTransformPoint(FairleadWorld(rope));
            float along = Vector3.Dot(local - CenterLocal, AlongDockLocal);
            float cleatAlong = Vector3.Dot(WorldBoat.InverseTransformPoint(CleatWorld(rope)) - CenterLocal, AlongDockLocal);
            float halfSpan = Mathf.Abs(Vector3.Dot(ExtentsLocal, Abs(AlongDockLocal)));
            // Moored end-on the hull is only its beam wide along the dock, and crossed lines reach well past that.
            if (!EndOn && !MooringHeaveRules.CleatShowsGap(cleatAlong, along, halfSpan))
                return null;
            if (!TryGunwale(along, out _, out var edge))
                return null;
            Vector3 offset = CleatWorld(rope) - WorldBoat.TransformPoint(edge);
            return Mathf.Max(0f, Vector3.Dot(Flat(offset), TowardDockWorld) - 0.25f);
        }

        // ------------------------------------------------------------------ lines

        internal static Vector3 FairleadWorld(PickupableBoatMooringRope rope) => MooringLocator.GetRopeAnchorWorld(rope);

        /// <summary>A moored line's end sits on its cleat.</summary>
        internal static Vector3 CleatWorld(PickupableBoatMooringRope rope) => rope.transform.position;

        internal static float Length(PickupableBoatMooringRope rope) => Mathf.Sqrt(Mathf.Max(0f, rope.currentRopeLengthSquared));

        internal static float Run(PickupableBoatMooringRope rope) => Vector3.Distance(FairleadWorld(rope), CleatWorld(rope));

        /// <summary>Height of the cleat above the fairlead (negative when the cleat is lower).</summary>
        internal static float Height(PickupableBoatMooringRope rope) => CleatWorld(rope).y - FairleadWorld(rope).y;

        /// <summary>Horizontal unit direction the line pulls the hull (fairlead toward cleat).</summary>
        internal static Vector3 Lead(PickupableBoatMooringRope rope) => Flat(CleatWorld(rope) - FairleadWorld(rope));

        /// <summary>
        /// Sets a moored line's length through the game's own call, as the scroll wheel does. The game refuses to
        /// shorten a line already straining past its limit; returns the length the line ends up with.
        /// </summary>
        internal static float SetLength(PickupableBoatMooringRope rope, float length)
        {
            float current = Length(rope);
            if (!rope.IsMoored() || Mathf.Abs(length - current) < 0.001f)
                return current;
            rope.ChangeRopeLength(MooringHeaveRules.ChangeFor(current, Mathf.Max(0.05f, length)));
            return Length(rope);
        }

        /// <summary>The player has the line (or its length adjuster) in hand.</summary>
        internal static bool InPlayersHands(PickupableBoatMooringRope rope)
        {
            if (rope.held)
                return true;
            var adjuster = LengthAdjusterField?.GetValue(rope) as MooringRopeLengthAdjuster;
            return adjuster && adjuster.held;
        }

        /// <summary>The dock cleat a moored line is made fast to (its collider is off while a line is on it).</summary>
        internal static GPButtonDockMooring FindCleat(PickupableBoatMooringRope rope)
        {
            var body = rope.GetBoatRigidbody();
            GPButtonDockMooring best = null;
            float bestDistance = 1f;
            foreach (var cleat in MooringLocator.KnownDocks())
            {
                if (!cleat || cleat.spring == null || cleat.spring.connectedBody != body)
                    continue;
                float d = Vector3.Distance(cleat.transform.position, rope.transform.position);
                if (d < bestDistance)
                {
                    best = cleat;
                    bestDistance = d;
                }
            }
            return best;
        }

        internal static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.zero;
        }

        private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
    }
}
