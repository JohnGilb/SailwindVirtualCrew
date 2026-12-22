using System;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The in-memory buffers a problem report (<see cref="CrewReport"/>) and the session archive
    /// (<see cref="SessionArchive"/>) dump:
    ///  - <see cref="Log"/>: every line the mod logs, Debug included, whether or not Verbose logging is on.
    ///  - <see cref="Vessel"/>: the vessel recorder's records (boat, sails and crew header, snapshots, orders, crew
    ///    actions), in the diagnostic log's format, whether or not the diagnostic log file is being written.
    ///  - <see cref="Ship"/>: the ship's own motion twice a second, rudders and sails included (<see cref="ShipRecorder"/>).
    ///  - <see cref="Blueprints"/>: each distinct vessel blueprint this session (boat changes, shipyard visits), gzipped.
    /// Each keeps the newest data up to its size setting in [Report].
    /// </summary>
    internal static class ReportBuffers
    {
        private const long Megabyte = 1024L * 1024L;

        // Sized before the config is read so lines logged during start-up are kept.
        internal static readonly LogRing Log = new LogRing(10 * Megabyte);
        internal static readonly LogRing Vessel = new LogRing(5 * Megabyte);
        internal static readonly LogRing Ship = new LogRing(5 * Megabyte);
        internal static readonly BlueprintRing Blueprints = new BlueprintRing(20 * Megabyte);

        /// <summary>True when the vessel recorder should run for the buffer alone.</summary>
        internal static bool VesselEnabled => Vessel.Capacity > 0;

        internal static void ApplyConfig()
        {
            Log.Capacity = Megabytes(Plugin.ReportLogBufferMb);
            Vessel.Capacity = Megabytes(Plugin.ReportVesselBufferMb);
            Ship.Capacity = Megabytes(Plugin.ReportShipBufferMb);
            Blueprints.Capacity = Megabytes(Plugin.ReportBlueprintBufferMb);
        }

        private static long Megabytes(BepInEx.Configuration.ConfigEntry<int> entry)
        {
            return entry == null ? 0 : Math.Max(0, entry.Value) * Megabyte;
        }
    }
}
