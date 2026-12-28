using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// An island survey (docs/NavigatorMaps.md 12.3): everything a Single Island Depth Chart needs, so the chart can be
    /// drawn (any tide, wind or vessel) far from the island. Taken once, moored there, and kept in the save.
    ///
    /// Heights are metres above the default sea level (Simple Tides' <c>defaultSeaLevel</c>, else 0), on a grid of
    /// <see cref="Cell"/> metres whose origin (<see cref="X0"/>, <see cref="Z0"/>) is in metres from the island's own
    /// position, x east and z north. NaN is beyond the seabed model (open water at least as deep as the floor).
    /// The town is a class raster at <see cref="TownRes"/> px/m: 0 open, 1 quay or low building, 2 building over
    /// 2.5 m above the ground; row 0 is its north edge (<see cref="TownZ1"/>), column 0 its west (<see cref="TownX0"/>).
    /// </summary>
    public sealed class IslandSurvey
    {
        public IslandSurveyMeta Meta = new IslandSurveyMeta();
        public float X0, Z0;
        public int Nx, Nz;
        /// <summary>Row-major: <c>Heights[iz * Nx + ix]</c>, iz from the south.</summary>
        public float[] Heights = new float[0];
        public float Cell => Meta.cell;

        /// <summary>
        /// Caverns the sea runs into (<see cref="CoveredWater"/>), cell for cell with <see cref="Heights"/>, which keeps the
        /// ground over them: the roof's height (NaN: open sky), and the floor or seabed under it (NaN where
        /// <see cref="Roof"/> isn't: deeper than was sounded). Both null when the island has none.
        /// </summary>
        public float[] Under, Roof;

        public byte[] Town = new byte[0];
        public int TownW, TownH;
        public float TownX0, TownZ1, TownRes = IslandSurveyCodec.TownResolution;

        /// <summary>
        /// The lowest part of the town over each pixel of <see cref="Town"/>, metres as <see cref="Heights"/> (infinite where the
        /// town is open): what a vessel must pass under (<see cref="CoveredWater.Opened"/>). Null when not noted: it isn't kept in
        /// the save, as only docking asks for it and that always looks the island over anew.
        /// </summary>
        public float[] TownUnder;

        public float At(int ix, int iz) => Heights[iz * Nx + ix];

        /// <summary>The height with unknown cells as deep as the charted floor.</summary>
        public float Filled(int ix, int iz)
        {
            float h = Heights[iz * Nx + ix];
            return float.IsNaN(h) ? Meta.seabed_floor : h;
        }

        /// <summary>Bilinear height (unknown = floor) at island-relative metres; outside the grid, the floor.</summary>
        public float Sample(float x, float z)
        {
            if (Nx < 2 || Nz < 2) return Meta.seabed_floor;
            float fx = (x - X0) / Cell, fz = (z - Z0) / Cell;
            if (fx < 0f || fz < 0f || fx > Nx - 1 || fz > Nz - 1) return Meta.seabed_floor;
            int ix = Math.Min((int)fx, Nx - 2), iz = Math.Min((int)fz, Nz - 2);
            float tx = fx - ix, tz = fz - iz;
            float a = Filled(ix, iz), b = Filled(ix + 1, iz), c = Filled(ix, iz + 1), d = Filled(ix + 1, iz + 1);
            return (a * (1 - tx) + b * tx) * (1 - tz) + (c * (1 - tx) + d * tx) * tz;
        }

        /// <summary>Is the cell under a cavern's roof?</summary>
        public bool Covered(int ix, int iz) => Roof != null && !float.IsNaN(Roof[iz * Nx + ix]);

        /// <summary>The town class at island-relative metres (0 outside the raster).</summary>
        public byte TownAt(float x, float z)
        {
            int c = (int)Math.Floor((x - TownX0) * TownRes), r = (int)Math.Floor((TownZ1 - z) * TownRes);
            return c < 0 || r < 0 || c >= TownW || r >= TownH ? (byte)0 : Town[r * TownW + c];
        }

        public bool TryPoi(string kind, out float x, out float z)
        {
            x = z = 0f;
            if (Meta.poi == null || !Meta.poi.TryGetValue(kind, out var p) || p == null || p.Length < 2) return false;
            x = p[0];
            z = p[1];
            return true;
        }
    }

    /// <summary>The survey's header fields (named as the format's JSON header names them).</summary>
    public sealed class IslandSurveyMeta
    {
        public int island;
        public string name;
        public string region;
        public bool tides_mod;
        public float tide_magnitude;
        public float tide_offset;
        /// <summary>How far Simple Tides had set the island down when it was surveyed; null when not noted (older surveys).</summary>
        public float? island_offset;
        /// <summary>Caverns were looked for when it was surveyed (older surveys didn't).</summary>
        public bool caverns_read;
        public float seabed_floor;
        public float cell = IslandSurveyCodec.DefaultCell;
        /// <summary>x, z (island-relative) and height of the highest charted point.</summary>
        public float[] summit;
        /// <summary>Points of interest by kind (port_trader, shipyard_npc, tavern): x, z island-relative.</summary>
        public Dictionary<string, float[]> poi = new Dictionary<string, float[]>();
    }

    /// <summary>
    /// The compact survey format, version 1 (the scratch prototype's survey.py, byte for byte):
    /// <c>"SVCS"</c>, a version byte, a little-endian u32 header length, the UTF-8 JSON header (the meta fields plus
    /// version, x0, z0, nx, nz and town {tx0, tz1, res, w, h}), then one zlib stream (RFC 1950: a 2-byte header,
    /// raw deflate, a big-endian Adler-32) holding
    ///   row spans  nz pairs of u16 (first column, count); count 0 = no known cell in the row
    ///   known bits one bit per cell inside the spans, packed most significant bit first
    ///   heights    int16 residuals of a planar predictor (left + up - upleft) on the quantized heights
    ///   town       two bit planes (class 1, class 2) of the town raster, packed the same way
    ///   caverns    only when the header's caverns is 2: the floor under the roofs, then the roofs, each as the row spans,
    ///              known bits and heights above. Builds from before caverns stop reading at the town, so still open it.
    /// Heights are quantized to 0.1 m up to +5 m (water and shore, where tides and grounding are) and to 1 m above.
    /// The zlib wrapper is written by hand around .NET's DeflateStream so files from the Python prototype decode too.
    /// </summary>
    public static class IslandSurveyCodec
    {
        public const int Version = 1;
        public const float TownResolution = 2f;
        public const float DefaultCell = 5f;
        /// <summary>Metres: 0.1 m steps up to here, 1 m steps above.</summary>
        public const float QuantSplit = 5f;
        private static readonly byte[] Magic = { (byte)'S', (byte)'V', (byte)'C', (byte)'S' };

        // ------------------------------------------------------------------ quantization

        public static int Quantize(float h) =>
            h <= QuantSplit ? (int)Math.Round(h * 10.0) : (int)(QuantSplit * 10) + (int)Math.Round(h - QuantSplit);

        public static float Dequantize(int q) =>
            q <= QuantSplit * 10 ? q / 10f : QuantSplit + (q - QuantSplit * 10);

        // ------------------------------------------------------------------ header

        /// <summary>The JSON header (field names are the format's).</summary>
        public sealed class Header
        {
            public int island;
            public string name;
            public string region;
            public bool tides_mod;
            public float tide_magnitude;
            public float tide_offset;
            public float? island_offset;
            /// <summary>0 (or missing) not looked for, 1 none, 2 stored after the town.</summary>
            public int caverns;
            public float seabed_floor;
            public float cell;
            public float[] summit;
            public Dictionary<string, float[]> poi;
            public int version;
            public float x0, z0;
            public int nx, nz;
            public TownHeader town;
        }

        public sealed class TownHeader
        {
            public float tx0, tz1, res;
            public int w, h;
        }

        // ------------------------------------------------------------------ encode

        public static byte[] Encode(IslandSurvey s)
        {
            int nx = s.Nx, nz = s.Nz;
            if (s.Heights.Length != nx * nz) throw new ArgumentException("heights don't fill the grid");
            bool caverns = s.Roof != null && s.Under != null;
            if (caverns && (s.Roof.Length != nx * nz || s.Under.Length != nx * nz)) throw new ArgumentException("caverns don't fill the grid");

            var body = new MemoryStream();
            var w = new BinaryWriter(body);
            WriteGrid(w, s.Heights, nx, nz);
            int tn = s.TownW * s.TownH;
            var lo = new bool[tn];
            var hi = new bool[tn];
            for (int i = 0; i < tn; i++) { lo[i] = s.Town[i] == 1; hi[i] = s.Town[i] == 2; }
            w.Write(PackBits(lo));
            w.Write(PackBits(hi));
            if (caverns)
            {
                WriteGrid(w, s.Under, nx, nz);
                WriteGrid(w, s.Roof, nx, nz);
            }
            w.Flush();

            var m = s.Meta;
            var head = new Header
            {
                island = m.island, name = m.name, region = m.region, tides_mod = m.tides_mod,
                tide_magnitude = m.tide_magnitude, tide_offset = m.tide_offset, island_offset = m.island_offset, seabed_floor = m.seabed_floor, cell = m.cell,
                caverns = caverns ? 2 : m.caverns_read ? 1 : 0,
                summit = m.summit, poi = m.poi ?? new Dictionary<string, float[]>(),
                version = Version, x0 = s.X0, z0 = s.Z0, nx = nx, nz = nz,
                town = new TownHeader { tx0 = s.TownX0, tz1 = s.TownZ1, res = s.TownRes, w = s.TownW, h = s.TownH },
            };
            byte[] hb = Encoding.UTF8.GetBytes(JsonData.Serialize(head));
            var output = new MemoryStream();
            output.Write(Magic, 0, 4);
            output.WriteByte(Version);
            output.Write(BitConverter.GetBytes((uint)hb.Length), 0, 4); // little-endian on every platform the game runs on
            output.Write(hb, 0, hb.Length);
            byte[] z = ZlibCompress(body.ToArray());
            output.Write(z, 0, z.Length);
            return output.ToArray();
        }

        /// <summary>One grid of heights (NaN unknown): row spans, known bits, residuals.</summary>
        private static void WriteGrid(BinaryWriter w, float[] heights, int nx, int nz)
        {
            var q = new int[nx * nz];
            var known = new bool[nx * nz];
            for (int i = 0; i < q.Length; i++)
            {
                known[i] = !float.IsNaN(heights[i]);
                q[i] = known[i] ? Quantize(heights[i]) : 0;
            }
            var spans = new int[nz * 2];
            int total = 0;
            for (int iz = 0; iz < nz; iz++)
            {
                int a = -1, b = -1;
                for (int ix = 0; ix < nx; ix++)
                    if (known[iz * nx + ix]) { if (a < 0) a = ix; b = ix; }
                if (a >= 0) { spans[iz * 2] = a; spans[iz * 2 + 1] = b - a + 1; total += b - a + 1; }
                w.Write((ushort)spans[iz * 2]);
                w.Write((ushort)spans[iz * 2 + 1]);
            }
            var kbits = new bool[total];
            var res = new short[total];
            int p = 0;
            for (int iz = 0; iz < nz; iz++)
            {
                int a = spans[iz * 2], c = spans[iz * 2 + 1];
                for (int ix = a; ix < a + c; ix++, p++)
                {
                    int L = ix > 0 ? q[iz * nx + ix - 1] : 0;
                    int U = iz > 0 ? q[(iz - 1) * nx + ix] : 0;
                    int UL = ix > 0 && iz > 0 ? q[(iz - 1) * nx + ix - 1] : 0;
                    int r = q[iz * nx + ix] - (L + U - UL);
                    if (r < short.MinValue || r > short.MaxValue) throw new InvalidOperationException("height residual out of range");
                    kbits[p] = known[iz * nx + ix];
                    res[p] = (short)r;
                }
            }
            w.Write(PackBits(kbits));
            foreach (short r in res) w.Write(r);
        }

        // ------------------------------------------------------------------ decode

        public static IslandSurvey Decode(byte[] blob)
        {
            if (blob == null || blob.Length < 9 || blob[0] != Magic[0] || blob[1] != Magic[1] || blob[2] != Magic[2] || blob[3] != Magic[3])
                throw new FormatException("not an island survey");
            if (blob[4] != Version)
                throw new FormatException("survey version " + blob[4] + " (this build reads " + Version + ")");
            int n = (int)BitConverter.ToUInt32(blob, 5);
            var head = JsonData.Deserialize<Header>(Encoding.UTF8.GetString(blob, 9, n));
            byte[] body = ZlibDecompress(blob, 9 + n, blob.Length - 9 - n);

            int nx = head.nx, nz = head.nz, o = 0;
            var heights = ReadGrid(body, ref o, nx, nz);

            var t = head.town ?? new TownHeader { res = TownResolution };
            int tn = t.w * t.h;
            var lo = UnpackBits(body, o, tn); o += (tn + 7) / 8;
            var hi = UnpackBits(body, o, tn); o += (tn + 7) / 8;
            var town = new byte[tn];
            for (int i = 0; i < tn; i++) town[i] = hi[i] ? (byte)2 : lo[i] ? (byte)1 : (byte)0;

            float[] under = null, roof = null;
            if (head.caverns == 2)
            {
                under = ReadGrid(body, ref o, nx, nz);
                roof = ReadGrid(body, ref o, nx, nz);
            }

            return new IslandSurvey
            {
                Meta = new IslandSurveyMeta
                {
                    island = head.island, name = head.name, region = head.region, tides_mod = head.tides_mod,
                    tide_magnitude = head.tide_magnitude, tide_offset = head.tide_offset, island_offset = head.island_offset, seabed_floor = head.seabed_floor,
                    caverns_read = head.caverns > 0,
                    cell = head.cell > 0 ? head.cell : DefaultCell, summit = head.summit,
                    poi = head.poi ?? new Dictionary<string, float[]>(),
                },
                X0 = head.x0, Z0 = head.z0, Nx = nx, Nz = nz, Heights = heights, Under = under, Roof = roof,
                Town = town, TownW = t.w, TownH = t.h, TownX0 = t.tx0, TownZ1 = t.tz1, TownRes = t.res > 0 ? t.res : TownResolution,
            };
        }

        private static float[] ReadGrid(byte[] body, ref int o, int nx, int nz)
        {
            var spans = new int[nz * 2];
            int total = 0;
            for (int i = 0; i < nz * 2; i++) { spans[i] = BitConverter.ToUInt16(body, o); o += 2; }
            for (int i = 0; i < nz; i++) total += spans[i * 2 + 1];
            var kb = UnpackBits(body, o, total); o += (total + 7) / 8;
            var rs = new short[total];
            for (int i = 0; i < total; i++) { rs[i] = BitConverter.ToInt16(body, o); o += 2; }

            var q = new int[nx * nz];
            var heights = new float[nx * nz];
            for (int i = 0; i < heights.Length; i++) heights[i] = float.NaN;
            int p = 0;
            for (int iz = 0; iz < nz; iz++)
            {
                int a = spans[iz * 2], c = spans[iz * 2 + 1];
                for (int ix = a; ix < a + c; ix++, p++)
                {
                    int L = ix > 0 ? q[iz * nx + ix - 1] : 0;
                    int U = iz > 0 ? q[(iz - 1) * nx + ix] : 0;
                    int UL = ix > 0 && iz > 0 ? q[(iz - 1) * nx + ix - 1] : 0;
                    q[iz * nx + ix] = rs[p] + L + U - UL;
                    if (kb[p]) heights[iz * nx + ix] = Dequantize(q[iz * nx + ix]);
                }
            }
            return heights;
        }

        public static string ToBase64(IslandSurvey s) => Convert.ToBase64String(Encode(s));

        public static IslandSurvey FromBase64(string text) => Decode(Convert.FromBase64String(text));

        // ------------------------------------------------------------------ bits and zlib

        /// <summary>Most significant bit first, as numpy's packbits.</summary>
        public static byte[] PackBits(bool[] bits)
        {
            var bytes = new byte[(bits.Length + 7) / 8];
            for (int i = 0; i < bits.Length; i++)
                if (bits[i]) bytes[i >> 3] |= (byte)(0x80 >> (i & 7));
            return bytes;
        }

        public static bool[] UnpackBits(byte[] data, int offset, int count)
        {
            var bits = new bool[count];
            for (int i = 0; i < count; i++)
                bits[i] = (data[offset + (i >> 3)] & (0x80 >> (i & 7))) != 0;
            return bits;
        }

        private static byte[] ZlibCompress(byte[] data)
        {
            var output = new MemoryStream();
            output.WriteByte(0x78);
            output.WriteByte(0xDA);
            using (var deflate = new DeflateStream(output, CompressionMode.Compress, true))
                deflate.Write(data, 0, data.Length);
            uint adler = Adler32(data);
            output.WriteByte((byte)(adler >> 24));
            output.WriteByte((byte)(adler >> 16));
            output.WriteByte((byte)(adler >> 8));
            output.WriteByte((byte)adler);
            return output.ToArray();
        }

        private static byte[] ZlibDecompress(byte[] blob, int offset, int count)
        {
            if (count < 6 || (blob[offset] & 0x0F) != 8 || ((blob[offset] << 8) | blob[offset + 1]) % 31 != 0)
                throw new FormatException("survey body is not a zlib stream");
            var output = new MemoryStream();
            using (var input = new MemoryStream(blob, offset + 2, count - 6))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
                deflate.CopyTo(output);
            byte[] data = output.ToArray();
            int a = offset + count - 4;
            uint want = ((uint)blob[a] << 24) | ((uint)blob[a + 1] << 16) | ((uint)blob[a + 2] << 8) | blob[a + 3];
            if (Adler32(data) != want)
                throw new FormatException("survey body checksum mismatch");
            return data;
        }

        private static uint Adler32(byte[] data)
        {
            uint a = 1, b = 0;
            const uint Mod = 65521;
            int i = 0;
            while (i < data.Length)
            {
                int end = Math.Min(data.Length, i + 5552);
                for (; i < end; i++) { a += data[i]; b += a; }
                a %= Mod;
                b %= Mod;
            }
            return (b << 16) | a;
        }
    }
}
