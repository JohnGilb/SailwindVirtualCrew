using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>Deck Orders: the vessel, anchors, lanterns, mooring, the sail list and the selected sail's orders.</summary>
    public sealed class CrewWindow : KitWindow
    {
        public override string WindowKey => "CrewWindow";
        protected override string Title => "Deck Orders";
        protected override Rect DefaultRect => new Rect(20, 20, 440, 560);
        // Wide, the sail list and the selected sail's orders sit side by side.
        protected override float[] WidthBreakpoints => WideLayout;
        private static readonly float[] WideLayout = { 720f };

        private const float MooringAvailabilityRefreshSeconds = 5f;

        private ICommonSailActions selectedSail;
        private string renameBuffer = "";
        private string vesselRenameBuffer = "";
        private bool _renamingSail;
        private bool _renamingVessel;
        private bool _rebuildAfterRescan;

        private KitLabel _vesselLabel;
        private KitField _vesselRenameInput;
        private KitField _sailRenameInput;
        private KitButton _dropAnchorButton;
        private KitButton _raiseAnchorButton;
        private KitButton _groupButton;
        private SailGroup _groupButtonGroup;

        private readonly HashSet<object> _pendingRopes = new HashSet<object>();
        private readonly List<SailButtonBinding> _sailButtons = new List<SailButtonBinding>();
        private readonly List<WinchButtonBinding> _winchButtons = new List<WinchButtonBinding>();
        private readonly List<SailStorageButtonBinding> _sailStorageButtons = new List<SailStorageButtonBinding>();
        private readonly List<MooringButtonBinding> _mooringButtons = new List<MooringButtonBinding>();
        private KitButton _heaveInButton;

        private bool _canMoorPort;
        private bool _canMoorStarboard;
        private bool _isMooringPortUnmoor;
        private bool _isMooringStarboardUnmoor;
        private float _nextMooringAvailabilityRefresh;
        private int _lastMooringRequestCount = -1;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;
        private static SailwindVirtualCrew.Core.CommandSource Source => SailwindVirtualCrew.Core.CommandSource.Player("Deck Orders");

        // Rebuilt when the sails or anchors change (a scan), the selected sail group changes, or a selected sail
        // disappears. Selection and rename changes made here call RequestRebuild themselves.
        protected override int StructureVersion
        {
            get
            {
                var manager = Manager;
                var sails = manager.AllSails;
                if (selectedSail != null && !ContainsSail(sails, selectedSail))
                {
                    selectedSail = null;
                    renameBuffer = "";
                    _renamingSail = false;
                    RequestRebuild();
                }

                var group = manager.SelectedGroup;
                int anchors = manager.AnchorWinches != null ? manager.AnchorWinches.Count : 0;
                unchecked
                {
                    int scans = Plugin.Instance != null ? Plugin.Instance.VesselScanCount : 0;
                    return ((sails.Count * 397 + anchors) * 397 + scans) * 397 + (group != null ? RuntimeHelpers.GetHashCode(group) : 0);
                }
            }
        }

        private static bool ContainsSail(IReadOnlyList<ICommonSailActions> sails, ICommonSailActions sail)
        {
            for (int i = 0; i < sails.Count; i++)
                if (sails[i] == sail)
                    return true;
            return false;
        }

        protected override void Build(KitPanel body)
        {
            _sailButtons.Clear();
            _winchButtons.Clear();
            _sailStorageButtons.Clear();
            _mooringButtons.Clear();
            _dropAnchorButton = null;
            _raiseAnchorButton = null;
            _groupButton = null;
            _groupButtonGroup = null;
            _vesselRenameInput = null;
            _sailRenameInput = null;

            var manager = Manager;
            KitPanel left = body, right = body;
            if (WidthTier > 0 && selectedSail != null)
                body.Split(out left, out right, 1f, 1.2f);
            BuildVesselSection(left, manager);
            BuildAnchorSection(left, manager);
            BuildMooringSection(left);
            BuildSailList(left, manager);
            BuildSelectedSailCommands(right, manager);
        }

        private void BuildVesselSection(KitPanel body, VirtualCrewManager manager)
        {
            _vesselLabel = body.Heading("");
            var row = body.Row();
            if (!_renamingVessel)
            {
                row.Button("Rename", () =>
                {
                    _renamingVessel = true;
                    vesselRenameBuffer = Manager.CurrentVesselFriendlyName ?? "";
                    RequestRebuild();
                }, 80f);
                // Re-reads sails and winches (e.g. after changing rigging). Sail groups are kept.
                row.Button("Force Rescan", () =>
                {
                    Plugin.Instance?.RequestVesselScan();
                    selectedSail = null; // The scan replaces every sail object.
                    _rebuildAfterRescan = true;
                    RequestRebuild();
                }, 110f);
            }
            else
            {
                _vesselRenameInput = Field(row, vesselRenameBuffer, v => vesselRenameBuffer = v);
                row.Button("Set", () =>
                {
                    string value = _vesselRenameInput.Text != null ? _vesselRenameInput.Text.Trim() : "";
                    if (value.Length == 0) return;
                    Manager.SetVesselFriendlyName(value);
                    vesselRenameBuffer = value;
                    _renamingVessel = false;
                    RequestRebuild();
                }, 46f);
            }
        }

        private void BuildAnchorSection(KitPanel body, VirtualCrewManager manager)
        {
            var anchors = manager.AnchorWinches;
            if (anchors == null || anchors.Count == 0)
                return;

            // One line when there is room, two pairs when not.
            var anchorRow = body.Flow(120f);
            _dropAnchorButton = anchorRow.Button("Drop Anchor", () =>
            {
                Manager.AddWorkRequest(new SailWorkTask(null, "Drop Anchor",
                    anchors.Select(w => new WinchTarget(w, 1f)).ToArray()));
            });
            _dropAnchorButton.Short("Drop");
            _raiseAnchorButton = anchorRow.Button("Raise Anchor", () =>
            {
                Manager.AddWorkRequest(new SailWorkTask(null, "Raise Anchor",
                    anchors.Select(w => new WinchTarget(w, 0f)).ToArray()));
            });
            _raiseAnchorButton.Short("Raise");
            anchorRow.Button("Light Lanterns", () => CrewCommands.Lanterns(Source, true)).Short("Light");
            anchorRow.Button("Extinguish Lanterns", () => CrewCommands.Lanterns(Source, false)).Short("Extinguish", "Douse");
        }

        private void BuildMooringSection(KitPanel body)
        {
            var row = body.Row();
            var port = row.Button("Moor Port", () =>
            {
                CrewCommands.Moor(Source, MooringSide.Port);
                InvalidateMooringAvailability();
            });
            var starboard = row.Button("Moor Starboard", () =>
            {
                CrewCommands.Moor(Source, MooringSide.Starboard);
                InvalidateMooringAvailability();
            });
            _mooringButtons.Add(new MooringButtonBinding(port, MooringSide.Port));
            _mooringButtons.Add(new MooringButtonBinding(starboard, MooringSide.Starboard));
            _heaveInButton = body.Row().Button("Heave In", () =>
            {
                CrewCommands.HeaveIn(Source);
                InvalidateMooringAvailability();
            });
            InvalidateMooringAvailability();
        }

        private void BuildSailList(KitPanel body, VirtualCrewManager manager)
        {
            body.Heading("Sails  (click to select)");
            var sails = manager.AllSails;
            if (sails.Count == 0)
            {
                body.Heading("No sails mapped. Press Force Rescan to scan the boat.");
                return;
            }

            foreach (var sail in sails)
            {
                var captured = sail;
                var button = body.Button(sail.getSailName(), () =>
                {
                    if (selectedSail == captured)
                    {
                        selectedSail = null;
                        renameBuffer = "";
                        _renamingSail = false;
                    }
                    else
                    {
                        selectedSail = captured;
                        renameBuffer = captured.FriendlyName ?? "";
                        _renamingSail = false;
                    }
                    RequestRebuild();
                });
                _sailButtons.Add(new SailButtonBinding(button, sail));
            }
        }

        private void BuildSelectedSailCommands(KitPanel body, VirtualCrewManager manager)
        {
            var sail = selectedSail;
            if (sail == null)
                return;

            body.Space(4f);
            body.Heading("Commands: " + sail.getSailName());

            var renameRow = body.Row();
            if (!_renamingSail)
            {
                renameRow.Button("Rename", () =>
                {
                    _renamingSail = true;
                    renameBuffer = sail.FriendlyName ?? "";
                    RequestRebuild();
                }, 80f);
            }
            else
            {
                _sailRenameInput = Field(renameRow, renameBuffer, v => renameBuffer = v);
                renameRow.Button("Set", () =>
                {
                    string value = _sailRenameInput.Text != null ? _sailRenameInput.Text.Trim() : "";
                    if (value.Length == 0) return;
                    Manager.SetSailFriendlyName(sail, value);
                    renameBuffer = value;
                    _renamingSail = false;
                    RequestRebuild();
                }, 46f);
            }

            var selectedGroup = manager.SelectedGroup;
            if (selectedGroup != null && !selectedGroup.IsAllSails)
            {
                bool inGroup = selectedGroup.Contains(sail);
                _groupButtonGroup = selectedGroup;
                _groupButton = body.Row().Button(inGroup ? "Remove from " + selectedGroup.Name : "Add to " + selectedGroup.Name, () =>
                {
                    if (selectedGroup.Contains(sail)) Manager.RemoveSailFromGroup(selectedGroup, sail);
                    else Manager.AddSailToGroup(selectedGroup, sail);
                    RequestRebuild();
                });
            }

            if (sail is StowedSail stowed)
            {
                var restore = body.Row().Button("Restore Sail from Locker", () =>
                {
                    Manager.AddSailStorageRequest(new SailStorageTask(stowed.Data));
                    RequestRebuild();
                });
                _sailStorageButtons.Add(new SailStorageButtonBinding(restore, stowed, true));
                return;
            }

            if (SailStorageService.IsAttachedStaysail(sail))
            {
                var store = body.Row().Button("Store Sail in Locker", () =>
                {
                    Manager.AddSailStorageRequest(new SailStorageTask(sail));
                    RequestRebuild();
                });
                _sailStorageButtons.Add(new SailStorageButtonBinding(store, sail, false));
            }

            body.Heading("Halyard:");
            var halyard = body.Row();
            WinchButton(halyard, "Reef", sail.getHalyardWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Halyard Reef", new WinchTarget(sail.getHalyardWinch(), 0.00f))));
            WinchButton(halyard, "1/4", sail.getHalyardWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Halyard 1/4", new WinchTarget(sail.getHalyardWinch(), 0.25f))));
            WinchButton(halyard, "1/2", sail.getHalyardWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Halyard 1/2", new WinchTarget(sail.getHalyardWinch(), 0.50f))));
            WinchButton(halyard, "3/4", sail.getHalyardWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Halyard 3/4", new WinchTarget(sail.getHalyardWinch(), 0.75f))));
            WinchButton(halyard, "Full", sail.getHalyardWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Halyard Full", new WinchTarget(sail.getHalyardWinch(), 1.00f))));

            body.Heading("Sheet:");
            if (sail is SimpleSail simple)
                BuildSimpleSailCommands(body, simple);
            else if (sail is DualSheetSail dual)
                BuildDualSailCommands(body, dual);
        }

        private void BuildSimpleSailCommands(KitPanel body, SimpleSail sail)
        {
            var row = body.Row();
            WinchButton(row, "Hard", sail.getSheetWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet Hard", new WinchTarget(sail.getSheetWinch(), 0.00f))));
            WinchButton(row, "1/4", sail.getSheetWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet 1/4", new WinchTarget(sail.getSheetWinch(), 0.25f))));
            WinchButton(row, "1/2", sail.getSheetWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet 1/2", new WinchTarget(sail.getSheetWinch(), 0.50f))));
            WinchButton(row, "3/4", sail.getSheetWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet 3/4", new WinchTarget(sail.getSheetWinch(), 0.75f))));
            WinchButton(row, "Let Fly", sail.getSheetWinch(), () => Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet Let Fly", new WinchTarget(sail.getSheetWinch(), 1.00f))));

            row = body.Row();
            WinchButton(row, "Harden Up", sail.getSheetWinch(), () =>
            {
                var winch = sail.getSheetWinch();
                Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet Harden Up", WinchTarget.Relative(winch, -0.10f)));
            });
            WinchButton(row, "Ease Out", sail.getSheetWinch(), () =>
            {
                var winch = sail.getSheetWinch();
                Manager.AddWorkRequest(new SailWorkTask(sail, "Sheet Ease Out", WinchTarget.Relative(winch, 0.10f)));
            });
            TrimButton(row, sail, new[] { sail.getSheetWinch() }, () => Manager.AddTrimRequest(new TrimTask(sail)));

            // Breathing Lateens: dip the yard across the mast (worked at the reef winch).
            if (!BreathingLateens.Handles(sail))
                return;
            if (sail.getHalyardWinch() != null)
                WinchButton(body.Row(), "Dip Yard", sail.getHalyardWinch(), () => Manager.AddLateenDipRequest(new LateenDipTask(sail)));

            // Breathing Lateens' own controls: yard pitch at the reef winch, sheet ease at the sheet winch.
            if (sail.getHalyardWinch() != null)
            {
                body.Heading("Yard Pitch:");
                LateenSetRow(body.Row(), sail, LateenSetTask.Control.Pitch, sail.getHalyardWinch(), "Horizontal", "Vertical");
            }
            if (sail.getSheetWinch() != null)
            {
                body.Heading("Sheet Ease:");
                LateenSetRow(body.Row(), sail, LateenSetTask.Control.Ease, sail.getSheetWinch(), "Flat", "Scooped");
            }
        }

        private void LateenSetRow(KitPanel row, SimpleSail sail, LateenSetTask.Control what, GPButtonRopeWinch winch, string zero, string one)
        {
            string[] names = { zero, "1/4", "1/2", "3/4", one };
            for (int i = 0; i < names.Length; i++)
            {
                string name = names[i];
                float target = i * 0.25f;
                WinchButton(row, name, winch, () => Manager.AddLateenSetRequest(new LateenSetTask(sail, what, target, name)));
            }
        }

        private void BuildDualSailCommands(KitPanel body, DualSheetSail sail)
        {
            KitPanel row;
            if (sail.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
            {
                row = body.Row();
                DualWinchButton(row, "Full Port", sail, () => AddDualSheetWork(Manager, sail, "Full Port", 0.00f, 1.00f));
                DualWinchButton(row, "1/2 Port", sail, () => AddDualSheetWork(Manager, sail, "1/2 Port", 0.25f, 0.75f));
                DualWinchButton(row, "Ahead", sail, () => AddDualSheetWork(Manager, sail, "Ahead", 0.50f, 0.50f));
                DualWinchButton(row, "1/2 Stbd", sail, () => AddDualSheetWork(Manager, sail, "1/2 Stbd", 0.75f, 0.25f));
                DualWinchButton(row, "Full Stbd", sail, () => AddDualSheetWork(Manager, sail, "Full Stbd", 1.00f, 0.00f));
                TrimButton(body.Row(), sail, new[] { sail.getPortSheetWinch(), sail.getStarboardSheetWinch() }, () => Manager.AddSquareTrimRequest(new SquareTrimTask(sail)));
                return;
            }

            row = body.Row();
            DualWinchButton(row, "Full Port", sail, () => AddDualSheetWork(Manager, sail, "Full Port", 0.00f, 1.00f));
            DualWinchButton(row, "3/4 Port", sail, () => AddDualSheetWork(Manager, sail, "3/4 Port", 0.25f, 1.00f));
            DualWinchButton(row, "1/2 Port", sail, () => AddDualSheetWork(Manager, sail, "1/2 Port", 0.50f, 1.00f));
            DualWinchButton(row, "1/4 Port", sail, () => AddDualSheetWork(Manager, sail, "1/4 Port", 0.75f, 1.00f));
            DualWinchButton(body.Row(), "Let Fly", sail, () => AddDualSheetWork(Manager, sail, "Let Fly", 1.00f, 1.00f));
            row = body.Row();
            DualWinchButton(row, "Full Stbd", sail, () => AddDualSheetWork(Manager, sail, "Full Stbd", 1.00f, 0.00f));
            DualWinchButton(row, "3/4 Stbd", sail, () => AddDualSheetWork(Manager, sail, "3/4 Stbd", 1.00f, 0.25f));
            DualWinchButton(row, "1/2 Stbd", sail, () => AddDualSheetWork(Manager, sail, "1/2 Stbd", 1.00f, 0.50f));
            DualWinchButton(row, "1/4 Stbd", sail, () => AddDualSheetWork(Manager, sail, "1/4 Stbd", 1.00f, 0.75f));
            TrimButton(body.Row(), sail, new[] { sail.getPortSheetWinch(), sail.getStarboardSheetWinch() }, () => Manager.AddJibTrimRequest(new JibTrimTask(sail)));
        }

        private static void AddDualSheetWork(VirtualCrewManager manager, DualSheetSail sail, string label, float portTarget, float starboardTarget)
        {
            if (sail.getSubtype() == DualSheetSail.DualSheetSailSubtype.Square)
            {
                manager.AddWorkRequest(new SailWorkTask(sail, "Square Sheet " + label,
                    new WinchTarget(sail.getPortSheetWinch(), portTarget),
                    new WinchTarget(sail.getStarboardSheetWinch(), starboardTarget))
                {
                    RequiresTwoDeckhands = true
                });
                return;
            }

            manager.AddWorkRequest(new SailWorkTask(sail, "Port Sheet " + label, new WinchTarget(sail.getPortSheetWinch(), portTarget)));
            manager.AddWorkRequest(new SailWorkTask(sail, "Starboard Sheet " + label, new WinchTarget(sail.getStarboardSheetWinch(), starboardTarget)));
        }

        private void WinchButton(KitPanel row, string text, GPButtonRopeWinch winch, System.Action action)
        {
            _winchButtons.Add(new WinchButtonBinding(KitSailCommandPalette.Abbreviate(row.Button(text, action)), winch, null));
        }

        private void DualWinchButton(KitPanel row, string text, DualSheetSail sail, System.Action action)
        {
            _winchButtons.Add(new WinchButtonBinding(KitSailCommandPalette.Abbreviate(row.Button(text, action)), sail.getPortSheetWinch(), sail.getStarboardSheetWinch()));
        }

        // A trim is limited by the sail's cooldown as well as by its sheets being busy; the caption counts it down.
        private void TrimButton(KitPanel row, ICommonSailActions sail, GPButtonRopeWinch[] sheets, System.Action action)
        {
            _winchButtons.Add(new WinchButtonBinding(KitSailCommandPalette.Abbreviate(row.Button("Trim", action)), sheets[0], sheets.Length > 1 ? sheets[1] : null, sail));
        }

        protected override void Refresh()
        {
            var manager = Manager;

            // After Force Rescan, rebuild once the scan has actually run (on a later Plugin.Update).
            if (_rebuildAfterRescan && Plugin.Instance != null && !Plugin.Instance.IsVesselScanPending)
            {
                _rebuildAfterRescan = false;
                RequestRebuild();
            }

            string vesselKey = manager.CurrentVesselKey;
            string vesselFriendly = manager.CurrentVesselFriendlyName;
            string vesselDisplay = !string.IsNullOrEmpty(vesselFriendly) ? vesselFriendly
                : !string.IsNullOrEmpty(vesselKey) ? manager.Vessels.DisplayName(vesselKey)
                : "(No vessel - press Force Rescan)";
            _vesselLabel?.Set("Vessel: " + vesselDisplay);

            BuildPendingRopeCache(manager);

            if (_dropAnchorButton != null)
            {
                // Orders queue or replace one another (docs/SailOrderDimensions.md): always open.
                _dropAnchorButton.Interactable = true;
                _raiseAnchorButton.Interactable = true;
            }

            RefreshMooringButtonState(manager);

            foreach (var binding in _winchButtons)
            {
                // Winch orders queue or replace one another (docs/SailOrderDimensions.md); only a trim needs its sheets free.
                bool free = true;
                if (binding.TrimSail != null)
                {
                    free = !IsWinchPending(binding.Primary) && !IsWinchPending(binding.Secondary);
                    float cooldown = manager.TrimCooldownRemaining(binding.TrimSail);
                    KitSailCommandPalette.SetTrimCaption(binding.Button, cooldown);
                    free &= cooldown <= 0f;
                }
                binding.Button.Interactable = free;
            }

            foreach (var binding in _sailStorageButtons)
                binding.Button.Interactable = IsStorageButtonAvailable(manager, binding.Sail, binding.Restore);

            if (_groupButton != null && selectedSail != null)
                _groupButton.Set(_groupButtonGroup.Contains(selectedSail)
                    ? "Remove from " + _groupButtonGroup.Name
                    : "Add to " + _groupButtonGroup.Name);

            foreach (var binding in _sailButtons)
            {
                binding.Button.Set(binding.Sail.getSailName());
                binding.Button.Selected = binding.Sail == selectedSail;
            }
        }

        private void InvalidateMooringAvailability()
        {
            _nextMooringAvailabilityRefresh = 0f;
            _lastMooringRequestCount = -1;
        }

        private void RefreshMooringButtonState(VirtualCrewManager manager)
        {
            int requestCount = manager.MooringTasks.Count();
            bool shouldRefresh = Time.realtimeSinceStartup >= _nextMooringAvailabilityRefresh
                || requestCount != _lastMooringRequestCount;

            if (shouldRefresh)
            {
                using (PerformanceInstrumentation.MeasureUGui("Deck Orders.MooringAvailabilityScan"))
                {
                    MooringLocator.GetAvailableRopeCounts(null, out int portCount, out int starboardCount);
                    MooringLocator.GetMooredRopeCounts(null, out int portMooredCount, out int starboardMooredCount);

                    _isMooringPortUnmoor = portMooredCount > 0;
                    _isMooringStarboardUnmoor = starboardMooredCount > 0;
                    _canMoorPort = !manager.HasPendingMooringRequest(MooringSide.Port)
                        && (_isMooringPortUnmoor ? portMooredCount > 0 : portCount > 0);
                    _canMoorStarboard = !manager.HasPendingMooringRequest(MooringSide.Starboard)
                        && (_isMooringStarboardUnmoor ? starboardMooredCount > 0 : starboardCount > 0);

                    _lastMooringRequestCount = requestCount;
                    _nextMooringAvailabilityRefresh = Time.realtimeSinceStartup + MooringAvailabilityRefreshSeconds;
                }
            }

            foreach (var binding in _mooringButtons)
            {
                bool port = binding.Side == MooringSide.Port;
                bool isUnmoor = port ? _isMooringPortUnmoor : _isMooringStarboardUnmoor;
                if (isUnmoor)
                    binding.Button.Set(port ? "Unmoor Port" : "Unmoor Starboard", port ? "Unmoor P" : "Unmoor S");
                else
                    binding.Button.Set(port ? "Moor Port" : "Moor Starboard", port ? "Moor P" : "Moor Stbd", port ? "Moor P" : "Moor S");
                binding.Button.Interactable = port ? _canMoorPort : _canMoorStarboard;
            }

            if (_heaveInButton != null)
            {
                bool heaving = HeaveInOperation.Current != null;
                _heaveInButton.Set(heaving ? "Heaving In..." : "Heave In");
                _heaveInButton.Interactable = !heaving && (_isMooringPortUnmoor || _isMooringStarboardUnmoor);
            }
        }

        private bool IsWinchPending(GPButtonRopeWinch winch)
        {
            return winch && winch.rope != null && _pendingRopes.Contains(winch.rope);
        }


        // Every winch a board task claims (sail work, trims, sail storage): the rope is spoken for. Rebuilt each refresh.
        private void BuildPendingRopeCache(VirtualCrewManager manager)
        {
            _pendingRopes.Clear();
            if (manager.Tasks == null)
                return;
            foreach (var task in manager.Tasks.Tasks)
            {
                if (task.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Finished)
                    continue;
                foreach (var claim in task.Claims)
                    if (claim is GPButtonRopeWinch winch && winch && winch.rope != null)
                        _pendingRopes.Add(winch.rope);
            }
        }

        private static bool IsStorageButtonAvailable(VirtualCrewManager manager, ICommonSailActions sail, bool restore)
        {
            if (sail == null)
                return false;

            if (restore)
                return sail is StowedSail
                    && !manager.HasPendingRequestForSailIdentifier(sail.getDefaultIdentifier());

            return SailStorageService.CanStore(sail);
        }

        private struct WinchButtonBinding
        {
            internal readonly KitButton Button;
            internal readonly GPButtonRopeWinch Primary;
            internal readonly GPButtonRopeWinch Secondary;
            /// <summary>Set for Trim buttons: the sail whose trim cooldown also gates the button.</summary>
            internal readonly ICommonSailActions TrimSail;

            internal WinchButtonBinding(KitButton button, GPButtonRopeWinch primary, GPButtonRopeWinch secondary, ICommonSailActions trimSail = null)
            {
                Button = button;
                Primary = primary;
                Secondary = secondary;
                TrimSail = trimSail;
            }
        }

        private struct MooringButtonBinding
        {
            internal readonly KitButton Button;
            internal readonly MooringSide Side;

            internal MooringButtonBinding(KitButton button, MooringSide side)
            {
                Button = button;
                Side = side;
            }
        }

        private struct SailStorageButtonBinding
        {
            internal readonly KitButton Button;
            internal readonly ICommonSailActions Sail;
            internal readonly bool Restore;

            internal SailStorageButtonBinding(KitButton button, ICommonSailActions sail, bool restore)
            {
                Button = button;
                Sail = sail;
                Restore = restore;
            }
        }

        private struct SailButtonBinding
        {
            internal readonly KitButton Button;
            internal readonly ICommonSailActions Sail;

            internal SailButtonBinding(KitButton button, ICommonSailActions sail)
            {
                Button = button;
                Sail = sail;
            }
        }
    }
}
