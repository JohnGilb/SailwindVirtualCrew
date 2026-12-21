using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>Parts of a figure a <see cref="CrewPoseDefinition"/> takes over from the body's own animation.</summary>
    [Flags]
    public enum CrewBodyParts
    {
        None = 0,
        /// <summary>Both legs: the walk and the crouch. Leave them out and he can still walk while posed.</summary>
        Legs = 1 << 0,
        /// <summary>The spine: breathing, the crouch fold and the look tilt.</summary>
        Spine = 1 << 1,
        LeftArm = 1 << 2,
        RightArm = 1 << 3,
        /// <summary>The figure's own offset from its feet (the crouch drop, the step toward a control).</summary>
        Body = 1 << 4,
        Arms = LeftArm | RightArm,
        All = Legs | Spine | Arms | Body,
    }

    /// <summary>
    /// A pose a mod registers by id (<see cref="CrewFigures.RegisterPose"/>) and names in a stage
    /// (<see cref="WorkStage.PoseId"/>, <see cref="SlotWork.PoseId"/>). Posing needs Sailwind Player Model: without it
    /// the figure shows <see cref="Fallback"/>.
    /// </summary>
    public sealed class CrewPoseDefinition
    {
        /// <summary>"dw.swivel_aim". Ids starting "vc." are Virtual Crew's own.</summary>
        public string Id;
        /// <summary>Shown when the pose can't be (no Player Model, a dockhand); also what the hands do when the pose takes neither arm.</summary>
        public CrewPose Fallback = CrewPose.Work;
        /// <summary>The parts <see cref="Write"/> poses. The body stops animating them while the pose is on and puts them back after.</summary>
        public CrewBodyParts Parts;
        /// <summary>Hands on something fixed to the ship (a breech): the body stops bracing against the heel.</summary>
        public bool FixedToShip;
        /// <summary>How far down he crouches, 0 to 1. Leave <see cref="Parts"/> without Legs for it to show.</summary>
        public float Crouch;
        /// <summary>
        /// Poses the bones, every frame the figure is posed, after the body has animated the parts not taken. Null: the
        /// pose is only <see cref="Crouch"/>, <see cref="FixedToShip"/> and the fallback's hands.
        /// </summary>
        /// <remarks>Cost: called every frame the figure is posed (each frame in sight, a few times a second out of
        /// sight), per crewman in the pose. Set bones and call <see cref="CrewPoseFrame.PutHand"/>; nothing slower. A
        /// writer that throws is stopped for the rest of the stage.</remarks>
        public Action<CrewPoseFrame> Write;

        public CrewPoseDefinition() { }

        public CrewPoseDefinition(string id, CrewBodyParts parts, Action<CrewPoseFrame> write, CrewPose fallback = CrewPose.Work)
        {
            Id = id;
            Parts = parts;
            Write = write;
            Fallback = fallback;
        }

        public override string ToString() => Id;
    }

    /// <summary>What a pose's writer sees, each frame: the figure, and help to place its hands.</summary>
    public sealed class CrewPoseFrame
    {
        private ICrewPoseRig _rig;

        /// <summary>Whose figure.</summary>
        public string CrewId { get; }
        /// <summary>The stage's hands target: its HandsOn, or the station's anchor. May be null.</summary>
        public Transform HandsOn { get; }
        /// <summary>The figure's root: at his feet, facing his way, y up the deck.</summary>
        public Transform Root { get; private set; }
        /// <summary>Seconds of play since the pose began.</summary>
        public float Seconds { get; private set; }
        /// <summary>Seconds since the figure was last posed.</summary>
        public float DeltaTime { get; private set; }
        /// <summary>During an aiming stage, the world point he aims at (null while it's lost, and in other stages).</summary>
        public Vector3? AimAt { get; internal set; }

        internal CrewPoseFrame(string crewId, Transform handsOn)
        {
            CrewId = crewId;
            HandsOn = handsOn;
        }

        internal void Prepare(ICrewPoseRig rig, Transform root, float seconds, float deltaTime)
        {
            _rig = rig;
            Root = root;
            Seconds = seconds;
            DeltaTime = deltaTime;
        }

        /// <summary>A bone by the rig's own name ("Head", "Spine_03", "Hand_R", "Elbow_L"), or null.</summary>
        public Transform Bone(string name) => _rig?.Bone(name);

        /// <summary>
        /// Puts a wrist at <paramref name="wristWorld"/> with the elbow bent toward <paramref name="elbowTowardWorld"/>,
        /// easing in over a moment when the pose starts. Out of reach, the arm points there at full stretch. Claim the arm
        /// in <see cref="CrewPoseDefinition.Parts"/>, or the body's own animation fights it. False when this figure has
        /// no such arm.
        /// </summary>
        public bool PutHand(bool right, Vector3 wristWorld, Vector3 elbowTowardWorld) =>
            _rig != null && _rig.PutHand(right, wristWorld, elbowTowardWorld, DeltaTime);
    }

    /// <summary>Something a mod hung on a crewman's figure (<see cref="CrewFigures.Attach"/>). Dispose it to take it off.</summary>
    public sealed class CrewAttachment : IDisposable
    {
        internal readonly string Owner;
        internal readonly GameObject Prefab;
        internal readonly Vector3 LocalPosition;
        internal readonly Quaternion LocalRotation;
        internal GameObject Instance;
        internal GameObject Socket;
        internal bool Disposed;

        public string CrewId { get; }
        public string Bone { get; }
        /// <summary>The copy on the figure now; null while he has no figure (ashore) or no such bone.</summary>
        public GameObject Current => Instance ? Instance : null;

        internal CrewAttachment(string owner, string crewId, string bone, GameObject prefab, Vector3 localPosition, Quaternion localRotation)
        {
            Owner = owner;
            CrewId = crewId;
            Bone = bone;
            Prefab = prefab;
            LocalPosition = localPosition;
            LocalRotation = localRotation;
        }

        public void Dispose() => CrewFigures.Detach(this);
    }

    /// <summary>Where a ray or a blast found a crewman (<see cref="CrewFigures.Raycast"/>, <see cref="CrewFigures.Within"/>).</summary>
    public struct CrewHit
    {
        public string CrewId;
        /// <summary>The nearest point of his figure: on the ray for Raycast, to the centre for Within.</summary>
        public Vector3 Point;
        /// <summary>Along the ray from its origin, or from the centre.</summary>
        public float Distance;
        /// <summary>"head", "body" or "legs". The arms aren't tested.</summary>
        public string Part;

        public override string ToString() => CrewId + " " + Part + " at " + Distance.ToString("F2") + " m";
    }

    /// <summary>
    /// Crew figures, for other mods (docs/CrewApi.md, Figures): look one up, hang things on it, pose it. Figures exist
    /// only for crew aboard the crew's boat; dockhands' figures aren't offered (their skeleton differs). Virtual Crew
    /// owns where a figure is and how long it exists; a mod keeps its own record of who wears what and dresses him again
    /// on <see cref="CrewFigureChanged"/>.
    /// </summary>
    public static class CrewFigures
    {
        /// <summary>Crouching low over the work: a swivel, a hatch. Used for <see cref="CrewPose.Crouch"/>.</summary>
        public const string CrouchPoseId = "vc.crouch";
        /// <summary>A two-handed push along his facing, in and out: sponge and rammer. Used for <see cref="CrewPose.Ram"/>.</summary>
        public const string RamPoseId = "vc.ram";
        /// <summary>A long gun at the shoulder, both hands on it, along the aim (<see cref="WorkStage.Aim"/>).</summary>
        public const string MusketPoseId = "vc.aim_musket";
        /// <summary>A pistol at arm's length in the right hand, along the aim; the left arm is free.</summary>
        public const string PistolPoseId = "vc.aim_pistol";

        private static readonly Dictionary<string, CrewPoseDefinition> Poses = new Dictionary<string, CrewPoseDefinition>(StringComparer.Ordinal);
        private static readonly List<CrewAttachment> Attachments = new List<CrewAttachment>();

        static CrewFigures()
        {
            Poses[CrouchPoseId] = new CrewPoseDefinition { Id = CrouchPoseId, Fallback = CrewPose.Work, Crouch = 0.8f };
            Poses[RamPoseId] = new CrewPoseDefinition(RamPoseId, CrewBodyParts.Arms, WriteRam) { FixedToShip = true };
            Poses[MusketPoseId] = new CrewPoseDefinition(MusketPoseId, CrewBodyParts.Arms, WriteMusket, CrewPose.Stand);
            Poses[PistolPoseId] = new CrewPoseDefinition(PistolPoseId, CrewBodyParts.RightArm, WritePistol, CrewPose.Stand);
        }

        // ------------------------------------------------------------------ look-up

        /// <summary>The root of the crewman's figure (at his feet, y up the deck); null when he has none aboard.</summary>
        public static Transform Root(string crewId)
        {
            var figure = CrewNavigationCoordinator.Instance?.FigureOf(crewId);
            return figure != null && figure.VisualRoot ? figure.VisualRoot.transform : null;
        }

        /// <summary>
        /// A bone of the crewman's figure by the rig's own name ("Head", "Hand_R", "Spine_03"); null when he has no
        /// figure, a still one (no Player Model), or no such bone. Anything parented to it goes when the figure is
        /// remade: use <see cref="Attach"/> to have it put back.
        /// </summary>
        public static Transform Bone(string crewId, string bone)
        {
            var body = CrewNavigationCoordinator.Instance?.FigureOf(crewId)?.Body;
            return body?.GetBone(bone);
        }

        /// <summary>True when the crewman has a posed figure aboard (Sailwind Player Model), so bones, poses and attachments work.</summary>
        public static bool IsPosable(string crewId) =>
            CrewNavigationCoordinator.Instance?.FigureOf(crewId)?.Body?.GetBone("Head") != null;

        // ------------------------------------------------------------------ poses

        /// <summary>Registers (or replaces) a pose, to be named by stages. Ids starting "vc." are refused.</summary>
        public static void RegisterPose(CrewPoseDefinition pose)
        {
            if (pose == null)
                throw new ArgumentNullException(nameof(pose));
            if (string.IsNullOrEmpty(pose.Id))
                throw new ArgumentException("A pose needs an Id.", nameof(pose));
            if (pose.Id.StartsWith("vc.", StringComparison.Ordinal))
                throw new ArgumentException("Pose ids starting 'vc.' are Virtual Crew's own: '" + pose.Id + "'.", nameof(pose));
            if (float.IsNaN(pose.Crouch) || pose.Crouch < 0f || pose.Crouch > 1f)
                throw new ArgumentOutOfRangeException(nameof(pose), "Crouch is 0 to 1.");
            Poses[pose.Id] = pose;
        }

        /// <summary>Removes a pose. Stages naming it show their own Pose from then on.</summary>
        public static bool UnregisterPose(string id) =>
            id != null && !id.StartsWith("vc.", StringComparison.Ordinal) && Poses.Remove(id);

        /// <summary>True when a pose with this id is registered (Virtual Crew's own included).</summary>
        public static bool HasPose(string id) => id != null && Poses.ContainsKey(id);

        /// <summary>The pose a stage shows: its PoseId when registered, else the built-in pose behind Crouch or Ram, else none.</summary>
        internal static CrewPoseDefinition PoseFor(string poseId, CrewPose pose)
        {
            if (poseId != null && Poses.TryGetValue(poseId, out var named))
                return named;
            if (pose == CrewPose.Crouch)
                return Poses[CrouchPoseId];
            if (pose == CrewPose.Ram)
                return Poses[RamPoseId];
            return null;
        }

        private const float RamStrokeSeconds = 1.6f;

        // Both hands on the rammer's staff at chest height, pushed along his facing and drawn back, over and over.
        private static void WriteRam(CrewPoseFrame frame)
        {
            Transform r = frame.Root;
            if (!r)
                return;
            float stroke = 0.5f - 0.5f * Mathf.Cos(frame.Seconds * 2f * Mathf.PI / RamStrokeSeconds);
            Vector3 chest = r.position + r.up * 1.15f + r.forward * (0.28f + 0.24f * stroke);
            Vector3 down = -r.up * 0.45f;
            frame.PutHand(true, chest + r.right * 0.08f, chest + r.right * 0.45f + down);
            frame.PutHand(false, chest - r.right * 0.06f + r.forward * 0.14f, chest - r.right * 0.45f + down);
        }

        // The right shoulder, and the way from it to the aim point (straight ahead while the target is lost).
        private static bool AimLine(CrewPoseFrame frame, out Vector3 shoulder, out Vector3 along)
        {
            Transform r = frame.Root;
            shoulder = along = Vector3.zero;
            if (!r)
                return false;
            Transform bone = frame.Bone("Shoulder_R");
            shoulder = bone ? bone.position : r.position + r.up * 1.45f + r.right * 0.18f;
            Vector3 to = frame.AimAt.HasValue ? frame.AimAt.Value - shoulder : r.forward;
            along = to.sqrMagnitude > 1e-4f ? to.normalized : r.forward;
            return true;
        }

        // The stock at the shoulder: the right hand a little ahead of it on the grip, the left out along the barrel.
        private static void WriteMusket(CrewPoseFrame frame)
        {
            if (!AimLine(frame, out var shoulder, out var along))
                return;
            Transform r = frame.Root;
            Vector3 grip = shoulder + along * 0.22f - r.up * 0.06f;
            Vector3 fore = shoulder + along * 0.58f - r.right * 0.06f - r.up * 0.05f;
            frame.PutHand(true, grip, grip + r.right * 0.35f - r.up * 0.35f);
            frame.PutHand(false, fore, fore - r.right * 0.3f - r.up * 0.45f);
        }

        // Arm's length along the aim, from the shoulder.
        private static void WritePistol(CrewPoseFrame frame)
        {
            if (!AimLine(frame, out var shoulder, out var along))
                return;
            Transform r = frame.Root;
            Vector3 hand = shoulder + along * 0.62f;
            frame.PutHand(true, hand, shoulder + along * 0.3f - r.up * 0.3f + r.right * 0.15f);
        }

        // ------------------------------------------------------------------ attachments

        /// <summary>
        /// Hangs a copy of <paramref name="prefab"/> on a bone of the crewman's figure (a hat on "Head", a cutlass on
        /// "Hips"), at a pose relative to the bone. Virtual Crew puts it back whenever the figure is built again (back
        /// from shore, remade, re-dressed) until the attachment is disposed or a game is loaded. The offset is in metres
        /// along the bone's axes, and the copy keeps the prefab's own size (the bones' import scale is cancelled), shown
        /// even if the prefab is kept inactive. The copy's colliders are
        /// turned off and its rigidbodies made kinematic: crew figures are children of the boat. Works only with
        /// Player Model; otherwise the attachment waits, with no copy.
        /// </summary>
        public static CrewAttachment Attach(string owner, string crewId, string bone, GameObject prefab, Vector3 localPosition, Quaternion localRotation)
        {
            if (string.IsNullOrEmpty(owner))
                throw new ArgumentException("An attachment needs an owner (your mod's id).", nameof(owner));
            if (string.IsNullOrEmpty(crewId))
                throw new ArgumentException("Which crewman?", nameof(crewId));
            if (string.IsNullOrEmpty(bone))
                throw new ArgumentException("Which bone?", nameof(bone));
            if (!prefab)
                throw new ArgumentNullException(nameof(prefab));
            var a = new CrewAttachment(owner, crewId, bone, prefab, localPosition, localRotation);
            Attachments.Add(a);
            Apply(a);
            return a;
        }

        /// <summary>Takes off everything <paramref name="owner"/> attached. Returns how many.</summary>
        public static int DetachAll(string owner)
        {
            int n = 0;
            for (int i = Attachments.Count - 1; i >= 0; i--)
                if (Attachments[i].Owner == owner)
                {
                    Detach(Attachments[i]);
                    n++;
                }
            return n;
        }

        internal static void Detach(CrewAttachment a)
        {
            if (a == null || a.Disposed)
                return;
            a.Disposed = true;
            Attachments.Remove(a);
            Drop(a);
        }

        internal static void ClearAttachments()
        {
            foreach (var a in Attachments.ToArray())
                Detach(a);
        }

        // Puts the copy on the bone the figure has now, unless it is already there.
        private static float Inverse(float v) => Mathf.Abs(v) > 1e-6f ? 1f / v : 1f;

        private static void Drop(CrewAttachment a)
        {
            if (a.Socket)
                UnityEngine.Object.Destroy(a.Socket);
            else if (a.Instance)
                UnityEngine.Object.Destroy(a.Instance);
            a.Instance = null;
            a.Socket = null;
        }

        private static void Apply(CrewAttachment a)
        {
            Transform bone = Bone(a.CrewId, a.Bone);
            if (a.Instance && a.Socket && bone && a.Socket.transform.parent == bone)
                return;
            Drop(a);
            if (!bone)
                return;
            try
            {
                // Player Model's bones are scaled 0.01 (the rig's import scale): a socket on the bone cancels that,
                // so the offset is in metres and the copy keeps the prefab's own size.
                var socket = new GameObject("vc attach socket");
                socket.transform.SetParent(bone, false);
                Vector3 s = bone.lossyScale;
                socket.transform.localScale = new Vector3(Inverse(s.x), Inverse(s.y), Inverse(s.z));
                a.Socket = socket;
                var copy = UnityEngine.Object.Instantiate(a.Prefab, socket.transform, false);
                copy.name = a.Prefab.name + " (" + a.Owner + ")";
                copy.transform.localPosition = a.LocalPosition;
                copy.transform.localRotation = a.LocalRotation;
                foreach (var c in copy.GetComponentsInChildren<Collider>(true))
                    c.enabled = false;
                foreach (var rb in copy.GetComponentsInChildren<Rigidbody>(true))
                    rb.isKinematic = true;
                copy.SetActive(true);
                a.Instance = copy;
            }
            catch (Exception e)
            {
                CrewDebugLog.WarnKeyed("Api", "attach:" + a.Owner + ":" + a.Prefab.name, "Attaching '" + a.Prefab.name + "' for " + a.Owner + " failed: " + e.Message);
            }
        }

        // ------------------------------------------------------------------ hits

        /// <summary>
        /// The first crewman along a ray (a shot), within <paramref name="maxDistance"/>, or null. Each figure is
        /// tested as its posed skeleton (head and spine, hips, legs; not the arms), thickened by
        /// <paramref name="radius"/>; a figure without Player Model as a standing column. Nothing else stops the ray:
        /// test the ship and the sea yourself (a Physics.Raycast) and compare distances. Crew have no colliders.
        /// </summary>
        /// <remarks>Cost: moderate. Every figure aboard, a few segment tests each. Once per shot, not per frame.</remarks>
        public static CrewHit? Raycast(Vector3 origin, Vector3 direction, float maxDistance, float radius = 0.22f)
        {
            if (direction.sqrMagnitude < 1e-8f || maxDistance <= 0f)
                return null;
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null)
                return null;
            Vector3 forward = direction.normalized;
            CrewHit? best = null;
            var skeleton = new Vector3[CrewLookTargeting.SkeletonPoints];
            foreach (var pair in nav.Figures())
            {
                if (!SkeletonOf(pair.Value, skeleton))
                    continue;
                for (int i = 0; i + 1 < CrewLookTargeting.Segments.Length; i += 2)
                {
                    if (!CrewLookTargeting.TryHitSegment(origin, forward, skeleton[CrewLookTargeting.Segments[i]], skeleton[CrewLookTargeting.Segments[i + 1]], radius, out float along, out Vector3 point))
                        continue;
                    if (along < 0f || along > maxDistance || (best.HasValue && along >= best.Value.Distance))
                        continue;
                    best = new CrewHit { CrewId = pair.Key.Id, Point = origin + forward * along, Distance = along, Part = PartOf(i, point, skeleton) };
                }
            }
            return best;
        }

        /// <summary>
        /// Every crewman with some part of his figure within <paramref name="radius"/> of <paramref name="centre"/> (a
        /// shell bursting, splinters), nearest first. Tested as in <see cref="Raycast"/>; walls don't shelter anyone.
        /// </summary>
        /// <remarks>Cost: moderate. Every figure aboard. Once per blast.</remarks>
        public static IReadOnlyList<CrewHit> Within(Vector3 centre, float radius)
        {
            var hits = new List<CrewHit>();
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null || radius <= 0f)
                return hits;
            var skeleton = new Vector3[CrewLookTargeting.SkeletonPoints];
            foreach (var pair in nav.Figures())
            {
                if (!SkeletonOf(pair.Value, skeleton))
                    continue;
                CrewHit? nearest = null;
                for (int i = 0; i + 1 < CrewLookTargeting.Segments.Length; i += 2)
                {
                    Vector3 a = skeleton[CrewLookTargeting.Segments[i]], b = skeleton[CrewLookTargeting.Segments[i + 1]];
                    Vector3 ab = b - a;
                    float t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(centre - a, ab) / ab.sqrMagnitude) : 0f;
                    Vector3 point = a + ab * t;
                    float d = Vector3.Distance(point, centre);
                    if (d <= radius && (!nearest.HasValue || d < nearest.Value.Distance))
                        nearest = new CrewHit { CrewId = pair.Key.Id, Point = point, Distance = d, Part = PartOf(i, point, skeleton) };
                }
                if (nearest.HasValue)
                    hits.Add(nearest.Value);
            }
            hits.Sort((x, y) => x.Distance.CompareTo(y.Distance));
            return hits;
        }

        private static bool SkeletonOf(CrewAgent figure, Vector3[] into)
        {
            if (figure == null || !figure.VisualRoot)
                return false;
            if (figure.Body != null && figure.Body.TryGetSkeleton(into))
                return true;
            Transform root = figure.VisualRoot.transform;
            CrewLookTargeting.StandingSkeleton(root.position, root.up, into);
            return true;
        }

        // The first segment runs from the eye down the spine to the hips: its top is the head.
        private static string PartOf(int segment, Vector3 point, Vector3[] skeleton)
        {
            if (segment != 0)
                return "legs";
            return Vector3.Distance(point, skeleton[CrewLookTargeting.Eye]) < 0.3f ? "head" : "body";
        }

        // ------------------------------------------------------------------ knock-downs

        /// <summary>
        /// Knocks the crewman down for <paramref name="seconds"/> of play: whatever he was doing ends as Abandoned
        /// (a team's task for the whole team: submit it again), he falls flat where he stands, and then gets up and
        /// goes back to work. Nothing preempts it, and it isn't saved. <see cref="CrewKnockDownChanged"/> says when he
        /// goes down and when he is up. False when he isn't aboard with a figure, or is down already. Health, wounds
        /// and death are the mod's own: this only shows the blow.
        /// </summary>
        public static bool KnockDown(string crewId, double seconds, string reason = null)
        {
            var mgr = VirtualCrewManager.Instance;
            var nav = CrewNavigationCoordinator.Instance;
            var man = mgr?.Crew?.FirstOrDefault(c => c.Id == crewId);
            if (man == null || nav?.FigureOf(crewId) == null || IsDown(crewId) || mgr.Tasks == null)
                return false;
            if (double.IsNaN(seconds) || seconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(seconds), "A knock-down lasts some time.");
            foreach (var task in mgr.Tasks.TasksOf(man).ToList())
                mgr.Tasks.End(task, CrewTaskResult.Abandoned("knocked down" + (reason != null ? ": " + reason : "")));
            var down = mgr.Tasks.Submit(new KnockedDownTask(man, seconds, reason), CommandSource.System("knock-down"));
            mgr.Tasks.AssignNow(down, man);   // or on the next pass, once what he was doing has let him go
            return true;
        }

        /// <summary>True while the crewman is down (knocked down and not yet up).</summary>
        public static bool IsDown(string crewId)
        {
            var board = VirtualCrewManager.Instance?.Tasks;
            return board != null && board.OfType<KnockedDownTask>().Any(t => t.CrewId == crewId);
        }

        // ------------------------------------------------------------------ changes

        /// <summary>The crewman's figure changed: put attachments back (or let them go with it), then tell the mods.</summary>
        internal static void Changed(string crewId, FigureChange how)
        {
            if (string.IsNullOrEmpty(crewId))
                return;
            foreach (var a in Attachments.ToArray())
            {
                if (a.CrewId != crewId)
                    continue;
                if (how == FigureChange.Removed)
                {
                    Drop(a);
                }
                else
                    Apply(a);
            }
            CrewRuntime.Publish(new FigureChanged { CrewId = crewId, How = how.ToString().ToLowerInvariant() });
        }
    }
}

