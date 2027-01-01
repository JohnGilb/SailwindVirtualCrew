using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.UI
{
    /// <summary>
    /// The halyard and sheet orders for a sail or a group, as pictures of the sail (<see cref="SailPictureGraphic"/>)
    /// or, with the SailPictures setting off, in words. <see cref="Build"/> is the whole palette of the Standing Orders
    /// and Favorites windows; Deck Orders and Sail Groups use its rows. Which ladders show depends on the group's common capabilities, so a view puts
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
            group == null ? 0 : ((group.Id?.GetHashCode() ?? 0) * 31 + (int)group.GetCommonCapabilities(manager.AllSails)) * 31
                + RowsKey(group.GetMembers(manager.AllSails));

        /// <summary>
        /// What decides how these sails' order rows are built, besides what they can do: pictures or words, nine or five yard
        /// positions, a gaff's extra panels.
        /// </summary>
        public static int RowsKey(IEnumerable<ICommonSailActions> sails) =>
            !Pictures ? 0 : (SquareBrace.TryWidestSwing(sails, out float min, out float max) && SailPictures.NineSteps(min, max) ? 2 : 1)
                + 3 * (int)CommonGaff(sails);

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

            Func<IEnumerable<ICommonSailActions>> members = () => group.GetMembers(manager.AllSails);
            if (caps.HasFlag(SailCapability.Halyard))
            {
                panel.Label("Halyard:", KitTextStyle.Plain);
                HalyardRow(panel, members, onHalyard, showCurrent: false);
            }

            if ((caps & (SailCapability.SimpleSheet | SailCapability.SquareSheet | SailCapability.JibSheet)) != 0)
                panel.Label("Sheet:", KitTextStyle.Plain);
            var trimRow = SheetRows(panel, caps, members, onSimpleSheet, onDualSheet, showCurrent: false);

            if (includeTrim && caps.HasFlag(SailCapability.Trim) && onTrim != null)
                Abbreviate((trimRow ?? panel.Row()).Button("Trim", onTrim));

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

        // ------------------------------------------------------------------ order rows (pictures, or words)

        /// <summary>The halyard and sheet orders are shown as pictures.</summary>
        public static bool Pictures => Plugin.SailPicturesEnabled == null || Plugin.SailPicturesEnabled.Value;

        private static readonly string[] HalyardNames = { "Reef", "1/4", "1/2", "3/4", "Full" };
        private static readonly string[] HalyardTips = { "Reefed", "Set 1/4", "Set 1/2", "Set 3/4", "Fully set" };
        private static readonly string[] SheetNames = { "Hard", "1/4", "1/2", "3/4", "Let Fly" };
        private static readonly string[] JibNames = { "Full", "3/4", "1/2", "1/4" };
        private static readonly string[] Eased = { "hauled tight", "eased a little", "eased half way", "eased a lot", "let fly" };
        // Drawn at even steps, not each sail's own angles, so that the pictures are easy to tell apart.
        private static readonly float[] SheetAngles = { 4f, 25f, 46f, 67f, 89f };
        private static readonly float[] JibAngles = { 12f, 33f, 54f, 75f };

        /// <summary>How close a rope must be to an order's length for its picture to be framed as the present setting.</summary>
        private const float SetTolerance = 0.03f;

        /// <summary>Reef, 1/4, 1/2, 3/4 and Full. <paramref name="showCurrent"/> frames the one the sails are at.</summary>
        public static void HalyardRow(KitPanel panel, Func<IEnumerable<ICommonSailActions>> members, Action<string, float> pick, bool showCurrent)
        {
            var row = panel.Row();
            var kind = HalyardKind(members());
            var gaff = CommonGaff(members());
            var set = new List<KeyValuePair<KitButton, float>>();
            for (int i = 0; i < HalyardNames.Length; i++)
            {
                string name = HalyardNames[i];
                float target = i * 0.25f;
                var button = row.Button(name, () => pick(name, target));
                if (!Pictures)
                {
                    Abbreviate(button);
                    continue;
                }
                button.ShowPicture().Show(kind, target);
                button.Tip = StagedGaffs.Tip(gaff, target) ?? HalyardTips[i];
                set.Add(new KeyValuePair<KitButton, float>(button, target));
            }
            if (Pictures && showCurrent)
                Keep(row, () =>
                {
                    var sails = members().ToList();
                    foreach (var entry in set)
                        entry.Key.Picture.Current = sails.Count > 0 && sails.All(s => At(HalyardSet(s), entry.Value));
                });
        }

        /// <summary>
        /// The sheet orders for the rig <paramref name="caps"/> names. Returns the row a Trim button can share, or null
        /// when it needs one of its own.
        /// </summary>
        public static KitPanel SheetRows(KitPanel panel, SailCapability caps, Func<IEnumerable<ICommonSailActions>> members,
                                         Action<string, float> onSimple,
                                         Action<string, DualSheetSail.DualSheetSailSubtype, float, float> onDual, bool showCurrent)
        {
            if (caps.HasFlag(SailCapability.SimpleSheet))
            {
                SingleSheetRow(panel, members, onSimple, showCurrent);
                return null;
            }
            if (caps.HasFlag(SailCapability.SquareSheet))
            {
                SquareRow(panel, members, onDual, showCurrent);
                return null;
            }
            return caps.HasFlag(SailCapability.JibSheet) ? JibRows(panel, members, onDual, showCurrent) : null;
        }

        private static void SingleSheetRow(KitPanel panel, Func<IEnumerable<ICommonSailActions>> members, Action<string, float> pick, bool showCurrent)
        {
            var row = panel.Row();
            var buttons = new List<KitButton>();
            for (int i = 0; i < SheetNames.Length; i++)
            {
                string name = SheetNames[i];
                float target = i * 0.25f;
                var button = row.Button(name, () => pick(name, target));
                if (!Pictures)
                {
                    Abbreviate(button);
                    continue;
                }
                button.ShowPicture();
                button.Tip = "Sheet " + Eased[i] + (i > 0 && i < 4 ? " (" + name + ")" : "");
                buttons.Add(button);
            }
            if (!Pictures)
                return;

            // One sheet: the wind picks the side. Drawn on the side the sail is on, once it has stayed there.
            float side = 0f, turnedAt = -1f;
            Keep(row, () =>
            {
                var sails = members().OfType<SimpleSail>().Where(s => s.getRealSail() != null).ToList();
                float now = sails.Count > 0 ? SideOf(sails[0].getRealSail()) : 0f;
                if (side == 0f) side = now != 0f ? now : 1f;
                else if (now == 0f || now == side) turnedAt = -1f;
                else if (turnedAt < 0f) turnedAt = Time.unscaledTime;
                else if (Time.unscaledTime - turnedAt >= SideSeconds) { side = now; turnedAt = -1f; }

                for (int i = 0; i < buttons.Count; i++)
                {
                    float target = i * 0.25f;
                    buttons[i].Picture.Show(SailPictureKind.SingleSheet, SheetAngles[i] * side);
                    buttons[i].Picture.Current = showCurrent && sails.Count > 0 && sails.All(s => At(Length(s.getSheetWinch()), target));
                }
            });
        }

        private const float SideSeconds = 1.5f;

        /// <summary>-1 to port, 1 to starboard, 0 when the sail is too near the middle to say.</summary>
        private static float SideOf(Sail sail)
        {
            if (!sail.windcenter || !sail.shipRigidbody)
                return 0f;
            var off = sail.shipRigidbody.transform.InverseTransformVector(sail.windcenter.position - sail.transform.position);
            return Mathf.Abs(off.x) < 0.1f * new Vector2(off.x, off.z).magnitude ? 0f : Mathf.Sign(off.x);
        }

        private static void SquareRow(KitPanel panel, Func<IEnumerable<ICommonSailActions>> members,
                                      Action<string, DualSheetSail.DualSheetSailSubtype, float, float> pick, bool showCurrent)
        {
            bool nine = Pictures && SquareBrace.TryWidestSwing(members(), out float min, out float max) && SailPictures.NineSteps(min, max);
            var row = nine ? panel.Fan() : panel.Row();
            var set = new List<KeyValuePair<KitButton, SquareStep>>();
            foreach (var step in SailPictures.SquareSteps(nine))
            {
                var order = step;
                var button = Dual(row, order.Label, DualSheetSail.DualSheetSailSubtype.Square, order.Port, order.Starboard, pick);
                if (!Pictures) continue;
                button.ShowPicture();
                set.Add(new KeyValuePair<KitButton, SquareStep>(button, order));
            }
            if (!Pictures)
                return;

            Keep(row, () =>
            {
                var sails = members().OfType<DualSheetSail>().ToList();
                bool known = SquareBrace.TryWidestSwing(sails, out float least, out float most);
                foreach (var entry in set)
                {
                    var step = entry.Value;
                    float angle = known ? SailPictures.StepAngle(step, least, most) : 0f;
                    int degrees = Mathf.RoundToInt(Mathf.Abs(angle));
                    entry.Key.Picture.Show(SailPictureKind.SquareSheet, angle);
                    entry.Key.Tip = (degrees == 0 ? "Yard square" : "Yard braced " + degrees + "° to " + (angle < 0f ? "port" : "starboard"))
                        + " (" + step.Label + ")";
                    entry.Key.Picture.Current = showCurrent && sails.Count > 0 && sails.All(s =>
                    {
                        SquareBrace.Fit(s, step.Port, step.Starboard, out float port, out float starboard);
                        return At(Length(s.getPortSheetWinch()), port) && At(Length(s.getStarboardSheetWinch()), starboard);
                    });
                }
            });
        }

        private static KitPanel JibRows(KitPanel panel, Func<IEnumerable<ICommonSailActions>> members,
                                        Action<string, DualSheetSail.DualSheetSailSubtype, float, float> pick, bool showCurrent)
        {
            const DualSheetSail.DualSheetSailSubtype jib = DualSheetSail.DualSheetSailSubtype.Jib;
            if (!Pictures)
            {
                var port = panel.Row();
                for (int i = 0; i < 4; i++) Dual(port, JibNames[i] + " Port", jib, i * 0.25f, 1f, pick);
                Dual(panel.Row(), "Let Fly", jib, 1f, 1f, pick);
                var starboard = panel.Row();
                for (int i = 0; i < 4; i++) Dual(starboard, JibNames[i] + " Stbd", jib, 1f, i * 0.25f, pick);
                return null;
            }

            // From loose to port, through tight, to loose to starboard, as the sail would swing.
            var row = panel.Fan();
            var set = new List<KeyValuePair<KitButton, Vector2>>();
            for (int k = 0; k < 8; k++)
            {
                bool toPort = k < 4;
                int i = toPort ? 3 - k : k - 4;
                var sheets = toPort ? new Vector2(i * 0.25f, 1f) : new Vector2(1f, i * 0.25f);
                string name = JibNames[i] + (toPort ? " Port" : " Stbd");
                var button = Dual(row, name, jib, sheets.x, sheets.y, pick);
                button.ShowPicture().Show(SailPictureKind.JibSheet, JibAngles[i] * (toPort ? -1f : 1f));
                button.Tip = "Sheeted to " + (toPort ? "port, " : "starboard, ") + Eased[i] + " (" + name + ")";
                set.Add(new KeyValuePair<KitButton, Vector2>(button, sheets));
            }
            if (showCurrent)
                Keep(row, () =>
                {
                    var sails = members().OfType<DualSheetSail>().ToList();
                    foreach (var entry in set)
                        entry.Key.Picture.Current = sails.Count > 0 && sails.All(s =>
                            At(Length(s.getPortSheetWinch()), entry.Value.x) && At(Length(s.getStarboardSheetWinch()), entry.Value.y));
                });
            var last = panel.Row();
            Dual(last, "Let Fly", jib, 1f, 1f, pick);
            return last;
        }

        private static void Keep(KitPanel row, Action refresh)
        {
            row.Go.AddComponent<SailPictureUpdater>().Refresh = refresh;
            refresh();
        }

        private static bool At(float length, float target) => Mathf.Abs(length - target) <= SetTolerance; // never for NaN

        private static float Length(GPButtonRopeWinch winch) => winch && winch.rope ? winch.rope.currentLength : float.NaN;

        /// <summary>How far a sail is set (0 reefed, 1 fully), or NaN without a halyard.</summary>
        internal static float HalyardSet(ICommonSailActions sail)
        {
            var winch = sail.getHalyardWinch();
            float length = Length(winch);
            return winch && winch.rope is RopeControllerSailReef reef && reef.reverseReefing ? 1f - length : length;
        }

        /// <summary>The picture for one of the command wheel's orders to a sail; false when it has none and keeps its words.</summary>
        internal static bool TryWheelPicture(ICommonSailActions sail, WheelOption option, out SailPictureKind kind, out float value)
        {
            kind = SailPictureKind.SquareSheet;
            value = 0f;
            switch (option.Action)
            {
                case WheelAction.Halyard:
                    kind = HalyardKind(new[] { sail });
                    value = option.Target;
                    return true;
                case WheelAction.SimpleSheet:
                    // One sheet: drawn on the side the sail is on.
                    kind = SailPictureKind.SingleSheet;
                    value = SheetAngles[Mathf.Clamp(Mathf.RoundToInt(option.Target * 4f), 0, 4)] * (sail.getRealSail() && SideOf(sail.getRealSail()) < 0f ? -1f : 1f);
                    return true;
                case WheelAction.DualSheet when sail is DualSheetSail dual:
                    if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                    {
                        if (!SquareBrace.TrySwing(dual, out float min, out float max))
                            return false;
                        value = SailPictures.StepAngle(new SquareStep { Port = option.Target, Starboard = option.StarboardTarget }, min, max);
                        return true;
                    }
                    int eased = Mathf.RoundToInt(Mathf.Min(option.Target, option.StarboardTarget) * 4f);
                    if (eased >= JibAngles.Length)
                        return false; // let fly: on neither side
                    kind = SailPictureKind.JibSheet;
                    value = JibAngles[Mathf.Max(0, eased)] * (option.Target < option.StarboardTarget ? -1f : 1f);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The extra panels every one of these sails carries; None when they differ or any has none.</summary>
        private static StagedGaff CommonGaff(IEnumerable<ICommonSailActions> sails)
        {
            var common = StagedGaff.None;
            foreach (var sail in sails)
            {
                var gaff = MoreSails.GaffOf(sail.getRealSail());
                if (gaff == StagedGaff.None || common != StagedGaff.None && gaff != common) return StagedGaff.None;
                common = gaff;
            }
            return common;
        }

        /// <summary>The kind of sail most of these are, as a halyard picture.</summary>
        private static SailPictureKind HalyardKind(IEnumerable<ICommonSailActions> sails)
        {
            var gaff = CommonGaff(sails);
            if (gaff != StagedGaff.None)
                return gaff == StagedGaff.Ringtail ? SailPictureKind.RingtailGaffHalyard : SailPictureKind.TopsailGaffHalyard;
            int jibs = 0, squares = 0, singles = 0;
            foreach (var sail in sails)
            {
                if (sail is DualSheetSail dual)
                {
                    if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib) jibs++;
                    else squares++;
                }
                else if (sail is SimpleSail) singles++;
            }
            return squares > 0 && squares >= jibs && squares >= singles ? SailPictureKind.SquareHalyard
                : jibs > 0 && jibs >= singles ? SailPictureKind.JibHalyard
                : SailPictureKind.SingleHalyard;
        }

        private static KitButton Dual(KitPanel row, string label, DualSheetSail.DualSheetSailSubtype subtype, float port, float starboard,
                                      Action<string, DualSheetSail.DualSheetSailSubtype, float, float> onDualSheet) =>
            Abbreviate(row.Button(label, () => onDualSheet(label, subtype, port, starboard)));
    }
}
