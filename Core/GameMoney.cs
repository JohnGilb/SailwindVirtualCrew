using System;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>The payroll's ports over the game: the player's coins (PlayerGold), the day log and money popups, and
    /// today's exchange rates (CurrencyMarket). Behaviour unchanged from when the manager did this itself.</summary>
    internal sealed class GameMoney : IPurse, ICurrencyExchange
    {
        public int Balance(int currency) =>
            PlayerGold.currency != null && currency >= 0 && currency < PlayerGold.currency.Length
                ? PlayerGold.currency[currency]
                : 0;

        public void Take(int currency, int amount)
        {
            if (amount <= 0 || PlayerGold.currency == null || currency < 0 || currency >= PlayerGold.currency.Length)
                return;
            PlayerGold.currency[currency] -= Math.Min(amount, PlayerGold.currency[currency]);
        }

        public void Record(int amount, int currency)
        {
            if (DayLogs.instance != null && DayLogs.instance.dayLogs != null && DayLogs.instance.dayLogs.Length > currency)
                DayLogs.instance.dayLogs[currency].LogTransaction(amount, TransactionCategory.other);
            if (MoneyNotification.instance != null)
                MoneyNotification.instance.PlayNotif(amount, currency);
        }

        public int Convert(int amount, int fromCurrency, int toCurrency)
        {
            if (amount <= 0 || fromCurrency == toCurrency || CurrencyMarket.instance == null)
                return amount;
            if (!CrewPayroll.IsSupportedCurrency(fromCurrency) || !CrewPayroll.IsSupportedCurrency(toCurrency))
                return amount;

            var prices = CurrencyMarket.instance.currentPrices;
            if (prices == null || prices.Length <= Math.Max(fromCurrency, toCurrency) || prices[fromCurrency] <= 0f)
                return amount;

            float rawValue = amount / prices[fromCurrency];
            return Mathf.RoundToInt(rawValue * prices[toCurrency]);
        }
    }
}
