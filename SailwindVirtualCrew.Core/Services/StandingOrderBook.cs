using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A sail as standing orders see it: its identifier and what sheets it has.</summary>
    public struct StandingOrderSail
    {
        public StandingOrderSail(string id, string sheetKind, bool twoSheets)
        {
            Id = id;
            SheetKind = sheetKind;
            TwoSheets = twoSheets;
        }

        /// <summary>The sail's default identifier (mast and sail name).</summary>
        public string Id { get; }
        /// <summary>Sails with the same non-null kind take the same sheet orders (one sheet; two sheets of one rig).</summary>
        public string SheetKind { get; }
        /// <summary>Port and starboard sheets, which swap when an order is mirrored to the other tack.</summary>
        public bool TwoSheets { get; }
    }

    /// <summary>
    /// The current vessel's standing orders (architecture step 6): for each wind state or trigger, the targets of
    /// each sail, kept in the vessel's save record. Empty conditions are dropped, so the save holds only orders.
    /// </summary>
    public sealed class StandingOrderBook
    {
        private readonly Func<List<StandingOrderConditionSaveData>> _orders;
        private readonly StandingOrderTriggers _triggers;

        /// <param name="orders">The current vessel's list of conditions (created if missing), or null with no vessel.</param>
        /// <param name="triggers">Mods' triggers, whose orders are kept by id; null: the running core's.</param>
        public StandingOrderBook(Func<List<StandingOrderConditionSaveData>> orders, StandingOrderTriggers triggers = null)
        {
            _orders = orders ?? throw new ArgumentNullException(nameof(orders));
            _triggers = triggers;
        }

        public bool TryGet(StandingOrderWindState state, string sailId, out StandingOrderTargets targets)
        {
            targets = null;
            if (state == StandingOrderWindState.None || string.IsNullOrEmpty(sailId))
                return false;
            var saved = Condition(state, create: false)?.sails?.FirstOrDefault(s => s.sailIdentifier == sailId);
            if (saved == null)
                return false;
            targets = StandingOrderTargets.FromSaveData(saved);
            return targets.HasAny;
        }

        /// <summary>The sail's targets for the state, or empty ones to fill in.</summary>
        public StandingOrderTargets GetOrNew(StandingOrderWindState state, string sailId) =>
            TryGet(state, sailId, out var existing) ? existing : new StandingOrderTargets();

        public void Save(StandingOrderWindState state, string sailId, StandingOrderTargets targets)
        {
            if (state == StandingOrderWindState.None || string.IsNullOrEmpty(sailId) || targets == null)
                return;
            var condition = Condition(state, create: true);
            if (condition == null)
                return;
            var saved = condition.sails.FirstOrDefault(s => s.sailIdentifier == sailId);
            if (saved == null)
                condition.sails.Add(saved = new StandingOrderSailSaveData { sailIdentifier = sailId });
            targets.ApplyTo(saved);
        }

        public void Clear(StandingOrderWindState state, string sailId)
        {
            if (state == StandingOrderWindState.None || string.IsNullOrEmpty(sailId))
                return;
            var condition = Condition(state, create: false);
            if (condition?.sails == null)
                return;
            condition.sails.RemoveAll(s => s.sailIdentifier == sailId);
            Prune(condition);
        }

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

        /// <summary>A sail leaves the vessel's groups: every order for it goes.</summary>
        public void ClearSail(string sailId)
        {
            var orders = _orders();
            if (orders == null || string.IsNullOrEmpty(sailId))
                return;
            foreach (var condition in orders.ToList())
            {
                if (condition?.sails == null)
                    continue;
                condition.sails.RemoveAll(s => s.sailIdentifier == sailId);
                Prune(condition);
            }
        }

        /// <summary>
        /// A sail joins a group: for each state, it takes the settings that all the other members with the same sheets
        /// share, or with no such member the halyard if every member has the same. An order only some of them have is
        /// meant for those sails, not for the group. Its own orders stay where the group shares nothing.
        /// </summary>
        public void Inherit(StandingOrderSail added, IEnumerable<StandingOrderSail> groupMembers)
        {
            var orders = _orders();
            if (orders == null || string.IsNullOrEmpty(added.Id))
                return;
            var others = groupMembers.Where(m => m.Id != added.Id).ToList();
            var sameSheets = others.Where(m => m.SheetKind != null && m.SheetKind == added.SheetKind).ToList();
            foreach (var condition in orders.ToList())
            {
                if (condition == null || condition.windState == StandingOrderWindState.None)
                    continue;
                var shared = SharedBy(condition.windState, sameSheets.Count > 0 ? sameSheets : others);
                if (sameSheets.Count == 0)
                    shared = new StandingOrderTargets { HasHalyard = shared.HasHalyard, Halyard = shared.Halyard };
                if (!shared.HasAny)
                    continue;
                var targets = GetOrNew(condition.windState, added.Id);
                targets.Add(shared);
                Save(condition.windState, added.Id, targets);
            }
        }

        // The settings every one of the sails has for the state, with the same values; empty when one has no orders.
        private StandingOrderTargets SharedBy(StandingOrderWindState state, List<StandingOrderSail> sails)
        {
            StandingOrderTargets shared = null;
            foreach (var sail in sails)
            {
                if (!TryGet(state, sail.Id, out var targets))
                    return new StandingOrderTargets();
                shared = shared == null ? targets : shared.SharedWith(targets);
            }
            return shared ?? new StandingOrderTargets();
        }

        /// <summary>Copies each port state's orders to its mirror image (a whole tack to the opposite tack), swapping two-sheet sails' sheets.</summary>
        /// <param name="twoSheets">Whether the sail with this identifier has port and starboard sheets.</param>
        public void MirrorPortToStarboard(Func<string, bool> twoSheets)
        {
            foreach (var portState in StandingOrderStates.PortStates)
                if (StandingOrderStates.TryGetMirroredStarboardState(portState, out var starboardState))
                    Mirror(portState, starboardState, twoSheets);
        }

        private void Mirror(StandingOrderWindState sourceState, StandingOrderWindState targetState, Func<string, bool> twoSheets)
        {
            if (_orders() == null)
                return;
            var source = Condition(sourceState, create: false);
            var target = Condition(targetState, create: true);
            target.sails.Clear();
            if (source?.sails != null)
                foreach (var sourceSail in source.sails)
                {
                    if (sourceSail == null || string.IsNullOrEmpty(sourceSail.sailIdentifier))
                        continue;
                    var mirrored = StandingOrderTargets.FromSaveData(sourceSail).Mirrored(twoSheets(sourceSail.sailIdentifier));
                    var saved = new StandingOrderSailSaveData { sailIdentifier = sourceSail.sailIdentifier };
                    mirrored.ApplyTo(saved);
                    target.sails.Add(saved);
                }
            Prune(target);
        }

        private StandingOrderConditionSaveData Condition(StandingOrderWindState state, bool create)
        {
            var orders = _orders();
            if (orders == null || state == StandingOrderWindState.None)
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
            if (condition != null && condition.sails == null)
                condition.sails = new List<StandingOrderSailSaveData>();
            return condition;
        }

        private void Prune(StandingOrderConditionSaveData condition)
        {
            if (condition != null && (condition.sails == null || condition.sails.Count == 0)
                && (condition.operations == null || condition.operations.Count == 0)
                && !condition.wakeCaptain)
                _orders()?.Remove(condition);
        }
    }
}
