using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class FavoriteActionsWindow : KitWindow
    {
        public override string WindowKey => "FavoriteActionsWindow";
        protected override string Title => "Favorite Actions";
        protected override Rect DefaultRect => new Rect(20, 840, 500, 560);

        // Every sail as the selected favorite leaves it
        internal override ShipPreviewSource ShipPreview => new ShipPreviewSource
        {
            Caption = () => _selectedAction == null ? "No Favorite Selected" : "Sails Then: " + _selectedAction.DisplayName,
            State = sail => _selectedAction != null && Manager.GetFavoriteOrders(_selectedAction).TryGetValue(sail, out var orders)
                ? KitRigPicture.FromOrders(sail, orders, 0) : null,
            Marked = sail => _selectedGroup != null && _selectedGroup.Contains(sail),
            Clicked = sail =>
            {
                _selectedGroup = KitRigPicture.NextGroup(Manager, sail, _selectedGroup);
                _shape = ComputeShape(Manager);
            },
        };
        // Wide, the favorite being edited sits beside the list.
        protected override float[] WidthBreakpoints => WideLayout;
        private static readonly float[] WideLayout = { 820f };

        private string _captureActionId;
        private int _captureEndedFrame = -1;
        private FavoriteAction _selectedAction;
        private SailGroup _selectedGroup;
        private string _newActionName = "New Favorite";
        private string _selectedActionNameBuffer = "";

        // What the widgets were built for (the favorites, the groups, the selection and the palette's shape).
        // Worked out in Refresh and on selection, so the per-frame structure check stays free.
        private int _shape;

        private KitLabel _captureHint;
        private readonly List<KeyValuePair<FavoriteAction, KitButton>> _actionButtons = new List<KeyValuePair<FavoriteAction, KitButton>>();
        private readonly List<KeyValuePair<SailGroup, KitButton>> _groupButtons = new List<KeyValuePair<SailGroup, KitButton>>();
        private KitLabel _legacy;
        private KitButton _dropAnchor, _raiseAnchor, _moorPort, _moorStarboard;
        private KitLabel _commandsLabel;

        private static KeyCode[] _keyCodes;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override int StructureVersion => _shape;

        /// <summary>
        /// True while the player is binding a key to a favorite; the hotkeys pause meanwhile (and on the frame the
        /// binding key is pressed, so it does not also run the favorite).
        /// </summary>
        internal bool IsCapturingHotkey => !string.IsNullOrEmpty(_captureActionId) || Time.frameCount == _captureEndedFrame;

        protected override void Build(KitPanel body)
        {
            var mgr = Manager;
            var actions = mgr.FavoriteActions;
            _actionButtons.Clear();
            _groupButtons.Clear();
            _legacy = null;
            _dropAnchor = _raiseAnchor = _moorPort = _moorStarboard = null;
            _commandsLabel = null;

            KitPanel editor = body;
            if (WidthTier > 0 && _selectedAction != null && actions.Count > 0)
                body.Split(out body, out editor, 1f, 1.2f);

            body.Space(4);

            // Create
            var create = FixedRow(body);
            Field(create, _newActionName, v => _newActionName = v);
            create.Button("Create", () =>
            {
                var action = Manager.CreateFavoriteAction(_newActionName.Trim());
                _newActionName = "New Favorite";
                SelectAction(action);
                RequestRebuild(); // the name field shows "New Favorite" again
            }, 80);

            _captureHint = body.Label("Press a key. Esc cancels, Backspace clears.");

            if (actions.Count == 0)
            {
                body.Label("No favorite actions yet.");
                return;
            }

            for (int i = 0; i < actions.Count; i++)
            {
                var action = actions[i];
                var row = FixedRow(body);
                var select = row.Button(action.DisplayName, () => SelectAction(action == _selectedAction ? null : action));
                row.Button("Run", () => Manager.InvokeFavoriteAction(action), 48);
                row.Button("Set Key", () => _captureActionId = action.id).Short("Key").Prefer(70f);
                row.Button("X", () => Remove(action), 28);
                _actionButtons.Add(new KeyValuePair<FavoriteAction, KitButton>(action, select));
            }

            body.Space(6);
            if (_selectedAction != null)
                BuildSelectedActionEditor(editor, mgr);
        }

        private void BuildSelectedActionEditor(KitPanel body, VirtualCrewManager mgr)
        {
            body.Label("Editing Favorite");
            var rename = FixedRow(body);
            Field(rename, _selectedActionNameBuffer, v => _selectedActionNameBuffer = v);
            rename.Button("Rename", () => Manager.SetFavoriteActionName(_selectedAction, _selectedActionNameBuffer), 80);

            _legacy = body.Label("Legacy favorite. Editing it here converts it to a custom favorite.");

            // Ship orders
            body.Label("Ship Orders");
            var anchors = body.Row();
            _dropAnchor = ShipActionButton(anchors, FavoriteShipAction.DropAnchor, a => a.dropAnchor);
            _raiseAnchor = ShipActionButton(anchors, FavoriteShipAction.RaiseAnchor, a => a.raiseAnchor);
            var moor = body.Row();
            _moorPort = ShipActionButton(moor, FavoriteShipAction.MoorPort, a => a.moorPort);
            _moorStarboard = ShipActionButton(moor, FavoriteShipAction.MoorStarboard, a => a.moorStarboard);

            // Group picker
            body.Label("Groups (click to edit)");
            foreach (var group in mgr.SailGroups)
            {
                var g = group;
                var button = body.Button(group.Name, () =>
                {
                    _selectedGroup = g == _selectedGroup ? null : g;
                    _shape = ComputeShape(Manager); // rebuilds with (or without) the group's commands
                });
                _groupButtons.Add(new KeyValuePair<SailGroup, KitButton>(group, button));
            }

            body.Space(4);

            // Group commands
            if (_selectedGroup == null)
            {
                body.Label("Select a group to add Halyard and Sheet actions.");
                return;
            }

            _commandsLabel = body.Label("");
            KitSailCommandPalette.Build(
                body,
                mgr,
                _selectedGroup,
                includeTrim: true,
                onHalyard: (label, target) => Manager.SetFavoriteActionHalyard(_selectedAction, _selectedGroup, target),
                onSimpleSheet: (label, target) => Manager.SetFavoriteActionSimpleSheet(_selectedAction, _selectedGroup, target),
                onDualSheet: (label, subtype, portTarget, starboardTarget) =>
                    Manager.SetFavoriteActionDualSheet(_selectedAction, _selectedGroup, portTarget, starboardTarget),
                onTrim: () => Manager.SetFavoriteActionTrim(_selectedAction, _selectedGroup),
                onLateen: (what, label, target) => Manager.SetFavoriteActionLateen(_selectedAction, _selectedGroup, what, target));

            body.Space(4);
            body.Button("Clear this group from favorite", () => Manager.ClearFavoriteActionGroup(_selectedAction, _selectedGroup));
        }

        // A row whose fixed-width buttons keep their widths (the flexible widgets take the rest).
        private static KitPanel FixedRow(KitPanel body)
        {
            var row = body.Row();
            row.Go.GetComponent<UnityEngine.UI.HorizontalLayoutGroup>().childForceExpandWidth = false;
            return row;
        }

        // "Add X" / "Remove X": the caption follows the favorite in Refresh.
        private KitButton ShipActionButton(KitPanel row, FavoriteShipAction kind, Func<FavoriteAction, bool> enabled)
        {
            return row.Button("", () =>
            {
                if (_selectedAction != null)
                    Manager.SetFavoriteShipAction(_selectedAction, kind, !enabled(_selectedAction));
            });
        }

        private void Remove(FavoriteAction remove)
        {
            if (_captureActionId == remove.id)
                _captureActionId = null;
            if (_selectedAction == remove)
            {
                _selectedAction = null;
                _selectedGroup = null;
                _selectedActionNameBuffer = "";
            }
            Manager.RemoveFavoriteAction(remove);
            _shape = ComputeShape(Manager);
        }

        private void SelectAction(FavoriteAction action)
        {
            _selectedAction = action;
            _selectedGroup = null;
            _selectedActionNameBuffer = action != null ? action.DisplayName : "";
            _shape = ComputeShape(Manager);
            RequestRebuild(); // the name field shows the new buffer even if the shape matches
        }

        protected override void Refresh()
        {
            var mgr = Manager;
            if (_selectedAction != null && !Contains(mgr.FavoriteActions, _selectedAction))
            {
                _selectedAction = null;
                _selectedGroup = null;
                _selectedActionNameBuffer = "";
            }

            int shape = ComputeShape(mgr);
            if (shape != _shape)
            {
                _shape = shape;
                return; // the structure check rebuilds on the next frame and refreshes then
            }

            _captureHint.Visible = !string.IsNullOrEmpty(_captureActionId);

            for (int i = 0; i < _actionButtons.Count; i++)
            {
                var action = _actionButtons[i].Key;
                var button = _actionButtons[i].Value;
                button.Set(action.DisplayName + "  [" + action.HotkeyLabel + "]");
                button.Selected = action == _selectedAction;
            }

            if (_selectedAction == null)
                return;

            _legacy.Visible = !_selectedAction.IsCustom;
            _dropAnchor.Set((_selectedAction.dropAnchor ? "Remove " : "Add ") + "Drop Anchor");
            _raiseAnchor.Set((_selectedAction.raiseAnchor ? "Remove " : "Add ") + "Raise Anchor");
            _moorPort.Set((_selectedAction.moorPort ? "Remove " : "Add ") + "Moor Port");
            _moorStarboard.Set((_selectedAction.moorStarboard ? "Remove " : "Add ") + "Moor Starboard");

            for (int i = 0; i < _groupButtons.Count; i++)
            {
                var group = _groupButtons[i].Key;
                var button = _groupButtons[i].Value;
                button.Set(group.Name + GetFavoriteGroupSummary(mgr, group));
                button.Selected = group == _selectedGroup;
            }

            if (_commandsLabel != null && _selectedGroup != null)
                _commandsLabel.Set("Commands: " + _selectedGroup.Name);
        }

        private int ComputeShape(VirtualCrewManager mgr)
        {
            var actions = mgr.FavoriteActions;
            int hash = actions.Count;
            for (int i = 0; i < actions.Count; i++)
                hash = hash * 31 + RuntimeHelpers.GetHashCode(actions[i]);
            hash = hash * 31 + (_selectedAction == null ? 0 : RuntimeHelpers.GetHashCode(_selectedAction));
            if (_selectedAction != null)
            {
                var groups = mgr.SailGroups;
                hash = hash * 31 + groups.Count;
                for (int i = 0; i < groups.Count; i++)
                    hash = hash * 31 + RuntimeHelpers.GetHashCode(groups[i]);
                hash = hash * 31 + (_selectedGroup == null ? 0 : RuntimeHelpers.GetHashCode(_selectedGroup));
                hash = hash * 31 + KitSailCommandPalette.StructureKey(mgr, _selectedGroup);
            }
            return hash;
        }

        private static bool Contains(IReadOnlyList<FavoriteAction> actions, FavoriteAction action)
        {
            for (int i = 0; i < actions.Count; i++)
                if (actions[i] == action)
                    return true;
            return false;
        }

        // ------------------------------------------------------------------ key binding

        protected override void Update()
        {
            base.Update();
            if (!string.IsNullOrEmpty(_captureActionId) && IsVisible && WindowLayoutUtility.ModLayerVisible && Input.anyKeyDown)
                CapturePendingKey();
        }

        private void CapturePendingKey()
        {
            // Keyboard keys only (mouse buttons and joystick buttons start at Mouse0), as the IMGUI KeyDown event was.
            if (_keyCodes == null)
                _keyCodes = (KeyCode[])Enum.GetValues(typeof(KeyCode));
            KeyCode pressed = KeyCode.None;
            for (int i = 0; i < _keyCodes.Length; i++)
            {
                var key = _keyCodes[i];
                if (key == KeyCode.None || key >= KeyCode.Mouse0)
                    continue;
                if (Input.GetKeyDown(key))
                {
                    pressed = key;
                    break;
                }
            }
            if (pressed == KeyCode.None)
                return;

            var mgr = Manager;
            var actions = mgr.FavoriteActions;
            FavoriteAction action = null;
            for (int i = 0; i < actions.Count; i++)
                if (actions[i].id == _captureActionId) { action = actions[i]; break; }

            if (action != null && pressed != KeyCode.Escape)
            {
                if (pressed == KeyCode.Backspace || pressed == KeyCode.Delete)
                    mgr.SetFavoriteActionKey(action, KeyCode.None);
                else
                    mgr.SetFavoriteActionKey(action, pressed);
            }

            _captureActionId = null;
            _captureEndedFrame = Time.frameCount;
            AfterInput();
        }

        // ------------------------------------------------------------------ summaries

        private string GetFavoriteGroupSummary(VirtualCrewManager mgr, SailGroup group)
        {
            if (!mgr.TryGetFavoriteActionTargets(_selectedAction, group, out StandingOrderTargets targets))
                return "";

            var parts = new List<string>();
            if (targets.HasHalyard)
                parts.Add("[H:" + FormatHalyardTarget(targets.Halyard) + "]");

            string sheet = GetSheetLabel(group, targets);
            if (!string.IsNullOrEmpty(sheet))
                parts.Add("[S:" + sheet + "]");
            if (targets.HasTrim)
                parts.Add("[T:Trim]");
            if (targets.HasPitch)
                parts.Add("[P:" + KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Pitch, targets.Pitch) + "]");
            if (targets.HasEase)
                parts.Add("[E:" + KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Ease, targets.Ease) + "]");

            return parts.Count == 0 ? "" : " " + string.Join(" ", parts.ToArray());
        }

        private static string GetSheetLabel(SailGroup group, StandingOrderTargets targets)
        {
            bool hasSimple = targets.HasSimpleSheet;
            bool hasDual = targets.HasPortSheet || targets.HasStarboardSheet;
            if (hasSimple && hasDual)
                return "Mixed";
            if (hasSimple)
                return FormatSimpleSheetTarget(targets.SimpleSheet);
            if (!hasDual)
                return null;
            if (!targets.HasPortSheet || !targets.HasStarboardSheet)
                return "Mixed";

            return "P" + FormatPercent(targets.PortSheet) + "/S" + FormatPercent(targets.StarboardSheet);
        }

        private static string FormatHalyardTarget(float target)
        {
            if (Approximately(target, 0.00f)) return "Reef";
            if (Approximately(target, 0.25f)) return "1/4";
            if (Approximately(target, 0.50f)) return "1/2";
            if (Approximately(target, 0.75f)) return "3/4";
            if (Approximately(target, 1.00f)) return "Full";
            return FormatPercent(target);
        }

        private static string FormatSimpleSheetTarget(float target)
        {
            if (Approximately(target, 0.00f)) return "Hard";
            if (Approximately(target, 0.25f)) return "1/4";
            if (Approximately(target, 0.50f)) return "1/2";
            if (Approximately(target, 0.75f)) return "3/4";
            if (Approximately(target, 1.00f)) return "Let Fly";
            return FormatPercent(target);
        }

        private static bool Approximately(float value, float target)
        {
            return Mathf.Abs(value - target) <= 0.01f;
        }

        private static string FormatPercent(float target)
        {
            return Mathf.RoundToInt(Mathf.Clamp01(target) * 100f) + "%";
        }
    }
}
