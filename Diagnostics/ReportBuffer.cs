using System.Collections.Generic;
using BlackBoxReports;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One of the mod's recordings for a problem report: the newest lines, up to a size, held in Black Box's memory under
    /// a file name. Without Black Box its capacity is 0, which is how the recorders know not to run. Safe from any thread.
    ///
    /// A line marked as a header (the vessel recorder's description of the boat, sails and crew) leads the file when it
    /// is old enough to be dropped, so the file stands on its own.
    /// </summary>
    internal sealed class ReportBuffer
    {
        private readonly BlackBoxClient.Mod _box;
        private readonly string _fileName;
        private volatile BlackBoxClient.Buffer _buffer;
        private long _capacity;

        internal ReportBuffer(BlackBoxClient.Mod box, string fileName, long capacityBytes)
        {
            _box = box;
            _fileName = fileName;
            Capacity = capacityBytes;
        }

        /// <summary>The most it may hold, in bytes. 0 turns it off. The player's limits in Black Box come first.</summary>
        internal long Capacity
        {
            get { return _buffer.Enabled ? _capacity : 0; }
            set
            {
                _capacity = value < 0 ? 0 : value;
                _buffer = _box.Buffer(_fileName, _capacity / (1024.0 * 1024.0));
            }
        }

        /// <summary>The memory it holds now, in bytes.</summary>
        internal long Size => _buffer.Size;

        internal void Add(string line, bool isHeader = false) => _buffer.Write(line, isHeader);

        /// <summary>The kept lines, oldest first (tests, the harness).</summary>
        internal List<string> Snapshot() => _buffer.Lines();
    }
}
