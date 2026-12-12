using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Acting like a player: virtual key presses through the game's input layer, the game's own pointer
    /// state (what the crosshair is on, its look and control text, the held item), and aim/interact built
    /// from the two. Interaction reach is the game's: 1.8 m from the camera.
    /// </summary>
    internal static partial class Commands
    {
        private const float PointerReach = 1.8f;

        private static GoPointer MousePointer() =>
            UnityEngine.Object.FindObjectsOfType<GoPointer>().FirstOrDefault(p => p.isActiveAndEnabled && p.type == GoPointer.PointerType.crosshairMouse);

        internal static Dictionary<string, object> PointerState()
        {
            GoPointer p = MousePointer();
            if (!p) return new Dictionary<string, object> { { "pointer", null } };
            var t = Traverse.Create(p);
            var button = t.Field("pointedAtButton").GetValue<GoPointerButton>();
            var held = t.Field("heldItem").GetValue<PickupableItem>();
            var d = new Dictionary<string, object>
            {
                { "pointedAt", button ? Path(button.transform) : null },
                { "pointedType", button ? button.GetType().Name : null },
                { "lookText", button ? button.lookText : null },
                { "description", button ? button.description : null },
                { "held", held ? Path(held.transform) : null },
                { "heldType", held ? held.GetType().Name : null },
            };
            if (p.lookUI)
            {
                var ui = Traverse.Create(p.lookUI);
                d["uiControls"] = ui.Field("controlsText").GetValue<TextMesh>()?.text;
                d["uiHint"] = ui.Field("hintText").GetValue<TextMesh>()?.text;
                d["uiExtra"] = ui.Field("extraText").GetValue<TextMesh>()?.text;
            }
            Camera cam = Camera.main;
            if (cam && Physics.Raycast(cam.transform.position, cam.transform.forward, out RaycastHit hit, 50f, -604165, QueryTriggerInteraction.Ignore))
                d["ray"] = new Dictionary<string, object> { { "collider", Path(hit.collider.transform) }, { "distance", hit.distance }, { "point", hit.point } };
            return d;
        }

        private static IEnumerator Pointer(Args a, Reply r)
        {
            yield return new WaitForFixedUpdate();
            yield return null;
            r.Result = PointerState();
        }

        private static IEnumerator Press(Args a, Reply r)
        {
            string input = a.Str("input");
            if (input == null) { r.Error = "'input' is required: " + string.Join(", ", VirtualInput.Names); yield break; }
            int frames = a.Has("seconds") ? Mathf.Max(1, Mathf.RoundToInt(a.Float("seconds") * Mathf.Max(1f, HarnessPlugin.SmoothedFps))) : a.Int("frames", 1);
            int release;
            try { release = VirtualInput.Schedule(input, frames); }
            catch (ArgumentException) { r.Error = "unknown input '" + input + "': " + string.Join(", ", VirtualInput.Names); yield break; }
            while (Time.frameCount <= release) yield return null;
            yield return new WaitForFixedUpdate();
            yield return null;
            r.Result = new Dictionary<string, object> { { "input", input }, { "frames", frames }, { "pointer", PointerState() } };
        }

        /// <summary>True when <paramref name="pointed"/> is the target, inside it, or contains it.</summary>
        private static bool IsTargetOrRelated(Transform pointed, GameObject target) =>
            pointed && target && (pointed == target.transform || pointed.IsChildOf(target.transform) || target.transform.IsChildOf(pointed));

        private static IEnumerator Aim(Args a, Reply r)
        {
            GameObject target = ResolveObject(a.Str("target") ?? "");
            if (!target) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
            Vector3 point = a.Has("point") ? a.Vec3("point").Value : (LookTarget(Path(target.transform), out _) ?? target.transform.position);
            YawPitchTowards(point, out float yaw, out float pitch);
            ApplyLook(yaw, pitch, out string err);
            if (err != null) { r.Error = err; yield break; }
            // The pointer raycasts in its own update; give it a couple of physics steps and a frame.
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            yield return null;
            Dictionary<string, object> state = PointerState();
            float distance = Camera.main ? Vector3.Distance(Camera.main.transform.position, point) : -1f;
            GameObject pointedGo = state["pointedAt"] is string pp ? ResolveObject(pp) : null;
            state["target"] = Path(target.transform);
            state["distance"] = distance;
            state["onTarget"] = IsTargetOrRelated(pointedGo ? pointedGo.transform : null, target);
            if (distance > PointerReach) state["note"] = "target is " + distance.ToString("F2") + " m away; the game's pointer reaches " + PointerReach + " m";
            r.Result = state;
        }

        private static IEnumerator Interact(Args a, Reply r)
        {
            var aim = new Reply();
            yield return Aim(a, aim);
            if (aim.Error != null) { r.Error = aim.Error; yield break; }
            var before = (Dictionary<string, object>)aim.Result;
            if (!(bool)before["onTarget"] && !a.Bool("force", false))
            {
                r.Error = "pointer is not on the target (pointed at " + (before["pointedAt"] ?? "nothing") + ", "
                          + ((float)before["distance"]).ToString("F2") + " m). Move closer (teleport, or teleport boatLocal aboard) or pass force:true.";
                yield break;
            }
            string input = a.Bool("alt", false) ? "Activate" : "PickUp";
            if (a.Has("input")) input = a.Str("input");
            var press = new Reply();
            var pressArgs = new Dictionary<string, object> { { "input", input } };
            if (a.Has("seconds")) pressArgs["seconds"] = a.Raw("seconds"); else pressArgs["frames"] = (double)a.Int("frames", 1);
            yield return Press(new Args(pressArgs), press);
            if (press.Error != null) { r.Error = press.Error; yield break; }
            for (int i = 0; i < a.Int("settleFrames", 5); i++) yield return null;
            r.Result = new Dictionary<string, object> { { "input", input }, { "before", before }, { "after", PointerState() } };
        }
    }
}
