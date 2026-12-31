using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>One reading taken at an island (docs/ScrambledSeasCharting.md 5.4): what it measured, when, and by whom.</summary>
    public sealed class IslandSight
    {
        public int Day;
        /// <summary>Game hours (day * 24 + hour) when it was taken; 0 for the synthetic sight an old save loads as.</summary>
        public double Hours;
        public bool HasLatitude;
        public float Latitude;
        public bool HasLongitude;
        public float Longitude;
        /// <summary>Who took it, for the Island Log; null when not known.</summary>
        public string Navigator;
        /// <summary>The taker's advertised Intelligence (exhaustion not counted): what the sight is trusted to.</summary>
        public int ClaimedIntelligence = 5;
        /// <summary>The tool, as <see cref="Instrument.Label"/> has it; null when not known.</summary>
        public string Method;
        /// <summary>The session whose fix it is (<see cref="SightSessionLog"/>); null for any other.</summary>
        public string Session;
        /// <summary>
        /// The sight's own error bound (degrees, either axis), when it has one: a reckoned sight's, from the fix it ran
        /// from and the miles run. Null: as good as <see cref="ClaimedIntelligence"/> says.
        /// </summary>
        public float? ErrorDegrees;
        /// <summary>Given to the nearest this many minutes.</summary>
        public int DialMinutes = 15;

        /// <summary>How far (degrees) this sight may be off: its own bound, else its taker's claimed Intelligence's.</summary>
        public float BoundDegrees => ErrorDegrees ?? NavigationRules.MaxErrorDegrees(Math.Max(1, Math.Min(7, ClaimedIntelligence)));

        public bool Has(bool latitude) => latitude ? HasLatitude : HasLongitude;
        public float Value(bool latitude) => latitude ? Latitude : Longitude;
    }

    /// <summary>
    /// Recency weighting of island sights (docs/ScrambledSeasCharting.md 5.4). Each axis is a weighted average of the
    /// sights that measured it, newest first, each weighing <see cref="Ratio"/> of the one after it: the sixth sight
    /// keeps under 5% of the say, so an old bad sight fades out and a new navigator's work takes over.
    /// </summary>
    public static class IslandSightRules
    {
        public const double Ratio = 0.65;
        /// <summary>Sights kept per island; the twelfth has 0.2% of the say.</summary>
        public const int MaxSights = 12;
        public const string EarlierLog = "earlier log";

        /// <summary>The weighted mean of one axis over <paramref name="newestFirst"/>; false when no sight measured it.</summary>
        public static bool TryAverage(IReadOnlyList<IslandSight> newestFirst, bool latitude, out float value)
        {
            double w = 1, sw = 0, sv = 0;
            foreach (var s in newestFirst)
            {
                if (s == null || !s.Has(latitude)) continue;
                sw += w;
                sv += w * s.Value(latitude);
                w *= Ratio;
            }
            value = sw > 0 ? (float)(sv / sw) : 0f;
            return sw > 0;
        }

        /// <summary>The share (0..1) <paramref name="sight"/> has of its axis' average; 0 when it didn't measure it.</summary>
        public static double Share(IReadOnlyList<IslandSight> newestFirst, IslandSight sight, bool latitude)
        {
            if (sight == null || !sight.Has(latitude)) return 0;
            double w = 1, sw = 0, mine = 0;
            foreach (var s in newestFirst)
            {
                if (s == null || !s.Has(latitude)) continue;
                if (ReferenceEquals(s, sight)) mine = w;
                sw += w;
                w *= Ratio;
            }
            return sw > 0 ? mine / sw : 0;
        }

        /// <summary>
        /// How far (degrees) the average of one axis can be from the truth if every sight was as good as its taker
        /// claims: a weighted mean of values each within ±b_i is within ±Σ w_i b_i.
        /// </summary>
        public static float TrustDegrees(IReadOnlyList<IslandSight> newestFirst, bool latitude)
        {
            double w = 1, sw = 0, sb = 0;
            foreach (var s in newestFirst)
            {
                if (s == null || !s.Has(latitude)) continue;
                sw += w;
                sb += w * s.BoundDegrees;
                w *= Ratio;
            }
            return sw > 0 ? (float)(sb / sw) : 0f;
        }

        /// <summary>
        /// True when some sight lies further from the average than two claimed bounds on either axis: honest sights
        /// never do (each is within one bound of the truth, as is their average). It hints, without naming which.
        /// </summary>
        public static bool Disagree(IReadOnlyList<IslandSight> newestFirst)
        {
            foreach (bool latitude in new[] { true, false })
            {
                if (!TryAverage(newestFirst, latitude, out float mean)) continue;
                float bound = 2f * TrustDegrees(newestFirst, latitude) + 1e-3f;
                foreach (var s in newestFirst)
                    if (s != null && s.Has(latitude) && Math.Abs(s.Value(latitude) - mean) > bound)
                        return true;
            }
            return false;
        }
    }

    /// <summary>Where the world map has an island (<see cref="NavigatorLog.SetExact"/>).</summary>
    public sealed class ExactPlace
    {
        public string Key, Name;
        public float Latitude, Longitude;
    }

    /// <summary>
    /// An island on the navigator's chart: where the sights taken there put it, newest counting most; or, once the
    /// Captain has had the world map and it names the island, exactly where that has it, whatever the sights say.
    /// </summary>
    public sealed class ChartIsland
    {
        private readonly List<IslandSight> _sights = new List<IslandSight>();
        private bool _dirty = true;
        private bool _hasLat, _hasLon;
        private float _lat, _lon;
        private float _exactLat, _exactLon;
        // Metres of the floating origin's rounding, not a move.
        private const float SamePlace = 1e-4f;

        public ChartIsland(string key) { Key = key; }
        public string Key { get; }
        public string Name { get; set; }
        public string DisplayName => !string.IsNullOrEmpty(Name) ? Name : "Island";

        /// <summary>Newest first.</summary>
        public IReadOnlyList<IslandSight> Sights => _sights;

        /// <summary>The world map gives its position: the sights stay in the log, but no longer place it.</summary>
        public bool Exact { get; private set; }

        public bool HasLatitude { get { Refresh(); return Exact || _hasLat; } }
        public bool HasLongitude { get { Refresh(); return Exact || _hasLon; } }
        public bool HasPosition => HasLatitude && HasLongitude;
        public float Latitude { get { Refresh(); return Exact ? _exactLat : _lat; } }
        public float Longitude { get { Refresh(); return Exact ? _exactLon : _lon; } }
        public int LatitudeCount => _sights.Count(s => s.HasLatitude);
        public int LongitudeCount => _sights.Count(s => s.HasLongitude);
        /// <summary>Changes whenever a sight is added or struck (for redraw checks).</summary>
        public int Revision { get; private set; }

        /// <summary>Its position is given to the finest of its sights' minutes.</summary>
        public int DialMinutes => Exact ? 1 : _sights.Count > 0 ? _sights.Min(s => s.DialMinutes) : 15;

        /// <summary>The larger of the two axes' trust bounds, in degrees (<see cref="IslandSightRules.TrustDegrees"/>).</summary>
        public float TrustDegrees => Exact ? 0f : Math.Max(IslandSightRules.TrustDegrees(_sights, true), IslandSightRules.TrustDegrees(_sights, false));
        public bool SightsDisagree => IslandSightRules.Disagree(_sights);

        /// <summary>
        /// Adds a sight as the newest (or in order of its hours, for a restore), keeping the newest few. A
        /// session's sight takes the place of what it came to before. From before sessions, a chronometer and a sun
        /// compass sight taken together (<see cref="NavigationRules.IsPair"/>) are kept as one.
        /// </summary>
        public void Add(IslandSight sight)
        {
            if (sight == null || (!sight.HasLatitude && !sight.HasLongitude))
                return;
            // The hours too: a name comes round again if the calendar starts over.
            if (sight.Session != null)
                _sights.RemoveAll(s => s.Session == sight.Session && Math.Abs(s.Hours - sight.Hours) <= SightSessionLog.LengthHours + 1e-3);
            int pair = _sights.FindIndex(s => s.Session == null && sight.Session == null && NavigationRules.IsPair(s.Method, s.Hours, s.Navigator, sight.Method, sight.Hours, sight.Navigator));
            if (pair >= 0)
            {
                sight = Combine(_sights[pair], sight);
                _sights.RemoveAt(pair);
            }
            int at = 0;
            while (at < _sights.Count && _sights[at].Hours > sight.Hours) at++;
            _sights.Insert(at, sight);
            if (_sights.Count > IslandSightRules.MaxSights)
                _sights.RemoveRange(IslandSightRules.MaxSights, _sights.Count - IslandSightRules.MaxSights);
            Changed();
        }

        // One measured the latitude, the other the longitude; dated by the later, trusted as the less sure of the two.
        private static IslandSight Combine(IslandSight a, IslandSight b)
        {
            var later = a.Hours > b.Hours ? a : b;
            var lat = a.HasLatitude ? a : b;
            var lon = a.HasLongitude ? a : b;
            return new IslandSight
            {
                Day = later.Day, Hours = later.Hours, Navigator = later.Navigator,
                HasLatitude = lat.HasLatitude, Latitude = lat.Latitude,
                HasLongitude = lon.HasLongitude, Longitude = lon.Longitude,
                ClaimedIntelligence = Math.Min(a.ClaimedIntelligence, b.ClaimedIntelligence),
                Method = NavigationRules.PairedLabel,
            };
        }

        internal bool SetExact(float latitude, float longitude)
        {
            if (Exact && Math.Abs(latitude - _exactLat) < SamePlace && Math.Abs(longitude - _exactLon) < SamePlace) return false;
            Exact = true;
            _exactLat = latitude;
            _exactLon = longitude;
            Changed();
            return true;
        }

        internal void ClearExact()
        {
            Exact = false;
            Changed();
        }

        /// <summary>Strikes out the sight at <paramref name="index"/> (newest first).</summary>
        public bool Strike(int index)
        {
            if (index < 0 || index >= _sights.Count)
                return false;
            _sights.RemoveAt(index);
            Changed();
            return true;
        }

        private void Changed()
        {
            _dirty = true;
            Revision++;
        }

        private void Refresh()
        {
            if (!_dirty) return;
            _dirty = false;
            _hasLat = IslandSightRules.TryAverage(_sights, true, out _lat);
            _hasLon = IslandSightRules.TryAverage(_sights, false, out _lon);
        }
    }

    /// <summary>
    /// The navigator's records (architecture step 6): the last few reading results, how long each tool is spent
    /// for (by game hours), the ports the crew have visited, the islands the Captain has set foot on (and the names
    /// given to uncharted ones) and the islands charted from readings taken while moored there. When a reading may be taken and where it is charted is decided by the caller, with the hour
    /// helpers here and in <see cref="WatchClock"/>.
    /// </summary>
    public sealed class NavigatorLog
    {
        public const int MaxRecentResults = 3;
        public const float NoonWindowHours = 1f;

        private readonly Func<float> _gameHours;
        private readonly List<string> _recent = new List<string>();
        private readonly Dictionary<string, float> _toolCooldownEnd = new Dictionary<string, float>();
        private readonly Dictionary<string, float> _toolCooldownTotal = new Dictionary<string, float>();
        private readonly HashSet<string> _visitedPorts = new HashSet<string>();
        private readonly Dictionary<string, ChartIsland> _islands = new Dictionary<string, ChartIsland>();
        private readonly HashSet<string> _landed = new HashSet<string>();
        private readonly Dictionary<string, string> _givenNames = new Dictionary<string, string>();

        /// <param name="gameHours">The game's clock in hours (day * 24 + hour), for tool cooldowns.</param>
        public NavigatorLog(Func<float> gameHours)
        {
            _gameHours = gameHours ?? throw new ArgumentNullException(nameof(gameHours));
        }

        // ------------------------------------------------------------------ results

        /// <summary>Newest first.</summary>
        public IReadOnlyList<string> RecentResults => _recent;

        public void AddResult(string text)
        {
            _recent.Insert(0, text);
            if (_recent.Count > MaxRecentResults)
                _recent.RemoveAt(_recent.Count - 1);
        }

        /// <summary>
        /// Adds a result in place of any earlier one <paramref name="replaces"/> matches, so a reading taken often
        /// (the chip log, hourly) keeps one line instead of pushing the position fixes out.
        /// </summary>
        public void AddResultReplacing(string text, Func<string, bool> replaces)
        {
            if (replaces != null)
                _recent.RemoveAll(r => replaces(r));
            AddResult(text);
        }

        // The newest session in the results and its line, which its next reading replaces.
        private string _lastSession, _lastSessionText;

        /// <summary>The sight sessions: what makes a fix of the position readings.</summary>
        public SightSessionLog Sessions { get; } = new SightSessionLog();

        /// <summary>A session's fix: one line, with its instruments, in place of what it came to before.</summary>
        public void AddFix(SightFix fix)
        {
            string text = fix.Name + " " + fix.TimeText + " " + fix.Instruments + "\n"
                + (fix.HasCoordinate ? string.Join("  ", new[] { fix.Result.LatitudeText, fix.Result.LongitudeText }.Where(c => c != null)) : fix.LinesText);
            string replaced = _lastSession == fix.Name ? _lastSessionText : null;
            AddResultReplacing(text, r => r == replaced);
            _lastSession = fix.Name;
            _lastSessionText = text;
        }

        // ------------------------------------------------------------------ tools

        public void StartToolCooldown(string tool, float hours)
        {
            if (string.IsNullOrEmpty(tool))
                return;
            _toolCooldownEnd[tool] = _gameHours() + hours;
            _toolCooldownTotal[tool] = hours;
        }

        public bool IsToolOnCooldown(string tool) =>
            tool != null && _toolCooldownEnd.TryGetValue(tool, out float end) && _gameHours() < end;

        /// <summary>0 just used, 1 ready.</summary>
        public float ToolCooldownProgress(string tool)
        {
            if (tool == null || !_toolCooldownEnd.TryGetValue(tool, out float end))
                return 1f;
            float remaining = end - _gameHours();
            if (remaining <= 0f)
                return 1f;
            float total = _toolCooldownTotal.TryGetValue(tool, out float value) ? value : remaining;
            if (total <= 0f)
                return 1f;
            float progress = (total - remaining) / total;
            return progress < 0f ? 0f : progress > 1f ? 1f : progress;
        }

        // ------------------------------------------------------------------ ports

        public void VisitPort(string portName)
        {
            if (!string.IsNullOrEmpty(portName))
                _visitedPorts.Add(portName);
        }

        public bool HasVisitedPort(string portName) => !string.IsNullOrEmpty(portName) && _visitedPorts.Contains(portName);

        public Dictionary<string, bool> VisitedPortsSnapshot() => _visitedPorts.ToDictionary(p => p, p => true);

        public void RestoreVisitedPorts(Dictionary<string, bool> visited)
        {
            _visitedPorts.Clear();
            if (visited != null)
                foreach (var kv in visited)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value)
                        _visitedPorts.Add(kv.Key);
        }

        // ------------------------------------------------------------------ landings and given names

        /// <summary>The Captain set foot on the island (by key); true the first time.</summary>
        public bool Land(string islandKey) => !string.IsNullOrEmpty(islandKey) && _landed.Add(islandKey);

        public bool HasLanded(string islandKey) => !string.IsNullOrEmpty(islandKey) && _landed.Contains(islandKey);

        public IEnumerable<string> LandedIslands => _landed;

        /// <summary>
        /// The Captain names an uncharted island; the name (cleaned, <see cref="IslandNames.CleanGivenName"/>) is used
        /// for it from now on, and the chart entry, if any, takes it. False when nothing usable was given.
        /// </summary>
        public bool GiveName(string islandKey, string name)
        {
            name = IslandNames.CleanGivenName(name);
            if (string.IsNullOrEmpty(islandKey) || name == null)
                return false;
            _givenNames[islandKey] = name;
            if (_islands.TryGetValue(islandKey, out var charted) && charted.Name != name)
            {
                charted.Name = name;
                IslandChanged?.Invoke(islandKey, false);
            }
            return true;
        }

        public bool TryGetGivenName(string islandKey, out string name)
        {
            name = null;
            return !string.IsNullOrEmpty(islandKey) && _givenNames.TryGetValue(islandKey, out name);
        }

        /// <summary>Renames the island's chart entry, if it has one (its name changed: landed on, or named).</summary>
        public void RenameIsland(string islandKey, string name)
        {
            if (!string.IsNullOrEmpty(islandKey) && !string.IsNullOrEmpty(name) && _islands.TryGetValue(islandKey, out var charted) && charted.Name != name)
            {
                charted.Name = name;
                IslandChanged?.Invoke(islandKey, false);
            }
        }

        public Dictionary<string, bool> LandedIslandsSnapshot() => _landed.ToDictionary(k => k, k => true);
        public Dictionary<string, string> GivenNamesSnapshot() => new Dictionary<string, string>(_givenNames);

        public void RestoreLandings(Dictionary<string, bool> landed, Dictionary<string, string> givenNames)
        {
            _landed.Clear();
            _givenNames.Clear();
            if (landed != null)
                foreach (var kv in landed)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value)
                        _landed.Add(kv.Key);
            if (givenNames != null)
                foreach (var kv in givenNames)
                {
                    string name = IslandNames.CleanGivenName(kv.Value);
                    if (!string.IsNullOrEmpty(kv.Key) && name != null)
                        _givenNames[kv.Key] = name;
                }
        }

        // ------------------------------------------------------------------ chart

        public IReadOnlyDictionary<string, ChartIsland> Islands => _islands;

        /// <summary>
        /// An island's chart entry changed: (key, true) when a sight was added, (key, false) when one was struck or the
        /// island renamed. Not raised by a restore or <see cref="ClearIslands"/>: a load says so itself.
        /// </summary>
        public event Action<string, bool> IslandChanged;

        /// <summary>Islands with both coordinates measured, by name.</summary>
        public List<ChartIsland> PlottedIslands() =>
            _islands.Values.Where(i => i.HasPosition).OrderBy(i => i.DisplayName).ToList();

        /// <summary>Adds a reading taken at an island to its chart entry (renaming it to the latest name).</summary>
        public ChartIsland AddIslandReading(string key, string name, bool hasLatitude, float latitude, bool hasLongitude, float longitude) =>
            AddIslandSight(key, name, new IslandSight
            {
                Hours = _gameHours(), Day = (int)Math.Floor(_gameHours() / 24f),
                HasLatitude = hasLatitude, Latitude = latitude, HasLongitude = hasLongitude, Longitude = longitude,
            });

        /// <summary>Adds a sight taken at an island to its chart entry (renaming it to the latest name).</summary>
        public ChartIsland AddIslandSight(string key, string name, IslandSight sight)
        {
            if (string.IsNullOrEmpty(key) || sight == null || (!sight.HasLatitude && !sight.HasLongitude))
                return null;
            if (!_islands.TryGetValue(key, out var island))
                _islands[key] = island = new ChartIsland(key);
            island.Name = name;
            island.Add(sight);
            IslandChanged?.Invoke(key, true);
            return island;
        }

        /// <summary>
        /// From a save from before sights were kept: the sums load as one sight at their mean, dated day 0, from the
        /// "earlier log", so it fades like any old sight. Islands with no measurement are dropped.
        /// </summary>
        public void RestoreIsland(string key, string name, float latitudeSum, int latitudeCount, float longitudeSum, int longitudeCount)
        {
            if (string.IsNullOrEmpty(key) || (latitudeCount <= 0 && longitudeCount <= 0))
                return;
            var island = new ChartIsland(key) { Name = name };
            island.Add(new IslandSight
            {
                Day = 0, Hours = 0, Navigator = IslandSightRules.EarlierLog, ClaimedIntelligence = 5,
                HasLatitude = latitudeCount > 0, Latitude = latitudeCount > 0 ? latitudeSum / latitudeCount : 0f,
                HasLongitude = longitudeCount > 0, Longitude = longitudeCount > 0 ? longitudeSum / longitudeCount : 0f,
            });
            _islands[key] = island;
        }

        /// <summary>From a save: the island's sights (any order). Islands with none are dropped.</summary>
        public void RestoreIsland(string key, string name, IEnumerable<IslandSight> sights)
        {
            if (string.IsNullOrEmpty(key) || sights == null)
                return;
            var island = new ChartIsland(key) { Name = name };
            foreach (var s in sights) island.Add(s);
            if (island.Sights.Count > 0)
                _islands[key] = island;
        }

        /// <summary>The Captain strikes a sight out of the Island Log (newest first). An island left with none stays known by name.</summary>
        public bool StrikeSight(string key, int index)
        {
            if (string.IsNullOrEmpty(key) || !_islands.TryGetValue(key, out var island) || index < 0 || index >= island.Sights.Count)
                return false;
            // Struck while its session is open: the next reading must not bring it back.
            string session = island.Sights[index].Session;
            island.Strike(index);
            if (session != null && session == Sessions.Open?.name)
                Sessions.End();
            IslandChanged?.Invoke(key, false);
            return true;
        }

        public void ClearIslands() => _islands.Clear();

        /// <summary>The Captain has had the world map at some time: what it gives exactly stays known (saved).</summary>
        public bool WorldMapSeen { get; set; }

        /// <summary>
        /// The islands whose places are known exactly, all of them: they supersede the sights, and one never visited is
        /// charted too. An island no longer among them goes back to its sights. Not saved: worked out from the world
        /// again (<see cref="WorldMapSeen"/> is). True when something changed.
        /// </summary>
        public bool SetExact(IReadOnlyList<ExactPlace> places)
        {
            bool changed = false;
            foreach (var island in _islands.Values.Where(i => i.Exact && places.All(p => p.Key != i.Key)).ToList())
            {
                island.ClearExact();
                if (island.Sights.Count == 0) _islands.Remove(island.Key);
                changed = true;
                IslandChanged?.Invoke(island.Key, false);
            }
            foreach (var p in places)
            {
                if (!_islands.TryGetValue(p.Key, out var island))
                    _islands[p.Key] = island = new ChartIsland(p.Key) { Name = p.Name };
                if (!island.SetExact(p.Latitude, p.Longitude)) continue;
                changed = true;
                IslandChanged?.Invoke(p.Key, false);
            }
            return changed;
        }

        // ------------------------------------------------------------------ hours

        /// <summary>Within an hour of local noon.</summary>
        public static bool IsNearLocalNoon(float localHour)
        {
            float delta = Math.Abs(WatchClock.NormalizeHour(localHour) - 12f);
            delta = Math.Min(delta, 24f - delta);
            return delta <= NoonWindowHours;
        }
    }
}
