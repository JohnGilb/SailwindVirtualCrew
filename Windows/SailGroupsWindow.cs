using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Sail Groups (architecture step 10: a kit view). The group list, the selected group's rename row, its locker
    /// actions and its halyard/sheet/trim ladders. The ladders depend on the selected group's common capabilities,
    /// which <see cref="Refresh"/> samples, rebuilding when they change.
    /// </summary>
    public sealed class SailGroupsWindow : KitWindow
    {
        public override string WindowKey => "SailGroupsWindow";
        protected override string Title => "Sail Groups";
        protected override Rect DefaultRect => new Rect(440, 20, 440, 560);
        // Wide, the group list and the selected group's orders sit side by side.
        protected override float[] WidthBreakpoints => WideLayout;
        private static readonly float[] WideLayout = { 700f };

        private SailGroupMembersWindow _membersWindow;

        private string groupNameBuffer = "";
        private bool   _renamingGroup  = false;

        // Sampled in Refresh (GetCommonCapabilities walks the members), so StructureVersion stays cheap.
        private SailCapability _caps;

        private KitButton _membersButton;
        private readonly List<KitButton> _groupButtons = new List<KitButton>();
        private readonly List<KitButton> _deleteButtons = new List<KitButton>();
        private readonly List<SailGroup> _builtGroups = new List<SailGroup>();
        private KitLabel _lockerLabel;
        private KitPanel _lockerRow;
        private KitButton _storeButton, _restoreButton;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override int StructureVersion
        {
            get
            {
                var manager = Manager;
                var groups = manager.SailGroups;
                var selected = manager.SelectedGroup;
                if (selected != null && !groups.Contains(selected))
                {
                    // As the IMGUI window did each frame: a deleted group drops the selection.
                    manager.SelectedGroup = null;
                    selected = null;
                    groupNameBuffer = "";
                    _renamingGroup = false;
                }

                int hash = groups.Count;
                for (int i = 0; i < groups.Count; i++)
                    hash = hash * 31 + groups[i].GetHashCode();
                hash = hash * 31 + (selected != null ? selected.GetHashCode() : 0);
                hash = hash * 31 + (_renamingGroup ? 1 : 0);
                hash = hash * 31 + (GetMembersWindow() != null ? 1 : 0);
                return hash;
            }
        }

        protected override void Build(KitPanel body)
        {
            var manager = Manager;
            var selectedGroup = manager.SelectedGroup;
            if (selectedGroup != null)
                _caps = selectedGroup.GetCommonCapabilities(manager.AllSails);

            // Wide, the list and the selected group's orders get a column each.
            KitPanel list = body, detail = body;
            if (WidthTier > 0 && selectedGroup != null)
                body.Split(out list, out detail, 1f, 1.4f);

            // ── Group list ──────────────────────────────────────────────────
            _membersButton = null;
            if (GetMembersWindow() != null)
                _membersButton = list.Button("Show Group Members", () => GetMembersWindow()?.ToggleWindow());

            var header = list.Row();
            header.Label("Groups (click to select)", KitTextStyle.Plain);
            header.Button("New Group", () =>
            {
                var newGroup = Manager.CreateSailGroup("New Group");
                Manager.SelectedGroup = newGroup;
                groupNameBuffer       = newGroup.Name;
                _renamingGroup        = true;
            }, 110);

            _groupButtons.Clear();
            _deleteButtons.Clear();
            _builtGroups.Clear();
            foreach (var group in manager.SailGroups)
            {
                var g = group;
                var row = list.Row();
                _builtGroups.Add(g);
                _groupButtons.Add(row.Button(g.Name, () => SelectOrDeselect(g)));
                _deleteButtons.Add(row.Button("X", () => DeleteGroup(g), 28));
            }

            // ── Selected-group detail ───────────────────────────────────────
            _lockerLabel = null;
            _lockerRow = null;
            _storeButton = _restoreButton = null;
            if (selectedGroup == null)
                return;

            detail.Space(2);

            if (!_renamingGroup)
            {
                detail.Button("Rename", () =>
                {
                    _renamingGroup  = true;
                    groupNameBuffer = selectedGroup.Name;
                }, 80);
            }
            else
            {
                var row = detail.Row();
                Field(row, groupNameBuffer, v => groupNameBuffer = v ?? "");
                row.Button("Set", () =>
                {
                    if (groupNameBuffer.Trim().Length > 0)
                    {
                        selectedGroup.Name = groupNameBuffer.Trim();
                        _renamingGroup     = false;
                    }
                }, 46);
            }

            BuildGroupCommandPanel(detail, selectedGroup, _caps);
        }

        protected override void Refresh()
        {
            var manager = Manager;
            var selectedGroup = manager.SelectedGroup;

            var membersWindow = GetMembersWindow();
            if (_membersButton != null && membersWindow != null)
                _membersButton.Set(membersWindow.IsVisible ? "Hide Group Members" : "Show Group Members");

            for (int i = 0; i < _builtGroups.Count; i++)
            {
                var group = _builtGroups[i];
                _groupButtons[i].Set(group.Name);
                _groupButtons[i].Selected = group == selectedGroup;
                _deleteButtons[i].Interactable = !group.IsAllSails;
            }

            if (selectedGroup == null)
                return;

            var sails = manager.AllSails;
            var caps = selectedGroup.GetCommonCapabilities(sails);
            if (caps != _caps)
            {
                _caps = caps;
                RequestRebuild();
            }

            if (_lockerRow != null)
            {
                var members = selectedGroup.GetMembers(sails).ToList();
                bool canStoreAll = members.Count > 0 && members.All(SailStorageService.CanStore);
                bool canRestoreAll = members.Count > 0 && members.All(s => s is StowedSail
                    && !manager.HasPendingRequestForSailIdentifier(s.getDefaultIdentifier()));
                bool any = canStoreAll || canRestoreAll;
                _lockerLabel.Visible = any;
                _lockerRow.Visible = any;
                _storeButton.Visible = canStoreAll;
                _restoreButton.Visible = canRestoreAll;
            }
        }

        private void SelectOrDeselect(SailGroup group)
        {
            var manager = Manager;
            if (group == manager.SelectedGroup) { manager.SelectedGroup = null; groupNameBuffer = ""; _renamingGroup = false; }
            else                                { manager.SelectedGroup = group; groupNameBuffer = group.Name; _renamingGroup = false; }
        }

        private void DeleteGroup(SailGroup group)
        {
            if (group.IsAllSails)
                return;
            var manager = Manager;
            if (manager.SelectedGroup == group) { groupNameBuffer = ""; _renamingGroup = false; }
            manager.DeleteSailGroup(group); // also clears SelectedGroup if needed
        }

        // ── Group command panel ─────────────────────────────────────────────

        private void BuildGroupCommandPanel(KitPanel body, SailGroup group, SailCapability caps)
        {
            BuildGroupStorageActions(body, group);

            if (caps == SailCapability.None) return;

            if (caps.HasFlag(SailCapability.Halyard))
            {
                body.Label("Halyard:", KitTextStyle.Plain);
                var row = body.Row();
                HalyardButton(row, "Reef", group, 0.00f);
                HalyardButton(row, "1/4",  group, 0.25f);
                HalyardButton(row, "1/2",  group, 0.50f);
                HalyardButton(row, "3/4",  group, 0.75f);
                HalyardButton(row, "Full", group, 1.00f);
            }

            if (caps.HasFlag(SailCapability.SimpleSheet))
            {
                body.Label("Sheet:", KitTextStyle.Plain);
                var row = body.Row();
                SimpleSheetButton(row, "Hard",    group, 0.00f);
                SimpleSheetButton(row, "1/4",     group, 0.25f);
                SimpleSheetButton(row, "1/2",     group, 0.50f);
                SimpleSheetButton(row, "3/4",     group, 0.75f);
                SimpleSheetButton(row, "Let Fly", group, 1.00f);
                var adjust = body.Row();
                RelativeSheetButton(adjust, "Harden Up", group, -0.10f);
                RelativeSheetButton(adjust, "Ease Out",  group,  0.10f);
                TrimButton(adjust, group);

                // Breathing Lateens, when every sail in the group is one of its lateens.
                if (caps.HasFlag(SailCapability.Lateen))
                    BuildLateenCommands(body, group);
            }
            else if (caps.HasFlag(SailCapability.SquareSheet))
            {
                body.Label("Sheet:", KitTextStyle.Plain);
                var row = body.Row();
                DualSheetButton(row, "Full Port", group, DualSheetSail.DualSheetSailSubtype.Square, 0.00f, 1.00f);
                DualSheetButton(row, "1/2 Port",  group, DualSheetSail.DualSheetSailSubtype.Square, 0.25f, 0.75f);
                DualSheetButton(row, "Ahead",     group, DualSheetSail.DualSheetSailSubtype.Square, 0.50f, 0.50f);
                DualSheetButton(row, "1/2 Stbd",  group, DualSheetSail.DualSheetSailSubtype.Square, 0.75f, 0.25f);
                DualSheetButton(row, "Full Stbd", group, DualSheetSail.DualSheetSailSubtype.Square, 1.00f, 0.00f);
                TrimButton(body.Row(), group);
            }
            else if (caps.HasFlag(SailCapability.JibSheet))
            {
                body.Label("Sheet:", KitTextStyle.Plain);
                var port = body.Row();
                DualSheetButton(port, "Full Port", group, DualSheetSail.DualSheetSailSubtype.Jib, 0.00f, 1.00f);
                DualSheetButton(port, "3/4 Port",  group, DualSheetSail.DualSheetSailSubtype.Jib, 0.25f, 1.00f);
                DualSheetButton(port, "1/2 Port",  group, DualSheetSail.DualSheetSailSubtype.Jib, 0.50f, 1.00f);
                DualSheetButton(port, "1/4 Port",  group, DualSheetSail.DualSheetSailSubtype.Jib, 0.75f, 1.00f);
                DualSheetButton(body.Row(), "Let Fly", group, DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 1.00f);
                var stbd = body.Row();
                DualSheetButton(stbd, "Full Stbd", group, DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.00f);
                DualSheetButton(stbd, "3/4 Stbd",  group, DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.25f);
                DualSheetButton(stbd, "1/2 Stbd",  group, DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.50f);
                DualSheetButton(stbd, "1/4 Stbd",  group, DualSheetSail.DualSheetSailSubtype.Jib, 1.00f, 0.75f);
                TrimButton(body.Row(), group);
            }
            else if (caps.HasFlag(SailCapability.Trim))
            {
                TrimButton(body.Row(), group);
            }
        }

        // ── Group button helpers ────────────────────────────────────────────

        /// <summary>The locker row; which of its buttons show is decided in <see cref="Refresh"/>.</summary>
        private void BuildGroupStorageActions(KitPanel body, SailGroup group)
        {
            _lockerLabel = body.Label("Locker:", KitTextStyle.Plain);
            _lockerRow = body.Row();
            _storeButton = _lockerRow.Button("Store Sails", () =>
            {
                var manager = Manager;
                var members = group.GetMembers(manager.AllSails).ToList();
                if (members.Count == 0 || !members.All(SailStorageService.CanStore))
                    return;
                foreach (var sail in members)
                    manager.AddSailStorageRequest(new SailStorageTask(sail));
            });
            _restoreButton = _lockerRow.Button("Restore Sails", () =>
            {
                var manager = Manager;
                var members = group.GetMembers(manager.AllSails).ToList();
                if (members.Count == 0 || !members.All(s => s is StowedSail
                        && !manager.HasPendingRequestForSailIdentifier(s.getDefaultIdentifier())))
                    return;
                foreach (var stowed in members.OfType<StowedSail>())
                    manager.AddSailStorageRequest(new SailStorageTask(stowed.Data));
            });
            _lockerLabel.Visible = false;
            _lockerRow.Visible = false;
        }

        private static void HalyardButton(KitPanel row, string label, SailGroup group, float target)
        {
            KitSailCommandPalette.Abbreviate(row.Button(label, () =>
            {
                var manager = Manager;
                foreach (var sail in group.GetMembers(manager.AllSails))
                {
                    if (sail.getRealSail() == null || sail.getHalyardWinch() == null)
                        continue;
                    manager.AddWorkRequest(new SailWorkTask(sail, "Halyard " + label,
                        new WinchTarget(sail.getHalyardWinch(), target)));
                }
            }));
        }

        private static void SimpleSheetButton(KitPanel row, string label, SailGroup group, float target)
        {
            KitSailCommandPalette.Abbreviate(row.Button(label, () =>
            {
                var manager = Manager;
                foreach (var sail in group.GetMembers(manager.AllSails).OfType<SimpleSail>())
                {
                    if (sail.getRealSail() == null || sail.getSheetWinch() == null)
                        continue;
                    manager.AddWorkRequest(new SailWorkTask(sail, "Sheet " + label,
                        new WinchTarget(sail.getSheetWinch(), target)));
                }
            }));
        }

        private static void RelativeSheetButton(KitPanel row, string label, SailGroup group, float delta)
        {
            KitSailCommandPalette.Abbreviate(row.Button(label, () =>
            {
                var manager = Manager;
                foreach (var sail in group.GetMembers(manager.AllSails).OfType<SimpleSail>())
                {
                    var winch  = sail.getSheetWinch();
                    if (sail.getRealSail() == null || winch == null || winch.rope == null)
                        continue;
                    manager.AddWorkRequest(new SailWorkTask(sail, "Sheet " + label,
                        WinchTarget.Relative(winch, delta)));
                }
            }));
        }

        /// <summary>Breathing Lateens' orders for a group of its lateens: dip the yard, yard pitch and sheet ease.</summary>
        private static void BuildLateenCommands(KitPanel body, SailGroup group)
        {
            KitSailCommandPalette.Abbreviate(body.Row().Button("Dip Yard", () =>
            {
                var manager = Manager;
                foreach (var sail in LateenMembers(manager, group))
                    if (sail.getHalyardWinch() != null)
                        manager.AddLateenDipRequest(new LateenDipTask(sail));
            }));

            body.Label("Yard Pitch:", KitTextStyle.Plain);
            LateenSetRow(body.Row(), group, LateenSetTask.Control.Pitch, "Horizontal", "Vertical");
            body.Label("Sheet Ease:", KitTextStyle.Plain);
            LateenSetRow(body.Row(), group, LateenSetTask.Control.Ease, "Flat", "Scooped");
        }

        private static void LateenSetRow(KitPanel row, SailGroup group, LateenSetTask.Control what, string zero, string one)
        {
            string[] names = { zero, "1/4", "1/2", "3/4", one };
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                float target = i * 0.25f;
                KitSailCommandPalette.Abbreviate(row.Button(name, () =>
                {
                    var manager = Manager;
                    foreach (var sail in LateenMembers(manager, group))
                    {
                        var winch = what == LateenSetTask.Control.Pitch ? sail.getHalyardWinch() : sail.getSheetWinch();
                        if (winch != null)
                            manager.AddLateenSetRequest(new LateenSetTask(sail, what, target, name));
                    }
                }));
            }
        }

        private static IEnumerable<SimpleSail> LateenMembers(VirtualCrewManager manager, SailGroup group) =>
            group.GetMembers(manager.AllSails).OfType<SimpleSail>()
                 .Where(s => s.getRealSail() != null && BreathingLateens.Handles(s));

        private static void DualSheetButton(KitPanel row, string label, SailGroup group,
                                            DualSheetSail.DualSheetSailSubtype subtype,
                                            float portTarget, float starboardTarget)
        {
            KitSailCommandPalette.Abbreviate(row.Button(label, () =>
            {
                var manager = Manager;
                foreach (var sail in group.GetMembers(manager.AllSails).OfType<DualSheetSail>()
                                          .Where(s => s.getSubtype() == subtype))
                {
                    if (sail.getRealSail() == null)
                        continue;
                    if (sail.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                    {
                        if (sail.getPortSheetWinch() != null && sail.getStarboardSheetWinch() != null)
                            manager.AddWorkRequest(new SailWorkTask(sail, "Square Sheet " + label,
                                new WinchTarget(sail.getPortSheetWinch(), portTarget),
                                new WinchTarget(sail.getStarboardSheetWinch(), starboardTarget))
                            {
                                RequiresTwoDeckhands = true
                            });
                        continue;
                    }
                    if (sail.getPortSheetWinch() != null)
                        manager.AddWorkRequest(new SailWorkTask(sail, "Port Sheet " + label,
                        new WinchTarget(sail.getPortSheetWinch(), portTarget)));
                    if (sail.getStarboardSheetWinch() != null)
                        manager.AddWorkRequest(new SailWorkTask(sail, "Starboard Sheet " + label,
                        new WinchTarget(sail.getStarboardSheetWinch(), starboardTarget)));
                }
            }));
        }

        private static void TrimButton(KitPanel row, SailGroup group)
        {
            KitSailCommandPalette.Abbreviate(row.Button("Trim", () =>
            {
                var manager = Manager;
                foreach (var sail in group.GetMembers(manager.AllSails))
                {
                    if (sail is SimpleSail simple)
                        manager.AddTrimRequest(new TrimTask(simple));
                    else if (sail is DualSheetSail dual)
                    {
                        if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Jib)
                            manager.AddJibTrimRequest(new JibTrimTask(dual));
                        else if (dual.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
                            manager.AddSquareTrimRequest(new SquareTrimTask(dual));
                    }
                }
            }));
        }

        private SailGroupMembersWindow GetMembersWindow()
        {
            if (_membersWindow == null)
                _membersWindow = GetComponent<SailGroupMembersWindow>();
            return _membersWindow;
        }
    }
}
