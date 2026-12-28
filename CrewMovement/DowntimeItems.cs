using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailwindVirtualCrew.Api;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Downtime items aboard the crew's boat (docs/DowntimeApi.md): marked prefabs, mods' providers and the
    /// game's own sights (DowntimeSights), their places
    /// in boat terms, who holds which, and whether a place can be used now. Also the mods' activities and holds.
    /// </summary>
    internal static class DowntimeItems
    {
        private const string Phase = "Downtime";
        // Items are rescanned at most this often while someone chooses, besides on Invalidate and a boat change.
        private const float RescanSeconds = 10f;
        // Items whose places come this close are together (a chair set by a desk).
        private const float NearbyGroupDistance = 1.2f;
        // A place's approach may be this far from the walkable deck.
        private const float ApproachTolerance = 0.3f;
        // Bodies closer than this share room: only one of their places can be held at a time.
        private const float BodyClearance = 0.45f;
        // A lying body runs this far from the head toward the feet.
        private const float LieLength = 1.6f;
        private const float SeatHeadroom = 1.0f;
        private const float PlayerClearance = 0.4f;

        internal sealed class LiveItem
        {
            internal string Key;
            internal string ModId;
            internal DowntimeItemSpec Spec;
            internal Transform Anchor;
            internal string Group;
            internal LivePlace[] Places;
            internal bool Serves(string activity) => Spec.Activities != null && Array.IndexOf(Spec.Activities, activity) >= 0;
        }

        internal sealed class LivePlace
        {
            internal string Key;
            internal LiveItem Item;
            internal DowntimePlace Def;

            internal DowntimePosture Posture => Enum.IsDefined(typeof(DowntimePosture), Def.Posture) ? Def.Posture : DowntimePosture.Stand;
            internal bool Seated => Posture == DowntimePosture.SitRaised || Posture == DowntimePosture.SitEdge
                || Posture == DowntimePosture.SitAstride || Posture == DowntimePosture.SitFloor;
            internal bool NeedsBody => Posture != DowntimePosture.Stand && Posture != DowntimePosture.Lean;

            // An item upside down (allowed with EitherFaceUp) mirrors its places through the anchor's plane.
            internal bool Flipped(Transform boat)
            {
                var a = Item.Anchor;
                return Item.Spec.EitherFaceUp && a && Vector3.Dot(a.TransformDirection(Item.Spec.Up), boat.up) < 0f;
            }

            private Vector3 World(Vector3 local, Transform boat)
            {
                if (Flipped(boat))
                {
                    Vector3 u = Item.Spec.Up.normalized;
                    local -= 2f * Vector3.Dot(local, u) * u;
                }
                return Item.Anchor.TransformPoint(local);
            }

            internal Vector3 ApproachWorld(Transform boat) => World(Def.Approach, boat);
            internal Vector3 BodyWorld(Transform boat) => World(Def.Body, boat);
            internal Vector3 FaceWorld(Transform boat) => World(Def.FaceToward, boat);
            internal Vector3? LookWorld(Transform boat) => Def.LookAt.HasValue ? World(Def.LookAt.Value, boat) : (Vector3?)null;

            /// <summary>Which way the body faces (seated, standing) or lies, flat on the boat's deck plane, in world space.</summary>
            internal Vector3 FacingWorld(Transform boat)
            {
                Vector3 from = Seated || Posture == DowntimePosture.Lie ? BodyWorld(boat) : ApproachWorld(boat);
                Vector3 d = Vector3.ProjectOnPlane(FaceWorld(boat) - from, boat.up);
                return d.sqrMagnitude > 1e-4f ? d.normalized : Vector3.ProjectOnPlane(Item.Anchor.forward, boat.up).normalized;
            }

            // The room the body takes, as a segment in boat-local space.
            internal void Segment(Transform boat, out Vector3 a, out Vector3 b)
            {
                if (Posture == DowntimePosture.Lie)
                {
                    a = boat.InverseTransformPoint(BodyWorld(boat));
                    b = a + boat.InverseTransformDirection(FacingWorld(boat)) * LieLength;
                }
                else
                {
                    a = b = boat.InverseTransformPoint(Seated ? BodyWorld(boat) : ApproachWorld(boat));
                }
            }

            public override string ToString() => Key;
        }

        private sealed class MarkEntry
        {
            internal DowntimeItemSpec Spec;
            internal string AnchorPath;
            internal string ModId;
        }

        private sealed class HoldEntry : IDisposable
        {
            internal string Owner, Reason;
            public void Dispose() => RemoveHold(this);
        }

        private static readonly Dictionary<string, MarkEntry> Marks = new Dictionary<string, MarkEntry>();
        private static readonly List<IDowntimeProvider> Providers = new List<IDowntimeProvider>();
        private static readonly List<DowntimeActivity> ModActivities = new List<DowntimeActivity>();
        private static readonly List<HoldEntry> Holds = new List<HoldEntry>();
        // Place key → the crewman holding it.
        private static readonly Dictionary<string, string> Claims = new Dictionary<string, string>();
        // Items whose Allow threw: off for the session.
        private static readonly HashSet<string> Disabled = new HashSet<string>();

        private static List<LiveItem> _items = new List<LiveItem>();
        private static Transform _boat;
        private static float _scannedAt = float.NegativeInfinity;
        private static bool _dirty = true;

        // ------------------------------------------------------------------ registration

        internal static string CheckSpec(DowntimeItemSpec spec, string modId)
        {
            if (string.IsNullOrEmpty(spec.Key) || spec.Key.IndexOf('.') <= 0)
                return "its Key needs the mod's id and a dot first";
            if (spec.Key.IndexOfAny(new[] { '/', '|', '@' }) >= 0)
                return "its Key can't contain '/', '|' or '@'";
            if (modId != null && !spec.Key.StartsWith(modId + ".", StringComparison.Ordinal))
                return "its Key doesn't start with '" + modId + ".'";
            if (spec.Places == null || spec.Places.Length == 0 || spec.Places.Any(p => p == null))
                return "it has no places (or a null one)";
            if (spec.Up.sqrMagnitude < 1e-6f)
                return "its Up is zero";
            if (spec.Activities == null || spec.Activities.Length == 0)
                return "it serves no activity";
            return null;
        }

        internal static void AddMark(GameObject prefab, DowntimeItemSpec spec)
        {
            var copy = spec.Copy();
            string path = "";
            if (spec.Anchor && spec.Anchor != prefab.transform)
                path = PathFrom(prefab.transform, spec.Anchor);
            copy.Anchor = null;
            Marks[spec.Key] = new MarkEntry { Spec = copy, AnchorPath = path, ModId = spec.Key.Substring(0, spec.Key.IndexOf('.')) };
            Invalidate();
        }

        internal static bool RemoveMark(string key)
        {
            bool removed = key != null && Marks.Remove(key);
            if (removed)
                Invalidate();
            return removed;
        }

        internal static void AddProvider(IDowntimeProvider provider)
        {
            if (!Providers.Contains(provider))
                Providers.Add(provider);
            Invalidate();
        }

        internal static void RemoveProvider(IDowntimeProvider provider)
        {
            if (provider != null && Providers.Remove(provider))
                Invalidate();
        }

        internal static void Invalidate() => _dirty = true;

        internal static bool AddActivity(DowntimeActivity activity)
        {
            string id;
            try { id = activity?.Id; }
            catch { id = null; }
            if (string.IsNullOrEmpty(id) || id.IndexOf('.') <= 0 || id.StartsWith("vc.", StringComparison.Ordinal)
                || ModActivities.Any(a => SafeId(a) == id))
            {
                CrewDebugLog.WarnKeyed("Api", "downtime-activity:" + id, "Downtime activity '" + id + "' refused: it needs a mod's own id and a dot first, and not one already taken.");
                return false;
            }
            ModActivities.Add(activity);
            return true;
        }

        internal static bool RemoveActivity(string id) => ModActivities.RemoveAll(a => SafeId(a) == id) > 0;

        internal static IReadOnlyList<DowntimeActivity> Activities => ModActivities;

        internal static string SafeId(DowntimeActivity a)
        {
            try { return a.Id; }
            catch { return null; }
        }

        internal static IReadOnlyList<string> ActivityIds()
        {
            var ids = new List<string> { DowntimeRules.Relax, DowntimeRules.Join, DowntimeRules.Browse };
            ids.AddRange(ModActivities.Select(SafeId).Where(id => id != null));
            return ids;
        }

        internal static DowntimeActivity FindModActivity(string id) => ModActivities.FirstOrDefault(a => SafeId(a) == id);

        internal static IDisposable AddHold(string owner, string reason)
        {
            var hold = new HoldEntry { Owner = owner ?? "?", Reason = reason };
            Holds.Add(hold);
            CrewDebugLog.Debug(Phase, "Downtime held by '" + hold.Owner + "': " + reason);
            return hold;
        }

        private static void RemoveHold(HoldEntry hold)
        {
            if (Holds.Remove(hold))
                CrewDebugLog.Debug(Phase, "Downtime hold released by '" + hold.Owner + "'");
        }

        internal static int ReleaseHolds(string owner) => Holds.RemoveAll(h => h.Owner == owner);

        internal static bool IsHeld => Holds.Count > 0;

        /// <summary>Turns off an item whose callback threw, for the rest of the session.</summary>
        internal static void Disable(LiveItem item, Exception e)
        {
            if (Disabled.Add(item.Key))
                CrewDebugLog.WarnKeyed("Api", "downtime-allow:" + item.Key, "Downtime item '" + item.Key + "' turned off: its Allow threw " + e.GetType().Name + ": " + e.Message);
        }

        // ------------------------------------------------------------------ claims

        internal static string OccupantOf(string placeKey) =>
            placeKey != null && Claims.TryGetValue(placeKey, out var crew) ? crew : null;

        internal static bool Claim(LivePlace place, string crewId)
        {
            string holder = OccupantOf(place.Key);
            if (holder != null && holder != crewId)
                return false;
            Claims[place.Key] = crewId;
            return true;
        }

        internal static void Release(string placeKey, string crewId)
        {
            if (placeKey != null && Claims.TryGetValue(placeKey, out var holder) && holder == crewId)
                Claims.Remove(placeKey);
        }

        // ------------------------------------------------------------------ the items aboard

        /// <summary>The items aboard <paramref name="boat"/>, rescanned when due.</summary>
        internal static List<LiveItem> Items(Transform boat)
        {
            if (!boat)
                return new List<LiveItem>();
            if (boat != _boat || _dirty || Time.unscaledTime - _scannedAt > RescanSeconds)
                Rescan(boat);
            return _items;
        }

        internal static LivePlace FindPlace(Transform boat, string key)
        {
            if (key == null)
                return null;
            foreach (var item in Items(boat))
                foreach (var p in item.Places)
                    if (p.Key == key)
                        return p;
            return null;
        }

        internal static string GroupOf(string itemKey)
        {
            var boat = CrewNavigationCoordinator.Instance?.DeckBoat;
            return Items(boat).FirstOrDefault(i => i.Key == itemKey)?.Group;
        }

        private static void Rescan(Transform boat)
        {
            _boat = boat;
            _dirty = false;
            _scannedAt = Time.unscaledTime;
            var items = new List<LiveItem>();
            var keys = new HashSet<string>();

            if (Marks.Count > 0)
            {
                foreach (var marker in UnityEngine.Object.FindObjectsOfType<CrewDowntimeMarker>())
                {
                    if (!marker || marker.Key == null || !Marks.TryGetValue(marker.Key, out var mark))
                        continue;
                    if (!LocatorUtils.IsPlacedAboard(marker.transform))
                        continue;
                    var anchor = mark.AnchorPath.Length == 0 ? marker.transform : marker.transform.Find(mark.AnchorPath);
                    if (!anchor)
                        continue;
                    Vector3 at = boat.InverseTransformPoint(anchor.position);
                    string key = mark.Spec.Key + "@" + F(at.x) + "," + F(at.y) + "," + F(at.z);
                    if (keys.Add(key))
                        items.Add(Live(key, mark.ModId, mark.Spec, anchor));
                }
            }

            foreach (var sight in DowntimeSights.Find(boat))
                if (keys.Add(sight.Key))
                    items.Add(Live(sight.Key, "vc", sight.Value, sight.Value.Anchor));

            foreach (var provider in Providers.ToList())
            {
                string modId = null;
                try
                {
                    modId = provider.ModId;
                    foreach (var spec in provider.GetItems(boat) ?? Enumerable.Empty<DowntimeItemSpec>())
                    {
                        if (spec == null)
                            continue;
                        string problem = CheckSpec(spec, modId) ?? (spec.Anchor ? null : "it has no Anchor");
                        if (problem != null)
                        {
                            CrewDebugLog.WarnKeyed("Api", "downtime-item:" + spec.Key, modId + ": downtime item '" + spec.Key + "' skipped: " + problem + ".");
                            continue;
                        }
                        if (keys.Add(spec.Key))
                            items.Add(Live(spec.Key, modId, spec.Copy(), spec.Anchor));
                    }
                }
                catch (Exception e)
                {
                    CrewDebugLog.WarnKeyed("Api", "downtime-provider:" + modId, modId + ": downtime provider threw " + e.GetType().Name + ": " + e.Message);
                }
            }

            GroupItems(items, boat);
            _items = items;
            // Claims on places that are gone (an item moved gets a new key) are dropped; their holders notice on their next check.
            foreach (var key in Claims.Keys.ToList())
                if (!items.Any(i => i.Places.Any(p => p.Key == key)))
                    Claims.Remove(key);
        }

        private static LiveItem Live(string key, string modId, DowntimeItemSpec spec, Transform anchor)
        {
            var item = new LiveItem { Key = key, ModId = modId, Spec = spec, Anchor = anchor };
            item.Places = spec.Places.Select((p, i) => new LivePlace { Key = key + "/" + (p.Name ?? i.ToString(CultureInfo.InvariantCulture)), Item = item, Def = p }).ToArray();
            return item;
        }

        // Union by Group, and by nearness for items that allow it.
        private static void GroupItems(List<LiveItem> items, Transform boat)
        {
            var parent = Enumerable.Range(0, items.Count).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }
            var bodies = items.Select(i => i.Places.Select(p => p.BodyWorld(boat)).ToList()).ToList();
            for (int a = 0; a < items.Count; a++)
                for (int b = a + 1; b < items.Count; b++)
                {
                    if (!string.IsNullOrEmpty(items[a].Spec.Group) && items[a].Spec.Group == items[b].Spec.Group)
                        Union(a, b);
                    else if (items[a].Spec.GroupWithNearby && items[b].Spec.GroupWithNearby
                        && bodies[a].Any(x => bodies[b].Any(y => (x - y).magnitude <= NearbyGroupDistance)))
                        Union(a, b);
                }
            for (int i = 0; i < items.Count; i++)
                items[i].Group = items[Find(i)].Key;
        }

        private static string F(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);

        private static string PathFrom(Transform root, Transform child)
        {
            var names = new List<string>();
            for (var t = child; t && t != root; t = t.parent)
                names.Add(t.name);
            names.Reverse();
            return string.Join("/", names.ToArray());
        }

        // ------------------------------------------------------------------ usable now

        /// <summary>
        /// Whether <paramref name="place"/> can be used now by <paramref name="crewId"/> (null: anyone): the checks in
        /// docs/DowntimeApi.md, Validity, but the wander radius (the actor checks that). Why not, when it can't.
        /// </summary>
        internal static bool Usable(LivePlace place, Transform boat, CrewNavigationCoordinator nav, string crewId, bool animated, out string why)
        {
            why = null;
            var item = place.Item;
            var anchor = item.Anchor;
            if (!anchor || !anchor.gameObject.activeInHierarchy) { why = "gone"; return false; }
            if (Disabled.Contains(item.Key)) { why = "turned off"; return false; }
            if (!LocatorUtils.IsPlacedAboard(anchor)) { why = "not placed aboard"; return false; }
            if (!Api.CrewRestFrame.Allows(anchor)) { why = "not to be used now"; return false; }
            float tilt = Vector3.Angle(anchor.TransformDirection(item.Spec.Up), boat.up);
            if (item.Spec.EitherFaceUp)
                tilt = Mathf.Min(tilt, 180f - tilt);
            if (tilt > item.Spec.MaxTilt) { why = "tipped " + tilt.ToString("0") + "°"; return false; }
            if (place.NeedsBody && !animated) { why = "needs a posed body"; return false; }

            Vector3 approach = boat.InverseTransformPoint(place.ApproachWorld(boat));
            // On the deck: close by across it, and at most a desk's height above it (a place along a desk top's edge
            // is dropped to the floor below).
            if (nav == null || !nav.TryProjectLocalToNavMeshQuiet(approach, 1.2f, out var onDeck)
                || Flat(onDeck - approach) > ApproachTolerance || onDeck.y - approach.y > 0.3f || approach.y - onDeck.y > 1.0f)
            { why = "approach off the deck"; return false; }
            if (CrewDeck.IsReservedLocal(onDeck, 0.3f)) { why = "reserved"; return false; }

            string holder = OccupantOf(place.Key);
            if (holder != null && holder != crewId) { why = "held by " + holder; return false; }
            place.Segment(boat, out var a0, out var a1);
            foreach (var other in _items)
                foreach (var p in other.Places)
                {
                    if (p == place)
                        continue;
                    string by = OccupantOf(p.Key);
                    if (by == null || by == crewId)
                        continue;
                    p.Segment(boat, out var b0, out var b1);
                    if (SegmentDistance(a0, a1, b0, b1) < BodyClearance) { why = "overlaps " + p.Key; return false; }
                }

            var cam = Camera.main;
            if (cam)
            {
                Vector3 player = boat.InverseTransformPoint(cam.transform.position);
                float dy = player.y - onDeck.y;
                if (Flat(player - onDeck) < PlayerClearance && dy > -0.5f && dy < 2.2f) { why = "the player is there"; return false; }
            }

            if (place.Seated && place.Posture != DowntimePosture.SitFloor && !HasHeadroom(place, boat)) { why = "no headroom"; return false; }
            return true;
        }

        private static bool HasHeadroom(LivePlace place, Transform boat)
        {
            Vector3 from = place.BodyWorld(boat) + boat.up * 0.05f;
            Transform own = place.Item.Anchor.root;
            foreach (var hit in Physics.RaycastAll(from, boat.up, SeatHeadroom, ~0, QueryTriggerInteraction.Ignore))
            {
                if (!hit.collider || hit.collider.transform.IsChildOf(place.Item.Anchor) || hit.collider.transform.IsChildOf(own) && own != boat.root && own != Refs.shiftingWorld)
                    continue;
                // The boat's hull capsule and walk colliders fill the hull: only solid things overhead count.
                if (hit.collider.gameObject.layer == LayerMask.NameToLayer("BoatCapsule"))
                    continue;
                return false;
            }
            return true;
        }

        private static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        // Closest distance between segments a0-a1 and b0-b1.
        internal static float SegmentDistance(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
        {
            Vector3 d1 = a1 - a0, d2 = b1 - b0, r = a0 - b0;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float s, t;
            if (a < 1e-6f && e < 1e-6f)
                return r.magnitude;
            if (a < 1e-6f)
            {
                s = 0f;
                t = Mathf.Clamp01(f / e);
            }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e < 1e-6f)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-c / a);
                }
                else
                {
                    float b = Vector3.Dot(d1, d2), denom = a * e - b * b;
                    s = denom > 1e-6f ? Mathf.Clamp01((b * f - c * e) / denom) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            return ((a0 + d1 * s) - (b0 + d2 * t)).magnitude;
        }

        // ------------------------------------------------------------------ reading

        internal static IReadOnlyList<DowntimeItemInfo> Describe()
        {
            var nav = CrewNavigationCoordinator.Instance;
            var boat = nav?.DeckBoat;
            var list = new List<DowntimeItemInfo>();
            foreach (var item in Items(boat))
            {
                var places = item.Places.Select(p => Info(p, boat, nav, null, true, 0f)).ToList();
                list.Add(new DowntimeItemInfo(item.Key, item.Spec.DisplayName, item.ModId, item.Spec.Activities.ToList(), item.Group, places));
            }
            return list;
        }

        internal static DowntimePlaceInfo Info(LivePlace p, Transform boat, CrewNavigationCoordinator nav, string crewId, bool animated, float distance)
        {
            bool usable = Usable(p, boat, nav, crewId, animated, out _);
            bool alive = p.Item.Anchor;
            return new DowntimePlaceInfo(p.Key, p.Item.Key, p.Def.Name, p.Posture, usable, OccupantOf(p.Key),
                alive ? p.ApproachWorld(boat) : Vector3.zero, alive ? p.BodyWorld(boat) : Vector3.zero, p.Item.Spec.Appeal, distance);
        }

        /// <summary>Harness: each place aboard, "key posture usable|why occupant", one per line.</summary>
        internal static string PlacesReport()
        {
            var nav = CrewNavigationCoordinator.Instance;
            var boat = nav?.DeckBoat;
            if (!boat)
                return "";
            Invalidate();
            var lines = new List<string>();
            foreach (var item in Items(boat))
                foreach (var p in item.Places)
                {
                    bool ok = Usable(p, boat, nav, null, true, out var why);
                    lines.Add(p.Key + " " + p.Posture + " group=" + item.Group + " " + (ok ? "usable" : why) + (OccupantOf(p.Key) is string o ? " held=" + o : ""));
                }
            return string.Join("\n", lines.ToArray());
        }
    }
}
