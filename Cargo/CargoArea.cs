using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A painted cargo area on one vessel: the free space cargo may occupy, stored as a sparse grid of 10cm columns in
    /// boat-local space (the walk collider's local frame, which is also the world boat's local frame). Each column holds
    /// one or more free runs: vertical stretches between the structure the run rests on and the structure (or height
    /// cap) above it. Several runs per column cover overhangs, shelves and stacked decks; runs whose floors step up
    /// column by column follow a sloped hull.
    ///
    /// A run's top is either real structure (a deck or beam above) or just where painting stopped looking (the top of the
    /// painter's probe band, which reaches past the highest stack height); the latter is marked Capped. How high cargo
    /// may be stacked is the area's StackHeight, applied at solve time, so it can change without repainting: see
    /// EffectiveCeiling.
    /// </summary>
    internal sealed partial class CargoArea
    {
        internal const float CellSize = 0.1f;

        // Runs in neighbouring columns belong together when they overlap vertically by at least this much and their
        // floors are no further apart than the step limit.
        internal const float MinConnectOverlap = 0.2f;
        internal const float MaxFloorStep = 0.35f;

        // Tops within this of each other are the same top (saved heights are rounded to the millimetre).
        private const float SameTopTolerance = 0.002f;

        // Islands whose average floors are within this of each other are on the same level (see GetLevel).
        internal const float LevelSeparation = 0.5f;

        internal struct Run
        {
            public float FloorY;
            public float CeilingY;
            // The top is where painting stopped looking, not structure: the space may well continue above it.
            public bool Capped;
            // A capped top from an older save, when the painter only looked up to a short, user-set height: the space
            // above it was never checked, but stacking there was allowed then, so it still is (the solver's own checks
            // keep cargo off structure the painter never saw). Repainting replaces such runs.
            public bool LegacyCap;

            public float Height => CeilingY - FloorY;

            // Nothing but sky above: painting found no structure up to the end of its probe band. A legacy cap was never
            // looked above, so it counts as structure.
            public bool IsOpen => Capped && !LegacyCap;
        }

        internal struct PaintedRun
        {
            public int Ix;
            public int Iz;
            public Run Run;
        }

        internal struct Island
        {
            public int ColumnCount;
            public float Volume;
            public Vector3 Min;
            public Vector3 Max;
            public float MinHeight;
            public float MaxHeight;
            public int Level;
        }

        private readonly Dictionary<long, List<Run>> columns = new Dictionary<long, List<Run>>();
        private readonly Dictionary<RunId, int> levelByRun = new Dictionary<RunId, int>();
        private readonly List<float> levelFloors = new List<float>();
        private int levelsVersion = -1;

        internal int RunCount { get; private set; }
        internal int ColumnCount => columns.Count;

        /// <summary>Bumped on every change, so the overlay and statistics know when to rebuild.</summary>
        internal int Version { get; private set; }

        internal float FloorAreaSquareMeters => ColumnCount * CellSize * CellSize;

        internal const float DefaultStackHeight = 2.5f;
        internal const float MinStackHeight = 0.5f;
        internal const float MaxStackHeight = 5f;
        private float stackHeight = DefaultStackHeight;

        /// <summary>How high above its floor cargo may be stacked in this area.</summary>
        internal float StackHeight
        {
            get => stackHeight;
            set
            {
                float clamped = Mathf.Clamp(value, MinStackHeight, MaxStackHeight);
                if (Mathf.Approximately(clamped, stackHeight))
                    return;
                stackHeight = clamped;
                Version++;
            }
        }

        /// <summary>
        /// The highest cargo may reach in a run: the stack height above its floor, and no higher than its top. That holds
        /// for a capped top too: the painter probes past the highest stack height, so a capped top below the stack
        /// height marks the end of the space that was checked, and nothing above it is offered. Only legacy caps (see
        /// <see cref="Run.LegacyCap"/>) are ignored, as they were when painted.
        /// </summary>
        internal float EffectiveCeiling(Run run)
        {
            float stackTop = run.FloorY + stackHeight;
            return run.LegacyCap ? stackTop : Mathf.Min(run.CeilingY, stackTop);
        }

        /// <summary>The height cargo may fill in a run: from its floor to its effective ceiling.</summary>
        internal float UsableHeight(Run run)
        {
            return Mathf.Max(0f, EffectiveCeiling(run) - run.FloorY);
        }

        /// <summary>The space cargo may fill: each run up to its effective ceiling.</summary>
        internal float VolumeCubicMeters
        {
            get
            {
                float volume = 0f;
                foreach (var column in columns.Values)
                    foreach (var run in column)
                        volume += UsableHeight(run);
                return volume * CellSize * CellSize;
            }
        }

        // Save format: base64 of a version byte, the stack height (int16 millimetres), a run count, then per run the
        // column (two int16 cell indices), the floor and ceiling heights (two int16 millimetres) and a flags byte (bit 0:
        // capped, bit 1: legacy cap). 9 bytes a run keeps a large hold to tens of KB. Version 1 had no stack height and
        // no flags byte. Version 2 capped tops were painted with a short probe band: they load as legacy caps.
        private const byte SaveFormatVersion = 3;
        private const int RunCountOffset = 3;

        internal string ToSaveString()
        {
            if (RunCount == 0)
                return null;

            using (var stream = new System.IO.MemoryStream(RunCountOffset + 4 + RunCount * 9))
            using (var writer = new System.IO.BinaryWriter(stream))
            {
                writer.Write(SaveFormatVersion);
                writer.Write((short)ToMillimetres(stackHeight));
                writer.Write(0);
                int written = 0;
                foreach (var painted in EnumerateRuns())
                {
                    if (!FitsInt16(painted.Ix) || !FitsInt16(painted.Iz)
                        || !FitsInt16(ToMillimetres(painted.Run.FloorY)) || !FitsInt16(ToMillimetres(painted.Run.CeilingY)))
                        continue;

                    writer.Write((short)painted.Ix);
                    writer.Write((short)painted.Iz);
                    writer.Write((short)ToMillimetres(painted.Run.FloorY));
                    writer.Write((short)ToMillimetres(painted.Run.CeilingY));
                    writer.Write((byte)((painted.Run.Capped ? 1 : 0) | (painted.Run.LegacyCap ? 2 : 0)));
                    written++;
                }

                writer.Flush();
                stream.Position = RunCountOffset;
                writer.Write(written);
                return System.Convert.ToBase64String(stream.ToArray());
            }
        }

        /// <summary>
        /// Reads an area written by <see cref="ToSaveString"/>; returns an empty area for missing or unreadable data. Areas
        /// from version 1 have every top treated as real structure; repainting over them records which tops are capped.
        /// Capped tops from version 2 become legacy caps.
        /// </summary>
        internal static CargoArea FromSaveString(string data)
        {
            var area = new CargoArea();
            if (string.IsNullOrEmpty(data))
                return area;

            try
            {
                using (var reader = new System.IO.BinaryReader(new System.IO.MemoryStream(System.Convert.FromBase64String(data))))
                {
                    byte version = reader.ReadByte();
                    if (version < 1 || version > SaveFormatVersion)
                        return area;

                    if (version >= 2)
                        area.stackHeight = Mathf.Clamp(reader.ReadInt16() / 1000f, MinStackHeight, MaxStackHeight);

                    int count = reader.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        int ix = reader.ReadInt16();
                        int iz = reader.ReadInt16();
                        float floorY = reader.ReadInt16() / 1000f;
                        float ceilingY = reader.ReadInt16() / 1000f;
                        int flags = version >= 2 ? reader.ReadByte() : 0;
                        bool capped = (flags & 1) != 0;
                        bool legacyCap = capped && (version == 2 || (flags & 2) != 0);
                        area.AddRun(ix, iz, new Run { FloorY = floorY, CeilingY = ceilingY, Capped = capped, LegacyCap = legacyCap });
                    }
                }
            }
            catch (System.Exception ex)
            {
                CrewDebugLog.Warn("CargoPaint", "Could not read saved cargo area: " + ex.GetType().Name + ": " + ex.Message);
                area.Clear();
            }

            return area;
        }

        private static int ToMillimetres(float metres)
        {
            return Mathf.RoundToInt(metres * 1000f);
        }

        private static bool FitsInt16(int value)
        {
            return value >= short.MinValue && value <= short.MaxValue;
        }

        internal static int ToIndex(float coordinate)
        {
            return Mathf.FloorToInt(coordinate / CellSize);
        }

        internal static float CellCenter(int index)
        {
            return (index + 0.5f) * CellSize;
        }

        internal static bool AreConnected(Run a, Run b)
        {
            float overlap = Mathf.Min(a.CeilingY, b.CeilingY) - Mathf.Max(a.FloorY, b.FloorY);
            return overlap >= MinConnectOverlap && Mathf.Abs(a.FloorY - b.FloorY) <= MaxFloorStep;
        }

        /// <summary>The runs painted in one column (read-only; do not modify the list).</summary>
        internal bool TryGetColumn(int ix, int iz, out List<Run> runs)
        {
            return columns.TryGetValue(Key(ix, iz), out runs);
        }

        internal bool HasRunOverlapping(int ix, int iz, float minY, float maxY)
        {
            if (!columns.TryGetValue(Key(ix, iz), out var column))
                return false;

            foreach (var run in column)
                if (run.FloorY < maxY && run.CeilingY > minY)
                    return true;
            return false;
        }

        /// <summary>
        /// Adds a freshly probed run, replacing what is stored where they overlap. The new run's floor is structure (the
        /// painter only accepts supported runs), and so is its top unless it is capped, so the stored run cannot be
        /// right below that floor or above that top: it is trimmed to the new run. The one thing a stored run may add
        /// is height above a capped top, painted earlier with a higher height limit. A stored run that only touches the
        /// new one, across a single-sided deck or floor, is a separate run and stays as it is.
        ///
        /// Trimming matters because stored runs can be wrong: a run painted before a probing fix, say, whose floor was
        /// taken from the hull skin below the floor planks. Merging would keep its lower floor however often the
        /// space was repainted.
        /// </summary>
        internal void AddRun(int ix, int iz, Run run)
        {
            long key = Key(ix, iz);
            if (!columns.TryGetValue(key, out var column))
            {
                column = new List<Run>(1);
                columns[key] = column;
            }

            // Painting re-adds the same runs several times a second; leave the column (and Version) alone when the
            // result would be what is already stored.
            var merged = run;
            int absorbed = 0;
            int match = -1;
            for (int i = 0; i < column.Count; i++)
            {
                var existing = column[i];
                if (!Absorbs(run, existing))
                    continue;

                absorbed++;
                match = i;
                if (run.Capped && existing.CeilingY > merged.CeilingY + SameTopTolerance)
                {
                    merged.CeilingY = existing.CeilingY;
                    merged.Capped = existing.Capped;
                    merged.LegacyCap = existing.LegacyCap;
                }
            }

            if (absorbed == 1 && SameRun(column[match], merged))
                return;

            int before = column.Count;
            for (int i = column.Count - 1; i >= 0; i--)
                if (Absorbs(run, column[i]))
                    column.RemoveAt(i);

            column.Add(merged);
            RunCount += column.Count - before;
            Version++;
        }

        // Whether a stored run is replaced by (or extends) a freshly probed one: they share space, or the fresh run's
        // capped top runs on into it.
        private static bool Absorbs(Run fresh, Run stored)
        {
            const float touch = 0.001f;
            bool overlaps = stored.FloorY < fresh.CeilingY - touch && stored.CeilingY > fresh.FloorY + touch;
            bool continuesAbove = fresh.Capped && stored.FloorY <= fresh.CeilingY + touch && stored.CeilingY > fresh.CeilingY;
            return overlaps || continuesAbove;
        }

        private static bool SameRun(Run a, Run b)
        {
            return Mathf.Abs(a.FloorY - b.FloorY) < SameTopTolerance
                && Mathf.Abs(a.CeilingY - b.CeilingY) < SameTopTolerance
                && a.Capped == b.Capped
                && a.LegacyCap == b.LegacyCap;
        }

        /// <summary>Removes the runs in a column that overlap a height band.</summary>
        internal int EraseRuns(int ix, int iz, float minY, float maxY)
        {
            long key = Key(ix, iz);
            if (!columns.TryGetValue(key, out var column))
                return 0;

            int removed = column.RemoveAll(r => r.FloorY < maxY && r.CeilingY > minY);
            if (column.Count == 0)
                columns.Remove(key);

            if (removed > 0)
            {
                RunCount -= removed;
                Version++;
            }

            return removed;
        }

        internal void Clear()
        {
            if (columns.Count == 0 && zoneSettings.Count == 0)
                return;

            columns.Clear();
            ForgetZones();
            RunCount = 0;
            Version++;
        }

        internal IEnumerable<PaintedRun> EnumerateRuns()
        {
            foreach (var pair in columns)
            {
                Unkey(pair.Key, out int ix, out int iz);
                foreach (var run in pair.Value)
                    yield return new PaintedRun { Ix = ix, Iz = iz, Run = run };
            }
        }

        /// <summary>Splits the painted runs into islands of runs connected across neighbouring columns.</summary>
        internal List<Island> FindIslands()
        {
            var islands = new List<Island>();
            var islandColumns = new HashSet<long>();
            foreach (var members in CollectIslands())
            {
                var island = new Island
                {
                    Min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue),
                    Max = new Vector3(float.MinValue, float.MinValue, float.MinValue),
                    MinHeight = float.MaxValue,
                    MaxHeight = float.MinValue
                };
                islandColumns.Clear();
                foreach (var painted in members)
                {
                    islandColumns.Add(Key(painted.Ix, painted.Iz));
                    Accumulate(ref island, painted);
                }

                island.ColumnCount = islandColumns.Count;
                island.Level = GetLevel(members[0].Ix, members[0].Iz, members[0].Run.FloorY);
                islands.Add(island);
            }

            islands.Sort((a, b) => b.Volume.CompareTo(a.Volume));
            return islands;
        }

        /// <summary>
        /// Which level a painted run belongs to: its island's rank from the bottom, counting islands whose average
        /// floors are within <see cref="LevelSeparation"/> of each other as one level (a hold split by a bulkhead). The
        /// solver fills level 0 (the lowest, usually the hold) before putting anything on level 1, and so on. Islands
        /// don't cross from space under structure to space open to the sky (see CollectIslands), so a hold painted up
        /// its companionway onto the open deck is still a level below that deck. Once the player has put the parts of
        /// the area in an order of their own, the level is the part's place in it (CargoZones).
        /// </summary>
        internal int GetLevel(int ix, int iz, float floorY)
        {
            if (levelsVersion != Version)
                ComputeLevels();
            return levelByRun.TryGetValue(new RunId(ix, iz, floorY), out int level) ? level : 0;
        }

        /// <summary>
        /// The lowest painted floor in a level: what layered stowing counts its layers up from (CargoStowLayers), so a
        /// raised deck reached by stairs fills after the space below it, and a curved hold from the keel out.
        /// </summary>
        internal float GetLevelFloor(int level)
        {
            if (levelsVersion != Version)
                ComputeLevels();
            return level >= 0 && level < levelFloors.Count ? levelFloors[level] : 0f;
        }

        /// <summary>
        /// The level cargo stands on: that of the painted space it is in or, outside the painted area, the highest level
        /// whose floor isn't above its underside.
        /// </summary>
        internal int LevelOfCargo(Vector3 center, float underside)
        {
            int ix = ToIndex(center.x), iz = ToIndex(center.z);
            if (TryGetColumn(ix, iz, out var column))
                foreach (var run in column)
                    if (run.FloorY <= center.y && run.CeilingY > center.y)
                        return GetLevel(ix, iz, run.FloorY);

            if (levelsVersion != Version)
                ComputeLevels();
            // By height, not by number: in the player's order a higher level may lie lower.
            int found = 0;
            float highest = float.MinValue;
            for (int level = levelFloors.Count - 1; level >= 0; level--)
                if (levelFloors[level] <= underside + MaxFloorStep && levelFloors[level] > highest)
                {
                    highest = levelFloors[level];
                    found = level;
                }
            return found;
        }

        private void ComputeLevels()
        {
            levelByRun.Clear();
            levelFloors.Clear();
            levelsVersion = Version;

            var islands = CollectIslands();
            var meanFloors = new float[islands.Count];
            var order = new int[islands.Count];
            for (int i = 0; i < islands.Count; i++)
            {
                float sum = 0f;
                foreach (var painted in islands[i])
                    sum += painted.Run.FloorY;
                meanFloors[i] = sum / islands[i].Count;
                order[i] = i;
            }

            ComputeZones(islands, meanFloors);
            System.Array.Sort(order, (a, b) => meanFloors[a].CompareTo(meanFloors[b]));
            if (zonesOrdered)
            {
                // The player's order, one level each; then what they haven't placed, from the lowest up.
                int rank = 0;
                foreach (var setting in zoneSettings)
                    foreach (var zone in zones)
                        if (zone.Setting == setting)
                            FillLevel(zone, rank++, islands);
                foreach (int index in order)
                {
                    var zone = zoneByRun[new RunId(islands[index][0])];
                    if (zone.Setting == null && zone.Islands[0] == index)
                        FillLevel(zone, rank++, islands);
                }
                FinishZones();
                return;
            }

            int level = 0;
            float levelFloor = islands.Count > 0 ? meanFloors[order[0]] : 0f;
            foreach (int index in order)
            {
                if (meanFloors[index] > levelFloor + LevelSeparation)
                {
                    level++;
                    levelFloor = meanFloors[index];
                }

                if (levelFloors.Count <= level)
                    levelFloors.Add(float.MaxValue);
                foreach (var painted in islands[index])
                {
                    levelByRun[new RunId(painted)] = level;
                    levelFloors[level] = Mathf.Min(levelFloors[level], painted.Run.FloorY);
                }
                var zoneOfIsland = zoneByRun[new RunId(islands[index][0])];
                if (islands[index].Count >= zoneOfIsland.Islands.Max(i => islands[i].Count))
                    zoneOfIsland.Level = level;
            }
            FinishZones();
        }

        private void FillLevel(Zone zone, int level, List<List<PaintedRun>> islands)
        {
            zone.Level = level;
            levelFloors.Add(float.MaxValue);
            foreach (int island in zone.Islands)
                foreach (var painted in islands[island])
                {
                    levelByRun[new RunId(painted)] = level;
                    levelFloors[level] = Mathf.Min(levelFloors[level], painted.Run.FloorY);
                }
        }

        // The runs of each island: runs connected across neighbouring columns (see AreConnected), both under structure or
        // both open to the sky. Open space is stowed in layers and roofed space may not be (CargoStowLayers), so the two
        // are kept apart: otherwise the open deck, reached up the companionway, would share the hold's level and be
        // layered before the hold was packed. Pieces of one kind at the same height (a hatch's foot in the hold) still
        // share a level through GetLevel's height grouping.
        private List<List<PaintedRun>> CollectIslands()
        {
            var islands = new List<List<PaintedRun>>();
            var visited = new HashSet<RunId>();
            var queue = new Queue<PaintedRun>();

            foreach (var start in EnumerateRuns())
            {
                if (!visited.Add(new RunId(start)))
                    continue;

                var members = new List<PaintedRun>();
                queue.Enqueue(start);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    members.Add(current);

                    for (int n = 0; n < 4; n++)
                    {
                        int nx = current.Ix + (n == 0 ? 1 : n == 1 ? -1 : 0);
                        int nz = current.Iz + (n == 2 ? 1 : n == 3 ? -1 : 0);
                        if (!columns.TryGetValue(Key(nx, nz), out var column))
                            continue;

                        foreach (var run in column)
                        {
                            if (!AreConnected(current.Run, run) || current.Run.IsOpen != run.IsOpen)
                                continue;

                            var neighbour = new PaintedRun { Ix = nx, Iz = nz, Run = run };
                            if (visited.Add(new RunId(neighbour)))
                                queue.Enqueue(neighbour);
                        }
                    }
                }

                islands.Add(members);
            }

            return islands;
        }

        // Island statistics count the space cargo may fill (up to each run's effective ceiling), not the probed run,
        // whose capped top is just the end of the painter's band.
        private void Accumulate(ref Island island, PaintedRun painted)
        {
            float x0 = painted.Ix * CellSize;
            float z0 = painted.Iz * CellSize;
            float usable = UsableHeight(painted.Run);
            island.Volume += usable * CellSize * CellSize;
            island.Min = Vector3.Min(island.Min, new Vector3(x0, painted.Run.FloorY, z0));
            island.Max = Vector3.Max(island.Max, new Vector3(x0 + CellSize, painted.Run.FloorY + usable, z0 + CellSize));
            island.MinHeight = Mathf.Min(island.MinHeight, usable);
            island.MaxHeight = Mathf.Max(island.MaxHeight, usable);
        }

        internal static long Key(int ix, int iz)
        {
            return ((long)ix << 32) | (uint)iz;
        }

        internal static void Unkey(long key, out int ix, out int iz)
        {
            ix = (int)(key >> 32);
            iz = (int)(key & 0xFFFFFFFFL);
        }

        // Identifies one stored run: its column plus its exact stored floor height.
        private struct RunId : System.IEquatable<RunId>
        {
            private readonly int ix;
            private readonly int iz;
            private readonly float floorY;

            internal RunId(PaintedRun painted)
                : this(painted.Ix, painted.Iz, painted.Run.FloorY)
            {
            }

            internal RunId(int ix, int iz, float floorY)
            {
                this.ix = ix;
                this.iz = iz;
                this.floorY = floorY;
            }

            public bool Equals(RunId other)
            {
                return ix == other.ix && iz == other.iz && floorY == other.floorY;
            }

            public override bool Equals(object obj)
            {
                return obj is RunId other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    return (ix * 73856093) ^ (iz * 19349663) ^ floorY.GetHashCode();
                }
            }
        }
    }
}
