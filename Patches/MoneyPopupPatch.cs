using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The coin that pops up when money changes hands. The game has one, in the middle of the view, so of two amounts at
    /// once (a sale and the crew's share of it) only the last is seen. Here money gained pops up left of the middle and
    /// money spent right of it, each with its own coin. Amounts on the same side at the same moment are added up, or
    /// shown one after the other when they are in different coins.
    /// </summary>
    [HarmonyPatch(typeof(MoneyNotification), nameof(MoneyNotification.PlayNotif))]
    internal static class MoneyPopupPatch
    {
        /// <summary>How far each coin is from the middle; a coin is 0.045 wide, and five digits a little more.</summary>
        private const float SideOffset = 0.038f;
        /// <summary>Amounts this close together (seconds) belong to the same event.</summary>
        private const float SameMoment = 0.25f;

        private static readonly AccessTools.FieldRef<MoneyNotification, Vector3> InitialPos =
            AccessTools.FieldRefAccess<MoneyNotification, Vector3>("initialPos");

        private static MoneyNotification _game;
        private static Vector3 _home;
        private static Side _gains, _debits;
        // Set while a side plays its own coin, so that the call goes through to the game's method.
        private static bool _playing;

        private static bool Prefix(MoneyNotification __instance, int amount, int currency)
        {
            if (_playing || amount == 0 || __instance != MoneyNotification.instance)
                return true;
            if (_game != __instance || !_debits.Coin)
                Build(__instance);
            (amount > 0 ? _gains : _debits).Add(amount, currency);
            return false;
        }

        /// <summary>The game's own coin shows the gains, and a copy of it the debits.</summary>
        private static void Build(MoneyNotification game)
        {
            Restore();
            _game = game;
            _home = InitialPos(game);

            var copy = Object.Instantiate(game, game.transform.parent);
            MoneyNotification.instance = game; // the copy's Awake took its place
            copy.name = "money notif UI (debits)";
            // Copied in the middle of a popup, it would carry on with that one.
            foreach (var tween in copy.GetComponentsInChildren<JuiceboxHelper>(true))
                Object.DestroyImmediate(tween);
            copy.notif.transform.localScale = Vector3.zero;

            InitialPos(game) = _home + Vector3.left * SideOffset;
            InitialPos(copy) = _home + Vector3.right * SideOffset;
            _gains = new Side(game);
            _debits = new Side(copy);
        }

        /// <summary>Gives the game its single coin back (also before a hot reload).</summary>
        internal static void Restore()
        {
            if (_game)
            {
                InitialPos(_game) = _home;
                _game.transform.localPosition = _home;
            }
            if (_debits != null && _debits.Coin)
                Object.Destroy(_debits.Coin.gameObject);
            _game = null;
            _gains = _debits = null;
        }

        /// <summary>Shows what is waiting for its turn, once the coin before it has gone.</summary>
        [HarmonyPatch(typeof(MoneyNotification), "Update")]
        private static class NextInLine
        {
            private static void Postfix(MoneyNotification __instance)
            {
                if (_gains != null && __instance == _gains.Coin)
                    _gains.ShowNext();
                else if (_debits != null && __instance == _debits.Coin)
                    _debits.ShowNext();
            }
        }

        private sealed class Side
        {
            internal readonly MoneyNotification Coin;
            private readonly List<Amount> _waiting = new List<Amount>();
            private Amount _shown;

            internal Side(MoneyNotification coin) => Coin = coin;

            internal void Add(int coins, int currency)
            {
                float now = Time.unscaledTime;
                if (_shown != null && _shown.Joins(currency, now))
                {
                    _shown.Coins += coins;
                    Write();
                    return;
                }
                foreach (var waiting in _waiting)
                    if (waiting.Joins(currency, now))
                    {
                        waiting.Coins += coins;
                        return;
                    }

                var amount = new Amount { Coins = coins, Currency = currency, At = now };
                // A later amount takes the coin over at once, as in the game; one of the same moment waits.
                if (_waiting.Count > 0 || (_shown != null && now - _shown.At < SameMoment))
                    _waiting.Add(amount);
                else
                    Show(amount);
            }

            internal void ShowNext()
            {
                if (_waiting.Count == 0 || Time.unscaledTime - _shown.At < SameMoment || Coin.notif.transform.localScale.x > 0.01f)
                    return;
                var next = _waiting[0];
                _waiting.RemoveAt(0);
                Show(next);
            }

            private void Show(Amount amount)
            {
                _shown = amount;
                _playing = true;
                try
                {
                    Coin.PlayNotif(amount.Coins, amount.Currency);
                }
                finally
                {
                    _playing = false;
                }
                Write();
            }

            // The game writes a debit with two minus signs.
            private void Write() => Coin.text.text = (_shown.Coins > 0 ? "+" : "") + _shown.Coins;
        }

        private sealed class Amount
        {
            internal int Coins;
            internal int Currency;
            internal float At;

            internal bool Joins(int currency, float now) => Currency == currency && now - At < SameMoment;
        }
    }
}
