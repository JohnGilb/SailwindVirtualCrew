using System;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>The quartermaster's work a mod can make more pressing.</summary>
    public enum UpkeepWork
    {
        /// <summary>Sending deckhands to bail. The level is the water in the bilge, 0 to 1.</summary>
        Bail = 0,
        /// <summary>Having the hull caulked. The level is the damage oakum hasn't covered, 0 to 1.</summary>
        Caulk = 1,
    }

    /// <summary>The ship's upkeep, for other mods (docs/CrewApi.md): how soon the quartermaster acts.</summary>
    public static class CrewUpkeep
    {
        /// <summary>
        /// Changes how soon the quartermaster acts. Given the work and its level now, return what to multiply the player's
        /// thresholds by: 0.5 acts at half the level (bail early in a battle), 2 at twice, 1 leaves them alone. Several
        /// mods' answers multiply; the result is held between 0.05 and 20. Dispose the result to end it.
        /// </summary>
        /// <remarks>Asked once a second for bailing, and every caulking check, while a quartermaster is on duty.</remarks>
        public static IDisposable AddUrgency(string id, Func<UpkeepWork, double, double> thresholdScale) => Urgencies.Add(id, thresholdScale);

        private static readonly HookList<Func<UpkeepWork, double, double>> Urgencies =
            new HookList<Func<UpkeepWork, double, double>>(ApiHost.ReportFailure);

        internal static double ThresholdScale(UpkeepWork work, double level)
        {
            double scale = Urgencies.Through(1.0, (u, so) => so * u(work, level), s => s > 0 && !double.IsInfinity(s) && !double.IsNaN(s));
            return Math.Min(20, Math.Max(0.05, scale));
        }

        internal static void NewGame() => Urgencies.Reset();
    }
}
