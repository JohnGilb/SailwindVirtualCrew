using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The most recent lines of a log, kept in memory up to a size cap; the oldest lines go first once it is full.
    /// Safe to write from any thread. Sizes count characters, which is bytes for the ASCII these logs mostly hold.
    ///
    /// A line marked as a header (the vessel recorder's description of the boat, sails and crew) is remembered when it
    /// falls off the front, and written ahead of the remaining lines on a dump, so the dump stands on its own.
    /// </summary>
    internal sealed class LogRing
    {
        private readonly object _lock = new object();
        private readonly Queue<Entry> _lines = new Queue<Entry>();
        private long _size;
        private long _capacity;
        private string _evictedHeader;

        private struct Entry
        {
            public string Text;
            public bool IsHeader;
        }

        internal LogRing(long capacity)
        {
            _capacity = capacity;
        }

        /// <summary>The size cap in characters. 0 turns the ring off (lines are not kept).</summary>
        internal long Capacity
        {
            get { lock (_lock) return _capacity; }
            set
            {
                lock (_lock)
                {
                    _capacity = value < 0 ? 0 : value;
                    Trim();
                }
            }
        }

        internal long Size { get { lock (_lock) return _size; } }
        internal int Count { get { lock (_lock) return _lines.Count; } }

        internal void Add(string line, bool isHeader = false)
        {
            if (line == null)
                return;
            lock (_lock)
            {
                if (_capacity <= 0)
                    return;
                _lines.Enqueue(new Entry { Text = line, IsHeader = isHeader });
                _size += line.Length + 1;
                Trim();
            }
        }

        internal void Clear()
        {
            lock (_lock)
            {
                _lines.Clear();
                _size = 0;
                _evictedHeader = null;
            }
        }

        /// <summary>The kept lines, oldest first, led by the last header that fell off the front when one did.</summary>
        internal List<string> Snapshot()
        {
            lock (_lock)
            {
                var lines = new List<string>(_lines.Count + 1);
                bool startsWithHeader = _lines.Count > 0 && _lines.Peek().IsHeader;
                if (_evictedHeader != null && !startsWithHeader)
                    lines.Add(_evictedHeader);
                foreach (var entry in _lines)
                    lines.Add(entry.Text);
                return lines;
            }
        }

        internal string Text()
        {
            var sb = new StringBuilder();
            foreach (string line in Snapshot())
                sb.Append(line).Append('\n');
            return sb.ToString();
        }

        internal void WriteTo(TextWriter writer)
        {
            foreach (string line in Snapshot())
            {
                writer.Write(line);
                writer.Write('\n');
            }
        }

        // Keeps at least the newest line, however long.
        private void Trim()
        {
            while (_lines.Count > 1 && _size > _capacity || _capacity <= 0 && _lines.Count > 0)
            {
                var entry = _lines.Dequeue();
                _size -= entry.Text.Length + 1;
                if (entry.IsHeader)
                    _evictedHeader = entry.Text;
            }
        }
    }
}
