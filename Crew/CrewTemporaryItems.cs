using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>Marks a visual-only item copy made for a crewman to hold. See <see cref="CrewTemporaryItems"/>.</summary>
    internal sealed class CrewTemporaryItemMarker : MonoBehaviour
    {
    }

    /// <summary>
    /// Visual-only copies of game items for crew to hold: a lookout's spyglass, a swabber's broom, a steward's cup,
    /// a navigator's instrument. Each is a copy of the item's prefab with every script removed except the ShipItem
    /// itself, which stays (disabled) so the Player Model mod recognises the item and poses the hands for it.
    ///
    /// The copy is made under an inactive holder so nothing on it wakes up, stripped, and only then parented into
    /// the scene. ShipItem.Awake, which would register physics and save hooks, is skipped for marked copies (see
    /// TemporaryItemPatches). Copies have no SaveablePrefab, so they are never saved, and our own item scans skip
    /// them via <see cref="IsTemporary"/>.
    /// </summary>
    internal static class CrewTemporaryItems
    {
        private const string Phase = "CrewItems";
        private const string NamePrefix = "VC_TempItem_";

        private static GameObject _holder;
        private static readonly Dictionary<int, SaveablePrefab> _standInSaveables = new Dictionary<int, SaveablePrefab>();

        internal static bool IsTemporary(Component component)
        {
            return component && component.GetComponent<CrewTemporaryItemMarker>() != null;
        }

        /// <summary>The prefab an item was spawned from, so a copy matches its type and quality exactly.</summary>
        internal static GameObject PrefabFor(ShipItem item)
        {
            if (!item)
                return null;

            var saveable = item.GetComponent<SaveablePrefab>();
            var directory = PrefabsDirectory.instance != null ? PrefabsDirectory.instance.directory : null;
            if (saveable == null || directory == null || saveable.prefabIndex < 0 || saveable.prefabIndex >= directory.Length)
                return null;

            return directory[saveable.prefabIndex];
        }

        /// <summary>The smallest cup-sized bottle prefab (the game calls capacity under 5 a mug).</summary>
        internal static GameObject FindCupPrefab()
        {
            GameObject best = null;
            float bestCapacity = float.MaxValue;
            foreach (var prefab in Directory())
            {
                var bottle = prefab ? prefab.GetComponent<ShipItemBottle>() : null;
                if (bottle == null)
                    continue;

                float capacity = bottle.GetCapacity();
                if (capacity < 5f && capacity < bestCapacity)
                {
                    best = prefab;
                    bestCapacity = capacity;
                }
            }
            return best;
        }

        internal static GameObject FindOakumPrefab()
        {
            foreach (var prefab in Directory())
            {
                if (prefab && prefab.GetComponent<ShipItemOakum>() != null)
                    return prefab;
            }
            return null;
        }

        internal static GameObject FindBroomPrefab()
        {
            foreach (var prefab in Directory())
            {
                if (prefab && prefab.GetComponent<ShipItemBroom>() != null)
                    return prefab;
            }
            return null;
        }

        /// <summary>
        /// Make a visual-only copy of <paramref name="prefab"/> under <paramref name="parent"/> at the given pose.
        /// Returns null if the copy could not be made.
        /// </summary>
        internal static GameObject Spawn(GameObject prefab, Transform parent, Vector3 position, Quaternion rotation, string label)
        {
            if (!prefab || !parent)
                return null;

            GameObject copy = null;
            try
            {
                copy = Object.Instantiate(prefab, GetHolder(), false);
                copy.name = NamePrefix + label;
                copy.AddComponent<CrewTemporaryItemMarker>();
                Strip(copy);
                AttachStandInBody(copy, label);
                LinkStandInSaveable(copy, prefab);

                // The holder sits at the origin with no rotation or scale, so the copy keeps the prefab's own
                // scale, which is the size the game spawns the item at.
                copy.transform.SetParent(parent, true);
                copy.transform.SetPositionAndRotation(position, rotation);
                // A mod's prefab is often kept inactive so the template itself stays hidden; the copy is shown.
                if (!copy.activeSelf)
                    copy.SetActive(true);
                return copy;
            }
            catch (System.Exception e)
            {
                CrewDebugLog.Warn(Phase, "Could not create temporary '" + label + "' from '" + prefab.name + "': " + e.Message);
                if (copy)
                    Object.Destroy(copy);
                return null;
            }
        }

        internal static void Destroy(GameObject copy)
        {
            if (copy)
                Object.Destroy(copy);
        }

        private static GameObject[] Directory()
        {
            var directory = PrefabsDirectory.instance != null ? PrefabsDirectory.instance.directory : null;
            return directory ?? new GameObject[0];
        }

        private static Transform GetHolder()
        {
            if (!_holder)
            {
                _holder = new GameObject("VC_TempItemHolder");
                _holder.SetActive(false);
            }
            return _holder.transform;
        }

        // Runs while the copy is still inactive: nothing here has woken up yet.
        private static void Strip(GameObject copy)
        {
            foreach (var behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour == null || behaviour is CrewTemporaryItemMarker)
                    continue;

                // The item class is what the Player Model mod reads to pick a grip. The broom's Cleaner is kept for
                // its sweeping frame, which the hands follow. Both stay disabled, so they never update.
                if (behaviour is ShipItem || behaviour is Cleaner)
                {
                    behaviour.enabled = false;
                    continue;
                }

                behaviour.enabled = false;
                Object.DestroyImmediate(behaviour);
            }

            // ShipItem requires a collider and a rigidbody, so they are switched off rather than removed. They are
            // also made triggers, as ShipItem.Awake would have, in case a mod switches one back on.
            foreach (var collider in copy.GetComponentsInChildren<Collider>(true))
            {
                if (!(collider is MeshCollider mesh) || mesh.convex)
                    collider.isTrigger = true;
                collider.enabled = false;
            }

            foreach (var body in copy.GetComponentsInChildren<Rigidbody>(true))
            {
                body.isKinematic = true;
                body.useGravity = false;
                body.detectCollisions = false;
            }

            // A spyglass carries its own zoom camera.
            foreach (var camera in copy.GetComponentsInChildren<Camera>(true))
                camera.enabled = false;

            foreach (var listener in copy.GetComponentsInChildren<AudioListener>(true))
                Object.DestroyImmediate(listener);

            foreach (var audio in copy.GetComponentsInChildren<AudioSource>(true))
            {
                audio.playOnAwake = false;
                audio.enabled = false;
            }

            foreach (var particles in copy.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = particles.main;
                main.playOnAwake = false;
                var emission = particles.emission;
                emission.enabled = false;
            }

            var broom = copy.GetComponent<ShipItemBroom>();
            if (broom != null)
                ShowHeldBroom(broom);
        }

        /// <summary>
        /// A real item's physics lives on a separate ItemRigidbody object that ShipItem.Awake creates, and code that
        /// walks a boat's items reaches it without checking: FreezeItem hides it, and mods that freeze items while
        /// the player sleeps (BetterDrag) unfreeze them through GetItemRigidbody. A copy skips Awake, so it gets an
        /// inert stand-in instead: a child object holding a disabled ItemRigidbody. Its Start never runs, so no
        /// physics body is made, and freezing or unfreezing it only toggles an empty object.
        /// </summary>
        private static void AttachStandInBody(GameObject copy, string label)
        {
            var standIn = new GameObject(NamePrefix + label + "_Body");
            standIn.transform.SetParent(copy.transform, false);
            var body = standIn.AddComponent<ItemRigidbody>();
            body.enabled = false;

            var item = copy.GetComponent<ShipItem>();
            if (item == null)
                return;

            body.RegisterItem(item);
            item.itemRigidbodyC = body;
            Traverse.Create(item).Field("itemRigidbody").SetValue(standIn.transform);
        }

        /// <summary>
        /// ShipItem.GetPrefabIndex reads the saveable that Awake would have cached, without checking it, and other
        /// mods' patches on ShipItem.Awake call it on every item (Kemy's Furniture sets prices this way). The copy has
        /// no SaveablePrefab of its own, so that it is never saved. It borrows one from a dormant clone of the prefab
        /// kept under the inactive holder, which never wakes or registers to save. The prefab's own is not used, as
        /// anything the game wrote to it would carry over to every item spawned later.
        /// </summary>
        private static void LinkStandInSaveable(GameObject copy, GameObject prefab)
        {
            var item = copy.GetComponent<ShipItem>();
            var source = PrefabFor(prefab.GetComponent<ShipItem>());
            if (item == null || source == null)
                return;

            int index = source.GetComponent<SaveablePrefab>().prefabIndex;
            if (!_standInSaveables.TryGetValue(index, out var saveable) || !saveable)
            {
                var dormant = Object.Instantiate(source, GetHolder(), false);
                dormant.name = NamePrefix + "Saveable_" + index;
                saveable = dormant.GetComponent<SaveablePrefab>();
                _standInSaveables[index] = saveable;
            }
            Traverse.Create(item).Field("saveable").SetValue(saveable);
        }

        // The Cleaner shows the bending skinned broom while held and a static one otherwise. It is disabled on the
        // copy, so pick the held look once.
        private static void ShowHeldBroom(ShipItemBroom broom)
        {
            var cleaner = Traverse.Create(broom).Field("cleaner").GetValue<Cleaner>();
            if (cleaner == null)
                return;

            var traverse = Traverse.Create(cleaner);
            var staticBroom = traverse.Field("staticBroom").GetValue<Renderer>();
            var skinnedBroom = traverse.Field("skinnedBroom").GetValue<Renderer>();
            if (staticBroom != null && skinnedBroom != null)
            {
                staticBroom.enabled = false;
                skinnedBroom.enabled = true;
            }
        }
    }

    /// <summary>A temporary item a crewman is holding, bound to the task it was made for.</summary>
    internal sealed class CrewHeldProp
    {
        private const float SweepFlipSeconds = 0.55f;
        private const float SweepLerpRate = 5f;
        private const float SweepMinSpeed = 0.25f;

        private readonly Collider[] _colliders;
        private readonly Transform _sweepFrame;
        private readonly float _sweepRotation;
        private readonly float _sweepOffset;
        private float _sweepTarget;
        private float _nextSweepFlip;

        internal GameObject Object { get; }
        internal object Task { get; }
        /// <summary>How far a cup or bottle is raised to the lips, 0 (held) to 1 (drinking): see ICrewBodyAnimator.SetHeldItem.</summary>
        internal float Sip { get; set; }
        internal Transform Transform => Object ? Object.transform : null;

        // The game's oar: 2.3 m long with the blade at the bottom. The Player Model mod puts the hands at 0.3 and 0.7
        // up its shaft and leaves the oar itself where we have it, so we move the oar and the hands follow.
        private const float OarGripHeight = 0.5f;
        private const float OarReadySeconds = 0.6f;
        private const float OarDownAngle = 55f;
        private const float OarSweepAngle = 30f;
        private const float OarReachAngle = 14f;
        private const float OarLiftAngle = 25f;

        private float _oarReady;
        private Vector3 _oarTravel;
        private float _oarSweep;
        private float _oarLift;

        /// <summary>An oar, placed by <see cref="TickOar"/> rather than by the body.</summary>
        internal bool IsOar { get; }

        private CrewHeldProp(GameObject copy, object task)
        {
            IsOar = copy.GetComponent<ShipItemOar>() != null;
            Object = copy;
            Task = task;
            _colliders = copy.GetComponentsInChildren<Collider>(true);

            var broom = copy.GetComponent<ShipItemBroom>();
            var cleaner = broom != null ? Traverse.Create(broom).Field("cleaner").GetValue<Cleaner>() : null;
            if (cleaner != null)
            {
                _sweepFrame = cleaner.transform.parent;
                _sweepRotation = Traverse.Create(cleaner).Field("sidesweepRot").GetValue<float>();
                _sweepOffset = Traverse.Create(cleaner).Field("sidesweepMov").GetValue<float>();
            }
        }

        internal static CrewHeldProp Create(GameObject prefab, object task, Transform parent, Vector3 position, Quaternion rotation, string label)
        {
            var copy = CrewTemporaryItems.Spawn(prefab, parent, position, rotation, label);
            return copy ? new CrewHeldProp(copy, task) : null;
        }

        /// <summary>
        /// Switch the copy's colliders back off if anything turned them on. Mods that unfreeze a boat's items
        /// re-enable each item's collider, and a live collider on a held prop would block the player's pointer.
        /// </summary>
        internal void KeepCollidersOff()
        {
            foreach (var collider in _colliders)
            {
                if (collider && collider.enabled)
                    collider.enabled = false;
            }
        }

        /// <summary>
        /// A broom sweeps side to side while its holder walks, the way the game's Cleaner sweeps on each click, and
        /// settles back to centre when they stop. The Player Model mod moves the hands with the sweeping frame.
        /// </summary>
        internal void TickSweep(float speedMps, float deltaTime)
        {
            if (_sweepFrame == null)
                return;

            if (speedMps < SweepMinSpeed)
            {
                _sweepTarget = 0f;
            }
            else if (Time.time >= _nextSweepFlip)
            {
                _sweepTarget = _sweepTarget > 0f ? -1f : 1f;
                _nextSweepFlip = Time.time + SweepFlipSeconds;
            }

            float t = deltaTime * SweepLerpRate;
            _sweepFrame.localRotation = Quaternion.Slerp(_sweepFrame.localRotation, Quaternion.Euler(0f, 0f, _sweepTarget * _sweepRotation), t);
            _sweepFrame.localPosition = Vector3.Lerp(_sweepFrame.localPosition, new Vector3(_sweepTarget * _sweepOffset, 0f, 0f), t);
        }

        /// <summary>
        /// Row with the oar: the blade moves along <paramref name="travelWorld"/> as <paramref name="sweep"/> goes from
        /// -1 to 1 and comes out of the water with <paramref name="lift"/> (see OarStroke). Zero travel holds it upright.
        /// </summary>
        internal void SetOarStroke(Vector3 travelWorld, float sweep, float lift)
        {
            _oarTravel = travelWorld;
            _oarSweep = sweep;
            _oarLift = lift;
        }

        /// <summary>Places the oar for a holder standing at <paramref name="root"/>. Call before the body is posed.</summary>
        internal void TickOar(Transform root, float deltaTime)
        {
            bool rowing = _oarTravel.sqrMagnitude > 0.001f;
            _oarReady = Mathf.MoveTowards(_oarReady, rowing ? 1f : 0f, deltaTime / OarReadySeconds);

            // In the holder's own frame: x to their right, y up, z ahead.
            Vector3 grip = new Vector3(0.05f, 1.15f, 0.32f);
            Quaternion pose = OarRotation(Vector3.up, Vector3.right);
            if (_oarReady > 0f)
            {
                Vector3 travel = root.InverseTransformDirection(_oarTravel);
                // Across the holder the blade swings from side to side; toward or away from them it reaches out and in.
                float yaw = travel.x * _oarSweep * OarSweepAngle;
                float down = OarDownAngle - travel.z * _oarSweep * OarReachAngle - _oarLift * OarLiftAngle;
                Quaternion swing = Quaternion.Euler(down, yaw, 0f);
                float ready = Mathf.SmoothStep(0f, 1f, _oarReady);
                grip = Vector3.Lerp(grip, new Vector3(0f, 1.14f, 0.27f), ready);
                pose = Quaternion.Slerp(pose, OarRotation(swing * Vector3.forward, swing * Vector3.right), ready);
            }

            Vector3 origin = grip - pose * new Vector3(0f, OarGripHeight, 0f);
            Transform.SetPositionAndRotation(root.TransformPoint(origin), root.rotation * pose);
        }

        // The oar's blade is at its bottom (-y) and flat across z.
        private static Quaternion OarRotation(Vector3 bladeDirection, Vector3 bladeFace) =>
            Quaternion.LookRotation(bladeFace, -bladeDirection);

        internal void Destroy()
        {
            CrewTemporaryItems.Destroy(Object);
        }
    }
}
