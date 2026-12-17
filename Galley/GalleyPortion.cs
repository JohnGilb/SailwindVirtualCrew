using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the steward brings the Captain (docs/Galley.md): a mugful poured from the kettle, a cup drawn from a barrel
    /// or bottle, a bowlful ladled from the soup pot, or a food item. Taken out of where it came from when served;
    /// the Captain takes it sip by sip (or in one bite), and whatever is left goes back.
    /// </summary>
    internal abstract class GalleyPortion
    {
        protected const string Phase = "Galley";

        /// <summary>What it is, as said aloud ("coffee", "soup", "rum", "goat cheese").</summary>
        internal abstract string Name { get; }
        internal abstract DiningCategory Category { get; }
        /// <summary>Drunk (raised and tipped) rather than eaten.</summary>
        internal virtual bool IsDrink => true;
        /// <summary>Sips (or bites) still in it.</summary>
        internal abstract int SipsLeft { get; }
        /// <summary>One sip or bite to the Captain, with what the game gives for it.</summary>
        internal abstract void Sip();
        /// <summary>Where what's left goes back to (walked to), or null when nothing goes back that way.</summary>
        internal abstract Vector3? Home { get; }
        /// <summary>What's left goes back where it came from (at once; nothing if there's nothing left).</summary>
        internal abstract void PutBack();

        /// <summary>All of it, at once: set before the Captain rather than offered.</summary>
        internal void TakeAll()
        {
            int guard = 64;
            while (SipsLeft > 0 && guard-- > 0)
                Sip();
        }

        protected static void Feedback(bool sound = true)
        {
            if (PlayerNeeds.instance != null)
                PlayerNeeds.instance.eatCooldown = 0.5f;
            PlayerNeedsUI.instance?.ShowFeedback();
            if (sound && Refs.playerMouthCol)
                Refs.playerMouthCol.PlayDrinkSound();
        }

        protected static void Drink(int liquid, float units)
        {
            var effect = GalleyRules.EffectOf(liquid);
            PlayerNeeds.water += effect.Hydration * units;
            PlayerNeeds.alcohol += effect.Alcohol * units;
            PlayerNeeds.sleep += effect.Energy * units;
        }
    }

    /// <summary>Brewed coffee or tea poured from the kettle (ShipItemKettle.PourTea); undrunk, back in, still brewed.</summary>
    internal sealed class KettlePortion : GalleyPortion
    {
        private readonly ShipItemKettle _kettle;
        private readonly int _liquid;
        private float _units;

        private KettlePortion(ShipItemKettle kettle, int liquid, float units)
        {
            _kettle = kettle;
            _liquid = liquid;
            _units = units;
        }

        /// <summary>Pours <paramref name="units"/> of brewed <paramref name="liquid"/>, or null if it hasn't that much.</summary>
        internal static KettlePortion Pour(ShipItemKettle kettle, int liquid, float units)
        {
            const float slack = 0.01f;
            if (!kettle || kettle.currentCookedTeaAmount < units - slack || kettle.currentWater < units - slack
                || (int)kettle.currentTeaType != liquid)
                return null;
            // The last of a kettle can be a hair under a whole unit.
            units = Mathf.Min(units, kettle.currentCookedTeaAmount, kettle.currentWater);
            kettle.currentWater -= units;
            kettle.currentTeaAmount = Mathf.Max(0f, kettle.currentTeaAmount - units);
            kettle.currentCookedTeaAmount = Mathf.Max(0f, kettle.currentCookedTeaAmount - units);
            kettle.UpdateLookText();
            kettle.itemRigidbodyC?.UpdateMass();
            return new KettlePortion(kettle, liquid, units);
        }

        internal override string Name => GalleyRules.DrinkName(_liquid);
        internal override DiningCategory Category => DiningCategory.Stimulants;
        internal override int SipsLeft => _units > 0.01f ? Mathf.CeilToInt(_units - 0.01f) : 0;
        internal override Vector3? Home => _units > 0.01f && _kettle ? _kettle.transform.position : (Vector3?)null;

        internal override void Sip()
        {
            float units = Mathf.Min(1f, _units);
            if (units <= 0f)
                return;
            Feedback();
            Drink(_liquid, units);
            _units -= units;
        }

        internal override void PutBack()
        {
            float units = _units;
            _units = 0f;
            if (units <= 0.01f || !_kettle || ((int)_kettle.currentTeaType != _liquid && _kettle.currentTeaAmount > 0f))
                return;
            units = Mathf.Min(units, Mathf.Max(0f, _kettle.GetCapacity() - _kettle.currentWater));
            _kettle.currentWater += units;
            _kettle.currentTeaType = (LiquidType)_liquid;
            _kettle.currentTeaAmount += units;
            _kettle.currentCookedTeaAmount += units;
            _kettle.UpdateLookText();
            _kettle.itemRigidbodyC?.UpdateMass();
            CrewDebugLog.Debug(Phase, units + " " + Name + " back in '" + _kettle.name + "'");
        }
    }

    /// <summary>
    /// Water, rum, wine... drawn from a barrel or bottle (as ShipItemBottle.Drink takes it, unit by unit); a big draught
    /// may be drawn from several bottles of the same drink.
    /// </summary>
    internal sealed class BottlePortion : GalleyPortion
    {
        // Where it was drawn from, and how much from each (what's left goes back, last drawn first).
        private readonly System.Collections.Generic.List<Source> _sources = new System.Collections.Generic.List<Source>();
        private readonly int _liquid;
        private float _units;

        private struct Source
        {
            internal ShipItemBottle Bottle;
            internal float Units;
        }

        private BottlePortion(int liquid)
        {
            _liquid = liquid;
        }

        /// <summary>Draws up to <paramref name="units"/> whole units of what the bottle holds, or null if it's empty.</summary>
        internal static BottlePortion Draw(ShipItemBottle bottle, float units)
        {
            if (!bottle || bottle.health < 1f || bottle.amount < 1f)
                return null;
            var portion = new BottlePortion(Mathf.RoundToInt(bottle.amount));
            return portion.DrawMore(bottle, units) ? portion : null;
        }

        /// <summary>Draws up to <paramref name="units"/> more whole units from <paramref name="bottle"/>, if it holds the same drink.</summary>
        internal bool DrawMore(ShipItemBottle bottle, float units)
        {
            if (!bottle || bottle.health < 1f || Mathf.RoundToInt(bottle.amount) != _liquid)
                return false;
            units = Mathf.Min(Mathf.Floor(units), Mathf.Floor(bottle.health));
            if (units < 1f)
                return false;
            bottle.health -= units;
            if (bottle.health <= 0f)
                bottle.EmptyBottle();
            else
                bottle.UpdateLookText();
            bottle.itemRigidbodyC?.UpdateMass();
            _sources.Add(new Source { Bottle = bottle, Units = units });
            _units += units;
            return true;
        }

        private ShipItemBottle LastBottle => _sources.Count > 0 ? _sources[_sources.Count - 1].Bottle : null;

        internal int Liquid => _liquid;
        internal override string Name => GalleyRules.DrinkName(_liquid);
        internal override DiningCategory Category =>
            _liquid == GalleyRules.Water ? DiningCategory.Water
            : GalleyRules.IsAlcohol(_liquid) ? DiningCategory.Alcohol
            : DiningCategory.Stimulants;
        internal override int SipsLeft => _units > 0.01f ? Mathf.CeilToInt(_units - 0.01f) : 0;
        internal override Vector3? Home => _units > 0.01f && LastBottle ? LastBottle.transform.position : (Vector3?)null;

        internal override void Sip()
        {
            float units = Mathf.Min(1f, _units);
            if (units <= 0f)
                return;
            Feedback();
            Drink(_liquid, units);
            _units -= units;
        }

        internal override void PutBack()
        {
            float units = _units;
            _units = 0f;
            // Last drawn first, each up to what came out of it.
            for (int i = _sources.Count - 1; i >= 0 && units > 0.01f; i--)
            {
                var bottle = _sources[i].Bottle;
                if (!bottle)
                    continue;
                if (bottle.health > 0f && Mathf.RoundToInt(bottle.amount) != _liquid)
                    continue; // filled with something else meanwhile
                float back = Mathf.Min(units, _sources[i].Units, bottle.GetCapacity() - bottle.health);
                if (back <= 0.01f)
                    continue;
                bottle.amount = _liquid;
                bottle.health += back;
                bottle.UpdateLookText();
                bottle.itemRigidbodyC?.UpdateMass();
                units -= back;
                CrewDebugLog.Debug(Phase, back + " " + Name + " back in '" + bottle.name + "'");
            }
            // Anything else is poured away.
        }
    }

    /// <summary>
    /// A bowlful ladled from the soup pot: a share of all that is in it. Drunk as ShipItemSoup.DrinkOrSpill drinks it,
    /// two units of water a sip; what's left goes back in the pot.
    /// </summary>
    internal sealed class SoupPortion : GalleyPortion
    {
        private readonly ShipItemSoup _pot;
        private float _water, _energy, _uncooked, _vitamins, _protein, _spoiled, _salted;

        private SoupPortion(ShipItemSoup pot)
        {
            _pot = pot;
        }

        /// <summary>Takes <paramref name="share"/> (0-1) of everything in the pot; null if the pot is empty.</summary>
        internal static SoupPortion Ladle(ShipItemSoup pot, float share)
        {
            if (!pot || pot.currentWater <= 0f || share <= 0f)
                return null;
            share = Mathf.Clamp01(share);
            var p = new SoupPortion(pot)
            {
                _water = pot.currentWater * share,
                _energy = pot.currentEnergy * share,
                _uncooked = pot.currentUncookedEnergy * share,
                _vitamins = pot.currentVitamins * share,
                _protein = pot.currentProtein * share,
                _spoiled = pot.currentSpoiled * share,
                _salted = pot.currentSalted * share,
            };
            pot.currentWater -= p._water;
            pot.currentEnergy -= p._energy;
            pot.currentUncookedEnergy -= p._uncooked;
            pot.currentVitamins -= p._vitamins;
            pot.currentProtein -= p._protein;
            pot.currentSpoiled -= p._spoiled;
            pot.currentSalted -= p._salted;
            if (share >= 1f)
            {
                pot.currentWater = pot.currentEnergy = pot.currentUncookedEnergy = 0f;
                pot.currentVitamins = pot.currentProtein = pot.currentSpoiled = pot.currentSalted = 0f;
            }
            pot.UpdateLookText();
            pot.itemRigidbodyC?.UpdateMass();
            return p;
        }

        internal override string Name => "soup";
        internal override DiningCategory Category => DiningCategory.Soup;
        internal override int SipsLeft => _water > 0.01f ? Mathf.CeilToInt(_water / SoupRules.WaterPerSip - 0.01f) : 0;
        internal override Vector3? Home => _water > 0.01f && _pot ? _pot.transform.position : (Vector3?)null;
        /// <summary>The hunger it holds, for the log.</summary>
        internal float Hunger => SoupRules.HungerOf(_energy, _energy + _uncooked > 0f ? _energy / (_energy + _uncooked) : 1f);

        internal override void Sip()
        {
            if (_water <= 0f)
                return;
            float water = Mathf.Min(_water, SoupRules.WaterPerSip);
            float k = water / _water;
            float energy = _energy * k, uncooked = _uncooked * k, vitamins = _vitamins * k, protein = _protein * k;
            float total = _energy + _uncooked;
            float bonus = Mathf.Lerp(1f, SoupRules.CookedBonus, total > 0f ? _energy / total : 0f);
            float spoiledShare = total > 0f ? _spoiled / total : 0f;
            if (spoiledShare > 0.9f)
            {
                // ShipItemSoup.DrinkOrSpill: a soup gone off makes the Captain sick.
                float t = Mathf.InverseLerp(0.9f, 1f, spoiledShare);
                energy = Mathf.Lerp(energy, -energy * 3f, t);
                protein = Mathf.Lerp(protein, 0f, t);
                vitamins = Mathf.Lerp(vitamins, 0f, t);
            }

            Feedback();
            PlayerNeeds.water += GalleyRules.EffectOf(GalleyRules.Water).Hydration * water;
            PlayerNeeds.food += energy * SoupRules.HungerPerEnergy * bonus;
            PlayerNeeds.vitamins += vitamins * bonus;
            PlayerNeeds.protein += protein * bonus;

            _spoiled -= _spoiled * k;
            _salted -= _salted * k;
            _water -= water;
            _energy -= _energy * k;
            _uncooked -= _uncooked * k;
            _vitamins -= _vitamins * k;
            _protein -= _protein * k;
            if (_water <= 0.01f)
                _water = _energy = _uncooked = _vitamins = _protein = _spoiled = _salted = 0f;
        }

        internal override void PutBack()
        {
            if (_water <= 0.01f || !_pot)
            {
                _water = 0f;
                return;
            }
            _pot.currentWater = Mathf.Min(_pot.GetCapacity(), _pot.currentWater + _water);
            _pot.currentEnergy += _energy;
            _pot.currentUncookedEnergy += _uncooked;
            _pot.currentVitamins += _vitamins;
            _pot.currentProtein += _protein;
            _pot.currentSpoiled += _spoiled;
            _pot.currentSalted += _salted;
            _pot.UpdateLookText();
            _pot.itemRigidbodyC?.UpdateMass();
            CrewDebugLog.Debug(Phase, _water.ToString("0.#") + " soup back in '" + _pot.name + "'");
            _water = _energy = _uncooked = _vitamins = _protein = _spoiled = _salted = 0f;
        }
    }

    /// <summary>
    /// A food item the steward carries to the Captain (the real one): one bite eats it (ShipItemFood.EatFood). Not
    /// eaten, the steward takes it back where it came from (<see cref="GalleyTask"/> returns what it carries).
    /// </summary>
    internal sealed class FoodPortion : GalleyPortion
    {
        private readonly GalleyTask _task;
        private ShipItemFood _food;
        private readonly string _name;

        internal FoodPortion(GalleyTask task, ShipItemFood food)
        {
            _task = task;
            _food = food;
            _name = FoodName(food);
        }

        internal override string Name => _name;
        internal override DiningCategory Category => DiningCategory.Food;
        internal override bool IsDrink => false;
        internal override int SipsLeft => _food ? 1 : 0;
        internal override Vector3? Home => null;

        internal override void Sip()
        {
            if (!_food)
                return;
            var food = _food;
            _food = null;
            // Eaten: the steward no longer holds it (EatFood destroys it).
            _task.ForgetCarried(food);
            if (PlayerNeeds.instance != null)
                PlayerNeeds.instance.eatCooldown = 0f;
            StoredGoods.MakeSingle(food);
            food.EatFood();
        }

        internal override void PutBack() { }

        internal static string FoodName(ShipItem food)
        {
            if (!food)
                return "food";
            string name = !string.IsNullOrEmpty(food.name) ? food.name : "food";
            int paren = name.IndexOf('(');
            if (paren > 0)
                name = name.Substring(0, paren);
            return name.Trim().ToLowerInvariant();
        }
    }
}
