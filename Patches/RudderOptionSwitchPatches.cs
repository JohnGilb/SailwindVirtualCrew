using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Centres a rudder before the shipyard switches it on or off.
    ///
    /// A helm option (wheel plus rudder) is switched by deactivating and reactivating its objects. Unity rebuilds a
    /// HingeJoint when its object is activated and takes the rudder's pose at that moment as the hinge's zero. A rudder
    /// switched off while deflected therefore comes back with its zero rotated by that deflection, and its spring then
    /// drives it that much further again. Each toggle ratchets the error, until the rudder sits far outside its stops
    /// while the wheel (drawn at 3x the rudder angle) looks straight. Centring the rudder, its spring target and its
    /// wheel before every switch keeps the rebuilt hinge true. This is a game bug, but a crew pilot holding the helm
    /// over in the shipyard made it easy to hit.
    /// </summary>
    [HarmonyPatch]
    internal static class RudderOptionSwitchPatches
    {
        private const string Phase = "RudderFix";

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BoatPart), nameof(BoatPart.SetOptionEnabled))]
        private static void BeforeSetOptionEnabled(BoatPart __instance, int i, bool state)
        {
            var option = __instance?.partOptions != null && i >= 0 && i < __instance.partOptions.Count ? __instance.partOptions[i] : null;
            if (!option)
                return;

            bool changes = option.gameObject.activeSelf != state;
            if (option.childOptions != null)
                foreach (var child in option.childOptions)
                    changes |= child && child.activeSelf != state;
            if (changes)
                CentreRuddersOf(option);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(BoatCustomParts), nameof(BoatCustomParts.ForceEnableOption))]
        private static void BeforeForceEnableOption(BoatCustomParts __instance, int partIndex, int optionIndex)
        {
            var part = __instance?.availableParts != null && partIndex >= 0 && partIndex < __instance.availableParts.Count
                ? __instance.availableParts[partIndex] : null;
            if (part?.partOptions == null)
                return;
            if (part.activeOption >= 0 && part.activeOption < part.partOptions.Count)
                CentreRuddersOf(part.partOptions[part.activeOption]);
            if (optionIndex >= 0 && optionIndex < part.partOptions.Count)
                CentreRuddersOf(part.partOptions[optionIndex]);
        }

        private static void CentreRuddersOf(BoatPartOption option)
        {
            if (!option)
                return;
            foreach (var wheel in option.GetComponentsInChildren<GPButtonSteeringWheel>(true))
                if (wheel.attachedRudder)
                    Centre(wheel.attachedRudder.GetComponent<Rudder>());
            foreach (var rudder in option.GetComponentsInChildren<Rudder>(true))
                Centre(rudder);
            if (option.childOptions != null)
                foreach (var child in option.childOptions)
                    if (child)
                        foreach (var rudder in child.GetComponentsInChildren<Rudder>(true))
                            Centre(rudder);
        }

        /// <summary>
        /// Puts a rudder at its rest angle with its spring aimed there, and the wheels that drive it at zero. Rudders that
        /// have not started yet are still in their authored pose and are left alone.
        /// </summary>
        internal static void Centre(Rudder rudder)
        {
            if (!rudder)
                return;
            var traverse = Traverse.Create(rudder);
            if (traverse.Field("hinge").GetValue<HingeJoint>() == null)
                return; // Start has not run: the authored pose is the rest pose.

            float rest = traverse.Field("angleOffset").GetValue<float>();
            Vector3 euler = rudder.transform.localEulerAngles;
            if (Mathf.Abs(Mathf.DeltaAngle(euler.y, rest)) > 0.01f)
            {
                CrewDebugLog.Debug(Phase, "Centred rudder '" + rudder.name + "' from " + Mathf.DeltaAngle(rest, euler.y).ToString("F1")
                    + " deg before a helm option switch.");
                rudder.transform.localEulerAngles = new Vector3(euler.x, rest, euler.z);
            }

            var body = rudder.GetComponent<Rigidbody>();
            if (body && rudder.gameObject.activeInHierarchy)
            {
                body.rotation = rudder.transform.rotation;
                body.angularVelocity = Vector3.zero;
            }

            var hinge = rudder.GetComponent<HingeJoint>();
            if (hinge)
            {
                JointSpring spring = hinge.spring;
                spring.targetPosition = 0f;
                hinge.spring = spring;
            }

            var boat = rudder.shipRigidbody ? rudder.shipRigidbody.transform : rudder.transform.root;
            foreach (var wheel in boat.GetComponentsInChildren<GPButtonSteeringWheel>(true))
                if (wheel.attachedRudder == hinge)
                    wheel.currentInput = 0f;
        }
    }
}
