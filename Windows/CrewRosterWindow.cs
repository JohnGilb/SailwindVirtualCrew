using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>How the Crew Roster lists the crew on the ship. The button cycles in this order.</summary>
    internal enum CrewRosterSortOrder
    {
        /// <summary>Hiring order, the roster's own (then alphabetical, though hiring order has no ties).</summary>
        DateHired,
        /// <summary>Day watch, night watch, then ad hoc (then alphabetical).</summary>
        Watch,
        /// <summary>By role name (then alphabetical).</summary>
        Role,
        /// <summary>By name (then hiring order).</summary>
        Alphabetical,
    }

    public sealed class CrewRosterWindow : KitWindow
    {
        public override string WindowKey => "CrewRosterWindow";
        protected override string Title => "Crew Roster";
        // The IMGUI window sized itself to its rows (plus 400); this is that height for a few crew and nothing
        // selected. The kit window scrolls when the rows need more.
        protected override Rect DefaultRect => new Rect(760, 20, 500, 600);
        // Wide, the selected crewman's details sit beside the lists instead of under their row.
        protected override float[] WidthBreakpoints => WideLayout;
        private static readonly float[] WideLayout = { 780f };

        private CrewAppearanceWindow _appearanceWindow;

        private Crewman selectedShipCrew  = null;
        private Crewman selectedAvailable = null;
        private string  crewRenameBuffer  = "";
        private bool    _renamingShipCrew = false;
        private const string RenameHotkeySuppressContext = "CrewRoster.RenameCrew";

        private int? bedCount = null;

        // What the widgets were built for (the crew lists, the selection, rename mode). Worked out in Refresh and on
        // selection, so the per-frame structure check stays free.
        private int _shape;

        private KitLabel _capacity, _salary, _shares, _panic, _availableHeader;
        private KitButton _standDown;
        private KitLabel _holds;
        private readonly List<KeyValuePair<Crewman, KitButton>> _shipRows = new List<KeyValuePair<Crewman, KitButton>>();
        private readonly List<KeyValuePair<Crewman, KitButton>> _availableRows = new List<KeyValuePair<Crewman, KitButton>>();
        private KitLabel _shipStats, _shipScrutiny, _availableStats, _hireReason;
        private KitButton _editAppearance, _dayShift, _nightShift, _sleep, _pilot, _fire, _remove, _hire, _hireShip;
        // The ship a recruit is to work on, when another of the Captain's is in reach (docs/Flotilla.md); null: with the Captain.
        private string _hireFor;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override int StructureVersion => _shape;

        protected override void Build(KitPanel body)
        {
            var mgr = Manager;
            _shipRows.Clear();
            _availableRows.Clear();
            _shipStats = _shipScrutiny = _availableStats = _hireReason = null;
            _editAppearance = _dayShift = _nightShift = _sleep = _pilot = _fire = _remove = _hire = _hireShip = null;

            KitPanel detail = body;
            if (WidthTier > 0 && (selectedShipCrew != null || selectedAvailable != null))
                body.Split(out body, out detail, 1f, 1f);

            body.Space(4);

            // ── Capacity ────────────────────────────────────────────────────
            var capacity = FixedRow(body);
            _capacity = capacity.Label("");
            _capacity.Size(flexibleWidth: 1f);
            capacity.Button("Scan", () => bedCount = BedReservations.FindCrewBedsOnBoat().Count, 60);
            body.Space(4);
            _salary = body.Label("");
            _shares = body.Label("");
            body.Space(4);

            // ── On Ship ─────────────────────────────────────────────────────
            _panic = body.Label("");
            // Any alert (all hands, or a mod's battle stations) can be ended here by the player.
            _standDown = body.Button("Stand Down", () => VirtualCrewManager.Instance?.Alerts?.StandDown());
            // Ship controls other mods hold: the crew's automation leaves the blocked ones alone.
            _holds = body.Label("");
            var sortRow = FixedRow(body);
            sortRow.Button("Sort Order: " + SortOrderName(SortOrder), CycleSortOrder)
                .Short("Sort: " + SortOrderName(SortOrder)).Prefer(200f);
            body.Label("On Ship:");
            foreach (var c in SortedShipCrew(mgr))
            {
                var crewman = c;
                var row = RowButton(body, () =>
                {
                    if (crewman == selectedShipCrew) { selectedShipCrew = null;    crewRenameBuffer = "";           _renamingShipCrew = false; }
                    else                             { selectedShipCrew = crewman; crewRenameBuffer = crewman.Name; selectedAvailable = null; _renamingShipCrew = false; }
                    _shape = ComputeShape(Manager);
                });
                _shipRows.Add(new KeyValuePair<Crewman, KitButton>(crewman, row));
            }
            if (selectedShipCrew != null)
                BuildSelectedShipCrew(detail, mgr, selectedShipCrew);

            // ── Available at Port ────────────────────────────────────────────
            body.Space(8);
            _availableHeader = body.Label("");
            var avail = mgr.AvailableAtPort;
            if (avail.Count > 0)
            {
                foreach (var c in avail)
                {
                    var crewman = c;
                    var row = RowButton(body, () =>
                    {
                        selectedAvailable = crewman == selectedAvailable ? null : crewman;
                        selectedShipCrew  = null;
                        crewRenameBuffer  = "";
                        _renamingShipCrew = false;
                        _shape = ComputeShape(Manager);
                    });
                    _availableRows.Add(new KeyValuePair<Crewman, KitButton>(crewman, row));
                }
                if (selectedAvailable != null)
                {
                    var hiree = selectedAvailable;
                    _availableStats = detail.Label(StatLine(hiree));
                    _hire = detail.Button("Hire " + hiree.Name, () =>
                    {
                        CrewCommands.HireCrew(SailwindVirtualCrew.Core.CommandSource.Player("Crew Roster"), hiree, HireFor());
                        selectedAvailable = null;
                        _shape = ComputeShape(Manager);
                    });
                    _hireShip = detail.Button("", CycleHireShip);
                    _hireReason = detail.Label("");
                }
            }
        }

        private void BuildSelectedShipCrew(KitPanel body, VirtualCrewManager mgr, Crewman crew)
        {
            _shipStats = body.Label(StatLine(crew));
            // Developer mode: how far First Officers have got with this crewman's bluster.
            _shipScrutiny = body.Label(SailwindVirtualCrew.Core.BlusterScrutiny.ProgressText(crew));
            _shipScrutiny.Visible = DeveloperMode.IsEnabled;
            if (!_renamingShipCrew)
            {
                // Buttons at their own widths from the left, as the IMGUI row with a flexible space after them.
                var row = FixedRow(body);
                row.Button("Rename", () =>
                {
                    _renamingShipCrew = true;
                    crewRenameBuffer = crew.Name;
                    _shape = ComputeShape(Manager);
                }, 80);
                _editAppearance = row.Button("Edit Appearance", () => GetAppearanceWindow()?.Open(crew))
                    .Short("Appearance").Prefer(150f);
            }
            else
            {
                var row = FixedRow(body);
                var field = Field(row, crewRenameBuffer, v => crewRenameBuffer = v);
                field.Go.GetComponent<LayoutElement>().minWidth = 120f;
                row.Button("Set", () =>
                {
                    if (crewRenameBuffer.Trim().Length > 0)
                    {
                        crew.Rename(crewRenameBuffer.Trim());
                        _renamingShipCrew = false;
                        _shape = ComputeShape(Manager);
                    }
                }, 64);
            }

            var shifts = body.Row();
            _dayShift = shifts.Button("Set Day Shift", () => Manager.SetCrewShift(crew, CrewShift.Day)).Short("Day Shift", "Day");
            _nightShift = shifts.Button("Set Night Shift", () => Manager.SetCrewShift(crew, CrewShift.Night)).Short("Night Shift", "Night");
            shifts.Button("Ad-Hoc", () => Manager.SetCrewShift(crew, CrewShift.AdHoc));

            _sleep = body.Button("Sleep", () => Manager.AddSleepRequest(crew, automatic: false));
            if (crew.Role == ShipRole.Pilot)
                _pilot = body.Button("Start Piloting", () =>
                    CrewCommands.PostPilot(SailwindVirtualCrew.Core.CommandSource.Player("Crew Roster"), crew));
            var rest = body.Row();
            rest.Button("Set Rest Location", () => SetRestLocation(Manager, crew)).Short("Rest Location", "Rest");
            // How far idle downtime may take them from it (docs/DowntimeApi.md); steps through 0/2/5/10 m and No Limit.
            rest.Button("Wander: " + SailwindVirtualCrew.Core.DowntimeRules.WanderLabel(crew.WanderRadius), () =>
            {
                crew.SetWanderRadius(SailwindVirtualCrew.Core.DowntimeRules.NextWanderRadius(crew.WanderRadius));
                CrewNavigationCoordinator.Instance?.OnWanderRadiusChanged(crew);
                _shape = ComputeShape(Manager);
            }).Short(SailwindVirtualCrew.Core.DowntimeRules.WanderLabel(crew.WanderRadius)).Prefer(150f);

            _fire = body.Button("Fire " + crew.Name, () =>
            {
                CrewCommands.FireCrew(SailwindVirtualCrew.Core.CommandSource.Player("Crew Roster"), crew);
                ClearShipSelection();
            });
            _remove = body.Button("Remove " + crew.Name, () =>
            {
                var m = Manager;
                bool wasFirstOfficer = crew.Role == ShipRole.ChiefOfficer;
                m.RemoveFromRoster(crew);
                if (wasFirstOfficer && !m.HasFirstOfficer)
                    m.Roster.ResetShiftsToAdHoc();
                ClearShipSelection();
            });
        }

        private void ClearShipSelection()
        {
            selectedShipCrew = null;
            crewRenameBuffer = "";
            _renamingShipCrew = false;
            _shape = ComputeShape(Manager);
        }

        // A row whose fixed-width buttons keep their widths (the flexible widgets take the rest).
        private static KitPanel FixedRow(KitPanel body)
        {
            var row = body.Row();
            row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
            return row;
        }

        // A crew row: a left-aligned button whose caption is clipped to the window, not wrapped.
        private static KitButton RowButton(KitPanel body, System.Action onClick)
        {
            var button = body.Button("", onClick);
            button.Text.alignment = TextAnchor.MiddleLeft;
            button.Text.horizontalOverflow = HorizontalWrapMode.Overflow;
            button.Go.AddComponent<RectMask2D>();
            return button;
        }

        protected override void Refresh()
        {
            var mgr = Manager;

            // Kept from the IMGUI draw: leaving the port trader drops the hire selection.
            if (mgr.CurrentPort != null && !mgr.ValidateCurrentPortDudeForHiring(out _))
                selectedAvailable = null;
            var avail = mgr.AvailableAtPort;
            if (avail.Count == 0 || (selectedAvailable != null && !avail.Contains(selectedAvailable)))
                selectedAvailable = null;
            if (selectedShipCrew != null && !mgr.Crew.Contains(selectedShipCrew))
            {
                selectedShipCrew = null;
                crewRenameBuffer = "";
                _renamingShipCrew = false;
            }

            int shape = ComputeShape(mgr);
            if (shape != _shape)
            {
                _shape = shape;
                return; // the structure check rebuilds on the next frame and refreshes then
            }

            // ── Capacity ────────────────────────────────────────────────────
            string bedLabel = bedCount.HasValue ? $"Beds: {bedCount}" : "Beds: ?";
            int offShip = mgr.Roster.All.Count - mgr.Crew.Count;
            _capacity.Set(offShip > 0
                ? $"{bedLabel}  |  Crew: {mgr.Crew.Count} aboard, {offShip} off this ship"
                : $"{bedLabel}  |  Crew: {mgr.Crew.Count}");
            // Days owed, not what they cost: the crew's stats stay hidden (the penalty shows only in their work).
            int unpaid = mgr.Payroll.UnpaidDays;
            _salary.Set($"Pay - salary: {mgr.DailySalaryPay} {PlayerGold.GetCurrencyName(mgr.SalaryCurrency)} (Daily)"
                + (unpaid > 0 ? $"  |  Owed for {unpaid} {(unpaid == 1 ? "day" : "days")}" : ""));
            _shares.Set($"Pay - shares: {mgr.CrewProfitSharePercent}% of profits, to those with you");

            // ── On Ship ─────────────────────────────────────────────────────
            var top = mgr.Alerts?.Top;
            _panic.Visible = top != null;
            _standDown.Visible = top != null;
            if (mgr.IsPanicActive)
            {
                var remaining = System.TimeSpan.FromSeconds(Mathf.CeilToInt(mgr.PanicRemainingSeconds));
                _panic.Set($"ALL HANDS ON DECK — {remaining.Minutes}:{remaining.Seconds:00} remaining");
            }
            else if (top != null)
            {
                string what = top.Level == SailwindVirtualCrew.Api.AlertLevel.BattleStations ? "BATTLE STATIONS" : "ON WATCH";
                _panic.Set(what + (string.IsNullOrEmpty(top.Reason) ? "" : " — " + top.Reason));
            }
            var holds = CrewRuntime.Current?.Core.Controls.Active;
            _holds.Visible = holds != null && holds.Count > 0;
            if (_holds.Visible)
                _holds.Set(string.Join("\n", holds.Select(DescribeHold).ToArray()));

            for (int i = 0; i < _shipRows.Count; i++)
            {
                var c = _shipRows[i].Key;
                bool sel = c == selectedShipCrew;
                string fatigue = DeveloperMode.IsEnabled ? "" : $"  [{c.FatigueTag}]";
                // Sleep status is shown even in developer mode. Asleep replaces the energy tag
                // (except an Adrenaline Crash, which is worth keeping visible).
                var sleep = c.CurrentTask as SleepTask;
                if (sleep != null && sleep.Asleep)
                    fatigue = c.AdrenalineCrash ? "  [Sleeping]  [Adrenaline Crash]" : "  [Sleeping]";
                else if (sleep != null && sleep.WaitingForBed)
                    fatigue += "  [Waiting for bed]";
                else if (sleep != null && sleep.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Positioning)
                    fatigue += "  [Going to bed]";
                if (c.CurrentTask is ShoreLeaveTask)
                    fatigue += "  [Ashore]";
                string refreshed = SailwindVirtualCrew.Core.ShoreLeaveRules.Tag(c, ShoreLeave.NowDay);
                if (refreshed != null)
                    fatigue += "  [" + refreshed + "]";
                string roleName = c.RoleInfo.DisplayName;
                string shiftTag = c.Shift.DisplayTag();
                _shipRows[i].Value.Set(sel ? $"► {c.Name}  ({roleName}){shiftTag}{fatigue}" : $"  {c.Name}  ({roleName}){shiftTag}{fatigue}");
            }

            var crew = selectedShipCrew;
            if (crew != null && _shipStats != null)
            {
                _shipStats.Set(StatLine(crew));
                _shipScrutiny.Visible = DeveloperMode.IsEnabled;
                if (DeveloperMode.IsEnabled)
                    _shipScrutiny.Set(SailwindVirtualCrew.Core.BlusterScrutiny.ProgressText(crew));
                // Always shown: the window edits the voice too, which doesn't need the Player Model mod.
                if (_editAppearance != null)
                    _editAppearance.Set(PlayerModelCrewBodies.IsEnabled ? "Edit Appearance" : "Edit Voice",
                        PlayerModelCrewBodies.IsEnabled ? "Appearance" : "Voice");
                _dayShift.Interactable = mgr.CanSetCrewShift(CrewShift.Day);
                _nightShift.Interactable = mgr.CanSetCrewShift(CrewShift.Night);
                _sleep.Interactable = !crew.IsOccupied;
                if (_pilot != null)
                    _pilot.Interactable = !crew.IsOccupied;
                _fire.Set("Fire " + crew.Name);
                _fire.Visible = PortRecruits.FiringPortName() != null;
                _remove.Set("Remove " + crew.Name);
                _remove.Visible = DeveloperMode.IsEnabled;
            }

            // ── Available at Port ────────────────────────────────────────────
            string availableAtPortLabel;
            if (mgr.CurrentPort == null)
                availableAtPortLabel = "Visit a Port Trader to hire crew";
            else if (avail.Count == 0)
                availableAtPortLabel = $"Crew Available Here: 0. Refresh in {mgr.GetPortCrewRefreshDaysRemaining()} days.";
            else
                availableAtPortLabel = $"Crew Available Here: {avail.Count}";
            _availableHeader.Set(availableAtPortLabel);

            for (int i = 0; i < _availableRows.Count; i++)
            {
                var c = _availableRows[i].Key;
                bool sel = c == selectedAvailable;
                string roleName = c.RoleInfo.DisplayName;
                _availableRows[i].Value.Set(sel ? $"► {c.Name}  ({roleName})" : $"  {c.Name}  ({roleName})");
            }

            if (selectedAvailable != null && _hire != null)
            {
                _availableStats.Set(StatLine(selectedAvailable));
                string ship = HireFor();
                _hireShip.Visible = ship != null;
                if (ship != null)
                    _hireShip.Set("Will work on: " + mgr.Vessels.DisplayName(ship));
                bool canHire = mgr.CanHireCrew(selectedAvailable, out string hireReason, ship);
                _hire.Set("Hire " + selectedAvailable.Name);
                _hire.Interactable = canHire;
                _hireReason.Visible = !canHire;
                if (!canHire)
                    _hireReason.Set(hireReason);
            }
        }

        // ------------------------------------------------------------------ sort order

        // The ship chosen, the flagship until then; null when there is no other to choose.
        private string HireFor()
        {
            if (!FlotillaShips.AsksWhere)
                return _hireFor = null;
            return _hireFor != null && FlotillaShips.InReach(_hireFor) ? _hireFor : _hireFor = Manager.CurrentVesselKey;
        }

        private void CycleHireShip()
        {
            if (selectedAvailable == null)
                return;
            var ships = FlotillaShips.HireChoices(selectedAvailable.Role).Where(s => s.Refusal == null).Select(s => s.Key).ToList();
            if (ships.Count > 0)
                _hireFor = ships[(ships.IndexOf(HireFor()) + 1) % ships.Count];
        }

        private static CrewRosterSortOrder SortOrder
        {
            get => Plugin.CrewRosterSort != null ? Plugin.CrewRosterSort.Value : _sortOrderFallback;
            set
            {
                if (Plugin.CrewRosterSort != null)
                    Plugin.CrewRosterSort.Value = value;
                else
                    _sortOrderFallback = value;
            }
        }
        private static CrewRosterSortOrder _sortOrderFallback = CrewRosterSortOrder.DateHired;

        private void CycleSortOrder()
        {
            int count = System.Enum.GetValues(typeof(CrewRosterSortOrder)).Length;
            SortOrder = (CrewRosterSortOrder)(((int)SortOrder + 1) % count);
            _shape = ComputeShape(Manager);
        }

        // "Held by dw (shot away): sail 'Jib'" / "Watched by dw: the helm".
        private static string DescribeHold(SailwindVirtualCrew.Api.ControlHoldInfo h)
        {
            string what = h.Key.Kind == SailwindVirtualCrew.Api.ControlKind.Sail
                ? "the " + (VirtualCrewManager.Instance?.AllSails?.FirstOrDefault(s => s.getDefaultIdentifier() == h.Key.Id)?.getSailName() ?? h.Key.Id)
                : h.Key.ToString();
            return (h.Strength == SailwindVirtualCrew.Api.HoldStrength.Block ? "Held by " : "Watched by ") + h.ModId
                + (string.IsNullOrEmpty(h.Reason) ? "" : " (" + h.Reason + ")") + ": " + what;
        }

        private static string SortOrderName(CrewRosterSortOrder order)
        {
            switch (order)
            {
                case CrewRosterSortOrder.Watch:        return "Watch";
                case CrewRosterSortOrder.Role:         return "Role";
                case CrewRosterSortOrder.Alphabetical: return "Alphabetical";
                default:                               return "Date Hired";
            }
        }

        private static int WatchRank(CrewShift shift)
        {
            switch (shift)
            {
                case CrewShift.Day:   return 0;
                case CrewShift.Night: return 1;
                default:              return 2; // ad hoc
            }
        }

        /// <summary>The crew aboard in the chosen order; hiring order (the roster's) breaks any remaining tie.</summary>
        private static List<Crewman> SortedShipCrew(VirtualCrewManager mgr)
        {
            var crew = mgr.Crew;
            var hired = mgr.Roster.All;
            var sorted = new List<Crewman>(crew);
            System.Comparison<Crewman> byName = (a, b) => string.Compare(a.Name, b.Name, System.StringComparison.CurrentCultureIgnoreCase);
            System.Comparison<Crewman> byHire = (a, b) => hired.IndexOf(a).CompareTo(hired.IndexOf(b));

            System.Comparison<Crewman> primary, secondary;
            switch (SortOrder)
            {
                case CrewRosterSortOrder.Watch:
                    primary = (a, b) => WatchRank(a.Shift).CompareTo(WatchRank(b.Shift));
                    secondary = byName;
                    break;
                case CrewRosterSortOrder.Role:
                    primary = (a, b) => string.Compare(a.RoleInfo.DisplayName, b.RoleInfo.DisplayName, System.StringComparison.CurrentCultureIgnoreCase);
                    secondary = byName;
                    break;
                case CrewRosterSortOrder.Alphabetical:
                    primary = byName;
                    secondary = byHire;
                    break;
                default:
                    primary = byHire;
                    secondary = byName;
                    break;
            }

            sorted.Sort((a, b) =>
            {
                int c = primary(a, b);
                if (c == 0) c = secondary(a, b);
                return c != 0 ? c : byHire(a, b);
            });
            return sorted;
        }

        private int ComputeShape(VirtualCrewManager mgr)
        {
            // In display order, so a change that reorders the list (a new watch, a rename) rebuilds the rows.
            var crew = SortedShipCrew(mgr);
            int hash = crew.Count * 31 + (int)SortOrder;
            for (int i = 0; i < crew.Count; i++)
                hash = hash * 31 + RuntimeHelpers.GetHashCode(crew[i]);
            var avail = mgr.AvailableAtPort;
            hash = hash * 31 + avail.Count;
            for (int i = 0; i < avail.Count; i++)
                hash = hash * 31 + RuntimeHelpers.GetHashCode(avail[i]);
            hash = hash * 31 + (selectedShipCrew == null ? 0 : RuntimeHelpers.GetHashCode(selectedShipCrew) ^ (int)selectedShipCrew.Role);
            hash = hash * 31 + (selectedShipCrew == null ? 0 : selectedShipCrew.WanderRadius.GetHashCode());
            hash = hash * 31 + (selectedAvailable == null ? 0 : RuntimeHelpers.GetHashCode(selectedAvailable));
            hash = hash * 31 + (_renamingShipCrew ? 1 : 0);
            return hash;
        }

        // ------------------------------------------------------------------ rename hotkey suppression

        // As before: the mod's hotkeys stay quiet for as long as the rename box is open (not only while it has focus).
        protected override void Update()
        {
            base.Update();
            TextInputHotkeySuppressor.SetActive(RenameHotkeySuppressContext,
                showWindow && WindowLayoutUtility.ModLayerVisible && _renamingShipCrew);
        }

        protected override void OnDestroy()
        {
            TextInputHotkeySuppressor.SetActive(RenameHotkeySuppressContext, false);
            base.OnDestroy();
        }

        private CrewAppearanceWindow GetAppearanceWindow()
        {
            if (_appearanceWindow == null)
                _appearanceWindow = GetComponent<CrewAppearanceWindow>();
            return _appearanceWindow;
        }

        private static string StatLine(Crewman c)
        {
            if (DeveloperMode.IsEnabled)
                return $"{c.TrueStatLine()}    Stamina: {c.CurrentStamina:F1}/{c.MaxStamina}    Model: {c.ModelIndex}";
            return c.AdvertisedStatLine();
        }

        private static void SetRestLocation(VirtualCrewManager mgr, Crewman crewman)
        {
            var context = CrewBoatContextResolver.ResolveAndLog();
            if (context == null || Refs.observerMirror == null)
                return;

            var mapper = new CrewSpaceMapper(context);
            var playerTransform = Refs.observerMirror.transform;
            Vector3 localPosition = mapper.WorldBoatLocalFromWorld(playerTransform.position);
            Quaternion localRotation = mapper.WorldBoatLocalRotationFromWorld(playerTransform.rotation);
            if (CrewNavigationCoordinator.Instance.TryProjectLocalToNavMesh(localPosition, out var projectedLocalPosition))
                localPosition = projectedLocalPosition;
            else
                CrewDebugLog.Warn("RuntimeNav", "Rest location could not be sampled onto the NavMesh crew='" + crewman.Name + "'");

            mgr.SetCrewRestLocation(crewman, localPosition, localRotation);
            CrewNavigationCoordinator.Instance.OnRestLocationChanged(crewman);
            CrewDebugLog.Debug("RuntimeNav", "Set rest location crew='" + crewman.Name + "'");
        }
    }
}
