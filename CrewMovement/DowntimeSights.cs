using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The game's own things worth looking at (paintings, model ships, chronocompasses, the big spyglass) as Browse
    /// places (docs/DowntimeApi.md, Built-in sights). The player may put them anywhere, so where to stand is worked
    /// out from where each one is: deck round it at a comfortable distance, room for a body, and nothing between the
    /// eye and the thing. One with no such spot (shut in a chest, up a mast) offers nothing.
    /// </summary>
    internal static class DowntimeSights
    {
        private const int MaxSpots = 2;
        // Two lookers stand this far apart.
        private const float SpotSpacing = 0.75f;
        // Worked out again once it has moved or turned this much, and now and then in case what is round it changed.
        private const float MovedDistance = 0.25f;
        private const float MovedDegrees = 15f;
        private const float RefreshSeconds = 60f;
        // New surveys in one scan; the rest wait for the next.
        private const int MaxSurveys = 6;

        private static readonly float[] Gaps = { DowntimeSightRules.MinGap, 0.55f, 0.8f, 1.05f, 1.3f, 1.6f };
        // Round a hung painting's front, square on first.
        private static readonly float[] FrontAngles = { 0f, 20f, -20f, 38f, -38f };
        private static readonly RaycastHit[] Hits = new RaycastHit[32];
        private static readonly Collider[] Overlaps = new Collider[32];

        private sealed class Survey
        {
            internal Vector3 At;
            internal Quaternion Rotation;
            internal float Time;
            internal string Key;
            internal DowntimeItemSpec Spec;   // null: nowhere to look at it from
        }

        private struct Spot
        {
            internal Vector3 Deck;
            internal float Penalty;
        }

        private static readonly Dictionary<ShipItem, Survey> Surveys = new Dictionary<ShipItem, Survey>();
        private static Transform _surveyedBoat;

        /// <summary>Every sight aboard with somewhere to look at it from: its key, spec (no Anchor) and transform.</summary>
        internal static IEnumerable<KeyValuePair<string, DowntimeItemSpec>> Find(Transform boat)
        {
            var result = new List<KeyValuePair<string, DowntimeItemSpec>>();
            var nav = CrewNavigationCoordinator.Instance;
            var walk = nav?.DeckWalkCol;
            if (!boat || !walk)
                return result;
            if (_surveyedBoat != boat)
            {
                Surveys.Clear();
                _surveyedBoat = boat;
            }
            foreach (var gone in Surveys.Keys.Where(i => !i).ToList())
                Surveys.Remove(gone);

            int made = 0;
            foreach (var item in Object.FindObjectsOfType<ShipItem>())
            {
                var kind = KindOf(item);
                if (kind == DowntimeSightKind.None || !OnShow(item))
                    continue;
                Vector3 at = boat.InverseTransformPoint(item.transform.position);
                Quaternion rotation = Quaternion.Inverse(boat.rotation) * item.transform.rotation;
                Surveys.TryGetValue(item, out var survey);
                if (survey == null || IsStale(survey, at, rotation))
                {
                    if (made++ < MaxSurveys)
                    {
                        survey = Make(item, kind, boat, walk, nav, at, rotation);
                        Surveys[item] = survey;
                    }
                    else if (survey == null)
                        continue;
                }
                if (survey.Spec == null)
                    continue;
                survey.Spec.Anchor = item.transform;
                result.Add(new KeyValuePair<string, DowntimeItemSpec>(survey.Key, survey.Spec));
            }
            return result;
        }

        /// <summary>The crewman's remark on what they have stopped to look at (bark.browse).</summary>
        internal static void Remark(Crewman crew, DowntimeItems.LiveItem looked)
        {
            var item = looked.Anchor ? looked.Anchor.GetComponentInParent<ShipItem>() : null;
            if (item)
                ChatterSystem.BrowseBegan(crew, string.IsNullOrEmpty(item.name) ? looked.Spec.DisplayName : item.name,
                    BrowseBarks.ClassOf(KindOf(item), item.category.ToString()), item.value);
            else
                ChatterSystem.BrowseBegan(crew, looked.Spec.DisplayName, null, 0);
        }

        private static DowntimeSightKind KindOf(ShipItem item)
        {
            if (!item || CrewTemporaryItems.IsTemporary(item))
                return DowntimeSightKind.None;
            var saveable = item.GetComponent<SaveablePrefab>();
            return saveable ? DowntimeSightRules.KindOf(saveable.prefabIndex) : DowntimeSightKind.None;
        }

        // Set down aboard, bought, and not packed in a crate.
        private static bool OnShow(ShipItem item) =>
            item.sold && LocatorUtils.IsPlacedAboard(item.transform) && item.GetComponent<SaveablePrefab>().currentCrateId <= 0;

        private static bool IsStale(Survey s, Vector3 at, Quaternion rotation)
        {
            if (Vector3.Distance(s.At, at) > MovedDistance || Quaternion.Angle(s.Rotation, rotation) > MovedDegrees)
                return true;
            // Someone looking at it isn't shuffled about while they do.
            return Time.unscaledTime - s.Time > RefreshSeconds
                && (s.Spec == null || !s.Spec.Places.Any(p => DowntimeItems.OccupantOf(s.Key + "/" + p.Name) != null));
        }

        private static Survey Make(ShipItem item, DowntimeSightKind kind, Transform boat, Transform walk, CrewNavigationCoordinator nav, Vector3 at, Quaternion rotation)
        {
            var survey = new Survey
            {
                At = at, Rotation = rotation, Time = Time.unscaledTime,
                Key = "vc.sight." + kind.ToString().ToLowerInvariant() + "@" + F(at.x) + "," + F(at.y) + "," + F(at.z),
            };
            if (!TryBox(item, out var box))
                return survey;
            Vector3 centre = boat.InverseTransformPoint(item.transform.TransformPoint(box.center));
            Vector3 x = rotation * Vector3.right, y = rotation * Vector3.up, z = rotation * Vector3.forward;
            Vector3 half = Vector3.Scale(box.extents, item.transform.lossyScale);

            // A painting on a wall shows its back (+Z) to the wall; lying flat it is looked at from all round. A model
            // is best seen broadside (its hull runs along X), and only while it stands up.
            Vector3 front = -z;
            bool hung = kind == DowntimeSightKind.Painting && Mathf.Abs(front.y) < 0.7f;
            if (kind == DowntimeSightKind.Painting && front.y <= -0.7f || kind == DowntimeSightKind.ModelShip && y.y < 0.7f)
                return survey;
            Vector3 view = new Vector3(front.x, 0f, front.z);
            view = view.sqrMagnitude > 0.01f ? view.normalized : Vector3.forward;
            float largest = 2f * Mathf.Max(half.x, Mathf.Max(half.y, half.z));

            var spots = new List<Spot>();
            int directions = hung ? FrontAngles.Length : 12;
            for (int i = 0; i < directions; i++)
            {
                Vector3 d = Quaternion.AngleAxis(hung ? FrontAngles[i] : i * 30f, Vector3.up) * view;
                // How far the thing itself reaches this way.
                float reach = Mathf.Abs(Vector3.Dot(d, x)) * half.x + Mathf.Abs(Vector3.Dot(d, y)) * half.y + Mathf.Abs(Vector3.Dot(d, z)) * half.z;
                float off = kind == DowntimeSightKind.Instrument || kind == DowntimeSightKind.Painting && !hung ? 0f
                    : hung ? 1f - Mathf.Abs(Vector3.Dot(d, view)) : Mathf.Abs(Vector3.Dot(d, x));
                foreach (float gap in Gaps)
                {
                    if (!TryDeckBelow(nav, centre + d * (reach + gap), out var deck))
                        continue;
                    float distance = new Vector2(deck.x - centre.x, deck.z - centre.z).magnitude;
                    float height = centre.y - deck.y;
                    if (distance < reach + DowntimeSightRules.MinGap - 0.1f || !DowntimeSightRules.CanLookAt(kind, height, distance))
                        continue;
                    spots.Add(new Spot { Deck = deck, Penalty = DowntimeSightRules.Penalty(distance, DowntimeSightRules.IdealDistance(kind, height, largest, reach), off) });
                }
            }

            // Best first; the physics only for those that could be taken.
            Transform own = item.itemRigidbodyC ? item.itemRigidbodyC.transform : null;
            var taken = new List<Vector3>();
            foreach (var spot in spots.OrderBy(s => s.Penalty))
            {
                if (taken.Any(t => Vector3.Distance(t, spot.Deck) < SpotSpacing))
                    continue;
                if (!HasRoom(walk, spot.Deck, own) || !HasView(walk, spot.Deck + Vector3.up * DowntimeSightRules.EyeHeight, centre, own))
                    continue;
                taken.Add(spot.Deck);
                if (taken.Count >= MaxSpots)
                    break;
            }
            CrewDebugLog.Debug("Downtime", "Sight " + survey.Key + " spots=" + taken.Count + " of " + spots.Count);
            if (taken.Count == 0)
                return survey;

            Vector3 look = box.center;
            survey.Spec = new DowntimeItemSpec
            {
                Key = "vc.sight." + kind.ToString().ToLowerInvariant(),
                DisplayName = DowntimeSightRules.DisplayName(kind),
                Activities = new[] { CrewDowntime.Browse },
                Appeal = DowntimeSightRules.Appeal(kind),
                // However it was put down is upright: only tipping over from there counts.
                Up = item.transform.InverseTransformDirection(boat.up),
                Places = taken.Select((t, i) =>
                {
                    Vector3 stand = item.transform.InverseTransformPoint(boat.TransformPoint(t));
                    return new DowntimePlace
                    {
                        Name = i.ToString(CultureInfo.InvariantCulture), Posture = DowntimePosture.Stand,
                        Approach = stand, Body = stand, FaceToward = look, LookAt = look,
                        MinSeconds = 20f, MaxSeconds = 45f,
                    };
                }).ToArray(),
            };
            return survey;
        }

        private static bool TryBox(ShipItem item, out Bounds box)
        {
            var filter = item.GetComponent<MeshFilter>();
            var collider = item.GetComponent<BoxCollider>();
            if (collider)
                box = new Bounds(collider.center, collider.size);
            else if (filter && filter.sharedMesh)
                box = filter.sharedMesh.bounds;
            else
            {
                box = default;
                return false;
            }
            return true;
        }

        // The nearest walkable deck under a boat-local point, from a little above it down.
        private static bool TryDeckBelow(CrewNavigationCoordinator nav, Vector3 point, out Vector3 deck)
        {
            for (float drop = 0f; drop <= 2.75f; drop += 0.25f)
            {
                if (nav.TryProjectLocalToNavMeshQuiet(point + Vector3.down * drop, 0.25f, out deck)
                    && new Vector2(deck.x - point.x, deck.z - point.z).sqrMagnitude < 0.15f * 0.15f)
                    return true;
            }
            deck = point;
            return false;
        }

        // The boat's solid parts and everything set down aboard are in the walk collider's space.
        private static bool HasRoom(Transform walk, Vector3 deck, Transform own)
        {
            int n = Physics.OverlapCapsuleNonAlloc(walk.TransformPoint(deck + Vector3.up * 0.5f), walk.TransformPoint(deck + Vector3.up * 1.5f),
                0.18f, Overlaps, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (Blocks(Overlaps[i], own))
                    return false;
            return true;
        }

        private static bool HasView(Transform walk, Vector3 eye, Vector3 target, Transform own)
        {
            Vector3 from = walk.TransformPoint(eye), to = walk.TransformPoint(target);
            // Stops short: what it hangs on or stands on is right behind it.
            float length = Vector3.Distance(from, to) - 0.1f;
            if (length <= 0f)
                return true;
            int n = Physics.RaycastNonAlloc(from, (to - from).normalized, Hits, length, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (Blocks(Hits[i].collider, own))
                    return false;
            return true;
        }

        // The thing itself and the player (who will have moved on) don't count.
        private static bool Blocks(Collider c, Transform own) =>
            c && !(c is CharacterController) && !(own && c.transform.IsChildOf(own));

        private static string F(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);
    }
}
