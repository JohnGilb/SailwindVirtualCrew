using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.UI;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The cargo, talked over with the Supercargo. Looking at one offers the key, which asks: plan, or (held at a port that
    /// would buy something aboard) sell. Selling asks what, then how much of it, and marks that for sale
    /// (<see cref="SupercargoTradeService.OrderSellShare"/>).
    ///
    /// Planning is Trading Opportunities (docs/TradingOpportunities.md, 4); the Supercargo window's button goes straight
    /// to it. They ask where to sell, where to buy, how much weight and how much of the free hold,
    /// and propose what to buy where. How good the proposal is depends on them, and nothing here says so. Moored where the
    /// noted plan has goods to buy, they first offer to buy and load those (<see cref="TradeErrand"/>).
    ///
    /// A Supercargo aboard another of the Captain's ships (docs/Flotilla.md, Her cargo) talks about her cargo, can also be told
    /// to load what is on the dock, and doesn't buy.
    /// </summary>
    internal sealed class SupercargoTradeDialog : MonoBehaviour, IConversationView
    {
        private enum Stage { Cargo, SellWhat, SellHowMuch, Order, SellGroup, SellPort, BuyGroup, BuyPort, Weight, Space, Working, Plan }

        internal static readonly int[] Weights = { 250, 500, 750, 1000, 1500, 2000, 3000, 4000, 6000, 8000, 12000, 16000 };
        internal static readonly int[] Shares = { 25, 50, 75, 100 };
        private const string Note = "Note that down.", Next = "Where else might we sell?", Limits = "Let me change the limits.", Dismiss = "Very well.";
        private const string BuyIt = "Buy it.", Other = "Let's look at other trades.", NotNow = "Not now.";
        private const string Plan = "Plan", Sell = "Sell", Load = "Load what's on the dock", AllTypes = "All Types";

        private static SupercargoTradeDialog _instance;
        internal static bool IsOpen => _instance != null && _instance._supercargo != null;

        private Crewman _supercargo;
        private Stage _stage;
        private List<TradeGroup> _groups = new List<TradeGroup>();
        private TradeGroup _sell, _buy;
        private List<Port> _destinations, _sources;
        private Port _here;
        private double _aboard;
        private TradeDesk.Job _job;
        private int _plan;
        private string _offer;
        // Asked about the cargo in general, so going back from the first question of a plan leads there.
        private bool _fromCargo;
        // What could be sold here when they were asked, by kind; the kind chosen, null for all of them.
        private List<KeyValuePair<string, int>> _sellable = new List<KeyValuePair<string, int>>();
        private string _kind;
        // Another ship's Supercargo, with cargo on the dock by her. (The flagship's is loaded from the window or the wheel.)
        private bool _loadable;
        private int _choice;
        private readonly ConversationRules.Controls _controls = new ConversationRules.Controls(TradeDesk.Phase);
        private ConversationWindow _window;
        private int _shape;
        private List<KitButton> _buttons;

        private void Awake()
        {
            _instance = this;
            _window = ConversationWindow.Create(this, "SupercargoTradeDialog", this);
        }

        private void OnDestroy()
        {
            Close();
            if (_instance == this) _instance = null;
        }

        // The ship they speak for: every answer is worked out for her.
        private CrewBoatContextResolver.Working ForTheirShip(Crewman supercargo = null) =>
            CrewBoatContextResolver.For(RemoteCrew.BoatOf(supercargo ?? _supercargo));

        private static KeyboardShortcut Key => CrewKeys.Primary;
        private static SupercargoSettings Settings => VirtualCrewManager.Instance.Settings.Supercargo;

        // ------------------------------------------------------------------ look and key

        private void Update()
        {
            if (_supercargo == null)
            {
                TickLook();
                return;
            }
            if (ConversationRules.MustEnd || !RemoteCrew.IsAbout(_supercargo))
            {
                Close();
                return;
            }
            if (ConversationRules.Leaving)
            {
                Cancel();
                return;
            }
            if (_stage == Stage.Working)
            {
                if (_job.Done)
                    Propose();
                return;
            }
            int options;
            using (ForTheirShip())
                options = Options.Count;
            _choice = ConversationRules.Moved(_choice, options);
            if (ConversationRules.Answering())
                Answer(_choice);
            else if (ConversationRules.GoingBack())
                Back();
        }

        private void TickLook()
        {
            var mgr = VirtualCrewManager.Instance;
            if (Key.MainKey == KeyCode.None || !ConversationRules.CanOffer(mgr))
                return;
            var c = CrewChats.LookedAt(mgr);
            if (c == null || c.Role != ShipRole.Supercargo || (c.CurrentTask?.IsRest ?? false))
                return;
            CrewLookHint.Show(c, Key.MainKey.ToString(), "cargo", () => Ask(c, cargo: true));
            if (Key.IsDown())
                Ask(c, cargo: true);
        }

        // ------------------------------------------------------------------ open and close

        /// <summary>The Captain asks the freshest Supercargo awake for a plan (the window's button). Returns what happened.</summary>
        internal static string AskAnyone() => AskFor(Freshest());

        private static Crewman Freshest() => VirtualCrewManager.Instance.Crew
            .Where(c => c.Role == ShipRole.Supercargo && !c.IsExhausted && !(c.CurrentTask?.IsRest ?? false))
            .OrderByDescending(c => c.CurrentStamina).FirstOrDefault();

        /// <summary>The Captain asks <paramref name="supercargo"/> for a plan. Returns what happened, for logs and the harness.</summary>
        internal static string AskFor(Crewman supercargo) => _instance == null ? "no dialog" : _instance.Ask(supercargo, cargo: false);

        /// <summary>The same for the cargo in general, as the key does.</summary>
        internal static string AskAboutCargo(Crewman supercargo) => _instance == null ? "no dialog" : _instance.Ask(supercargo, cargo: true);

        private string Ask(Crewman supercargo, bool cargo)
        {
            if (supercargo == null || _supercargo != null || !ConversationRules.CanBegin)
                return "busy";
            using (ForTheirShip(supercargo))
            {
                _fromCargo = cargo;
                if (!cargo)
                    return BeginPlan(supercargo) ? "asking" : "no news";
                _supercargo = supercargo;
                _controls.Take();
                Say(supercargo, "supercargo.cargo.ask");
                AskCargo();
                return "asking";
            }
        }

        private void AskCargo()
        {
            _loadable = RemoteCrew.BoatOf(_supercargo) != null && CargoLoadService.FindLoadableDockCargo().Count > 0;
            _sellable = CargoSelling.Kinds(SupercargoTradeService.SellableHere().Select(SupercargoTradeService.KindOf));
            Go(Stage.Cargo);
        }

        /// <summary>On to the first question of a plan; false, and the conversation over, when they have no prices to go on.</summary>
        private bool BeginPlan(Crewman supercargo)
        {
            TradeDesk.CopyPrices();
            _groups = TradeDesk.Groups();
            _offer = TradeErrand.Offer();
            if (_offer == null && _groups.Sum(g => g.Ports.Count) < 2)
            {
                Close();
                Say(supercargo, "supercargo.trade.no_news");
                return false;
            }
            _supercargo = supercargo;
            _sell = _buy = null;
            var market = TradeDesk.MarketHere();
            _here = market ? market.GetPort() : null;
            _aboard = TradeDesk.WeightAboard();
            _controls.Take();
            Say(supercargo, _offer != null ? "supercargo.trade.order" : "supercargo.trade.ask");
            Go(_offer != null ? Stage.Order : Stage.SellGroup);
            return true;
        }

        private void Close()
        {
            _controls.GiveBack();
            _supercargo = null;
            _job = null;
            _buttons = null;
            if (_window) _window.Hide();
        }

        private void Cancel()
        {
            var supercargo = _supercargo;
            Close();
            if (supercargo != null)
                Say(supercargo, "supercargo.trade.cancel");
        }

        private void Go(Stage stage, int choice = 0)
        {
            _stage = stage;
            _choice = choice;
            _shape++;
            if (_window) _window.Show();
        }

        private static void Say(Crewman c, string key)
        {
            string result = ChatterSystem.TrySay(c, key, CrewChats.Situation(), 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(TradeDesk.Phase, key + " " + c.Name + ": " + result);
        }

        // ------------------------------------------------------------------ asking

        private TradePlan Current => _job?.Plans != null && _plan < _job.Plans.Count ? _job.Plans[_plan] : null;

        private string Question
        {
            get
            {
                switch (_stage)
                {
                    case Stage.Cargo: return "What about the cargo, " + CrewSpeech.Title + "?";
                    case Stage.SellWhat: return CargoSelling.Question(_sellable);
                    case Stage.SellHowMuch: return "How much should we sell at this port? (" + (_kind != null ? Capital(_kind) : "of each type") + ")";
                    case Stage.Order: return _offer;
                    case Stage.SellGroup: return "Where are we selling, " + CrewSpeech.Title + "?";
                    case Stage.SellPort: return "Which port? (" + _sell.Name + ")";
                    case Stage.BuyGroup: return "And where do we buy?";
                    case Stage.BuyPort: return "Which port? (" + _buy.Name + ")";
                    case Stage.Weight:
                        return "How much more weight can she take, " + CrewSpeech.Title + "?" + (_aboard > 0.5 ? " We carry " + TradeWords.Number(_aboard) + " pounds of goods now." : "");
                    case Stage.Space: return "How much of the room left in the hold may I use?";
                    case Stage.Working: return "Let me work the figures, " + CrewSpeech.Title + "...";
                    default:
                        return Current == null ? (_job != null && _job.NoCoin ? "We've no coin they'd take there, " + CrewSpeech.Title + "." : "I see nothing worth our while there, " + CrewSpeech.Title + ".")
                            : TradeWords.Plan(Current, SuppliesService.CoinWord) + (TradeDesk.HasHold ? "" : "\nYou've marked no cargo area, so I can't speak for the room.");
                }
            }
        }

        private List<string> Options
        {
            get
            {
                switch (_stage)
                {
                    case Stage.Cargo:
                        var orders = new List<string> { Plan };
                        if (_sellable.Count > 0) orders.Add(Sell);
                        if (_loadable) orders.Add(Load);
                        return orders;
                    case Stage.SellWhat: return new[] { AllTypes }.Concat(_sellable.Select(k => Capital(k.Key))).ToList();
                    case Stage.SellHowMuch: return CargoSelling.Shares.Select(s => (s == 100 ? "All of it" : s + "%") + "  (" + ToSell(s) + ")").ToList();
                    case Stage.Order: return new List<string> { BuyIt, Other, NotNow };
                    case Stage.SellGroup: return _groups.Select(g => g.Name).ToList();
                    case Stage.SellPort: return new[] { "Wherever pays best" }.Concat(_sell.Ports.Select(p => p.GetPortName())).ToList();
                    case Stage.BuyGroup: return (_here ? new[] { "Right here, in " + _here.GetPortName() } : new string[0]).Concat(_groups.Select(g => g.Name)).ToList();
                    case Stage.BuyPort: return new[] { "Anywhere there" }.Concat(_buy.Ports.Select(p => p.GetPortName())).ToList();
                    case Stage.Weight: return Weights.Select(w => TradeWords.Number(w) + " pounds" + (w == Settings.TradeWeightLimit ? "  (as before)" : "")).ToList();
                    case Stage.Space: return Shares.Select(s => (s == 100 ? "All of it" : s + "%") + (s == Settings.TradeHoldShare ? "  (as before)" : "")).ToList();
                    case Stage.Working: return new List<string>();
                    default:
                        var options = new List<string>();
                        if (Current != null) options.Add(Note);
                        if (_job.Plans != null && _job.Plans.Count > 1) options.Add(Next);
                        options.Add(Limits);
                        options.Add(Dismiss);
                        return options;
                }
            }
        }

        private static string Capital(string kind) => char.ToUpperInvariant(kind[0]) + kind.Substring(1);

        // How many pieces a share comes to.
        private int ToSell(int share) =>
            _sellable.Where(k => _kind == null || k.Key == _kind).Sum(k => CargoSelling.Count(k.Value, share));

        private void Answer(int choice)
        {
            using (ForTheirShip())
                AnswerForThem(choice);
        }

        private void AnswerForThem(int choice)
        {
            var options = Options;
            if (choice < 0 || choice >= options.Count)
                return;
            switch (_stage)
            {
                case Stage.Cargo:
                    if (options[choice] == Sell) Go(Stage.SellWhat);
                    else if (options[choice] == Load)
                    {
                        string ship = VesselIdentity.KeyFor(CrewBoatContextResolver.Scope?.TopBoat);
                        Close();
                        if (ship != null && !CrewCommands.FlotillaLoad(CommandSource.Player(TradeDesk.Phase), ship, out string why))
                            CrewAnnounce.Banner(why);
                    }
                    else BeginPlan(_supercargo);
                    return;
                case Stage.SellWhat:
                    _kind = choice == 0 ? null : _sellable[choice - 1].Key;
                    Go(Stage.SellHowMuch);
                    return;
                case Stage.SellHowMuch:
                    Close(); // first: they answer once the Captain is out of the window
                    SupercargoTradeService.OrderSellShare(_kind, CargoSelling.Shares[choice]);
                    return;
                case Stage.Order:
                    AnswerOrder(options[choice]);
                    return;
                case Stage.SellGroup:
                    _sell = _groups[choice];
                    _destinations = _sell.Ports;
                    Go(_sell.IsSingle ? Stage.BuyGroup : Stage.SellPort);
                    return;
                case Stage.SellPort:
                    _destinations = choice == 0 ? _sell.Ports : new List<Port> { _sell.Ports[choice - 1] };
                    Go(Stage.BuyGroup);
                    return;
                case Stage.BuyGroup:
                    if (_here && choice == 0)
                    {
                        _buy = null;
                        _sources = new List<Port> { _here };
                        AskWeight();
                        return;
                    }
                    _buy = _groups[choice - (_here ? 1 : 0)];
                    _sources = _buy.Ports;
                    if (_buy.IsSingle) AskWeight();
                    else Go(Stage.BuyPort);
                    return;
                case Stage.BuyPort:
                    _sources = choice == 0 ? _buy.Ports : new List<Port> { _buy.Ports[choice - 1] };
                    AskWeight();
                    return;
                case Stage.Weight:
                    Settings.TradeWeightLimit = Weights[choice];
                    if (TradeDesk.HasHold) Go(Stage.Space, Nearest(Shares, Settings.TradeHoldShare));
                    else Work();
                    return;
                case Stage.Space:
                    Settings.TradeHoldShare = Shares[choice];
                    Work();
                    return;
                case Stage.Plan:
                    AnswerPlan(options[choice]);
                    return;
            }
        }

        private void AnswerOrder(string answer)
        {
            var supercargo = _supercargo;
            if (answer == BuyIt)
            {
                Close();
                BuyByPlan(supercargo);
            }
            else if (answer == NotNow)
                Cancel();
            else if (_groups.Sum(g => g.Ports.Count) < 2)
            {
                Close();
                Say(supercargo, "supercargo.trade.no_news");
            }
            else
                Go(Stage.SellGroup);
        }

        /// <summary>The Captain's word to buy here by the noted plan, in person or from the window. Null, or why not.</summary>
        internal static string BuyByPlan(Crewman supercargo = null)
        {
            supercargo = supercargo ?? Freshest();
            string why = supercargo == null ? "no supercargo awake" : TradeErrand.Begin(supercargo);
            if (why == null)
                Say(supercargo, "supercargo.trade.buying");
            else
                CrewAnnounce.Banner("Can't buy by the plan: " + why + ".");
            return why;
        }

        private void AnswerPlan(string answer)
        {
            if (answer == Note)
            {
                var supercargo = _supercargo;
                Settings.NoteTrade(TradeOrders.From(Current, GameState.day, SuppliesService.CoinWord));
                Say(supercargo, "supercargo.trade.noted");
                // Under their policy they see to it themselves in a moment; else, here already, they ask.
                _offer = Settings.TradeAutomatic ? null : TradeErrand.Offer();
                if (_offer != null) Go(Stage.Order);
                else Close();
            }
            else if (answer == Next)
            {
                _plan = (_plan + 1) % _job.Plans.Count;
                Go(Stage.Plan, _choice);
            }
            else if (answer == Limits)
                AskWeight();
            else
                Cancel();
        }

        private void AskWeight() => Go(Stage.Weight, Nearest(Weights, Settings.TradeWeightLimit));

        private void Work()
        {
            _plan = 0;
            _job = TradeDesk.Start(_supercargo, _sources, _destinations, Settings.TradeWeightLimit, Settings.TradeHoldShare / 100.0);
            Go(Stage.Working);
        }

        private void Propose()
        {
            if (_job.Error != null)
                CrewDebugLog.Warn(TradeDesk.Phase, "The trade plan failed: " + _job.Error);
            Say(_supercargo, Current != null ? "supercargo.trade.plan" : _job.NoCoin ? "supercargo.trade.no_coin" : "supercargo.trade.nothing");
            Go(Stage.Plan);
        }

        private void Back()
        {
            using (ForTheirShip())
                BackForThem();
        }

        private void BackForThem()
        {
            switch (_stage)
            {
                case Stage.Cargo: Cancel(); return;
                case Stage.SellWhat: Go(Stage.Cargo, 1); return;
                case Stage.SellHowMuch: Go(Stage.SellWhat, _kind == null ? 0 : 1 + _sellable.FindIndex(k => k.Key == _kind)); return;
                case Stage.Order:
                case Stage.SellGroup:
                    if (_fromCargo) AskCargo();
                    else Cancel();
                    return;
                case Stage.SellPort: Go(Stage.SellGroup); return;
                case Stage.BuyGroup: Go(_sell.IsSingle ? Stage.SellGroup : Stage.SellPort); return;
                case Stage.BuyPort: Go(Stage.BuyGroup); return;
                case Stage.Weight: Go(_buy == null || _buy.IsSingle ? Stage.BuyGroup : Stage.BuyPort); return;
                case Stage.Space: AskWeight(); return;
                case Stage.Plan:
                    if (TradeDesk.HasHold) Go(Stage.Space, Nearest(Shares, Settings.TradeHoldShare));
                    else AskWeight();
                    return;
            }
        }

        private static int Nearest(int[] values, int value) =>
            Array.IndexOf(values, values.OrderBy(v => Math.Abs(v - value)).First());

        // ------------------------------------------------------------------ the window

        string IConversationView.Title => ConversationRules.Title(_supercargo, "Supercargo", _stage <= Stage.SellHowMuch ? "Cargo" : "Trading Opportunities");
        int IConversationView.Shape => _shape;
        float IConversationView.Width => 600f;
        bool IConversationView.Centered => false;
        string IConversationView.Help => ConversationRules.ChooseHelp;

        void IConversationView.Build(ConversationWindow window, KitPanel body)
        {
            _buttons = null;
            if (_supercargo == null)
                return;
            string question;
            List<string> options;
            using (ForTheirShip())
            {
                question = Question;
                options = Options;
            }
            window.Question(body, question);
            _buttons = window.Options(body, options, i =>
            {
                _choice = i;
                Answer(i);
            });
        }

        void IConversationView.Refresh(ConversationWindow window) => window.Choose(_buttons, _choice);

        void IConversationView.CloseClicked() => Cancel();

        // ------------------------------------------------------------------ harness

        internal static string State() =>
            _instance == null ? "no dialog" : _instance._supercargo == null ? "closed"
            : _instance._stage + ": " + _instance.Question + " [" + string.Join(" / ", _instance.Options.ToArray()) + "]";

        internal static List<TradePlan> HarnessPlans => _instance?._job?.Plans;

        internal static string HarnessAnswer(int choice)
        {
            if (IsOpen) _instance.Answer(choice);
            return State();
        }
    }
}
