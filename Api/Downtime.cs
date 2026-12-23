using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). How a crewman holds themself at a downtime place (docs/CrewApi.md, Downtime). New postures come in minor
    /// versions; one this version doesn't know is taken as <see cref="Stand"/>.
    /// </summary>
    [BetaApi("downtime")]
    public enum DowntimePosture
    {
        /// <summary>Standing at the place's Approach, facing FaceToward.</summary>
        Stand,
        /// <summary>Leaning on what is in front (stands until a lean pose exists).</summary>
        Lean,
        /// <summary>On a chair or bench: hips on the seat at Body, feet on the floor in front.</summary>
        SitRaised,
        /// <summary>On a rail, a coaming, a high crate: legs hanging.</summary>
        SitEdge,
        /// <summary>A leg down each side: a spar, a barrel on its side, the end of a bench.</summary>
        SitAstride,
        /// <summary>On the floor at Body (a cushion, a carpet): Virtual Crew picks one of its floor poses.</summary>
        SitFloor,
        /// <summary>On the back: head at Body, feet toward FaceToward.</summary>
        Lie,
    }

    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). One body's place on a downtime item: a seat on a bench, a patch of carpet, a spot at a desk. Positions are in
    /// the item's anchor's own axes, so a Z-up model is described as it is built.
    /// </summary>
    [BetaApi("downtime")]
    public sealed class DowntimePlace
    {
        /// <summary>"left", "2": the place's key is the item's key, '/', and this (its index when null).</summary>
        public string Name;
        public DowntimePosture Posture;
        /// <summary>Where the crewman stands before the last step: must be on the walkable deck (within 0.3 m).</summary>
        public Vector3 Approach;
        /// <summary>The surface sat on under the hips (seats), the head (lying), or the feet (standing: as Approach).</summary>
        public Vector3 Body;
        /// <summary>The point faced; for lying, where the feet point.</summary>
        public Vector3 FaceToward;
        /// <summary>Optional: where the head rests its gaze (the desk top, the sea).</summary>
        public Vector3? LookAt;
        /// <summary>How long a crewman stays, drawn between these, in seconds.</summary>
        public float MinSeconds = 60f, MaxSeconds = 180f;

        public override string ToString() => (Name ?? "?") + " " + Posture;

        internal DowntimePlace Copy() => (DowntimePlace)MemberwiseClone();
    }

    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). An object idle crew may use (docs/CrewApi.md, Downtime): a chair, a bench, a carpet, a desk to look over.
    /// Give it by <see cref="CrewDowntime.Mark"/> on a prefab, or from an <see cref="IDowntimeProvider"/>.
    /// </summary>
    [BetaApi("downtime")]
    public sealed class DowntimeItemSpec
    {
        /// <summary>
        /// "&lt;mod id&gt;.chair": unique, no '/', '|' or '@'. A marked item adds "@" and where it stands aboard, so
        /// every chair made from one prefab has its own key.
        /// </summary>
        public string Key;
        /// <summary>"Chair": the crew log and the debug window.</summary>
        public string DisplayName;
        /// <summary>
        /// The object. Places are in its axes and follow it. For a mark, null means the marked object itself; a child
        /// of the prefab is found again in each copy.
        /// </summary>
        public Transform Anchor;
        /// <summary>The activities it serves, by id: <see cref="CrewDowntime.Relax"/>, <see cref="CrewDowntime.Browse"/>, a mod's own.</summary>
        public string[] Activities = { CrewDowntime.Relax };
        /// <summary>0..3: how much crew like it against other places serving the same activity (a cushion over a stool).</summary>
        public float Appeal = 1f;
        /// <summary>The anchor's axis that must point up for the item to be usable: +Z for a Z-up model.</summary>
        public Vector3 Up = Vector3.up;
        /// <summary>Flat things (a carpet, a cushion) also work upside down: places are mirrored through the anchor's plane.</summary>
        public bool EitherFaceUp;
        /// <summary>Degrees from the boat's up past which it offers nothing: a toppled chair, a carpet hung on a wall.</summary>
        public float MaxTilt = 25f;
        /// <summary>Items that belong together (a table and its chairs). Places on one item always do.</summary>
        public string Group;
        /// <summary>Also together with other items whose places are within 1.2 m (a chair set by a desk).</summary>
        public bool GroupWithNearby = true;
        /// <summary>One per body. Several for a bench or a large carpet.</summary>
        public DowntimePlace[] Places;
        /// <summary>Optional: who and when. Asked only while a crewman chooses; a throwing callback turns the item off.</summary>
        public Func<DowntimeContext, bool> Allow;

        public override string ToString() => Key + " (" + (Places?.Length ?? 0) + " places)";

        internal DowntimeItemSpec Copy()
        {
            var c = (DowntimeItemSpec)MemberwiseClone();
            c.Activities = Activities?.ToArray();
            c.Places = Places?.Select(p => p?.Copy()).ToArray();
            return c;
        }
    }

    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). A mod's source of downtime items, for objects it tracks itself or that need logic a fixed spec can't express.
    /// Furniture the player places is simpler marked once on its prefab (<see cref="CrewDowntime.Mark"/>).
    /// </summary>
    [BetaApi("downtime")]
    public interface IDowntimeProvider
    {
        /// <summary>The mod's id: every key it gives starts with it and a dot.</summary>
        string ModId { get; }

        /// <summary>The items aboard <paramref name="boat"/> (the crew's boat).</summary>
        /// <remarks>Asked when the crew's boat changes, after <see cref="CrewDowntime.Invalidate"/>, and otherwise at
        /// most every 10 s while someone is choosing. Not per frame.</remarks>
        IEnumerable<DowntimeItemSpec> GetItems(Transform boat);
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). Carries a prefab's downtime item into every copy made of it (added by <see cref="CrewDowntime.Mark"/>).</summary>
    [BetaApi("downtime")]
    public sealed class CrewDowntimeMarker : MonoBehaviour
    {
        [SerializeField] private string markKey;

        /// <summary>The marked spec's key.</summary>
        public string Key => markKey;

        internal void SetKey(string key) => markKey = key;
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). A place as the crew see it now (<see cref="CrewDowntime.OnBoat"/>, <see cref="DowntimeContext.Places"/>).</summary>
    [BetaApi("downtime")]
    public sealed class DowntimePlaceInfo
    {
        /// <summary>The item's key, '/', the place's name.</summary>
        public string Key { get; }
        public string ItemKey { get; }
        public string Name { get; }
        public DowntimePosture Posture { get; }
        /// <summary>Usable right now: upright, aboard, on the deck, free, not overlapped by someone else's place.</summary>
        public bool Usable { get; }
        /// <summary>The crewman holding it (walking there or at it), or null.</summary>
        public string Occupant { get; }
        public Vector3 ApproachWorld { get; }
        public Vector3 BodyWorld { get; }
        public float Appeal { get; }
        /// <summary>From the crewman choosing, in metres (0 in <see cref="CrewDowntime.OnBoat"/>).</summary>
        public float Distance { get; }

        internal DowntimePlaceInfo(string key, string itemKey, string name, DowntimePosture posture, bool usable, string occupant,
            Vector3 approachWorld, Vector3 bodyWorld, float appeal, float distance)
        {
            Key = key; ItemKey = itemKey; Name = name; Posture = posture; Usable = usable; Occupant = occupant;
            ApproachWorld = approachWorld; BodyWorld = bodyWorld; Appeal = appeal; Distance = distance;
        }

        public override string ToString() => Key + " " + Posture + (Usable ? "" : " unusable") + (Occupant != null ? " held by " + Occupant : "");
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). A downtime item aboard, with its places (<see cref="CrewDowntime.OnBoat"/>).</summary>
    [BetaApi("downtime")]
    public sealed class DowntimeItemInfo
    {
        public string Key { get; }
        public string DisplayName { get; }
        /// <summary>The mod that gave it (a mark's key prefix, or the provider's id).</summary>
        public string ModId { get; }
        public IReadOnlyList<string> Activities { get; }
        /// <summary>The items it is together with share this (its own key when alone).</summary>
        public string Group { get; }
        public IReadOnlyList<DowntimePlaceInfo> Places { get; }

        internal DowntimeItemInfo(string key, string displayName, string modId, IReadOnlyList<string> activities, string group,
            IReadOnlyList<DowntimePlaceInfo> places)
        {
            Key = key; DisplayName = displayName; ModId = modId; Activities = activities; Group = group; Places = places;
        }

        public override string ToString() => Key + " (" + Places.Count + " places)";
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). Another idle crewman, as one choosing sees them (<see cref="DowntimeContext.IdleCrew"/>).</summary>
    [BetaApi("downtime")]
    public sealed class DowntimeCompanion
    {
        public string CrewId { get; }
        /// <summary>What they are doing, or null when nothing has been rolled yet (standing about).</summary>
        public string ActivityId { get; }
        /// <summary>The place they hold, or null on the deck.</summary>
        public string PlaceKey { get; }
        /// <summary>The group of the item they are at, or null.</summary>
        public string Group { get; }
        public Vector3 Position { get; }
        public Vector3 Forward { get; }
        /// <summary>Others may join what they are doing.</summary>
        public bool Joinable { get; }

        internal DowntimeCompanion(string crewId, string activityId, string placeKey, string group, Vector3 position, Vector3 forward, bool joinable)
        {
            CrewId = crewId; ActivityId = activityId; PlaceKey = placeKey; Group = group; Position = position; Forward = forward; Joinable = joinable;
        }
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). What a crewman choosing an activity knows: given to an activity's Weight, CanStart, Plan and PlanJoin. Read-only.</summary>
    [BetaApi("downtime")]
    public sealed class DowntimeContext
    {
        public string CrewId { get; }
        public string RoleId { get; }
        /// <summary>Metres they may wander from their rest location; negative when there's no limit.</summary>
        public float WanderRadius { get; }
        /// <summary>The game's clock, 0..24.</summary>
        public float HourOfDay { get; }
        /// <summary>The activity this context was made for.</summary>
        public string ActivityId { get; }
        /// <summary>The other idle crew aboard (on the same boat, with a rest location).</summary>
        public IReadOnlyList<DowntimeCompanion> IdleCrew { get; }
        /// <summary>Usable places serving <see cref="ActivityId"/> within their wander radius, best first.</summary>
        public IReadOnlyList<DowntimePlaceInfo> Places { get; }

        private readonly Func<double> _random;

        internal DowntimeContext(string crewId, string roleId, float wanderRadius, float hourOfDay, string activityId,
            IReadOnlyList<DowntimeCompanion> idleCrew, IReadOnlyList<DowntimePlaceInfo> places, Func<double> random)
        {
            CrewId = crewId; RoleId = roleId; WanderRadius = wanderRadius; HourOfDay = hourOfDay; ActivityId = activityId;
            IdleCrew = idleCrew; Places = places; _random = random;
        }

        /// <summary>
        /// One of <see cref="Places"/>, drawn by score (appeal over 1 + distance / 5 m): not always the best, so crew
        /// don't all queue for one armchair. Null when there are none.
        /// </summary>
        public DowntimePlaceInfo PickPlace()
        {
            if (Places.Count == 0)
                return null;
            var weights = Places.Select(p => (double)DowntimeScores.Score(p.Appeal, p.Distance)).ToList();
            int i = DowntimeRules.PickWeighted(weights, _random());
            return i < 0 ? null : Places[i];
        }
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). What a crewman will do for an activity: data that Virtual Crew carries out (the walk, the claim, getting up).</summary>
    [BetaApi("downtime")]
    public sealed class DowntimePlan
    {
        internal enum PlanKind { Place, Here, Near }

        internal PlanKind Kind { get; private set; }
        /// <summary>The place to take (<see cref="AtPlace"/>), or null.</summary>
        public string PlaceKey { get; private set; }
        public DowntimePosture Posture { get; private set; }
        /// <summary>Where to go (<see cref="Near"/>), in world space; zero otherwise.</summary>
        public Vector3 Point { get; private set; }
        /// <summary>The point to face once there, if any.</summary>
        public Vector3? FaceToward { get; private set; }
        /// <summary>How long, in seconds; 0 at a place means the place's own range.</summary>
        public float Seconds { get; private set; }

        private DowntimePlan() { }

        /// <summary>Take <paramref name="place"/> (one of the context's places).</summary>
        public static DowntimePlan AtPlace(DowntimePlaceInfo place, float seconds = 0f) =>
            place == null ? null : new DowntimePlan { Kind = PlanKind.Place, PlaceKey = place.Key, Posture = place.Posture, Seconds = Mathf.Max(0f, seconds) };

        /// <summary>Take up <paramref name="posture"/> where they stand (sitting and lying on the deck need room and a posed body).</summary>
        public static DowntimePlan Here(DowntimePosture posture, float seconds = 60f) =>
            new DowntimePlan { Kind = PlanKind.Here, Posture = posture, Seconds = Mathf.Max(1f, seconds) };

        /// <summary>Walk to the deck nearest <paramref name="worldPoint"/> (within their wander radius), face <paramref name="faceTowardWorld"/>, take up the posture.</summary>
        public static DowntimePlan Near(Vector3 worldPoint, DowntimePosture posture, Vector3 faceTowardWorld, float seconds = 60f) =>
            new DowntimePlan { Kind = PlanKind.Near, Point = worldPoint, Posture = posture, FaceToward = faceTowardWorld, Seconds = Mathf.Max(1f, seconds) };

        public override string ToString() => Kind + (PlaceKey != null ? " " + PlaceKey : "") + " " + Posture;
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). Why a crewman stopped an activity (<see cref="DowntimeActivity.OnEnd"/>).</summary>
    [BetaApi("downtime")]
    public enum DowntimeEnd
    {
        /// <summary>Their time was up, or the activity called <see cref="IDowntimeCrew.Finish"/>.</summary>
        Finished,
        /// <summary>Called away: a task, sleep, their watch, or they left the boat.</summary>
        Called,
        /// <summary>Their place stopped being usable (moved, toppled, picked up).</summary>
        PlaceLost,
        /// <summary>Downtime was held off (<see cref="CrewDowntime.Hold"/>).</summary>
        Held,
        /// <summary>They never got there: no way, or the walk timed out.</summary>
        Failed,
    }

    /// <summary>Beta (CrewDowntime.BetaVersion). A crewman at a mod's activity, for its callbacks. Nothing here walks them: walking is the plan's.</summary>
    [BetaApi("downtime")]
    public interface IDowntimeCrew
    {
        string CrewId { get; }
        /// <summary>The figure's root, or null without one.</summary>
        Transform Figure { get; }
        /// <summary>The place they hold, or null.</summary>
        string PlaceKey { get; }
        /// <summary>Turns the head toward a world point until told otherwise (null: their own way).</summary>
        void LookAt(Vector3? worldPoint);
        /// <summary>One nod.</summary>
        void Nod();
        /// <summary>
        /// Says a line from <paramref name="section"/> of the lines files, normally your own ("shanty.verse", in your
        /// VirtualCrewLines folder). <paramref name="tokens"/> fill its {tokens}. False when nothing was said: no such
        /// section, no line that fits, crew speech turned off.
        /// </summary>
        /// <remarks>It is said whatever else is being said, so space it out yourself, above all from OnFrame. Starting
        /// the activity has its own lines (bark.downtime.&lt;id&gt;) without this.</remarks>
        bool Say(string section, IDictionary<string, string> tokens = null);
        /// <summary>Ends the activity now: they get up and choose again.</summary>
        void Finish();
    }

    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). A pastime of its own (docs/CrewApi.md, Downtime): sing a shanty, play at dice. Long-idle crew roll between the
    /// registered activities by weight: Relax 75, Join 25, Browse 15 and the mods'. Register with
    /// <see cref="CrewDowntime.RegisterActivity"/>.
    /// </summary>
    [BetaApi("downtime")]
    public abstract class DowntimeActivity
    {
        /// <summary>"shanty.sing": the mod id and a dot first. "vc." is Virtual Crew's.</summary>
        public abstract string Id { get; }
        /// <summary>"singing a shanty": the crew log.</summary>
        public abstract string Label { get; }

        /// <summary>Against Relax 75 and Join 25; may depend on the moment. Asked once a choice per crewman.</summary>
        public virtual double Weight(DowntimeContext ctx) => 10;

        /// <summary>Whether to offer it to this crewman now. Asked once a choice per crewman.</summary>
        public virtual bool CanStart(DowntimeContext ctx) => true;

        /// <summary>Others may join a crewman doing this (through Join).</summary>
        public virtual bool Joinable => true;

        /// <summary>How the crewman does it. Default: a place serving it, drawn by score; null (not now) when there's none.</summary>
        public virtual DowntimePlan Plan(DowntimeContext ctx) => DowntimePlan.AtPlace(ctx.PickPlace());

        /// <summary>
        /// How another crewman joins <paramref name="who"/>. Default: a free place on the same item or group, else
        /// standing a step in front of them, facing them. Null when they can't.
        /// </summary>
        public virtual DowntimePlan PlanJoin(DowntimeContext ctx, DowntimeCompanion who)
        {
            if (who.Group != null)
            {
                var together = ctx.Places.Where(p => CrewDowntime.GroupOf(p.ItemKey) == who.Group).ToList();
                if (together.Count > 0)
                    return DowntimePlan.AtPlace(together[0]);
            }
            Vector3 front = who.Forward;
            front.y = 0f;
            if (front.sqrMagnitude < 1e-4f)
                return null;
            return DowntimePlan.Near(who.Position + front.normalized, DowntimePosture.Stand, who.Position, 60f);
        }

        /// <summary>When the crewman is in place and starts.</summary>
        protected internal virtual void OnBegin(IDowntimeCrew crew) { }
        /// <summary>Each frame while they are at it. Keep it cheap.</summary>
        protected internal virtual void OnFrame(IDowntimeCrew crew, float deltaTime) { }
        /// <summary>When they stop, for whatever reason.</summary>
        protected internal virtual void OnEnd(IDowntimeCrew crew, DowntimeEnd why) { }

        public override string ToString() => Id;
    }

    /// <summary>
    /// Beta (see <see cref="BetaVersion"/>). What idle crew do between tasks, for other mods (docs/CrewApi.md, Downtime): places to use (chairs, carpets,
    /// desks), pastimes of their own, holding downtime off, and what crew are doing.
    /// </summary>
    [BetaApi("downtime")]
    public static class CrewDowntime
    {
        /// <summary>
        /// Downtime is a beta area of the API: it may change in any minor version. This goes up with every change to
        /// it. Compare it with the value you built against before using anything here, and call it from a class of
        /// your own inside try/catch (docs: API guide, section 20).
        /// </summary>
        public static readonly int BetaVersion = 2;

        /// <summary>Rest somewhere: a place serving it, else the deck (only when no place is usable).</summary>
        public const string Relax = DowntimeRules.Relax;
        /// <summary>Join another idle crewman at what they're doing.</summary>
        public const string Join = DowntimeRules.Join;
        /// <summary>Look things over: a desk, a cabinet, a shelf. Only places; no deck fallback.</summary>
        public const string Browse = DowntimeRules.Browse;

        /// <summary>
        /// Makes every copy of <paramref name="prefab"/> a downtime item: the furniture the player buys, places and moves.
        /// Once, when the mod sets up its prefab (a copy made before still counts, if it has the marker). False, with a
        /// warning, when the spec is refused.
        /// </summary>
        /// <remarks>Cost: cheap. Copies the spec; later changes to it aren't seen (mark again to replace it).</remarks>
        public static bool Mark(GameObject prefab, DowntimeItemSpec spec)
        {
            if (!prefab || spec == null)
                return false;
            string problem = DowntimeItems.CheckSpec(spec, null);
            if (problem == null && spec.Anchor && spec.Anchor != prefab.transform && !spec.Anchor.IsChildOf(prefab.transform))
                problem = "its Anchor isn't the prefab or one of its children";
            if (problem != null)
            {
                CrewDebugLog.WarnKeyed("Api", "downtime-mark:" + spec.Key, "Downtime item '" + spec.Key + "' refused: " + problem + ".");
                return false;
            }
            DowntimeItems.AddMark(prefab, spec);
            var marker = prefab.GetComponent<CrewDowntimeMarker>() ?? prefab.AddComponent<CrewDowntimeMarker>();
            marker.SetKey(spec.Key);
            return true;
        }

        /// <summary>Stops marking: copies already made keep the marker, but it no longer offers anything.</summary>
        public static bool Unmark(string key) => DowntimeItems.RemoveMark(key);

        public static void Register(IDowntimeProvider provider)
        {
            if (provider == null)
                return;
            if (string.IsNullOrEmpty(provider.ModId))
                throw new ArgumentException("A downtime provider needs its mod's id.");
            DowntimeItems.AddProvider(provider);
        }

        public static void Unregister(IDowntimeProvider provider) => DowntimeItems.RemoveProvider(provider);

        /// <summary>Asks for the items again (marks and providers) the next time a crewman chooses.</summary>
        /// <remarks>Cost: cheap now; the rescan happens later.</remarks>
        public static void Invalidate() => DowntimeItems.Invalidate();

        /// <summary>Adds a pastime. False when the id is taken, is Virtual Crew's ("vc."), or lacks a mod prefix.</summary>
        public static bool RegisterActivity(DowntimeActivity activity) => DowntimeItems.AddActivity(activity);

        public static bool UnregisterActivity(string id) => DowntimeItems.RemoveActivity(id);

        /// <summary>
        /// No downtime aboard while any hold is on: crew stand at their rest locations, and anyone seated gets up.
        /// For a mod that changes the mood on deck (battle stations, a storm). Not saved. Dispose to release.
        /// </summary>
        public static IDisposable Hold(string owner, string reason) => DowntimeItems.AddHold(owner, reason);

        /// <summary>Releases every hold <paramref name="owner"/> has. How many.</summary>
        public static int ReleaseAll(string owner) => DowntimeItems.ReleaseHolds(owner);

        /// <summary>True while any hold is on.</summary>
        public static bool IsHeld => DowntimeItems.IsHeld;

        /// <summary>The downtime items aboard the crew's boat, with their places and who holds them.</summary>
        /// <remarks>Cost: moderate (a rescan if one is due, then a check of each place). Not per frame.</remarks>
        public static IReadOnlyList<DowntimeItemInfo> OnBoat() => DowntimeItems.Describe();

        /// <summary>The registered activity ids, Virtual Crew's first.</summary>
        public static IReadOnlyList<string> Activities() => DowntimeItems.ActivityIds();

        /// <summary>The crewman holding <paramref name="placeKey"/>, or null.</summary>
        public static string Occupant(string placeKey) => DowntimeItems.OccupantOf(placeKey);

        /// <summary>What <paramref name="crewId"/> is doing in downtime, or null when they aren't (working, resting at their post).</summary>
        public static string ActivityOf(string crewId) => CrewNavigationCoordinator.DowntimeActivityOf(crewId);

        /// <summary>The group of the item <paramref name="itemKey"/> (its own key when alone), or null when it isn't aboard.</summary>
        public static string GroupOf(string itemKey) => DowntimeItems.GroupOf(itemKey);
    }

    /// <summary>
    /// Beta (CrewDowntime.BetaVersion). Places for common shapes, worked out from a collider's box in the anchor's axes. Give the item's own up and
    /// front axes, so a Z-up model or an off-centre pivot comes out right.
    /// </summary>
    [BetaApi("downtime")]
    public static class DowntimePlaces
    {
        /// <summary>
        /// One seat on top of <paramref name="seat"/> (a chair, a stool, a chest): hips on the top face, a little back
        /// from the middle, approached from <paramref name="front"/>. SitRaised, or SitEdge when the top is over 0.6 m.
        /// </summary>
        public static DowntimePlace Seat(Collider seat, Vector3 up, Vector3 front, float approachDistance = 0.55f, Transform anchor = null)
        {
            var b = DowntimeBox.Of(seat, anchor, up, front);
            if (b == null)
                return null;
            float height = b.UpMax - b.UpMin;
            float depth = b.FrontMax - b.FrontMin;
            return new DowntimePlace
            {
                Name = "seat",
                Posture = height > 0.6f ? DowntimePosture.SitEdge : DowntimePosture.SitRaised,
                Body = b.Point(b.UpMax, b.FrontMid - depth * 0.1f, b.RightMid),
                Approach = b.Point(b.UpMin, b.FrontMax + approachDistance, b.RightMid),
                FaceToward = b.Point(b.UpMin, b.FrontMax + 2f, b.RightMid),
            };
        }

        /// <summary>
        /// Places along the front edge of <paramref name="box"/> (a desk, a bench), <paramref name="spacing"/> apart,
        /// facing in across it (standing) or out from it (seated). Two at a 2.2 m desk 1 m apart.
        /// </summary>
        public static DowntimePlace[] AlongEdge(Collider box, Vector3 up, Vector3 front, float spacing, DowntimePosture posture,
            float approachDistance = 0.4f, Transform anchor = null)
        {
            var b = DowntimeBox.Of(box, anchor, up, front);
            if (b == null || spacing <= 0f)
                return new DowntimePlace[0];
            float width = b.RightMax - b.RightMin;
            int n = Mathf.Max(1, Mathf.FloorToInt(width / spacing + 1e-3f));
            bool seated = posture != DowntimePosture.Stand && posture != DowntimePosture.Lean;
            var places = new DowntimePlace[n];
            for (int i = 0; i < n; i++)
            {
                float r = b.RightMid + (i - (n - 1) * 0.5f) * spacing;
                places[i] = seated
                    ? new DowntimePlace
                    {
                        Name = i.ToString(), Posture = posture,
                        Body = b.Point(b.UpMax, b.FrontMid, r),
                        Approach = b.Point(b.UpMin, b.FrontMax + approachDistance, r),
                        FaceToward = b.Point(b.UpMin, b.FrontMax + 2f, r),
                    }
                    : new DowntimePlace
                    {
                        Name = i.ToString(), Posture = posture,
                        Body = b.Point(b.UpMin, b.FrontMax + approachDistance, r),
                        Approach = b.Point(b.UpMin, b.FrontMax + approachDistance, r),
                        FaceToward = b.Point(b.UpMin, b.FrontMid, r),
                        LookAt = b.Point(b.UpMax, b.FrontMid, r),
                    };
            }
            return places;
        }

        /// <summary>
        /// Floor places on the top face of <paramref name="flat"/> (a carpet, a cushion), about <paramref name="spacing"/>
        /// apart, inset from the edges. The sitting postures given take turns; a Lie among them adds one place lying
        /// along the middle when the face is 1.8 m long. Places that overlap (a lie and the seats under it) are never
        /// held at once.
        /// </summary>
        public static DowntimePlace[] Over(Collider flat, Vector3 up, float spacing, params DowntimePosture[] postures)
        {
            return Over(flat, up, spacing, null, postures);
        }

        /// <summary>As <see cref="Over(Collider, Vector3, float, DowntimePosture[])"/>, with places in <paramref name="anchor"/>'s axes.</summary>
        public static DowntimePlace[] Over(Collider flat, Vector3 up, float spacing, Transform anchor, params DowntimePosture[] postures)
        {
            if (postures == null || postures.Length == 0)
                postures = new[] { DowntimePosture.SitFloor };
            // The longer of the two flat axes runs "along"; the other is "across".
            var probe = DowntimeBox.Of(flat, anchor, up, PerpendicularTo(up));
            if (probe == null || spacing <= 0f)
                return new DowntimePlace[0];
            var b = probe.FrontMax - probe.FrontMin >= probe.RightMax - probe.RightMin
                ? probe : DowntimeBox.Of(flat, anchor, up, Vector3.Cross(up.normalized, PerpendicularTo(up)));
            float length = b.FrontMax - b.FrontMin, width = b.RightMax - b.RightMin;
            int along = Mathf.Max(1, Mathf.FloorToInt(length / spacing + 1e-3f));
            int across = Mathf.Max(1, Mathf.FloorToInt(width / spacing + 1e-3f));
            var sits = postures.Where(p => p != DowntimePosture.Lie).ToArray();
            var list = new List<DowntimePlace>();
            int k = 0;
            if (sits.Length > 0)
                for (int i = 0; i < along; i++)
                    for (int j = 0; j < across; j++)
                    {
                        float f = b.FrontMid + (i - (along - 1) * 0.5f) * (length / along);
                        float r = b.RightMid + (j - (across - 1) * 0.5f) * (width / across);
                        // Face the middle of the item, or along it when alone on it.
                        Vector3 body = b.Point(b.UpMax, f, r);
                        Vector3 face = along * across == 1 ? b.Point(b.UpMax, b.FrontMax + 1f, r) : b.Point(b.UpMax, b.FrontMid, b.RightMid);
                        if ((face - body).sqrMagnitude < 0.01f)
                            face = b.Point(b.UpMax, b.FrontMax + 1f, r);
                        list.Add(new DowntimePlace { Name = k.ToString(), Posture = sits[k % sits.Length], Body = body, Approach = body, FaceToward = face });
                        k++;
                    }
            if (postures.Contains(DowntimePosture.Lie) && length >= 1.8f - 1e-3f)
            {
                list.Add(new DowntimePlace
                {
                    Name = "lie",
                    Posture = DowntimePosture.Lie,
                    Body = b.Point(b.UpMax, b.FrontMid - 0.85f, b.RightMid),
                    Approach = b.Point(b.UpMax, b.FrontMid, b.RightMid),
                    FaceToward = b.Point(b.UpMax, b.FrontMid + 1.5f, b.RightMid),
                });
            }
            return list.ToArray();
        }

        /// <summary>A place to stand before the front face of <paramref name="box"/> (a cabinet, a shelf), looking at its middle.</summary>
        public static DowntimePlace InFront(Collider box, Vector3 up, Vector3 front, float approachDistance = 0.5f, Transform anchor = null)
        {
            var b = DowntimeBox.Of(box, anchor, up, front);
            if (b == null)
                return null;
            Vector3 stand = b.Point(b.UpMin, b.FrontMax + approachDistance, b.RightMid);
            return new DowntimePlace
            {
                Name = "front",
                Posture = DowntimePosture.Stand,
                Body = stand,
                Approach = stand,
                FaceToward = b.Point(b.UpMin, b.FrontMax, b.RightMid),
                LookAt = b.Point((b.UpMin + b.UpMax) * 0.5f, b.FrontMax, b.RightMid),
            };
        }

        private static Vector3 PerpendicularTo(Vector3 up)
        {
            Vector3 u = up.normalized;
            Vector3 p = Vector3.Cross(u, Mathf.Abs(u.y) < 0.9f ? Vector3.up : Vector3.right);
            return p.normalized;
        }
    }

    // A collider's box in an anchor's axes, measured along the item's up, front and right.
    internal sealed class DowntimeBox
    {
        internal Vector3 Up, Front, Right;
        internal float UpMin, UpMax, FrontMin, FrontMax, RightMin, RightMax;
        internal float FrontMid => (FrontMin + FrontMax) * 0.5f;
        internal float RightMid => (RightMin + RightMax) * 0.5f;

        internal Vector3 Point(float up, float front, float right) => Up * up + Front * front + Right * right;

        internal static DowntimeBox Of(Collider c, Transform anchor, Vector3 up, Vector3 front)
        {
            if (!c || up.sqrMagnitude < 1e-6f || front.sqrMagnitude < 1e-6f)
                return null;
            anchor = anchor ? anchor : c.transform;
            Vector3 u = up.normalized;
            Vector3 f = Vector3.ProjectOnPlane(front, u);
            if (f.sqrMagnitude < 1e-6f)
                return null;
            f.Normalize();
            Vector3 r = Vector3.Cross(u, f);
            if (!LocalBounds(c, out Bounds local))
                return null;
            // Collider-local box corners into the anchor's space.
            Matrix4x4 toAnchor = anchor.worldToLocalMatrix * c.transform.localToWorldMatrix;
            var box = new DowntimeBox
            {
                Up = u, Front = f, Right = r,
                UpMin = float.MaxValue, UpMax = float.MinValue,
                FrontMin = float.MaxValue, FrontMax = float.MinValue,
                RightMin = float.MaxValue, RightMax = float.MinValue,
            };
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = local.center + Vector3.Scale(local.extents,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                Vector3 p = toAnchor.MultiplyPoint3x4(corner);
                float pu = Vector3.Dot(p, u), pf = Vector3.Dot(p, f), pr = Vector3.Dot(p, r);
                box.UpMin = Mathf.Min(box.UpMin, pu); box.UpMax = Mathf.Max(box.UpMax, pu);
                box.FrontMin = Mathf.Min(box.FrontMin, pf); box.FrontMax = Mathf.Max(box.FrontMax, pf);
                box.RightMin = Mathf.Min(box.RightMin, pr); box.RightMax = Mathf.Max(box.RightMax, pr);
            }
            return box;
        }

        // The collider's own box, as authored: works on a prefab that was never in the scene (bounds would be empty).
        private static bool LocalBounds(Collider c, out Bounds bounds)
        {
            switch (c)
            {
                case BoxCollider box:
                    bounds = new Bounds(box.center, box.size);
                    return true;
                case SphereCollider sphere:
                    bounds = new Bounds(sphere.center, Vector3.one * sphere.radius * 2f);
                    return true;
                case CapsuleCollider capsule:
                    var size = Vector3.one * capsule.radius * 2f;
                    size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                    bounds = new Bounds(capsule.center, size);
                    return true;
                case MeshCollider mesh when mesh.sharedMesh:
                    bounds = mesh.sharedMesh.bounds;
                    return true;
                default:
                    bounds = default;
                    return false;
            }
        }
    }

    internal static class DowntimeScores
    {
        // Appeal over distance: a place 5 m off counts half one at hand.
        internal static float Score(float appeal, float distance) => Mathf.Max(0f, appeal) / (1f + Mathf.Max(0f, distance) / 5f);
    }
}
