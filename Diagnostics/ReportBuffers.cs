using System;
using BlackBoxReports;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the mod records for problem reports, which Black Box writes (<see cref="CrewReport"/> has the rest of our part):
    ///  - <see cref="Log"/>: every line the mod logs, Debug included, whether or not Verbose logging is on.
    ///  - <see cref="Vessel"/>: the vessel recorder's records (boat, sails and crew header, snapshots, orders, crew
    ///    actions), in the diagnostic log's format, whether or not the diagnostic log file is being written.
    ///  - <see cref="Blueprints"/>: what the crew made of each distinct boat this session (where they walk and work), gzipped.
    /// Each keeps the newest data up to its size setting in [Report]. Without Black Box nothing is recorded.
    /// The ship's motion and build, the sleep record and the player are recorded by Black Box itself (game/ in a report).
    /// </summary>
    internal static class ReportBuffers
    {
        private const long Megabyte = 1024L * 1024L;

        /// <summary>Our part of the reports. It does nothing when Black Box is not installed.</summary>
        internal static readonly BlackBoxClient.Mod Box = BlackBoxClient.Register(Plugin.PLUGIN_ID);

        // Sized before the config is read so lines logged during start-up are kept.
        internal static readonly ReportBuffer Log = new ReportBuffer(Box, "crew-log.txt", 10 * Megabyte);
        internal static readonly ReportBuffer Vessel = new ReportBuffer(Box, "vessel.jsonl", 5 * Megabyte);
        internal static readonly BlueprintRing Blueprints = new BlueprintRing(Box.Installed ? 5 * Megabyte : 0)
        {
            Added = entry => Box.AddBinaryFile(entry.FileName, () => entry.Gzip, inSessions: true),
            Dropped = entry => Box.AddBinaryFile(entry.FileName, null),
        };

        /// <summary>True when the vessel recorder should run for the buffer alone.</summary>
        internal static bool VesselEnabled => Vessel.Capacity > 0;

        internal static void ApplyConfig()
        {
            Log.Capacity = Megabytes(Plugin.ReportLogBufferMb);
            Vessel.Capacity = Megabytes(Plugin.ReportVesselBufferMb);
            Blueprints.Capacity = Box.Installed ? Megabytes(Plugin.ReportBlueprintBufferMb) : 0;
        }

        private static long Megabytes(BepInEx.Configuration.ConfigEntry<int> entry)
        {
            return entry == null ? 0 : Math.Max(0, entry.Value) * Megabyte;
        }
    }
}
