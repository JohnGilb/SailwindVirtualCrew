using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The current vessel and her ground tackle as kedging needs to know them (docs/Kedging.md): the anchor, its rope and
    /// winch, the point on the bow the rope is measured from, the ground at a spot, whether the way there can be swum,
    /// and the shape of the hull for a swimmer to keep clear of.
    /// </summary>
    internal sealed class KedgeSurvey
    {
        /// <summary>Anchor rope further out than this share of it: the anchor is down, or hanging.</summary>
        internal const float StowedShare = 0.05f;
        /// <summary>A swimmer keeps this far off the planking.</summary>
        internal const float HullMargin = 1.2f;
        private const float SwimDepth = 1.2f;
        private const float SampleEvery = 2f;
        private const float HullPartMaxBottom = 0.5f;
        // Something adrift at least this heavy is a vessel, not flotsam.
        private const float VesselMass = 500f;

        internal CrewBoatContext Context { get; private set; }
        internal Transform TopBoat => Context.TopBoat;
        internal Transform WorldBoat => Context.WorldBoat;
        internal Rigidbody Body { get; private set; }
        internal BoatMooringRopes Ropes { get; private set; }
        internal RopeControllerAnchor Rope { get; private set; }
        internal Anchor Anchor { get; private set; }
        internal Rigidbody AnchorBody { get; private set; }
        internal CapsuleCollider AnchorCollider { get; private set; }
        internal GPButtonRopeWinch Winch { get; private set; }

        private HullBox? _hull;

        /// <summary>Where the game measures the rope and its angle from.</summary>
        internal Vector3 BowPoint => Rope.transform.position;

        /// <summary>Where the anchor hangs when it is home: the joint on the ship.</summary>
        internal Vector3 StowPoint => Rope.joint.connectedBody
            ? Rope.joint.connectedBody.transform.TransformPoint(Rope.joint.connectedAnchor)
            : BowPoint;

        internal bool Stowed => !Anchor.IsSet() && Rope.currentLength <= StowedShare;

        internal float RopeOut => Rope.currentLength * Rope.maxLength;

        internal bool Valid => WorldBoat && Body && Rope && Rope.joint && Anchor && AnchorBody && Winch;

        internal static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        internal static bool TryCreate(out KedgeSurvey survey, out string why)
        {
            survey = null;
            why = "she has no anchor to kedge with";
            var context = CrewBoatContextResolver.Resolve();
            var ropes = context == null ? null
                : context.TopBoat.GetComponent<BoatMooringRopes>() ?? context.WorldBoat.GetComponentInParent<BoatMooringRopes>();
            if (ropes == null || !ropes.anchor)
                return false;
            var rope = ropes.GetAnchorController();
            if (!rope || !rope.isActiveAndEnabled || !rope.joint)
                return false;
            var winch = VirtualCrewManager.Instance?.AnchorWinches?.FirstOrDefault(w => w && w.rope == rope);
            var body = context.Rigidbody;
            if (!winch || !body)
                return false;
            survey = new KedgeSurvey
            {
                Context = context, Body = body, Ropes = ropes, Rope = rope, Anchor = ropes.anchor, Winch = winch,
                AnchorBody = ropes.anchor.GetComponent<Rigidbody>(), AnchorCollider = ropes.anchor.GetComponent<CapsuleCollider>(),
            };
            if (!survey.Valid)
                return false;
            why = null;
            return true;
        }

        // ------------------------------------------------------------------ the water and the ground

        internal static float SeaLevel() => WaveSampler.TryGetSeaLevel(out float level) ? level : 0f;

        /// <summary>The spot on the sea's surface a view ray meets, however far; false when it doesn't come down to it.</summary>
        internal static bool TrySeaSpot(Ray view, out Vector3 spot)
        {
            spot = Vector3.zero;
            float sea = SeaLevel();
            if (view.direction.y >= -0.001f || view.origin.y <= sea)
                return false;
            spot = view.GetPoint((sea - view.origin.y) / view.direction.y);
            return true;
        }

        /// <summary>
        /// How deep the ground an anchor would set in lies here; NaN with none, or with something fixed (a dock, a rock)
        /// or another vessel in the way. Read live: the saved soundings cover one island each and miss some shoals.
        /// </summary>
        internal float DepthAt(Vector3 at)
        {
            float sea = SeaLevel(), ground = float.NegativeInfinity, inTheWay = float.NegativeInfinity;
            foreach (var hit in Physics.RaycastAll(new Vector3(at.x, sea + 100f, at.z), Vector3.down, 250f, ~0, QueryTriggerInteraction.Ignore))
            {
                var c = hit.collider;
                if (c.transform.IsChildOf(TopBoat))
                    continue;
                if (hit.rigidbody)
                {
                    if (hit.rigidbody.mass >= VesselMass && hit.point.y > sea - 1f)
                        return float.NaN;
                    continue;
                }
                if (c.gameObject.layer == 14 || c.CompareTag("Terrain") || c.CompareTag("OceanBottom"))
                    ground = Mathf.Max(ground, hit.point.y);
                else if (StopsAShip(c))
                    inTheWay = Mathf.Max(inTheWay, hit.point.y);
            }
            return float.IsNegativeInfinity(ground) || inTheWay > ground + 0.5f ? float.NaN : sea - ground;
        }

        // Docks, rocks and the like. Not the invisible sheets that span a whole town (Gold Rock's "COL").
        private static bool StopsAShip(Collider c)
        {
            int ship = LayerMask.NameToLayer("BoatCapsule");
            if (ship >= 0 && Physics.GetIgnoreLayerCollision(ship, c.gameObject.layer))
                return false;
            return Mathf.Max(c.bounds.size.x, c.bounds.size.z) < 1000f;
        }

        /// <summary>Height of the bow point over the ground at a spot that deep.</summary>
        internal float HeightOver(float depth) => BowPoint.y - SeaLevel() + depth;

        /// <summary>
        /// Why the anchor can't be taken to a spot: the reason's code for the crew's line (fail.kedge), with the words for
        /// the Captain's notice; null when it can. <paramref name="depth"/> is the depth there.
        /// </summary>
        internal string Refusal(Vector3 spot, out float depth, out string words)
        {
            float distance = Flat(BowPoint, spot);
            depth = float.NaN;
            words = "that's further than the anchor rope reaches";
            // Beyond any reach, whatever the depth: don't read the ground that far off.
            if (distance > KedgeRules.LongestRun(Rope.maxLength))
                return "too_far";
            Vector3 local = WorldBoat.InverseTransformPoint(spot);
            words = "that's too close to haul on";
            if (Hull.Grown(HullMargin).Contains(local.x, local.z))
                return "too_close";
            depth = DepthAt(spot);
            words = "there's no letting an anchor go there";
            if (float.IsNaN(depth) || depth < SwimDepth)
                return "blocked";
            switch (KedgeRules.Check(distance, HeightOver(depth), Rope.maxLength))
            {
                case KedgeRefusal.TooFar:
                    words = "that's further than the anchor rope reaches";
                    return "too_far";
                case KedgeRefusal.TooClose:
                    words = "that's too close to haul on";
                    return "too_close";
                case KedgeRefusal.TooDeep:
                    words = "it's too deep there to haul on the anchor";
                    return "too_deep";
            }
            words = "there's something in the way of swimming the anchor there";
            if (!WayIsClear(WaterEntry(spot), spot))
                return "blocked";
            words = null;
            return null;
        }

        /// <summary>Range and depth alone, for the wheel's caption.</summary>
        internal KedgeRefusal Preview(Vector3 spot, out float distance)
        {
            distance = Flat(BowPoint, spot);
            if (distance > KedgeRules.LongestRun(Rope.maxLength))
                return KedgeRefusal.TooFar;
            float depth = DepthAt(spot);
            return float.IsNaN(depth) ? KedgeRefusal.None : KedgeRules.Check(distance, HeightOver(depth), Rope.maxLength);
        }

        private bool WayIsClear(Vector3 from, Vector3 to)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(Flat(from, to) / SampleEvery));
            for (int i = 1; i <= steps; i++)
                if (!(DepthAt(Vector3.Lerp(from, to, i / (float)steps)) >= SwimDepth))
                    return false;
            return true;
        }

        // ------------------------------------------------------------------ the hull and the deck

        /// <summary>
        /// The hull from above, boat-local: the walk collider's parts that reach down to the waterline (no yards or spars),
        /// with the mooring cleats and the point the anchor hangs from.
        /// </summary>
        internal HullBox Hull
        {
            get
            {
                if (!_hull.HasValue)
                    _hull = MeasureHull();
                return _hull.Value;
            }
        }

        private HullBox MeasureHull()
        {
            var points = new List<Vector3> { WorldBoat.InverseTransformPoint(StowPoint) };
            if (MooringLocator.TryScan(out var scan))
                points.AddRange(scan.Ropes.Where(r => r.Rope).Select(r => r.AnchorLocal));
            var walk = Context.WalkCol;
            if (walk)
                foreach (var c in walk.GetComponentsInChildren<Collider>())
                {
                    if (!c || c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy)
                        continue;
                    var b = c.bounds;
                    if (walk.InverseTransformPoint(b.min).y > HullPartMaxBottom)
                        continue;
                    for (int i = 0; i < 4; i++)
                        points.Add(walk.InverseTransformPoint(new Vector3((i & 1) == 0 ? b.min.x : b.max.x, b.min.y, (i & 2) == 0 ? b.min.z : b.max.z)));
                }
            var box = new HullBox(points.Min(p => p.x), points.Max(p => p.x), points.Min(p => p.z), points.Max(p => p.z));
            CrewDebugLog.Debug(KedgeOperation.LogPhase, "Hull from above: x " + box.MinX.ToString("0.0") + ".." + box.MaxX.ToString("0.0")
                + ", z " + box.MinZ.ToString("0.0") + ".." + box.MaxZ.ToString("0.0"));
            return box;
        }

        /// <summary>Where the deckhand goes into the water on the way to a spot: a leap off the bow, clear of the hull.</summary>
        internal Vector3 WaterEntry(Vector3 spot)
        {
            Vector3 bow = WorldBoat.InverseTransformPoint(BowPoint), to = WorldBoat.InverseTransformPoint(spot) - bow;
            to.y = 0f;
            Vector3 entry = bow + to.normalized * 2.5f;
            float x = entry.x, z = entry.z;
            SwimCourse.KeepOut(Hull.Grown(HullMargin + 0.2f), ref x, ref z);
            return WorldBoat.TransformPoint(new Vector3(x, bow.y, z));
        }

        /// <summary>
        /// The deck nearest the anchor, boat-local: looked for from the bow back toward the winch, at the winch's height,
        /// so a deck below or a spar isn't taken for it.
        /// </summary>
        internal bool TryFindBowStand(out Vector3 standLocal)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            Vector3 bow = WorldBoat.InverseTransformPoint(StowPoint), winch = WorldBoat.InverseTransformPoint(Winch.transform.position);
            standLocal = winch;
            if (navigation == null)
                return false;
            for (int i = 0; i <= 10; i++)
            {
                Vector3 probe = Vector3.Lerp(bow, winch, i / 10f);
                probe.y = winch.y - 0.6f;
                if (!navigation.TryProjectLocalToNavMeshQuiet(probe, 1.2f, out var found) || Mathf.Abs(found.y - probe.y) > 1.2f)
                    continue;
                // In from the edge: a spot right on it can be reached a deck too low.
                Vector3 inboard = winch - found;
                inboard.y = 0f;
                Vector3 inset = found + Vector3.ClampMagnitude(inboard, 0.4f);
                standLocal = navigation.TryProjectLocalToNavMeshQuiet(inset, 0.5f, out var better) && Mathf.Abs(better.y - found.y) < 0.4f ? better : found;
                return true;
            }
            return navigation.TryProjectLocalToNavMeshQuiet(winch, 3f, out standLocal);
        }

        /// <summary>A place to come back aboard: on deck by a mooring cleat, and the water alongside it (boat-local).</summary>
        internal struct Landing
        {
            internal string Name;
            internal Vector3 Deck, Water;
        }

        /// <summary>
        /// The nearest place to come aboard from a spot in the water. Never over the bow, since she is being hauled toward
        /// the swimmer: forward of amidships on the swimmer's own side, or with <paramref name="any"/> whichever is nearest.
        /// </summary>
        internal bool TryFindLanding(Vector3 swimmerWorld, bool any, out Landing landing)
        {
            landing = default(Landing);
            var navigation = CrewNavigationCoordinator.Instance;
            if (navigation == null || !MooringLocator.TryScan(out var scan) || scan.SideMap == null)
                return false;
            bool beamIsX = scan.SideMap.Axis == MooringBeamAxis.LocalX;
            Vector3 swimmer = WorldBoat.InverseTransformPoint(swimmerWorld), bow = WorldBoat.InverseTransformPoint(BowPoint);
            var hull = Hull;
            float middle = beamIsX ? (hull.MinZ + hull.MaxZ) / 2f : (hull.MinX + hull.MaxX) / 2f;
            float bowSign = Mathf.Sign((beamIsX ? bow.z : bow.x) - middle);
            float ownSide = Mathf.Sign(beamIsX ? swimmer.x : swimmer.z);
            float best = float.MaxValue;
            foreach (var rope in scan.Ropes)
            {
                if (!rope.Rope)
                    continue;
                Vector3 cleat = rope.AnchorLocal;
                float side = Mathf.Sign(beamIsX ? cleat.x : cleat.z);
                float forward = ((beamIsX ? cleat.z : cleat.x) - middle) * bowSign;
                float cost = Flat(swimmer, cleat);
                if (!any && forward < 0f) cost += 100f;
                if (!any && side != ownSide) cost += 50f;
                if (cost >= best)
                    continue;
                Vector3 inboard = beamIsX ? new Vector3(-side, 0f, 0f) : new Vector3(0f, 0f, -side);
                // A cleat nobody can stand by is passed over.
                if (!navigation.TryProjectLocalToNavMeshQuiet(cleat + inboard * 0.6f, 1.5f, out var deck))
                    continue;
                const float off = HullMargin + 0.2f;
                Vector3 water = cleat;
                if (beamIsX) water.x = side > 0f ? hull.MaxX + off : hull.MinX - off;
                else water.z = side > 0f ? hull.MaxZ + off : hull.MinZ - off;
                best = cost;
                landing = new Landing { Name = rope.Rope.name, Deck = deck, Water = water };
            }
            return best < float.MaxValue;
        }
    }
}
