using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Pointing at a map (vanilla or a navigator's chart): the look text is lifted to sit just above the map
    /// on screen, so the hints never cover the chart. Kept inside the screen when the map fills the view.
    /// </summary>
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    [HarmonyPriority(Priority.Last)]
    internal static class MapLookTextPlacementPatch
    {
        private static readonly System.Reflection.FieldInfo ControlsTextField = AccessTools.Field(typeof(LookUI), "controlsText");
        private static readonly System.Reflection.FieldInfo HintTextField = AccessTools.Field(typeof(LookUI), "hintText");
        private static readonly System.Reflection.FieldInfo ExtraTextField = AccessTools.Field(typeof(LookUI), "extraText");

        /// <summary>World height of one line per unit of a look text's local scale (font size 60, character size 1).</summary>
        private const float LinePerScale = 8f;
        /// <summary>Gap kept between the map's top edge and the text, and between the text and the screen top (viewport units).</summary>
        private const float ViewportMargin = 0.02f;

        private static readonly Vector3[] Corners = new Vector3[8];

        /// <summary>Opacity of the look text once it is pushed well down over the map (close up, map filling the view).</summary>
        private const float OverlapAlpha = 0.3f;
        /// <summary>Share of the text block's height that must overlap the map before the fade reaches <see cref="OverlapAlpha"/>.</summary>
        private const float FadeOverHeight = 0.25f;

        private static float _appliedAlpha = 1f;
        private static MaterialPropertyBlock _block;

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            if (__instance == null)
                return;
            ApplyAlpha(__instance, Place(__instance, button));
        }

        /// <summary>Lifts the look text above a pointed-at map; returns the opacity it should have (lower when it still overlaps).</summary>
        private static float Place(LookUI __instance, GoPointerButton button)
        {
            if (button == null || button.GetComponent<ShipItemFoldable>() == null)
                return 1f;
            var cam = Camera.main;
            if (cam == null || !TryGetViewportTop(button.transform, cam, out float mapTop))
                return 1f;
            if (!TryGetTextExtent(__instance, out float bottom, out float top))
                return 1f;

            Transform ui = __instance.transform;
            Vector3 pivot = ui.position;
            float depth = Vector3.Dot(pivot - cam.transform.position, cam.transform.forward);
            if (depth <= 0.05f)
                return 1f;
            float worldPerViewport = 2f * depth * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float pivotY = cam.WorldToViewportPoint(pivot).y;

            float wanted = (mapTop + ViewportMargin - pivotY) * worldPerViewport - bottom;
            float maxLift = (1f - ViewportMargin - pivotY) * worldPerViewport - top;
            float lift = Mathf.Max(0f, Mathf.Min(wanted, maxLift));
            if (lift > 0f)
            {
                ui.position = pivot + cam.transform.up * lift;
                ui.LookAt(cam.transform);
            }

            // Held down by the screen top: the text overlaps the map by (wanted - lift); fade with the overlap.
            float overlap = wanted - lift;
            if (overlap <= 0f)
                return 1f;
            float t = Mathf.Clamp01(overlap / (FadeOverHeight * (top - bottom)));
            return Mathf.Lerp(1f, OverlapAlpha, t);
        }

        /// <summary>Sets the opacity of every look text and icon (the GUI text shader always draws on top, so fading is the only way to see past it).</summary>
        internal static void ApplyAlpha(LookUI ui, float alpha)
        {
            if (ui == null || Mathf.Approximately(alpha, _appliedAlpha))
                return;
            _appliedAlpha = alpha;
            foreach (var text in ui.GetComponentsInChildren<TextMesh>(true))
            {
                Color c = text.color;
                c.a = alpha;
                text.color = c;
            }
            if (_block == null)
                _block = new MaterialPropertyBlock();
            foreach (var renderer in ui.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.GetComponent<TextMesh>() != null || renderer.sharedMaterial == null || !renderer.sharedMaterial.HasProperty("_Color"))
                    continue;
                if (renderer.sharedMaterial.shader == null || renderer.sharedMaterial.shader.name != "GUI/Text Shader")
                    continue;
                if (Mathf.Approximately(alpha, 1f))
                {
                    renderer.SetPropertyBlock(null);
                    continue;
                }
                Color c = renderer.sharedMaterial.color;
                c.a *= alpha;
                renderer.GetPropertyBlock(_block);
                _block.SetColor("_Color", c);
                renderer.SetPropertyBlock(_block);
            }
        }

        /// <summary>The highest viewport y of the item's visible meshes (tight, from mesh bounds in local space).</summary>
        private static bool TryGetViewportTop(Transform item, Camera cam, out float top)
        {
            top = float.MinValue;
            bool any = false;
            foreach (var filter in item.GetComponentsInChildren<MeshFilter>())
            {
                var mesh = filter.sharedMesh;
                var renderer = filter.GetComponent<Renderer>();
                if (mesh == null || renderer == null || !renderer.enabled)
                    continue;
                Bounds b = mesh.bounds;
                Vector3 min = b.min, max = b.max;
                for (int i = 0; i < 8; i++)
                {
                    var local = new Vector3((i & 1) == 0 ? min.x : max.x, (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
                    Corners[i] = filter.transform.TransformPoint(local);
                }
                for (int i = 0; i < 8; i++)
                {
                    Vector3 v = cam.WorldToViewportPoint(Corners[i]);
                    if (v.z <= 0f)
                        continue;
                    any = true;
                    if (v.y > top)
                        top = v.y;
                }
            }
            return any;
        }

        /// <summary>How far the shown look text reaches below and above the look UI's pivot (world units along its up).</summary>
        private static bool TryGetTextExtent(LookUI ui, out float bottom, out float top)
        {
            bottom = float.MaxValue;
            top = float.MinValue;

            var controls = ControlsTextField?.GetValue(ui) as TextMesh;
            if (controls != null && !string.IsNullOrEmpty(controls.text))
            {
                // Lower-left anchored: the last line sits on the anchor and earlier lines stack upward. The mouse icons
                // hang a little below the bottom line.
                float y = controls.transform.localPosition.y;
                float line = LinePerScale * controls.transform.localScale.y * controls.lineSpacing;
                Include(ref bottom, ref top, y - 0.035f, y + Lines(controls.text) * line);
            }

            var extra = ExtraTextField?.GetValue(ui) as TextMesh;
            if (extra != null && !string.IsNullOrEmpty(extra.text))
            {
                // Upper-centre anchored: lines hang down from the anchor.
                float y = extra.transform.localPosition.y;
                float line = LinePerScale * extra.transform.localScale.y * extra.lineSpacing;
                Include(ref bottom, ref top, y - Lines(extra.text) * line, y + 0.01f);
            }

            var hint = HintTextField?.GetValue(ui) as TextMesh;
            if (hint != null && !string.IsNullOrEmpty(hint.text))
            {
                // Middle-centre anchored around its pivot.
                float y = hint.transform.localPosition.y;
                float half = 0.5f * Lines(hint.text) * LinePerScale * hint.transform.localScale.y * hint.lineSpacing + 0.02f;
                Include(ref bottom, ref top, y - half, y + half);
            }

            if (LookControlLines.TryGetExtent(ui, out float hintBottom, out float hintTop))
                Include(ref bottom, ref top, hintBottom, hintTop);

            return top > bottom;
        }

        private static void Include(ref float bottom, ref float top, float lo, float hi)
        {
            if (lo < bottom)
                bottom = lo;
            if (hi > top)
                top = hi;
        }

        /// <summary>Holding an item reuses the look UI: back to full opacity.</summary>
        [HarmonyPatch(typeof(LookUI), "ShowHoldText")]
        internal static class HoldTextPatch
        {
            private static void Postfix(LookUI __instance) => ApplyAlpha(__instance, 1f);
        }

        private static int Lines(string text)
        {
            int n = 1;
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '\n')
                    n++;
            return n;
        }
    }
}
