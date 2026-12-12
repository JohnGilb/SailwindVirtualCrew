using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    internal static partial class Commands
    {
        /// <summary>
        /// Move the player around the deck of the boat they are aboard without disembarking. Aboard, the
        /// controller walks on the boat's walk-col copy, which has the real boat's local layout, so a
        /// boat-local point maps to controller.parent.TransformPoint(local); the observer and camera follow.
        ///   {boatLocal:[x,y,z]}                  point in the boat's frame (feet)
        ///   {aboardNear:'GameObject', offset}    next to something on the real boat; offset in the boat frame (default [0,0,1.2])
        ///   lookAt                               as for teleport
        /// </summary>
        private static IEnumerator TeleportAboard(Args a, Reply r)
        {
            Transform player = Refs.charController.transform;
            Transform walkBoat = player.parent;
            Transform realBoat = GameState.currentBoat;
            if (!realBoat || !walkBoat || !IsWalkCol(walkBoat)) { r.Error = "boatLocal/aboardNear need the player aboard a boat"; yield break; }

            Vector3 local;
            string near = null;
            if (a.Has("aboardNear"))
            {
                GameObject go = ResolveObject(a.Str("aboardNear"));
                if (!go) { r.Error = "no GameObject matches '" + a.Str("aboardNear") + "'"; yield break; }
                if (!go.transform.IsChildOf(realBoat)) { r.Error = Path(go.transform) + " is not on the current boat (" + Path(realBoat) + ")"; yield break; }
                near = Path(go.transform);
                local = realBoat.InverseTransformPoint(go.transform.position) + (a.Vec3("offset") ?? new Vector3(0f, 0f, 1.2f));
            }
            else local = a.Vec3("boatLocal").Value;

            Vector3 from = player.localPosition;
            bool cc = Refs.charController.enabled;
            Refs.charController.enabled = false;
            player.position = walkBoat.TransformPoint(local) + Vector3.up * 0.1f;
            Physics.SyncTransforms();
            Refs.charController.enabled = cc;
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            yield return null;

            if (a.Has("lookAt"))
            {
                Vector3? at = LookTarget(a.Raw("lookAt"), out string err);
                if (at == null) { r.Error = err; yield break; }
                YawPitchTowards(at.Value, out float yaw, out float pitch);
                ApplyLook(yaw, pitch, out err);
                yield return null;
            }

            r.Result = new Dictionary<string, object>
            {
                { "boat", Path(realBoat) },
                { "near", near },
                { "fromLocal", from },
                { "requestedLocal", local },
                { "local", player.localPosition },
                { "currentBoat", GameState.currentBoat ? GameState.currentBoat.name : null },
                { "camera", Camera.main ? (object)Camera.main.transform.position : null },
            };
        }
    }
}
