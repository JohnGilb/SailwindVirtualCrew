using UnityEngine;

namespace SailwindVirtualCrew
{
    internal static class WindAngleUtils
    {
        public static bool TryGetApparentWindAngle(out float angle)
        {
            angle = 0f;
            Transform boat = GetSailInfoBoatTransform();
            if (boat == null)
                return false;

            if (!TryGetSailInfoApparentWind(out Vector3 apparentWind))
                return false;

            angle = Vector3.SignedAngle(-boat.forward, apparentWind.normalized, Vector3.up);
            return true;
        }

        public static bool TryGetSailInfoApparentWind(out Vector3 apparentWind)
        {
            apparentWind = Vector3.zero;
            Transform boat = GetSailInfoBoatTransform();
            Rigidbody body = GetSailInfoBoatRigidbody(boat);
            if (boat == null || body == null)
                return false;

            apparentWind = Wind.currentWind - body.velocity;
            apparentWind.y = 0f;
            return apparentWind.sqrMagnitude >= 0.001f;
        }

        public static Transform GetSailInfoBoatTransform()
        {
            var worldBoat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!worldBoat)
                return null;

            var purchasableBoat = worldBoat.GetComponentInParent<PurchasableBoat>();
            return purchasableBoat ? purchasableBoat.transform : worldBoat.transform;
        }

        public static Rigidbody GetSailInfoBoatRigidbody(Transform boat)
        {
            if (boat == null)
                return null;

            return boat.GetComponent<Rigidbody>() ?? boat.GetComponentInParent<Rigidbody>();
        }

        // Heel is the boat's roll from vertical, ignoring pitch, so bow-down waves don't count.
        public static bool TryGetHeelAngle(out float heel)
        {
            heel = 0f;
            Transform boat = GetSailInfoBoatTransform();
            if (boat == null)
                return false;

            heel = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(boat.right.y))) * Mathf.Rad2Deg;
            return true;
        }

        // The pure parts are the core's (step 6: StandingOrderStates).
        public static bool IsSpecialTrigger(StandingOrderWindState state) => StandingOrderStates.IsSpecialTrigger(state);
        public static StandingOrderWindState ClassifyStandingOrderWindState(float angle) => StandingOrderStates.Classify(angle);
        public static string FormatWindAngleCoarse(float angle) => StandingOrderStates.FormatAngleCoarse(angle);
        public static string GetStateLabel(StandingOrderWindState state) => StandingOrderStates.Label(state);
        public static bool TryGetMirroredStarboardState(StandingOrderWindState portState, out StandingOrderWindState starboardState) =>
            StandingOrderStates.TryGetMirroredStarboardState(portState, out starboardState);
    }
}
