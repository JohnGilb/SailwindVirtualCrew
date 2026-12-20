using UnityEngine;
using UnityEngine.Rendering;
using static SailwindVirtualCrew.CitizenRig;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A citizen's body: one skinned mesh on 17 bones, posed by a little arithmetic instead of an animator (the game has
    /// no animation clips for its townsfolk, who only stand). The owner moves <see cref="Root"/> and says what the body
    /// is doing; <see cref="Tick"/> eases the limbs there. No colliders, no physics; nothing runs when it isn't ticked.
    /// </summary>
    internal sealed class CitizenBody
    {
        // ---- what it is doing, set by the owner
        /// <summary>Metres a second over the ground.</summary>
        internal float Speed;
        /// <summary>0 walks, 0.5 jogs, 1 runs: longer strides, knees up, and both feet off the ground between steps.</summary>
        internal float Running;
        /// <summary>Sitting, with the seat's top this far above the floor.</summary>
        internal bool Sitting;
        internal float SeatHeight = 0.45f;
        /// <summary>0 upright to 1 down with hands at the ground (lifting a crate).</summary>
        internal float Stoop;
        /// <summary>Talking with the hands.</summary>
        internal bool Talking;
        internal bool Waving;
        /// <summary>Looking down at goods on a counter.</summary>
        internal bool Browsing;
        /// <summary>Where the eyes go (world), or null: straight ahead.</summary>
        internal Vector3? LookAt;
        /// <summary>0 held at the chest to 1 at the lips, for a drink in hand.</summary>
        internal float Sip;

        // ---- limbs (metres, from the rig)
        private const float UpperArm = 0.3396f, LowerArm = 0.2711f, Thigh = 0.3993f, Shin = 0.3771f;
        private const float HipDrop = 0.0447f, AnkleHeight = 0.0557f;
        private const float StrideLength = 1.45f, RunStrideLength = 2.1f;
        // How high the hips ride at a run as a foot passes under them, and the spring between steps.
        private const float RunHips = 0.85f, RunSpring = 0.075f;
        // The hips ride this far above what is sat on.
        private const float SittingHips = 0.11f;
        private const float EaseRate = 11f;
        private const float LookYawMax = 65f, LookPitchMax = 28f;

        internal GameObject Object { get; }
        internal Transform Root { get; }
        internal CitizenLook Look { get; private set; }
        internal Transform HeldCrate { get; private set; }
        internal Transform HeldItem { get; private set; }

        private readonly Transform[] _bones = new Transform[Count];
        private readonly SkinnedMeshRenderer _renderer;
        private Vector3 _crateHalf;
        // A crate just taken eases from how it stood into the arms.
        private const float CrateEaseSeconds = 0.5f;
        private Vector3 _crateFrom;
        private Quaternion _crateFromTurn, _crateTurn;
        private float _crateEase;
        // Where the load is held now (body space): what the hands reach for.
        private Vector3 _crateAt;
        // A real piece of cargo in the arms (a dockhand's): posed each frame where it is, never made a child.
        private Transform _cargo;
        private Vector3 _cargoCentre;
        private Vector3 _itemCentre;

        private float _phase, _time, _speed, _run, _sit, _stoop, _talk, _browse, _sip, _lookYaw, _lookPitch;
        private readonly float[] _thighAngle = new float[2];
        private readonly float[] _kneeAngle = new float[2];
        // Per arm (left, right): how far it reaches for a target rather than hanging, and the target (body space).
        private readonly float[] _reach = new float[2];
        private readonly Vector3[] _target = new Vector3[2];
        private bool _fresh = true;
        private bool _drawn = true, _castsShadow = true;   // as a new renderer is

        internal CitizenBody(Transform parent, float seed)
        {
            Object = new GameObject("VC_Citizen");
            Root = Object.transform;
            Root.SetParent(parent, false);
            for (int i = 0; i < Count; i++)
            {
                var bone = new GameObject("VC_" + Names[i]).transform;
                bone.SetParent(Parents[i] < 0 ? Root : _bones[Parents[i]], false);
                bone.localPosition = Joints[i] - (Parents[i] < 0 ? Vector3.zero : Joints[Parents[i]]);
                _bones[i] = bone;
            }
            var skin = new GameObject("VC_CitizenSkin");
            skin.transform.SetParent(Root, false);
            _renderer = skin.AddComponent<SkinnedMeshRenderer>();
            _renderer.bones = _bones;
            _renderer.rootBone = _bones[Hips];
            _renderer.updateWhenOffscreen = false;
            _renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            _renderer.skinnedMotionVectors = false;
            _renderer.localBounds = new Bounds(Vector3.zero, Vector3.one * 2.4f);
            _time = seed * 17f;
            _phase = seed * 6f;
        }

        internal void SetLook(CitizenLook look)
        {
            Look = look;
            _renderer.sharedMesh = look.Mesh;
            _renderer.sharedMaterial = look.Material;
            Root.localScale = Vector3.one * look.Scale;
        }

        /// <summary>Seen by any camera last frame.</summary>
        internal bool Visible => _renderer.isVisible;

        /// <summary>Drawn, and with a shadow; or out of sight, when at most the shadow is.</summary>
        internal void Show(bool drawn, bool shadow)
        {
            if (_drawn == drawn && _castsShadow == shadow)
                return;
            _drawn = drawn;
            _castsShadow = shadow;
            _renderer.enabled = drawn || shadow;
            _renderer.shadowCastingMode = !shadow ? ShadowCastingMode.Off : drawn ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly;
        }

        /// <summary>The top of the head (world), for a speech balloon.</summary>
        internal Vector3 HeadTop => _bones[Head].position + Root.up * (0.32f * Root.lossyScale.y);
        internal Vector3 Mouth => _bones[Head].position + Root.up * 0.05f;

        /// <summary>Standing at rest with empty hands, as for someone just come round the corner.</summary>
        internal void Rest()
        {
            Speed = Running = Stoop = Sip = 0f;
            Sitting = Talking = Waving = Browsing = false;
            LookAt = null;
            _fresh = true;
            Show(true, _castsShadow);
        }

        // ---------------------------------------------------------------- things in hand

        /// <summary>Takes a crate in both arms; <paramref name="half"/> is half its size, across, up and away from the body.</summary>
        internal void HoldCrate(Transform crate, Vector3 half)
        {
            HeldCrate = crate;
            _crateHalf = half;
            crate.SetParent(Root, true);
            _crateFrom = crate.localPosition;
            _crateFromTurn = crate.localRotation;
            // Either long side will do; whichever way round is nearer.
            _crateTurn = Quaternion.Angle(_crateFromTurn, Quaternion.identity) <= 90f ? Quaternion.identity : Quaternion.Euler(0f, 180f, 0f);
            _crateEase = 0f;
        }

        /// <summary>
        /// Has a crate in both arms from the start, standing upright: for someone who turns up with a load. They may not be
        /// posed until the player faces them, and until then the crate stays where it is put here.
        /// </summary>
        internal void CarryCrate(Transform crate, Vector3 half)
        {
            float scale = Root.localScale.x;
            HeldCrate = crate;
            _crateHalf = half;
            crate.SetParent(Root, false);
            _crateFrom = _crateAt = LoadAt(scale, 0f, 0f);
            _crateFromTurn = _crateTurn = Quaternion.identity;
            _crateEase = 1f;
            crate.localPosition = _crateAt;
            crate.localRotation = _crateTurn;
            crate.localScale = Vector3.one / scale;
        }

        // Where the middle of the load belongs (body space); drop is how much lower than standing the body is.
        private Vector3 LoadAt(float scale, float drop, float stoop)
        {
            float half = _crateHalf.y / scale;
            float high = Mathf.Max(0.90f, 0.74f + half) + drop * (1f - stoop);
            return new Vector3(0f, Mathf.Lerp(high, half, stoop), Mathf.Lerp(0.20f, 0.30f, stoop) + _crateHalf.z / scale);
        }

        internal Transform ReleaseCrate()
        {
            var crate = HeldCrate;
            HeldCrate = null;
            return crate;
        }

        /// <summary>
        /// Takes a real item in both arms, kept in the world and put there on each <see cref="Tick"/> until
        /// <see cref="ReleaseCargo"/>. It eases from where it is, squared up to the body the nearest way round.
        /// </summary>
        internal void HoldCargo(Transform cargo)
        {
            if (_cargo == cargo || !cargo)
                return;
            _cargo = cargo;
            var bounds = CargoBounds(cargo);
            _cargoCentre = bounds.center;
            _crateFrom = Root.InverseTransformPoint(cargo.position + cargo.rotation * _cargoCentre);
            _crateFromTurn = Quaternion.Inverse(Root.rotation) * cargo.rotation;
            Vector3 forward = NearestAxis(_crateFromTurn * Vector3.forward, Vector3.zero);
            _crateTurn = Quaternion.LookRotation(forward, NearestAxis(_crateFromTurn * Vector3.up, forward));
            Vector3 half = _crateTurn * bounds.extents;
            _crateHalf = new Vector3(Mathf.Abs(half.x), Mathf.Abs(half.y), Mathf.Abs(half.z));
            _crateEase = 0f;
        }

        internal void ReleaseCargo() => _cargo = null;

        // The item's drawn size in its own turn, unscaled, about its pivot (its LOAD and SELL marks are text, not meshes).
        private static Bounds CargoBounds(Transform cargo)
        {
            var toItem = Matrix4x4.TRS(cargo.position, cargo.rotation, Vector3.one).inverse;
            var bounds = new Bounds();
            bool any = false;
            foreach (var filter in cargo.GetComponentsInChildren<MeshFilter>())
            {
                var renderer = filter.GetComponent<Renderer>();
                if (!filter.sharedMesh || !renderer || !renderer.enabled)
                    continue;
                var mesh = filter.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = mesh.center + Vector3.Scale(mesh.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1));
                    corner = toItem.MultiplyPoint3x4(filter.transform.TransformPoint(corner));
                    if (any) bounds.Encapsulate(corner);
                    else bounds = new Bounds(corner, Vector3.zero);
                    any = true;
                }
            }
            return any ? bounds : new Bounds(Vector3.zero, Vector3.one * 0.5f);
        }

        // The axis (either way along it) nearest a direction, at right angles to another axis when one is given.
        private static Vector3 NearestAxis(Vector3 direction, Vector3 not)
        {
            var best = Vector3.zero;
            float most = -1f;
            for (int axis = 0; axis < 3; axis++)
            {
                if (Mathf.Abs(not[axis]) > 0.5f || Mathf.Abs(direction[axis]) <= most)
                    continue;
                most = Mathf.Abs(direction[axis]);
                best = Vector3.zero;
                best[axis] = direction[axis] < 0f ? -1f : 1f;
            }
            return best;
        }

        private bool Loaded => HeldCrate || _cargo;

        /// <summary>Takes a small thing in the right hand; <paramref name="centre"/> is its middle in its own space.</summary>
        internal void HoldItem(Transform item, Vector3 centre)
        {
            DropItem();
            HeldItem = item;
            _itemCentre = centre;
            item.SetParent(Root, true);
        }

        internal void DropItem()
        {
            if (HeldItem) UnityEngine.Object.Destroy(HeldItem.gameObject);
            HeldItem = null;
        }

        internal void Destroy()
        {
            if (Object) UnityEngine.Object.Destroy(Object);
        }

        // ---------------------------------------------------------------- posing

        internal void Tick(float dt)
        {
            if (dt <= 0f)
                return;
            _time += dt;
            float scale = Root.localScale.x;
            float ease = _fresh ? 1f : 1f - Mathf.Exp(-EaseRate * dt);
            float slow = _fresh ? 1f : 1f - Mathf.Exp(-5f * dt);
            _speed = Mathf.Lerp(_speed, Speed, ease);
            _run = Mathf.Lerp(_run, Running, slow);
            _sit = Mathf.MoveTowards(_sit, Sitting ? 1f : 0f, _fresh ? 1f : dt * 1.6f);
            _stoop = Mathf.Lerp(_stoop, Stoop, ease);
            _talk = Mathf.Lerp(_talk, Talking ? 1f : 0f, slow);
            _browse = Mathf.Lerp(_browse, Browsing ? 1f : 0f, slow);
            _sip = Mathf.Lerp(_sip, Sip, slow);
            float walk = Mathf.Clamp01(_speed / 0.7f);
            _phase = Mathf.Repeat(_phase + _speed / (Mathf.Lerp(StrideLength, RunStrideLength, _run * _run) * scale) * 2f * Mathf.PI * dt, 2f * Mathf.PI);
            float sit = Mathf.SmoothStep(0f, 1f, _sit);

            Legs(walk, sit, ease);
            float hips = HipHeight(walk, sit, scale);
            _bones[Hips].localPosition = new Vector3(0f, hips, -0.26f * _stoop);

            Trunk(walk, sit, slow);
            Arms(walk, sit, ease, hips, scale, dt);
            _fresh = false;
        }

        private void Legs(float walk, float sit, float ease)
        {
            for (int leg = 0; leg < 2; leg++)
            {
                float p = _phase + (leg == 0 ? 0f : Mathf.PI);
                float swing = Mathf.Sin(p) * Mathf.Lerp(27f, 38f, _run) * walk;
                // The knee folds as the leg comes forward and is nearly straight as the heel lands.
                float knee = walk * (Mathf.Lerp(5f, 18f, _run) + Mathf.Lerp(52f, 88f, _run) * Mathf.Max(0f, Mathf.Cos(p + 0.45f)));
                float thigh = swing + knee * 0.32f;

                // Sitting: thighs level, shins down, a seat higher than the shin lets them hang forward a little.
                float sitKnee = 88f - Mathf.Clamp((SeatHeight - 0.42f) * 90f, -12f, 25f);
                thigh = Mathf.Lerp(thigh, 84f, sit);
                knee = Mathf.Lerp(knee, sitKnee, sit);
                thigh = Mathf.Lerp(thigh, 78f, _stoop);
                knee = Mathf.Lerp(knee, 108f, _stoop);

                _thighAngle[leg] = Mathf.Lerp(_thighAngle[leg], thigh, ease);
                _kneeAngle[leg] = Mathf.Lerp(_kneeAngle[leg], knee, ease);

                int b = leg == 0 ? ThighL : ThighR;
                float out_ = leg == 0 ? -1f : 1f;
                float spread = Mathf.Lerp(2.5f, 9f, Mathf.Max(sit, _stoop));
                _bones[b].localRotation = Quaternion.AngleAxis(out_ * spread, Vector3.up)
                    * Quaternion.AngleAxis(-_thighAngle[leg], Vector3.right);
                _bones[b + 1].localRotation = Quaternion.AngleAxis(_kneeAngle[leg], Vector3.right);
                // The foot keeps near level, the toes trailing a little as the leg swings through.
                float shin = _kneeAngle[leg] - _thighAngle[leg];
                _bones[b + 2].localRotation = Quaternion.AngleAxis(-shin * 0.8f, Vector3.right);
            }
        }

        // So that the lower foot is on the ground: the bob of the walk and the dip of a stoop come out of this.
        private float HipHeight(float walk, float sit, float scale)
        {
            float standing = 0f;
            for (int leg = 0; leg < 2; leg++)
            {
                float thigh = _thighAngle[leg] * Mathf.Deg2Rad, shin = (_thighAngle[leg] - _kneeAngle[leg]) * Mathf.Deg2Rad;
                standing = Mathf.Max(standing, HipDrop + Thigh * Mathf.Cos(thigh) + Shin * Mathf.Cos(shin) + AnkleHeight);
            }
            // Running, the body doesn't sink as the legs part: it's in the air then.
            float spring = Mathf.Sin(_phase);
            float flying = Mathf.Max(standing, RunHips + RunSpring * spring * spring);
            standing = Mathf.Lerp(standing, flying, _run * walk * (1f - _stoop));
            return Mathf.Lerp(standing, SeatHeight / scale + SittingHips, sit);
        }

        private void Trunk(float walk, float sit, float slow)
        {
            float breath = Mathf.Sin(_time * 1.7f);
            float sway = Mathf.Sin(_time * 0.55f) * (1f - walk) * (1f - sit);
            bool crate = Loaded;
            float lean = (3f + 9f * _run) * walk + 44f * _stoop + 5f * _browse - (crate ? 6f * (1f - _stoop) : 0f) + 3f * sit;
            float twist = Mathf.Sin(_phase) * walk;

            _bones[Hips].localRotation = Quaternion.AngleAxis(4f * twist, Vector3.up) * Quaternion.AngleAxis(1.2f * sway, Vector3.forward);
            _bones[Spine].localRotation = Quaternion.AngleAxis(-1.2f * sway, Vector3.forward) * Quaternion.AngleAxis(lean * 0.6f + breath * 0.3f, Vector3.right);
            _bones[Chest].localRotation = Quaternion.AngleAxis(-9f * twist, Vector3.up) * Quaternion.AngleAxis(lean * 0.4f - breath * 0.8f, Vector3.right);

            float yaw = 0f, pitch = 22f * _browse;
            if (LookAt.HasValue)
            {
                Vector3 to = Root.InverseTransformPoint(LookAt.Value) - Root.InverseTransformPoint(_bones[Head].position);
                yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
                pitch = -Mathf.Atan2(to.y, new Vector2(to.x, to.z).magnitude) * Mathf.Rad2Deg;
                // Behind them: they don't crane round.
                if (Mathf.Abs(yaw) > 115f) yaw = pitch = 0f;
            }
            else if (walk < 0.2f)
            {
                // Looking about: along the goods, or just idly.
                yaw = (Mathf.Sin(_time * 0.37f) + 0.6f * Mathf.Sin(_time * 0.83f + 1f)) * Mathf.Lerp(16f, 24f, _browse);
            }
            if (Talking) pitch += Mathf.Sin(_time * 5f) * 2.5f;
            _lookYaw = Mathf.Lerp(_lookYaw, Mathf.Clamp(yaw, -LookYawMax, LookYawMax), slow);
            _lookPitch = Mathf.Lerp(_lookPitch, Mathf.Clamp(pitch, -LookPitchMax, LookPitchMax), slow);
            float up = _lookPitch - lean - 14f * _sip;
            _bones[Neck].localRotation = Quaternion.AngleAxis(_lookYaw * 0.4f, Vector3.up) * Quaternion.AngleAxis(up * 0.4f, Vector3.right);
            _bones[Head].localRotation = Quaternion.AngleAxis(_lookYaw * 0.6f, Vector3.up) * Quaternion.AngleAxis(up * 0.6f, Vector3.right);
        }

        private void Arms(float walk, float sit, float ease, float hips, float scale, float dt)
        {
            // How much lower than standing the body is, which lowers what the hands hold.
            float drop = hips - Joints[Hips].y;
            if (Loaded)
            {
                Vector3 at = LoadAt(scale, drop, _stoop);
                // At the ground the crate stays where it is; its owner stands at the right distance.
                _crateEase = Mathf.Min(1f, _crateEase + dt / CrateEaseSeconds);
                _crateAt = Vector3.Lerp(_crateFrom, at, _crateEase);
                Quaternion turn = Quaternion.Slerp(_crateFromTurn, _crateTurn, _crateEase);
                if (_cargo)
                {
                    Quaternion rotation = Root.rotation * turn;
                    _cargo.SetPositionAndRotation(Root.TransformPoint(_crateAt) - rotation * _cargoCentre, rotation);
                }
                else
                {
                    HeldCrate.localPosition = _crateAt;
                    HeldCrate.localRotation = turn;
                    HeldCrate.localScale = Vector3.one / scale;
                }
            }

            for (int side = 0; side < 2; side++)
            {
                float s = side == 0 ? -1f : 1f;
                float want = 0f;
                Vector3 target = _target[side];
                if (Loaded || _stoop > 0.3f)
                {
                    want = 1f;
                    Vector3 box = Loaded ? _crateAt : new Vector3(0f, 0.25f, 0.5f);
                    float across = Loaded ? Mathf.Min(_crateHalf.x / scale + 0.02f, 0.30f) : 0.25f;
                    float low = Loaded ? Mathf.Min(_crateHalf.y / scale * 0.7f, 0.22f) : 0f;
                    float near = Loaded ? Mathf.Min(_crateHalf.z / scale * 0.5f, 0.16f) : 0f;
                    target = new Vector3(s * across, box.y - low, box.z - near - 0.10f);
                }
                else if (side == 1 && Waving)
                {
                    want = 1f;
                    target = new Vector3(0.40f + 0.10f * Mathf.Sin(_time * 9f), 1.74f + drop, 0.16f);
                }
                else if (side == 1 && HeldItem)
                {
                    want = 1f;
                    target = Vector3.Lerp(new Vector3(0.24f, 1.08f + drop, 0.26f), new Vector3(0.10f, 1.46f + drop, 0.20f), _sip);
                }
                else if (_talk > 0.15f && (side == 1 || Mathf.Sin(_time * 0.7f) > 0f))
                {
                    want = _talk;
                    target = new Vector3(s * (0.24f + 0.05f * Mathf.Sin(_time * 2.3f + side)),
                        1.10f + drop + 0.07f * Mathf.Sin(_time * 3.1f + side * 1.7f), 0.28f + 0.05f * Mathf.Sin(_time * 1.9f));
                }
                else if (sit > 0.5f)
                {
                    want = 1f;   // hands on the knees
                    target = new Vector3(s * 0.15f, hips + 0.12f, 0.27f);
                }
                else if (side == 1 && _browse > 0.3f && Mathf.Sin(_time * 0.45f) > 0.55f)
                {
                    want = 1f;   // reaching for something on the counter
                    target = new Vector3(0.18f, 1.02f + drop, 0.42f);
                }
                _reach[side] = Mathf.Lerp(_reach[side], want, ease * 0.7f);
                _target[side] = want > 0f && _reach[side] > 0.05f ? Vector3.Lerp(_target[side], target, Loaded ? 1f : ease) : target;

                // Hanging, swinging against the legs.
                float swing = -Mathf.Sin(_phase + (side == 0 ? 0f : Mathf.PI)) * Mathf.Lerp(24f, 42f, _run) * walk * Mathf.Deg2Rad;
                float bend = (14f + (12f + 55f * _run) * walk) * Mathf.Deg2Rad + Mathf.Max(0f, swing) * 0.5f;
                const float away = 0.16f;
                var upper = new Vector3(s * away, -Mathf.Cos(swing), Mathf.Sin(swing)).normalized;
                var lower = new Vector3(s * away * 0.4f, -Mathf.Cos(swing + bend), Mathf.Sin(swing + bend)).normalized;
                if (_reach[side] > 0.01f)
                {
                    Reach(side, _target[side], out var reachUpper, out var reachLower);
                    upper = Vector3.Slerp(upper, reachUpper, _reach[side]);
                    lower = Vector3.Slerp(lower, reachLower, _reach[side]);
                }
                SetArm(side, upper, lower);
            }

            if (HeldItem)
            {
                // In the palm, held upright, tipped towards the lips for a sip.
                var hand = _bones[HandR];
                Vector3 palm = hand.TransformPoint(new Vector3(0.10f, -0.045f, 0.01f));
                Quaternion upright = Root.rotation * Quaternion.AngleAxis(-55f * _sip, Vector3.right);
                HeldItem.localScale = Vector3.one / scale;
                HeldItem.rotation = upright;
                HeldItem.position = palm - upright * _itemCentre;
            }
        }

        // Where the upper arm and forearm point (chest space) for the wrist to be at a place in the body's space.
        private void Reach(int side, Vector3 target, out Vector3 upper, out Vector3 lower)
        {
            float s = side == 0 ? -1f : 1f;
            Vector3 shoulder = Joints[side == 0 ? ArmL : ArmR] - Joints[Chest];
            Vector3 d = _bones[Chest].InverseTransformPoint(Root.TransformPoint(target)) - shoulder;
            float length = Mathf.Clamp(d.magnitude, 0.15f, UpperArm + LowerArm - 0.01f);
            Vector3 along = d.normalized;
            float a = (UpperArm * UpperArm + length * length - LowerArm * LowerArm) / (2f * length);
            float h = Mathf.Sqrt(Mathf.Max(0f, UpperArm * UpperArm - a * a));
            // Elbows down, a little out and back.
            Vector3 hint = new Vector3(s * 0.45f, -1f, -0.25f);
            Vector3 elbow = along * a + Vector3.ProjectOnPlane(hint, along).normalized * h;
            upper = elbow.normalized;
            lower = (along * length - elbow).normalized;
        }

        // Turns the arm so it points along upper, then lower, the elbow hinging forward.
        private void SetArm(int side, Vector3 upper, Vector3 lower)
        {
            float s = side == 0 ? -1f : 1f;
            Vector3 fold = Vector3.ProjectOnPlane(lower, upper);
            if (fold.sqrMagnitude < 1e-4f)
                fold = Vector3.ProjectOnPlane(Vector3.forward, upper);
            fold.Normalize();
            Vector3 x = upper * s;
            _bones[side == 0 ? ArmL : ArmR].localRotation = Quaternion.LookRotation(fold, Vector3.Cross(fold, x));
            _bones[side == 0 ? ForearmL : ForearmR].localRotation = Quaternion.AngleAxis(-s * Vector3.Angle(upper, lower), Vector3.up);
        }
    }
}
