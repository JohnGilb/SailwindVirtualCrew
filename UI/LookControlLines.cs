using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The mod's key hints on the game's look text, laid out like the game's own control lines:
    /// <list type="bullet">
    /// <item>The game's controls text is anchored at its bottom, and its last two lines are the click lines (the
    /// pick-up action beside the left key icon, the activate action beside the right one). The hints are a block of
    /// their own just above the whole controls text, so they never take a click line's place (Dizzy Nudge, which reads
    /// the click lines, would show the R key for one).</item>
    /// <item>Each hint's key is drawn like the game's key icons (F, R): the same text, larger, right-aligned to the
    /// icons' edge, with the description beside it where the game's descriptions start.</item>
    /// <item>The block's lines are a little further apart than the game's (<see cref="HintLineSpacing"/>), with a gap
    /// above the game's lines: a key with a descender (J) under the larger key font would touch the key below.</item>
    /// </list>
    /// A hint on one of the game's own things (a crate, a bed) fades with <see cref="Plugin.GameItemHintOpacity"/>; those
    /// on the mod's own (charts, recruits) do not.
    /// </summary>
    internal static class LookControlLines
    {
        /// <summary>
        /// The hints' line step, relative to the game's controls text: the game's two key icons sit 1.12 of its text
        /// lines apart (0.104 against 0.093), which keeps their larger letters clear of each other.
        /// </summary>
        internal const float HintLineSpacing = 1.12f;
        /// <summary>Extra room between the game's top line and the hints, in the game's lines.</summary>
        private const float GapLines = 0.2f;

        internal const string HintTextName = "VC hint text";
        private const string KeyColumnName = "VC hint keys";

        private static readonly AccessTools.FieldRef<LookUI, TextMesh> ControlsText =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("controlsText");
        private static readonly AccessTools.FieldRef<LookUI, TextMesh> RIcon =
            AccessTools.FieldRefAccess<LookUI, TextMesh>("textRIcon");

        // The hints of this ShowLookText call, top to bottom.
        private static readonly List<string> Keys = new List<string>();
        private static readonly List<string> Lines = new List<string>();
        private static readonly List<float> Opacity = new List<float>();
        private static TextMesh _text, _column;

        /// <summary>Adds a hint line: <paramref name="key"/> in the key column (none: null), the description beside it.</summary>
        /// <param name="onGameItem">On one of the game's own things: it fades with the player's setting, and at 0 isn't there.</param>
        internal static void Append(LookUI ui, TextMesh controlsText, string key, string description, bool onGameItem = false)
        {
            if (ui == null || controlsText == null || string.IsNullOrEmpty(description) || Lines.Contains(description))
                return;
            float opacity = onGameItem && Plugin.GameItemHintOpacity != null ? Mathf.Clamp01(Plugin.GameItemHintOpacity.Value) : 1f;
            if (opacity <= 0f)
                return;
            Opacity.Add(opacity);
            Keys.Add(key ?? "");
            Lines.Add(description);
            Layout(ui);
        }

        /// <summary>The text without the lines <paramref name="isOwnLine"/> matches (trimmed): a hint the game's text already carries.</summary>
        internal static string RemoveLines(string text, System.Func<string, bool> isOwnLine)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            var kept = new List<string>();
            foreach (var line in text.Split('\n'))
                if (!isOwnLine(line.Trim()))
                    kept.Add(line);
            return string.Join("\n", kept.ToArray());
        }

        /// <summary>A new look text is being shown (or the look UI cleared): last call's hints go.</summary>
        internal static void Reset()
        {
            Keys.Clear();
            Lines.Clear();
            Opacity.Clear();
            if (_text && _text.text.Length > 0)
                _text.text = "";
            if (_column && _column.text.Length > 0)
                _column.text = "";
        }

        /// <summary>Places the hints above the controls text as it now stands (other mods may change it after us).</summary>
        internal static void Layout(LookUI ui)
        {
            if (Lines.Count == 0 || ui == null)
                return;
            var controls = ControlsText(ui);
            if (controls == null || !Ensure(ui, controls))
                return;

            string text = Shaded(Lines, _text.color);
            string keys = Shaded(Keys, _column.color);
            if (_text.text != text)
                _text.text = text;
            if (_column.text != keys)
                _column.text = keys;

            float lift = BlockBaseline(controls) - controls.transform.localPosition.y;
            var c = controls.transform.localPosition;
            _text.transform.localPosition = new Vector3(c.x, c.y + lift, c.z);
            var k = KeyPose(ui, controls);
            _column.transform.localPosition = new Vector3(k.x, k.y + lift, k.z);
        }

        // The lines, each faded by its opacity (rich text, so faded and plain lines can stand together).
        private static string Shaded(List<string> lines, Color color)
        {
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                    text.Append('\n');
                bool faded = Opacity[i] < 1f && lines[i].Length > 0;
                if (faded)
                    text.Append("<color=#").Append(ColorUtility.ToHtmlStringRGBA(new Color(color.r, color.g, color.b, color.a * Opacity[i]))).Append('>');
                text.Append(lines[i]);
                if (faded)
                    text.Append("</color>");
            }
            return text.ToString();
        }

        /// <summary>How far the hints reach below and above the look UI's pivot, for placing the look text (false: none).</summary>
        internal static bool TryGetExtent(LookUI ui, out float bottom, out float top)
        {
            bottom = top = 0f;
            var controls = ui != null ? ControlsText(ui) : null;
            if (Lines.Count == 0 || controls == null)
                return false;
            bottom = BlockBaseline(controls) - 0.035f;
            top = BlockBaseline(controls) + Lines.Count * HintStep(controls);
            return true;
        }

        // The hint block's bottom baseline: the controls text's, lifted over its lines and the gap (none when empty).
        private static float BlockBaseline(TextMesh controls)
        {
            float y = controls.transform.localPosition.y;
            string text = controls.text;
            if (string.IsNullOrEmpty(text))
                return y;
            int lines = 1;
            foreach (char ch in text)
                if (ch == '\n')
                    lines++;
            return y + (lines - 1) * GameStep(controls) + HintStep(controls) + GapLines * GameStep(controls);
        }

        // One line of the controls text, from its font (a TextMesh draws a font pixel as a tenth of a unit).
        internal static float GameStep(TextMesh controls)
        {
            var font = controls.font;
            float perSize = font && font.fontSize > 0 ? (float)font.lineHeight / font.fontSize : 19f / 16f;
            int size = controls.fontSize > 0 ? controls.fontSize : (font ? font.fontSize : 60);
            return perSize * size * 0.1f * controls.characterSize * controls.transform.localScale.y * controls.lineSpacing;
        }

        private static float HintStep(TextMesh controls) => GameStep(controls) * HintLineSpacing;

        /// <summary>Where a key goes for a line on the controls text's bottom baseline: the game's right key icon.</summary>
        internal static Vector3 KeyPose(LookUI ui, TextMesh controls)
        {
            var icon = RIcon(ui);
            if (icon)
                return icon.transform.localPosition;
            var c = controls.transform.localPosition;
            return new Vector3(0.027f, c.y, c.z);
        }

        // The hint text (a copy of the controls text) and the key column (a copy of the right key icon), with the
        // hints' line spacing; the column's scaled by the size difference so each key stays level with its line.
        private static bool Ensure(LookUI ui, TextMesh controls)
        {
            if (_text && _column && _text.transform.parent == ui.transform && _column.transform.parent == ui.transform)
                return true;
            // A hot reload leaves the last generation's texts on the look UI: replace them.
            foreach (var name in new[] { HintTextName, KeyColumnName })
            {
                var old = ui.transform.Find(name);
                if (old)
                    Object.Destroy(old.gameObject);
            }
            _text = CopyStyle(controls, ui.transform, HintTextName);
            _text.lineSpacing = controls.lineSpacing * HintLineSpacing;
            _column = NewKeyColumn(ui, controls, ui.transform, KeyColumnName);
            _text.richText = _column.richText = true;
            return true;
        }

        /// <summary>A key column under <paramref name="parent"/>, styled like the game's key icons, at the bottom line's key pose.</summary>
        internal static TextMesh NewKeyColumn(LookUI ui, TextMesh controls, Transform parent, string name)
        {
            var icon = RIcon(ui);
            var style = icon ? icon : controls;
            var column = CopyStyle(style, parent, name);
            float iconScale = style.transform.localScale.y;
            float textScale = controls.transform.localScale.y;
            column.lineSpacing = controls.lineSpacing * HintLineSpacing * (iconScale > 0f ? textScale / iconScale : 1f);
            column.transform.localPosition = KeyPose(ui, controls);
            column.anchor = TextAnchor.LowerRight;
            column.alignment = TextAlignment.Right;
            return column;
        }

        /// <summary>A new TextMesh under <paramref name="parent"/> drawn exactly like <paramref name="style"/>, at its local pose.</summary>
        internal static TextMesh CopyStyle(TextMesh style, Transform parent, string name)
        {
            var go = new GameObject(name);
            go.layer = style.gameObject.layer;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = style.transform.localPosition;
            go.transform.localRotation = style.transform.localRotation;
            go.transform.localScale = style.transform.localScale;
            var text = go.AddComponent<TextMesh>();
            text.font = style.font;
            text.fontSize = style.fontSize;
            text.fontStyle = style.fontStyle;
            text.characterSize = style.characterSize;
            text.lineSpacing = style.lineSpacing;
            text.tabSize = style.tabSize;
            text.color = style.color;
            text.richText = style.richText;
            text.anchor = style.anchor;
            text.alignment = style.alignment;
            text.offsetZ = style.offsetZ;
            var source = style.GetComponent<MeshRenderer>();
            var renderer = go.GetComponent<MeshRenderer>();
            if (source && renderer)
            {
                renderer.sharedMaterial = source.sharedMaterial;
                renderer.shadowCastingMode = source.shadowCastingMode;
                renderer.receiveShadows = source.receiveShadows;
                renderer.sortingLayerID = source.sortingLayerID;
                renderer.sortingOrder = source.sortingOrder;
            }
            return text;
        }
    }

    // Each look text starts with no hints; the hint patches (postfixes) add this call's.
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    internal static class LookControlLinesResetPatch
    {
        private static void Prefix() => LookControlLines.Reset();
    }

    // After every other mod's postfix (Dizzy Nudge and the map placement run at priority 0): place the hints over the final controls text.
    [HarmonyPatch(typeof(LookUI), "ShowLookText")]
    [HarmonyPriority(LayoutPriority)]
    internal static class LookControlLinesLayoutPatch
    {
        internal const int LayoutPriority = -100;
        private static void Postfix(LookUI __instance) => LookControlLines.Layout(__instance);
    }

    [HarmonyPatch(typeof(LookUI), "ClearText")]
    internal static class LookControlLinesClearPatch
    {
        private static void Postfix() => LookControlLines.Reset();
    }
}