namespace SailwindVirtualCrew
{
    /// <summary>The rig behind a <see cref="Api.CrewPoseFrame"/>: kept apart so Player Model's types stay out of the API.</summary>
    internal interface ICrewPoseRig
    {
        Transform Bone(string name);
        bool PutHand(bool right, Vector3 wristWorld, Vector3 elbowTowardWorld, float deltaTime);
    }

    /// <summary>One crewman in one pose for one stage, as handed to his figure each frame.</summary>
    internal sealed class CustomPoseRequest
    {
        internal readonly Api.CrewPoseDefinition Definition;
        internal readonly Api.CrewPoseFrame Frame;
        internal float StartedAt;
        internal bool Failed;
        // Posed every frame even out of sight (an aim).
        internal bool EveryFrame;

        internal CustomPoseRequest(Api.CrewPoseDefinition definition, Api.CrewPoseFrame frame)
        {
            Definition = definition;
            Frame = frame;
        }
    }
}

namespace SailwindVirtualCrew
{
    using SailwindVirtualCrew.Core;

    /// <summary>A crewman flat on the deck for a while (Api.CrewFigures.KnockDown). Nothing preempts it.</summary>
    internal sealed class KnockedDownTask : CrewTask
    {
        private readonly Crewman _man;
        private readonly double _seconds;
        private readonly string _reason;
        private double _elapsed;
        private bool _down;

