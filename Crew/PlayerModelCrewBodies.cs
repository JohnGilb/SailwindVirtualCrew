using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using SailwindPlayerModel;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>What a crew body is doing with its hands this frame.</summary>
    internal enum CrewBodyAction
    {
        None,
        Helm,
        Crank,
        Push,
        Rope,
    }

    /// <summary>Ways to sit on the deck itself (the Player Model mod's floor seat poses).</summary>
    internal enum CrewSeatPose
    {
        LegsOut,
        CrossLegged,
        KneeUp,
        KneesHugged,
        // On a chair or stool: feet on the floor in front. Kept after the floor poses: callers pick one of those at
        // random from the first four.
        FeetDown,
        // On a rail or a high crate: legs hanging over the drop.
        Dangle,
        // A leg down each side: a spar, a barrel on its side.
        Straddle,
    }

    /// <summary>
    /// An animated crew body. Callers set the per-frame inputs and then call Tick once the root has been placed.
    /// Everything but SpeedMps is per-frame: one frame without the call and the body eases out of it.
    /// </summary>
    internal interface ICrewBodyAnimator
    {
        float SpeedMps { set; }
        void SetAction(CrewBodyAction action, Transform target);
        // Tilts the head and upper body up or down toward a point, within what a neck and back can do.
        void SetLookTarget(Vector3 worldPoint);
        // Nods once: the head dips forward and comes back up over a moment.
        void Nod();
        // Turns the head toward a point this frame, within a neck's reach, besides SetLookTarget's tilt (which the
        // caller sends too).
        void SetHeadLook(Vector3 worldPoint);
        // A bone by name (the rig's own names: "Hand_R", "Head"), or null when this body has none to share.
        Transform GetBone(string name);
        // A mod's pose this frame (Api.CrewFigures). False when this body can't take it: the caller poses the fallback.
        bool SetCustomPose(CustomPoseRequest pose);
        // Where the body's eyes are as posed right now. The drawn body can sit well off the root: hands on the
        // helm or a winch slide it toward the control, and seats and bunks move it too.
        bool TryGetEye(out Vector3 eye);
        // The body's joints as posed right now, in CrewLookTargeting's skeleton layout (eye, hips, knees, feet),
        // into an array of at least CrewLookTargeting.SkeletonPoints. False when the body can't say.
        bool TryGetSkeleton(Vector3[] into);
        // Holds an item in the hands, gripped to suit it. True when the body places the item itself this frame;
        // otherwise the item stays wherever the caller put it.
        bool SetHeldItem(Transform item, bool big, float sip = 0f);
        // Lets go of whatever the body held: it must not pose last frame's item again (the body keeps a held item
        // posed for one frame after the last SetHeldItem, which would move one just put where the game sets it once).
        void ClearHeldItem();
        // Lies on the back: head at headWorld, feet toward alongWorld, chest toward upWorld.
        void SetLying(Vector3 headWorld, Vector3 alongWorld, Vector3 upWorld);
        // Lying in a hammock: with SetLying the same frame, the body is centred along the cloth and bent to its sag.
        void SetLyingCurve(HammockProfile profile);
        // Sits on the deck: hip joints at hipsWorld, facing forwardWorld, over a floor at floorWorldY.
        void SetSeat(Vector3 hipsWorld, Vector3 forwardWorld, CrewSeatPose pose, float floorWorldY);
        // Swims, the root upright below the surface, moving at velocityWorld (zero: treading water). False when this
        // body can't; the caller then poses it some other way.
        bool SetSwimming(Vector3 velocityWorld);
        // Re-dresses the body in place in another look (a PlayerAppearance string).
        void RefreshAppearance(string appearance);
        // Seen by any camera last frame, its shadow included.
        bool Visible { get; }
        void Tick(float deltaTime);
        void Destroy();
    }

    /// <summary>
    /// An open edit of one crewman's look: a list of rows (gender, each part, each color) that step through their
    /// options, with a rotating preview. See CrewAppearanceWindow.
    /// </summary>
    internal interface ICrewAppearanceEditor
    {
        int RowCount { get; }
        bool IsRowShown(int row);
        string RowLabel(int row);
        string RowValue(int row);
        void Step(int row, int direction);
        void Randomize();
        // The preview render, or null when there is none.
        Texture PreviewTexture { get; }
        float PreviewHeightPerWidth { get; }
        void TurnPreview(float degrees);
        // The edited look, as a PlayerAppearance string.
        string Result { get; }
        // Ends the edit. Without keeping, the crewman's body goes back to the look it had.
        void Close(bool keep);
    }

    /// <summary>
    /// Optional integration with the Sailwind Player Model mod, which builds humanoid bodies and animates them
    /// procedurally (walk gait, hands on the helm and winches). Every reference to a SailwindPlayerModel type
    /// lives in this file behind non-inlined methods, so nothing touches that assembly unless the plugin is
    /// actually loaded. Each entry point checks IsEnabled and only then calls a separate *Core method: compiling
    /// a method that names one of the classes below can load it, and their fields are Player Model types.
    /// </summary>
    internal static class PlayerModelCrewBodies
    {
        private const string Phase = "PlayerModel";
        internal const string PluginGuid = "com.diamondminer99.playermodel";

        private static bool? _available;

        internal static bool IsEnabled
        {
            get
            {
                if (Plugin.UsePlayerModelBodies != null && !Plugin.UsePlayerModelBodies.Value)
                    return false;

                if (!_available.HasValue)
                    _available = CheckAvailable();
                return _available.Value;
            }
        }

        // Checked once, on first use in game, long after every plugin's Awake has run.
        private static bool CheckAvailable()
        {
            if (!Chainloader.PluginInfos.ContainsKey(PluginGuid))
            {
                CrewDebugLog.Info(Phase, "Sailwind Player Model not installed; crew use cloned NPC bodies.");
                return false;
            }

            // Installed is not the same as running: next to an older Sailwind Co-op it stands down in Awake,
            // binding none of its settings, and its bodies would then throw on their first frame.
            bool loaded;
            try
            {
                loaded = IsLoadedCore();
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Sailwind Player Model could not be checked (" + e.Message + "); crew use cloned NPC bodies.");
                return false;
            }

            if (!loaded)
                CrewDebugLog.Warn(Phase, "Sailwind Player Model is installed but not running (it stands down beside an older Sailwind Co-op); crew use cloned NPC bodies.");
            return loaded;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsLoadedCore()
        {
            return BodyTuning.CrouchDropMeters != null
                && InteractionTuning.Enabled != null
                && HeldToolPose.Mode != null
                && ItemPoseTuning.CarryRight != null;
        }

        /// <summary>
        /// Build a Player Model body under <paramref name="root"/>, whose origin is at the crewman's feet, wearing
        /// <paramref name="appearance"/> (a PlayerAppearance string, see <see cref="DefaultAppearance"/>). Returns
        /// null when the mod is absent, its NPC template has not loaded yet, or the build failed.
        /// </summary>
        internal static ICrewBodyAnimator TryCreate(Transform root, string name, string appearance)
        {
            if (!root || !IsEnabled)
                return null;

            return TryCreateCore(root, name, appearance);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ICrewBodyAnimator TryCreateCore(Transform root, string name, string appearance)
        {
            try
            {
                return PlayerModelCrewBody.TryBuild(root, name, appearance);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Player Model body build failed for '" + name + "': " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// The look a crewman gets before anyone chooses one: varied parts and colors picked from
        /// <paramref name="seed"/> (the crewman's id, so it is the same look every time), male or female.
        /// Null when the mod is absent.
        /// </summary>
        internal static string DefaultAppearance(string seed, bool female)
        {
            if (!IsEnabled)
                return null;

            return DefaultAppearanceCore(seed, female);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string DefaultAppearanceCore(string seed, bool female)
        {
            try
            {
                return PlayerModelAppearanceEditor.DefaultAppearance(StableSeed(seed), female);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Could not make a default appearance: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// Whether a saved look is female (its gender slot is 2). False when the mod is absent or the look can't be
        /// read, in which case callers fall back to the name.
        /// </summary>
        internal static bool TryGetFemale(string appearance, out bool female)
        {
            female = false;
            if (!IsEnabled || string.IsNullOrEmpty(appearance))
                return false;
            return TryGetFemaleCore(appearance, out female);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TryGetFemaleCore(string appearance, out bool female)
        {
            try
            {
                female = PlayerModelAppearanceEditor.IsFemale(appearance);
                return true;
            }
            catch (Exception)
            {
                female = false;
                return false;
            }
        }

        /// <summary>
        /// Start editing a look. <paramref name="liveBody"/>, if the crewman has one, is restyled as the edit
        /// goes. Null when the mod is absent or its NPC template has not loaded yet.
        /// </summary>
        internal static ICrewAppearanceEditor TryBeginEdit(string appearance, ICrewBodyAnimator liveBody)
        {
            if (!IsEnabled || string.IsNullOrEmpty(appearance))
                return null;

            return TryBeginEditCore(appearance, liveBody);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ICrewAppearanceEditor TryBeginEditCore(string appearance, ICrewBodyAnimator liveBody)
        {
            try
            {
                return PlayerModelAppearanceEditor.TryOpen(appearance, liveBody);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn(Phase, "Could not open the appearance editor: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// Harness: how a crewman's Player Model body stands against the heel, as degrees from world up of
        /// [the deck's up, the torso (spine to head), the lean the body applied], then each ankle's height above the
        /// deck in metres [left, right] (NaN without a leg chain). Null without such a body.
        /// </summary>
        internal static float[] HeelPose(string crewId)
        {
            if (!IsEnabled)
                return null;
            var body = CrewNavigationCoordinator.Instance?.TryGetCrewBody(ChatterSystem.CrewById(crewId));
            return body != null ? HeelPoseCore(body) : null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static float[] HeelPoseCore(ICrewBodyAnimator body)
        {
            return body is PlayerModelCrewBody pm ? pm.HeelPose() : null;
        }

        // FNV-1a, so a crewman keeps the same look across sessions (string.GetHashCode is not guaranteed stable).
        private static ulong StableSeed(string value)
        {
            ulong hash = 14695981039346656037UL;
            foreach (char c in value ?? string.Empty)
            {
                hash ^= c;
                hash *= 1099511628211UL;
            }
            return hash == 0UL ? 1UL : hash;
        }
    }

    internal sealed class PlayerModelCrewBody : ICrewBodyAnimator
    {
        // A winch below this fraction of the body's height (about the waist) is worked from a squat. The squat
        // deepens the lower the winch sits, reaching full crouch once it is a full crouch drop below the waist.
        private const float CrankWaistHeightFraction = 0.55f;
        private const float StandingHeightFallback = 1.8f;
        private const float EyeHeightFraction = 0.93f;
        // Neck and back together: a crewman can look well up a mast, less far down.
        private const float MaxLookUpDeg = 60f;
        private const float MaxLookDownDeg = 45f;
        // The Player Model mod reads a bottle or food item's distance from the head as how far along a drink or a
        // bite it is (the game's hold distance is 1.15 m). Held items are reported this far out, in front of the
        // chest, so a carried cup or loaf stays carried.
        private const float RestingItemForward = 1.1f;
        private const float RestingItemHeightFraction = 0.55f;
        // Fully at the lips, the item is this far in front of the eyes (the mod's drink target is 0.25 m from the head).
        private const float SipItemForward = 0.2f;
        // The root stands square to the deck, so on a heeling ship the whole body heels with it. The body braces
        // back toward upright about its feet by a share of that (the CrewHeelLean setting), up to this much.
        private const float HeelLeanFallback = 0.7f;
        private const float MaxHeelLeanDeg = 35f;
        // How quickly the lean eases in and out as the body takes up or leaves a pose that has no room for it.
        private const float HeelLeanBlendRate = 6f;
        // Bracing, the feet spread apart along the deck by up to this much each (at the largest lean), and the
        // hips sink by up to this much even where both legs could reach, so neither knee locks.
        private const float BraceWidenMeters = 0.09f;
        private const float BraceSinkMeters = 0.05f;
        // A leg reaches at most this share of its full length, so the knee always keeps a hint of bend to solve.
        private const float LegReachShare = 0.995f;

        private readonly SyntyBody _body;
        private readonly Transform _root;
        private readonly string _name;
        private float _crouchThisFrame;
        private float _lookPitchThisFrame;
        // Per-frame: whether the body is working a control or sitting or lying this frame (no lean then: the
        // hands are on something fixed to the deck, or the body is on it), and the item it put in its hands.
        private bool _boundThisFrame;
        private Transform _heldInHandThisFrame;
        private float _heelLeanWeight = 1f;
        private float _heelLeanDeg;
        // The hips bone as the Player Model mod left it before the brace moved it. It resets the bone itself
        // every frame, but putting it back here too means the brace can never build on its own last frame.
        private bool _pelvisMoved;
        // A nod under way (Time.time it began, or negative), and the head bone as it was before the nod tipped it.
        private float _nodStart = -1f;
        private bool _headNodded;
        private Quaternion _headLocalRot;
        private Vector3 _pelvisLocalPos;
        private Quaternion _pelvisLocalRot;
        private LegBones _legL, _legR;
        private bool _legsLooked;
        // Set when the Player Model mod throws. The body is then left as it stands rather than letting the
        // exception out into our per-frame update, where it would stop everything after it every frame.
        private bool _faulted;
        // Head turn: the point asked for this frame, and the eased yaw (degrees about the root's up) being posed.
        private bool _headLookThisFrame;
        private Vector3 _headLookPoint;
        private float _headYaw;
        private const float MaxHeadYawDeg = 75f;
        private const float HeadYawRateDeg = 240f;
        // A mod's pose (Api.CrewFigures): the one asked for this frame, the one whose claim is held, and the bones of
        // the parts it took as they were before, put back when it ends.
        private CustomPoseRequest _poseThisFrame;
        private CustomPoseRequest _posing;
        private IDisposable _poseClaim;
        private Transform[] _claimedBones;
        private Quaternion[] _claimedRotations;
        private ArmIk _ikLeft, _ikRight;
        private PoseRig _rig;
        private float _poseDelta;

        private PlayerModelCrewBody(SyntyBody body, Transform root, string name)
        {
            _body = body;
            _root = root;
            _name = name;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static ICrewBodyAnimator TryBuild(Transform root, string name, string appearance)
        {
            var body = SyntyBody.TryBuild(root, name, PlayerAppearance.Deserialize(appearance), 0, () => 0f);
            return body != null ? new PlayerModelCrewBody(body, root, name) : null;
        }

        private void Fault(string call, Exception e)
        {
            if (_faulted)
                return;

            _faulted = true;
            CrewDebugLog.Warn("PlayerModel", "Body '" + _name + "' stopped animating after " + call + " threw: " + e);
        }

        public float SpeedMps
        {
            set { if (!_faulted) _body.SpeedMps = value; }
        }

        public void SetAction(CrewBodyAction action, Transform target)
        {
            if (_faulted || action == CrewBodyAction.None || !target)
                return;

            try
            {
                _body.SetInteraction(ToInteractionKind(action), target);
                _boundThisFrame = true;
                if (action == CrewBodyAction.Crank)
                    _crouchThisFrame = Mathf.Max(_crouchThisFrame, CrouchForLowControl(target));
            }
            catch (Exception e) { Fault("SetAction", e); }
        }

        public void SetLookTarget(Vector3 worldPoint)
        {
            if (_faulted || !_root)
                return;

            // The posed eye, not a share of the measured height: that height is the renderers' bounds, hat and
            // plume included, so a tall hat put the eye well above the head and the body looked ever further down
            // as the target came close.
            Vector3 eye;
            try
            {
                if (!_body.TryGetEye(out eye, out _))
                    eye = _root.position + _root.up * (StandingHeight() * EyeHeightFraction);
            }
            catch (Exception e) { Fault("SetLookTarget", e); return; }
            Vector3 toTarget = worldPoint - eye;
            float rise = Vector3.Dot(toTarget, _root.up);
            float across = Vector3.ProjectOnPlane(toTarget, _root.up).magnitude;
            float pitch = Mathf.Atan2(rise, Mathf.Max(across, 0.01f)) * Mathf.Rad2Deg;
            _lookPitchThisFrame = Mathf.Clamp(pitch, -MaxLookDownDeg, MaxLookUpDeg);
        }

        public void SetHeadLook(Vector3 worldPoint)
        {
            if (_faulted)
                return;
            _headLookThisFrame = true;
            _headLookPoint = worldPoint;
        }

        public Transform GetBone(string name)
        {
            if (_faulted || string.IsNullOrEmpty(name))
                return null;
            try { return _body.GetBone(name); }
            catch (Exception e) { Fault("GetBone", e); return null; }
        }

        public bool SetCustomPose(CustomPoseRequest pose)
        {
            if (_faulted || pose == null || pose.Definition == null)
                return false;
            _poseThisFrame = pose;
            if (pose.Definition.Crouch > 0f)
                _crouchThisFrame = Mathf.Max(_crouchThisFrame, Mathf.Clamp01(pose.Definition.Crouch));
            if (pose.Definition.FixedToShip)
                _boundThisFrame = true;
            return true;
        }

        // Claims the parts a mod's pose takes while it is asked for, and hands them back (bones as they were) once it
        // isn't. Its writer runs inside the body's own tick, after the body has posed the parts nobody claimed.
        private void UpdatePoseClaim(float deltaTime)
        {
            var want = _poseThisFrame;
            _poseThisFrame = null;
            if (want != null && want.Failed)
                want = null;
            if (_posing != null && (want == null || want.Definition != _posing.Definition))
                ReleasePoseClaim();
            _poseDelta = deltaTime;
            if (want == null)
                return;
            if (_posing == null)
            {
                var def = want.Definition;
                int parts = (int)def.Parts & (int)PoseParts.All;
                if (parts != 0 || def.Write != null)
                {
                    CaptureClaimedBones((PoseParts)parts);
                    want.StartedAt = Time.time;
                    _poseClaim = _body.ClaimPose("VirtualCrew " + def.Id, PosePriority.Holding, (PoseParts)parts, WriteCustomPose);
                }
            }
            _posing = want;
        }

        private void ReleasePoseClaim()
        {
            _poseClaim?.Dispose();
            _poseClaim = null;
            _posing = null;
            if (_claimedBones != null)
                for (int i = 0; i < _claimedBones.Length; i++)
                    if (_claimedBones[i])
                        _claimedBones[i].localRotation = _claimedRotations[i];
            _claimedBones = null;
            _claimedRotations = null;
        }

        private static readonly string[] LegBoneNames = { "UpperLeg_L", "LowerLeg_L", "Foot_L", "UpperLeg_R", "LowerLeg_R", "Foot_R" };
        private static readonly string[] SpineBoneNames = { "Spine_01", "Spine_02", "Spine_03" };
        private static readonly string[] LeftArmBoneNames = { "Shoulder_L", "Elbow_L", "Hand_L" };
        private static readonly string[] RightArmBoneNames = { "Shoulder_R", "Elbow_R", "Hand_R" };

        private void CaptureClaimedBones(PoseParts parts)
        {
            var bones = new System.Collections.Generic.List<Transform>();
            void Add(string[] names)
            {
                foreach (var n in names)
                {
                    var b = _body.GetBone(n);
                    if (b) bones.Add(b);
                }
            }
            if ((parts & PoseParts.Legs) != 0) Add(LegBoneNames);
            if ((parts & PoseParts.Spine) != 0) Add(SpineBoneNames);
            if ((parts & PoseParts.LeftArm) != 0) Add(LeftArmBoneNames);
            if ((parts & PoseParts.RightArm) != 0) Add(RightArmBoneNames);
            _claimedBones = bones.ToArray();
            _claimedRotations = new Quaternion[_claimedBones.Length];
            for (int i = 0; i < _claimedBones.Length; i++)
                _claimedRotations[i] = _claimedBones[i].localRotation;
        }

        // Never throws: the Player Model mod drops a claim whose writer throws, and says so in its own words.
        private void WriteCustomPose(SyntyBody body)
        {
            var pose = _posing;
            if (pose == null || pose.Failed || pose.Definition.Write == null)
                return;
            if (_rig == null)
                _rig = new PoseRig(this);
            pose.Frame.Prepare(_rig, _root, Time.time - pose.StartedAt, _poseDelta);
            try { pose.Definition.Write(pose.Frame); }
            catch (Exception e)
            {
                pose.Failed = true;
                CrewDebugLog.WarnKeyed("Api", "pose:" + pose.Definition.Id, "Pose '" + pose.Definition.Id + "' threw and was stopped for this stage: " + e);
            }
        }

        // The rig as a pose's writer sees it: bones by name, and a hand put somewhere by a two-bone solve.
        private sealed class PoseRig : ICrewPoseRig
        {
            private readonly PlayerModelCrewBody _owner;
            internal PoseRig(PlayerModelCrewBody owner) { _owner = owner; }
            public Transform Bone(string name) => _owner._body.GetBone(name);
            public bool PutHand(bool right, Vector3 wristWorld, Vector3 elbowTowardWorld, float dt)
            {
                ref ArmIk ik = ref (right ? ref _owner._ikRight : ref _owner._ikLeft);
                if (ik == null || !ik.Ready || !ik.Hand)
                {
                    string side = right ? "_R" : "_L";
                    ik = new ArmIk();
                    var b = _owner._body;
                    if (!ik.Capture(b.GetBone("Shoulder" + side), b.GetBone("Elbow" + side), b.GetBone("Hand" + side) ?? b.GetBone("Wrist" + side)))
                        return false;
                }
                ik.Solve(wristWorld, elbowTowardWorld, 1f, 10f, Mathf.Max(dt, 1e-4f));
                return true;
            }
        }

        // Turns the head about the root's up toward the point asked for, easing there and back.
        private void ApplyHeadTurn(float deltaTime)
        {
            float target = 0f;
            if (_headLookThisFrame && _root)
            {
                Vector3 to = _root.InverseTransformPoint(_headLookPoint);
                target = Core.TurnToward.Yaw(0f, 1f, to.x, to.z, MaxHeadYawDeg);
            }
            _headLookThisFrame = false;
            _headYaw = Core.TurnToward.Ease(_headYaw, target, HeadYawRateDeg, deltaTime);
            Transform head = _body.Head;
            if (Mathf.Abs(_headYaw) < 0.1f || !head || !_root)
                return;
            if (!_headNodded)
            {
                _headLocalRot = head.localRotation;
                _headNodded = true;
            }
            head.rotation = Quaternion.AngleAxis(_headYaw, _root.up) * head.rotation;
        }

        public bool TryGetEye(out Vector3 eye)
        {
            eye = Vector3.zero;
            if (_faulted)
                return false;
            try { return _body.TryGetEye(out eye, out _); }
            catch (Exception e) { Fault("TryGetEye", e); return false; }
        }

        public bool TryGetSkeleton(Vector3[] into)
        {
            if (_faulted || into == null || into.Length < CrewLookTargeting.SkeletonPoints)
                return false;
            try
            {
                if (!_body.TryGetEye(out var eye, out _))
                    return false;
                EnsureLegs();
                if (_legL == null || _legR == null)
                    return false;
                into[CrewLookTargeting.Eye] = eye;
                into[CrewLookTargeting.Hips] = _legL.Thigh.parent.position;
                into[CrewLookTargeting.KneeL] = _legL.Shin.position;
                into[CrewLookTargeting.FootL] = _legL.Foot.position;
                into[CrewLookTargeting.KneeR] = _legR.Shin.position;
                into[CrewLookTargeting.FootR] = _legR.Foot.position;
                return true;
            }
            catch (Exception e) { Fault("TryGetSkeleton", e); return false; }
        }

        public bool SetHeldItem(Transform item, bool big, float sip = 0f)
        {
            if (_faulted || !item || !_root)
                return false;

            try
            {
                Vector3 restingPosition = _root.position
                    + _root.forward * RestingItemForward
                    + _root.up * (StandingHeight() * RestingItemHeightFraction);
                // A sip: the item drawn in towards the face, which the Player Model mod plays as drinking (a bottle
                // this close to the head is that far through a drink).
                if (sip > 0f && _body.TryGetEye(out var eye, out _))
                    restingPosition = Vector3.Lerp(restingPosition, eye + _root.forward * SipItemForward, Mathf.Clamp01(sip));
                _body.SetHeldItemPose(item, null, restingPosition, item.rotation, big);
                bool inHand = _body.PlacesHeldItemInHand;
                _heldInHandThisFrame = inHand ? item : null;
                return inHand;
            }
            catch (Exception e)
            {
                Fault("SetHeldItem", e);
                return false;
            }
        }

        public void ClearHeldItem()
        {
            if (_faulted)
                return;
            try
            {
                _body.SetHeldItemPose(null, null, Vector3.zero, Quaternion.identity, false);
                _heldInHandThisFrame = null;
            }
            catch (Exception e) { Fault("ClearHeldItem", e); }
        }

        public void SetLying(Vector3 headWorld, Vector3 alongWorld, Vector3 upWorld)
        {
            if (_faulted)
                return;
            _body.SetLying(headWorld, alongWorld, upWorld);
            _lieRest.Set(_root, headWorld, alongWorld, upWorld);
            _boundThisFrame = true;
        }

        public void SetLyingCurve(HammockProfile profile)
        {
            if (_faulted || profile == null || !profile.IsValid)
                return;
            _curveThisFrame = profile;
        }

        public void SetSeat(Vector3 hipsWorld, Vector3 forwardWorld, CrewSeatPose pose, float floorWorldY)
        {
            if (_faulted)
                return;
            _body.SetSeat(hipsWorld, forwardWorld, ToSeatPose(pose), floorWorldY);
            _seatRest.Set(_root, hipsWorld, forwardWorld, Vector3.up);
            _seatFloorBelowHips = hipsWorld.y - floorWorldY;
            _boundThisFrame = true;
        }

        public bool SetSwimming(Vector3 velocityWorld)
        {
            if (_faulted)
                return false;
            try
            {
                _body.SetSwimming(false, velocityWorld);
                return true;
            }
            catch (Exception e) { Fault("SetSwimming", e); return false; }
        }

        private static SeatPose ToSeatPose(CrewSeatPose pose)
        {
            switch (pose)
            {
                case CrewSeatPose.CrossLegged: return SeatPose.FloorCrossLegged;
                case CrewSeatPose.KneeUp: return SeatPose.FloorKneeUp;
                case CrewSeatPose.KneesHugged: return SeatPose.FloorKneesHugged;
                case CrewSeatPose.FeetDown: return SeatPose.FeetDown;
                case CrewSeatPose.Dangle: return SeatPose.Dangle;
                case CrewSeatPose.Straddle: return SeatPose.Straddle;
                default: return SeatPose.FloorLegsOut;
            }
        }

        public void RefreshAppearance(string appearance)
        {
            if (_faulted || string.IsNullOrEmpty(appearance))
                return;

            _renderers = null;
            try { _body.RefreshAppearance(PlayerAppearance.Deserialize(appearance)); }
            catch (Exception e) { Fault("RefreshAppearance", e); }
        }

        private Renderer[] _renderers;
        private float _renderersUntil;

        public bool Visible
        {
            get
            {
                // Found again now and then: a new look swaps the parts some frames after it was asked for.
                if (_renderers == null || Time.unscaledTime >= _renderersUntil)
                {
                    _renderers = _root ? _root.GetComponentsInChildren<Renderer>() : new Renderer[0];
                    _renderersUntil = Time.unscaledTime + UnityEngine.Random.Range(1.5f, 2.5f);
                }
                foreach (var r in _renderers)
                    if (r && r.isVisible)
                        return true;
                return _renderers.Length == 0;
            }
        }

        public void Tick(float deltaTime)
        {
            if (_faulted)
                return;

            // Like the interaction, the crouch and the look last only while they are asked for each frame; the
            // body eases back once they stop.
            _body.Crouch01Target = _crouchThisFrame;
            _body.LookPitchDegTarget = _lookPitchThisFrame;
            _crouchThisFrame = 0f;
            _lookPitchThisFrame = 0f;
            bool bound = _boundThisFrame;
            Transform heldInHand = _heldInHandThisFrame;
            _boundThisFrame = false;
            _heldInHandThisFrame = null;
            HammockProfile curve = _curveThisFrame;
            _curveThisFrame = null;
            try
            {
                // In the reverse of the order they were applied: the brace saved the pelvis after the curve moved it.
                RestorePelvis();
                RestoreCurve();
                RestoreHead();
                CarryRestPoses(deltaTime);
                UpdatePoseClaim(deltaTime);
                _body.Tick(deltaTime);
                ApplyCurve(deltaTime, curve);
                ApplyHeelBrace(deltaTime, bound, heldInHand);
                ApplyHeadTurn(deltaTime);
                ApplyNod();
                CheckDisplaced();
            }
            catch (Exception e) { Fault("Tick", e); }
        }

        // Where the body last sat or lay, held in the space of whatever the root stands on (the boat).
        private struct RestAnchor
        {
            internal int Frame;
            internal float StaleSeconds;
            internal bool Active;
            private Transform _space;
            private Vector3 _point, _along, _up;

            internal void Set(Transform root, Vector3 point, Vector3 along, Vector3 up)
            {
                _space = root ? root.parent : null;
                Active = _space;
                Frame = Time.frameCount;
                StaleSeconds = 0f;
                if (!Active)
                    return;
                _point = _space.InverseTransformPoint(point);
                _along = _space.InverseTransformDirection(along);
                _up = _space.InverseTransformDirection(up);
            }

            // True when the pose has ended and the body may still be easing out of it.
            internal bool NeedsCarry(float deltaTime)
            {
                if (!Active || Frame == Time.frameCount)
                    return false;
                StaleSeconds += deltaTime;
                Active = _space && StaleSeconds < RestCarrySeconds;
                return Active;
            }

            internal Vector3 Point => _space.TransformPoint(_point);
            internal Vector3 Along => _space.TransformDirection(_along);
            internal Vector3 Up => _space.TransformDirection(_up);
        }

        // Longer than the Player Model mod takes to ease fully out of a seat or a bed (about 1.3 s of body time).
        private const float RestCarrySeconds = 3f;
        private RestAnchor _seatRest, _lieRest;
        private float _seatFloorBelowHips;

        // The Player Model mod's own record of the last seat and bed. Plain FieldInfo, so no static here names one
        // of its types.
        private static bool _restFieldsLooked;
        private static FieldInfo _fSeatHips, _fSeatForward, _fSeatFloorY, _fLieHead, _fLieAlong, _fLieUp;

        private static bool FindRestFields()
        {
            if (!_restFieldsLooked)
            {
                _restFieldsLooked = true;
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                FieldInfo Find(string name, Type type)
                {
                    var field = typeof(SyntyBody).GetField(name, flags);
                    return field != null && field.FieldType == type ? field : null;
                }
                _fSeatHips = Find("_seatHips", typeof(Vector3));
                _fSeatForward = Find("_seatForward", typeof(Vector3));
                _fSeatFloorY = Find("_seatFloorY", typeof(float));
                _fLieHead = Find("_lieHead", typeof(Vector3));
                _fLieAlong = Find("_lieAlong", typeof(Vector3));
                _fLieUp = Find("_lieUp", typeof(Vector3));
                if (!RestFieldsFound)
                    CrewDebugLog.Warn("PlayerModel", "This Player Model version keeps its seat and bed poses elsewhere; crew getting up may slide in from where the ship was.");
            }
            return RestFieldsFound;
        }

        private static bool RestFieldsFound =>
            _fSeatHips != null && _fSeatForward != null && _fSeatFloorY != null
            && _fLieHead != null && _fLieAlong != null && _fLieUp != null;

        /// <summary>
        /// Once a sitting or lying pose ends, the Player Model mod eases the body up from the last world position it
        /// was given. The ship sails on from there, and when the game shifts its floating origin meanwhile the ship
        /// moves 512 m in one go, so the body came sliding in from far out at sea. Moves that position with the boat
        /// until the body is up.
        /// </summary>
        private void CarryRestPoses(float deltaTime)
        {
            bool seat = _seatRest.NeedsCarry(deltaTime);
            bool lie = _lieRest.NeedsCarry(deltaTime);
            if ((!seat && !lie) || !FindRestFields())
                return;
            if (seat)
            {
                Vector3 hips = _seatRest.Point;
                _fSeatHips.SetValue(_body, hips);
                _fSeatForward.SetValue(_body, _seatRest.Along);
                _fSeatFloorY.SetValue(_body, hips.y - _seatFloorBelowHips);
            }
            if (lie)
            {
                _fLieHead.SetValue(_body, _lieRest.Point);
                _fLieAlong.SetValue(_body, _lieRest.Along);
                _fLieUp.SetValue(_body, _lieRest.Up);
            }
        }

        // A drawn body belongs within a body's length or so of its root, hammocks included.
        private const float DisplacedMeters = 5f;
        private bool _displaced;
        private float _displacedMax, _displacedSince;

        /// <summary>
        /// Notices a body drawn far from where its crewman stands, and logs the start and end of it. The crewman's
        /// own position is right all the while, so nothing else in the log shows it.
        /// </summary>
        private void CheckDisplaced()
        {
            Transform hips = _legL?.Thigh ? _legL.Thigh.parent : null;
            if (!hips || !_root)
                return;
            Vector3 off = hips.position - _root.position;
            float distance = off.magnitude;
            if (distance > DisplacedMeters)
            {
                if (!_displaced)
                {
                    _displaced = true;
                    _displacedMax = 0f;
                    _displacedSince = Time.time;
                    CrewDebugLog.Warn("PlayerModel", "Body '" + _name + "' is drawn " + distance.ToString("F1")
                        + " m from its crewman, offset=" + off.ToString("F1") + " root=" + _root.position.ToString("F1")
                        + " seated=" + _body.IsSeated + " downed=" + _body.IsDowned + " swimming=" + _body.IsSwimming
                        + " seatEnded=" + (Time.frameCount - _seatRest.Frame) + " lieEnded=" + (Time.frameCount - _lieRest.Frame)
                        + " frames ago, lastOriginShift=" + FloatingOriginManager.CurrentShiftVector.ToString("F0"));
                }
                _displacedMax = Mathf.Max(_displacedMax, distance);
            }
            else if (_displaced)
            {
                _displaced = false;
                CrewDebugLog.Info("PlayerModel", "Body '" + _name + "' is back with its crewman after "
                    + (Time.time - _displacedSince).ToString("F1") + " s, at most " + _displacedMax.ToString("F1") + " m away.");
            }
        }

        private sealed class LegBones
        {
            internal Transform Thigh, Shin, Foot;
        }

        private LegBones FindLeg(string side)
        {
            var thigh = _body.GetBone("UpperLeg_" + side);
            var shin = _body.GetBone("LowerLeg_" + side);
            var foot = _body.GetBone("Foot_" + side) ?? _body.GetBone("Ankle_" + side);
            if (!foot && shin && shin.childCount > 0) foot = shin.GetChild(0);
            return thigh && shin && foot && shin.parent == thigh && thigh.parent ? new LegBones { Thigh = thigh, Shin = shin, Foot = foot } : null;
        }

        public void Nod()
        {
            if (!_faulted)
                _nodStart = Time.time;
        }

        private const float NodSeconds = 0.6f;
        private const float NodDeg = 20f;

        // Tips the head forward about the body's right, after the Player Model mod has posed it: down and back up
        // once over NodSeconds.
        private void ApplyNod()
        {
            if (_nodStart < 0f)
                return;
            float t = (Time.time - _nodStart) / NodSeconds;
            Transform head = _body.Head;
            if (t >= 1f || !head || !_root)
            {
                _nodStart = -1f;
                return;
            }
            if (!_headNodded)
            {
                _headLocalRot = head.localRotation;
                _headNodded = true;
            }
            float angle = Mathf.Sin(t * Mathf.PI) * NodDeg;
            head.rotation = Quaternion.AngleAxis(angle, _root.right) * head.rotation;
        }

        // The mod poses the head afresh each frame, but putting it back first means a nod never builds on itself.
        private void RestoreHead()
        {
            if (!_headNodded)
                return;
            _headNodded = false;
            Transform head = _body.Head;
            if (head)
                head.localRotation = _headLocalRot;
        }

        private void RestorePelvis()
        {
            if (!_pelvisMoved)
                return;
            _pelvisMoved = false;
            Transform pelvis = _legL?.Thigh ? _legL.Thigh.parent : null;
            if (pelvis)
            {
                pelvis.localPosition = _pelvisLocalPos;
                pelvis.localRotation = _pelvisLocalRot;
            }
        }

        /// <summary>
        /// Braces the body back toward upright against the deck's heel and pitch: the whole skeleton turns about
        /// the planted feet, the feet spread a little, the hips sink until the downhill leg reaches, and both legs
        /// are re-planted by IK, so the downhill leg straightens and the uphill knee bends. After the body's own
        /// Tick, which has posed the arms, so an item the body put in its hands is carried round with it. Eased out
        /// while the hands are on a control or the body sits or lies, since those hold it to the deck.
        /// </summary>
        private void ApplyHeelBrace(float deltaTime, bool bound, Transform heldInHand)
        {
            if (!_root)
                return;
            EnsureLegs();

            bool blocked = bound || _body.IsSeated || _body.IsDowned || _body.IsSwimming;
            _heelLeanWeight = Mathf.Lerp(_heelLeanWeight, blocked ? 0f : 1f, 1f - Mathf.Exp(-HeelLeanBlendRate * deltaTime));
            _heelLeanDeg = 0f;
            if (_legL == null)
                return;

            float share = Plugin.CrewHeelLean != null ? Plugin.CrewHeelLean.Value : HeelLeanFallback;
            float weight = share * _heelLeanWeight;
            if (weight < 0.001f)
                return;

            Quaternion.FromToRotation(_root.up, Vector3.up).ToAngleAxis(out float heelDeg, out Vector3 axis);
            float leanDeg = Mathf.Min(heelDeg * weight, MaxHeelLeanDeg);
            if (leanDeg < 0.05f || axis.sqrMagnitude < 0.5f)
                return;
            float brace01 = leanDeg / MaxHeelLeanDeg;

            // Where the body put its feet this frame (stride and all), spread apart along the deck.
            Vector3 ankleL = _legL.Foot.position, ankleR = _legR.Foot.position;
            Quaternion soleL = _legL.Foot.rotation, soleR = _legR.Foot.rotation;
            Vector3 across = Vector3.ProjectOnPlane(ankleL - ankleR, _root.up);
            if (across.sqrMagnitude < 1e-4f) across = -_root.right;
            across = across.normalized * (BraceWidenMeters * brace01);
            ankleL += across;
            ankleR -= across;
            Vector3 pivot = (ankleL + ankleR) * 0.5f;

            // Turn the skeleton upright about the feet.
            Transform pelvis = _legL.Thigh.parent;
            _pelvisLocalPos = pelvis.localPosition;
            _pelvisLocalRot = pelvis.localRotation;
            _pelvisMoved = true;
            Quaternion lean = Quaternion.AngleAxis(leanDeg, axis);
            pelvis.SetPositionAndRotation(pivot + lean * (pelvis.position - pivot), lean * pelvis.rotation);

            // Sink the hips straight down until the farther foot is in reach.
            float sink = Mathf.Max(BraceSinkMeters * brace01, Mathf.Max(SinkToReach(_legL, ankleL), SinkToReach(_legR, ankleR)));
            pelvis.position -= Vector3.up * sink;

            SolveLeg(_legL, ankleL, soleL);
            SolveLeg(_legR, ankleR, soleR);
            _heelLeanDeg = leanDeg;

            if (heldInHand)
                heldInHand.SetPositionAndRotation(pivot + lean * (heldInHand.position - pivot) - Vector3.up * sink, lean * heldInHand.rotation);
        }

        private void EnsureLegs()
        {
            if (_legsLooked)
                return;
            _legsLooked = true;
            _legL = FindLeg("L");
            _legR = FindLeg("R");
            if (_legL == null || _legR == null || _legL.Thigh.parent != _legR.Thigh.parent)
            {
                _legL = _legR = null;
                CrewDebugLog.Warn("PlayerModel", "Body '" + _name + "' has no leg chain to brace with; it stands square to the deck.");
            }
        }

        // How far each bone sits off the cloth beneath it, lying on the back. The cloth wraps the body a little, so
        // these are a touch under the body's real depth there.
        private const float CurveHipsAbove = 0.09f;
        private const float CurveChestAbove = 0.11f;
        private const float CurveHeadAbove = 0.10f;
        private const float CurveAnkleAbove = 0.07f;
        // From the head bone (the base of the skull) to the crown, and from the ankle to the soles: what the body
        // reaches past its end bones, for centring it along the cloth.
        private const float CrownBeyondHead = 0.2f;
        private const float SolesBeyondAnkle = 0.08f;
        // The same easing as the Player Model mod's own lying blend, so the bend comes and goes with the lie.
        private const float CurveBlendRate = 5f;

        private HammockProfile _curveThisFrame, _curveProfile;
        private float _curve01;
        // The bones the curve moved, as the Player Model mod left them, put back before its next Tick.
        private bool _curveApplied;
        private Transform _curvePelvis, _curveSpineLow, _curveSpineHigh;
        private Vector3 _curvePelvisPos;
        private Quaternion _curvePelvisRot, _curveSpineLowRot, _curveSpineHighRot, _curveThighLRot, _curveThighRRot;

        /// <summary>
        /// Lays the straight lying pose into a hammock's sag: the hips go down onto the cloth with the body centred
        /// along it, the back is turned in two pieces to follow the cloth up to the head, and each leg is turned
        /// about the hip so the ankle rests on the cloth toward the foot end. After the body's own Tick, which laid
        /// the body out straight.
        /// </summary>
        private void ApplyCurve(float deltaTime, HammockProfile curve)
        {
            if (curve != null)
                _curveProfile = curve;
            _curve01 = Mathf.Lerp(_curve01, curve != null ? 1f : 0f, 1f - Mathf.Exp(-CurveBlendRate * deltaTime));
            if (curve == null && _curve01 < 0.002f)
            {
                _curve01 = 0f;
                _curveProfile = null;
            }
            HammockProfile p = _curveProfile;
            if (p == null || !p.IsValid || _curve01 <= 0f)
                return;

            EnsureLegs();
            Transform head = _body.Head;
            Transform spineLow = _body.GetBone("Spine_01") ?? _body.Spine;
            Transform spineHigh = _body.GetBone("Spine_03");
            if (_legL == null || !head || !spineLow)
                return;
            if (spineHigh && (spineHigh == spineLow || !spineHigh.IsChildOf(spineLow) || !head.IsChildOf(spineHigh)))
                spineHigh = null;
            Transform pelvis = _legL.Thigh.parent;
            float w = _curve01;

            _curvePelvis = pelvis;
            _curveSpineLow = spineLow;
            _curveSpineHigh = spineHigh;
            _curvePelvisPos = pelvis.localPosition;
            _curvePelvisRot = pelvis.localRotation;
            _curveSpineLowRot = spineLow.localRotation;
            _curveSpineHighRot = spineHigh ? spineHigh.localRotation : Quaternion.identity;
            _curveThighLRot = _legL.Thigh.localRotation;
            _curveThighRRot = _legR.Thigh.localRotation;
            _curveApplied = true;

            // Centre the body along the cloth, measured from the straight pose: as much body past the middle of the
            // cloth toward the head as toward the feet.
            Vector3 hips = pelvis.position;
            float toCrown = Vector3.Distance(head.position, hips) + CrownBeyondHead;
            float toSoles = 0.5f * (Vector3.Distance(_legL.Foot.position, hips) + Vector3.Distance(_legR.Foot.position, hips)) + SolesBeyondAnkle;
            float sHips = 0.5f * (toSoles - toCrown);

            pelvis.position = Vector3.Lerp(hips, p.PointAt(sHips, CurveHipsAbove), w);
            hips = pelvis.position;

            // The back, in two turns so it curves: the lower spine aims the chest at the cloth, the upper spine
            // aims the head.
            Vector3 low = spineLow.position;
            float sChest = sHips;
            if (spineHigh)
            {
                Vector3 chestTarget = p.PointAtChord(low, sHips, 1f, Vector3.Distance(spineHigh.position, low), CurveChestAbove, out sChest);
                Aim(spineLow, spineHigh.position, chestTarget, w);
                Vector3 chest = spineHigh.position;
                Vector3 headTarget = p.PointAtChord(chest, sChest, 1f, Vector3.Distance(head.position, chest), CurveHeadAbove, out _);
                Aim(spineHigh, head.position, headTarget, w);
            }
            else
            {
                Vector3 headTarget = p.PointAtChord(low, sHips, 1f, Vector3.Distance(head.position, low), CurveHeadAbove, out _);
                Aim(spineLow, head.position, headTarget, w);
            }

            // Each leg turns about its hip, keeping whatever bend the knee has, to put the ankle on the cloth.
            Vector3 side = p.SideWorld;
            foreach (var leg in new[] { _legL, _legR })
            {
                Vector3 hip = leg.Thigh.position;
                float across = Vector3.Dot(hip - hips, side);
                Vector3 ankleTarget = p.PointAtChord(hip, sHips, -1f, Vector3.Distance(leg.Foot.position, hip), CurveAnkleAbove, out _, across);
                Aim(leg.Thigh, leg.Foot.position, ankleTarget, w);
            }
        }

        // Turns the bone about its own position so the point now at 'from' heads for 'to', by a share w.
        private static void Aim(Transform bone, Vector3 from, Vector3 to, float w)
        {
            Vector3 a = from - bone.position, b = to - bone.position;
            if (a.sqrMagnitude < 1e-6f || b.sqrMagnitude < 1e-6f)
                return;
            bone.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(a, b), w) * bone.rotation;
        }

        private void RestoreCurve()
        {
            if (!_curveApplied)
                return;
            _curveApplied = false;
            if (_curvePelvis)
            {
                _curvePelvis.localPosition = _curvePelvisPos;
                _curvePelvis.localRotation = _curvePelvisRot;
            }
            if (_curveSpineLow)
                _curveSpineLow.localRotation = _curveSpineLowRot;
            if (_curveSpineHigh)
                _curveSpineHigh.localRotation = _curveSpineHighRot;
            if (_legL != null)
                _legL.Thigh.localRotation = _curveThighLRot;
            if (_legR != null)
                _legR.Thigh.localRotation = _curveThighRRot;
        }

        private static float LegLength(LegBones leg) =>
            Vector3.Distance(leg.Thigh.position, leg.Shin.position) + Vector3.Distance(leg.Shin.position, leg.Foot.position);

        // How far the hip joint must drop straight down to come within reach of the ankle.
        private static float SinkToReach(LegBones leg, Vector3 ankle)
        {
            float reach = LegLength(leg) * LegReachShare;
            Vector3 v = leg.Thigh.position - ankle;
            if (v.sqrMagnitude <= reach * reach)
                return 0f;
            float along = Vector3.Dot(v, Vector3.up);
            float disc = along * along - (v.sqrMagnitude - reach * reach);
            return disc >= 0f ? along - Mathf.Sqrt(disc) : Mathf.Max(0f, along);
        }

        // Two-bone IK: thigh and shin turned so the ankle lands on the target, the knee bending forward; the foot
        // then keeps the sole it had, flat on the deck.
        private void SolveLeg(LegBones leg, Vector3 target, Quaternion sole)
        {
            Vector3 hip = leg.Thigh.position;
            float thigh = Vector3.Distance(hip, leg.Shin.position);
            float shin = Vector3.Distance(leg.Shin.position, leg.Foot.position);
            Vector3 toTarget = target - hip;
            float dist = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(thigh - shin) + 1e-3f, (thigh + shin) * LegReachShare);
            if (toTarget.sqrMagnitude < 1e-6f || thigh < 1e-3f || shin < 1e-3f)
                return;
            Vector3 dir = toTarget.normalized;

            Vector3 bend = Vector3.ProjectOnPlane(_root.forward, dir);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.ProjectOnPlane(leg.Shin.position - hip, dir);
            if (bend.sqrMagnitude < 1e-6f) return;
            bend.Normalize();

            float cosHip = Mathf.Clamp((thigh * thigh + dist * dist - shin * shin) / (2f * thigh * dist), -1f, 1f);
            Vector3 knee = hip + (dir * cosHip + bend * Mathf.Sqrt(1f - cosHip * cosHip)) * thigh;
            leg.Thigh.rotation = Quaternion.FromToRotation(leg.Shin.position - hip, knee - hip) * leg.Thigh.rotation;
            Vector3 kneeNow = leg.Shin.position;
            leg.Shin.rotation = Quaternion.FromToRotation(leg.Foot.position - kneeNow, hip + dir * dist - kneeNow) * leg.Shin.rotation;
            leg.Foot.rotation = sole;
        }

        /// <summary>See <see cref="PlayerModelCrewBodies.HeelPose"/>.</summary>
        internal float[] HeelPose()
        {
            if (_faulted || !_root || !_body.Spine || !_body.Head)
                return null;
            float deck = Vector3.Angle(_root.up, Vector3.up);
            float torso = Vector3.Angle(_body.Head.position - _body.Spine.position, Vector3.up);
            float footL = _legL != null ? Vector3.Dot(_legL.Foot.position - _root.position, _root.up) : float.NaN;
            float footR = _legR != null ? Vector3.Dot(_legR.Foot.position - _root.position, _root.up) : float.NaN;
            return new[] { deck, torso, _heelLeanDeg, footL, footR };
        }

        private float StandingHeight()
        {
            return _body.MeasuredHeight > 0.5f ? _body.MeasuredHeight : StandingHeightFallback;
        }

        private float CrouchForLowControl(Transform target)
        {
            if (!_root)
                return 0f;

            float waist = StandingHeight() * CrankWaistHeightFraction;
            float controlHeight = Vector3.Dot(target.position - _root.position, _root.up);
            float drop = BodyTuning.CrouchDropMeters != null ? BodyTuning.CrouchDropMeters.Value : 0.6f;
            if (drop <= 0.01f)
                return 0f;

            return Mathf.Clamp01((waist - controlHeight) / drop);
        }

        public void Destroy()
        {
            try { _body.Destroy(); }
            catch (Exception e) { CrewDebugLog.Warn("PlayerModel", "Body '" + _name + "' teardown threw: " + e.Message); }
        }

        private static InteractionKind ToInteractionKind(CrewBodyAction action)
        {
            switch (action)
            {
                case CrewBodyAction.Helm: return InteractionKind.Helm;
                case CrewBodyAction.Crank: return InteractionKind.Crank;
                case CrewBodyAction.Push: return InteractionKind.Push;
                case CrewBodyAction.Rope: return InteractionKind.Rope;
                default: return InteractionKind.None;
            }
        }
    }

    /// <summary>
    /// Edits a crewman's look with the Player Model mod's own pieces: its slot and color lists and its option
    /// counting and wrapping (the same rules as its character screen), with a <see cref="CrewPreviewStudio"/> for
    /// the rotating model. The character screen itself only edits the player, so this is our own front end.
    /// Adapted from the Player Model mod's CharacterScreen (MIT); see THIRD_PARTY_NOTICES.txt.
    /// </summary>
    internal sealed class PlayerModelAppearanceEditor : ICrewAppearanceEditor
    {
        private const int GenderSlot = 0;
        private const string FacialHairKey = "facialhair";

        private readonly ICrewBodyAnimator _liveBody;
        private readonly string _original;
        private readonly bool _femaleAvailable;
        private CrewPreviewStudio _studio;
        // The look being edited, kept as PlayerAppearance's two arrays rather than as a PlayerAppearance field. A
        // struct field from the Player Model assembly makes this class fail to load when that mod is absent, which
        // breaks anything that lists our types (Assembly.GetTypes). Working wraps the arrays again, and writes
        // through it land in them (they are created full size, so PlayerAppearance never swaps in new ones).
        private readonly byte[] _values;
        private readonly byte[] _colors;
        private PlayerAppearance Working => new PlayerAppearance { Values = _values, Colors = _colors };

        private void SetValue(int slot, byte value)
        {
            var working = Working;
            working[slot] = value;
        }

        private PlayerModelAppearanceEditor(PlayerAppearance working, string original, ICrewBodyAnimator liveBody)
        {
            _values = working.Values;
            _colors = working.Colors;
            _original = original;
            _liveBody = liveBody;
            _femaleAvailable = FemaleAvailable();
            if (!_femaleAvailable)
                SetValue(GenderSlot, 1);
            Normalize();
            // A color saved as 0 means "as the cloned NPC wears it"; show the nearest named color instead, so
            // every row reads as a choice (as the character screen does).
            for (int i = 0; i < PlayerAppearance.ColorSlotCount; i++)
            {
                if (Working.GetColor(i) == 0)
                {
                    int near = PlayerAppearance.NearestPaletteIndex(i);
                    if (near > 0)
                        Working.SetColor(i, (byte)near);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string DefaultAppearance(ulong seed, bool female)
        {
            // The seeded look is the one crew wore before looks were saved, so existing crew keep their faces.
            var look = PlayerAppearance.DeterministicFor(seed);
            look[GenderSlot] = (byte)(female ? 2 : 1);
            return look.Serialize();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool IsFemale(string appearance) => PlayerAppearance.Deserialize(appearance)[GenderSlot] == 2;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static ICrewAppearanceEditor TryOpen(string appearance, ICrewBodyAnimator liveBody)
        {
            if (!BodyTemplate.Available)
                return null;

            // A copy: PlayerAppearance is a struct over a byte array, so it must not share one with the saved look.
            var working = PlayerAppearance.Deserialize(appearance);
            working[GenderSlot] = (byte)(working[GenderSlot] == 2 ? 2 : 1);
            var editor = new PlayerModelAppearanceEditor(working, appearance, liveBody);
            editor._studio = CrewPreviewStudio.TryOpen(editor.Result);
            return editor;
        }

        public int RowCount => PlayerAppearance.SlotCount + PlayerAppearance.ColorSlotCount;

        public bool IsRowShown(int row)
        {
            if (row == GenderSlot)
                return _femaleAvailable;
            // Facial hair is male-only in the game's rig.
            return !(row < PlayerAppearance.SlotCount
                     && PlayerAppearance.Slots[row].Key == FacialHairKey
                     && Working[GenderSlot] == 2);
        }

        public string RowLabel(int row)
        {
            return row < PlayerAppearance.SlotCount
                ? PlayerAppearance.Slots[row].Label
                : PlayerAppearance.ColorSlots[row - PlayerAppearance.SlotCount].Label;
        }

        public string RowValue(int row)
        {
            if (row == GenderSlot)
                return Working[GenderSlot] == 2 ? "Female" : "Male";

            if (row < PlayerAppearance.SlotCount)
            {
                int count = CountOptions(row);
                int value = Working[row];
                if (count <= 0)
                    return "-";
                return value == 0 ? "None" : value + " / " + count;
            }

            int colorSlot = row - PlayerAppearance.SlotCount;
            return PlayerAppearance.DescribeColor(colorSlot, Working.GetColor(colorSlot));
        }

        public void Step(int row, int direction)
        {
            if (row == GenderSlot)
            {
                if (!_femaleAvailable)
                    return;
                SetValue(GenderSlot, (byte)(Working[GenderSlot] == 2 ? 1 : 2));
                // Every other part counts against the other gender's lists now.
                Normalize();
            }
            else if (row < PlayerAppearance.SlotCount)
            {
                int count = CountOptions(row);
                if (count <= 0)
                    return;
                SetValue(row, PlayerAppearance.NormalizeValue(row, count, Working[row] + direction));
            }
            else
            {
                int colorSlot = row - PlayerAppearance.SlotCount;
                int options = PlayerAppearance.ColorSlots[colorSlot].Palette.Length;
                if (options <= 0)
                    return;
                int value = Working.GetColor(colorSlot);
                int next = ((value - 1 + direction) % options + options) % options + 1;
                Working.SetColor(colorSlot, (byte)next);
            }

            Preview();
        }

        // Everything but gender, which is a choice the player makes on purpose.
        public void Randomize()
        {
            for (int i = 1; i < PlayerAppearance.SlotCount; i++)
            {
                int count = CountOptions(i);
                if (count > 0)
                    SetValue(i, PlayerAppearance.NormalizeValue(i, count, UnityEngine.Random.Range(0, count + 1)));
            }
            for (int i = 0; i < PlayerAppearance.ColorSlotCount; i++)
                Working.SetColor(i, (byte)UnityEngine.Random.Range(1, PlayerAppearance.ColorSlots[i].Palette.Length + 1));

            Preview();
        }

        public Texture PreviewTexture => _studio != null ? _studio.Texture : null;

        public float PreviewHeightPerWidth => CrewPreviewStudio.HeightPerWidth;

        public void TurnPreview(float degrees)
        {
            _studio?.Turn(degrees);
        }

        public string Result => Working.Serialize();

        public void Close(bool keep)
        {
            _studio?.Close();
            _studio = null;

            if (!keep)
                _liveBody?.RefreshAppearance(_original);
        }

        private void Preview()
        {
            try
            {
                _studio?.SetAppearance(Working.Serialize());
                _liveBody?.RefreshAppearance(Working.Serialize());
            }
            catch (Exception e) { CrewDebugLog.Warn("PlayerModel", "Appearance preview failed: " + e.Message); }
        }

        // Fold every part into the range the chosen gender actually has.
        private void Normalize()
        {
            for (int i = 1; i < PlayerAppearance.SlotCount; i++)
            {
                int count = CountOptions(i);
                if (count > 0)
                    SetValue(i, PlayerAppearance.NormalizeValue(i, count, Working[i]));
            }
        }

        // Options are counted on the shared body template, whose parts lists are split by gender. Its gender flag
        // is set to the one being edited just for the count and put straight back.
        private int CountOptions(int slot)
        {
            var customizer = TemplateCustomizer();
            if (customizer == null)
                return 0;

            bool wasFemale = customizer.isFemale;
            try
            {
                customizer.isFemale = Working[GenderSlot] == 2;
                return PlayerAppearance.VariantCount(customizer, slot);
            }
            finally
            {
                customizer.isFemale = wasFemale;
            }
        }

        // Applying a look only makes a body female where the rig has female parts (see PlayerAppearance.Apply).
        private static bool FemaleAvailable()
        {
            var customizer = TemplateCustomizer();
            return customizer != null && customizer.female != null
                && customizer.female.torso != null && customizer.female.torso.Count > 0;
        }

        private static PsychoticLab.CharacterCustomizer TemplateCustomizer()
        {
            var template = BodyTemplate.Instance;
            return template != null ? template.GetComponentInChildren<PsychoticLab.CharacterCustomizer>(true) : null;
        }
    }

    /// <summary>
    /// A small photo studio for the appearance editor: a copy of the Player Model mod's body template, dressed
    /// in the look being edited, far below the world with its own lights and a camera that renders it into a
    /// texture once a frame. The mod has one of these, but it tears itself down whenever its own character
    /// screen is not open, so it cannot serve another window.
    ///
    /// Everything here lives on one layer that nothing in the game uses, and the lights and camera see only
    /// that layer, so the studio never shows up in, or lights, the game.
    ///
    /// Adapted from the Player Model mod's CharacterPreviewStudio (MIT); see THIRD_PARTY_NOTICES.txt.
    /// </summary>
    internal sealed class CrewPreviewStudio
    {
        private const int StudioLayer = 31;
        private static readonly Vector3 StudioOrigin = new Vector3(0f, -9000f, 0f);
        private const int TextureWidth = 420;
        private const int TextureHeight = 620;
        private static readonly Color Background = new Color(0.42f, 0.28f, 0.24f);
        // Frames spent re-framing after a change: the game builds the model's mesh a frame after it is made or
        // restyled, and its size can change with a hat or a longer coat.
        private const int SettleFrames = 10;

        private GameObject _root;
        private GameObject _mannequin;
        private Camera _camera;
        private RenderTexture _texture;
        private float _yaw;
        private int _settleFrames;

        internal static float HeightPerWidth => (float)TextureHeight / TextureWidth;

        internal Texture Texture => _texture;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static CrewPreviewStudio TryOpen(string appearance)
        {
            var studio = new CrewPreviewStudio();
            try
            {
                studio.Build(appearance);
                return studio;
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("PlayerModel", "Could not build the appearance preview: " + e.Message);
                studio.Close();
                return null;
            }
        }

        private void Build(string appearance)
        {
            var template = BodyTemplate.Instance;
            if (template == null)
                throw new InvalidOperationException("no body template yet");

            _root = new GameObject("VC_AppearanceStudio");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            _root.transform.position = StudioOrigin;
            _root.AddComponent<CrewPreviewStudioTicker>().Studio = this;

            // The template is kept inactive, and a look has to be written before the copy wakes: the game builds
            // the model from it when it first activates.
            _mannequin = UnityEngine.Object.Instantiate(template);
            _mannequin.name = "VC_AppearanceMannequin";
            _mannequin.transform.SetParent(_root.transform, false);
            _mannequin.transform.localPosition = Vector3.zero;
            _mannequin.transform.localRotation = Quaternion.identity;
            PlayerAppearance.Deserialize(appearance).Apply(_mannequin);
            _mannequin.SetActive(true);
            foreach (var renderer in _mannequin.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                renderer.enabled = true;
                renderer.allowOcclusionWhenDynamic = false;
            }
            SetLayerRecursive(_mannequin.transform, StudioLayer);

            MakeLight(new Vector3(30f, -30f, 0f), 1.15f, new Color(1f, 0.97f, 0.92f));
            MakeLight(new Vector3(15f, 160f, 0f), 0.55f, new Color(0.75f, 0.82f, 0.95f));

            // Disabled: rendered by hand once a frame, so it never draws into the game's own frame.
            var cameraObject = new GameObject("VC_AppearanceCamera");
            cameraObject.transform.SetParent(_root.transform, false);
            _camera = cameraObject.AddComponent<Camera>();
            _camera.enabled = false;
            _camera.cullingMask = 1 << StudioLayer;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Background;
            _camera.fieldOfView = 32f;
            _camera.allowHDR = false;
            _camera.allowMSAA = false;

            _texture = new RenderTexture(TextureWidth, TextureHeight, 16) { antiAliasing = 2, hideFlags = HideFlags.HideAndDontSave };
            _camera.targetTexture = _texture;
            _settleFrames = SettleFrames;
        }

        internal void SetAppearance(string appearance)
        {
            if (_mannequin == null)
                return;

            var customizer = _mannequin.GetComponentInChildren<PsychoticLab.CharacterCustomizer>(true);
            if (customizer != null)
                PlayerAppearance.Deserialize(appearance).ApplyLive(customizer);
            // A restyle can switch on parts that are not on the studio layer yet.
            SetLayerRecursive(_mannequin.transform, StudioLayer);
            _settleFrames = SettleFrames;
        }

        internal void Turn(float degrees)
        {
            _yaw += degrees;
            if (_mannequin != null)
                _mannequin.transform.localRotation = Quaternion.Euler(0f, _yaw, 0f);
        }

        internal void Render()
        {
            if (_camera == null || _texture == null)
                return;

            if (_settleFrames > 0)
            {
                _settleFrames--;
                if (_mannequin != null)
                    SetLayerRecursive(_mannequin.transform, StudioLayer);
                FrameSubject();
            }

            _camera.Render();
        }

        internal void Close()
        {
            try
            {
                if (_camera != null)
                    _camera.targetTexture = null;
                if (_texture != null)
                {
                    _texture.Release();
                    UnityEngine.Object.Destroy(_texture);
                }
                if (_mannequin != null)
                    PlayerAppearance.ReleaseOwnedMaterial(_mannequin);
                if (_root != null)
                    UnityEngine.Object.Destroy(_root);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("PlayerModel", "Appearance preview teardown: " + e.Message);
            }
            _root = null;
            _mannequin = null;
            _camera = null;
            _texture = null;
        }

        // Aim the camera at the model as built, fitting it in both directions with a margin.
        private void FrameSubject()
        {
            bool any = false;
            var bounds = new Bounds();
            foreach (var renderer in _mannequin.GetComponentsInChildren<SkinnedMeshRenderer>(false))
            {
                if (renderer == null || !renderer.enabled)
                    continue;
                if (!any) { bounds = renderer.bounds; any = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            if (!any)
                return;

            float height = Mathf.Max(bounds.size.y, 0.1f);
            float width = Mathf.Max(Mathf.Max(bounds.size.x, bounds.size.z), 0.1f);
            float fovV = _camera.fieldOfView * Mathf.Deg2Rad;
            float fovH = 2f * Mathf.Atan(Mathf.Tan(fovV * 0.5f) * ((float)TextureWidth / TextureHeight));
            float distance = Mathf.Max((height * 0.5f) / Mathf.Tan(fovV * 0.5f), (width * 0.5f) / Mathf.Tan(fovH * 0.5f)) * 1.35f;

            Vector3 center = bounds.center;
            Vector3 position = center + new Vector3(0f, height * 0.04f, distance);
            _camera.transform.position = position;
            _camera.transform.rotation = Quaternion.LookRotation(center - position, Vector3.up);
            _camera.nearClipPlane = Mathf.Max(0.05f, distance - height * 3f);
            _camera.farClipPlane = distance + height * 6f;
        }

        private void MakeLight(Vector3 euler, float intensity, Color color)
        {
            var lightObject = new GameObject("VC_AppearanceLight");
            lightObject.transform.SetParent(_root.transform, false);
            lightObject.transform.localRotation = Quaternion.Euler(euler);
            lightObject.layer = StudioLayer;
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = intensity;
            light.color = color;
            light.shadows = LightShadows.None;
            light.cullingMask = 1 << StudioLayer;
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i), layer);
        }
    }

    /// <summary>Renders a <see cref="CrewPreviewStudio"/> once a frame, after everything has moved.</summary>
    internal sealed class CrewPreviewStudioTicker : MonoBehaviour
    {
        internal CrewPreviewStudio Studio;

        private void LateUpdate()
        {
            try { Studio?.Render(); }
            catch (Exception e)
            {
                CrewDebugLog.Warn("PlayerModel", "Appearance preview render failed: " + e.Message);
                Studio = null;
            }
        }
    }
}
