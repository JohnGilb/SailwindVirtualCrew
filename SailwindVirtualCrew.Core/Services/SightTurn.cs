using System;
using System.Collections.Generic;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// A mod's instrument in use: asks the mod for one measurement at a time (docs/CrewApi.md, "Taking the sights"). What
    /// the mod throws goes to the caller's handler and ends the turn; so does the thirteenth measurement.
    /// </summary>
    public sealed class SightTurn : IDisposable
    {
        public const int MaxSights = 12;

        private readonly Func<IEnumerable<Measurement>> _take;
        private readonly Action<Exception> _threw;
        private readonly Action<string> _stopped;
        private IEnumerator<Measurement> _sights;
        private int _asked;
        private bool _over;

        /// <param name="threw">The mod's code failed: it is to be left out.</param>
        /// <param name="stopped">It asked for too many: worth a line in the log, no more.</param>
        public SightTurn(Func<IEnumerable<Measurement>> take, Action<Exception> threw, Action<string> stopped)
        {
            _take = take;
            _threw = threw;
            _stopped = stopped;
        }

        /// <summary>What to measure now; null before the first and after the last.</summary>
        public Measurement Current { get; private set; }

        /// <summary>Asks for the next; false when there are no more. A null is passed over, but counts.</summary>
        public bool Next()
        {
            Current = null;
            while (!_over)
            {
                try
                {
                    if (_sights == null)
                        _sights = _take()?.GetEnumerator();
                    if (_sights == null || !_sights.MoveNext())
                        break;
                    if (++_asked > MaxSights)
                    {
                        _stopped("asked for more than " + MaxSights + " sights in one turn: stopped there");
                        break;
                    }
                    Current = _sights.Current;
                }
                catch (Exception ex)
                {
                    _threw(ex);
                    break;
                }
                if (Current != null)
                    return true;
            }
            Dispose();
            return false;
        }

        /// <summary>Ends it: the mod's finally blocks run.</summary>
        public void Dispose()
        {
            if (_over)
                return;
            _over = true;
            try
            {
                _sights?.Dispose();
            }
            catch (Exception ex)
            {
                _threw(ex);
            }
        }
    }
}
