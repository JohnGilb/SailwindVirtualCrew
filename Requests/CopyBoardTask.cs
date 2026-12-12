using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A navigator copies a port's trader board into the board book (docs/ScrambledSeasCharting.md 8): every
    /// destination on its local and world tabs, as Scrambled Seas shows them. Done from aboard while moored or anchored
    /// within 1.5 km of the trade office: 20 s plus 3 s an entry at Intelligence 3 (less for a sharper navigator).
    /// Entries are copied one at a time; if the boat leaves, what was copied is kept. Ranks with chart work, below
    /// readings and every deck task; never during a panic.
    /// </summary>
    public sealed class CopyBoardTask : CrewTask
    {
        private const float StartSeconds = 20f, PerEntrySeconds = 3f;

        private List<BoardSightingSaveData> _entries;
        private int _copied;
        private float _start, _perEntry, _lead;

        internal CopyBoardTask(Port port) { Port = port; }

        internal Port Port { get; }
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;

        public override string Label => Port ? "Copy " + Port.GetPortName() + "'s board" : "Copy the trader's board";
        public override int Priority => NavigatorMapTask.PriorityMapWork;
        public override IEnumerable<object> Claims => Port ? new object[] { Port } : System.Array.Empty<object>();

        public override string StatusText => Status == CrewTaskStatus.Working && _entries != null
            ? "copying " + Mathf.Min(_copied + 1, _entries.Count) + " of " + _entries.Count : null;

        public override double? Progress =>
            Status != CrewTaskStatus.Working || _entries == null ? (double?)null
            : Mathf.Clamp01((Time.time - _start) / Mathf.Max(0.01f, _lead + _perEntry * _entries.Count));

        public override bool CanBeDoneBy(ICrewMember member) =>
            member is Crewman c && c.Role == ShipRole.Navigator && !VirtualCrewManager.Instance.IsPanicActive;

        protected override void OnWaiting(double dtSeconds)
        {
            if (!StillHere()) Fail("the boat left " + (Port ? Port.GetPortName() : "port"));
        }

        protected override void OnBegin()
        {
            var crewman = AssignedCrewman;
            _entries = ScrambledSeasCharting.ReadBoard(Port, "Board");
            // Offered again within the refresh period (reputation rose): copy only what the board gained.
            if (_entries.Any(ScrambledSeasCharting.IsFreshlyCopied))
            {
                _entries = _entries.Where(e => !ScrambledSeasCharting.IsFreshlyCopied(e)).ToList();
                if (_entries.Count == 0)
                {
                    Complete();
                    return;
                }
            }
            if (_entries.Count == 0)
            {
                ScrambledSeasCharting.NoteEmptyBoard(Port);
                Complete();
                return;
            }
            float scale = 3f / Mathf.Max(1, crewman?.Intelligence ?? 3);
            _lead = StartSeconds * scale;
            _perEntry = PerEntrySeconds * scale;
            _start = Time.time;
            _copied = 0;
            StartWorking();
            if (crewman != null)
                ChatterSystem.TrySay(crewman, "bark.nav.board", CrewChats.Situation().Set("port", Port.GetPortName()), 0.6, "bark.navmap", 120);
        }

        protected override void OnTick(double dtSeconds)
        {
            if (!StillHere())
            {
                Done(false);
                return;
            }
            var crewman = AssignedCrewman;
            if (NavigatorReports.IsTalkingTo(crewman) || NavigatorMapDialog.IsWith(crewman))
            {
                _start += (float)dtSeconds;
                return;
            }
            int due = Mathf.Clamp(Mathf.FloorToInt((Time.time - _start - _lead) / Mathf.Max(0.01f, _perEntry)) + 1, 0, _entries.Count);
            while (_copied < due) ScrambledSeasCharting.Ledger.Record(_entries[_copied++]);
            if (_copied >= _entries.Count && Time.time - _start >= _lead)
                Done(true);
        }

        private bool StillHere() =>
            Port && ScrambledSeasCharting.Active && VirtualCrewManager.IsCurrentBoatMooredOrAnchored() && ScrambledSeasCharting.NearestPort() == Port;

        private void Done(bool finished)
        {
            var crewman = AssignedCrewman;
            string name = Port ? Port.GetPortName() : "the port";
            if (_copied > 0 && crewman != null)
            {
                var ctx = CrewChats.Situation().Set("port", name).Set("count", IslandGuessRules.Count(_copied))
                    .Set("hint", ScrambledSeasCharting.Hint.ToLowerInvariant()).Set("finished", finished ? "yes" : "no");
                ChatterSystem.TrySay(crewman, "nav.board.copied", ctx, 1.0, null, 0, force: true);
            }
            CrewDebugLog.Info("ScrambledSeas", (crewman?.Name ?? "Navigator") + " copied " + _copied + (_entries != null ? " of " + _entries.Count : "")
                + " entries of " + name + "'s board.");
            if (finished) Complete();
            else Fail("the boat left " + name);
        }
    }
}
