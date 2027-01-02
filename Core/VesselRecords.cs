using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the crew keep per vessel (architecture step 6, out of the manager): the vessel's and sails' names, sail
    /// groups, stowed sails, crew rest spots, custom workstations, the lookout's station, cargo marked to keep and
    /// the favorites' hotkeys. Positions are boat-local floats (x, y, z and Euler angles); turning them into Unity
    /// types, and finding which vessel is active, is the caller's. Stays in the plugin because the save record it
    /// works on carries game types (a favorite holds a game sail subtype).
    /// </summary>
    public sealed class VesselRecords
    {
        public Dictionary<string, VesselSaveData> All { get; set; } = new Dictionary<string, VesselSaveData>();

        public string CurrentKey { get; private set; }

        /// <summary>Makes a vessel current (creating its record).</summary>
        public void SetCurrent(string key)
        {
            if (string.IsNullOrEmpty(key))
                return;
            CurrentKey = key;
            GetOrCreate(key);
        }

        public VesselSaveData GetOrCreate(string key)
        {
            if (!All.TryGetValue(key, out var data) || data == null)
                All[key] = data = new VesselSaveData();
            return data;
        }

        /// <summary>The current vessel's record with every list present, or null with no current vessel.</summary>
        public VesselSaveData Current
        {
            get
            {
                if (CurrentKey == null)
                    return null;
                var data = GetOrCreate(CurrentKey);
                if (data.favoriteActions == null) data.favoriteActions = new List<FavoriteAction>();
                if (data.keptCargoInstanceIds == null) data.keptCargoInstanceIds = new List<int>();
                if (data.navigatorShipLog == null) data.navigatorShipLog = new List<NavigatorShipLogEntrySaveData>();
                if (data.standingOrders == null) data.standingOrders = new List<StandingOrderConditionSaveData>();
                return data;
            }
        }

        private bool TryGetCurrent(out VesselSaveData data)
        {
            data = null;
            return CurrentKey != null && All.TryGetValue(CurrentKey, out data) && data != null;
        }

        // ------------------------------------------------------------------ names

        public string FriendlyName => TryGetCurrent(out var d) ? d.friendlyName : null;

        public void SetFriendlyName(string name)
        {
            if (CurrentKey != null)
                GetOrCreate(CurrentKey).friendlyName = string.IsNullOrEmpty(name) ? null : name;
        }

        public bool TryGetSailName(string sailId, out string name)
        {
            name = null;
            return TryGetCurrent(out var d) && d.sailFriendlyNames != null && d.sailFriendlyNames.TryGetValue(sailId, out name);
        }

        public void SetSailName(string sailId, string name)
        {
            if (CurrentKey == null)
                return;
            var d = GetOrCreate(CurrentKey);
            var names = d.sailFriendlyNames ?? (d.sailFriendlyNames = new Dictionary<string, string>());
            if (string.IsNullOrEmpty(name))
                names.Remove(sailId);
            else
                names[sailId] = name;
        }

        // ------------------------------------------------------------------ groups and stowed sails

        /// <summary>Writes the player's groups (not "All Sails") into the current vessel's record.</summary>
        public void StoreGroups(IEnumerable<SailGroup> groups)
        {
            if (CurrentKey == null)
                return;
            GetOrCreate(CurrentKey).sailGroups = groups
                .Where(g => !g.IsAllSails)
                .Select(g => new SailGroupSaveData { id = g.Id, name = g.Name, memberIdentifiers = g.MemberIdentifiers.ToList() })
                .ToList();
        }

        /// <summary>The current vessel's groups, rebuilt from its record.</summary>
        public List<SailGroup> LoadGroups() => TryGetCurrent(out var d) ? GroupsOf(d.sailGroups) : new List<SailGroup>();

        /// <summary>Any vessel's saved groups (without "All Sails").</summary>
        internal static List<SailGroup> GroupsOf(List<SailGroupSaveData> saved)
        {
            var groups = new List<SailGroup>();
            if (saved == null)
                return groups;
            foreach (var gd in saved)
            {
                if (gd == null)
                    continue;
                var group = new SailGroup(gd.name, id: gd.id);
                if (gd.memberIdentifiers != null)
                    foreach (var id in gd.memberIdentifiers)
                        group.AddIdentifier(id);
                groups.Add(group);
            }
            return groups;
        }

        public IEnumerable<StowedSailSaveData> StowedSails =>
            Current?.stowedSails?.Where(s => s != null && !string.IsNullOrEmpty(s.sailIdentifier)).ToList()
            ?? Enumerable.Empty<StowedSailSaveData>();

        /// <summary>A sail taken down and stowed: kept (once) with its name, to be shown again when rescanned.</summary>
        public void AddStowed(StowedSailSaveData data)
        {
            var d = Current;
            if (d == null || data == null || string.IsNullOrEmpty(data.sailIdentifier))
                return;
            if (d.stowedSails == null)
                d.stowedSails = new List<StowedSailSaveData>();
            d.stowedSails.RemoveAll(s => s == null || s.sailIdentifier == data.sailIdentifier);
            d.stowedSails.Add(data);
            if (!string.IsNullOrEmpty(data.friendlyName))
                SetSailName(data.sailIdentifier, data.friendlyName);
        }

        public void RemoveStowed(string sailId)
        {
            var d = Current;
            if (d?.stowedSails != null && !string.IsNullOrEmpty(sailId))
                d.stowedSails.RemoveAll(s => s == null || s.sailIdentifier == sailId);
        }

        // ------------------------------------------------------------------ places aboard

        public void SetRestLocation(string crewId, float[] position, float[] euler)
        {
            if (string.IsNullOrEmpty(crewId) || CurrentKey == null)
                return;
            var d = GetOrCreate(CurrentKey);
            var spots = d.crewRestLocations ?? (d.crewRestLocations = new Dictionary<string, CrewRestLocationSaveData>());
            spots[crewId] = new CrewRestLocationSaveData { localPosition = position, localEulerAngles = euler };
        }

        /// <summary>A saved rest spot; <paramref name="euler"/> is null when the save has no rotation.</summary>
        public bool TryGetRestLocation(string crewId, out float[] position, out float[] euler)
        {
            position = euler = null;
            if (crewId == null || !TryGetCurrent(out var d) || d.crewRestLocations == null
                || !d.crewRestLocations.TryGetValue(crewId, out var saved) || !IsPoint(saved?.localPosition))
                return false;
            position = saved.localPosition;
            euler = IsPoint(saved.localEulerAngles) ? saved.localEulerAngles : null;
            return true;
        }

        public void ClearRestLocation(string crewId)
        {
            if (crewId != null && TryGetCurrent(out var d))
                d.crewRestLocations?.Remove(crewId);
        }

        public bool HasAnyRestLocation => TryGetCurrent(out var d) && d.crewRestLocations != null && d.crewRestLocations.Count > 0;

        public void SetWorkstation(string key, float[] position, float[] euler)
        {
            if (string.IsNullOrEmpty(key) || CurrentKey == null)
                return;
            var d = GetOrCreate(CurrentKey);
            var places = d.customWorkstationLocations ?? (d.customWorkstationLocations = new Dictionary<string, WorkstationLocationSaveData>());
            places[key] = new WorkstationLocationSaveData { localPosition = position, localEulerAngles = euler };
        }

        public bool TryGetWorkstation(string key, out float[] position, out float[] euler)
        {
            position = euler = null;
            if (string.IsNullOrEmpty(key) || !TryGetCurrent(out var d) || d.customWorkstationLocations == null
                || !d.customWorkstationLocations.TryGetValue(key, out var saved) || !IsPoint(saved?.localPosition))
                return false;
            position = saved.localPosition;
            euler = IsPoint(saved.localEulerAngles) ? saved.localEulerAngles : null;
            return true;
        }

        public void ClearWorkstation(string key)
        {
            if (!string.IsNullOrEmpty(key) && TryGetCurrent(out var d))
                d.customWorkstationLocations?.Remove(key);
        }

        public void SetLookoutStation(float[] position, float[] euler, bool isCrowsNest, float[] approach)
        {
            if (CurrentKey == null)
                return;
            GetOrCreate(CurrentKey).lookoutStation = new LookoutStationSaveData
            {
                localPosition = position,
                localEulerAngles = euler,
                isCrowsNest = isCrowsNest,
                approachLocalPosition = approach,
            };
        }

        /// <summary>The lookout's station when it is whole: a position and rotation, and a way up to a crow's nest.</summary>
        public bool TryGetLookoutStation(out LookoutStationSaveData station)
        {
            station = null;
            if (!TryGetCurrent(out var d))
                return false;
            var s = d.lookoutStation;
            if (s == null || !IsPoint(s.localPosition) || !IsPoint(s.localEulerAngles) || (s.isCrowsNest && !IsPoint(s.approachLocalPosition)))
                return false;
            station = s;
            return true;
        }

        public void ClearLookoutStation()
        {
            if (TryGetCurrent(out var d))
                d.lookoutStation = null;
        }

        private static bool IsPoint(float[] values) => values != null && values.Length >= 3;

        // ------------------------------------------------------------------ cargo and favorites

        public bool IsCargoKept(int instanceId) => Current?.keptCargoInstanceIds.Contains(instanceId) ?? false;

        public void SetCargoKept(int instanceId, bool keep)
        {
            var kept = Current?.keptCargoInstanceIds;
            if (kept == null)
                return;
            if (!keep)
                kept.Remove(instanceId);
            else if (!kept.Contains(instanceId))
                kept.Add(instanceId);
        }

        // ------------------------------------------------------------------ reserved beds

        public bool IsBedReserved(string bedKey) =>
            !string.IsNullOrEmpty(bedKey) && TryGetCurrent(out var d) && d.reservedBeds != null && d.reservedBeds.Contains(bedKey);

        /// <summary>The crewman (by id) the bed is kept for; null when it is the Captain's or anyone's.</summary>
        public string BedCrew(string bedKey) =>
            !string.IsNullOrEmpty(bedKey) && TryGetCurrent(out var d) && d.crewBeds != null && d.crewBeds.TryGetValue(bedKey, out var id) ? id : null;

        /// <summary>Whether a bed aboard is kept for this crewman.</summary>
        public bool HasOwnBed(string crewId) =>
            !string.IsNullOrEmpty(crewId) && TryGetCurrent(out var d) && d.crewBeds != null && d.crewBeds.ContainsValue(crewId);

        /// <summary>Keeps the bed for one of the crew, who has one bed aboard at most: another they had is anyone's again.</summary>
        public void SetBedCrew(string bedKey, string crewId)
        {
            SetBedReserved(bedKey, false);
            var data = string.IsNullOrEmpty(bedKey) || string.IsNullOrEmpty(crewId) ? null : Current;
            if (data == null)
                return;
            ForgetBeds(data, id => id == crewId);
            if (data.crewBeds == null)
                data.crewBeds = new Dictionary<string, string>();
            data.crewBeds[bedKey] = crewId;
        }

        private static void ForgetBeds(VesselSaveData data, Func<string, bool> whose)
        {
            if (data?.crewBeds == null)
                return;
            foreach (var key in data.crewBeds.Where(b => whose(b.Value)).Select(b => b.Key).ToList())
                data.crewBeds.Remove(key);
            if (data.crewBeds.Count == 0)
                data.crewBeds = null;
        }

        /// <summary>Keeps the bed for the Captain, or opens it to everyone (whoever it was kept for).</summary>
        public void SetBedReserved(string bedKey, bool reserved)
        {
            var data = string.IsNullOrEmpty(bedKey) ? null : Current;
            if (data == null)
                return;
            if (data.crewBeds != null && data.crewBeds.Remove(bedKey) && data.crewBeds.Count == 0)
                data.crewBeds = null;
            if (!reserved)
            {
                data.reservedBeds?.Remove(bedKey);
                return;
            }
            if (data.reservedBeds == null)
                data.reservedBeds = new List<string>();
            if (!data.reservedBeds.Contains(bedKey))
                data.reservedBeds.Add(bedKey);
        }

        /// <summary>A group is gone: favorites on it go, and so do custom favorites left with no commands.</summary>
        public void RemoveFavoritesForGroup(string groupId)
        {
            var favorites = Current?.favoriteActions;
            if (string.IsNullOrEmpty(groupId) || favorites == null)
                return;
            foreach (var action in favorites)
                action.commands?.RemoveAll(c => c.groupId == groupId);
            favorites.RemoveAll(a => a.groupId == groupId || (a.IsCustom && (a.commands == null || a.commands.Count == 0)));
        }

        /// <summary>Gives a favorite a hotkey (0 for none), taking it from any other favorite that had it.</summary>
        public void SetFavoriteKey(FavoriteAction action, int keyCode)
        {
            var favorites = Current?.favoriteActions;
            if (action == null || favorites == null)
                return;
            if (keyCode != 0)
                foreach (var other in favorites)
                    if (other != action && other.keyCode == keyCode)
                        other.keyCode = 0;
            action.keyCode = keyCode;
        }

        // ------------------------------------------------------------------ identity

        /// <summary>
        /// Moves a record saved under the vessel's old key (its model name, before vessels were keyed by save index)
        /// to its new key, once. Two vessels of one model shared that record; the first to ask takes it.
        /// </summary>
        public void AdoptLegacy(string key, string legacyKey)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(legacyKey) || key == legacyKey || All.ContainsKey(key))
                return;
            if (!All.TryGetValue(legacyKey, out var data) || data == null)
                return;
            All.Remove(legacyKey);
            All[key] = data;
            if (CurrentKey == legacyKey)
                CurrentKey = key;
        }

        /// <summary>Remembers the vessel's model name (shown when it has no friendly name).</summary>
        public void SetModelName(string key, string modelName)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(modelName))
                return;
            var d = GetOrCreate(key);
            if (d.modelName != modelName)
                d.modelName = modelName;
        }

        /// <summary>The name to show for a vessel: its friendly name, else its model name, else the key.</summary>
        public string DisplayName(string key)
        {
            if (string.IsNullOrEmpty(key))
                return null;
            if (All.TryGetValue(key, out var d) && d != null)
            {
                if (!string.IsNullOrEmpty(d.friendlyName)) return d.friendlyName;
                if (!string.IsNullOrEmpty(d.modelName)) return d.modelName;
            }
            return key;
        }

        // ------------------------------------------------------------------ ignored by the lookout

        /// <summary>Whether the lookout leaves this vessel out of calls and reports when another is the active one.</summary>
        public bool IsLookoutIgnored(string key) =>
            !string.IsNullOrEmpty(key) && All.TryGetValue(key, out var d) && d != null && d.lookoutIgnored;

        /// <summary>Has the lookout ignore a vessel, until told otherwise.</summary>
        public void SetLookoutIgnored(string key, bool ignored)
        {
            if (!string.IsNullOrEmpty(key) && IsLookoutIgnored(key) != ignored)
                GetOrCreate(key).lookoutIgnored = ignored;
        }

        // ------------------------------------------------------------------ who serves aboard (Ship Management)

        /// <summary>The one vessel the crewman is posted to (docs/Flotilla.md); null: with the Captain.</summary>
        public string PostedVessel(string crewId)
        {
            if (string.IsNullOrEmpty(crewId))
                return null;
            foreach (var pair in All)
                if (pair.Value?.postedCrewIds != null && pair.Value.postedCrewIds.Contains(crewId))
                    return pair.Key;
            return null;
        }

        /// <summary>Posts a crewman to a vessel, off any other (null: back with the Captain). Returns whether anything changed.</summary>
        public bool PostCrew(string crewId, string vesselKey)
        {
            if (string.IsNullOrEmpty(vesselKey))
                vesselKey = null;
            if (string.IsNullOrEmpty(crewId) || PostedVessel(crewId) == vesselKey)
                return false;
            foreach (var d in All.Values)
                Unpost(d, id => id == crewId);
            if (vesselKey != null)
            {
                var d = GetOrCreate(vesselKey);
                (d.postedCrewIds ?? (d.postedCrewIds = new List<string>())).Add(crewId);
            }
            return true;
        }

        private static void Unpost(VesselSaveData d, System.Predicate<string> which)
        {
            if (d?.postedCrewIds == null)
                return;
            d.postedCrewIds.RemoveAll(which);
            if (d.postedCrewIds.Count == 0)
                d.postedCrewIds = null;
        }

        /// <summary>
        /// Whether the crewman serves on the vessel when it is active. One posted to a vessel serves there and nowhere
        /// else; everyone else does unless left off.
        /// </summary>
        public bool IsCrewActive(string vesselKey, string crewId)
        {
            if (string.IsNullOrEmpty(vesselKey) || string.IsNullOrEmpty(crewId))
                return true;
            string posted = PostedVessel(crewId);
            if (posted != null)
                return posted == vesselKey;
            return !(All.TryGetValue(vesselKey, out var d) && d?.inactiveCrewIds != null && d.inactiveCrewIds.Contains(crewId));
        }

        /// <summary>
        /// Puts a crewman on, or leaves them off, the vessel. Returns whether anything changed: never for one posted to a
        /// vessel, whose posting decides.
        /// </summary>
        public bool SetCrewActive(string vesselKey, string crewId, bool active)
        {
            if (string.IsNullOrEmpty(vesselKey) || string.IsNullOrEmpty(crewId) || PostedVessel(crewId) != null
                || IsCrewActive(vesselKey, crewId) == active)
                return false;
            var d = GetOrCreate(vesselKey);
            if (active)
            {
                d.inactiveCrewIds.Remove(crewId);
                if (d.inactiveCrewIds.Count == 0)
                    d.inactiveCrewIds = null;
            }
            else
                (d.inactiveCrewIds ?? (d.inactiveCrewIds = new List<string>())).Add(crewId);
            return true;
        }

        /// <summary>A crewman left the roster: no vessel keeps a note of them being left off or posted.</summary>
        public void ForgetCrew(string crewId)
        {
            if (string.IsNullOrEmpty(crewId))
                return;
            PostCrew(crewId, null);
            foreach (var d in All.Values)
                ForgetBeds(d, id => id == crewId);
            foreach (var d in All.Values)
                if (d?.inactiveCrewIds != null && d.inactiveCrewIds.Remove(crewId) && d.inactiveCrewIds.Count == 0)
                    d.inactiveCrewIds = null;
        }

        /// <summary>Drops notes for crew no longer on the roster (saves from before ForgetCrew, removed crew).</summary>
        public void PruneInactiveCrew(ICollection<string> rosterIds)
        {
            foreach (var d in All.Values)
            {
                Unpost(d, id => !rosterIds.Contains(id));
                ForgetBeds(d, id => !rosterIds.Contains(id));
                if (d?.inactiveCrewIds == null)
                    continue;
                d.inactiveCrewIds.RemoveAll(id => !rosterIds.Contains(id));
                if (d.inactiveCrewIds.Count == 0)
                    d.inactiveCrewIds = null;
            }
        }
    }
}
