using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>A trade good as cargo: one full crate, barrel or bar. Weight in pounds, sizes in metres.</summary>
    public sealed class TradeGood
    {
        public TradeGood(int index, string name, double weight, float width, float length, float height, bool round = false)
        {
            Index = index;
            Name = name;
            Weight = weight;
            Width = width;
            Length = length;
            Height = height;
            Round = round;
        }

        public int Index { get; }
        public string Name { get; }
        public double Weight { get; }
        public float Width { get; }
        public float Length { get; }
        public float Height { get; }
        /// <summary>A barrel, which is steady where a crate is not (see <see cref="TradeHold"/>).</summary>
        public bool Round { get; }
        /// <summary>What it is to a hold that doesn't take everything everywhere (<see cref="TradeHold.Open"/>).</summary>
        public CargoKinds Kinds { get; set; }
        public double Volume => (double)Width * Length * Height;
    }

    /// <summary>A port as the plan sees it. Prices are in the game's base units; <see cref="CoinsPerUnit"/> makes them coin.</summary>
    public sealed class TradePort
    {
        public TradePort(int index, string name, int currency, double coinsPerUnit, int? ageDays, int reportDay, bool here = false)
        {
            Index = index;
            Name = name;
            Currency = currency;
            CoinsPerUnit = coinsPerUnit;
            AgeDays = ageDays;
            ReportDay = reportDay;
            Here = here;
        }

        public int Index { get; }
        public string Name { get; }
        public int Currency { get; }
        public double CoinsPerUnit { get; }
        /// <summary>How old its prices are; null when the report didn't say.</summary>
        public int? AgeDays { get; }
        public int ReportDay { get; }
        /// <summary>The ship lies here: the prices are in front of the Supercargo, not remembered.</summary>
        public bool Here { get; }
    }

    /// <summary>The price of the first, second, third... crate; worked out when first asked for.</summary>
    public sealed class TradeCurve
    {
        private readonly Func<int, double> _price;
        private readonly List<double> _known = new List<double>();

        public TradeCurve(Func<int, double> priceOfNth) { _price = priceOfNth; }

        public double this[int n]
        {
            get
            {
                while (_known.Count <= n)
                    _known.Add(_price(_known.Count));
                return _known[n];
            }
        }
    }

    /// <summary>A good for sale at a port.</summary>
    public sealed class TradeOffer
    {
        public TradeOffer(TradePort port, TradeGood good, int available, TradeCurve price)
        {
            Port = port;
            Good = good;
            Available = available;
            Price = price;
        }

        public TradePort Port { get; }
        public TradeGood Good { get; }
        public int Available { get; }
        public TradeCurve Price { get; }
    }

    /// <summary>A port to sell everything at: what it pays for each good, by good index.</summary>
    public sealed class TradeOutlet
    {
        public TradeOutlet(TradePort port, Dictionary<int, TradeCurve> pays, Dictionary<int, int> aboard = null)
        {
            Port = port;
            Pays = pays;
            Aboard = aboard ?? new Dictionary<int, int>();
        }

        public TradePort Port { get; }
        public Dictionary<int, TradeCurve> Pays { get; }
        /// <summary>Crates already aboard that would be sold there first, so ours fetch the price after them.</summary>
        public Dictionary<int, int> Aboard { get; }
    }

    /// <summary>What the Captain allows.</summary>
    public sealed class TradeLimits
    {
        /// <summary>Pounds of new cargo.</summary>
        public double Weight { get; set; } = double.PositiveInfinity;
        /// <summary>Coin in hand by currency, in base units.</summary>
        public Dictionary<int, double> Purse { get; set; } = new Dictionary<int, double>();
        /// <summary>The free hold, and how much of it may be used; null when no cargo area is painted.</summary>
        public TradeHold Hold { get; set; }
        public double HoldShare { get; set; } = 1.0;
        public float HoldFromX { get; set; }
        public float HoldFromZ { get; set; } = 1f;
    }

    public enum TradeStop { NothingPays, Purse, Weight, Space, Stock }

    public sealed class TradePlanLine
    {
        public TradePort Port { get; internal set; }
        public TradeGood Good { get; internal set; }
        public int Count { get; internal set; }
        /// <summary>What the Supercargo reckons they cost, in base units.</summary>
        public double Cost { get; internal set; }
        /// <summary>The least they reckon any one of them fetches, in base units.</summary>
        public double LeastPay { get; internal set; } = double.PositiveInfinity;
    }

    /// <summary>What the Supercargo proposes. The money is what they reckon, which is not always what it will be.</summary>
    public sealed class TradePlan
    {
        public TradePort Destination { get; internal set; }
        public List<TradePlanLine> Lines { get; internal set; } = new List<TradePlanLine>();
        public double Cost { get; internal set; }
        public double Revenue { get; internal set; }
        public double Profit => Revenue - Cost;
        public double Weight => Lines.Sum(l => l.Count * l.Good.Weight);
        public double Volume => Lines.Sum(l => l.Count * l.Good.Volume);
        public int Crates => Lines.Sum(l => l.Count);
        public TradeStop Stop { get; internal set; }
    }

    /// <summary>
    /// How well a Supercargo does it (docs/TradingOpportunities.md, 7). Every one of them answers every question with the
    /// same confidence; these only show in the results, and nothing in the game may say them aloud. Weight is never
    /// misjudged: that would sink the ship.
    /// </summary>
    public sealed class TradeSkill
    {
        public const int Best = 6;
        private readonly int _intelligence;
        private readonly int _seed;

        /// <param name="intelligence">The true Intelligence as it stands (1 when exhausted).</param>
        /// <param name="seed">The crewman's own (<see cref="SeedOf"/>): the same one misremembers the same way each time they are asked.</param>
        public TradeSkill(int intelligence, int seed)
        {
            _intelligence = Math.Max(1, Math.Min(Best, intelligence));
            _seed = seed;
        }

        /// <summary>
        /// How many ways of weighing one good against another they try. The dullest looks only at the profit on the coin,
        /// and fills the ship with whatever has the fattest margin, however bulky or heavy.
        /// </summary>
        public int WaysTried => _intelligence;
        public bool Refines => _intelligence >= Best;

        /// <summary>How much of a price's slide, as they buy or sell crate after crate, they allow for: 0 to 1.</summary>
        public double SlideForeseen => new[] { 0.25, 0.45, 0.65, 0.8, 0.92, 1.0 }[_intelligence - 1];

        /// <summary>The part of the space they may use that they find a use for: 0 to 1.</summary>
        public double SpaceUsed => 1.0 - (Best - _intelligence) * 0.07;

        /// <summary>The furthest a price not in front of them is misremembered, as a share of it.</summary>
        public double MemoryError => (Best - _intelligence) * 0.03;

        /// <summary>What they take a price to be, as a multiple of what the book says.</summary>
        public double Remembered(TradePort port, int good, bool buying)
        {
            if (port.Here || MemoryError <= 0)
                return 1.0;
            uint h = 2166136261;
            foreach (int part in new[] { _seed, port.Index, good, port.ReportDay, buying ? 1 : 0 })
                for (int shift = 0; shift < 32; shift += 8)
                    h = (h ^ (uint)((part >> shift) & 0xff)) * 16777619;
            h ^= h >> 15;
            h *= 0x85ebca6b;
            h ^= h >> 13;
            return 1.0 + MemoryError * (h / (double)uint.MaxValue * 2.0 - 1.0);
        }

        /// <summary>A crewman's seed, the same in every session.</summary>
        public static int SeedOf(string crewId)
        {
            uint h = 2166136261;
            foreach (char c in crewId ?? "")
                h = (h ^ c) * 16777619;
            return (int)h;
        }
    }

    /// <summary>
    /// Finds what to buy, where, and the one port to sell it at (docs/TradingOpportunities.md, 6). Goods hurt in different
    /// ways: some are dear, some heavy, some bulky. A crate is worth buying for its profit against the share it takes of
    /// the purse, the weight and the space, and which of those matters most depends on the rest of the plan. So the plan
    /// is built crate by crate under several weightings of the three, and the most profitable is kept.
    /// </summary>
    public static class TradePlanner
    {
        /// <summary>How many destinations are stowed on paper; the rest are only ranked.</summary>
        public const int Considered = 3;
        private const int StowRounds = 4;

        private struct Weighing
        {
            public readonly double Purse, Weight, Space;
            public Weighing(double purse, double weight, double space) { Purse = purse; Weight = weight; Space = space; }
        }

        // In the order a Supercargo learns them: margin, by weight, profit a crate, by bulk, all at once; then every mix.
        private static readonly Weighing[] Ways =
        {
            new Weighing(1, 0, 0), new Weighing(0, 1, 0), new Weighing(0, 0, 0), new Weighing(0, 0, 1), new Weighing(1, 1, 1),
            new Weighing(1, 1, 0), new Weighing(1, 0, 1), new Weighing(0, 1, 1),
            new Weighing(3, 1, 1), new Weighing(1, 3, 1), new Weighing(1, 1, 3),
            new Weighing(3, 3, 1), new Weighing(3, 1, 3), new Weighing(1, 3, 3),
        };

        /// <summary>
        /// The best plans, one a destination, most profitable (as reckoned) first; empty when nothing pays. At most
        /// <see cref="Considered"/>.
        /// </summary>
        public static List<TradePlan> Plan(IList<TradeOffer> offers, IList<TradeOutlet> outlets, TradeLimits limits, TradeSkill skill)
        {
            var hold = limits.Hold?.Share(limits.HoldShare * skill.SpaceUsed, limits.HoldFromX, limits.HoldFromZ);
            double space = hold?.FreeVolume ?? double.PositiveInfinity;
            return outlets
                .Select(o => new Problem(offers, o, limits, skill))
                .Select(p => new { Problem = p, Plan = p.Solve(space, refine: false) })
                .Where(x => x.Plan.Crates > 0)
                .OrderByDescending(x => x.Plan.Profit)
                .Take(Considered)
                .Select(x => hold == null ? x.Problem.Solve(space, refine: true) : Stowed(x.Problem, x.Plan, hold, space))
                .Where(plan => plan.Crates > 0)
                .OrderByDescending(plan => plan.Profit)
                .ToList();
        }

        // Crates never fill a hold to the last corner: stow the plan on paper, and while some is left on the dock, plan
        // again for the space the cargo did take.
        private static TradePlan Stowed(Problem problem, TradePlan plan, TradeHold hold, double space)
        {
            TradePlan best = null;
            for (int round = 0; round < StowRounds; round++)
            {
                var placed = hold.Stow(plan.Lines.Select(l => l.Good).ToList(), plan.Lines.Select(l => l.Count).ToList());
                bool all = !plan.Lines.Where((l, i) => placed[i] < l.Count).Any();
                var fits = all ? plan : problem.Cut(plan, placed);
                if (best == null || fits.Profit > best.Profit)
                    best = fits;
                if (all)
                    break;
                space = Math.Min(space, plan.Volume) * 0.5 + fits.Volume * 0.5;
                plan = problem.Solve(space, refine: false);
                if (plan.Crates == 0)
                    break;
            }
            // Only now the last touches, for the space this mix of cargo turned out to take.
            var refined = problem.Solve(Math.Min(space, best.Volume * 1.02), refine: true);
            if (refined.Profit > best.Profit)
            {
                var placed = hold.Stow(refined.Lines.Select(l => l.Good).ToList(), refined.Lines.Select(l => l.Count).ToList());
                var fits = problem.Cut(refined, placed);
                if (fits.Profit > best.Profit)
                    best = fits;
            }
            return best;
        }

        /// <summary>
        /// What a plan would really make (base units) if the book's prices held: every slide counted, nothing misremembered.
        /// For tests and tuning; the Supercargo doesn't know it.
        /// </summary>
        public static double TrueProfit(TradePlan plan, IList<TradeOffer> offers, TradeOutlet outlet)
        {
            double profit = 0;
            foreach (var line in plan.Lines)
            {
                var offer = offers.First(o => o.Port == line.Port && o.Good == line.Good);
                for (int i = 0; i < line.Count; i++)
                    profit -= offer.Price[i];
            }
            foreach (var good in plan.Lines.GroupBy(l => l.Good))
            {
                outlet.Aboard.TryGetValue(good.Key.Index, out int aboard);
                for (int i = 0; i < good.Sum(l => l.Count); i++)
                    profit += outlet.Pays[good.Key.Index][aboard + i];
            }
            return profit;
        }

        /// <summary>One destination, with prices as this Supercargo takes them to be.</summary>
        private sealed class Problem
        {
            private sealed class Candidate
            {
                public TradeOffer Offer;
                public TradeCurve Pays;
                public double BuyFactor, PayFactor;
                public int Aboard, Slot;
            }

            private readonly List<Candidate> _candidates = new List<Candidate>();
            private readonly TradeOutlet _outlet;
            private readonly TradeLimits _limits;
            private readonly TradeSkill _skill;
            private readonly double _slide;
            private readonly int _slots;

            public Problem(IList<TradeOffer> offers, TradeOutlet outlet, TradeLimits limits, TradeSkill skill)
            {
                _outlet = outlet;
                _limits = limits;
                _skill = skill;
                _slide = skill.SlideForeseen;
                var slots = new Dictionary<int, int>();
                foreach (var offer in offers)
                {
                    if (offer.Port.Index == outlet.Port.Index || offer.Available <= 0 || !outlet.Pays.TryGetValue(offer.Good.Index, out var pays))
                        continue;
                    if (!slots.TryGetValue(offer.Good.Index, out int slot))
                        slots[offer.Good.Index] = slot = slots.Count;
                    outlet.Aboard.TryGetValue(offer.Good.Index, out int aboard);
                    var c = new Candidate
                    {
                        Offer = offer, Pays = pays, Aboard = aboard, Slot = slot,
                        BuyFactor = skill.Remembered(offer.Port, offer.Good.Index, buying: true),
                        PayFactor = skill.Remembered(outlet.Port, offer.Good.Index, buying: false),
                    };
                    if (Pay(c, 0) > Cost(c, 0))
                        _candidates.Add(c);
                }
                _slots = slots.Count;
            }

            private double Cost(Candidate c, int n) => c.BuyFactor * Foreseen(c.Offer.Price, n);
            private double Pay(Candidate c, int n) => c.PayFactor * Foreseen(c.Pays, c.Aboard + n);
            private double Foreseen(TradeCurve curve, int n) => curve[0] + _slide * (curve[n] - curve[0]);

            public TradePlan Solve(double space, bool refine)
            {
                var caps = _candidates.Select(c => c.Offer.Available).ToArray();
                TradePlan best = null;
                int[] bestCounts = null;
                int ways = _skill.Refines ? Ways.Length : Math.Min(_skill.WaysTried, Ways.Length);
                for (int w = 0; w < ways; w++)
                    Try(Ways[w], space, caps, ref best, ref bestCounts);
                if (refine && _skill.Refines)
                    Refine(space, caps, ref best, ref bestCounts);
                return best;
            }

            // Would the plan do better without so much of one of its goods, the room going to others?
            private void Refine(double space, int[] caps, ref TradePlan best, ref int[] bestCounts)
            {
                for (int i = 0; i < _candidates.Count; i++)
                {
                    if (bestCounts[i] == 0)
                        continue;
                    int cap = caps[i];
                    foreach (int less in new[] { 0, bestCounts[i] / 2, bestCounts[i] - 1 })
                    {
                        caps[i] = less;
                        for (int w = 4; w < Ways.Length; w += 3)
                            Try(Ways[w], space, caps, ref best, ref bestCounts);
                    }
                    caps[i] = cap;
                }
            }

            private void Try(Weighing way, double space, int[] caps, ref TradePlan best, ref int[] bestCounts)
            {
                var plan = Fill(way, space, caps, out var counts);
                if (best != null && plan.Profit <= best.Profit)
                    return;
                best = plan;
                bestCounts = counts;
            }

            private TradePlan Fill(Weighing way, double space, int[] caps, out int[] counts)
            {
                counts = new int[_candidates.Count];
                var sold = new int[_slots];
                var purse = new Dictionary<int, double>(_limits.Purse);
                double weight = _limits.Weight, room = space;
                var missed = new double[Enum.GetValues(typeof(TradeStop)).Length];
                var open = Enumerable.Range(0, _candidates.Count).ToList();
                while (open.Count > 0)
                {
                    int pick = -1;
                    double score = 0;
                    for (int o = open.Count - 1; o >= 0; o--)
                    {
                        int i = open[o];
                        var c = _candidates[i];
                        var good = c.Offer.Good;
                        double pay = Pay(c, sold[c.Slot]);
                        double cost = Cost(c, counts[i]), profit = pay - cost;
                        purse.TryGetValue(c.Offer.Port.Currency, out double coin);
                        TradeStop? stop = profit <= 0 ? TradeStop.NothingPays
                            : counts[i] >= caps[i] ? TradeStop.Stock
                            : good.Weight > weight ? TradeStop.Weight
                            : good.Volume > room ? TradeStop.Space
                            : cost > coin ? TradeStop.Purse : (TradeStop?)null;
                        if (stop != null)
                        {
                            // Limits only tighten and prices only worsen, so it is out for good.
                            if (profit > 0)
                                missed[(int)stop.Value] += profit;
                            open.RemoveAt(o);
                            continue;
                        }
                        _limits.Purse.TryGetValue(c.Offer.Port.Currency, out double full);
                        double takes = way.Purse * cost / full + way.Weight * good.Weight / _limits.Weight + way.Space * good.Volume / space;
                        double s = takes > 0 ? profit / takes : profit;
                        if (pick < 0 || s > score)
                        {
                            pick = i;
                            score = s;
                        }
                    }
                    if (pick < 0)
                        break;
                    var chosen = _candidates[pick];
                    purse[chosen.Offer.Port.Currency] -= Cost(chosen, counts[pick]);
                    weight -= chosen.Offer.Good.Weight;
                    room -= chosen.Offer.Good.Volume;
                    counts[pick]++;
                    sold[chosen.Slot]++;
                }
                var plan = Build(counts);
                double most = missed.Max();
                plan.Stop = most > 0 ? (TradeStop)Array.IndexOf(missed, most) : TradeStop.NothingPays;
                return plan;
            }

            private TradePlan Build(int[] counts)
            {
                var plan = new TradePlan { Destination = _outlet.Port };
                var sold = new int[_slots];
                for (int i = 0; i < counts.Length; i++)
                {
                    if (counts[i] == 0)
                        continue;
                    var c = _candidates[i];
                    var line = new TradePlanLine { Port = c.Offer.Port, Good = c.Offer.Good, Count = counts[i] };
                    for (int n = 0; n < counts[i]; n++)
                    {
                        line.Cost += Cost(c, n);
                        double pay = Pay(c, sold[c.Slot]++);
                        plan.Revenue += pay;
                        line.LeastPay = Math.Min(line.LeastPay, pay);
                    }
                    plan.Cost += line.Cost;
                    plan.Lines.Add(line);
                }
                return plan;
            }

            /// <summary>The plan with only what was placed of each line.</summary>
            public TradePlan Cut(TradePlan plan, int[] placed)
            {
                var counts = new int[_candidates.Count];
                for (int l = 0; l < plan.Lines.Count; l++)
                    counts[_candidates.FindIndex(c => c.Offer.Port == plan.Lines[l].Port && c.Offer.Good == plan.Lines[l].Good)] = placed[l];
                var cut = Build(counts);
                cut.Stop = plan.Lines.Where((l, i) => placed[i] < l.Count).Any() ? TradeStop.Space : plan.Stop;
                return cut;
            }
        }
    }
}
