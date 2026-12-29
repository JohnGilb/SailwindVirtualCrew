using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>The quartermaster's charge: the supplies aboard, then the ship's upkeep (docs/SuppliesRefresh.md).</summary>
    public class QuartermasterWindow : KitWindow
    {
        private const float ButtonHeight = 28f;

        public override string WindowKey => "QuartermasterWindow";
        protected override string Title => "Quartermaster";
        // The IMGUI window sized itself to 15 rows of ButtonHeight plus 300; the hull section adds six.
        protected override Rect DefaultRect => new Rect(560, 340, 300, ButtonHeight * 21 + 300f);
        // Developer mode shows the water and dirt to two decimals, read live.
        protected override float RefreshSeconds => DeveloperMode.IsEnabled ? 0.1f : 0.25f;
        // The developer buttons come and go with developer mode.
        protected override int StructureVersion => DeveloperMode.IsEnabled ? 1 : 0;

        private float waterLevel = 0f;
        private float dirtyLevel = 0f; // raw, as swabbing judges it; shown as a share of the ship's maximum
        private float _nextPollTime = 0f;
        private int bucketCount = 0;
        private const float PollInterval = 10f;

        // The supplies survey looks over the whole scene: not every refresh.
        private const float SurveySeconds = 5f;
        private float _nextSurvey;
        // Finding the trader is a search, but a quick one.
        private const float ResupplyCheckSeconds = 1f;
        private float _nextResupplyCheck;
        private string _resupplyWhyNot;
        // So is looking the ship over for bilge pumps.
        private const float PumpCheckSeconds = 1f;
        private float _nextPumpCheck;
        private bool _hasPump;

        private KitLabel _suppliesOf, _days, _barrels, _light, _stores, _crates;
        private KitToggle _automatic;
        private KitToggle[] _keep;
        private KitSlider[] _amounts;
        // Other mods' stores, as they stood when the window was built.
        private KitSlider[] _stock = new KitSlider[0];
        private IReadOnlyList<Api.StockKind> _stockKinds = new Api.StockKind[0];
        private KitButton _resupply, _packFood;
        // As of the last survey.
        private int _looseFood, _assignedCrates, _freeSlots;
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

            _suppliesOf = body.Heading("Supplies");
            _days = body.Label("");
            _barrels = body.Label("");
            _light = body.Label("");
            _stores = body.Label("");
            _crates = body.Label("");
            _nextSurvey = 0f;
            _nextResupplyCheck = 0f;
            _nextPumpCheck = 0f;
            BuildPolicies(body);

            body.Space(4);
            body.Heading("Ship");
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
                CrewCommands.Bail(SailwindVirtualCrew.Core.CommandSource.Player("Quartermaster"), bd);
            });

            _swab = body.Button("Swab Decks", () =>
            {
                var cleanable = SwabDecksTask.GetCurrentShipCleanable();
                if (cleanable == null)
                    return;
                CrewCommands.SwabDecks(SailwindVirtualCrew.Core.CommandSource.Player("Quartermaster"), cleanable);
                dirtyLevel = SwabDecksTask.GetDirtiness(cleanable);
            });

            _caulk = body.Button("Caulk Hull", () =>
                CrewCommands.CaulkHull(SailwindVirtualCrew.Core.CommandSource.Player("Quartermaster")));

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
                    int queued = CrewCommands.ScanLanternRefills(SailwindVirtualCrew.Core.CommandSource.Player("Quartermaster"));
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

        // What a resupply buys (also set in person: the Quartermaster's Policies conversation), and the order itself.
        private void BuildPolicies(KitPanel body)
        {
            var settings = Manager.Settings.Quartermaster;
            _automatic = body.Toggle("Automatic resupply", settings.Automatic, v => Manager.Settings.Quartermaster.Automatic = v);
            _keep = QuartermasterPoliciesDialog.Fills.Select(supply => body.Toggle(
                "Keep " + QuartermasterPoliciesDialog.NameOf(supply).ToLowerInvariant() + " full", settings.IsKept(supply),
                v => Manager.Settings.Quartermaster.SetKept(supply, v))).ToArray();
            _amounts = QuartermasterPoliciesDialog.Amounts.Select(supply =>
            {
                var choices = QuartermasterSettings.Choices(supply);
                System.Func<float, int> amount = v => choices[Mathf.Clamp(Mathf.RoundToInt(v), 0, choices.Count - 1)];
                return body.Slider(QuartermasterPoliciesDialog.NameOf(supply), 0f, choices.Count - 1, IndexOf(supply),
                    v => Manager.Settings.Quartermaster.Set(supply, amount(v)),
                    v => QuartermasterPoliciesDialog.AmountText(supply, amount(v)), wholeNumbers: true);
            }).ToArray();
            _stockKinds = Api.CrewStores.StockKinds;
            _stock = _stockKinds.Select(kind =>
            {
                var choices = kind.Amounts;
                System.Func<float, int> amount = v => choices[Mathf.Clamp(Mathf.RoundToInt(v), 0, choices.Count - 1)];
                return body.Slider(kind.DisplayName, 0f, choices.Count - 1, IndexOf(kind),
                    v => Api.CrewStores.SetAmount(kind, amount(v)),
                    v => QuartermasterPoliciesDialog.StoreText(amount(v)), wholeNumbers: true);
            }).ToArray();
            _resupply = body.Button("Resupply", () =>
            {
                // Closes the inventory if the mouse was freed with it; the mouse stays free after the conversation.
                FreeMouseMode.OpenConversation(() => CrewCommands.Resupply(SailwindVirtualCrew.Core.CommandSource.Player("Quartermaster")));
                _nextSurvey = 0f;
            });
            _packFood = body.Button("Pack Loose Food", () =>
            {
                CrewCommands.PackLooseFood(SailwindVirtualCrew.Core.CommandSource.Player("Quartermaster"));
                _nextSurvey = 0f;
            });
        }

        private void RefreshPackFood(bool kept)
        {
            int packing = LooseFood.Packing;
            string why = !kept ? "no quartermaster"
                : _looseFood == 0 ? (packing > 0 ? packing + " to go" : "none lying about")
                : _assignedCrates == 0 ? "no crates assigned"
                : _freeSlots <= packing ? "crates full" : null;
            _packFood.Set("Pack Loose Food (" + (why ?? _looseFood.ToString()) + ")");
            _packFood.Interactable = why == null;
        }

        private static int IndexOf(SupplyAmount supply) =>
            Mathf.Max(0, QuartermasterSettings.Choices(supply).ToList().IndexOf(Manager.Settings.Quartermaster.Amount(supply)));

        private static int IndexOf(Api.StockKind kind) =>
            Mathf.Max(0, kind.Amounts.ToList().IndexOf(Api.CrewStores.AmountToKeep(kind)));

        private void RefreshPolicies(bool kept)
        {
            for (int i = 0; i < _stock.Length; i++)
            {
                _stock[i].Value = IndexOf(_stockKinds[i]);
                _stock[i].Interactable = kept;
            }
            if (!_stockKinds.SequenceEqual(Api.CrewStores.StockKinds))
                RequestRebuild();
            var settings = Manager.Settings.Quartermaster;
            _automatic.Value = settings.Automatic;
            _automatic.Interactable = kept;
            for (int i = 0; i < _keep.Length; i++)
            {
                _keep[i].Value = settings.IsKept(QuartermasterPoliciesDialog.Fills[i]);
                _keep[i].Interactable = kept;
            }
            for (int i = 0; i < _amounts.Length; i++)
            {
                _amounts[i].Value = IndexOf(QuartermasterPoliciesDialog.Amounts[i]);
                _amounts[i].Interactable = kept;
            }
        }

        private void RefreshResupply()
        {
            if (Time.unscaledTime >= _nextResupplyCheck)
            {
                _nextResupplyCheck = Time.unscaledTime + ResupplyCheckSeconds;
                _resupplyWhyNot = Manager.BestAvailableQuartermaster() == null ? "no quartermaster free"
                    : SuppliesService.WhyNot(out _) != null ? "not at a port" : null;
            }

            // The inventory gives the cursor up to the button; another game menu (map table, shipyard...) keeps it.
            string why = _resupplyWhyNot ?? (FreeMouseMode.OtherMenuHoldsCursor ? "close the menu first" : null);
            _resupply.Set(why == null ? "Resupply" : "Resupply (" + why + ")");
            _resupply.Interactable = why == null;
        }

        // The supplies aboard; greyed out without a quartermaster to look after them.
        private void RefreshSupplies()
        {
            bool kept = Manager.Crew.Any(c => c.Role == ShipRole.Quartermaster);
            RefreshPolicies(kept);
            RefreshResupply();
            if (Time.unscaledTime >= _nextSurvey)
            {
                _nextSurvey = Time.unscaledTime + SurveySeconds;
                RefreshSurvey(kept);
            }
            RefreshPackFood(kept);
        }

        private void RefreshSurvey(bool kept)
        {
            _suppliesOf.Set(kept ? "Supplies" : "Supplies (no quartermaster aboard)");
            var all = new[] { _days, _barrels, _light, _stores, _crates };
            foreach (var label in all)
                label.Color = kept ? (Color?)null : Muted(KitTheme.Text);

            var s = SuppliesSurvey.Take();
            _looseFood = s.LooseFood;
            _assignedCrates = s.QuartermasterCrates;
            _freeSlots = s.FreeSlots;
            if (!s.HasVessel)
            {
                foreach (var label in all)
                    label.Set("-");
                return;
            }
            _days.Set("Food: " + Days(s.FoodDays) + (s.SealedFoodDays >= 0.05f ? " (+" + Days(s.SealedFoodDays) + " sealed)" : "")
                + "\nWater: " + Days(s.WaterDays));
            _barrels.Set("Water barrels: " + Filled(s.Water) + "\nAlcohol barrels: " + Filled(s.Alcohol));
            _light.Set("Lamp oil: " + Filled(s.Oil) + "\nCandles: " + s.Candles);
            _stores.Set("Oakum: " + Filled(s.Oakum) + "\nFirewood: " + s.Firewood + "\nFishing hooks: " + s.Hooks
                + string.Concat(s.ModStores.Select(m => "\n" + m.Key.DisplayName + ": " + m.Value).ToArray()));
            _crates.Set(s.QuartermasterCrates == 0 ? "Assigned crates: none"
                : "Crates: " + s.QuartermasterCrates + ", " + s.FreeSlots + " of " + s.Slots + " slots free");
        }

        private static Color Muted(Color color) => new Color(color.r, color.g, color.b, color.a * 0.5f);

        private static string Days(float days) => days.ToString("0.0") + " days";

        private static string Filled(SuppliesSurvey.Fill fill) => fill.Count == 0 ? "none" : fill.Count + ", " + fill.Percent + "% full";

        protected override void Refresh()
        {
            Poll();
            RefreshSupplies();

            var manager = Manager;
            var bd = GetBoatDamage();
            var cleanable = SwabDecksTask.GetCurrentShipCleanable();

            string waterStr = DeveloperMode.IsEnabled
                ? $"{waterLevel * 100f:F2}%"
                : $"{waterLevel * 100f:F0}%";
            _water.Set($"Bilge water: {waterStr}");
            string bucketLabel = bucketCount > 0 ? $"[{bucketCount}] Bucket" : "[ ] Bucket";
            _bucket.Set($"  {bucketLabel}");
            float dirtyShare = SwabDecksTask.ShareOfMaxDirtiness(cleanable, dirtyLevel);
            string dirtyStr = DeveloperMode.IsEnabled
                ? $"{dirtyShare * 100f:F2}%"
                : $"{dirtyShare * 100f:F0}%";
            _dirty.Set($"Dirty: {dirtyStr}");

            if (Time.unscaledTime >= _nextPumpCheck)
            {
                _nextPumpCheck = Time.unscaledTime + PumpCheckSeconds;
                _hasPump = BailTask.UsablePumps(bd).Count > 0;
            }
            // By hand the crew can't take up the last 5%; a bilge pump draws it dry.
            _bail.Interactable = bd != null
                && waterLevel > (_hasPump ? MaintenanceRules.PumpNearlyDryLevel : MaintenanceRules.BailDoneLevel);

            int swabQueued = manager.ActiveSwabDecksRequestCount;
            int swabCapacity = manager.SwabDecksRequestCapacity;
            _swab.Set($"Swab Decks ({swabQueued}/{swabCapacity})");
            _swab.Interactable = cleanable != null && dirtyLevel >= 0.01f && swabQueued < swabCapacity;

            // A setting below what this ship can do is kept (for a ship with a pump) and shown as the lowest it can.
            float lowest = _hasPump ? MaintenanceRules.MinBailPercentWithPump : MaintenanceRules.MinBailPercentByHand;
            _start.Min = _two.Min = _all.Min = lowest;
            _start.Value = Mathf.Max(lowest, manager.MaintenanceBailOneDeckhandThresholdPercent);
            _two.Value = Mathf.Max(lowest, manager.MaintenanceBailTwoDeckhandsThresholdPercent);
            _all.Value = Mathf.Max(lowest, manager.MaintenanceBailAllDeckhandsThresholdPercent);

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
        internal static string FormatHour(float hour)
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
