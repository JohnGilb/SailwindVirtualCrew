using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// The halyard and sheet ladders (Reef/¼/½/¾/Full and the sheet steps for the group's rig) as kit buttons,
    /// shared by the Standing Orders and Favorites windows (architecture step 10; was SailGroupCommandPalette in
    /// IMGUI). Which ladders show depends on the group's common capabilities, so a view puts
    /// <see cref="StructureKey"/> in its structure version and rebuilds when it changes.
    /// </summary>
    public static class KitSailCommandPalette
    {
        // Short forms of the sail orders' captions, longest first, for narrow windows (issue #42). Every window that
        // shows sail orders (this palette, Deck Orders, Sail Groups) abbreviates through Abbreviate, so they match.
        private static readonly Dictionary<string, string[]> ShortCaptions = new Dictionary<string, string[]>
        {
            { "Reef", new[] { "R" } },
            { "Full", new[] { "F" } },
            { "Hard", new[] { "H" } },
            { "Let Fly", new[] { "Fly", "LF" } },
            { "Harden Up", new[] { "Harden", "Hdn" } },
            { "Ease Out", new[] { "Ease" } },
            { "Trim", new[] { "T" } },
            { "Ahead", new[] { "Ahd", "A" } },
            { "Full Port", new[] { "F Port", "FP" } },
            { "3/4 Port", new[] { "3/4 P", "P3/4" } },
            { "1/2 Port", new[] { "1/2 P", "P1/2" } },
            { "1/4 Port", new[] { "1/4 P", "P1/4" } },
            { "Full Stbd", new[] { "F Stbd", "FS" } },
            { "3/4 Stbd", new[] { "3/4 S", "S3/4" } },
            { "1/2 Stbd", new[] { "1/2 S", "S1/2" } },
            { "1/4 Stbd", new[] { "1/4 S", "S1/4" } },
            // Breathing Lateens: yard pitch and sheet ease extremes.
            { "Horizontal", new[] { "Horiz", "Hz" } },
            { "Vertical", new[] { "Vert", "V" } },
            { "Flat", new[] { "Fl" } },
            { "Scooped", new[] { "Scoop", "Sc" } },
            { "Dip Yard", new[] { "Dip" } },
        };

        /// <summary>The short forms of a sail order's caption (longest first), or null if it has none.</summary>
        public static string[] ShortFor(string caption) =>
            caption != null && ShortCaptions.TryGetValue(caption, out var s) ? s : null;

        /// <summary>Gives a sail order's button its short captions.</summary>
        public static KitButton Abbreviate(KitButton button)
        {
            var s = ShortFor(button.Caption);
            return s != null ? button.Short(s) : button;
        }

        /// <summary>A trim button's caption and short forms, counting down the sail's cooldown.</summary>
        public static void SetTrimCaption(KitButton button, float cooldown)
        {
            if (cooldown > 0f)
            {
                int seconds = UnityEngine.Mathf.CeilToInt(cooldown);
                button.Set("Trim (" + seconds + "s)", "T " + seconds + "s", "T" + seconds);
            }
            else
            {
                button.Set("Trim", "T");
            }
        }

        /// <summary>What decides the palette's shape: the group and its sails' common capabilities.</summary>
        public static int StructureKey(VirtualCrewManager manager, SailGroup group) =>
            group == null ? 0 : (group.Id?.GetHashCode() ?? 0) * 31 + (int)group.GetCommonCapabilities(manager.AllSails);

        public static SailCapability Build(KitPanel panel,
                                           VirtualCrewManager manager,
                                           SailGroup group,
                                           bool includeTrim,
                                           Action<string, float> onHalyard,
                                           Action<string, float> onSimpleSheet,
                                           Action<string, DualSheetSail.DualSheetSailSubtype, float, float> onDualSheet,
                                           Action onTrim,
                                           Action<LateenSetTask.Control, string, float> onLateen = null)
        {
            var caps = group.GetCommonCapabilities(manager.AllSails);
            if (caps == SailCapability.None)
            {
                panel.Label("This group has no sails.");
                return caps;
            }

            if (caps.HasFlag(SailCapability.Halyard))
            {
                panel.Label("Halyard:", KitTextStyle.Plain);
                var row = panel.Row();
                Abbreviate(row.Button("Reef", () => onHalyard("Reef", 0.00f)));
                row.Button("1/4", () => onHalyard("1/4", 0.25f));
                row.Button("1/2", () => onHalyard("1/2", 0.50f));
                row.Button("3/4", () => onHalyard("3/4", 0.75f));
                Abbreviate(row.Button("Full", () => onHalyard("Full", 1.00f)));
            }

            if (caps.HasFlag(SailCapability.SimpleSheet))
            {
                panel.Label("Sheet:", KitTextStyle.Plain);
                var row = panel.Row();
                Abbreviate(row.Button("Hard", () => onSimpleSheet("Hard", 0.00f)));
                row.Button("1/4", () => onSimpleSheet("1/4", 0.25f));
                row.Button("1/2", () => onSimpleSheet("1/2", 0.50f));
                row.Button("3/4", () => onSimpleSheet("3/4", 0.75f));
                Abbreviate(row.Button("Let Fly", () => onSimpleSheet("Let Fly", 1.00f)));
            }
            else if (caps.HasFlag(SailCapability.SquareSheet))
            {
                panel.Label("Sheet:", KitTextStyle.Plain);
                var row = panel.Row();
                Dual(row, "Full Port", DualSheetSail.DualSheetSailSubtype.Square, 0.00f, 1.00f, onDualSheet);
                Dual(row, "1/2 Port", DualSheetSail.DualSheetSailSubtype.Square, 0.25f, 0.75f, onDualSheet);
                Dual(row, "Ahead", DualSheetSail.DualSheetSailSubtype.Square, 0.50f, 0.50f, onDualSheet);
                Dual(row, "1/2 Stbd", DualSheetSail.DualSheetSailSubtype.Square, 0.75f, 0.25f, onDualSheet);
                Dual(row, "Full Stbd", DualSheetSail.DualSheetSailSubtype.Square, 1.00f, 0.00f, onDualSheet);
            }
            else if (caps.HasFlag(SailCapability.JibSheet))
            {
                panel.Label("Sheet:", KitTextStyle.Plain);
                var port = panel.Row();
                Dual(port, "Full Port", DualSheetSail.DualSheetSailSubtype.Jib, 0.00f, 1.00f, onDualSheet);
                Dual(port, "3/4 Port", DualSheetSail.DualSheetSailSubtype.Jib, 0.25f, 1.00f, onDualSheet);
                Dual(port, "1/2 Port", DualSheetSail.DualSheetSailSubtype.Jib, 0.50f, 1.00f, onDualSheet);
                Dual(port, "1/4 Port", DualSheetSail.DualSheetSailSubtype.Jib, 0.75f, 1.00f, onDualSheet);
                Dual(panel.Row(), "Let Fly", DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 1.00f, onDualSheet);
                var stbd = panel.Row();
                Dual(stbd, "Full Stbd", DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.00f, onDualSheet);
                Dual(stbd, "3/4 Stbd", DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.25f, onDualSheet);
                Dual(stbd, "1/2 Stbd", DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.50f, onDualSheet);
                Dual(stbd, "1/4 Stbd", DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.75f, onDualSheet);
            }

            if (includeTrim && caps.HasFlag(SailCapability.Trim) && onTrim != null)
                Abbreviate(panel.Row().Button("Trim", onTrim));

            // Breathing Lateens, when every sail in the group is one of its lateens.
            if (caps.HasFlag(SailCapability.Lateen) && onLateen != null)
            {
                panel.Label("Yard Pitch:", KitTextStyle.Plain);
                LateenRow(panel.Row(), LateenSetTask.Control.Pitch, "Horizontal", "Vertical", onLateen);
                panel.Label("Sheet Ease:", KitTextStyle.Plain);
                LateenRow(panel.Row(), LateenSetTask.Control.Ease, "Flat", "Scooped", onLateen);
            }

            return caps;
        }

        private static void LateenRow(KitPanel row, LateenSetTask.Control what, string zero, string one,
                                      Action<LateenSetTask.Control, string, float> onLateen)
        {
            string[] names = { zero, "1/4", "1/2", "3/4", one };
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                float target = i * 0.25f;
                Abbreviate(row.Button(name, () => onLateen(what, name, target)));
            }
        }

        /// <summary>A yard pitch or sheet ease setting as the palette's buttons name it.</summary>
        public static string FormatLateen(LateenSetTask.Control what, float value)
        {
            if (UnityEngine.Mathf.Abs(value - 0.00f) <= 0.01f) return what == LateenSetTask.Control.Pitch ? "Horizontal" : "Flat";
            if (UnityEngine.Mathf.Abs(value - 0.25f) <= 0.01f) return "1/4";
            if (UnityEngine.Mathf.Abs(value - 0.50f) <= 0.01f) return "1/2";
            if (UnityEngine.Mathf.Abs(value - 0.75f) <= 0.01f) return "3/4";
            if (UnityEngine.Mathf.Abs(value - 1.00f) <= 0.01f) return what == LateenSetTask.Control.Pitch ? "Vertical" : "Scooped";
            return UnityEngine.Mathf.RoundToInt(UnityEngine.Mathf.Clamp01(value) * 100f) + "%";
        }

        private static void Dual(KitPanel row, string label, DualSheetSail.DualSheetSailSubtype subtype, float port, float starboard,
                                 Action<string, DualSheetSail.DualSheetSailSubtype, float, float> onDualSheet) =>
            Abbreviate(row.Button(label, () => onDualSheet(label, subtype, port, starboard)));
    }
}
