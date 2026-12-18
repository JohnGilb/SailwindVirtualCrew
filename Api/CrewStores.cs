using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew.Api
{
    /// <summary>What the crew would do with an item (<see cref="CrewStores.AddVeto"/>).</summary>
    public enum StoreUse
    {
        /// <summary>Serve it to the Captain to drink: water, spirits.</summary>
        Drink = 0,
        /// <summary>Serve it to the Captain to eat.</summary>
        Eat = 1,
        /// <summary>Put it in the kettle or the pot: water, tea, coffee, food.</summary>
        Cook = 2,
        /// <summary>Feed the stove with it.</summary>
        Burn = 3,
        /// <summary>Fill a lantern with it: oil, candles.</summary>
        Light = 4,
    }

    /// <summary>
    /// Goods kept so that one item holds several, or hangs somewhere (docs/CrewApi.md, Stores, trade and hiring): a bundle
    /// of firewood, a string of sausages, a clothes line. The crew use them a piece at a time. When several sources handle
    /// one item (a bundle on a clothes line), the one that counts most is used.
    /// </summary>
    public interface IPieceSource
    {
        /// <summary>The mod's id, a dot and a name: "bundleup.bundles".</summary>
        string Id { get; }

        /// <summary>Is this item kept in this way now? When no source handles it, it is one ordinary thing.</summary>
        /// <remarks>Asked of every candidate in a scan of the ship's goods: a component lookup, no more.</remarks>
        bool Handles(ShipItem item);

        /// <summary>How many it counts as in the ship's stores.</summary>
        int Count(ShipItem item);

        /// <summary>How many of those the crew may take now. 0: leave it alone (held by someone, can't be split).</summary>
        int Usable(ShipItem item);

        /// <summary>
        /// One piece to carry off, of the same item type: a new single item, sold and registered to save, or the item itself let go of what it
        /// hangs on. Null: couldn't. <paramref name="place"/> is the source's own note of where it came from, handed back
        /// to <see cref="PutBack"/>.
        /// </summary>
        ShipItem Take(ShipItem item, out object place);

        /// <summary>Puts an unused piece back. False: it can't go there now, and stays where it lies.</summary>
        bool PutBack(ShipItem piece, object place);

        /// <summary>A piece it still <see cref="Handles"/> is about to be used up: make it an ordinary single item.</summary>
        void Use(ShipItem piece);
    }

    /// <summary>Food worth, as the game counts it: a piece's energy, protein and vitamins.</summary>
    public struct FoodValue
    {
        public float Energy, Protein, Vitamins;
        public FoodValue(float energy, float protein, float vitamins) { Energy = energy; Protein = protein; Vitamins = vitamins; }
    }

    /// <summary>
    /// Food that isn't the game's own <c>ShipItemFood</c>, so the steward serves it and it counts in the ship's food.
    /// Food that is a <c>ShipItemFood</c> needs none of this.
    /// </summary>
    public abstract class FoodKind
    {
        /// <summary>The mod's id, a dot and a name: "cook.pies".</summary>
        public abstract string Id { get; }
        /// <summary>Is this one of them, and fit to eat? Whether it is ours, aboard and free is checked for you.</summary>
        /// <remarks>Asked of every item aboard when the steward looks for food: a type or component check.</remarks>
        public abstract bool Matches(ShipItem item);
        /// <summary>What eating it gives.</summary>
        public abstract FoodValue ValueOf(ShipItem item);
        /// <summary>The Captain eats it: feed them, and use the item up.</summary>
        public abstract void Eat(ShipItem item);
    }

    /// <summary>Something the quartermaster keeps a number of and buys back at a resupply: "keep 60 shot".</summary>
    public sealed class StockKind
    {
        /// <summary>The mod's id, a dot and a name: "dw.shot". The player's amount is saved by it.</summary>
        public string Id;
        /// <summary>For the policies and "I've no room for ...": "Round shot".</summary>
        public string DisplayName;
        /// <summary>Is this one? Asked of items aboard, and of the prefabs a port sells (crates' contents too).</summary>
        public Func<ShipItem, bool> Matches;
        /// <summary>The amounts the player can choose, from 0 (off) up. Null: 0, 10, 20, 30, 50, 100.</summary>
        public int[] Choices;
        /// <summary>The amount before the player chooses one. 0, the default, keeps none.</summary>
        public int Default;

        private static readonly int[] UsualChoices = { 0, 10, 20, 30, 50, 100 };
        internal IReadOnlyList<int> Amounts => Choices != null && Choices.Length > 0 ? Choices : UsualChoices;
    }

    /// <summary>
    /// The ship's stores, for other mods (docs/CrewApi.md, Stores, trade and hiring): goods kept in pieces, food of their
    /// own, things for the quartermaster to keep in stock, and what the crew must leave alone.
    /// </summary>
    public static class CrewStores
    {
        private static readonly HookList<IPieceSource> Sources = new HookList<IPieceSource>(ApiHost.ReportFailure);
        private static readonly HookList<Func<ShipItem, StoreUse, bool>> Vetoes = new HookList<Func<ShipItem, StoreUse, bool>>(ApiHost.ReportFailure);
        private static readonly HookList<FoodKind> FoodKinds = new HookList<FoodKind>(ApiHost.ReportFailure);
        private static readonly HookList<StockKind> Stock = new HookList<StockKind>(ApiHost.ReportFailure);
        private static readonly Dictionary<IPieceSource, string> Replaced = new Dictionary<IPieceSource, string>();

        /// <summary>
        /// Adds goods kept in pieces. <paramref name="replacesMod"/> is the GUID of the plugin whose goods these are, if
        /// Virtual Crew has a source of its own for it (Dizzy Bundle Up, Dizzy Clothesline): ours then stands aside.
        /// Throws for a bad or taken id.
        /// </summary>
        public static void Register(IPieceSource source, string replacesMod = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            Sources.Add(source.Id, source);
            if (replacesMod != null)
                Replaced[source] = replacesMod;
        }

        public static bool Unregister(IPieceSource source)
        {
            if (source != null)
                Replaced.Remove(source);
            return Sources.Remove(source);
        }

        /// <summary>Adds food the steward may serve. Throws for a bad or taken id.</summary>
        public static void Register(FoodKind food)
        {
            if (food == null) throw new ArgumentNullException(nameof(food));
            FoodKinds.Add(food.Id, food);
        }

        public static bool Unregister(FoodKind food) => FoodKinds.Remove(food);

        /// <summary>
        /// Adds something for the quartermaster to keep in stock: a row in their policies, counted aboard, and bought at a
        /// resupply where the port sells it. Throws for a bad or taken id.
        /// </summary>
        public static void Register(StockKind kind)
        {
            if (kind == null) throw new ArgumentNullException(nameof(kind));
            if (string.IsNullOrEmpty(kind.DisplayName)) throw new ArgumentException("give it a display name", nameof(kind));
            if (kind.Matches == null) throw new ArgumentException("say which items it is (Matches)", nameof(kind));
            Stock.Add(kind.Id, kind);
        }

        public static bool Unregister(StockKind kind) => Stock.Remove(kind);

        /// <summary>
        /// Keeps the crew's hands off some items: <paramref name="mayUse"/> returns false for one they must leave alone.
        /// Any mod's "no" is enough, and none can allow what Virtual Crew itself refuses. Dispose the result to lift it.
        /// </summary>
        /// <remarks>Asked of every candidate when the crew look for water, food, firewood or fuel: keep it cheap.</remarks>
        public static IDisposable AddVeto(string id, Func<ShipItem, StoreUse, bool> mayUse) => Vetoes.Add(id, mayUse);

        /// <summary>
        /// How many the quartermaster is to keep of a <see cref="StockKind"/>: the player's choice, or its default.
        /// </summary>
        public static int AmountToKeep(StockKind kind) => kind == null ? 0
            : VirtualCrewManager.Instance?.Settings.Quartermaster.ModAmount(kind.Id, kind.Default) ?? kind.Default;

        // ------------------------------------------------------------------ the crew's side

        internal static bool MayUse(ShipItem item, StoreUse use) => Vetoes.All(v => v(item, use));

        /// <summary>The mods' sources that handle this item; null when none are registered.</summary>
        internal static List<IPieceSource> SourcesOf(ShipItem item) =>
            Sources.Count == 0 ? null : Sources.Live.Where(s => Sources.Ask(s, x => x.Handles(item), false)).ToList();

        internal static TResult Ask<TResult>(IPieceSource source, Func<IPieceSource, TResult> ask, TResult otherwise, bool evenIfOff = false) =>
            Sources.Ask(source, ask, otherwise, evenIfOff);

        /// <summary>A mod handles this plugin's goods itself now.</summary>
        internal static bool IsReplaced(string pluginGuid) => Replaced.ContainsValue(pluginGuid);

        internal static IReadOnlyList<StockKind> StockKinds => Stock.Live;

        internal static bool IsStock(StockKind kind, ShipItem item) => Stock.Ask(kind, k => k.Matches(item), false);

        internal static void SetAmount(StockKind kind, int amount) =>
            VirtualCrewManager.Instance.Settings.Quartermaster.SetModAmount(kind.Id, amount);

        internal static bool HasFoodKinds => FoodKinds.Count > 0;

        internal static FoodKind FoodKindOf(ShipItem item) =>
            !item || item is ShipItemFood ? null : FoodKinds.Live.FirstOrDefault(f => FoodKinds.Ask(f, x => x.Matches(item), false));

        internal static FoodValue ValueOf(FoodKind kind, ShipItem item) => FoodKinds.Ask(kind, k => k.ValueOf(item), default(FoodValue));

        /// <summary>The Captain eats it: the game's food as the game has it, a mod's as the mod does.</summary>
        internal static void EatByCaptain(ShipItem food)
        {
            if (PlayerNeeds.instance != null)
                PlayerNeeds.instance.eatCooldown = 0f;
            StoredGoods.MakeSingle(food);
            if (food is ShipItemFood own)
            {
                own.EatFood();
                return;
            }
            var kind = FoodKindOf(food);
            if (kind != null)
                FoodKinds.Ask(kind, k => { k.Eat(food); return true; }, false);
        }

        /// <summary>Mods' food the steward can reach: ours, free, aboard, loose or in an opened crate.</summary>
        internal static IEnumerable<KeyValuePair<ShipItem, FoodValue>> ModFood()
        {
            if (!HasFoodKinds)
                yield break;
            foreach (var item in UnityEngine.Object.FindObjectsOfType<ShipItem>())
            {
                if (item is ShipItemFood || !SuppliesSurvey.IsOurs(item))
                    continue;
                var kind = FoodKindOf(item);
                if (kind != null && StoredGoods.Pieces(item) > 0 && MayUse(item, StoreUse.Eat))
                    yield return new KeyValuePair<ShipItem, FoodValue>(item, ValueOf(kind, item));
            }
        }

        internal static void NewGame()
        {
            Sources.Reset();
            Vetoes.Reset();
            FoodKinds.Reset();
            Stock.Reset();
        }
    }
}
