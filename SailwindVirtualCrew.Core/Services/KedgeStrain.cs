using System;

namespace SailwindVirtualCrew.Core
{
    /// <summary>What a haul has just turned into (<see cref="KedgeStrain.Update"/>).</summary>
    public enum KedgeHaulNews
    {
        None,
        /// <summary>She has stopped coming: the deckhand says so, and keeps the strain on.</summary>
        Stalled,
        /// <summary>Still stalled, long enough after it was last said to say it again.</summary>
        StillStalled,
        /// <summary>She is coming again after a stall.</summary>
        Moving,
    }

    /// <summary>
    /// Watches a kedge haul for a stall (docs/Kedging.md, section 6). She has stalled when she has come less than
    /// <see cref="StallGain"/> in <see cref="StallSeconds"/> with the rope strained all that while. The strain is read
    /// from the rope being shorter than its straight run, not from the load, which the game reports as zero now and then.
    /// Only time spent hauling counts.
    /// </summary>
    public sealed class KedgeStrain
    {
        public const float StallSeconds = 8f;
        public const float StallGain = 0.3f;
        /// <summary>Coming this much nearer than where she stalled, she counts as moving again.</summary>
        public const float RecoverGain = 1f;
        public const float RepeatSeconds = 90f;
        /// <summary>The rope is strained when it is this much shorter than the straight run from bow to anchor.</summary>
        public const float StrainedBy = 0.3f;

        private bool _started;
        private float _best, _since, _time, _stalledAt, _saidAt;

        public bool Stalled { get; private set; }

        /// <summary>One frame of hauling, with the horizontal distance to the anchor, the straight run to it and the rope out.</summary>
        public KedgeHaulNews Update(float dt, float distance, float run, float ropeOut)
        {
            _time += Math.Max(0f, dt);
            if (!_started)
            {
                _started = true;
                _best = distance;
                _since = _time;
                return KedgeHaulNews.None;
            }

            if (Stalled)
            {
                if (_stalledAt - distance >= RecoverGain)
                {
                    Stalled = false;
                    _best = distance;
                    _since = _time;
                    return KedgeHaulNews.Moving;
                }
                // Dropped back on a stretched rope: it is from there that she has to come.
                _stalledAt = Math.Max(_stalledAt, distance);
                if (_time - _saidAt < RepeatSeconds)
                    return KedgeHaulNews.None;
                _saidAt = _time;
                return KedgeHaulNews.StillStalled;
            }

            if (_best - distance >= StallGain || run - ropeOut < StrainedBy)
            {
                _best = distance;
                _since = _time;
                return KedgeHaulNews.None;
            }
            if (_time - _since < StallSeconds)
                return KedgeHaulNews.None;
            Stalled = true;
            _stalledAt = distance;
            _saidAt = _time;
            return KedgeHaulNews.Stalled;
        }
    }
}
