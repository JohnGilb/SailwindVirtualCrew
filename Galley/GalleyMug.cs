using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the Captain points at on a mug the steward holds out: lights up like any item, and a click drinks it
    /// (<see cref="GalleyMug"/>). Lives on a copy of the mug's own mesh, since the item copy keeps a disabled ShipItem
    /// the pointer would find first.
    /// </summary>
    internal sealed class GalleyMugPointer : GoPointerButton
    {
        internal GalleyMug Mug;

        public override void OnActivate(GoPointer activatingPointer)
        {
            Mug?.Clicked(activatingPointer);
        }
    }

    /// <summary>
    /// What the steward holds out to the Captain (docs/Galley.md): a visual copy of a real mug, cup or soup pot aboard,
    /// or the real food item being served. Held out, it can be clicked; then it rises to the Captain's lips and is
    /// taken sip by sip (or in a bite) as the <see cref="GalleyPortion"/> gives it, and goes back to the steward's
    /// hands. It follows the camera rather than being parented to it, so a real item stays where the game expects it.
    /// </summary>
    internal sealed class GalleyMug
    {
        private const string Phase = "Galley";
        private const float HoldAhead = 0.42f;
        private const float HoldHeight = 1.05f;
        private const float RiseSeconds = 0.45f;
        private const float ToLipsSeconds = 0.4f;
        private const float SipSeconds = 0.75f;
        private const float BackSeconds = 0.45f;
        // Before the Captain's face, in the camera's frame: held, then at the lips (a drink tipped up). Bigger things are
        // held further off.
        private static readonly Vector3 HeldLocal = new Vector3(0.1f, -0.22f, 0.42f);
        private static readonly Vector3 LipsLocal = new Vector3(0f, -0.1f, 0.16f);
        private const float LipsTilt = -60f;
        private const float BiteTilt = -15f;

        private enum State { InHand, ToCaptain, ToLips, Sipping, Lowering, Back }

        private readonly GalleyTask _task;
        private readonly GameObject _copy;
        private readonly ShipItem _item;
        // The real item served (food), carried by the task; not a copy of ours.
        private readonly bool _real;
        private readonly float _size;
        private Renderer _bodyRenderer;
        private GameObject _pointerObject;
        private GalleyMugPointer _pointer;
        private State _state = State.InHand;
        private float _stateStart;
        private Vector3 _fromPosition;
        private Quaternion _fromRotation;
        private float _nextSip;

        private GalleyMug(GalleyTask task, GameObject copy, bool real)
        {
            _task = task;
            _copy = copy;
            _real = real;
            _item = copy.GetComponent<ShipItem>();
            var renderer = copy.GetComponentInChildren<Renderer>();
            _size = renderer ? Mathf.Clamp(renderer.bounds.extents.magnitude, 0.05f, 0.5f) : 0.08f;
        }

        /// <summary>A copy of <paramref name="real"/> (a mug, a pot) in the steward's hands, or null.</summary>
        internal static GalleyMug Create(GalleyTask task, ShipItem real) =>
            Create(task, (real ? CrewTemporaryItems.PrefabFor(real) : null) ?? CrewTemporaryItems.FindCupPrefab(), "galley_mug");

        /// <summary>A copy of <paramref name="prefab"/> (a cup) in the steward's hands, or null.</summary>
        internal static GalleyMug Create(GalleyTask task, GameObject prefab, string label)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!prefab || !boat || !task.TryGetCrewPose(out var position, out var rotation))
                return null;
            var copy = CrewTemporaryItems.Spawn(prefab, boat, position + rotation * Vector3.forward * HoldAhead + Vector3.up * HoldHeight,
                Flat(rotation), label);
            return copy ? new GalleyMug(task, copy, real: false) : null;
        }

        /// <summary>The real item the steward carries (a food item), to be held out and eaten.</summary>
        internal static GalleyMug Wrap(GalleyTask task, ShipItem carried) =>
            carried ? new GalleyMug(task, carried.gameObject, real: true) : null;

        internal bool Offering => _pointerObject && _pointerObject.activeSelf && _state == State.InHand;
        internal bool Drinking => _state != State.InHand;
        /// <summary>The Captain took it all (set when the hands are empty again, or the mug is back with the steward).</summary>
        internal bool Drunk { get; private set; }

        internal void Destroy()
        {
            if (_state != State.InHand && _state != State.Back)
                CrewDebugLog.Debug(Phase, "taken away mid-drink");
            if (_pointerObject)
                Object.Destroy(_pointerObject);
            if (_real)
            {
                if (_bodyRenderer)
                    _bodyRenderer.enabled = true;
                _task.CarriedOffered = false;
                return;
            }
            CrewTemporaryItems.Destroy(_copy);
        }

        // ---------------------------------------------------------------- offering

        /// <summary>Held out (lit when looked at, clickable) or just carried.</summary>
        internal void Offer(bool on)
        {
            if (on && !_pointerObject)
                BuildPointer();
            if (_pointerObject)
                _pointerObject.SetActive(on);
            SetOwnRenderers(!on || !_pointerObject);
        }

        // The pointer and its outline need a renderer and a collider on one object with no ShipItem: a copy of the
        // item's body mesh (the one on the item itself, not the liquid inside), shown in place of it while held out.
        private void BuildPointer()
        {
            if (!_copy)
                return;
            MeshFilter source = _copy.GetComponent<MeshFilter>();
            if (source == null || !source.sharedMesh)
            {
                // No mesh on the item itself: the bulkiest one under it (by volume, so a flat liquid disc loses).
                foreach (var filter in _copy.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (!filter.sharedMesh || !filter.GetComponent<MeshRenderer>())
                        continue;
                    if (source == null || !source.sharedMesh || Volume(filter.sharedMesh.bounds) > Volume(source.sharedMesh.bounds))
                        source = filter;
                }
            }
            if (source == null || !source.sharedMesh || !source.GetComponent<MeshRenderer>())
            {
                CrewDebugLog.Warn(Phase, "'" + _copy.name + "' has no mesh to point at");
                return;
            }

            _pointerObject = new GameObject("VC_GalleyMugPointer");
            _pointerObject.layer = 0;
            _pointerObject.transform.SetParent(source.transform, false);
            var filterCopy = _pointerObject.AddComponent<MeshFilter>();
            filterCopy.sharedMesh = source.sharedMesh;
            var rendererCopy = _pointerObject.AddComponent<MeshRenderer>();
            rendererCopy.sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;
            var box = _pointerObject.AddComponent<BoxCollider>();
            Bounds bounds = source.sharedMesh.bounds;
            box.center = bounds.center;
            // Larger than the thing itself, so it's easy to click in a hand that sways.
            Vector3 size = bounds.size * 1.4f;
            box.size = new Vector3(Mathf.Max(size.x, 0.15f), Mathf.Max(size.y, 0.15f), Mathf.Max(size.z, 0.15f));
            _bodyRenderer = source.GetComponent<MeshRenderer>();
            // The item's own Rigidbody has detectCollisions off, which hides every collider under it from raycasts;
            // a kinematic body of the pointer's own makes it a separate body the Captain's look can hit. A trigger,
            // so it never shoves anything on deck (raycasts still hit triggers here).
            box.isTrigger = true;
            var body = _pointerObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.detectCollisions = true;
            _pointer = _pointerObject.AddComponent<GalleyMugPointer>();
            _pointer.Mug = this;
            string name = _task.DrinkName;
            bool drink = _task.Portion == null || _task.Portion.IsDrink;
            _pointer.lookText = (drink ? "drink " : "eat ") + name;
            _pointer.description = name;
        }

        // Only the body is swapped for the pointer's copy of it; the liquid and the rest stay as they are.
        private void SetOwnRenderers(bool on)
        {
            if (_bodyRenderer)
                _bodyRenderer.enabled = on;
        }

        private static float Volume(Bounds b) => Mathf.Max(b.size.x, 0.01f) * Mathf.Max(b.size.y, 0.01f) * Mathf.Max(b.size.z, 0.01f);

        internal void Clicked(GoPointer pointer)
        {
            if (!Offering)
                return;
            if (pointer != null && pointer.GetHeldItem() != null)
            {
                NotificationUi.instance?.ShowNotification("Your hands are full");
                return;
            }
            if (!Camera.main)
                return;

            Offer(false);
            if (_real)
                _task.CarriedOffered = true;
            Begin(State.ToCaptain, cameraFrame: true);
            CrewDebugLog.Debug(Phase, "the Captain takes the " + _task.DrinkName);
        }

        // ---------------------------------------------------------------- each frame

        internal void Frame(GalleyTask t)
        {
            if (!_copy)
            {
                // Eaten (the food item is gone): the Captain's hands are empty.
                if (_state != State.InHand)
                {
                    _state = State.InHand;
                    Drunk = true;
                    t.CarriedOffered = false;
                }
                return;
            }
            var cam = Camera.main;
            switch (_state)
            {
                case State.InHand:
                    // Paused, the body doesn't tick, so it wouldn't put the item back in its hand after this moved it:
                    // leave it where the last unpaused frame left it. A real item is carried by the task itself.
                    if (PlayClock.Paused || _real)
                        break;
                    if (t.TryGetCrewPose(out var position, out var rotation))
                    {
                        Quaternion facing = Flat(rotation);
                        Place(position + facing * Vector3.forward * HoldAhead + Vector3.up * HoldHeight, facing);
                        CrewNavigationCoordinator.Instance.HoldItemThisFrame(t, _item);
                    }
                    break;
                case State.ToCaptain:
                    MoveInView(cam, Held, Quaternion.identity, RiseSeconds, State.ToLips);
                    break;
                case State.ToLips:
                    MoveInView(cam, Lips, Quaternion.Euler(Tilt, 0f, 0f), ToLipsSeconds, State.Sipping);
                    if (_state == State.Sipping)
                        _nextSip = Time.time;
                    break;
                case State.Sipping:
                    HoldInView(cam, Lips, Quaternion.Euler(Tilt, 0f, 0f));
                    if (Time.time >= _nextSip)
                    {
                        var portion = _task.Portion;
                        if (portion == null || portion.SipsLeft <= 0)
                        {
                            Begin(State.Lowering, cameraFrame: true);
                            break;
                        }
                        portion.Sip();
                        _nextSip = Time.time + SipSeconds;
                    }
                    break;
                case State.Lowering:
                    MoveInView(cam, Held, Quaternion.identity, ToLipsSeconds, State.Back);
                    if (_state == State.Back)
                        Begin(State.Back, cameraFrame: false);
                    break;
                case State.Back:
                    if (PlayClock.Paused)
                        break;
                    if (t.TryGetCrewPose(out var crewPosition, out var crewRotation))
                    {
                        Quaternion facing = Flat(crewRotation);
                        Vector3 hand = crewPosition + facing * Vector3.forward * HoldAhead + Vector3.up * HoldHeight;
                        float k = Ease((Time.time - _stateStart) / BackSeconds);
                        Place(Vector3.Lerp(_fromPosition, hand, k), Quaternion.Slerp(_fromRotation, facing, k));
                        if (k < 1f)
                            break;
                    }
                    _state = State.InHand;
                    t.CarriedOffered = false;
                    Drunk = _task.Portion == null || _task.Portion.SipsLeft <= 0;
                    break;
            }
        }

        private Vector3 Held => HeldLocal + new Vector3(0f, 0f, _size);
        private Vector3 Lips => LipsLocal + new Vector3(0f, -_size * 0.3f, _size);
        private float Tilt => _task.Portion != null && !_task.Portion.IsDrink ? BiteTilt : LipsTilt;

        private void Place(Vector3 position, Quaternion rotation)
        {
            if (_real)
                _task.MoveCarried(position, rotation);
            else
                _copy.transform.SetPositionAndRotation(position, rotation);
        }

        // From where it is now: in the camera's frame (rising to the Captain) or the world's (back to the steward).
        private void Begin(State state, bool cameraFrame)
        {
            _state = state;
            _stateStart = Time.time;
            var cam = Camera.main;
            if (cameraFrame && cam)
            {
                _fromPosition = cam.transform.InverseTransformPoint(_copy.transform.position);
                _fromRotation = Quaternion.Inverse(cam.transform.rotation) * _copy.transform.rotation;
            }
            else
            {
                _fromPosition = _copy.transform.position;
                _fromRotation = _copy.transform.rotation;
            }
        }

        private void MoveInView(Camera cam, Vector3 to, Quaternion toRotation, float seconds, State next)
        {
            if (!cam)
                return;
            float k = Ease((Time.time - _stateStart) / seconds);
            HoldInView(cam, Vector3.Lerp(_fromPosition, to, k), Quaternion.Slerp(_fromRotation, toRotation, k));
            if (k >= 1f)
                Begin(next, cameraFrame: true);
        }

        private void HoldInView(Camera cam, Vector3 local, Quaternion localRotation)
        {
            if (cam)
                Place(cam.transform.TransformPoint(local), cam.transform.rotation * localRotation);
        }

        private static float Ease(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static Quaternion Flat(Quaternion rotation)
        {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            return forward.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(forward.normalized, Vector3.up) : Quaternion.identity;
        }
    }

    /// <summary>Where the Captain stands, and where the steward stands to serve them.</summary>
    internal static class GalleyServing
    {
        private const float ServeDistance = 0.95f;
        private const float MaxProjection = 0.6f;
        // In front first, then either side, then behind.
        private static readonly float[] Angles = { 0f, 40f, -40f, 80f, -80f, 130f, -130f, 180f };

        internal static bool TryGetCaptainFeet(out Vector3 feet)
        {
            feet = Vector3.zero;
            if (Refs.observerMirror == null)
                return false;
            feet = Refs.observerMirror.transform.position;
            return true;
        }

        /// <summary>A spot on deck just in front of the Captain, facing them (boat-local).</summary>
        internal static bool TryGetServePose(out Vector3 local, out Quaternion localRotation, out Vector3 feet)
        {
            local = Vector3.zero;
            localRotation = Quaternion.identity;
            var context = CrewBoatContextResolver.Resolve();
            var cam = Camera.main;
            if (!TryGetCaptainFeet(out feet) || context == null || !context.WorldBoat || !cam)
                return false;

            Transform boat = context.WorldBoat;
            Vector3 look = cam.transform.forward;
            look.y = 0f;
            if (look.sqrMagnitude < 0.001f)
                look = Refs.observerMirror.transform.forward;
            look.Normalize();

            bool found = false;
            foreach (float angle in Angles)
            {
                Vector3 world = feet + Quaternion.AngleAxis(angle, Vector3.up) * look * ServeDistance;
                Vector3 candidate = boat.InverseTransformPoint(world);
                if (CrewNavigationCoordinator.Instance.TryProjectLocalToNavMeshQuiet(candidate, MaxProjection, out var projected))
                {
                    local = projected;
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                local = boat.InverseTransformPoint(feet + look * ServeDistance);
                if (CrewNavigationCoordinator.Instance.TryProjectLocalToNavMesh(local, out var projected))
                    local = projected;
            }

            Vector3 toward = boat.InverseTransformPoint(feet) - local;
            toward.y = 0f;
            localRotation = toward.sqrMagnitude > 0.001f ? Quaternion.LookRotation(toward.normalized, Vector3.up) : Quaternion.identity;
            return true;
        }
    }
}
