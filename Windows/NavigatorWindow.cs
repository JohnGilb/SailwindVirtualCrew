using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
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

        // Ours always; a mod's while the first thing it needs is aboard.
        private static List<Instrument> Shown => Instruments.All.Where(i => i.IsOurs || ModInstruments.FirstItemSeen(i)).ToList();

        private static readonly Color ProgressColor = Color.green;
        private static readonly Color CooldownColor = new Color(1f, 0.6f, 0f);

        private bool overrideTimeWindows = false;

        // The height the IMGUI window gave itself for what it showed (until the player resizes it).
        private float _defaultHeight = 400f;
        // What the widgets were built for (navigator present, developer mode, which rows show); a change rebuilds.
        private int _builtKey = int.MinValue;

        private KitLabel _name, _stats, _globalTime, _weather, _pendingLabel;
        private KitToggle _override;
        private KitBar _pendingBar;
        // Those the widgets were built for, with a button and (while spent) a bar each.
        private List<Instrument> _shown = new List<Instrument>();
        private KitButton[] _toolButtons = new KitButton[0];
        private KitBar[] _cooldownBars = new KitBar[0];
        private readonly List<KitLabel> _results = new List<KitLabel>();

        private bool EffectiveOverride    => DeveloperMode.IsEnabled && overrideTimeWindows;

        private bool CanUse(Instrument instrument)
        {
            return Tools.Has(instrument)
                && (EffectiveOverride || (VirtualCrewManager.Instance.IsInstrumentInTimeWindow(instrument) && !IsOnCooldown(instrument)))
                && (instrument.IsOurs || ModInstruments.WhyNotNow(instrument) == null);
        }

        private bool IsOnCooldown(Instrument instrument) =>
            VirtualCrewManager.Instance.IsNavigationToolOnCooldown(instrument);

        // ------------------------------------------------------------------ structure

        private static int PendingState(NavigateTask pending)
        {
            if (pending == null) return 0;
            if (pending.Status == CrewTaskStatus.Open) return 1;
            if (pending.Status == CrewTaskStatus.Working) return 2;
            return 3;
        }

        private int ComputeKey(VirtualCrewManager manager, Crewman navigator, NavigateTask pending)
        {
            int key = navigator == null ? 1 : 2;
            key = key * 2 + (DeveloperMode.IsEnabled ? 1 : 0);
            key = key * 2 + (ShouldShowGlobalTime(manager, navigator) ? 1 : 0);
            key = key * 4 + PendingState(pending);
            foreach (var instrument in Shown)
                key = (key * 31 + instrument.Id.GetHashCode()) * 2 + (IsOnCooldown(instrument) ? 1 : 0);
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
                                + _shown.Count * ButtonHeight;                // instrument buttons

            if (pending != null)
                contentHeight += pending.Status == CrewTaskStatus.Working
                    ? 14f + ButtonHeight   // progress bar + label
                    : ButtonHeight;        // status label

            foreach (var instrument in _shown)
            {
                if (IsOnCooldown(instrument))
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
            _shown = Shown;
            _toolButtons = new KitButton[_shown.Count];
            _cooldownBars = new KitBar[_shown.Count];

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

            for (int i = 0; i < _shown.Count; i++)
            {
                var instrument = _shown[i];
                _toolButtons[i] = body.Button("", () => QueueNavigation(VirtualCrewManager.Instance, instrument));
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
            for (int i = 0; i < _shown.Count; i++)
            {
                if (!IsOnCooldown(_shown[i]))
                    continue;
                body.Label(_shown[i].Label + " exhausted for now");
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
            for (int i = 0; i < _shown.Count; i++)
            {
                var instrument = _shown[i];
                _toolButtons[i].Set(ToolButtonLabel(Tools.Has(instrument), instrument.Label));
                _toolButtons[i].Interactable = navFree && CanUse(instrument);
            }

            if (pending != null)
            {
                if (pending.Status == CrewTaskStatus.Open)
                    _pendingLabel?.Set("Waiting for navigator...");
                else if (pending.Status == CrewTaskStatus.Working)
                {
                    _pendingLabel?.Set($"[{pending.Navigator?.Name}] plotting...");
                    if (_pendingBar != null)
                        _pendingBar.Value = (float)(pending.Progress ?? 0);
                }
            }

            for (int i = 0; i < _shown.Count; i++)
                if (_cooldownBars[i] != null)
                    _cooldownBars[i].Value = manager.GetNavigationToolCooldownProgress(_shown[i]);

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
            return manager.IsCrewAvailable(navigator) && Tools.Has(Instruments.Chronometer);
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

        private void QueueNavigation(VirtualCrewManager manager, Instrument instrument)
        {
            if (!manager.TryAddNavigateRequest(instrument, out string reason, requireTimeWindow: !EffectiveOverride))
                manager.AddNavigationMessage(reason);
        }
    }
}
