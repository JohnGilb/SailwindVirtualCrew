using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Runs player and automatic intents as commands: each one gets an id, its source, and a scope during which
    /// the state changes and events it causes can be attributed to it (<see cref="Current"/>). A command started
    /// inside another becomes its child.
    ///
    ///   using (var cmd = core.Commands.Begin(CommandSource.Player("Piloting window"), "autopilot.engage"))
    ///   {
    ///       if (!canEngage) return cmd.Reject("no pilot at the helm");
    ///       ...
    ///   }
    /// </summary>
    public sealed class CommandLog
    {
        private readonly EventBus _events;
        private readonly List<CommandScope> _open = new List<CommandScope>();
        private long _nextId = 1;

        public CommandLog(EventBus events)
        {
            _events = events ?? throw new ArgumentNullException(nameof(events));
        }

        /// <summary>The innermost command being carried out, or null outside any command.</summary>
        public CommandScope Current => _open.Count > 0 ? _open[_open.Count - 1] : null;

        public long IssuedCount => _nextId - 1;

        public CommandScope Begin(CommandSource source, string name, string detail = null)
        {
            if (string.IsNullOrEmpty(name)) throw new ArgumentException("command name required", nameof(name));
            var scope = new CommandScope(this, _nextId++, Current?.Id ?? 0, source, name, detail);
            _open.Add(scope);
            _events.Publish(new CommandIssued
            {
                CommandId = scope.Id,
                ParentId = scope.ParentId,
                Source = source,
                Name = name,
                Detail = detail,
            });
            return scope;
        }

        internal void End(CommandScope scope)
        {
            // Scopes end innermost first with `using`; if an inner one was never disposed, close it too.
            int index = _open.LastIndexOf(scope);
            if (index >= 0)
                _open.RemoveRange(index, _open.Count - index);
        }

        internal void Reject(CommandScope scope, string reason)
        {
            _events.Publish(new CommandRejected { CommandId = scope.Id, Source = scope.Source, Name = scope.Name, Reason = reason });
        }
    }

    public sealed class CommandScope : IDisposable
    {
        private readonly CommandLog _log;

        public long Id { get; }
        public long ParentId { get; }
        public CommandSource Source { get; }
        public string Name { get; }
        public string Detail { get; }
        public bool Rejected { get; private set; }
        public string RejectReason { get; private set; }
        public bool Ended { get; private set; }

        internal CommandScope(CommandLog log, long id, long parentId, CommandSource source, string name, string detail)
        {
            _log = log;
            Id = id;
            ParentId = parentId;
            Source = source;
            Name = name;
            Detail = detail;
        }

        /// <summary>The command did nothing; records why. Returns false so callers can write `return cmd.Reject(...)`.</summary>
        public bool Reject(string reason)
        {
            if (Rejected) return false;
            Rejected = true;
            RejectReason = reason;
            _log.Reject(this, reason);
            return false;
        }

        public void Dispose()
        {
            if (Ended) return;
            Ended = true;
            _log.End(this);
        }
    }
}
