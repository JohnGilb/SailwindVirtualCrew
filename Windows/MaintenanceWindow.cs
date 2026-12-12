using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public class MaintenanceWindow : KitWindow
    {
        private const float ButtonHeight = 28f;

        public override string WindowKey => "MaintenanceWindow";
        protected override string Title => "Maintenance";
        // The IMGUI window sized itself to 15 rows of ButtonHeight plus 300; the hull section adds six.
        protected override Rect DefaultRect => new Rect(560, 340, 300, ButtonHeight * 21 + 300f);
        // Developer mode shows the water and dirt to two decimals, read live.
        protected override float RefreshSeconds => DeveloperMode.IsEnabled ? 0.1f : 0.25f;
        // The developer buttons come and go with developer mode.
        protected override int StructureVersion => DeveloperMode.IsEnabled ? 1 : 0;

        private float waterLevel = 0f;
        private float dirtyLevel = 0f;
        private float _nextPollTime = 0f;
        private int bucketCount = 0;
        private const float PollInterval = 10f;

        private KitLabel _water, _bucket, _dirty, _hull;
        private KitButton _bail, _swab, _caulk;
        private KitSlider _start, _two, _all, _lightAt, _extinguishAt, _caulkAt;
        private KitToggle _autoLanterns, _refillLanterns, _autoCaulk;

        private static BoatDamage GetBoatDamage()
        {
            var topBoat = CrewBoatContextResolver.GetActiveTopBoat();
            return topBoat ? topBoat.GetComponent<BoatDamage>() : null;
        }

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override void Build(KitPanel body)
        {
            var manager = Manager;

            _water = body.Label("");
            _bucket = body.Label("");
            _dirty = body.Label("");
            _hull = body.Label("");

            _bail = body.Button("Bail Until Empty", () =>
            {
                var bd = GetBoatDamage();
                if (bd == null)
                    return;
                bucketCount = LocatorUtils.findItemCounts(new[] { "bucket" })[0];
                CrewCommands.Bail(SailwindVirtualCrew.Core.CommandSource.Player("Maintenance"), bd);
            });

            _swab = body.Button("Swab Decks", () =>
            {
                var cleanable = SwabDecksTask.GetCurrentShipCleanable();
                if (cleanable == null)
                    return;
                CrewCommands.SwabDecks(SailwindVirtualCrew.Core.CommandSource.Player("Maintenance"), cleanable);
                dirtyLevel = SwabDecksTask.GetDirtiness(cleanable);
            });

            _caulk = body.Button("Caulk Hull", () =>
                CrewCommands.CaulkHull(SailwindVirtualCrew.Core.CommandSource.Player("Maintenance")));

            body.Space(4);
            body.Label("Auto-Bailing");
            _start = ThresholdSlider(body, "Start",
                manager.MaintenanceBailOneDeckhandThresholdPercent,
                v => Manager.SetMaintenanceBailOneDeckhandThreshold(v));
            _two = ThresholdSlider(body, "Two Deckhands",
                manager.MaintenanceBailTwoDeckhandsThresholdPercent,
                v => Manager.SetMaintenanceBailTwoDeckhandsThreshold(v));
            _all = ThresholdSlider(body, "All Deckhands",
                manager.MaintenanceBailAllDeckhandsThresholdPercent,
                v => Manager.SetMaintenanceBailAllDeckhandsThreshold(v));

            body.Space(4);
            body.Label("Lanterns");
            _autoLanterns = body.Toggle("Automatic light/extinguish", manager.MaintenanceLanternAutoEnabled,
                v => Manager.SetMaintenanceLanternAutoEnabled(v));
            _lightAt = HourSlider(body, "Light at", manager.MaintenanceLanternLightHour,
                v => Manager.SetMaintenanceLanternLightHour(v));
            _extinguishAt = HourSlider(body, "Extinguish at", manager.MaintenanceLanternExtinguishHour,
                v => Manager.SetMaintenanceLanternExtinguishHour(v));
            _refillLanterns = body.Toggle("Quartermaster refills lanterns", manager.MaintenanceLanternRefillEnabled,
                v => Manager.SetMaintenanceLanternRefillEnabled(v));

            body.Space(4);
            body.Label("Hull");
            _autoCaulk = body.Toggle("Quartermaster caulks with oakum", manager.MaintenanceCaulkEnabled,
                v => Manager.SetMaintenanceCaulkEnabled(v));
            _caulkAt = ThresholdSlider(body, "Caulk at damage", manager.MaintenanceCaulkStartDamagePercent,
                v => Manager.SetMaintenanceCaulkStartDamage(v));

            if (DeveloperMode.IsEnabled)
            {
                body.Space(4);
                body.Button("Force Lantern Refill Scan", () =>
                {
                    int queued = CrewCommands.ScanLanternRefills(SailwindVirtualCrew.Core.CommandSource.Player("Maintenance"));
                    NotificationUi.instance?.ShowNotification(
                        queued >= 0
                            ? "Lantern refill scan queued " + queued + " request" + (queued == 1 ? "" : "s")
                            : "Lantern refill scan skipped");
                });
                body.Button("Set Half-Flooded", () =>
                {
                    var freshBd = GetBoatDamage();
                    if (freshBd != null)
                    {
                        freshBd.waterLevel = 0.5f;
                        waterLevel = 0.5f;
                        _nextPollTime = Time.time + PollInterval;
                    }
                });
            }
        }

        // Reads the water and dirt: live in developer mode, otherwise every PollInterval seconds of game time.
        private void Poll()
        {
            if (!DeveloperMode.IsEnabled)
            {
                if (Time.time < _nextPollTime)
                    return;
                _nextPollTime = Time.time + PollInterval;
            }
            var bd = GetBoatDamage();
            if (bd != null) waterLevel = bd.waterLevel;
            dirtyLevel = SwabDecksTask.GetDirtiness(SwabDecksTask.GetCurrentShipCleanable());
        }

        protected override void Refresh()
        {
            Poll();

            var manager = Manager;
            var bd = GetBoatDamage();
            var cleanable = SwabDecksTask.GetCurrentShipCleanable();

            string waterStr = DeveloperMode.IsEnabled
                ? $"{waterLevel * 100f:F2}%"
                : $"{waterLevel * 100f:F0}%";
            _water.Set($"Water: {waterStr}");
            string bucketLabel = bucketCount > 0 ? $"[{bucketCount}] Bucket" : "[ ] Bucket";
            _bucket.Set($"  {bucketLabel}");
            string dirtyStr = DeveloperMode.IsEnabled
                ? $"{dirtyLevel * 100f:F2}%"
                : $"{dirtyLevel * 100f:F0}%";
            _dirty.Set($"Dirty: {dirtyStr}");

            _bail.Interactable = bd != null && waterLevel > 0.05f;

            int swabQueued = manager.ActiveSwabDecksRequestCount;
            int swabCapacity = manager.SwabDecksRequestCapacity;
            _swab.Set($"Swab Decks ({swabQueued}/{swabCapacity})");
            _swab.Interactable = cleanable != null && dirtyLevel >= 0.01f && swabQueued < swabCapacity;

            _start.Value = manager.MaintenanceBailOneDeckhandThresholdPercent;
            _two.Value = manager.MaintenanceBailTwoDeckhandsThresholdPercent;
            _all.Value = manager.MaintenanceBailAllDeckhandsThresholdPercent;

            bool auto = manager.MaintenanceLanternAutoEnabled;
            _autoLanterns.Value = auto;
            _lightAt.Value = manager.MaintenanceLanternLightHour;
            _extinguishAt.Value = manager.MaintenanceLanternExtinguishHour;
            _lightAt.Interactable = auto;
            _extinguishAt.Interactable = auto;
            _refillLanterns.Value = manager.MaintenanceLanternRefillEnabled;

            // Damage oakum hasn't covered is what lets water in; the total is shown beside it.
            float uncaulked = bd != null ? MaintenanceRules.UncaulkedDamage(bd.hullDamage, bd.oakum, bd.waterUnitsCapacity) : 0f;
            _hull.Set(bd != null && bd.waterUnitsCapacity > 0f
                ? $"Hull damage: {bd.hullDamage * 100f:F0}% ({uncaulked * 100f:F0}% uncaulked)"
                : "Hull damage: -");
            bool caulking = manager.Tasks != null && manager.Tasks.OfType<CaulkHullTask>().Any();
            _caulk.Set(caulking ? "Caulk Hull (caulking)" : "Caulk Hull");
            _caulk.Interactable = !caulking && bd != null
                && MaintenanceRules.OakumNeeded(bd.hullDamage, bd.oakum, bd.waterUnitsCapacity) > MaintenanceRules.CaulkMinUnits;
            bool autoCaulk = manager.MaintenanceCaulkEnabled;
            _autoCaulk.Value = autoCaulk;
            _caulkAt.Value = manager.MaintenanceCaulkStartDamagePercent;
            _caulkAt.Interactable = autoCaulk;
        }

        private static KitSlider ThresholdSlider(KitPanel body, string label, float value, System.Action<float> setter) =>
            body.Slider(label, 0f, 100f, value, setter, v => Mathf.RoundToInt(v) + "%");

        private static KitSlider HourSlider(KitPanel body, string label, float hour, System.Action<float> setter) =>
            body.Slider(label, 0f, 24f, hour, setter, FormatHour);

        // 18.5 -> "6:30 PM"; whole hours drop the minutes, e.g. "6 AM".
        private static string FormatHour(float hour)
        {
            int totalMinutes = Mathf.RoundToInt(hour * 60f) % (24 * 60);
            int h24 = totalMinutes / 60;
            int minutes = totalMinutes % 60;
            int h12 = h24 % 12 == 0 ? 12 : h24 % 12;
            string suffix = h24 < 12 ? "AM" : "PM";
            return minutes == 0 ? h12 + " " + suffix : h12 + ":" + minutes.ToString("00") + " " + suffix;
        }
    }
}
