using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Other mods' hooks of one kind (a sale rule, a veto), in the order they were added (docs/CrewApi.md, Five kinds of
    /// hook). A hook that throws is reported once and left out until <see cref="Reset"/> (the next load), so the crew carry
    /// on as if it weren't there.
    /// </summary>
    public sealed class HookList<T> where T : class
    {
        private sealed class Entry : IDisposable
        {
            internal HookList<T> Owner;
            internal string Id;
            internal T Hook;
            internal bool Off;
            public void Dispose() => Owner._entries.Remove(this);
        }

        private readonly List<Entry> _entries = new List<Entry>();
        private readonly Action<string, Exception> _failed;

        /// <param name="failed">Told a hook's id and what it threw.</param>
        public HookList(Action<string, Exception> failed) { _failed = failed; }

        public int Count => _entries.Count;

        /// <summary>The hooks in use, a copy: hooks may add or remove hooks.</summary>
        public List<T> Live => _entries.Where(e => !e.Off).Select(e => e.Hook).ToList();

        /// <summary>Adds a hook; dispose the result to take it out. Throws for a bad or taken id.</summary>
        public IDisposable Add(string id, T hook)
        {
            if (hook == null) throw new ArgumentNullException(nameof(hook));
            string problem = CheckId(id);
            if (problem != null) throw new ArgumentException(problem, nameof(id));
            if (_entries.Any(e => e.Id == id)) throw new ArgumentException("'" + id + "' is already registered", nameof(id));
            var entry = new Entry { Owner = this, Id = id, Hook = hook };
            _entries.Add(entry);
            return entry;
        }

        public bool Remove(T hook) => _entries.RemoveAll(e => ReferenceEquals(e.Hook, hook)) > 0;

        /// <summary>A new game or load: hooks left out get another chance.</summary>
        public void Reset()
        {
            foreach (var e in _entries)
                e.Off = false;
        }

        /// <summary>Asks one hook; <paramref name="otherwise"/> when it throws (or was left out already, unless <paramref name="evenIfOff"/>).</summary>
        public TResult Ask<TResult>(T hook, Func<T, TResult> ask, TResult otherwise, bool evenIfOff = false)
        {
            var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Hook, hook));
            if (entry != null && entry.Off && !evenIfOff)
                return otherwise;
            try
            {
                return ask(hook);
            }
            catch (Exception ex)
            {
                Fail(hook, ex);
                return otherwise;
            }
        }

        /// <summary>A hook threw while called some other way than <see cref="Ask"/>: reported and left out just the same.</summary>
        public void Fail(T hook, Exception ex)
        {
            var entry = _entries.FirstOrDefault(e => ReferenceEquals(e.Hook, hook));
            if (entry == null || !entry.Off)
                _failed?.Invoke(entry?.Id ?? "a mod's hook", ex);
            if (entry != null)
                entry.Off = true;
        }

        /// <summary>Registered, and not left out for throwing.</summary>
        public bool IsLive(T hook) => _entries.Any(e => ReferenceEquals(e.Hook, hook) && !e.Off);

        public void Each(Action<T> call)
        {
            if (_entries.Count == 0)
                return;
            foreach (var hook in Live)
                Ask(hook, h => { call(h); return true; }, false);
        }

        /// <summary>True unless a hook says no. One that throws has no say.</summary>
        public bool All(Func<T, bool> agrees)
        {
            if (_entries.Count == 0)
                return true;
            foreach (var hook in Live)
                if (!Ask(hook, agrees, true))
                    return false;
            return true;
        }

        /// <summary>Passes a value through each hook in turn; an answer <paramref name="valid"/> refuses is dropped.</summary>
        public TValue Through<TValue>(TValue value, Func<T, TValue, TValue> step, Func<TValue, bool> valid = null)
        {
            if (_entries.Count == 0)
                return value;
            foreach (var hook in Live)
            {
                TValue before = value;
                TValue after = Ask(hook, h => step(h, before), before);
                if (valid == null || valid(after))
                    value = after;
            }
            return value;
        }

        /// <summary>What is wrong with a hook's id ("dw.powder"), or null.</summary>
        public static string CheckId(string id)
        {
            int dot = id?.IndexOf('.') ?? -1;
            if (dot <= 0 || dot == id.Length - 1 || id.Contains("|"))
                return "an id is your mod's id, a dot and a name: 'dw.powder' (no '|')";
            return id.StartsWith("vc.", StringComparison.Ordinal) ? "ids starting 'vc.' are Virtual Crew's own" : null;
        }
    }
}
