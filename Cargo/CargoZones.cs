using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>What the player settled for one part of a painted cargo area (CargoArea.Zones), as saved with the ship.</summary>
    [Serializable]
    public class CargoZoneSaveData
    {
        // Null or empty: goes by its default name.
        public string name;
        // A cell of the part (column indices and floor height): the part it is in is the one meant, however it is repainted.
        public int ix, iz;
        public float floorY;
        // CargoKinds that aren't stowed there.
        public int barred;
    }

    /// <summary>
    /// The parts of the painted area that aren't joined to each other (the hold, the deck, a locker), each with a name, a
    /// place in the loading order, and the kinds of cargo it doesn't take.
    ///
    /// A zone is one or more islands (CollectIslands): islands that touch and lie at about the same height go together, so
    /// an open hatch's foot belongs to the hold around it while the deck above is a zone of its own.
    ///
    /// Until the player orders them, zones fill from the lowest up, those at the same height together (GetLevel). Once
    /// ordered, each zone is a level of its own, in the player's order; parts painted since come last.
    /// </summary>
    internal sealed partial class CargoArea
    {
        internal const int MaxZoneNameLength = 24;
        // Smaller parts than this (0.25 sq m) are stray cells, not worth listing unless the player settled something for them.
        internal const int LeastListedColumns = 25;
        // How far from its saved cell a part may still be found, once that cell was erased or its floor repainted.
        private const int AnchorReach = 15;
        private const float AnchorHeight = 0.5f;

        internal sealed class Zone
        {
            internal int Columns;
            internal float MeanFloor;
            /// <summary>Under a deck, for the most part.</summary>
            internal bool Roofed;
            /// <summary>The level it fills at: 0 first.</summary>
            internal int Level;
            internal string Name;
            internal bool Named => !string.IsNullOrEmpty(Setting?.name);
            internal CargoKinds Barred => Setting != null ? (CargoKinds)Setting.barred : CargoKinds.None;
            internal float SquareMetres => Columns * CellSize * CellSize;
            internal CargoZoneSaveData Setting;
            // The cell its setting is, or would be, kept by.
            internal PaintedRun Anchor;
            internal readonly List<int> Islands = new List<int>();
        }

        private readonly List<CargoZoneSaveData> zoneSettings = new List<CargoZoneSaveData>();
        private bool zonesOrdered;
        private readonly List<Zone> zones = new List<Zone>();
        private readonly Dictionary<RunId, Zone> zoneByRun = new Dictionary<RunId, Zone>();

        /// <summary>The player's own loading order is in force, rather than the lowest first.</summary>
        internal bool ZonesOrdered => zonesOrdered;

        /// <summary>The zones worth listing, in the order they fill.</summary>
        internal List<Zone> Zones
        {
            get
            {
                EnsureLevels();
                return zones.Where(z => z.Columns >= LeastListedColumns || z.Setting != null).ToList();
            }
        }

        internal Zone ZoneAt(int ix, int iz, float floorY)
        {
            EnsureLevels();
            return zoneByRun.TryGetValue(new RunId(ix, iz, floorY), out var zone) ? zone : null;
        }

        /// <summary>Whether cargo of these kinds may be stowed on a painted run.</summary>
        internal bool Takes(int ix, int iz, float floorY, CargoKinds kinds)
        {
            if (kinds == CargoKinds.None || zoneSettings.Count == 0)
                return true;
            var zone = ZoneAt(ix, iz, floorY);
            return zone == null || (zone.Barred & kinds) == 0;
        }

        /// <summary>Whether any part of the area turns away cargo of these kinds.</summary>
        internal bool Restricts(CargoKinds kinds)
        {
            if (kinds == CargoKinds.None || zoneSettings.Count == 0)
                return false;
            EnsureLevels();
            return zones.Any(z => (z.Barred & kinds) != 0);
        }

        internal void RenameZone(Zone zone, string name)
        {
            name = (name ?? "").Trim();
            if (name.Length > MaxZoneNameLength)
                name = name.Substring(0, MaxZoneNameLength).Trim();
            if (zone == null || (zone.Setting?.name ?? "") == name)
                return;
            // A name changes nothing for the packing, so it doesn't count as a change of the area; except that a part the
            // player's order didn't know takes its place in it now.
            if (zone.Setting == null && zonesOrdered)
                Version++;
            SettingOf(zone).name = name;
            NameZones();
        }

        internal void SetZoneTakes(Zone zone, CargoKinds kind, bool takes)
        {
            if (zone == null || (zone.Barred & kind) == 0 == takes)
                return;
            var setting = SettingOf(zone);
            setting.barred = (int)(takes ? zone.Barred & ~kind : zone.Barred | kind);
            Version++;
        }

        /// <summary>Moves a zone earlier (-1) or later (+1) in the loading order, which is the player's from then on.</summary>
        internal void MoveZone(Zone zone, int by)
        {
            var listed = Zones;
            int from = listed.IndexOf(zone), to = from + by;
            if (from < 0 || to < 0 || to >= listed.Count)
                return;
            listed.RemoveAt(from);
            listed.Insert(to, zone);
            var order = listed.Select(SettingOf).ToList();
            // Settings whose part isn't painted now keep their place after the rest.
            order.AddRange(zoneSettings.Where(s => !order.Contains(s)).ToList());
            zoneSettings.Clear();
            zoneSettings.AddRange(order);
            zonesOrdered = true;
            Version++;
        }

        /// <summary>Back to filling from the lowest up; names and what each part takes are kept.</summary>
        internal void ClearZoneOrder()
        {
            if (!zonesOrdered)
                return;
            zonesOrdered = false;
            Version++;
        }

        private CargoZoneSaveData SettingOf(Zone zone)
        {
            if (zone.Setting == null)
            {
                zone.Setting = new CargoZoneSaveData { ix = zone.Anchor.Ix, iz = zone.Anchor.Iz, floorY = zone.Anchor.Run.FloorY };
                zoneSettings.Add(zone.Setting);
            }
            return zone.Setting;
        }

        internal void WriteZones(VesselSaveData data)
        {
            data.cargoZones = zoneSettings.Count > 0 ? zoneSettings.ToList() : null;
            data.cargoZonesOrdered = zonesOrdered;
        }

        internal void ReadZones(VesselSaveData data)
        {
            zoneSettings.Clear();
            if (data?.cargoZones != null)
                zoneSettings.AddRange(data.cargoZones.Where(z => z != null));
            zonesOrdered = data != null && data.cargoZonesOrdered && zoneSettings.Count > 0;
            Version++;
        }

        private void ForgetZones()
        {
            zoneSettings.Clear();
            zonesOrdered = false;
        }

        // ------------------------------------------------------------------ working them out

        private void EnsureLevels()
        {
            if (levelsVersion != Version)
                ComputeLevels();
        }

        // Joins the islands into zones and gives each the player's settings. Leaves them in the default order.
        private void ComputeZones(List<List<PaintedRun>> islands, float[] meanFloors)
        {
            zones.Clear();
            zoneByRun.Clear();

            var root = new int[islands.Count];
            for (int i = 0; i < root.Length; i++)
                root[i] = i;
            int Find(int i)
            {
                while (root[i] != i)
                    i = root[i] = root[root[i]];
                return i;
            }

            if (islands.Count > 1)
            {
                var islandOf = new Dictionary<RunId, int>();
                for (int i = 0; i < islands.Count; i++)
                    foreach (var painted in islands[i])
                        islandOf[new RunId(painted)] = i;
                for (int i = 0; i < islands.Count; i++)
                    foreach (var painted in islands[i])
                        for (int n = 0; n < 2; n++)
                        {
                            int nx = painted.Ix + (n == 0 ? 1 : 0), nz = painted.Iz + (n == 1 ? 1 : 0);
                            if (!columns.TryGetValue(Key(nx, nz), out var column))
                                continue;
                            foreach (var run in column)
                                if (AreConnected(painted.Run, run) && islandOf.TryGetValue(new RunId(nx, nz, run.FloorY), out int other)
                                    && other != i && Mathf.Abs(meanFloors[i] - meanFloors[other]) <= LevelSeparation)
                                    root[Find(i)] = Find(other);
                        }
            }

            var byRoot = new Dictionary<int, Zone>();
            for (int i = 0; i < islands.Count; i++)
            {
                int r = Find(i);
                if (!byRoot.TryGetValue(r, out var zone))
                {
                    byRoot[r] = zone = new Zone();
                    zones.Add(zone);
                }
                zone.Islands.Add(i);
                foreach (var painted in islands[i])
                    zoneByRun[new RunId(painted)] = zone;
            }

            foreach (var zone in zones)
            {
                var runs = zone.Islands.SelectMany(i => islands[i]).ToList();
                zone.Columns = runs.Select(p => Key(p.Ix, p.Iz)).Distinct().Count();
                zone.MeanFloor = runs.Average(p => p.Run.FloorY);
                zone.Roofed = runs.Count(IsRoofed) * 2 >= runs.Count;
                float midX = (float)runs.Average(p => p.Ix), midZ = (float)runs.Average(p => p.Iz);
                float nearest = float.MaxValue;
                foreach (var painted in runs)
                {
                    float d = (painted.Ix - midX) * (painted.Ix - midX) + (painted.Iz - midZ) * (painted.Iz - midZ);
                    if (d < nearest)
                    {
                        nearest = d;
                        zone.Anchor = painted;
                    }
                }
            }

            // When two settled parts have been painted into one, the first of them speaks for it; the other waits in case
            // they are parted again.
            var astray = new List<CargoZoneSaveData>();
            foreach (var setting in zoneSettings)
            {
                var zone = ZoneOfCell(setting);
                if (zone == null)
                    astray.Add(setting);
                else if (zone.Setting == null)
                    zone.Setting = setting;
            }
            foreach (var setting in astray)
            {
                var zone = FindNear(setting);
                if (zone != null)
                    zone.Setting = setting;
            }
        }

        // Areas painted by older versions don't say whether they are open to the sky: those with nothing painted over them are
        // taken to be.
        private bool IsRoofed(PaintedRun painted) =>
            painted.Run.LegacyCap
                ? columns[Key(painted.Ix, painted.Iz)].Any(r => r.FloorY >= painted.Run.CeilingY - 0.05f)
                : !painted.Run.IsOpen;

        private Zone ZoneOfCell(CargoZoneSaveData setting)
        {
            if (columns.TryGetValue(Key(setting.ix, setting.iz), out var column))
                foreach (var run in column)
                    if (Mathf.Abs(run.FloorY - setting.floorY) <= AnchorHeight)
                        return zoneByRun[new RunId(setting.ix, setting.iz, run.FloorY)];
            return null;
        }

        // The nearest zone at the setting's height that isn't spoken for.
        private Zone FindNear(CargoZoneSaveData setting)
        {
            Zone best = null;
            int bestDistance = int.MaxValue;
            for (int dx = -AnchorReach; dx <= AnchorReach; dx++)
                for (int dz = -AnchorReach; dz <= AnchorReach; dz++)
                {
                    int d = dx * dx + dz * dz;
                    if (d >= bestDistance || !columns.TryGetValue(Key(setting.ix + dx, setting.iz + dz), out var column))
                        continue;
                    foreach (var run in column)
                    {
                        if (Mathf.Abs(run.FloorY - setting.floorY) > AnchorHeight)
                            continue;
                        var zone = zoneByRun[new RunId(setting.ix + dx, setting.iz + dz, run.FloorY)];
                        if (zone.Setting != null)
                            continue;
                        best = zone;
                        bestDistance = d;
                    }
                }
            return best;
        }

        // Sorts the zones into the order they fill, once their levels are set.
        private void FinishZones()
        {
            zones.Sort((a, b) => a.Level != b.Level ? a.Level.CompareTo(b.Level) : b.Columns.CompareTo(a.Columns));
            NameZones();
        }

        // Those without a name of their own go by where they are.
        private void NameZones()
        {
            foreach (bool roofed in new[] { true, false })
            {
                // Numbered by height and size, so that ordering or naming one doesn't rename the others.
                int number = 0;
                foreach (var zone in zones.Where(z => z.Roofed == roofed).OrderByDescending(z => z.Columns >= LeastListedColumns)
                    .ThenBy(z => Mathf.RoundToInt(z.MeanFloor / LevelSeparation)).ThenByDescending(z => z.Columns))
                {
                    number++;
                    zone.Name = zone.Named ? zone.Setting.name
                        : (roofed ? "Below deck" : "On deck") + (number > 1 ? " " + number : "");
                }
            }
        }
    }
}
