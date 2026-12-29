using System;
using System.Collections.Generic;
using SailwindVirtualCrew.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The "Virtual Crew" launcher: a grid of two-letter buttons that show and hide the other windows, and the
    /// window-position lock. It is always shown while the mod's window layer is up (it has no close button), and its
    /// Update drives the crew-window key that raises and lowers that layer.
    /// </summary>
    public sealed class WindowLauncherWindow : KitWindow
    {
        private const float ButtonSize = 42f;
        private const float ButtonGap = 4f;
        private const int DefaultColumns = 4;
        private const float LockButtonHeight = 24f;

        private const string LockTooltip = "Lock window positions. Windows can still be shown, hidden, and resized.";
        private const string UnlockTooltip = "Unlock window positions so Virtual Crew windows can be moved again.";
        private const string ReportTooltip = "Save a zip of recent logs and this save, to post with a bug report.";
        private const string NoReportTooltip = "Reports need the Black Box mod. It comes with Virtual Crew, but isn't in your plugins folder.";

        private LauncherEntry[] entries =
        {
            new LauncherEntry("CrewWindow", "Deck Orders", "DO"),
            new LauncherEntry("SailGroupsWindow", "Sail Groups", "SG"),
            new LauncherEntry("SailsNowWindow", "Sails Now", "SN"),
            new LauncherEntry("WorkRequestsWindow", "Work Requests", "WR"),
            new LauncherEntry("NavigatorWindow", "Navigator", "NV"),
            new LauncherEntry("NavigatorMapWindow", "Navigator Map", "MP"),
            new LauncherEntry("QuartermasterWindow", "Quartermaster", "QM"),
            new LauncherEntry("SupercargoWindow", "Supercargo", "SC"),
            new LauncherEntry("StewardWindow", "Steward", "ST"),
            new LauncherEntry("FirstOfficerWindow", "First Officer", "FO"),
            new LauncherEntry("StandingOrdersWindow", "Standing Orders", "SO"),
            new LauncherEntry("PilotingWindow", "Piloting", "PL"),
            new LauncherEntry("SkullingWindow", "Skulling", "SK"),
            new LauncherEntry("CrewRosterWindow", "Crew Roster", "CR"),
            new LauncherEntry("ShipManagementWindow", "Ship Management", "SM"),
            new LauncherEntry("FlotillaWindow", "Flotilla", "FL"),
            new LauncherEntry("LookoutWindow", "Lookout", "LO"),
            new LauncherEntry("FavoriteActionsWindow", "Favorites", "FA"),
            new LauncherEntry("DeveloperWindow", "Developer Tools", "DV"),
        };

        private readonly Dictionary<string, Component> _componentCache = new Dictionary<string, Component>();
        private KitButton _lockButton;
        private KitButton[] _buttons;
        private int[] _shown;
        private KitLabel _tooltip;
        private string _hoverTooltip;

        public override string WindowKey => "WindowLauncherWindow";
        protected override string Title => "Virtual Crew";

        // How many icons a row holds; dragging the launcher's width changes it (a toolbar or a strip), and its height
        // follows the rows.
        private int _columns = DefaultColumns;

        protected override KitResize Resizable => KitResize.Horizontal;
        protected override float MinWidth => ButtonSize + ButtonGap + 28f;

        // Width and height as the IMGUI launcher sized itself: four 42px columns, a lock button, the grid's rows.
        protected override Rect DefaultRect
        {
            get
            {
                int rows = Mathf.CeilToInt(entries.Length / (float)_columns);
                float width = Mathf.Max(210f, DefaultColumns * (ButtonSize + ButtonGap) + 28f);
                float height = 48f + 2f * (LockButtonHeight + ButtonGap) + rows * (ButtonSize + ButtonGap) + 26f;
                return new Rect(20, 20, width, height);
            }
        }

        protected override void Awake()
        {
            showWindow = true;
            // The Navigator Map window is off by default: navigator maps are items the navigator draws now
            // (docs/NavigatorMaps.md). NavigatorMaps.ShowNavigatorMapWindow brings it back.
            if (Plugin.ShowNavigatorMapWindow != null && !Plugin.ShowNavigatorMapWindow.Value)
                entries = Array.FindAll(entries, e => e.WindowKey != "NavigatorMapWindow");
            base.Awake();
        }

        protected override void OnResized()
        {
            int columns = Mathf.Clamp(Mathf.FloorToInt((BodyWidth + ButtonGap) / (ButtonSize + ButtonGap)), 1, Mathf.Max(1, entries.Length));
            if (columns == _columns)
                return;
            _columns = columns;
            RequestRebuild(); // the rebuild re-reads DefaultRect, so the height follows the rows
        }

        // The launcher cannot be closed (only the window layer hides it).
        protected override bool Closable => false;

        protected override void Update()
        {
            WindowLayoutUtility.TickCrewWindowKey();
            // Always up with the window layer, as before (nothing else should hide it).
            showWindow = true;
            base.Update();
        }

        protected override void Build(KitPanel body)
        {
            _lockButton = body.Button("Lock Windows", () =>
            {
                WindowLayoutUtility.SetWindowPositionsLocked(!WindowLayoutUtility.WindowPositionsLocked);
                if (_hoverTooltip != null)
                    ShowTooltip(LockButtonTooltip());
            });
            _lockButton.Size(height: LockButtonHeight);
            AddHover(_lockButton, LockButtonTooltip);

            var report = body.Button("Report Issue", () => ReportBuffers.Box.OpenWindow());
            report.Interactable = ReportBuffers.Box.Installed;
            report.Size(height: LockButtonHeight);
            report.Set("Report Issue", "Report");
            AddHover(report, () => ReportBuffers.Box.Installed ? ReportTooltip : NoReportTooltip);

            _buttons = new KitButton[entries.Length];
            _shown = new int[entries.Length];
            for (int i = 0; i < entries.Length; i += _columns)
            {
                var row = body.Row(ButtonGap);
                // Fixed-size squares, left aligned (a short last row stays square).
                row.Go.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                // The window is never narrower than its content's minimum. A row asks for one button's width, not all of
                // its buttons', or the window could be widened but never narrowed again (OnResized re-flows the grid).
                (row.Go.GetComponent<LayoutElement>() ?? row.Go.AddComponent<LayoutElement>()).minWidth = ButtonSize;
                for (int column = 0; column < _columns && i + column < entries.Length; column++)
                {
                    int index = i + column;
                    var entry = entries[index];
                    var button = row.Button(entry.Icon, () => ToggleEntry(entry), ButtonSize);
                    button.Size(height: ButtonSize, width: ButtonSize);
                    button.Text.fontSize = 14;
                    button.Text.fontStyle = FontStyle.Bold;
                    button.Text.horizontalOverflow = HorizontalWrapMode.Overflow;
                    AddHover(button, () => entry.Title);
                    _buttons[index] = button;
                }
            }

            // The IMGUI launcher showed a hover tooltip by the pointer; here the hovered button's name shows below the grid.
            _tooltip = body.Label("", KitTextStyle.Small);
        }

        protected override void Refresh()
        {
            if (WindowLayoutUtility.WindowPositionsLocked)
                _lockButton.Set("Unlock Windows", "Unlock");
            else
                _lockButton.Set("Lock Windows", "Lock");

            for (int i = 0; i < entries.Length; i++)
            {
                var component = GetWindowComponent(entries[i].WindowKey);
                bool visible;
                bool canToggle = TryGetVisible(component, out visible);
                var button = _buttons[i];
                button.Interactable = canToggle;
                int shown = canToggle && visible ? 2 : 1;
                if (_shown[i] != shown)
                {
                    _shown[i] = shown;
                    button.TextColor = shown == 2 ? Color.cyan : (Color?)null;
                }
            }
        }

        private static string LockButtonTooltip() =>
            WindowLayoutUtility.WindowPositionsLocked ? UnlockTooltip : LockTooltip;

        private void ToggleEntry(LauncherEntry entry)
        {
            var component = GetWindowComponent(entry.WindowKey);
            bool visible;
            if (!TryGetVisible(component, out visible))
                return;
            if (component is KitWindow kit)
                kit.SetVisible(!visible);
            else
                WindowVisibilityUtility.TrySetVisible(component, !visible);
        }

        private static bool TryGetVisible(Component component, out bool visible)
        {
            if (component is KitWindow kit)
            {
                visible = kit.IsVisible;
                return true;
            }
            return WindowVisibilityUtility.TryGetVisible(component, out visible);
        }

        private Component GetWindowComponent(string key)
        {
            Component component;
            if (_componentCache.TryGetValue(key, out component) && component != null)
                return component;

            component = null;
            foreach (var candidate in GetComponents<IWindowPosition>())
                if (string.Equals(candidate.WindowKey, key, StringComparison.Ordinal))
                {
                    component = candidate as Component;
                    break;
                }
            _componentCache[key] = component;
            return component;
        }

        private void AddHover(KitButton button, Func<string> text)
        {
            var hover = button.Go.AddComponent<TooltipHover>();
            hover.Entered = () => ShowTooltip(text());
            hover.Exited = () => ShowTooltip(null);
        }

        private void ShowTooltip(string text)
        {
            _hoverTooltip = text;
            if (_tooltip != null)
                _tooltip.Set(_hoverTooltip);
        }

        private sealed class TooltipHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            internal Action Entered;
            internal Action Exited;
            private bool _inside;
            public void OnPointerEnter(PointerEventData e) { _inside = true; Entered?.Invoke(); }
            public void OnPointerExit(PointerEventData e) { _inside = false; Exited?.Invoke(); }
            private void OnDisable() { if (_inside) { _inside = false; Exited?.Invoke(); } }
        }

        private struct LauncherEntry
        {
            internal readonly string WindowKey;
            internal readonly string Title;
            internal readonly string Icon;

            internal LauncherEntry(string windowKey, string title, string icon)
            {
                WindowKey = windowKey;
                Title = title;
                Icon = icon;
            }
        }
    }
}
