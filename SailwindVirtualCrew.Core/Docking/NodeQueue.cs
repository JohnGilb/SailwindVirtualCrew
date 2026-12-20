using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>A smallest-first queue. Four children to a node: more is added to it than taken.</summary>
    internal sealed class NodeQueue
    {
        private struct Entry
        {
            public int Index;
            public float Order;
        }

        private Entry[] _items = new Entry[1 << 12];
        private int _count;

        public void Clear() => _count = 0;

        public void Add(int index, float order)
        {
            if (_count == _items.Length) Array.Resize(ref _items, _count * 2);
            int at = _count++;
            while (at > 0)
            {
                int parent = (at - 1) >> 2;
                if (order >= _items[parent].Order) break;
                _items[at] = _items[parent];
                at = parent;
            }
            _items[at] = new Entry { Index = index, Order = order };
        }

        public bool TryTake(out int index)
        {
            index = -1;
            if (_count == 0) return false;
            index = _items[0].Index;
            var last = _items[--_count];
            int at = 0;
            while (true)
            {
                int first = (at << 2) + 1;
                if (first >= _count) break;
                int least = first, end = Math.Min(first + 4, _count);
                for (int c = first + 1; c < end; c++)
                    if (_items[c].Order < _items[least].Order) least = c;
                if (last.Order <= _items[least].Order) break;
                _items[at] = _items[least];
                at = least;
            }
            if (_count > 0) _items[at] = last;
            return true;
        }
    }
}
