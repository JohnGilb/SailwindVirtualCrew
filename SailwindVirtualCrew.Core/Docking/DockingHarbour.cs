using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>Another vessel lying in the harbour: its middle (island-relative), its heading and half its length and width.</summary>
    public struct MooredVessel
    {
        public float X, Z, Heading, HalfLength, HalfWidth;
    }

    /// <summary>What a harbour is made of, gathered by the caller. Positions are metres from the island's own, x east and z north.</summary>
    public sealed class HarbourInput
    {
        public IslandSurvey Survey;
        /// <summary>The sea level to plan for, above the default sea level the survey's heights are measured from.</summary>
        public float SeaLevel;
        /// <summary>The sea level at high water, the same way; not a number where there is no tide. Only to tell why there is no way in.</summary>
        public float HighWater = float.NaN;
        /// <summary>How far the ground lies below where it was surveyed (Simple Tides' island offsets).</summary>
        public float GroundLowered;
        /// <summary>How far a wave trough drops her below the tide.</summary>
        public float Trough = 0.7f;
        /// <summary>The same in the shelter of the docks, this near a bollard; there she creeps in, and a touch does no harm.</summary>
        public float TroughAtDocks = 0.7f, DocksReach = 120f;
        /// <summary>How high her masthead stands over the water: the caverns she passes under are open water (<see cref="CoveredWater"/>).</summary>
        public float MastHeight;
        /// <summary>The bollards: x, z.</summary>
        /// <summary>
        /// The ground of neighbouring landmasses, in the survey's frame and to its datum; null when there is none. A survey holds
        /// its own island only: in Fire Fish Lagoon the shoals between the islands belong to none of them.
        /// </summary>
        public IslandSurvey Around;
        public List<float[]> Bollards = new List<float[]>();
        public List<MooredVessel> Vessels = new List<MooredVessel>();

        /// <summary>The same harbour at another sea level.</summary>
        public HarbourInput At(float sea)
        {
            var other = (HarbourInput)MemberwiseClone();
            other.SeaLevel = sea;
            return other;
        }
    }

    /// <summary>
    /// The water round an island for one ship: how far every spot lies from the nearest thing she could hit (water too shallow
    /// for her, the town, another vessel), on a 1 m grid.
    /// </summary>
    public sealed class DockingHarbour
    {
        /// <summary>Open water kept round the survey, metres.</summary>
        private const float Pad = 100f;
        private const float Diagonal = 1.414f;

        public readonly IslandSurvey Survey;
        public readonly IReadOnlyList<float[]> Bollards;
        public readonly IReadOnlyList<MooredVessel> Vessels;
        private readonly DockingShip _ship;
        private readonly IslandSurvey _around;
        private readonly float _shore, _trough, _troughAtDocks, _docksReach;
        /// <summary>The sea level it was drawn for, and the one at high water (<see cref="HarbourInput"/>).</summary>
        public readonly float SeaLevel, HighWater;
        private readonly float _x0, _z0;
        private readonly int _w, _h;
        private readonly float[] _clear;

        public DockingHarbour(HarbourInput input, DockingShip ship)
        {
            // In a harbour under rock (Firefly Grotto) the survey's heights are the hill over it: she sees its floor.
            // Bridges she passes under are no hindrance; the tide may rise while she is on her way, and a swell lifts her.
            float high = float.IsNaN(input.HighWater) ? input.SeaLevel : Math.Max(input.SeaLevel, input.HighWater);
            Survey = CoveredWater.Opened(input.Survey, input.SeaLevel + input.GroundLowered, input.MastHeight, high + input.GroundLowered + input.Trough);
            Bollards = input.Bollards;
            Vessels = input.Vessels;
            _ship = ship;
            var around = _around = input.Around;
            _shore = input.SeaLevel + input.GroundLowered;
            SeaLevel = input.SeaLevel;
            HighWater = input.HighWater;
            _trough = input.Trough;
            _troughAtDocks = input.TroughAtDocks;
            _docksReach = input.DocksReach;
            float x1 = Survey.X0 + (Survey.Nx - 1) * Survey.Cell + Pad, z1 = Survey.Z0 + (Survey.Nz - 1) * Survey.Cell + Pad;
            _x0 = Survey.X0 - Pad;
            _z0 = Survey.Z0 - Pad;
            if (around != null)
            {
                _x0 = Math.Min(_x0, around.X0);
                _z0 = Math.Min(_z0, around.Z0);
                x1 = Math.Max(x1, around.X0 + (around.Nx - 1) * around.Cell);
                z1 = Math.Max(z1, around.Z0 + (around.Nz - 1) * around.Cell);
            }
            _w = (int)(x1 - _x0);
            _h = (int)(z1 - _z0);
            _clear = new float[_w * _h];

            float afloat = input.SeaLevel + input.GroundLowered - ship.Draft, reach = input.DocksReach * input.DocksReach;
            bool sheltered = input.TroughAtDocks < input.Trough;
            for (int j = 0, k = 0; j < _h; j++)
                for (int i = 0; i < _w; i++, k++)
                {
                    float x = _x0 + i, z = _z0 + j;
                    bool docks = sheltered && input.Bollards.Exists(b => (b[0] - x) * (b[0] - x) + (b[1] - z) * (b[1] - z) < reach);
                    float highestGround = afloat - (docks ? input.TroughAtDocks : input.Trough);
                    _clear[k] = Survey.Sample(x, z) > highestGround || Survey.TownAt(x, z) != 0
                        || around != null && around.Sample(x, z) > highestGround ? 0f : 9999f;
                }
            foreach (var v in Vessels)
                Block(v);
            Spread();
        }

        private void Block(MooredVessel v)
        {
            float sin = (float)Math.Sin(v.Heading * Math.PI / 180), cos = (float)Math.Cos(v.Heading * Math.PI / 180);
            float reach = v.HalfLength + v.HalfWidth;
            int i0 = Math.Max(0, (int)(v.X - reach - _x0)), i1 = Math.Min(_w - 1, (int)(v.X + reach - _x0) + 1);
            int j0 = Math.Max(0, (int)(v.Z - reach - _z0)), j1 = Math.Min(_h - 1, (int)(v.Z + reach - _z0) + 1);
            for (int j = j0; j <= j1; j++)
                for (int i = i0; i <= i1; i++)
                {
                    if (Covers(v, sin, cos, _x0 + i, _z0 + j))
                        _clear[j * _w + i] = 0f;
                }
        }

        private static bool Covers(MooredVessel v, float sin, float cos, float x, float z)
        {
            float dx = x - v.X, dz = z - v.Z;
            return Math.Abs(dx * sin + dz * cos) <= v.HalfLength && Math.Abs(dx * cos - dz * sin) <= v.HalfWidth;
        }

        // Two sweeps give each cell its distance to the nearest blocked one, within a few per cent.
        private void Spread()
        {
            var c = _clear;
            for (int j = 0; j < _h; j++)
                for (int i = 0; i < _w; i++)
                {
                    int k = j * _w + i;
                    float v = c[k];
                    if (i > 0) v = Math.Min(v, c[k - 1] + 1f);
                    if (j > 0)
                    {
                        v = Math.Min(v, c[k - _w] + 1f);
                        if (i > 0) v = Math.Min(v, c[k - _w - 1] + Diagonal);
                        if (i < _w - 1) v = Math.Min(v, c[k - _w + 1] + Diagonal);
                    }
                    c[k] = v;
                }
            for (int j = _h - 1; j >= 0; j--)
                for (int i = _w - 1; i >= 0; i--)
                {
                    int k = j * _w + i;
                    float v = c[k];
                    if (i < _w - 1) v = Math.Min(v, c[k + 1] + 1f);
                    if (j < _h - 1)
                    {
                        v = Math.Min(v, c[k + _w] + 1f);
                        if (i > 0) v = Math.Min(v, c[k + _w - 1] + Diagonal);
                        if (i < _w - 1) v = Math.Min(v, c[k + _w + 1] + Diagonal);
                    }
                    c[k] = v;
                }
        }

        /// <summary>
        /// The harbour as a picture at most this many cells wide and high. A cell shows the worst of what it covers, so that a
        /// narrow pier isn't lost.
        /// </summary>
        public HarbourPicture Picture(int most = 1024)
        {
            int cell = Math.Max(2, (Math.Max(_w, _h) + most - 1) / most);
            // A spot of the grid stands for the metre round it.
            var picture = new HarbourPicture(_x0 - 0.5f, _z0 - 0.5f, cell, (_w + cell - 1) / cell, (_h + cell - 1) / cell);
            for (int j = 0, k = 0; j < _h; j++)
                for (int i = 0; i < _w; i++, k++)
                {
                    if (_clear[k] > 0f) continue;
                    int at = j / cell * picture.Width + i / cell;
                    if (picture.Cells[at] == HarbourGround.Land) continue;
                    var ground = GroundAt(_x0 + i, _z0 + j);
                    if (ground > picture.Cells[at]) picture.Cells[at] = ground;
                }
            return picture;
        }

        // Of a blocked spot.
        private HarbourGround GroundAt(float x, float z)
        {
            float height = Survey.Sample(x, z);
            if (_around != null) height = Math.Max(height, _around.Sample(x, z));
            if (height > _shore || Survey.TownAt(x, z) != 0) return HarbourGround.Land;
            foreach (var v in Vessels)
                if (Covers(v, (float)Math.Sin(v.Heading * Math.PI / 180), (float)Math.Cos(v.Heading * Math.PI / 180), x, z)) return HarbourGround.Vessel;
            return HarbourGround.Shallow;
        }

        /// <summary>Metres from a spot to the nearest hazard. Off the grid, the sea is taken as open.</summary>
        public float Clearance(float x, float z)
        {
            int i = (int)Math.Round(x - _x0), j = (int)Math.Round(z - _z0);
            if (i >= 0 && j >= 0 && i < _w && j < _h)
                return _clear[j * _w + i];
            int ci = Math.Max(0, Math.Min(_w - 1, i)), cj = Math.Max(0, Math.Min(_h - 1, j));
            float off = (float)Math.Sqrt((double)(i - ci) * (i - ci) + (double)(j - cj) * (j - cj)) + 60f;
            return Math.Max(off, _clear[cj * _w + ci]);
        }

        /// <summary>
        /// Is there water from x, z to any of these places, with this much clearance all the way? Where a ship that wide can't
        /// pass, none can be sailed; where she can, she may still not have room to turn. <paramref name="throughVessels"/>: as if
        /// the other vessels weren't there.
        /// </summary>
        public bool Joins(float x, float z, IEnumerable<float[]> places, float room, bool throughVessels = false)
        {
            // The sea off the grid is all one, and touches every cell of its edge.
            bool Off(int i, int j) => i < 0 || j < 0 || i >= _w || j >= _h;
            var seen = new bool[_clear.Length];
            var queue = new Queue<int>();
            bool sea = false;
            void Visit(int i, int j)
            {
                if (Off(i, j)) { sea = true; return; }
                int k = j * _w + i;
                if (seen[k] || _clear[k] < room && !(throughVessels && OnlyVesselsNear(_x0 + i, _z0 + j, room))) return;
                seen[k] = true;
                queue.Enqueue(k);
            }
            void Flood()
            {
                while (queue.Count > 0)
                {
                    int k = queue.Dequeue(), i = k % _w, j = k / _w;
                    Visit(i - 1, j);
                    Visit(i + 1, j);
                    Visit(i, j - 1);
                    Visit(i, j + 1);
                }
            }

            // She may lie a little nearer to something than that just now.
            const int about = 25;
            int ci = (int)Math.Round(x - _x0), cj = (int)Math.Round(z - _z0);
            for (int dj = -about; dj <= about; dj++)
                for (int di = -about; di <= about; di++)
                    if (di * di + dj * dj <= about * about) Visit(ci + di, cj + dj);
            Flood();
            if (sea)
            {
                for (int i = 0; i < _w; i++) { Visit(i, 0); Visit(i, _h - 1); }
                for (int j = 0; j < _h; j++) { Visit(0, j); Visit(_w - 1, j); }
                Flood();
            }
            foreach (var p in places)
            {
                int i = (int)Math.Round(p[0] - _x0), j = (int)Math.Round(p[1] - _z0);
                if (Off(i, j) ? sea : seen[j * _w + i]) return true;
            }
            return false;
        }

        private bool OnlyVesselsNear(float x, float z, float room)
        {
            bool vessel = false;
            foreach (var v in Vessels)
            {
                var wide = v;
                wide.HalfLength += room;
                wide.HalfWidth += room;
                vessel |= Covers(wide, (float)Math.Sin(v.Heading * Math.PI / 180), (float)Math.Cos(v.Heading * Math.PI / 180), x, z);
            }
            if (!vessel) return false;
            int r = (int)Math.Ceiling(room);
            for (int dj = -r; dj <= r; dj++)
                for (int di = -r; di <= r; di++)
                    if (Apart(di, dj) < room && (Survey.TownAt(x + di, z + dj) != 0 || Ground(x + di, z + dj) > HighestGround(x + di, z + dj))) return false;
            return true;
        }

        /// <summary>
        /// The sea level she needs to float at x, z on this heading (radians), with the usual to spare; infinite where the town is
        /// in the way, unless <paramref name="bottomOnly"/>. Counts the same ground as <see cref="HullClearance"/> does for a hull this much clear of everything.
        /// </summary>
        public float SeaNeeded(float x, float z, float heading, float clear, out bool vessel, bool bottomOnly = false)
        {
            vessel = false;
            float sin = (float)Math.Sin(heading), cos = (float)Math.Cos(heading), reach = _ship.HalfBeam + clear, most = float.NegativeInfinity;
            int r = (int)Math.Ceiling(reach);
            for (float o = -_ship.Stern + 2.6f; o <= _ship.Bow - 2.5f + 3f; o += 3.1f)
            {
                float at = Math.Min(o, _ship.Bow - 2.5f);
                // On the grid's own spots.
                float cx = _x0 + (float)Math.Round(x + sin * at - _x0), cz = _z0 + (float)Math.Round(z + cos * at - _z0);
                for (int dj = -r; dj <= r; dj++)
                    for (int di = -r; di <= r; di++)
                    {
                        if (Apart(di, dj) >= reach) continue;
                        float px = cx + di, pz = cz + dj;
                        if (!bottomOnly && Survey.TownAt(px, pz) != 0) return float.PositiveInfinity;
                        most = Math.Max(most, SeaLevel + Ground(px, pz) - HighestGround(px, pz));
                        foreach (var v in Vessels)
                            vessel |= Covers(v, (float)Math.Sin(v.Heading * Math.PI / 180), (float)Math.Cos(v.Heading * Math.PI / 180), px, pz);
                    }
            }
            return most;
        }

        // As the sweeps measure it.
        private static float Apart(int di, int dj)
        {
            int a = Math.Abs(di), b = Math.Abs(dj);
            return Math.Max(a, b) + (Diagonal - 1f) * Math.Min(a, b);
        }

        /// <summary>Land, or the town, at the sea level it was drawn for.</summary>
        public bool Dry(float x, float z) => Survey.TownAt(x, z) != 0 || Ground(x, z) > _shore;

        /// <summary>Metres of water at the sea level it was drawn for; 0 or less on land and in the town.</summary>
        public float Depth(float x, float z) => Survey.TownAt(x, z) != 0 ? 0f : _shore - Ground(x, z);

        private float Ground(float x, float z)
        {
            float height = Survey.Sample(x, z);
            return _around == null ? height : Math.Max(height, _around.Sample(x, z));
        }

        /// <summary>The highest the ground may reach here for her to float over it.</summary>
        private float HighestGround(float x, float z)
        {
            bool docks = _troughAtDocks < _trough && Bollards.Any(b => (b[0] - x) * (b[0] - x) + (b[1] - z) * (b[1] - z) < _docksReach * _docksReach);
            return _shore - _ship.Draft - (docks ? _troughAtDocks : _trough);
        }

        public float HalfBeam => _ship.HalfBeam;

        /// <summary>Metres between her hull and the nearest hazard, lying at x, z on this heading (radians). Below 0 she touches.</summary>
        public float HullClearance(float x, float z, float heading)
        {
            float c = Clearance(x, z);
            if (c > 60f) return c - 15f;
            float sin = (float)Math.Sin(heading), cos = (float)Math.Cos(heading), least = 1e9f;
            for (float o = -_ship.Stern + 2.6f; o <= _ship.Bow - 2.5f + 3f; o += 3.1f)
            {
                float at = Math.Min(o, _ship.Bow - 2.5f);
                least = Math.Min(least, Clearance(x + sin * at, z + cos * at));
            }
            return least - _ship.HalfBeam;
        }
    }
}
