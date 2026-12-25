using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The vessel blueprints taken this session (<see cref="VesselBlueprint"/>), gzipped, newest last, within a budget
    /// of compressed bytes that drops the oldest first. One entry per distinct blueprint: seeing a kept one again (back
    /// on an earlier boat) moves it to the newest end and notes when, instead of keeping a second copy.
    /// </summary>
    internal sealed class BlueprintRing
    {
        internal sealed class Entry
        {
            public string Hash;
            public string VesselKey;
            public string VesselName;
            public string Reason;
            public string Summary;
            public DateTime FirstLocal;
            public DateTime LastLocal;
            public int Seen = 1;
            public int JsonLength;
            public byte[] Gzip;

            /// <summary>Its file in a report: when first taken, and the hash.</summary>
            public string FileName => "blueprints/" + FirstLocal.ToString("yyyyMMdd-HHmmss") + "-" + Hash + ".json.gz";
        }

        /// <summary>Called as an entry is kept, and as it goes, on whichever thread did it.</summary>
        internal Action<Entry> Added, Dropped;

        private readonly object _lock = new object();
        private readonly LinkedList<Entry> _entries = new LinkedList<Entry>();
        private long _capacity;
        private long _size;

        internal BlueprintRing(long capacityBytes)
        {
            _capacity = Math.Max(0, capacityBytes);
        }

        /// <summary>The budget in compressed bytes; 0 turns the ring off (and empties it).</summary>
        internal long Capacity
        {
            get { lock (_lock) return _capacity; }
            set { lock (_lock) { _capacity = Math.Max(0, value); Trim(); } }
        }

        internal long Size { get { lock (_lock) return _size; } }
        internal int Count { get { lock (_lock) return _entries.Count; } }

        /// <summary>
        /// True and refreshed (moved newest, seen again at <paramref name="when"/>) when a blueprint with this hash is
        /// kept; false when it is new and should be added.
        /// </summary>
        internal bool Touch(string hash, DateTime when, string reason)
        {
            lock (_lock)
            {
                for (var node = _entries.First; node != null; node = node.Next)
                {
                    if (node.Value.Hash != hash)
                        continue;
                    node.Value.LastLocal = when;
                    node.Value.Seen++;
                    node.Value.Reason = reason;
                    _entries.Remove(node);
                    _entries.AddLast(node);
                    return true;
                }
                return false;
            }
        }

        internal void Add(Entry entry)
        {
            if (entry?.Gzip == null)
                return;
            lock (_lock)
            {
                if (_capacity <= 0)
                    return;
                for (var node = _entries.First; node != null; node = node.Next)
                    if (node.Value.Hash == entry.Hash)
                    {
                        Drop(node);
                        break;
                    }
                _entries.AddLast(entry);
                _size += entry.Gzip.Length;
                Added?.Invoke(entry);
                Trim();
            }
        }

        internal List<Entry> Snapshot()
        {
            lock (_lock)
                return new List<Entry>(_entries);
        }

        internal void Clear()
        {
            lock (_lock)
                while (_entries.Count > 0)
                    Drop(_entries.First);
        }

        // Oldest first, always keeping the newest (a blueprint over the whole budget is still worth one copy).
        private void Trim()
        {
            while (_entries.Count > 0 && (_capacity <= 0 || _size > _capacity && _entries.Count > 1))
                Drop(_entries.First);
        }

        private void Drop(LinkedListNode<Entry> node)
        {
            _size -= node.Value.Gzip.Length;
            _entries.Remove(node);
            Dropped?.Invoke(node.Value);
        }

        internal static byte[] Compress(string text)
        {
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionMode.Compress))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
                    gzip.Write(bytes, 0, bytes.Length);
                }
                return output.ToArray();
            }
        }

        internal static string Decompress(byte[] gzip)
        {
            using (var input = new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress))
            using (var reader = new StreamReader(input, Encoding.UTF8))
                return reader.ReadToEnd();
        }
    }
}
