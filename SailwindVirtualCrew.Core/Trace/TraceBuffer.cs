using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    public enum TraceKind : byte
    {
        Event,
        Note,
    }

    /// <summary>
    /// One trace entry. Holds a reference to the event object rather than text: nothing is formatted until a
    /// report or the harness asks for it.
    /// </summary>
    public struct TraceRecord
    {
        public long Seq;
        public double GameHours;   // the game's global time (hours), from IGameClock
        public double RealSeconds; // real time since the game started
        public long CommandId;     // the command being carried out when this was recorded, 0 if none
        public TraceKind Kind;
        public object Payload;     // an ICrewEvent, or a string for notes
    }

    /// <summary>
    /// Always-on history of what the mod did: a fixed-size ring buffer of records, cheap enough to keep running in
    /// release builds (no allocation per record beyond the event itself). The oldest records are overwritten.
    /// </summary>
    public sealed class TraceBuffer
    {
        private readonly TraceRecord[] _ring;
        private long _nextSeq = 1;

        public TraceBuffer(int capacity = 16384)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            _ring = new TraceRecord[capacity];
        }

        public int Capacity => _ring.Length;
        /// <summary>The last sequence number written (0 when empty).</summary>
        public long LastSeq => _nextSeq - 1;
        public int Count => (int)Math.Min(_nextSeq - 1, _ring.Length);
        /// <summary>Records overwritten because the buffer was full.</summary>
        public long Dropped => Math.Max(0, _nextSeq - 1 - _ring.Length);

        public long Record(TraceKind kind, object payload, double gameHours, double realSeconds, long commandId)
        {
            long seq = _nextSeq++;
            _ring[(int)((seq - 1) % _ring.Length)] = new TraceRecord
            {
                Seq = seq,
                GameHours = gameHours,
                RealSeconds = realSeconds,
                CommandId = commandId,
                Kind = kind,
                Payload = payload,
            };
            return seq;
        }

        /// <summary>Records after <paramref name="afterSeq"/> that are still in the buffer, oldest first.</summary>
        public List<TraceRecord> Since(long afterSeq, int max = int.MaxValue)
        {
            var result = new List<TraceRecord>();
            long first = Math.Max(Math.Max(afterSeq + 1, _nextSeq - _ring.Length), 1);
            for (long seq = first; seq < _nextSeq && result.Count < max; seq++)
                result.Add(_ring[(int)((seq - 1) % _ring.Length)]);
            return result;
        }

        public void Clear()
        {
            Array.Clear(_ring, 0, _ring.Length);
            _nextSeq = 1;
        }
    }
}
