using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class NavigatorWindow : KitWindow
    {
        public override string WindowKey => "NavigatorWindow";
        protected override string Title => "Navigator";
        protected override Rect DefaultRect => new Rect(860, 340, 330, _defaultHeight);

        private static NavigatorTools Tools => NavigatorTools.Instance;

        private const float ButtonHeight      = 28f;
        private const float BaseContentHeight = 300f;

        private static readonly NavigationMethod[] Methods =
        {
            NavigationMethod.Quadrant, NavigationMethod.SunCompass,
            NavigationMethod.Chronometer, NavigationMethod.Chronocompass,
            NavigationMethod.ChipLog,
        };

        private static readonly Color ProgressColor = Color.green;
        private static readonly Color CooldownColor = new Color(1f, 0.6f, 0f);

        // Time windows for each method
        // Quadrant: local 20:00–04:00 (wraps midnight)
        // Sun Compass: local 11:00–13:00
        // Chronometer: local 11:00–13:00
        // Chronocompass: local 08:00–16:00
        // Chip Log: any time

        private bool overrideTimeWindows = false;

        // The height the IMGUI window gave itself for what it showed (until the player resizes it).
        private float _defaultHeight = 400f;
        // What the widgets were built for (navigator present, developer mode, which rows show); a change rebuilds.
        private int _builtKey = int.MinValue;

        private KitLabel _name, _stats, _globalTime, _weather, _pendingLabel;
        private KitToggle _override;
        private KitBar _pendingBar;
        private readonly KitButton[] _toolButtons = new KitButton[5];
        private readonly KitBar[] _cooldownBars = new KitBar[5];
        private readonly List<KitLabel> _results = new List<KitLabel>();

        private bool EffectiveOverride    => DeveloperMode.IsEnabled && overrideTimeWindows;

        private bool CanUseMethod(NavigationMethod method)
        {
            return HasTool(method)
                && (EffectiveOverride || (VirtualCrewManager.Instance.IsNavigationMethodInTimeWindow(method) && !IsOnCooldown(method)));
        }

        private static bool HasTool(NavigationMethod method)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant: return Tools.HasQuadrant;
                case NavigationMethod.SunCompass: return Tools.HasSunCompass;
                case NavigationMethod.Chronometer: return Tools.HasChronometer;
                case NavigationMethod.Chronocompass: return Tools.HasChronocompass;
                case NavigationMethod.ChipLog: return Tools.HasChipLog;
                default: return false;
            }
        }

        private static string MethodLabel(NavigationMethod method)
        {
            switch (method)
            {
                case NavigationMethod.Quadrant: return "Quadrant";
                case NavigationMethod.SunCompass: return "Sun Compass";
                case NavigationMethod.Chronometer: return "Chronometer";
                case NavigationMethod.Chronocompass: return "Chronocompass";
                case NavigationMethod.ChipLog: return "Chip Log";
                default: return method.ToString();
            }
        }

        private bool IsOnCooldown(NavigationMethod m) =>
            VirtualCrewManager.Instance.IsNavigationToolOnCooldown(m);

        // ------------------------------------------------------------------ structure

        private static int PendingState(NavigateTask pending)
        {
            if (pending == null) return 0;
            if (pending.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Open) return 1;
            if (pending.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working) return 2;
            return 3;
        }

        private int ComputeKey(VirtualCrewManager manager, Crewman navigator, NavigateTask pending)
        {
            int key = navigator == null ? 1 : 2;
            key = key * 2 + (DeveloperMode.IsEnabled ? 1 : 0);
            key = key * 2 + (ShouldShowGlobalTime(manager, navigator) ? 1 : 0);
            key = key * 4 + PendingState(pending);
            for (int i = 0; i < Methods.Length; i++)
                key = key * 2 + (IsOnCooldown(Methods[i]) ? 1 : 0);
            var results = manager.RecentNavigationResults;
            key = key * 31 + results.Count;
            for (int i = 0; i < results.Count; i++)
                key = key * 2 + (results[i].Contains("\n") ? 1 : 0);
            return key;
        }

        // The IMGUI window's height formula, kept so the window opens at the same size.
        private float ComputeDefaultHeight(VirtualCrewManager manager, Crewman navigator, NavigateTask pending)
        {
            bool showGlobalTime = ShouldShowGlobalTime(manager, navigator);

            float contentHeight = ButtonHeight * 2                               // name + stats
                                + (showGlobalTime ? ButtonHeight : 0f)           // chronometer global time
                                + ButtonHeight                                   // Search for Tools button
                                + 4f + ButtonHeight                              // space + weather label
                                + 4f                                             // space
                                + (DeveloperMode.IsEnabled ? ButtonHeight : 0f) // override toggle
                                + Methods.Length * ButtonHeight;                 // instrument buttons

            if (pending != null)
                contentHeight += pending.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working
                    ? 14f + ButtonHeight   // progress bar + label
                    : ButtonHeight;        // status label

            foreach (NavigationMethod m in Methods)
            {
                if (IsOnCooldown(m))
                    contentHeight += ButtonHeight + 14f; // label + cooldown bar
            }

            contentHeight += 4f + ButtonHeight; // space + "Recent Fixes:" label
            if (manager.RecentNavigationResults.Count > 0)
            {
                int totalLines = 0;
                foreach (var r in manager.RecentNavigationResults)
                    totalLines += r.Contains("\n") ? 2 : 1;
                contentHeight += totalLines * ButtonHeight;
            }
            else
            {
                contentHeight += ButtonHeight; // "No fixes taken."
            }

            return BaseContentHeight + contentHeight;
        }

        // ------------------------------------------------------------------ view

        protected override void Build(KitPanel body)
        {
            _name = _stats = _globalTime = _weather = _pendingLabel = null;
            _override = null;
            _pendingBar = null;
            _results.Clear();
            for (int i = 0; i < Methods.Length; i++)
            {
                _toolButtons[i] = null;
                _cooldownBars[i] = null;
            }

            var manager   = VirtualCrewManager.Instance;
            var navigator = manager.Navigator;
            var pending   = manager.NavigateTasks.FirstOrDefault();
            _builtKey = ComputeKey(manager, navigator, pending);

            float height = ComputeDefaultHeight(manager, navigator, pending);
            if (!Mathf.Approximately(height, _defaultHeight))
            {
                _defaultHeight = height;
                var p = GetPosition();
                SetPosition(p[0], p[1], p[2]); // re-applies the default height unless the player sized the window
            }

            // ── Navigator stats ─────────────────────────────────────────────
            if (navigator == null)
            {
                body.Label("No navigator in crew.");
                return;
            }

            _name = body.Label("");
            _stats = body.Label("");
            if (ShouldShowGlobalTime(manager, navigator))
                _globalTime = body.Label("");

            // ── Tool search ─────────────────────────────────────────────────
            body.Button("Search for Tools", () => Tools.ScanForTools());

            // ── Equipment status ────────────────────────────────────────────
            body.Space(4);
            _weather = body.Label("", KitTextStyle.Body, TextAnchor.MiddleLeft);

            // ── Instrument buttons ──────────────────────────────────────────
            body.Space(4);
            if (DeveloperMode.IsEnabled)
                _override = body.Toggle("Override time windows", overrideTimeWindows, v => overrideTimeWindows = v);

            for (int i = 0; i < Methods.Length; i++)
            {
                var method = Methods[i];
                _toolButtons[i] = body.Button("", () => QueueNavigation(VirtualCrewManager.Instance, method));
            }

            // ── Pending task indicator ──────────────────────────────────────
            int state = PendingState(pending);
            if (state == 1 || state == 2)
                _pendingLabel = body.Label("");
            if (state == 2)
            {
                _pendingBar = body.Bar(14f);
                _pendingBar.Color = ProgressColor;
            }

            // ── Tool cooldowns ──────────────────────────────────────────────
            for (int i = 0; i < Methods.Length; i++)
            {
                if (!IsOnCooldown(Methods[i]))
                    continue;
                body.Label(VirtualCrewManager.GetNavigationToolLabel(Methods[i]) + " exhausted for now");
                _cooldownBars[i] = body.Bar(14f);
                _cooldownBars[i].Color = CooldownColor;
            }

            // ── Recent fixes ────────────────────────────────────────────────
            body.Space(4);
            body.Label("Recent Fixes:");
            int count = manager.RecentNavigationResults.Count;
            if (count == 0)
                body.Label("No fixes taken.");
            for (int i = 0; i < count; i++)
                _results.Add(body.Label(""));
        }

        protected override void Refresh()
        {
            var manager   = VirtualCrewManager.Instance;
            var navigator = manager.Navigator;
            var pending   = manager.NavigateTasks.FirstOrDefault();
            if (ComputeKey(manager, navigator, pending) != _builtKey)
            {
                RequestRebuild();
                return;
            }
            if (navigator == null)
                return;

            _name.Set($"Navigator: {navigator.Name}");
            if (DeveloperMode.IsEnabled)
                _stats.Set($"Dexterity: {navigator.Dexterity}   Intelligence: {navigator.Intelligence}");
            else
                _stats.Set($"Dexterity: {navigator.AdvertisedStatText("D")}   Intelligence: {navigator.AdvertisedStatText("I")}");

            if (_globalTime != null)
                _globalTime.Set($"Global Time: {FormatGlobalTimeMinute()}");

            _weather.Set($"Weather: {Tools.CurrentWeather}");

            if (_override != null)
                _override.Value = overrideTimeWindows;

            bool navFree = !navigator.IsOccupied && pending == null;
            for (int i = 0; i < Methods.Length; i++)
            {
                var method = Methods[i];
                _toolButtons[i].Set(ToolButtonLabel(HasTool(method), MethodLabel(method)));
                _toolButtons[i].Interactable = navFree && CanUseMethod(method);
            }

            if (pending != null)
            {
                if (pending.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Open)
                    _pendingLabel?.Set("Waiting for navigator...");
                else if (pending.Status == SailwindVirtualCrew.Core.CrewTaskStatus.Working)
                {
                    _pendingLabel?.Set($"[{pending.Navigator?.Name}] plotting...");
                    if (_pendingBar != null)
                        _pendingBar.Value = (float)(pending.Progress ?? 0);
                }
            }

            for (int i = 0; i < Methods.Length; i++)
                if (_cooldownBars[i] != null)
                    _cooldownBars[i].Value = manager.GetNavigationToolCooldownProgress(Methods[i]);

            var results = manager.RecentNavigationResults;
            for (int i = 0; i < _results.Count && i < results.Count; i++)
                _results[i].Set(results[i]);
        }

        private static string ToolButtonLabel(bool hasTool, string label)
        {
            return (hasTool ? "[x] " : "[ ] ") + label;
        }

        private bool ShouldShowGlobalTime(VirtualCrewManager manager, Crewman navigator)
        {
            return manager.IsCrewAvailable(navigator) && Tools.HasChronometer;
        }

        private static string FormatGlobalTimeMinute()
        {
            int totalMinutes = Mathf.RoundToInt(Sun.sun.globalTime * 60f);
            totalMinutes %= 24 * 60;
            if (totalMinutes < 0)
                totalMinutes += 24 * 60;

            int hour = totalMinutes / 60;
            int minute = totalMinutes % 60;
            return $"{hour:00}:{minute:00}";
        }

        private void QueueNavigation(VirtualCrewManager manager, NavigationMethod method)
        {
            if (!manager.TryAddNavigateRequest(method, out string reason, requireTimeWindow: !EffectiveOverride))
                manager.AddNavigationMessage(reason);
        }
    }
}
