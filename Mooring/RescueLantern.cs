using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The lit lantern on a man-overboard line thrown in the dark, so the Captain can find the loop. Only a visual copy
    /// (<see cref="CrewTemporaryItems"/>): it burns no fuel, can't be picked up and is never saved. It is tied a little
    /// way up the line from the loop, so it's neither in the way of the click nor in the Captain's face when they hold on,
    /// and rides the water upright: it isn't parented to the rope, which the game turns to face its cleat every frame.
    /// </summary>
    internal sealed class RescueLantern : MonoBehaviour
    {
        private const string Phase = "Rescue";
        private const float DuskHour = 18f;
        private const float DawnHour = 6f;
        // The line is thrown right to the Captain: any nearer the loop, the lantern lands in their face.
        private const float UpTheLine = 1.5f;
        /// <summary>How deep the lantern's base sits in the water.</summary>
        private const float Draught = 0.04f;
        private const float SwayDegrees = 6f;

        private static readonly AccessTools.FieldRef<ShipItemLight, Light> Lamp =
            AccessTools.FieldRefAccess<ShipItemLight, Light>("light");
        private static readonly AccessTools.FieldRef<ShipItemLight, Renderer> Paper =
            AccessTools.FieldRefAccess<ShipItemLight, Renderer>("paperRenderer");
        private static readonly AccessTools.FieldRef<ShipItemLight, ParticleSystem> Flame =
            AccessTools.FieldRefAccess<ShipItemLight, ParticleSystem>("particles");

        private readonly WaveSampler _waves = new WaveSampler();
        private PickupableBoatMooringRope _rope;
        private bool _stowing;
        // From the copy's origin to the top and the bottom of its model.
        private float _top;
        private float _bottom;

        /// <summary>After 6 in the evening or before 6 in the morning, local time.</summary>
        internal static bool IsDark => Sun.sun && (Sun.sun.localTime > DuskHour || Sun.sun.localTime < DawnHour);

        /// <summary>A lit lantern on this line, or null when there's no lantern to copy.</summary>
        internal static RescueLantern TieTo(PickupableBoatMooringRope rope)
        {
            var prefab = FindPrefab();
            if (!rope || !prefab || !Refs.shiftingWorld)
                return null;
            var copy = CrewTemporaryItems.Spawn(prefab, Refs.shiftingWorld, rope.transform.position, Quaternion.identity, "RescueLantern");
            if (!copy)
                return null;

            LightUp(copy.GetComponent<ShipItemLight>());
            var lantern = copy.AddComponent<RescueLantern>();
            lantern._rope = rope;
            lantern.MeasureModel();
            lantern.Place();
            CrewDebugLog.Debug(Phase, "A lit lantern on the line ('" + prefab.name + "', local time "
                + Sun.sun.localTime.ToString("0.0") + ")");
            return lantern;
        }

        /// <summary>The line is on its way back to its cleat: the lantern goes with it, and is gone once it's there.</summary>
        internal void StowWithLine() => _stowing = true;

        internal void Remove() => CrewTemporaryItems.Destroy(gameObject);

        // An oil lantern rather than a paper one, which has no business in the sea; the game's own come first.
        private static GameObject FindPrefab()
        {
            var directory = PrefabsDirectory.instance ? PrefabsDirectory.instance.directory : null;
            if (directory == null)
                return null;
            return directory
                .Where(p => p)
                .Select(p => p.GetComponent<ShipItemLight>())
                .Where(l => l && Lamp(l))
                .OrderBy(l => Paper(l) ? 1 : 0)
                .ThenBy(l => l.usesOil ? 0 : 1)
                .FirstOrDefault()?.gameObject;
        }

        // The copy's own script never runs, so what its SetLight would switch on is switched on here. A paper lantern's
        // prefab already has its lit paper.
        private static void LightUp(ShipItemLight item)
        {
            var lamp = Lamp(item);
            lamp.enabled = true;
            lamp.shadows = LightShadows.None;
            var flame = Flame(item);
            if (!flame)
                return;
            var emission = flame.emission;
            emission.enabled = true;
            flame.Play();
        }

        private void MeasureModel()
        {
            float origin = transform.position.y;
            _top = 0f;
            _bottom = 0f;
            foreach (var model in GetComponentsInChildren<MeshRenderer>())
            {
                if (!model.enabled)
                    continue;
                _top = Mathf.Max(_top, model.bounds.max.y - origin);
                _bottom = Mathf.Min(_bottom, model.bounds.min.y - origin);
            }
        }

        private void LateUpdate()
        {
            if (!_rope || (_stowing && _rope.IsAtInitialPos()))
            {
                Remove();
                return;
            }
            Place();
        }

        /// <summary>Hanging from the line near the loop, or afloat where the line lies in the water.</summary>
        private void Place()
        {
            Vector3 loop = _rope.transform.position;
            Vector3 line = MooringLocator.GetRopeAnchorWorld(_rope) - loop;
            Vector3 tie = loop + Vector3.ClampMagnitude(line, UpTheLine);
            float afloat = _waves.Height(tie) - Draught - _bottom;
            tie.y = Mathf.Max(tie.y - _top, afloat);
            transform.SetPositionAndRotation(tie, Quaternion.Euler(
                Mathf.Sin(Time.time * 1.7f) * SwayDegrees, 0f, Mathf.Sin(Time.time * 1.3f + 1f) * SwayDegrees));
        }
    }
}
