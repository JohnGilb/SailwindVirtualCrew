using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Pointing at a map (vanilla or a navigator's chart): the look text is lifted to sit just above the map on screen,
    /// and never covers it. Close up, with the map filling the view, that puts it off the top of the screen.
    /// The item's name is drawn close under the control lines: the game leaves room for a second one.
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
        /// <summary>The same for the name's font, whose lines are taller.</summary>
        private const float NameLinePerScale = 10.2f;
        /// <summary>How much closer the name is drawn to the line above it than the game has it (look UI units; a line is 0.09).</summary>
        private const float NameCloser = 0.03f;
        /// <summary>Gap kept between the map's top edge and the text (viewport units).</summary>
        private const float ViewportMargin = 0.02f;

        private static readonly Vector3[] Corners = new Vector3[8];
        private static readonly float[] Depths = new float[8];

        // The name's text, and where the game has it, while it is moved.
        private static Transform _movedName;
        private static Vector3 _nameHome;

        private static void Prefix() => RestoreName();

        private static void Postfix(LookUI __instance, GoPointerButton button)
        {
            if (__instance == null || button == null)
                return;
            // A map, or the one in a scroll case's slot.
            Component map = button.GetComponent<ShipItemFoldable>();
            if (!map) map = ScrollCaseSlotNamePatch.ChartIn(button);
            if (!map)
                return;
            RaiseName(__instance);
            Place(__instance, map.transform);
        }

        /// <summary>Shows one hint and nothing else over a map the game isn't showing a look text for (a nailed one).</summary>
        internal static void ShowHint(LookUI ui, Transform map, string key, string line)
        {
            var controls = ControlsTextField?.GetValue(ui) as TextMesh;
            var cam = Camera.main;
            if (controls == null || cam == null)
                return;
            LookControlLines.Reset();
            ui.transform.position = map.position;
            ui.transform.LookAt(cam.transform);
            LookControlLines.Append(ui, controls, key, line);
            Place(ui, map);
        }

        /// <summary>Puts the name back where the game has it (also before a hot reload).</summary>
        internal static void RestoreName()
        {
            if (_movedName)
                _movedName.localPosition = _nameHome;
            _movedName = null;
        }

        /// <summary>Draws the name close under the lowest control line shown.</summary>
        private static void RaiseName(LookUI ui)
        {
            var controls = ControlsTextField?.GetValue(ui) as TextMesh;
            var name = HintTextField?.GetValue(ui) as TextMesh;
            if (controls == null || name == null || string.IsNullOrEmpty(name.text) || controls.text.Trim().Length == 0)
                return;
            // "pick up" is followed by an empty line, where the activate key's action would go.
            int empty = Lines(controls.text) - Lines(controls.text.TrimEnd());
            _movedName = name.transform;
            _nameHome = _movedName.localPosition;
            _movedName.localPosition = _nameHome + Vector3.up * (NameCloser + empty * LookControlLines.GameStep(controls));
        }

        /// <summary>Lifts the look text clear of the pointed-at map, however far up that is.</summary>
        private static void Place(LookUI __instance, Transform map)
        {
            var cam = Camera.main;
            if (cam == null || !TryGetViewportTop(map, cam, out float mapTop))
                return;
            if (!TryGetTextExtent(__instance, out float bottom, out _))
                return;

            Transform ui = __instance.transform;
            Vector3 pivot = ui.position;
            float depth = Vector3.Dot(pivot - cam.transform.position, cam.transform.forward);
            if (depth <= 0.05f)
                return;
            float worldPerViewport = 2f * depth * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float pivotY = cam.WorldToViewportPoint(pivot).y;

            // Flat to the screen rather than turned to the camera, so its lower edge is exactly where it is worked out to be.
            float lift = Mathf.Max(0f, (mapTop + ViewportMargin - pivotY) * worldPerViewport - bottom);
            ui.position = pivot + cam.transform.up * lift;
            ui.rotation = Quaternion.LookRotation(-cam.transform.forward, cam.transform.up);
        }

        /// <summary>
        /// The highest viewport y of the item's visible meshes (tight, from mesh bounds in local space). Where a mesh
        /// reaches behind the camera, its edges count up to the near plane.
        /// </summary>
        private static bool TryGetViewportTop(Transform item, Camera cam, out float top)
        {
            top = float.MinValue;
            bool any = false;
            float near = cam.nearClipPlane;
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
                    Depths[i] = Vector3.Dot(Corners[i] - cam.transform.position, cam.transform.forward);
                }
                for (int i = 0; i < 8; i++)
                {
                    if (Depths[i] < near)
                        continue;
                    any = true;
                    top = Mathf.Max(top, cam.WorldToViewportPoint(Corners[i]).y);
                    for (int axis = 1; axis < 8; axis <<= 1)
                    {
                        int j = i ^ axis;
                        if (Depths[j] >= near)
                            continue;
                        var cut = Vector3.Lerp(Corners[i], Corners[j], (Depths[i] - near) / (Depths[i] - Depths[j]));
                        top = Mathf.Max(top, cam.WorldToViewportPoint(cut).y);
                    }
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
                float half = 0.5f * (1f + (Lines(hint.text) - 1) * hint.lineSpacing) * NameLinePerScale * hint.transform.localScale.y;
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
