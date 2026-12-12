namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// FNV-1a over a string's UTF-16 code units. string.GetHashCode is not stable between runtimes, and anything
    /// seeded from a crewman's id (their pitch, their voice, how they say a line) must come out the same every run.
    /// </summary>
    public static class StableHash
    {
        public static uint Fnv1a(string s)
        {
            uint h = 2166136261;
            if (s != null)
                foreach (char c in s)
                {
                    h ^= c;
                    h *= 16777619;
                }
            return h;
        }
    }

    /// <summary>
    /// A tiny seeded generator (xorshift32), the same one the chatter mockup uses, so a seed gives the same
    /// sequence here as there. Not for anything that needs good statistics; for picking notes it is plenty.
    /// </summary>
    public sealed class XorShift32 : IRandom
    {
        private uint _s;

        public XorShift32(uint seed) { _s = seed == 0 ? 1u : seed; }

        public uint NextUInt()
        {
            _s ^= _s << 13;
            _s ^= _s >> 17;
            _s ^= _s << 5;
            return _s;
        }

        /// <summary>Uniform in [0, 1).</summary>
        public double NextDouble() => NextUInt() / 4294967296.0;

        public int Next(int minInclusive, int maxExclusive) =>
            maxExclusive <= minInclusive ? minInclusive : minInclusive + (int)(NextDouble() * (maxExclusive - minInclusive));
    }
}
