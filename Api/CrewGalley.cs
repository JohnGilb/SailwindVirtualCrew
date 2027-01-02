using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Api
{
    /// <summary>
    /// Something the player can order from the steward (docs/CrewApi.md, Stores, trade and hiring): a row in the
    /// "refreshments" conversation, and the work it takes.
    /// </summary>
    public abstract class GalleyRecipe
    {
        /// <summary>The mod's id, a dot and a name: "cook.grog".</summary>
        public abstract string Id { get; }
        /// <summary>In lower case, as the steward says it: "grog".</summary>
        public abstract string DisplayName { get; }
        /// <summary>Why it can't be made now, in a few words ("no limes"), or null.</summary>
        /// <remarks>Asked when the conversation opens and when the player orders: it may search the ship.</remarks>
        public virtual string WhyNot() => null;
        /// <summary>The work, new for each order. Usually a <see cref="StewardTask"/>.</summary>
        public abstract CrewTask Make();
    }

    /// <summary>
    /// A <see cref="StationTask"/> for the steward. To serve what was made, end with a stage whose MoveTo is
    /// <see cref="CrewStationRef.Captain"/>, and give the Captain its effect in that stage's action.
    /// </summary>
    public abstract class StewardTask : StationTask
    {
        protected StewardTask(CrewStationRef station) : base(station) { }

        public override int Priority => CrewPriorities.Idle;

        public override bool CanBeDoneBy(ICrewMember member) => member is Crewman c && c.Role == ShipRole.Steward;
    }

    /// <summary>The galley, for other mods.</summary>
    public static class CrewGalley
    {
        private static readonly HookList<GalleyRecipe> Recipes = new HookList<GalleyRecipe>(ApiHost.ReportFailure);
        private static readonly Dictionary<GalleyRecipe, CrewTask> Orders = new Dictionary<GalleyRecipe, CrewTask>();

        /// <summary>Adds a recipe to what the steward offers. Throws for a bad or taken id.</summary>
        public static void Register(GalleyRecipe recipe)
        {
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));
            if (string.IsNullOrEmpty(recipe.DisplayName)) throw new ArgumentException("give the recipe a display name", nameof(recipe));
            Recipes.Add(recipe.Id, recipe);
        }

        public static bool Unregister(GalleyRecipe recipe)
        {
            if (recipe != null)
                Orders.Remove(recipe);
            return Recipes.Remove(recipe);
        }

        /// <summary>
        /// Orders a recipe as the player would, without the conversation. Null: the steward is on it (or will be). Else why
        /// not: the recipe's own reason, "already on it", "no steward" or "not aboard".
        /// </summary>
        /// <remarks>Cost: moderate, and whatever the recipe's WhyNot costs. When something is ordered, not to poll.</remarks>
        public static string Order(GalleyRecipe recipe)
        {
            if (recipe == null) throw new ArgumentNullException(nameof(recipe));
            return StewardOrderDialog.MissingText(Start(recipe));
        }

        // ------------------------------------------------------------------ the crew's side

        internal static List<GalleyRecipe> All => Recipes.Live;

        /// <summary>What it lacks now: a word the steward's lines know, or the recipe's own reason; null if it can be made.</summary>
        internal static string Survey(GalleyRecipe recipe)
        {
            if (Orders.TryGetValue(recipe, out var last) && last.Status != CrewTaskStatus.Finished)
                return "busy";
            string why = Galley.CanServe();
            if (why != null)
                return why;
            why = Recipes.Ask(recipe, r => r.WhyNot(), "it can't be made");
            return string.IsNullOrEmpty(why) ? null : why;
        }

        internal static string Start(GalleyRecipe recipe)
        {
            string missing = Survey(recipe);
            if (missing != null)
                return missing;
            var task = Recipes.Ask(recipe, r => r.Make(), null);
            if (task == null)
                return "it can't be made";
            Orders[recipe] = VirtualCrewApi.Tasks.Submit(task, recipe.Id.Substring(0, recipe.Id.IndexOf('.')));
            CrewDebugLog.Info("Galley", "ordered " + recipe.Id);
            return null;
        }

        internal static string NameOf(GalleyRecipe recipe) => Recipes.Ask(recipe, r => r.DisplayName, null) ?? recipe.GetType().Name;

        internal static void NewGame()
        {
            Recipes.Reset();
            Orders.Clear();
        }
    }

    /// <summary>A new game or load: hooks that threw get another chance.</summary>
    internal static class ApiHooks
    {
        internal static void NewGame()
        {
            CrewStores.NewGame();
            CrewTrade.NewGame();
            CrewUpkeep.NewGame();
            CrewSails.NewGame();
            CrewGalley.NewGame();
            ModInstruments.NewGame();
        }
    }
}
