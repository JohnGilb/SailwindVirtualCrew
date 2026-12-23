using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>Energy, protein and vitamins: of a food, aboard, or needed.</summary>
    public struct Nutrition
    {
        public Nutrition(float energy, float protein, float vitamins)
        {
            Energy = energy;
            Protein = protein;
            Vitamins = vitamins;
        }

        public float Energy { get; set; }
        public float Protein { get; set; }
        public float Vitamins { get; set; }
    }

    /// <summary>A food the quartermaster could buy here, by the piece.</summary>
    public sealed class FoodOffer
    {
        public FoodOffer(Nutrition each, double price, int available = int.MaxValue)
        {
            Each = each;
            Price = price;
            Available = available;
        }

        public Nutrition Each { get; }
        public double Price { get; }
        public int Available { get; }
    }

    /// <summary>What food to buy: <see cref="Counts"/> goes with the offers by position.</summary>
    public sealed class FoodPlan
    {
        internal FoodPlan(int[] counts, int days)
        {
            Counts = counts;
            Days = days;
        }

        public int[] Counts { get; }
        /// <summary>The days the food aboard and this will last; fewer than asked when there is no room for more.</summary>
        public int Days { get; }
        public int Pieces => Counts.Sum();
        /// <summary>Food was needed and there is none to be had here.</summary>
        public bool NoFood { get; internal set; }
        /// <summary>More protein (or vitamins) was needed than is to be had here.</summary>
        public bool ShortOfProtein { get; internal set; }
        public bool ShortOfVitamins { get; internal set; }
    }

    /// <summary>
    /// The cheapest food for the Captain (docs/SuppliesRefresh.md, 4.3): enough energy, protein and vitamins for the days
    /// asked, less what is aboard, in no more pieces than there are free slots. The cheapest mix for three needs takes
    /// about three foods, so every mix of up to three is tried.
    /// </summary>
    public static class SuppliesPlanner
    {
        /// <summary>What the Captain uses in a game day.</summary>
        public static readonly Nutrition PerDay = new Nutrition(48f, 4.8f, 4.8f);

        private const float Enough = 0.001f;

        public static FoodPlan Plan(IList<FoodOffer> offers, Nutrition aboard, int days, int slots)
        {
            var none = new int[offers.Count];
            Nutrition need = Need(aboard, days);
            if (IsMet(need))
                return new FoodPlan(none, days);
            if (!offers.Any(o => o.Available > 0 && o.Each.Energy > 0f))
                return new FoodPlan(none, DaysCovered(aboard, days)) { NoFood = true };

            // What can't be had in this port is left out, however much room there is.
            float vitaminsToBeHad = float.MaxValue, proteinToBeHad = float.MaxValue, energyToBeHad = float.MaxValue;
            bool shortOfVitamins = false, shortOfProtein = false;
            if (Solve(offers, need, int.MaxValue) == null)
            {
                vitaminsToBeHad = MostOfOne(offers, n => n.Vitamins);
                shortOfVitamins = need.Vitamins > vitaminsToBeHad + Enough;
                need = Capped(need, energyToBeHad, proteinToBeHad, vitaminsToBeHad);
                if (Solve(offers, need, int.MaxValue) == null)
                {
                    proteinToBeHad = MostOfOne(offers, n => n.Protein);
                    shortOfProtein = need.Protein > proteinToBeHad + Enough;
                    need = Capped(need, energyToBeHad, proteinToBeHad, vitaminsToBeHad);
                    if (Solve(offers, need, int.MaxValue) == null)
                        energyToBeHad = MostOfOne(offers, n => n.Energy);
                }
            }

            int[] counts = null;
            int low = 0, high = days;
            Func<int, int[]> forDays = d =>
                Solve(offers, Capped(Need(aboard, d), energyToBeHad, proteinToBeHad, vitaminsToBeHad), slots);
            counts = forDays(days);
            if (counts != null)
                low = days;
            else
            {
                // More days never need less room: the most that fit, by halves.
                counts = none;
                while (high - low > 1)
                {
                    int middle = (low + high) / 2;
                    var tried = forDays(middle);
                    if (tried != null)
                    {
                        counts = tried;
                        low = middle;
                    }
                    else
                        high = middle;
                }
            }
            return new FoodPlan(counts, low) { ShortOfProtein = shortOfProtein, ShortOfVitamins = shortOfVitamins };
        }

        private static Nutrition Need(Nutrition aboard, int days) => new Nutrition(
            Math.Max(0f, PerDay.Energy * days - aboard.Energy),
            Math.Max(0f, PerDay.Protein * days - aboard.Protein),
            Math.Max(0f, PerDay.Vitamins * days - aboard.Vitamins));

        private static Nutrition Capped(Nutrition need, float energy, float protein, float vitamins) => new Nutrition(
            Math.Min(need.Energy, energy), Math.Min(need.Protein, protein), Math.Min(need.Vitamins, vitamins));

        private static bool IsMet(Nutrition need) =>
            need.Energy <= Enough && need.Protein <= Enough && need.Vitamins <= Enough;

        private static int DaysCovered(Nutrition aboard, int days) =>
            Math.Min(days, (int)(aboard.Energy / PerDay.Energy + Enough));

        private static float MostOfOne(IEnumerable<FoodOffer> offers, Func<Nutrition, float> of) =>
            offers.Max(o => Math.Max(0f, of(o.Each)) * (float)Math.Min(o.Available, 1000000));

        // The cheapest mix of up to three foods that meets the need within the slots; null if none does.
        private static int[] Solve(IList<FoodOffer> offers, Nutrition need, int slots)
        {
            var best = new int[offers.Count];
            if (IsMet(need))
                return best;

            var most = offers.Select(o => Math.Min(o.Available, MostUseful(o.Each, need))).ToArray();
            var choices = Enumerable.Range(0, offers.Count).Where(i => most[i] > 0).ToList();
            // A food another betters in every way is never wanted, when there is enough of the better one.
            choices = choices.Where(i => !choices.Any(j => j != i && Betters(offers, j, i) && offers[j].Available >= MostUseful(offers[j].Each, need)
                                                          && (j < i || !Betters(offers, i, j)))).ToList();

            double bestCost = double.MaxValue;
            int bestPieces = int.MaxValue, bestA = -1, bestB = -1, bestC = -1, countA = 0, countB = 0, countC = 0;
            for (int x = 0; x < choices.Count; x++)
                for (int y = x; y < choices.Count; y++)
                    for (int z = y; z < choices.Count; z++)
                    {
                        // x, x, x is the food alone; x, x, z the pair; x, y, z all three. (x, z, z would repeat the pair.)
                        if (y == z && x != y)
                            continue;
                        int a = choices[x], b = choices[y], c = choices[z];
                        int mostA = x == y ? 0 : most[a], mostB = y == z ? 0 : most[b];
                        for (int na = 0; na <= mostA && na <= slots; na++)
                        {
                            double costA = na * offers[a].Price;
                            if (costA > bestCost)
                                break;
                            var left = Less(need, offers[a].Each, na);
                            for (int nb = 0; nb <= mostB && nb <= slots - na; nb++)
                            {
                                double costB = costA + nb * offers[b].Price;
                                if (costB > bestCost)
                                    break;
                                int nc = Needed(offers[c].Each, Less(left, offers[b].Each, nb));
                                if (nc == int.MaxValue || nc > offers[c].Available || nc > slots - na - nb)
                                    continue;
                                double cost = costB + nc * offers[c].Price;
                                int pieces = na + nb + nc;
                                if (cost > bestCost || cost == bestCost && pieces >= bestPieces)
                                    continue;
                                bestCost = cost;
                                bestPieces = pieces;
                                bestA = a; bestB = b; bestC = c;
                                countA = na; countB = nb; countC = nc;
                                if (nc == 0)
                                    break; // more of b only costs more
                            }
                        }
                    }
            if (bestA < 0)
                return null;
            best[bestA] += countA;
            best[bestB] += countB;
            best[bestC] += countC;
            return best;
        }

        private static bool Betters(IList<FoodOffer> offers, int better, int worse)
        {
            var b = offers[better];
            var w = offers[worse];
            return b.Price <= w.Price && b.Each.Energy >= w.Each.Energy && b.Each.Protein >= w.Each.Protein
                && b.Each.Vitamins >= w.Each.Vitamins;
        }

        private static Nutrition Less(Nutrition need, Nutrition each, int count) => new Nutrition(
            need.Energy - each.Energy * count, need.Protein - each.Protein * count, need.Vitamins - each.Vitamins * count);

        // How many of a food meet the whole need; int.MaxValue when it can't.
        private static int Needed(Nutrition each, Nutrition need) =>
            Math.Max(Needed(each.Energy, need.Energy), Math.Max(Needed(each.Protein, need.Protein), Needed(each.Vitamins, need.Vitamins)));

        private static int Needed(float each, float need) =>
            need <= Enough ? 0 : each <= 0f ? int.MaxValue : (int)Math.Ceiling((need - Enough) / each);

        // The most of a food there could be a use for: what meets every need it can meet at all.
        private static int MostUseful(Nutrition each, Nutrition need) => Math.Max(
            each.Energy > 0f ? Needed(each.Energy, need.Energy) : 0, Math.Max(
            each.Protein > 0f ? Needed(each.Protein, need.Protein) : 0,
            each.Vitamins > 0f ? Needed(each.Vitamins, need.Vitamins) : 0));
    }

    /// <summary>What part-used supplies cost to fill (docs/SuppliesRefresh.md, 5), in the port's base price.</summary>
    public static class SuppliesPrices
    {
        /// <summary>Emptier than this, a barrel counts as empty.</summary>
        public const double Empty = 0.999;

        /// <summary>
        /// Filling barrels. Empty ones are bought whole, each raising the next one's price; part-used ones pay the
        /// missing part of the first price and take nothing from the port.
        /// </summary>
        /// <param name="missing">How much of each barrel is missing, 0 to 1.</param>
        /// <param name="priceAfter">The price of a full barrel once this many have been bought.</param>
        /// <param name="available">How many full barrels the port will sell.</param>
        /// <param name="filled">Which barrels that fills: every part-used one, and empty ones while there are any for sale.</param>
        /// <param name="whole">Full barrels that leave the port's supply.</param>
        public static double Barrels(IList<double> missing, Func<int, double> priceAfter, int available, out bool[] filled, out int whole)
        {
            double cost = 0.0;
            whole = 0;
            filled = new bool[missing.Count];
            for (int i = 0; i < missing.Count; i++)
            {
                if (missing[i] <= 0.0)
                    continue;
                if (missing[i] < Empty)
                {
                    cost += missing[i] * priceAfter(0);
                    filled[i] = true;
                }
                else if (whole < available)
                {
                    cost += priceAfter(whole);
                    whole++;
                    filled[i] = true;
                }
            }
            return cost;
        }

        /// <summary>
        /// Pieces sold by the crate: each whole crate's worth is bought as one, raising the next one's price; the rest
        /// pay their part of the first price and take nothing from the port.
        /// </summary>
        public static double Pieces(int pieces, int perCrate, Func<int, double> priceAfter, out int whole)
        {
            whole = perCrate > 0 ? pieces / perCrate : 0;
            double cost = perCrate > 0 ? (pieces - whole * perCrate) / (double)perCrate * priceAfter(0) : 0.0;
            for (int i = 0; i < whole; i++)
                cost += priceAfter(i);
            return cost;
        }

        /// <summary>The bill in the port's coin: rounded once, and never nothing for something.</summary>
        public static int InCoin(double basePrice, double coinsPerUnit) =>
            basePrice <= 0.0 ? 0 : Math.Max(1, (int)Math.Round(basePrice * coinsPerUnit, MidpointRounding.AwayFromZero));
    }

    /// <summary>The quartermaster's words for a quote; the figures are in the conversation, not the spoken lines.</summary>
    public static class SuppliesWords
    {
        /// <summary>"rum", "rum or oil", "rum, oil or candles".</summary>
        public static string Any(IList<string> names) =>
            names.Count == 0 ? "" : names.Count == 1 ? names[0]
                : string.Join(", ", names.Take(names.Count - 1).ToArray()) + " or " + names[names.Count - 1];

        public static string Quote(int total, int purse, string coin, bool anythingToBuy, bool anythingWanted, IList<string> remarks, string title = PlayerTitles.Default)
        {
            string said = !anythingWanted ? "We want for nothing, " + title + "."
                : !anythingToBuy ? "I can't get us anything here, " + title + "."
                : total > purse ? "Resupply is " + total + " " + coin + ", " + title + ", and we've only " + purse + "."
                : "Resupply will run us " + total + " " + coin + ", " + title + ".";
            return WithRemarks(said, remarks);
        }

        /// <summary>What the quartermaster says of a resupply made without asking.</summary>
        public static string Report(int total, int purse, string coin, bool anythingToBuy, bool bought, IList<string> remarks) =>
            WithRemarks(!anythingToBuy ? "I couldn't get us anything here."
                : bought ? "Supplies came to " + total + " " + coin + "."
                : "Supplies would be " + total + " " + coin + " and we've only " + purse + ", so I bought nothing.", remarks);

        private static string WithRemarks(string said, IList<string> remarks) =>
            remarks.Count == 0 ? said : said + " " + string.Join(" ", remarks.ToArray());
    }
}
