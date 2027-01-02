using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A sail as standing orders see it: its identifier and what sheets it has.</summary>
    public struct StandingOrderSail
    {
        /// <summary>One sheet (a fore-and-aft sail on a boom, a lateen). Two-sheet sails have a kind per rig.</summary>
        public const string OneSheet = "simple";

        public StandingOrderSail(string id, string sheetKind)
        {
            Id = id;
            SheetKind = sheetKind;
        }

        /// <summary>The sail's default identifier (mast and sail name).</summary>
        public string Id { get; }
        /// <summary>Sails with the same kind take the same sheet orders; null when not known (a stowed sail).</summary>
        public string SheetKind { get; }
    }

    /// <summary>A sail group as standing orders see it.</summary>
    public interface IStandingOrderGroup
    {
        string Id { get; }
        /// <summary>How many sails are listed in it. Of two groups with a sail, the smaller's orders count.</summary>
        int Size { get; }
        bool HasMember(string sailId);
    }

    /// <summary>
    /// The current vessel's standing orders (architecture step 6): for each wind state or trigger, the orders of each sail
    /// group, kept in the vessel's save record. A sail has no orders of its own: <see cref="TryGet"/> works out what its
    /// groups say, so a sail put in a group is under its orders at once. Where a sail is in several groups, the smaller
    /// group's settings count over the larger's, and "All Sails" gives way to every other. Empty conditions are dropped,
    /// so the save holds only orders.
    /// </summary>
    public sealed class StandingOrderBook
    {
        /// <summary>The group every sail is in; it is always there.</summary>
        public const string AllSailsId = "all-sails";

        private readonly Func<List<StandingOrderConditionSaveData>> _orders;
        private readonly Func<IEnumerable<IStandingOrderGroup>> _groups;
        private readonly Func<IEnumerable<StandingOrderSail>> _aboard;
        private readonly StandingOrderTriggers _triggers;

        /// <param name="orders">The current vessel's list of conditions (created if missing), or null with no vessel.</param>
        /// <param name="groups">Her sail groups, in the Captain's order ("All Sails" may be left out); null: only "All Sails".</param>
        /// <param name="aboard">Her sails, to sort orders from older saves into groups; empty while they aren't known.</param>
        /// <param name="triggers">Mods' triggers, whose orders are kept by id; null: the running core's.</param>
        public StandingOrderBook(Func<List<StandingOrderConditionSaveData>> orders, Func<IEnumerable<IStandingOrderGroup>> groups = null,
                                 Func<IEnumerable<StandingOrderSail>> aboard = null, StandingOrderTriggers triggers = null)
        {
            _orders = orders ?? throw new ArgumentNullException(nameof(orders));
            _groups = groups;
            _aboard = aboard;
            _triggers = triggers;
        }

        // ------------------------------------------------------------------ a sail's orders

        /// <summary>What the sail's groups order for the state, together.</summary>
        public bool TryGet(StandingOrderWindState state, StandingOrderSail sail, out StandingOrderTargets targets)
        {
            targets = null;
            if (string.IsNullOrEmpty(sail.Id))
                return false;
            var orders = Condition(state, create: false)?.groups;
            if (orders == null || orders.Count == 0)
                return false;

            targets = new StandingOrderTargets();
            var all = orders.FirstOrDefault(o => o.groupId == AllSailsId);
            if (all != null)
                targets.Add(For(all, sail));
            // The largest first, so that the smaller groups' settings go over it; of equals the later in the list counts.
            foreach (var group in Groups().Where(g => g.HasMember(sail.Id)).OrderByDescending(g => g.Size))
            {
                var order = orders.FirstOrDefault(o => o.groupId == group.Id);
                if (order != null)
                    targets.Add(For(order, sail));
            }
            return targets.HasAny;
        }

        // What one group orders for one of its sails.
        private static StandingOrderTargets For(StandingOrderGroupSaveData order, StandingOrderSail sail)
        {
            var targets = Fitting(order.shared, sail.SheetKind);
            var own = order.sails.FirstOrDefault(s => s.sailIdentifier == sail.Id);
            targets.Add(own != null ? Fitting(own, sail.SheetKind) : Agreed(order.sails, sail.SheetKind));
            return targets;
        }

        // The saved settings a sail with these sheets can take.
        private static StandingOrderTargets Fitting(StandingOrderSailSaveData saved, string kind)
        {
            var targets = StandingOrderTargets.FromSaveData(saved);
            if (kind == null)
                return targets;
            if (kind != StandingOrderSail.OneSheet)
                targets.HasSimpleSheet = targets.HasPitch = targets.HasEase = targets.HasDipSide = false;
            if (kind == StandingOrderSail.OneSheet || saved?.sheetKind != null && saved.sheetKind != kind)
                targets.HasPortSheet = targets.HasStarboardSheet = false;
            return targets;
        }

        // For a sail that joined after the others were given settings of their own: what all of those with the same sheets
        // agree on, or with no such sail the halyard if they all have the same. What only some have is meant for those.
        private static StandingOrderTargets Agreed(List<StandingOrderSailSaveData> sails, string kind)
        {
            var alike = sails.Where(s => kind != null && s.sheetKind == kind).ToList();
            return alike.Count > 0 ? SharedBy(alike.Select(StandingOrderTargets.FromSaveData))
                : HalyardOnly(SharedBy(sails.Select(StandingOrderTargets.FromSaveData)));
        }

        // ------------------------------------------------------------------ a group's orders

        /// <summary>
        /// The group's own orders for the state: <paramref name="shared"/> by all its sails, and each sail's own where they
        /// differ. False when it has none.
        /// </summary>
        public bool TryGetGroup(StandingOrderWindState state, string groupId, out StandingOrderSailSaveData shared,
                                out IReadOnlyList<StandingOrderSailSaveData> own)
        {
            var order = Condition(state, create: false)?.groups?.FirstOrDefault(o => o.groupId == groupId);
            shared = order?.shared;
            own = (IReadOnlyList<StandingOrderSailSaveData>)order?.sails ?? Array.Empty<StandingOrderSailSaveData>();
            return order != null;
        }

        /// <summary>Adds settings to the group's orders, the same for all its sails.</summary>
        /// <param name="sheetKind">The sheets that port and starboard sheet settings are for.</param>
        public void Set(StandingOrderWindState state, string groupId, StandingOrderTargets settings, string sheetKind = null)
        {
            if (settings == null || !settings.HasAny)
                return;
            var order = Order(state, groupId);
            if (order == null)
                return;
            AddShared(order, settings, sheetKind);
            bool sheets = settings.HasPortSheet || settings.HasStarboardSheet;
            foreach (var own in order.sails)
            {
                var taken = settings;
                if (sheets && sheetKind != null && own.sheetKind != null && own.sheetKind != sheetKind)
                {
                    taken = settings.Clone();
                    taken.HasPortSheet = taken.HasStarboardSheet = false;
                }
                StandingOrderTargets.FromSaveData(own).Except(taken).ApplyTo(own);
            }
            DropIdle(order);
        }

        /// <summary>
        /// Gives sails of the group settings of their own ("As Now"); null settings leave a sail with the orders it had from
        /// the group. What they all have alike becomes the group's. Sails not among <paramref name="members"/> are forgotten.
        /// </summary>
        public void SetEach(StandingOrderWindState state, string groupId,
                            IEnumerable<KeyValuePair<StandingOrderSail, StandingOrderTargets>> members)
        {
            var order = Order(state, groupId);
            if (order == null)
                return;
            var sails = new List<StandingOrderSailSaveData>();
            foreach (var member in members)
            {
                string kind = member.Key.SheetKind ?? order.sails.FirstOrDefault(s => s.sailIdentifier == member.Key.Id)?.sheetKind;
                var targets = For(order, new StandingOrderSail(member.Key.Id, kind));
                targets.Add(member.Value);
                sails.Add(Saved(targets, member.Key.Id, kind));
            }
            order.shared = null;
            order.sails = sails;
            var shared = SharedByKind(sails);
            if (shared.HasAny)
            {
                AddShared(order, shared, sails.Select(s => s.sheetKind).FirstOrDefault(k => k != null));
                foreach (var own in sails)
                    StandingOrderTargets.FromSaveData(own).Except(shared).ApplyTo(own);
            }
            DropIdle(order);
            Prune(Condition(state, create: false));
        }

        /// <summary>The group's orders for the state go.</summary>
        public void Clear(StandingOrderWindState state, string groupId)
        {
            var condition = Condition(state, create: false);
            condition?.groups?.RemoveAll(o => o.groupId == groupId);
            Prune(condition);
        }

        /// <summary>The group is gone, and with it all its orders.</summary>
        public void ClearGroup(string groupId)
        {
            foreach (var condition in Conditions())
            {
                condition.groups?.RemoveAll(o => o.groupId == groupId);
                Prune(condition);
            }
        }

        /// <summary>
        /// A sail leaves the group. The group keeps its orders: when this was the last sail listed with its own, they
        /// become the group's, for the sails that take its place.
        /// </summary>
        public void RemoveSail(string groupId, string sailId)
        {
            foreach (var condition in Conditions())
            {
                var order = condition.groups?.FirstOrDefault(o => o.groupId == groupId);
                var own = order?.sails.FirstOrDefault(s => s.sailIdentifier == sailId);
                if (own == null)
                    continue;
                order.sails.Remove(own);
                if (order.sails.Count == 0)
                    AddShared(order, StandingOrderTargets.FromSaveData(own), own.sheetKind);
                DropIdle(order);
                Prune(condition);
            }
        }

        private static void AddShared(StandingOrderGroupSaveData order, StandingOrderTargets settings, string sheetKind)
        {
            if (!settings.HasAny)
                return;
            var shared = StandingOrderTargets.FromSaveData(order.shared);
            shared.Add(settings);
            order.shared = Saved(shared, null, settings.HasPortSheet || settings.HasStarboardSheet ? sheetKind : order.shared?.sheetKind);
        }

        // With no sail left that has settings of its own, there are only the group's.
        private static void DropIdle(StandingOrderGroupSaveData order)
        {
            if (order.sails.All(s => !StandingOrderTargets.FromSaveData(s).HasAny))
                order.sails.Clear();
        }

        private static StandingOrderSailSaveData Saved(StandingOrderTargets targets, string sailId, string kind)
        {
            var saved = new StandingOrderSailSaveData { sailIdentifier = sailId, sheetKind = kind };
            targets.ApplyTo(saved);
            return saved;
        }

        private static StandingOrderTargets HalyardOnly(StandingOrderTargets t) =>
            new StandingOrderTargets { HasHalyard = t.HasHalyard, Halyard = t.Halyard };

        // The settings every one of them has, with the same values; empty when one has none.
        private static StandingOrderTargets SharedBy(IEnumerable<StandingOrderTargets> sails)
        {
            StandingOrderTargets shared = null;
            foreach (var targets in sails)
                shared = shared == null ? targets : shared.SharedWith(targets);
            return shared ?? new StandingOrderTargets();
        }

        // The same, but sails with different sheets (or sheets not known) share no more than the halyard, whatever their numbers.
        private static StandingOrderTargets SharedByKind(List<StandingOrderSailSaveData> sails)
        {
            var shared = SharedBy(sails.Select(StandingOrderTargets.FromSaveData));
            return sails.Select(s => s.sheetKind).Distinct().Count() > 1 ? HalyardOnly(shared) : shared;
        }

        // ------------------------------------------------------------------ triggers' operations and alarms

        /// <summary>The operations a trigger also starts (docs/CrewApi.md, First officer: operations).</summary>
        public IReadOnlyList<string> OperationsFor(StandingOrderWindState state) =>
            (IReadOnlyList<string>)Condition(state, create: false)?.operations ?? Array.Empty<string>();

        /// <summary>Attaches an operation to a trigger, or takes it off.</summary>
        public void SetOperation(StandingOrderWindState state, string operationId, bool on)
        {
            if (string.IsNullOrEmpty(operationId))
                return;
            var condition = Condition(state, create: on);
            if (condition == null)
                return;
            if (on)
            {
                if (condition.operations == null) condition.operations = new List<string>();
                if (!condition.operations.Contains(operationId)) condition.operations.Add(operationId);
            }
            else
            {
                condition.operations?.Remove(operationId);
                if (condition.operations != null && condition.operations.Count == 0) condition.operations = null;
                Prune(condition);
            }
        }

        /// <summary>Whether a heel trigger also rings the bell and wakes the Captain.</summary>
        public bool WakesCaptain(StandingOrderWindState state) =>
            StandingOrderStates.IsHeelTrigger(state) && (Condition(state, create: false)?.wakeCaptain ?? false);

        public void SetWakesCaptain(StandingOrderWindState state, bool on)
        {
            if (!StandingOrderStates.IsHeelTrigger(state))
                return;
            var condition = Condition(state, create: on);
            if (condition == null)
                return;
            condition.wakeCaptain = on;
            if (!on)
                Prune(condition);
        }

        // ------------------------------------------------------------------ port to starboard

        /// <summary>Copies each port state's orders to its mirror image (a whole tack to the opposite tack), swapping two-sheet sails' sheets.</summary>
        public void MirrorPortToStarboard()
        {
            foreach (var portState in StandingOrderStates.PortStates)
                if (StandingOrderStates.TryGetMirroredStarboardState(portState, out var starboardState))
                    Mirror(portState, starboardState);
        }

        private void Mirror(StandingOrderWindState sourceState, StandingOrderWindState targetState)
        {
            var source = Condition(sourceState, create: false)?.groups;
            var target = Condition(targetState, create: true);
            if (target == null)
                return;
            target.groups = source?.Select(o => new StandingOrderGroupSaveData
            {
                groupId = o.groupId,
                shared = o.shared == null ? null : Mirrored(o.shared),
                sails = o.sails.Select(Mirrored).ToList()
            }).ToList();
            Prune(target);
        }

        // Only a two-sheet sail has port and starboard sheets saved, so swapping them leaves the others alone.
        private static StandingOrderSailSaveData Mirrored(StandingOrderSailSaveData saved) =>
            Saved(StandingOrderTargets.FromSaveData(saved).Mirrored(twoSheets: true), saved.sailIdentifier, saved.sheetKind);

        // ------------------------------------------------------------------ the record

        private IEnumerable<IStandingOrderGroup> Groups() =>
            (_groups?.Invoke() ?? Enumerable.Empty<IStandingOrderGroup>()).Where(g => g != null && g.Id != AllSailsId);

        private List<StandingOrderConditionSaveData> Conditions() =>
            Record()?.Where(c => c != null).ToList() ?? new List<StandingOrderConditionSaveData>();

        // The vessel's conditions, with an older save's orders sorted into groups as soon as her sails are known.
        private List<StandingOrderConditionSaveData> Record()
        {
            var orders = _orders();
            if (orders == null)
                return null;
            bool old = false;
            foreach (var condition in orders)
                old |= condition?.sails != null && condition.sails.Count > 0;
            if (!old)
                return orders;
            var aboard = _aboard?.Invoke()?.Where(s => !string.IsNullOrEmpty(s.Id)).ToList();
            if (aboard != null && aboard.Count > 0)
            {
                foreach (var condition in orders.Where(c => c?.sails != null && c.sails.Count > 0))
                    SortIntoGroups(condition, aboard);
                orders.RemoveAll(c => c != null && IsEmpty(c));
            }
            return orders;
        }

        /// <summary>
        /// Orders by sail become orders by group, every sail keeping exactly the orders it had. What all her sails share goes
        /// to "All Sails"; what the sails of a group share goes to that group; what is left is a sail's own in the smallest
        /// group it is in.
        /// </summary>
        private void SortIntoGroups(StandingOrderConditionSaveData condition, List<StandingOrderSail> aboard)
        {
            var kinds = new Dictionary<string, string>();
            foreach (var sail in aboard)
                kinds[sail.Id] = sail.SheetKind;
            var saved = new Dictionary<string, StandingOrderTargets>();
            foreach (var sail in condition.sails)
            {
                if (sail == null || string.IsNullOrEmpty(sail.sailIdentifier))
                    continue;
                var targets = StandingOrderTargets.FromSaveData(sail);
                saved[sail.sailIdentifier] = targets;
                if (!kinds.ContainsKey(sail.sailIdentifier)) // not aboard now
                    kinds[sail.sailIdentifier] = targets.HasSimpleSheet || targets.HasPitch || targets.HasEase || targets.HasDipSide
                        ? StandingOrderSail.OneSheet : null;
            }
            condition.sails.Clear();
            if (saved.Values.All(t => !t.HasAny))
                return;

            var left = new Dictionary<string, StandingOrderTargets>();
            foreach (var id in kinds.Keys)
                left[id] = saved.TryGetValue(id, out var targets) ? targets : new StandingOrderTargets();
            if (condition.groups == null)
                condition.groups = new List<StandingOrderGroupSaveData>();

            Share(AllSailsId, kinds.Keys.ToList());
            var uncovered = left.ToDictionary(kv => kv.Key, kv => kv.Value);
            var groups = Groups().Select(g => new { g.Id, g.Size, Members = kinds.Keys.Where(g.HasMember).ToList() })
                .Where(g => g.Members.Count > 0).ToList();
            foreach (var group in groups)
            {
                // From what "All Sails" left, not what the groups before did: each group shows all its sails share.
                var shared = Share(group.Id, group.Members);
                foreach (var id in group.Members)
                    uncovered[id] = uncovered[id].Except(shared);
            }

            foreach (var id in kinds.Keys.Where(i => uncovered[i].HasAny))
            {
                var home = groups.Where(g => g.Members.Contains(id)).OrderBy(g => g.Size).FirstOrDefault();
                var order = OrderIn(condition, home?.Id ?? AllSailsId);
                // Every sail of the group is listed, so that none takes up another's.
                if (order.sails.Count == 0)
                    order.sails.AddRange((home?.Members ?? kinds.Keys.ToList()).Select(m => Saved(new StandingOrderTargets(), m, kinds[m])));
                uncovered[id].ApplyTo(order.sails.First(s => s.sailIdentifier == id));
            }

            StandingOrderTargets Share(string groupId, List<string> members)
            {
                var shared = SharedByKind(members.Select(id => Saved(left[id], id, kinds[id])).ToList());
                if (!shared.HasAny)
                    return shared;
                AddShared(OrderIn(condition, groupId), shared, members.Select(id => kinds[id]).FirstOrDefault(k => k != null));
                if (groupId == AllSailsId)
                    foreach (var id in members)
                        left[id] = left[id].Except(shared);
                return shared;
            }
        }

        private StandingOrderGroupSaveData Order(StandingOrderWindState state, string groupId)
        {
            var condition = string.IsNullOrEmpty(groupId) ? null : Condition(state, create: true);
            return condition == null ? null : OrderIn(condition, groupId);
        }

        private static StandingOrderGroupSaveData OrderIn(StandingOrderConditionSaveData condition, string groupId)
        {
            if (condition.groups == null)
                condition.groups = new List<StandingOrderGroupSaveData>();
            var order = condition.groups.FirstOrDefault(o => o.groupId == groupId);
            if (order == null)
                condition.groups.Add(order = new StandingOrderGroupSaveData { groupId = groupId });
            return order;
        }

        private StandingOrderConditionSaveData Condition(StandingOrderWindState state, bool create)
        {
            var orders = state == StandingOrderWindState.None ? null : Record();
            if (orders == null)
                return null;
            // A mod's trigger is saved by its id, not this session's number for it.
            string trigger = StandingOrderTriggers.IsModState(state) ? (_triggers ?? StandingOrderTriggers.Current)?.IdOf(state) : null;
            if (StandingOrderTriggers.IsModState(state) && trigger == null)
                return null;
            var condition = trigger != null
                ? orders.FirstOrDefault(c => c != null && c.trigger == trigger)
                : orders.FirstOrDefault(c => c != null && c.trigger == null && c.windState == state);
            if (condition == null && create)
                orders.Add(condition = trigger != null
                    ? new StandingOrderConditionSaveData { windState = StandingOrderWindState.None, trigger = trigger }
                    : new StandingOrderConditionSaveData { windState = state });
            if (condition?.groups != null)
            {
                condition.groups.RemoveAll(o => o == null);
                foreach (var order in condition.groups)
                    if (order.sails == null)
                        order.sails = new List<StandingOrderSailSaveData>();
            }
            return condition;
        }

        private static bool IsEmpty(StandingOrderConditionSaveData condition) =>
            (condition.sails == null || condition.sails.Count == 0)
            && (condition.groups == null || condition.groups.Count == 0)
            && (condition.operations == null || condition.operations.Count == 0)
            && !condition.wakeCaptain;

        private void Prune(StandingOrderConditionSaveData condition)
        {
            if (condition == null)
                return;
            condition.groups?.RemoveAll(o => o.sails.Count == 0 && !StandingOrderTargets.FromSaveData(o.shared).HasAny);
            if (condition.groups?.Count == 0)
                condition.groups = null;
            if (IsEmpty(condition))
                _orders()?.Remove(condition);
        }
    }
}
