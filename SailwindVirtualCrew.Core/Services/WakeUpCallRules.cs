using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// "Keep them coming until my wake-up call" (docs/Galley.md): with Rouse and Cold Pillow set and NANDTweaks' Drunken
    /// Sleep on, the steward tops the sleeping Captain up with drink so they wake to Rouse at 95-100% energy rather than
    /// as soon as the bar fills. Below <see cref="Hold"/> nothing is poured: a Captain woken early by flooding or a
    /// collision is not left drained. From there the steward keeps the bar a little above it (<see cref="HoverHours"/>
    /// ahead it is to be no higher than <see cref="HoverCeiling"/>), and as the alarm nears lets it climb along a glide
    /// path to <see cref="GlideTarget"/> at the alarm, the bar rising as fast as it would undosed. A dose, or none, that
    /// carries the bar to the alarm without filling it (<see cref="Ceiling"/>) ends the pouring: the fewest units that
    /// do, so it ends as high as it may. A drink on top of much alcohol lengthens its whole tail, so near the end a unit
    /// moves the bar at the alarm by many points: a final dose that would leave it under <see cref="FinalFloor"/> waits,
    /// while the bar may rise a little (<see cref="WaitCeiling"/>), for the alcohol to fade. The bars are stepped as
    /// <see cref="DrunkenSleepRules"/> steps them.
    /// </summary>
    public static class WakeUpCallRules
    {
        /// <summary>The bar the Captain is let sleep up to before the first drink.</summary>
        public const float Hold = 90f;
        /// <summary>While the alarm is out of reach, the bar this far ahead is to be no higher than <see cref="HoverCeiling"/>.</summary>
        public const float HoverHours = 0.5f;
        public const float HoverCeiling = Hold + 2f;
        /// <summary>Where the glide path ends: the bar at the alarm.</summary>
        public const float GlideTarget = 98f;
        /// <summary>A final dose is to leave the bar at least this at the alarm, if waiting may still better it.</summary>
        public const float FinalFloor = 95f;
        /// <summary>Waiting for a better final dose, the bar is to stay under this <see cref="WaitHours"/> ahead.</summary>
        public const float WaitCeiling = 98f;
        public const float WaitHours = 0.25f;
        /// <summary>The bar is not to reach this before the alarm (the game wakes at <see cref="DrunkenSleepRules.Rested"/>).</summary>
        public const float Ceiling = 99.5f;
        /// <summary>The steward's walk to the bed after the alarm: the Captain is to stay asleep this much longer.</summary>
        public const float RouseMarginHours = 0.25f;

        /// <summary>A drink aboard: its liquid, the alcohol in a unit, the whole units there are.</summary>
        public struct Stock
        {
            public int Liquid;
            public float AlcoholPerUnit;
            public int Units;

            public Stock(int liquid, float alcoholPerUnit, int units)
            {
                Liquid = liquid;
                AlcoholPerUnit = alcoholPerUnit;
                Units = units;
            }
        }

        /// <summary>What to pour now: <see cref="Units"/> of <see cref="Liquid"/>; none when Units is 0.</summary>
        public struct Pour
        {
            public int Liquid;
            public int Units;
            /// <summary>The final dose: it carries the Captain to the alarm (else it holds the bar near <see cref="Hold"/>).</summary>
            public bool Final;
        }

        /// <summary>Game hours from <paramref name="localHour"/> until the clock next reads <paramref name="alarmHour"/>.</summary>
        public static float HoursUntil(float localHour, float alarmHour)
        {
            float h = (alarmHour - localHour) % 24f;
            return h < 0f ? h + 24f : h;
        }

        /// <summary>Nothing more drunk: the bar's peak over <paramref name="hours"/> from now and where it ends.</summary>
        public static void Project(float sleep, float sleepDebt, float alcohol, float hours, out float peak, out float end)
        {
            float s = Clamp(sleep, 0f, 100f), d = Clamp(sleepDebt, 0f, 100f), a = Clamp(alcohol, 0f, DrunkenSleepRules.AlcoholCap);
            peak = s;
            for (float t = 0f; t < hours; t += DrunkenSleepRules.StepHours)
            {
                DrunkenSleepRules.StepAsleep(ref s, ref d, ref a);
                if (s > peak)
                    peak = s;
            }
            end = s;
        }

        /// <summary>
        /// Whether the Captain, as they are, sleeps on until the alarm (and the steward's walk to the bed) undosed.
        /// </summary>
        public static bool SleepsToAlarm(float sleep, float sleepDebt, float alcohol, float hoursToAlarm) =>
            SleepsToAlarm(sleep, sleepDebt, alcohol, hoursToAlarm, out _);

        /// <summary>The same, with the bar at the alarm.</summary>
        public static bool SleepsToAlarm(float sleep, float sleepDebt, float alcohol, float hoursToAlarm, out float atAlarm)
        {
            Project(sleep, sleepDebt, alcohol, hoursToAlarm, out float peak, out atAlarm);
            Project(atAlarm, sleepDebt, Math.Max(0f, alcohol - DrunkenSleepRules.AlcoholFade * hoursToAlarm), RouseMarginHours,
                out float after, out _);
            return Math.Max(peak, after) < Ceiling;
        }

        /// <summary>
        /// The drink to pour the sleeping Captain now, of those aboard: of the doses each drink would take, the one with
        /// the least alcohol in it (then the fewest units).
        /// </summary>
        public static Pour Plan(float sleep, float sleepDebt, float alcohol, float hoursToAlarm, IEnumerable<Stock> stocks)
        {
            var best = new Pour();
            if (sleep < Hold || hoursToAlarm <= 0f || SleepsToAlarm(sleep, sleepDebt, alcohol, hoursToAlarm))
                return best;

            float bestAlcohol = float.MaxValue;
            foreach (var stock in stocks)
            {
                int units = UnitsFor(sleep, sleepDebt, alcohol, hoursToAlarm, stock.AlcoholPerUnit, stock.Units, out bool final);
                if (units < 1)
                    continue;
                float poured = units * stock.AlcoholPerUnit;
                if (poured < bestAlcohol - 0.001f || (Math.Abs(poured - bestAlcohol) <= 0.001f && units < best.Units))
                {
                    bestAlcohol = poured;
                    best = new Pour { Liquid = stock.Liquid, Units = units, Final = final };
                }
            }
            return best;
        }

        /// <summary>
        /// Units of one drink to pour now (0: none yet): the fewer of the final dose (the fewest that keep the bar below
        /// <see cref="Ceiling"/> to the alarm) and the hovering dose (the fewest that keep it at most
        /// <see cref="HoverCeiling"/> <see cref="HoverHours"/> ahead). Never more than <paramref name="available"/>, nor
        /// past the alcohol cap. The caller has checked the Captain would wake before the alarm undosed.
        /// </summary>
        public static int UnitsFor(float sleep, float sleepDebt, float alcohol, float hoursToAlarm, float alcoholPerUnit,
                                   int available, out bool final)
        {
            final = false;
            if (alcoholPerUnit <= 0f || available < 1)
                return 0;
            float room = DrunkenSleepRules.AlcoholCap - Clamp(alcohol, 0f, DrunkenSleepRules.AlcoholCap);
            int most = Math.Min(available, (int)Math.Ceiling(room / alcoholPerUnit - 0.0001f));
            if (most < 1)
                return 0;

            // The glide path: the most the bar may be by the hover look-ahead, rising undosed from there to the target.
            // A Captain who went to bed above the band is held where they are (not drained down to it).
            float ahead = Math.Min(HoverHours, hoursToAlarm);
            float rate = DrunkenSleepRules.SleepGain * (sleepDebt < 100f ? DrunkenSleepRules.DebtShare : 1f);
            float hoverCeiling = Math.Max(Math.Max(HoverCeiling, Math.Min(sleep, WaitCeiling)),
                GlideTarget - rate * (hoursToAlarm - ahead));

            int finalUnits = -1, hoverUnits = most;
            float finalAtAlarm = 0f;
            for (int k = 1; k <= most; k++)
            {
                float a = Math.Min(DrunkenSleepRules.AlcoholCap, alcohol + k * alcoholPerUnit);
                if (SleepsToAlarm(sleep, sleepDebt, a, hoursToAlarm, out finalAtAlarm))
                {
                    finalUnits = k;
                    break;
                }
            }
            for (int k = 0; k <= most; k++)
            {
                float a = Math.Min(DrunkenSleepRules.AlcoholCap, alcohol + k * alcoholPerUnit);
                Project(sleep, sleepDebt, a, ahead, out _, out float then);
                if (then <= hoverCeiling)
                {
                    hoverUnits = k;
                    break;
                }
            }

            if (finalUnits > 0 && finalUnits <= hoverUnits)
            {
                // Short of the floor: better to wait, if the bar can rise a little meanwhile.
                if (finalAtAlarm < FinalFloor)
                {
                    Project(sleep, sleepDebt, alcohol, Math.Min(WaitHours, hoursToAlarm), out float peak, out _);
                    if (peak < WaitCeiling)
                        return 0;
                }
                final = true;
                return finalUnits;
            }
            return hoverUnits;
        }

        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : v > hi ? hi : v;
    }
}