        internal KnockedDownTask(Crewman man, double seconds, string reason)
        {
            _man = man;
            _seconds = seconds;
            _reason = reason;
        }

        internal string CrewId => _man.Id;
        public override string Label => "Knocked down";
        // Above everything, so the board gives him to it the moment he is free.
        public override int Priority => 1000;
        public override bool CanBeDoneBy(ICrewMember member) => ReferenceEquals(member, _man);
        public override bool Preemptible => false;
        public override bool PreemptsAtAnyPriority => true;
        public override bool PausesStaminaDrain => true;
        public override string StatusText => _down ? "down" : null;
        public override double? Progress => Math.Min(1.0, _elapsed / _seconds);

        protected override void OnBegin()
        {
            var nav = CrewNavigationCoordinator.Instance;
            if (nav == null || !nav.TryKnockDown(this, _man))
            {
                Finish(CrewTaskResult.Abandoned("no figure to knock down"));
                return;
            }
            _down = true;
            StartWorking();
            CrewRuntime.Publish(new KnockDownChanged { CrewId = _man.Id, Down = true, Reason = _reason });
        }

        protected override void OnTick(double dtSeconds)
        {
            _elapsed += dtSeconds;
            if (_elapsed >= _seconds)
                Complete();
        }

        protected override void OnFinished()
        {
            CrewNavigationCoordinator.Instance?.Cancel(this);
            if (_down)
                CrewRuntime.Publish(new KnockDownChanged { CrewId = _man.Id, Down = false, Reason = _reason });
            _down = false;
        }
    }
}
