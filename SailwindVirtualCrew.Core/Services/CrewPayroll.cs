using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>The player's money, as the payroll sees it (port; the plugin implements it over PlayerGold).</summary>
    public interface IPurse
    {
        /// <summary>Coins of a currency (0-3) the player holds.</summary>
        int Balance(int currency);
        /// <summary>Takes coins the player holds; never more than <see cref="Balance"/>.</summary>
        void Take(int currency, int amount);
        /// <summary>Shows a payment in the game's day log and money notification (negative: money out).</summary>
        void Record(int amount, int currency);
    }

    /// <summary>Converts an amount between currencies at today's rates (port; the plugin uses CurrencyMarket).</summary>
    public interface ICurrencyExchange
    {
        int Convert(int amount, int fromCurrency, int toCurrency);
    }

    /// <summary>One trade good the crew may earn a share of: what it cost, and what it sold for.</summary>
    public sealed class CargoPayRecord
    {
        public int InstanceId;
        public int PrefabIndex;
        public int PurchasePrice;
        public int PurchaseCurrency;
        public int PurchaseDay;
        /// <summary>The port it was bought at (null in saves from before it was recorded).</summary>
        public string PurchasePort;
        /// <summary>The port the trade plan it was bought for sells at; null when it wasn't bought by a plan (or before this was recorded).</summary>
        public int? PlanPort;
        public string PlanPortName;
        public int SalePrice;
        public int SaleCurrency;
        public int SaleDay;
        public int Profit;
        public int SharePaid;
        public bool Sold;
    }

    /// <summary>
    /// Crew pay (architecture step 6, the first service out of the manager): a daily salary per crewman, and a share
    /// of the profit on every trade good bought and later sold, each role earning its percentage. Pays what the
    /// player can afford and keeps the totals for the roster window.
    /// </summary>
    public sealed class CrewPayroll
    {
        public const int CurrencyCount = 4;

        /// <summary>
        /// A crewman's daily salary in each currency (0 Al'Ankh Lions, 1 Emerald Dragons, 2 Aestrin Crowns, 3 Gold
        /// Lions); 0 means the crew won't take that coin.
        /// </summary>
        public static readonly int[] SalaryPerCrewPerDayByCurrency = { 10, 80, 20, 0 };

        /// <summary>
        /// CurrencyMarket.currentPrices on a fresh save (coins per base price unit; read from the game's scene in
        /// 0.41.1). The crew judge which coin the player has most of at these rates, not today's, and ignore the fee.
        /// </summary>
        public static readonly float[] StartingCurrencyPrices = { 0.22f, 1.9f, 0.5f, 0.006f };

        private readonly IPurse _purse;
        private readonly ICurrencyExchange _exchange;
        private readonly Dictionary<int, CargoPayRecord> _records = new Dictionary<int, CargoPayRecord>();

        public CrewPayroll(IPurse purse, ICurrencyExchange exchange)
        {
            _purse = purse ?? throw new ArgumentNullException(nameof(purse));
            _exchange = exchange ?? throw new ArgumentNullException(nameof(exchange));
        }

        public int[] TotalSalaryPaidByCurrency { get; private set; } = new int[CurrencyCount];
        public int[] TotalSharePaidByCurrency { get; private set; } = new int[CurrencyCount];
        public IReadOnlyDictionary<int, CargoPayRecord> Records => _records;

        /// <summary>
        /// Paydays in a row the purse couldn't cover every crewman's salary (docs/CrewPay.md); 0 once a day is paid in full.
        /// </summary>
        public int UnpaidDays { get; private set; }

        /// <summary>The game day the crew last had a share of a profit paid to them; -1 when never.</summary>
        public int LastShareDay { get; private set; } = -1;

        /// <summary>Whole days since the crew's last profit share on <paramref name="today"/>; null when they have never had one.</summary>
        public int? DaysSinceShare(int today) => LastShareDay < 0 ? (int?)null : Math.Max(0, today - LastShareDay);

        public static bool IsSupportedCurrency(int currency) => currency >= 0 && currency < CurrencyCount;

        /// <summary>A crewman's daily salary in <paramref name="currency"/>; 0 if the crew won't take it.</summary>
        public static int SalaryPerCrewPerDay(int currency) =>
            IsSupportedCurrency(currency) ? SalaryPerCrewPerDayByCurrency[currency] : 0;

        /// <summary>
        /// The coin the next salary is drawn from: of the coins the crew take, the one the player holds the most of
        /// by value at the starting exchange rates. Ties (an empty purse included) go to the lower currency index.
        /// </summary>
        public int SalaryCurrency => SalaryCurrencyOf(_purse.Balance);

        private static int SalaryCurrencyOf(Func<int, int> balance)
        {
            int best = 0;
            float bestValue = -1f;
            for (int c = 0; c < CurrencyCount; c++)
            {
                if (SalaryPerCrewPerDayByCurrency[c] <= 0)
                    continue;
                float value = Math.Max(0, balance(c)) / StartingCurrencyPrices[c];
                if (value > bestValue)
                {
                    best = c;
                    bestValue = value;
                }
            }
            return best;
        }

        /// <summary>
        /// Whether spending <paramref name="amount"/> of a coin would leave too little to pay <paramref name="crewCount"/>
        /// crew in full for the next <paramref name="days"/> days, each day's pay drawn as <see cref="PayDailySalaries"/>
        /// draws it. Coin the crew won't take is never part of the reserve.
        /// </summary>
        public bool BreaksReserve(int days, int crewCount, int currency, int amount)
        {
            if (days <= 0 || crewCount <= 0 || amount <= 0 || SalaryPerCrewPerDay(currency) <= 0)
                return false;
            var left = new int[CurrencyCount];
            for (int c = 0; c < CurrencyCount; c++)
                left[c] = _purse.Balance(c);
            left[currency] -= amount;
            for (int day = 0; day < days; day++)
            {
                int coin = SalaryCurrencyOf(c => left[c]);
                left[coin] -= crewCount * SalaryPerCrewPerDayByCurrency[coin];
                if (left[coin] < 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// A new day: each crewman's salary in <see cref="SalaryCurrency"/>, as far as the player's purse goes.
        /// Returns what was paid, in that currency. A day paid short adds to <see cref="UnpaidDays"/>; a day paid in
        /// full (or with nobody to pay) clears it.
        /// </summary>
        public int PayDailySalaries(int crewCount)
        {
            int currency = SalaryCurrency;
            int perCrew = SalaryPerCrewPerDay(currency);
            int paid = 0;
            for (int i = 0; i < crewCount; i++)
            {
                int balance = _purse.Balance(currency);
                if (balance <= 0)
                    break;
                int salary = Math.Min(perCrew, balance);
                _purse.Take(currency, salary);
                paid += salary;
            }
            UnpaidDays = crewCount > 0 && paid < crewCount * perCrew ? UnpaidDays + 1 : 0;
            if (paid <= 0)
                return 0;
            TotalSalaryPaidByCurrency[currency] += paid;
            _purse.Record(-paid, currency);
            return paid;
        }

        public void RecordPurchase(int instanceId, int prefabIndex, int price, int currency, int day, string port = null)
        {
            if (instanceId <= 0 || price <= 0 || !IsSupportedCurrency(currency))
                return;
            _records[instanceId] = new CargoPayRecord
            {
                InstanceId = instanceId,
                PrefabIndex = prefabIndex,
                PurchasePrice = price,
                PurchaseCurrency = currency,
                PurchaseDay = day,
                PurchasePort = port,
            };
        }

        /// <summary>A tracked good was bought by a trade plan: it is meant for the port the plan sells at.</summary>
        public void BindToPlan(int instanceId, int port, string portName)
        {
            if (!_records.TryGetValue(instanceId, out var record) || record.Sold)
                return;
            record.PlanPort = port;
            record.PlanPortName = portName;
        }

        /// <summary>The record of a good still to be sold by the plan it was bought for; null for any other.</summary>
        public CargoPayRecord PlanRecord(int instanceId) =>
            _records.TryGetValue(instanceId, out var record) && !record.Sold && record.PlanPort.HasValue ? record : null;

        /// <summary>Some good bought by a plan is still unsold.</summary>
        public bool AnyPlanCargo => _records.Values.Any(r => !r.Sold && r.PlanPort.HasValue);

        /// <summary>
        /// A tracked good was sold: the crew get their shares of the profit (each role's percentage, rounded up per
        /// crewman), as far as the purse goes. Returns the share paid; 0 for goods not bought while tracked.
        /// </summary>
        public int RecordSale(int instanceId, int salePrice, int saleCurrency, int day, IEnumerable<int> crewSharePercents)
        {
            if (instanceId <= 0 || salePrice <= 0 || !IsSupportedCurrency(saleCurrency))
                return 0;
            if (!_records.TryGetValue(instanceId, out var record) || record.Sold)
                return 0;

            int profit = salePrice - _exchange.Convert(record.PurchasePrice, record.PurchaseCurrency, saleCurrency);
            int sharePaid = 0;
            var shares = (crewSharePercents ?? Enumerable.Empty<int>()).ToList();
            if (profit > 0 && shares.Count > 0)
            {
                // Float arithmetic, as Unity's Mathf.CeilToInt did, so the amounts are the same as before step 6.
                int owed = shares.Sum(percent => (int)Math.Ceiling(profit * percent * 0.01f));
                int balance = _purse.Balance(saleCurrency);
                sharePaid = owed <= 0 || balance <= 0 ? 0 : Math.Min(owed, balance);
                if (sharePaid > 0)
                {
                    _purse.Take(saleCurrency, sharePaid);
                    TotalSharePaidByCurrency[saleCurrency] += sharePaid;
                    _purse.Record(-sharePaid, saleCurrency);
                    LastShareDay = Math.Max(LastShareDay, day);
                }
            }

            record.SalePrice = salePrice;
            record.SaleCurrency = saleCurrency;
            record.SaleDay = day;
            record.Profit = profit;
            record.SharePaid = sharePaid;
            record.Sold = true;
            return sharePaid;
        }

        /// <summary>A tracked good was destroyed before it sold.</summary>
        public void Forget(int instanceId)
        {
            if (_records.TryGetValue(instanceId, out var record) && !record.Sold)
                _records.Remove(instanceId);
        }

        /// <summary>"12 Lions / 3 Crowns", or "0"; <paramref name="symbol"/> names each currency.</summary>
        public string SharePaySummary(Func<int, string> symbol)
        {
            var parts = new List<string>();
            for (int i = 0; i < TotalSharePaidByCurrency.Length; i++)
                if (TotalSharePaidByCurrency[i] > 0)
                    parts.Add(TotalSharePaidByCurrency[i] + " " + symbol(i));
            return parts.Count == 0 ? "0" : string.Join(" / ", parts.ToArray());
        }

        /// <param name="totalSalaryPaidByCurrency">Salary paid in each currency; null in saves from before salaries
        /// could be paid in other coins, when <paramref name="legacyTotalSalaryPaid"/> (all Al'Ankh Lions) is used.</param>
        /// <param name="unpaidDays">Saved <see cref="UnpaidDays"/>; 0 in older saves.</param>
        /// <param name="lastShareDay">Saved <see cref="LastShareDay"/>; null in older saves, when the latest sale record
        /// that paid a share stands in for it.</param>
        public void Restore(int legacyTotalSalaryPaid, int[] totalSalaryPaidByCurrency, int[] totalSharePaidByCurrency,
            IEnumerable<CargoPayRecord> records, int unpaidDays = 0, int? lastShareDay = null)
        {
            TotalSalaryPaidByCurrency = ClampedPerCurrency(totalSalaryPaidByCurrency);
            if (totalSalaryPaidByCurrency == null)
                TotalSalaryPaidByCurrency[0] = Math.Max(0, legacyTotalSalaryPaid);
            TotalSharePaidByCurrency = ClampedPerCurrency(totalSharePaidByCurrency);
            _records.Clear();
            if (records != null)
                foreach (var r in records)
                    if (r != null && r.InstanceId > 0)
                        _records[r.InstanceId] = r;
            UnpaidDays = Math.Max(0, unpaidDays);
            LastShareDay = lastShareDay ?? _records.Values.Where(r => r.Sold && r.SharePaid > 0).Select(r => r.SaleDay).DefaultIfEmpty(-1).Max();
            if (LastShareDay < 0)
                LastShareDay = -1;
        }

        private static int[] ClampedPerCurrency(int[] amounts)
        {
            var result = new int[CurrencyCount];
            if (amounts != null)
                for (int i = 0; i < CurrencyCount && i < amounts.Length; i++)
                    result[i] = Math.Max(0, amounts[i]);
            return result;
        }
    }
}
