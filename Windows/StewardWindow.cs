using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    public sealed class StewardWindow : KitWindow
    {
        public override string WindowKey => "StewardWindow";
        protected override string Title => "Steward";
        protected override Rect DefaultRect => new Rect(880, 520, 320, 420);
        // The galley survey looks over the whole vessel: not every frame.
        private const float GalleySurveySeconds = 2f;

        private bool _hasFoodScan;
        private int _looseFoodCount;
        private int _unsealedCrateFoodCount;
        private List<string> _looseFoodLines = new List<string>();
        private List<string> _unsealedCrateFoodLines = new List<string>();

        private KitLabel _steward;
        private KitSlider _thirst, _hunger;
        private KitToggle _tuckIn;
        private KitToggle _rouse;
        private KitToggle _coldPillow;
        private KitToggle _wakeUpCall;
        private KitSlider _rouseHour;
        private KitButton _philosophize;
        private KitLabel _galley;
        private KitButton[] _brews;
        private KitButton _soup;
        private KitToggle _soupMaking;
        private KitToggle _throwOutRotten;
        private float _nextGalleySurvey;


        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        protected override void Build(KitPanel body)
        {
            var manager = Manager;
            body.Space(4);
            _steward = body.Label("");

            _thirst = body.Slider("Thirst Limit", 0f, 100f, manager.StewardThirstLimitPercent,
                v => Manager.SetStewardThirstLimit(v), FormatPercent);
            _hunger = body.Slider("Hunger Limit", 0f, 100f, manager.StewardHungerLimitPercent,
                v => Manager.SetStewardHungerLimit(v), FormatPercent);

            _tuckIn = body.Toggle("Tuck In (carry me to bed below 5% energy)", manager.StewardTuckInEnabled,
                v => Manager.SetStewardTuckInEnabled(v));
            _rouse = body.Toggle("Rouse (get me out of bed at this local time)", manager.Settings.Steward.RouseEnabled,
                v => Manager.SetStewardRouseEnabled(v));
            _rouseHour = body.Slider("Rouse At", 0f, 23.75f, manager.Settings.Steward.RouseHour,
                v => Manager.Settings.Steward.SetRouseHour(v), QuartermasterWindow.FormatHour);
            _coldPillow = body.Toggle("Cold Pillow (let me sleep to 100% energy)", manager.Settings.Steward.ColdPillowEnabled,
                v => Manager.Settings.Steward.ColdPillowEnabled = v);
            _wakeUpCall = body.Toggle(WakeUpCallLabel, manager.Settings.Steward.WakeUpCallEnabled,
                v => Manager.Settings.Steward.WakeUpCallEnabled = v);

            _philosophize = body.Button("Philosophize with Steward",
                () => CrewCommands.StewardPhilosophy(SailwindVirtualCrew.Core.CommandSource.Player("Steward")));

            // The galley: brew coffee or tea and bring the Captain a mugful (docs/Galley.md).
            _galley = body.Label("");
            var brewRow = body.Row();
            _brews = new KitButton[GalleyRules.Brews.Length];
            for (int i = 0; i < GalleyRules.Brews.Length; i++)
            {
                int liquid = GalleyRules.Brews[i];
                string name = GalleyRules.DrinkName(liquid);
                _brews[i] = brewRow.Button(char.ToUpper(name[0]) + name.Substring(1), () =>
                {
                    CrewCommands.StewardBrew(SailwindVirtualCrew.Core.CommandSource.Player("Steward"), liquid);
                    _nextGalleySurvey = 0f;
                });
            }
            _soup = brewRow.Button("Soup", () =>
            {
                CrewCommands.StewardBrew(SailwindVirtualCrew.Core.CommandSource.Player("Steward"), StewardOrderDialog.SoupOrder);
                _nextGalleySurvey = 0f;
            });
            _nextGalleySurvey = 0f;

            // Meals policy (also set in person: the Steward's Policies conversation).
            _soupMaking = body.Toggle("Meals: soup first (else single items first)", manager.Settings.Steward.PreferSoup,
                v => Manager.Settings.Steward.PreferSoup = v);
            _throwOutRotten = body.Toggle("Throw rotten food overboard (daily)", manager.Settings.Steward.ThrowOutRotten,
                v => Manager.Settings.Steward.ThrowOutRotten = v);

            body.Button("Scan for Food", () =>
            {
                Manager.ScanStewardFoodSources(
                    out _looseFoodCount,
                    out _unsealedCrateFoodCount,
                    out _looseFoodLines,
                    out _unsealedCrateFoodLines);
                _hasFoodScan = true;
                RequestRebuild();
            });

            if (_hasFoodScan)
                BuildFoodScanResults(body);
        }

        protected override void Refresh()
        {
            var manager = Manager;
            var steward = manager.FreshestCrewman(ShipRole.Steward);
            if (steward == null)
                _steward.Set("No available Steward");
            else if (DeveloperMode.IsEnabled)
                _steward.Set($"Steward: {steward.Name}  [{steward.FatigueTag}]   D{steward.Dexterity}  W{steward.Wisdom}");
            else
                _steward.Set($"Steward: {steward.Name}  [{steward.FatigueTag}]   D{steward.AdvertisedStatText("D")}  W{steward.AdvertisedStatText("W")}");

            _thirst.Value = manager.StewardThirstLimitPercent;
            _hunger.Value = manager.StewardHungerLimitPercent;
            _tuckIn.Value = manager.StewardTuckInEnabled;
            _rouse.Value = manager.Settings.Steward.RouseEnabled;
            _rouseHour.Value = manager.Settings.Steward.RouseHour;
            _coldPillow.Value = manager.Settings.Steward.ColdPillowEnabled;
            // Only with an alarm and Cold Pillow set (and Drunken Sleep); once on, it can always be switched off.
            string unavailable = WakeUpCall.Unavailable();
            _wakeUpCall.Value = manager.Settings.Steward.WakeUpCallEnabled;
            _wakeUpCall.Interactable = unavailable == null || manager.Settings.Steward.WakeUpCallEnabled;
            _wakeUpCall.Label = unavailable == null ? WakeUpCallLabel : WakeUpCallLabel + " - " + unavailable;
            _rouseHour.Interactable = manager.Settings.Steward.RouseEnabled;
            _soupMaking.Value = manager.Settings.Steward.PreferSoup;
            _throwOutRotten.Value = manager.Settings.Steward.ThrowOutRotten;
            _philosophize.Interactable = manager.CanStartStewardPhilosophy();
            RefreshGalley();
        }

        private void RefreshGalley()
        {
            if (_brews == null || Time.unscaledTime < _nextGalleySurvey)
                return;
            _nextGalleySurvey = Time.unscaledTime + GalleySurveySeconds;

            var ready = new List<string>();
            string why = null;
            for (int i = 0; i < _brews.Length; i++)
            {
                string missing = Galley.Survey(GalleyRules.Brews[i]);
                _brews[i].Interactable = missing == null;
                if (missing == null)
                    ready.Add(GalleyRules.DrinkName(GalleyRules.Brews[i]));
                else if (missing != "brew" && missing != "busy" && why == null)
                    why = StewardOrderDialog.MissingText(missing);
            }
            string soupMissing = Galley.SurveySoup();
            _soup.Interactable = soupMissing == null;

            var jobs = Galley.Jobs.Select(j => j.Name).ToList();
            if (jobs.Count > 0)
                _galley.Set("Galley: " + string.Join(", ", jobs.ToArray()));
            else
                _galley.Set(ready.Count > 0 || soupMissing == null ? "Galley: brew, cook and serve"
                    : "Galley: " + (why ?? "no coffee or tea aboard"));
        }

        private const string WakeUpCallLabel = "Keep them coming until my wake-up call (wake rested at Rouse)";

        private static string FormatPercent(float value) => Mathf.RoundToInt(value) + "%";

        // The scan's results (the old window showed them in a short scroll box; here they sit in the window's own
        // scroll area).
        private void BuildFoodScanResults(KitPanel body)
        {
            body.Label("Food: " + _looseFoodCount + " loose, " + _unsealedCrateFoodCount + " in unsealed crates");
            body.Label("Loose");
            BuildFoodLines(body, _looseFoodLines);
            body.Label("Unsealed Crates");
            BuildFoodLines(body, _unsealedCrateFoodLines);
        }

        private static void BuildFoodLines(KitPanel body, List<string> lines)
        {
            if (lines == null || lines.Count == 0)
            {
                body.Label("0");
                return;
            }

            foreach (var line in lines)
                body.Label(line);
        }
    }
}
