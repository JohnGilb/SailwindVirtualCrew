using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// "Keep them coming until my wake-up call" (WakeUpCallRules, docs/Galley.md): while the Captain sleeps in a bed aboard
    /// under Cold Pillow, with Rouse set, the steward keeps them asleep with drink until the alarm, to wake at 95-100%
    /// energy. Asleep, time and physics run in big steps, so the steward never walks or carries anything: the drink is
    /// taken out of the bottles aboard and put straight into the Captain.
    /// </summary>
    internal static class WakeUpCall
    {
        private const string Phase = "Galley";
        /// <summary>Game hours between looks at the Captain (the bar gains at most 0.8 in that time).</summary>
        private const float CheckHours = 0.1f;

        private static float _nextCheck = -1f;
        // Followed every frame: the crew's own Rouse alarm is looked at once a second, and in between the next alarm would
        // seem a day away.
        private static readonly DailyAlarm Alarm = new DailyAlarm();
        private static bool _alarmPassed;
        private static int _pouredUnits;
        private static float _pouredAlcohol;

        /// <summary>Why the mode can't be switched on now (for the window), or null.</summary>
        internal static string Unavailable()
        {
            var steward = VirtualCrewManager.Instance.Settings.Steward;
            if (!steward.RouseEnabled && !steward.ColdPillowEnabled)
                return "needs Rouse and Cold Pillow";
            if (!steward.RouseEnabled)
                return "needs Rouse";
            if (!steward.ColdPillowEnabled)
                return "needs Cold Pillow";
            if (!NandTweaksDrunkenSleep.On)
                return "needs NANDTweaks' Drunken Sleep";
            return null;
        }

        /// <summary>
        /// Called each frame of a Cold Pillow sleep (ColdPillowPatches), before the game looks at the sleep bar.
        /// </summary>
        internal static void Tick()
        {
            var manager = VirtualCrewManager.Instance;
            if (!manager.Settings.Steward.WakeUpCallEnabled || Unavailable() != null || Sun.sun == null
                || !GameState.eyesFullyClosed || manager.IsRousePending)
                return;

            // The alarm has gone: nothing more this sleep, whether or not the steward has come to the bed yet.
            if (Alarm.Advance(Sun.sun.localTime, manager.Settings.Steward.RouseHour))
                _alarmPassed = true;
            if (_alarmPassed)
                return;

            float now = GameState.day * 24f + Sun.sun.globalTime;
            // A load or a jump back in time: look again now.
            if (_nextCheck >= 0f && now < _nextCheck && _nextCheck - now <= CheckHours)
                return;
            _nextCheck = now + CheckHours;

            float hours = WakeUpCallRules.HoursUntil(Sun.sun.localTime, manager.Settings.Steward.RouseHour);
            // Below the hold, or asleep to the alarm anyway, there's no need to know what's aboard.
            if (PlayerNeeds.sleep < WakeUpCallRules.Hold
                || WakeUpCallRules.SleepsToAlarm(PlayerNeeds.sleep, PlayerNeeds.sleepDebt, PlayerNeeds.alcohol, hours))
                return;

            var bottles = GalleyInventory.Bottles(GalleyRules.IsAlcohol);
            var stocks = bottles.GroupBy(b => Mathf.RoundToInt(b.amount))
                .Select(g => new WakeUpCallRules.Stock(g.Key, GalleyRules.EffectOf(g.Key).Alcohol, (int)GalleyInventory.Units(g)))
                .Where(s => s.Units > 0)
                .ToList();
            var pour = WakeUpCallRules.Plan(PlayerNeeds.sleep, PlayerNeeds.sleepDebt, PlayerNeeds.alcohol, hours, stocks);
            if (pour.Units < 1)
                return;

            float sleepBefore = PlayerNeeds.sleep, alcoholBefore = PlayerNeeds.alcohol;
            var drawn = Draw(bottles.Where(b => Mathf.RoundToInt(b.amount) == pour.Liquid), pour.Units);
            if (drawn.Count == 0)
                return;
            int units = drawn.Sum(d => d.Value);
            var effect = GalleyRules.EffectOf(pour.Liquid);
            PlayerNeeds.water += effect.Hydration * units;
            PlayerNeeds.alcohol = Mathf.Min(DrunkenSleepRules.AlcoholCap, PlayerNeeds.alcohol + effect.Alcohol * units);
            _pouredUnits += units;
            _pouredAlcohol += effect.Alcohol * units;

            CrewDebugLog.Info(Phase, "wake-up call: " + units + " " + GalleyRules.DrinkName(pour.Liquid)
                + (pour.Final ? " to carry the Captain to the alarm" : " to hold the Captain asleep")
                + " (" + hours.ToString("0.00") + " h to go; sleep " + sleepBefore.ToString("0.0") + ", debt "
                + PlayerNeeds.sleepDebt.ToString("0") + ", alcohol " + alcoholBefore.ToString("0") + " -> "
                + PlayerNeeds.alcohol.ToString("0") + ") from "
                + string.Join(", ", drawn.Select(d => "'" + d.Key.name + "' x" + d.Value).ToArray()));
        }

        /// <summary>The Captain woke: say what was poured this sleep (in the log) and start afresh.</summary>
        internal static void NoteWoke()
        {
            if (_pouredUnits > 0)
                CrewDebugLog.Info(Phase, "wake-up call: " + _pouredUnits + " units poured this sleep (" + _pouredAlcohol.ToString("0")
                    + " alcohol); woke at sleep " + PlayerNeeds.sleep.ToString("0.0") + ", alcohol " + PlayerNeeds.alcohol.ToString("0")
                    + (Sun.sun != null ? ", " + Sun.sun.localTime.ToString("0.00") + " local" : ""));
            Reset();
        }

        /// <summary>Forget the sleep so far (the Captain woke, or a load).</summary>
        internal static void Reset()
        {
            _pouredUnits = 0;
            _pouredAlcohol = 0f;
            _nextCheck = -1f;
            Alarm.Reset();
            _alarmPassed = false;
        }

        // The emptiest bottles first, to finish them off (as Galley.StartDrink draws).
        private static List<KeyValuePair<ShipItemBottle, int>> Draw(IEnumerable<ShipItemBottle> bottles, int units)
        {
            var drawn = new List<KeyValuePair<ShipItemBottle, int>>();
            int left = units;
            foreach (var bottle in bottles.OrderBy(b => b.health))
            {
                int take = Mathf.Min(left, Mathf.FloorToInt(bottle.health));
                if (take < 1)
                    continue;
                bottle.health -= take;
                if (bottle.health <= 0f)
                    bottle.EmptyBottle();
                else
                    bottle.UpdateLookText();
                drawn.Add(new KeyValuePair<ShipItemBottle, int>(bottle, take));
                left -= take;
                if (left <= 0)
                    break;
            }
            return drawn;
        }
    }
}
