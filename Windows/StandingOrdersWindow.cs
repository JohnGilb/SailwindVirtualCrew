using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class StandingOrdersWindow : KitWindow
    {
        public override string WindowKey => "StandingOrdersWindow";
        protected override string Title => "Standing Orders";
        protected override Rect DefaultRect => new Rect(860, 340, 460, 620);

        // Every sail under the selected state's orders
        internal override ShipPreviewSource ShipPreview => new ShipPreviewSource
        {
            Caption = () => "Sails Then: " + WindAngleUtils.GetStateLabel(_selectedState),
            WindFrom = () => Core.RigPicture.WindFrom(_selectedState),
            State = sail => KitRigPicture.FromOrders(sail,
                Manager.TryGetStandingOrderTargets(_selectedState, sail, out var orders) ? orders : null, Core.RigPicture.LeeSide(_selectedState)),
            Marked = sail => _selectedGroup != null && _selectedGroup.Contains(sail),
            Clicked = sail =>
            {
                _selectedGroup = KitRigPicture.NextGroup(Manager, sail, _selectedGroup);
                _shape = ComputeShape(Manager);
            },
        };
        // Wide, the selected group's sail positions sit beside the wind states and groups.
        protected override float[] WidthBreakpoints => Layouts;
        // Room for a tack and its buttons on one line; for the list and the detail side by side.
        private static readonly float[] Layouts = { 440f, 780f };

        private SailGroup _selectedGroup;
        private StandingOrderWindState _selectedState = StandingOrderWindState.PortClose;

        // What the widgets were built for: the groups (count and identity) and the palette's shape. Worked out in
        // Refresh so the per-frame structure check stays free.
        private int _shape;

        private readonly List<KeyValuePair<StandingOrderWindState, KitButton>> _stateButtons =
            new List<KeyValuePair<StandingOrderWindState, KitButton>>();
        private readonly List<KeyValuePair<SailGroup, KitButton>> _groupButtons = new List<KeyValuePair<SailGroup, KitButton>>();
        private KitLabel _editing;
        private KitButton _clear;
        private KitButton _asNow;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override int StructureVersion => _shape;

        protected override void Build(KitPanel body)
        {
            var manager = Manager;
            _stateButtons.Clear();
            _groupButtons.Clear();
            _editing = null;
            _clear = null;
            _asNow = null;

            KitPanel detail = body;
            bool split = WidthTier > 1 && _selectedGroup != null;
            if (split)
                body.Split(out body, out detail, 1f, 1f);
            _tacksOnOneLine = WidthTier > 0 && !split;

            body.Space(4);

            // Wind direction
            body.Label("Wind Direction");
            var port = body.Row();
            StateButton(port, "Port Close", StandingOrderWindState.PortClose, "P Close", "P Cl");
            StateButton(port, "Port Beam", StandingOrderWindState.PortBeam, "P Beam", "P Bm");
            StateButton(port, "Port Broad", StandingOrderWindState.PortBroad, "P Broad", "P Br");
            StateButton(port, "Port Run", StandingOrderWindState.PortRun, "P Run", "P Rn");
            // Each side ends with the tack that starts there: its orders with the wind still on the old side, those if
            // she sticks head to wind, and those once it is on the new one. The port one is above the mirror button, which copies it too.
            TackRow(body, "Tack from Port Close to Stbd Close", StandingOrderWindState.PortPreTack, StandingOrderWindState.PortInIrons, StandingOrderWindState.StbdPostTack);

            body.Button("Mirror All Port commands to Starboard", () => Manager.MirrorPortStandingOrdersToStarboard())
                .Short("Mirror Port to Starboard", "Mirror Port to Stbd", "Mirror P to S");

            var stbd = body.Row();
            StateButton(stbd, "Stbd Close", StandingOrderWindState.StbdClose, "S Close", "S Cl");
            StateButton(stbd, "Stbd Beam", StandingOrderWindState.StbdBeam, "S Beam", "S Bm");
            StateButton(stbd, "Stbd Broad", StandingOrderWindState.StbdBroad, "S Broad", "S Br");
            StateButton(stbd, "Stbd Run", StandingOrderWindState.StbdRun, "S Run", "S Rn");
            TackRow(body, "Tack from Stbd Close to Port Close", StandingOrderWindState.StbdPreTack, StandingOrderWindState.StbdInIrons, StandingOrderWindState.PortPostTack);

            body.Label("Special Triggers");
            var special = body.Row();
            StateButton(special, "Heel > 20°", StandingOrderWindState.HeelAbove20, "Heel 20", "H20");
            StateButton(special, "Heel > 30°", StandingOrderWindState.HeelAbove30, "Heel 30", "H30");
            StateButton(special, "Heel > 40°", StandingOrderWindState.HeelAbove40, "Heel 40", "H40");
            StateButton(special, "Water > 30%", StandingOrderWindState.WaterAbove30, "Water 30", "W30");

            // Each heel trigger can also ring the bell for a sleeping Captain, whatever orders it has.
            _wakeToggles.Clear();
            body.Label("Wake Captain");
            var wake = body.Row();
            WakeToggle(wake, "Heel > 20°", StandingOrderWindState.HeelAbove20);
            WakeToggle(wake, "Heel > 30°", StandingOrderWindState.HeelAbove30);
            WakeToggle(wake, "Heel > 40°", StandingOrderWindState.HeelAbove40);

            // Other mods' triggers (docs/CrewApi.md, First officer: triggers): a row of buttons per mod.
            var triggers = manager.ModTriggers;
            if (triggers != null)
                foreach (var group in triggers.Definitions.GroupBy(Core.StandingOrderTriggers.GroupOf))
                {
                    body.Label(group.Key);
                    KitPanel row = null;
                    int inRow = 0;
                    foreach (var d in group)
                    {
                        if (row == null || inRow == 3) { row = body.Row(); inRow = 0; }
                        inRow++;
                        StateButton(row, d.DisplayName, triggers.StateFor(d.Id));
                    }
                }

            // Operations a trigger also starts (docs/CrewApi.md, First officer: operations): toggled for the selected trigger.
            _operationButtons.Clear();
            _alsoStart = null;
            var operations = manager.Operations;
            if (operations != null && operations.Definitions.Count > 0)
            {
                _alsoStart = body.Label("");
                KitPanel row = null;
                int inRow = 0;
                foreach (var d in operations.Definitions)
                {
                    if (row == null || inRow == 2) { row = body.Row(); inRow = 0; }
                    inRow++;
                    string id = d.Id;
                    var button = row.Button(d.DisplayName, () =>
                    {
                        if (!WindAngleUtils.IsSpecialTrigger(_selectedState)) return;
                        bool on = Manager.StandingOrders.OperationsFor(_selectedState).Contains(id);
                        Manager.StandingOrders.SetOperation(_selectedState, id, !on);
                    });
                    _operationButtons.Add(new KeyValuePair<string, KitButton>(id, button));
                }
            }

            body.Space(6);

            // Group picker
            body.Label("Groups (click to edit)");
            foreach (var group in manager.SailGroups)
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

            // Selected group's commands
            if (_selectedGroup == null)
            {
                body.Label("Select a group to edit saved sail positions.");
                return;
            }

            _editing = detail.Label("");
            _asNow = detail.Button("As Now", () => Manager.SetStandingOrdersAsNow(_selectedState, _selectedGroup));
            _asNow.Tip = "Save how these sails are set now, each sail its own";
            KitSailCommandPalette.Build(
                detail,
                manager,
                _selectedGroup,
                includeTrim: false,
                onHalyard: (label, target) => Manager.SetStandingOrderHalyard(_selectedState, _selectedGroup, target),
                onSimpleSheet: (label, target) => Manager.SetStandingOrderSimpleSheet(_selectedState, _selectedGroup, target),
                onDualSheet: (label, subtype, portTarget, starboardTarget) =>
                    Manager.SetStandingOrderDualSheet(_selectedState, _selectedGroup, subtype, portTarget, starboardTarget),
                onTrim: null,
                onLateen: (what, label, target) => Manager.SetStandingOrderLateen(_selectedState, _selectedGroup, what, target));

            detail.Space(4);
            _clear = detail.Button("", () => Manager.ClearStandingOrdersForGroup(_selectedState, _selectedGroup));
        }

        private readonly List<KeyValuePair<string, KitButton>> _operationButtons = new List<KeyValuePair<string, KitButton>>();
        private KitLabel _alsoStart;

        private readonly List<KeyValuePair<StandingOrderWindState, KitToggle>> _wakeToggles =
            new List<KeyValuePair<StandingOrderWindState, KitToggle>>();

        private void WakeToggle(KitPanel row, string label, StandingOrderWindState state) =>
            _wakeToggles.Add(new KeyValuePair<StandingOrderWindState, KitToggle>(state,
                row.Toggle(label, false, on => Manager.StandingOrders.SetWakesCaptain(state, on))));

        private void TackRow(KitPanel body, string label, StandingOrderWindState before, StandingOrderWindState irons, StandingOrderWindState after)
        {
            if (!_tacksOnOneLine)
            {
                body.Label(label, KitTextStyle.Small);
                var under = body.Row();
                StateButton(under, "Before", before);
                StateButton(under, "In Irons", irons, "Irons");
                StateButton(under, "After", after);
                return;
            }
            var row = body.Row();
            row.Label(label, KitTextStyle.Small, TextAnchor.MiddleLeft);
            StateButton(row, "Before", before).Size(width: 62f);
            StateButton(row, "In Irons", irons, "Irons").Size(width: 62f);
            StateButton(row, "After", after).Size(width: 62f);
        }

        private bool _tacksOnOneLine;

        private KitButton StateButton(KitPanel row, string label, StandingOrderWindState state, params string[] shortCaptions)
        {
            var button = row.Button(label, () => _selectedState = state).Short(shortCaptions);
            _stateButtons.Add(new KeyValuePair<StandingOrderWindState, KitButton>(state, button));
            return button;
        }

        protected override void Refresh()
        {
            var manager = Manager;
            if (_selectedGroup != null && !manager.SailGroups.Contains(_selectedGroup))
                _selectedGroup = null;

            int shape = ComputeShape(manager);
            if (shape != _shape)
            {
                _shape = shape;
                return; // the structure check rebuilds on the next frame and refreshes then
            }

            for (int i = 0; i < _stateButtons.Count; i++)
                _stateButtons[i].Value.Selected = _stateButtons[i].Key == _selectedState;

            for (int i = 0; i < _wakeToggles.Count; i++)
                _wakeToggles[i].Value.Value = manager.StandingOrders.WakesCaptain(_wakeToggles[i].Key);

            for (int i = 0; i < _groupButtons.Count; i++)
            {
                var group = _groupButtons[i].Key;
                var button = _groupButtons[i].Value;
                button.Set(group.Name + GetStandingOrderSummary(manager, group));
                button.Selected = group == _selectedGroup;
            }

            if (_alsoStart != null)
            {
                bool trigger = WindAngleUtils.IsSpecialTrigger(_selectedState);
                _alsoStart.Set(trigger ? "On " + WindAngleUtils.GetStateLabel(_selectedState) + ", also start:" : "Operations: select a trigger to attach them");
                var attached = trigger ? Manager.StandingOrders.OperationsFor(_selectedState) : new string[0];
                foreach (var kv in _operationButtons)
                {
                    kv.Value.Interactable = trigger;
                    kv.Value.Selected = attached.Contains(kv.Key);
                }
            }

            if (_editing != null && _selectedGroup != null)
                _editing.Set("Editing: " + WindAngleUtils.GetStateLabel(_selectedState) + " / " + _selectedGroup.Name);
            if (_asNow != null && _selectedGroup != null)
                _asNow.Interactable = _selectedGroup.GetMembers(manager.AllSails).Any(s => s.getRealSail());
            if (_clear != null)
                _clear.Set(WindAngleUtils.IsSpecialTrigger(_selectedState)
                    ? "Clear saved orders for this group / trigger"
                    : StandingOrderStates.IsTackOrder(_selectedState) ? "Clear saved orders for this group / tack"
                    : "Clear saved orders for this group / wind");
        }

        private int ComputeShape(VirtualCrewManager manager)
        {
            var groups = manager.SailGroups;
            int hash = groups.Count;
            for (int i = 0; i < groups.Count; i++)
                hash = hash * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(groups[i]);
            hash = hash * 31 + (_selectedGroup == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_selectedGroup));
            hash = hash * 31 + KitSailCommandPalette.StructureKey(manager, _selectedGroup);
            hash = hash * 31 + (manager.ModTriggers?.RegisteredCount ?? 0);
            hash = hash * 31 + (manager.Operations?.Definitions.Count ?? 0);
            return hash;
        }

        private string GetStandingOrderSummary(VirtualCrewManager manager, SailGroup group)
        {
            var members = group.GetMembers(manager.AllSails).ToList();
            if (members.Count == 0)
                return "";

            var parts = new List<string>();
            string halyard = GetAggregateHalyardLabel(manager, members);
            if (!string.IsNullOrEmpty(halyard))
                parts.Add("[H:" + halyard + "]");

            string sheet = GetAggregateSheetLabel(manager, members);
            if (!string.IsNullOrEmpty(sheet))
                parts.Add("[S:" + sheet + "]");

            string pitch = GetAggregateLateenLabel(manager, members,
                t => t.HasPitch ? KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Pitch, t.Pitch) : null);
            if (!string.IsNullOrEmpty(pitch))
                parts.Add("[P:" + pitch + "]");
            string ease = GetAggregateLateenLabel(manager, members,
                t => t.HasEase ? KitSailCommandPalette.FormatLateen(LateenSetTask.Control.Ease, t.Ease) : null);
            if (!string.IsNullOrEmpty(ease))
                parts.Add("[E:" + ease + "]");
            string dip = GetAggregateLateenLabel(manager, members, t => !t.HasDipSide ? null : t.DipSide < 0 ? "Dipped" : "Undipped");
            if (!string.IsNullOrEmpty(dip))
                parts.Add("[Yard:" + dip + "]");

            return parts.Count == 0 ? "" : " " + string.Join(" ", parts.ToArray());
        }

        /// <summary>The group's order for one Breathing Lateens setting: one value, "Mixed", or null when none.</summary>
        private string GetAggregateLateenLabel(VirtualCrewManager manager, List<ICommonSailActions> members,
                                               System.Func<StandingOrderTargets, string> labelOf)
        {
            int configured = 0;
            string label = null;
            bool mixed = false;
            foreach (var member in members)
            {
                string current = manager.TryGetStandingOrderTargets(_selectedState, member, out StandingOrderTargets targets)
                    ? labelOf(targets) : null;
                if (current == null)
                    continue;
                configured++;
                if (label == null)
                    label = current;
                else if (label != current)
                    mixed = true;
            }
            if (configured == 0)
                return null;
            return mixed || configured != members.Count ? "Mixed" : label;
        }

        private string GetAggregateHalyardLabel(VirtualCrewManager manager, List<ICommonSailActions> members)
        {
            int configured = 0;
            string label = null;
            bool mixed = false;

            foreach (var member in members)
            {
                if (!manager.TryGetStandingOrderTargets(_selectedState, member, out StandingOrderTargets targets)
                    || !targets.HasHalyard)
                    continue;

                configured++;
                string current = FormatHalyardTarget(targets.Halyard);
                if (label == null)
                    label = current;
                else if (label != current)
                    mixed = true;
            }

            if (configured == 0)
                return null;

            return mixed || configured != members.Count ? "Mixed" : label;
        }

        private string GetAggregateSheetLabel(VirtualCrewManager manager, List<ICommonSailActions> members)
        {
            int configured = 0;
            string label = null;
            bool mixed = false;

            foreach (var member in members)
            {
                if (!manager.TryGetStandingOrderTargets(_selectedState, member, out StandingOrderTargets targets))
                    continue;

                string current = GetSheetLabel(member, targets);
                if (string.IsNullOrEmpty(current))
                    continue;

                configured++;
                if (current == "Mixed")
                    mixed = true;
                else if (label == null)
                    label = current;
                else if (label != current)
                    mixed = true;
            }

            if (configured == 0)
                return null;

            return mixed || configured != members.Count ? "Mixed" : label;
        }

        private static string GetSheetLabel(ICommonSailActions sail, StandingOrderTargets targets)
        {
            if (sail is SimpleSail && targets.HasSimpleSheet)
                return FormatSimpleSheetTarget(targets.SimpleSheet);

            var dual = sail as DualSheetSail;
            if (dual == null || (!targets.HasPortSheet && !targets.HasStarboardSheet))
                return null;

            if (!targets.HasPortSheet || !targets.HasStarboardSheet)
                return "Mixed";

            return FormatDualSheetTarget(dual.getSubtype(), targets.PortSheet, targets.StarboardSheet);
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

        private static string FormatDualSheetTarget(DualSheetSail.DualSheetSailSubtype subtype,
                                                    float portTarget, float starboardTarget)
        {
            if (subtype == DualSheetSail.DualSheetSailSubtype.Square)
            {
                string name = SailwindVirtualCrew.Core.SailPictures.SquareLabel(portTarget, starboardTarget);
                if (name != null) return name;
            }
            else
            {
                if (Approximately(portTarget, 0.00f) && Approximately(starboardTarget, 1.00f)) return "Full Port";
                if (Approximately(portTarget, 0.25f) && Approximately(starboardTarget, 1.00f)) return "3/4 Port";
                if (Approximately(portTarget, 0.50f) && Approximately(starboardTarget, 1.00f)) return "1/2 Port";
                if (Approximately(portTarget, 0.75f) && Approximately(starboardTarget, 1.00f)) return "1/4 Port";
                if (Approximately(portTarget, 1.00f) && Approximately(starboardTarget, 1.00f)) return "Let Fly";
                if (Approximately(portTarget, 1.00f) && Approximately(starboardTarget, 0.00f)) return "Full Stbd";
                if (Approximately(portTarget, 1.00f) && Approximately(starboardTarget, 0.25f)) return "3/4 Stbd";
                if (Approximately(portTarget, 1.00f) && Approximately(starboardTarget, 0.50f)) return "1/2 Stbd";
                if (Approximately(portTarget, 1.00f) && Approximately(starboardTarget, 0.75f)) return "1/4 Stbd";
            }

            return "P" + FormatPercent(portTarget) + "/S" + FormatPercent(starboardTarget);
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
