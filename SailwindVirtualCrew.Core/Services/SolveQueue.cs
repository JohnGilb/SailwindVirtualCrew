using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// The references whose solution of the board book is wanted, worked out one at a time
    /// (docs/ScrambledSeasCharting.md 10b). A reference waits here once however often it is asked for, and is solved
    /// from the data of the moment its turn comes, so what changed in the meantime costs no extra solve. Pure code, no Unity.
    /// </summary>
    public sealed class SolveQueue
    {
        private readonly List<string> _wanted = new List<string>();

        public int Count => _wanted.Count;

        /// <summary><paramref name="first"/>: the Captain is waiting for this one, so it goes ahead of the rest.</summary>
        public void Want(string reference, bool first = false)
        {
            if (reference == null) return;
            if (first)
            {
                _wanted.Remove(reference);
                _wanted.Insert(0, reference);
            }
            else if (!_wanted.Contains(reference)) _wanted.Add(reference);
        }

        public void Drop(string reference) => _wanted.Remove(reference);

        public void Clear() => _wanted.Clear();

        /// <summary>
        /// Takes the next reference to solve, or null. None while <paramref name="busy"/> (one is being solved). While
        /// <paramref name="hold"/> (more data is on its way), only one with no older solution to show meanwhile.
        /// </summary>
        public string Next(bool busy, bool hold, Func<string, bool> hasOlder)
        {
            if (busy) return null;
            int i = _wanted.FindIndex(r => !hold || !hasOlder(r));
            if (i < 0) return null;
            string next = _wanted[i];
            _wanted.RemoveAt(i);
            return next;
        }
    }
}
