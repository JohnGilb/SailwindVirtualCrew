using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// What the lookout remembers about each island (architecture step 6), keyed by the island's key: how certain
    /// they are of it (0 to 2; at 1 or more it is identified), the name they gave it while identified, and islands
    /// the player told them to ignore until a game hour. Certainty fades by one per game hour while nobody keeps
    /// watch. A name is given only at certainty 1 or more, but kept until certainty fades to nothing, so land the
    /// lookout has named stays named while they are still watching it (the ignored list, a renewed sighting).
    /// Callers that report a sighting still check certainty themselves.
    /// </summary>
    public sealed class LookoutMemory
    {
        public const float MaxCertainty = 2f;
        public const float IdentifiedCertainty = 1f;

        private readonly Func<float> _gameHours;
        private readonly Dictionary<string, float> _certainty = new Dictionary<string, float>();
        private readonly Dictionary<string, string> _names = new Dictionary<string, string>();
        private readonly Dictionary<string, float> _ignoredUntil = new Dictionary<string, float>();
        private float _lastDecayHours = -1f;

        /// <param name="gameHours">The game's clock in hours (day * 24 + hour), for ignore timers and fading.</param>
        public LookoutMemory(Func<float> gameHours)
        {
            _gameHours = gameHours ?? throw new ArgumentNullException(nameof(gameHours));
        }

        // ------------------------------------------------------------------ certainty and names

        /// <summary>The most a large, close island speeds up identification.</summary>
        public const float MaxAngleBoost = 200f;

        /// <summary>
        /// Certainty gained per game hour of clear view: Dexterity / 3, multiplied by how many times the island's
        /// apparent height exceeds the smallest angle the lookout can see, squared (between 1 and 200). Land at the
        /// edge of sight gains at the base rate; land looming over the boat is identified in seconds.
        /// </summary>
        public static float CertaintyGainPerHour(float dexterity, float angleDeg, float thresholdDeg)
        {
            float baseRate = dexterity / 3f;
            if (angleDeg <= 0f)
                return baseRate;
            float ratio = thresholdDeg > 0f ? angleDeg / thresholdDeg : float.MaxValue;
            float boost = ratio > 1f ? Math.Min(ratio * ratio, MaxAngleBoost) : 1f;
            return baseRate * boost;
        }

        public float Certainty(string key) => key != null && _certainty.TryGetValue(key, out float c) ? c : 0f;

        public void SetCertainty(string key, float certainty)
        {
            if (string.IsNullOrEmpty(key))
                return;
            certainty = Clamp(certainty);
            if (certainty <= 0f)
            {
                _certainty.Remove(key);
                _names.Remove(key);
            }
            else
                _certainty[key] = certainty;
        }

        /// <summary>Names an identified island; ignored unless certainty is at least 1.</summary>
        public void RememberName(string key, string name)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(name) || Certainty(key) < IdentifiedCertainty)
                return;
            _names[key] = name;
        }

        public bool TryGetName(string key, out string name)
        {
            name = null;
            if (string.IsNullOrEmpty(key))
                return false;
            if (Certainty(key) <= 0f)
            {
                _names.Remove(key);
                return false;
            }
            return _names.TryGetValue(key, out name) && !string.IsNullOrEmpty(name);
        }

        /// <summary>The island was renamed (the Captain named it): a name already given takes the new one.</summary>
        public void Rename(string key, string name)
        {
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(name) && _names.ContainsKey(key))
                _names[key] = name;
        }

        public void ForgetName(string key)
        {
            if (!string.IsNullOrEmpty(key))
                _names.Remove(key);
        }

        /// <summary>Once a second: certainty fades by the game hours passed, unless someone is on watch.</summary>
        public void Fade(bool lookoutOnWatch)
        {
            float now = _gameHours();
            if (_lastDecayHours < 0f)
            {
                _lastDecayHours = now;
                return;
            }
            float delta = now - _lastDecayHours;
            if (delta <= 0f)
                return;
            _lastDecayHours = now;
            if (lookoutOnWatch)
                return;
            foreach (string key in _certainty.Keys.ToList())
                SetCertainty(key, _certainty[key] - delta);
        }

        /// <summary>Forget the fading baseline (after a load or a jump in time), so no time is counted twice.</summary>
        public void ResetFade() => _lastDecayHours = -1f;

        // ------------------------------------------------------------------ ignoring

        public void Ignore(string key, float forGameHours)
        {
            if (string.IsNullOrEmpty(key) || forGameHours <= 0f)
                return;
            _ignoredUntil[key] = _gameHours() + forGameHours;
        }

        public void ClearIgnore(string key)
        {
            if (key != null)
                _ignoredUntil.Remove(key);
        }

        public float IgnoreRemainingHours(string key)
        {
            if (key == null || !_ignoredUntil.TryGetValue(key, out float until))
                return 0f;
            float remaining = until - _gameHours();
            if (remaining > 0f)
                return remaining;
            _ignoredUntil.Remove(key);
            return 0f;
        }

        public bool HasIgnored()
        {
            PruneIgnores();
            return _ignoredUntil.Count > 0;
        }

        // ------------------------------------------------------------------ save

        public Dictionary<string, float> CertaintySnapshot() => new Dictionary<string, float>(_certainty);

        public Dictionary<string, string> NamesSnapshot()
        {
            foreach (string key in _names.Keys.ToList())
                if (Certainty(key) <= 0f)
                    _names.Remove(key);
            return new Dictionary<string, string>(_names);
        }

        public Dictionary<string, float> IgnoredSnapshot()
        {
            PruneIgnores();
            return new Dictionary<string, float>(_ignoredUntil);
        }

        /// <summary>Restores certainties from a save; names of islands faded out of memory are dropped.</summary>
        public void RestoreCertainties(Dictionary<string, float> certainties)
        {
            _certainty.Clear();
            if (certainties != null)
                foreach (var kv in certainties)
                {
                    float c = Clamp(kv.Value);
                    if (!string.IsNullOrEmpty(kv.Key) && c > 0f)
                        _certainty[kv.Key] = c;
                }
            NamesSnapshot();
        }

        /// <summary>Restores ignore timers from a save; expired ones are dropped.</summary>
        public void RestoreIgnores(Dictionary<string, float> ignoredUntil)
        {
            _ignoredUntil.Clear();
            if (ignoredUntil == null)
                return;
            float now = _gameHours();
            foreach (var kv in ignoredUntil)
                if (!string.IsNullOrEmpty(kv.Key) && kv.Value > now)
                    _ignoredUntil[kv.Key] = kv.Value;
        }

        public void RestoreNames(Dictionary<string, string> names)
        {
            _names.Clear();
            if (names != null)
                foreach (var kv in names)
                    if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value) && Certainty(kv.Key) > 0f)
                        _names[kv.Key] = kv.Value;
        }

        private void PruneIgnores()
        {
            float now = _gameHours();
            foreach (string key in _ignoredUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
                _ignoredUntil.Remove(key);
        }

        private static float Clamp(float c) => c < 0f ? 0f : c > MaxCertainty ? MaxCertainty : c;
    }

    /// <summary>
    /// The land identified when one lookout took over from another: the bell has had its say about it, so the new
    /// watch's first sighting of it is silent. Any other land rings, and so does this once it has faded from memory.
    /// </summary>
    public sealed class LandAtHandover
    {
        private readonly LookoutMemory _memory;
        private readonly HashSet<string> _keys;

        public LandAtHandover(LookoutMemory memory)
        {
            _memory = memory ?? throw new ArgumentNullException(nameof(memory));
            // Ignored land was not called to the last watch either.
            _keys = new HashSet<string>(memory.CertaintySnapshot()
                .Where(kv => kv.Value >= LookoutMemory.IdentifiedCertainty && memory.IgnoreRemainingHours(kv.Key) <= 0f)
                .Select(kv => kv.Key));
        }

        /// <summary>Every look while no land is in sight: forgets land that has faded from memory.</summary>
        public void DropFaded() => _keys.RemoveWhere(k => _memory.Certainty(k) <= 0f);

        /// <summary>Whether sighting this island is old news from the last watch.</summary>
        public bool Includes(string key) => key != null && _keys.Contains(key);
    }
}
