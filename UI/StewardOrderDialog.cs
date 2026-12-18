using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Ordering refreshments from the steward in person (docs/Galley.md; the conversation of
    /// <see cref="FirstOfficerPoliciesDialog"/>). Looking at a steward offers the key ("refreshments"); the steward asks
    /// what it'll be, the Captain picks coffee or a tea, and the galley brews it and brings a mugful
    /// (<see cref="Galley.StartBrew"/>). A brew that can't be made gets the steward's reason instead. With NANDTweaks'
    /// Drunken Sleep on, an alcohol gets a second question: how long would the Captain care to forget their worries?
    /// The answers are extra sleep, over going to bed without the drink: only what the drink aboard can buy is offered
    /// (DrunkenSleepRules), and "just the one" for a tot.
    /// </summary>
    internal sealed class StewardOrderDialog : MonoBehaviour, IConversationView
    {
        private const string Phase = "Galley";

        private static StewardOrderDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._steward != null;

        private Crewman _steward;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;
        private string _hint;
        // What can be ordered (brews, soup, the alcohols aboard) and what each lacks, surveyed as the conversation opens
        // (null: it can be made).
        private readonly List<int> _items = new List<int>();
        private readonly Dictionary<int, string> _missing = new Dictionary<int, string>();
        // The second question, for an alcohol with Drunken Sleep: the drink chosen (0: still on the first), and the
        // lengths it can reach (hours, units).
        private int _drink;
        private List<KeyValuePair<int, int>> _lengths = new List<KeyValuePair<int, int>>();

        private int OptionCount => _drink != 0 ? _lengths.Count + 1 : _items.Count;

        /// <summary>The order for a soup (brews and alcohols are their LiquidType).</summary>
        internal const int SoupOrder = -1;
        // Other mods' recipes (Api.CrewGalley), as they stood when the conversation opened: FirstRecipe, FirstRecipe - 1...
        private const int FirstRecipe = -100;
        private static List<Api.GalleyRecipe> _recipes = new List<Api.GalleyRecipe>();
        private static Api.GalleyRecipe RecipeOf(int item) =>
            item <= FirstRecipe && FirstRecipe - item < _recipes.Count ? _recipes[FirstRecipe - item] : null;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "StewardOrderDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        private static KeyboardShortcut Key => Plugin.StewardOrderKey != null ? Plugin.StewardOrderKey.Value : new KeyboardShortcut(KeyCode.J);
        private static string KeyName => Key.MainKey == KeyCode.None ? "?" : Key.MainKey.ToString();

        private void Update()
        {
            _hint = null;
            if (_steward == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !VirtualCrewManager.Instance.Crew.Contains(_steward))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            _choice = ConversationRules.Moved(_choice, OptionCount);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Cancel();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (!ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Steward || (c.CurrentTask?.IsRest ?? false))
                return;
            string policies = StewardPoliciesDialog.KeyName;
            _hint = KeyName + " refreshments" + (policies != null ? "   " + policies + " policies" : "");
            CrewLookHint.Show(c, KeyName, "refreshments");
            if (policies != null)
                CrewLookHint.Show(c, policies, "policies");
            if (Key.MainKey != KeyCode.None && Key.IsDown())
                Ask(c);
        }

        // ------------------------------------------------------------------ open and close

        internal static string AskFor(Crewman steward) => _instance == null ? "no dialog" : _instance.Ask(steward);

        private string Ask(Crewman steward)
        {
            if (steward == null || _steward != null || !ConversationRules.CanBegin)
                return "busy";
            _steward = steward;
            _drink = 0;
            _items.Clear();
            _missing.Clear();
            _items.AddRange(GalleyRules.Brews);
            _items.Add(SoupOrder);
            _items.AddRange(Galley.AlcoholsAboard());
            _recipes = Api.CrewGalley.All;
            _items.AddRange(_recipes.Select((r, i) => FirstRecipe - i));
            foreach (int item in _items)
                _missing[item] = Survey(item);
            // Start on the first that can be made.
            _choice = System.Math.Max(0, _items.FindIndex(i => _missing[i] == null));
            _controls.Take();
            _shape++;
            if (_window) _window.Show();
            Say(steward, "steward.brew.ask", CrewChats.Situation());
            return "asking";
        }

        private void Close()
        {
            _controls.GiveBack();
            _steward = null;
            _drink = 0;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var steward = _steward;
            Close();
            if (steward != null) Say(steward, "steward.brew.cancel", CrewChats.Situation());
        }

        private void Answer(int choice)
        {
            if (choice < 0 || choice >= OptionCount)
                return;
            var steward = _steward;
            if (_drink != 0)
            {
                int drink = _drink, hours = choice < _lengths.Count ? _lengths[choice].Key : 0;
                Close();
                Order(steward, drink, CommandSource.Player("Steward conversation"), hours);
                return;
            }
            int item = _items[choice];
            if (GalleyRules.IsAlcohol(item) && _missing[item] == null && NandTweaksDrunkenSleep.On)
            {
                // How long, then: only what the drink aboard can reach.
                _drink = item;
                _lengths = Galley.OblivionLengths(item);
                _choice = 0;
                _shape++;
                CrewDebugLog.Debug(Phase, GalleyRules.DrinkName(item) + " can reach: "
                    + string.Join(", ", _lengths.Select(l => l.Key + "h (" + l.Value + " units)").ToArray()));
                Say(steward, "steward.drink.ask", CrewChats.Situation().Set("drink", ItemName(item)));
                return;
            }
            Close();
            Order(steward, item, CommandSource.Player("Steward conversation"));
        }

        /// <summary>Extra sleep in words: "An hour more", "4 hours more".</summary>
        internal static string HoursMore(int hours) => hours == 1 ? "An hour more" : hours + " hours more";

        /// <summary>The same, for the lines: "an hour", "4 hours" (as in "{hours} more in your bunk").</summary>
        internal static string HoursText(int hours) => hours == 1 ? "an hour" : hours + " hours";

        private static List<string> LengthOptions(List<KeyValuePair<int, int>> lengths)
        {
            var options = lengths.Select(l => HoursMore(l.Key)).ToList();
            options.Add("Just the one.");
            return options;
        }

        /// <summary>What <paramref name="item"/> lacks now (null: it can be made).</summary>
        internal static string Survey(int item) =>
            RecipeOf(item) is Api.GalleyRecipe recipe ? Api.CrewGalley.Survey(recipe)
            : item == SoupOrder ? Galley.SurveySoup()
            : GalleyRules.IsAlcohol(item) ? Galley.SurveyDrink(item)
            : Galley.Survey(item);

        internal static string ItemName(int item) =>
            RecipeOf(item) is Api.GalleyRecipe recipe ? Api.CrewGalley.NameOf(recipe) : item == SoupOrder ? "soup" : GalleyRules.DrinkName(item);

        /// <summary>
        /// The Captain orders <paramref name="item"/> (a brew, an alcohol, or <see cref="SoupOrder"/>): the steward
        /// says it's coming, or why it can't.
        /// </summary>
        internal static string Order(Crewman steward, int item, CommandSource source, int hours = 0)
        {
            var recipe = RecipeOf(item);
            string missing = recipe != null ? Api.CrewGalley.Start(recipe)
                : item == SoupOrder ? Galley.StartSoup(source)
                : GalleyRules.IsAlcohol(item) ? Galley.StartDrink(item, source, hours)
                : Galley.StartBrew(item, source);
            var ctx = CrewChats.Situation().Set("drink", ItemName(item))
                .Set("dish", recipe != null ? "recipe" : item == SoupOrder ? "soup" : GalleyRules.IsAlcohol(item) ? "alcohol" : "brew")
                .Set("oblivion", hours > 0 ? "yes" : "no").Set("hours", HoursText(hours));
            if (missing == null)
            {
                Say(steward, "steward.brew.set", ctx);
                return "ordered";
            }
            Say(steward, "steward.brew.cant", ctx.Set("missing", recipe != null && MissingText(missing) == missing ? "recipe" : missing)
                .Set("why", MissingText(missing)));
            return missing;
        }

        private static List<string> OptionsFor(List<int> items, Dictionary<int, string> missing) =>
            items.Select(b =>
            {
                string name = ItemName(b);
                name = char.ToUpper(name[0]) + name.Substring(1);
                missing.TryGetValue(b, out var why);
                return why == null ? name : name + "  (" + MissingText(why) + ")";
            }).ToList();

        /// <summary>Why a brew can't be made, for the Steward window and the conversation.</summary>
        internal static string MissingText(string missing)
        {
            switch (missing)
            {
                case null: return null;
                case "busy": return "already on it";
                case "pot": return "no pot";
                case "pot_spoiled": return "the soup in the pot has gone off";
                case "food": return "no food for it";
                case "ashore": return "not aboard";
                case "steward": return "no steward";
                case "kettle": return "no kettle";
                case "kettle_other": return "the kettle holds another brew";
                case "stove": return "no stove";
                case "stove_full": return "no room on the stove";
                case "water": return "not enough water";
                case "brew": return "none aboard";
                case "firewood": return "no firewood";
                case "mug": return "no mug";
                case "oblivion": return "not enough aboard for that long";
                case "drunken_sleep": return "needs NANDTweaks' Drunken Sleep";
                default: return missing;
            }
        }

        private static string Say(Crewman c, string key, LineContext ctx)
        {
            var who = c ?? VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Steward);
            if (who == null) return "nobody";
            string result = ChatterSystem.TrySay(who, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + who.Name + ": " + result);
            return result;
        }

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_steward, "Steward", "Refreshments");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 460f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_steward == null)
                return;
            window.Question(body, _drink != 0 ? "How long would you care to forget your worries, sir?" : "What'll it be, Captain?");
            _buttons = window.Options(body, _drink != 0 ? LengthOptions(_lengths) : OptionsFor(_items, _missing), i =>
            {
                _choice = i;
                Answer(i);
            });
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Cancel();

        // ------------------------------------------------------------------ harness

        internal static string State() =>
            _instance == null ? "no dialog" :
            _instance._steward == null ? "closed" + (_instance._hint != null ? " (hint: " + _instance._hint + ")" : "") :
            "asking (choice " + _instance._choice + "): " + string.Join(", ", (_instance._drink != 0
                ? LengthOptions(_instance._lengths) : OptionsFor(_instance._items, _instance._missing)).ToArray());

        internal static string HarnessAsk() => AskFor(VirtualCrewManager.Instance?.FreshestCrewman(ShipRole.Steward));

        internal static string HarnessAnswer(int choice)
        {
            if (_instance == null || _instance._steward == null) return State();
            _instance._choice = choice;
            _instance.Answer(choice);
            return Galley.State();
        }
    }
}
