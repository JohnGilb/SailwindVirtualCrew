using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    internal enum GalleyStepResult
    {
        Running,
        Done,
        Failed,
    }

    /// <summary>
    /// One thing a steward does in the galley, as part of a <see cref="GalleyTask"/>. A step usually walks somewhere in
    /// <see cref="Begin"/> and acts on arrival in <see cref="Tick"/> (once a second).
    /// </summary>
    internal abstract class GalleyStep
    {
        internal string FailReason { get; private set; }
        /// <summary>Set by <see cref="Begin"/> when there is nothing to do: the task goes straight on.</summary>
        internal bool Skipped { get; set; }
        /// <summary>What the steward is doing, for lists ("fetching the kettle").</summary>
        internal virtual string Status => null;

        /// <summary>Starts the step. False (with <see cref="FailReason"/>) if it can't be done at all.</summary>
        internal abstract bool Begin(GalleyTask t);

        internal abstract GalleyStepResult Tick(GalleyTask t);

        internal virtual void Frame(GalleyTask t) { }

        protected bool Refuse(string reason)
        {
            FailReason = reason;
            return false;
        }

        protected GalleyStepResult Fail(string reason)
        {
            FailReason = reason;
            return GalleyStepResult.Failed;
        }
    }

    /// <summary>Walk to an item and take it in hand: out of an opened crate or a stove slot if it is in one.</summary>
    internal sealed class PickUpStep : GalleyStep
    {
        private readonly ShipItem _item;
        private readonly string _what;
        private readonly System.Func<bool> _stillWanted;

        /// <param name="stillWanted">Asked on arrival: whether it is still to be taken.</param>
        internal PickUpStep(ShipItem item, string what, System.Func<bool> stillWanted = null)
        {
            _item = item;
            _what = what;
            _stillWanted = stillWanted;
        }

        internal override string Status => "fetching the " + _what;

        internal override bool Begin(GalleyTask t)
        {
            if (!_item)
                return Refuse("the " + _what + " is gone");
            return t.WalkTo(GalleyInventory.Where(_item), "fetch " + _what) || Refuse("could not walk to the " + _what);
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!_item || !_item.sold || _item.held != null)
                return Fail("the " + _what + " was taken");
            if (_stillWanted != null && !_stillWanted())
                return Fail("the " + _what + " has been seen to");
            var stove = GalleyStove.StoveOf(_item.GetComponent<CookableFood>());
            if (stove && stove.held != null)
                return Fail("the stove was taken");
            if (!GalleyInventory.IsAboard(_item) && !GalleyInventory.TryGetOpenCrate(_item, out _))
                return Fail("the " + _what + " is no longer aboard");
            return t.PickUp(_item) ? GalleyStepResult.Done : Fail("could not pick up the " + _what);
        }
    }

    /// <summary>Walk to a water barrel and fill the kettle or pot being carried (as FillWater does, without its sound).</summary>
    internal sealed class FillWaterStep : GalleyStep
    {
        private readonly ShipItemBottle _barrel;
        private readonly int _units;

        internal FillWaterStep(ShipItemBottle barrel, int units)
        {
            _barrel = barrel;
            _units = units;
        }

        internal override string Status => "drawing water";

        internal override bool Begin(GalleyTask t)
        {
            if (_units <= 0)
            {
                Skipped = true;
                return true;
            }
            if (!_barrel)
                return Refuse("the water barrel is gone");
            return t.WalkTo(_barrel.transform.position, "water") || Refuse("could not walk to the water");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            var vessel = t.Carried;
            var kettle = vessel ? vessel.GetComponent<ShipItemKettle>() : null;
            var pot = vessel ? vessel.GetComponent<ShipItemSoup>() : null;
            if (!kettle && !pot)
                return Fail("nothing to fill");
            if (!_barrel || _barrel.held != null || Mathf.RoundToInt(_barrel.amount) != GalleyRules.Water || _barrel.health < 1f)
                return Fail("the water ran out");

            float capacity = kettle ? kettle.GetCapacity() : pot.GetCapacity();
            float water = kettle ? kettle.currentWater : pot.currentWater;
            int units = Mathf.Min(_units, Mathf.FloorToInt(_barrel.health), Mathf.FloorToInt(capacity - water));
            if (units < 1)
                return GalleyStepResult.Done;

            _barrel.health -= units;
            if (_barrel.health <= 0f)
                _barrel.EmptyBottle();
            else
                _barrel.UpdateLookText();
            _barrel.itemRigidbodyC?.UpdateMass();

            if (kettle)
            {
                kettle.currentWater += units;
                // Cold water cools what is in it, in proportion (ShipItemKettle.FillWater).
                var cookable = kettle.GetComponent<CookableFood>();
                if (cookable)
                    cookable.SetHeat(cookable.GetCurrentHeat() * (1f - units / capacity));
                kettle.UpdateLookText();
            }
            else
            {
                pot.currentWater += units;
                pot.UpdateLookText();
            }
            vessel.itemRigidbodyC?.UpdateMass();
            return GalleyStepResult.Done;
        }
    }

    /// <summary>Walk to a box or barrel of tea or coffee and add some to the kettle being carried.</summary>
    internal sealed class AddBrewStep : GalleyStep
    {
        private readonly ShipItemTea _source;
        private readonly int _units;

        internal AddBrewStep(ShipItemTea source, int units)
        {
            _source = source;
            _units = units;
        }

        internal override string Status => "measuring the " + (_source ? GalleyRules.DrinkName((int)_source.teaType) : "tea");

        internal override bool Begin(GalleyTask t)
        {
            if (_units <= 0)
            {
                Skipped = true;
                return true;
            }
            if (!_source)
                return Refuse("the tea is gone");
            return t.WalkTo(_source.transform.position, "brew source") || Refuse("could not walk to the tea");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            var kettle = t.Carried ? t.Carried.GetComponent<ShipItemKettle>() : null;
            if (!kettle)
                return Fail("no kettle in hand");
            if (!_source || _source.held != null || _source.amount < 1f)
                return Fail("the " + GalleyRules.DrinkName(t.Liquid) + " ran out");

            int units = Mathf.Min(_units, Mathf.FloorToInt(_source.amount));
            if (kettle.currentTeaType != _source.teaType)
            {
                // A new kind: whatever was in it before is thrown away (ShipItemKettle.InsertDrink), and nothing of it
                // counts as brewed any more.
                kettle.currentTeaAmount = 0f;
                kettle.currentCookedTeaAmount = 0f;
                kettle.currentTeaType = _source.teaType;
            }
            units = Mathf.Min(units, Mathf.FloorToInt(kettle.GetCapacity() - kettle.currentTeaAmount));
            if (units < 1)
                return GalleyStepResult.Done;
            kettle.currentTeaAmount += units;
            _source.amount -= units;
            _source.UpdateLookText();
            _source.itemRigidbodyC?.UpdateMass();
            kettle.UpdateLookText();
            kettle.itemRigidbodyC?.UpdateMass();
            return GalleyStepResult.Done;
        }
    }

    /// <summary>Walk to a stove and set what is carried (kettle, pot, food) on a free cooking place.</summary>
    internal sealed class SetOnStoveStep : GalleyStep
    {
        private readonly ShipItemStove _stove;

        internal SetOnStoveStep(ShipItemStove stove)
        {
            _stove = stove;
        }

        internal override string Status => "to the stove";

        internal override bool Begin(GalleyTask t)
        {
            if (!_stove)
                return Refuse("the stove is gone");
            return t.WalkTo(_stove.transform.position, "stove") || Refuse("could not walk to the stove");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            var cookable = t.Carried ? t.Carried.GetComponent<CookableFood>() : null;
            if (!cookable)
                return Fail("nothing to put on the stove");
            if (!_stove || _stove.held != null)
                return Fail("the stove was taken");
            if (GalleyStove.IsSmoker(_stove) && cookable is CookableFoodSoup)
                return Fail("a smoker won't take a pot");
            var slot = GalleyStove.FreeSlot(_stove);
            if (!slot)
                return Fail("no room on the stove");

            t.Release();
            cookable.InsertIntoCookTrigger(slot);
            return GalleyStepResult.Done;
        }
    }

    /// <summary>Walk to a stove with firewood in hand and put it in the fire (StoveFuelTrigger.InsertFuel lights it).</summary>
    internal sealed class FeedFireStep : GalleyStep
    {
        private readonly ShipItemStove _stove;

        internal FeedFireStep(ShipItemStove stove)
        {
            _stove = stove;
        }

        internal override string Status => "stoking the fire";

        internal override bool Begin(GalleyTask t)
        {
            if (!_stove)
                return Refuse("the stove is gone");
            return t.WalkTo(_stove.transform.position, "fire") || Refuse("could not walk to the stove");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!t.Carried || !t.Carried.GetComponent<StoveFuel>())
                return Fail("no firewood in hand");
            if (!_stove || _stove.held != null)
                return Fail("the stove was taken");
            var trigger = GalleyStove.FuelTrigger(_stove);
            if (!trigger || GalleyStove.Logs(_stove) >= GalleyStove.MaxLogs(_stove))
                return Fail("the fire has all the wood it takes");

            var wood = t.Release();
            trigger.InsertFuel(wood);
            return GalleyStepResult.Done;
        }
    }

    /// <summary>Walk to a real mug and take a copy of it in hand (the mug itself stays where it is).</summary>
    internal sealed class FetchMugStep : GalleyStep
    {
        private readonly ShipItemBottle _mug;

        internal FetchMugStep(ShipItemBottle mug)
        {
            _mug = mug;
        }

        internal override string Status => "fetching a mug";

        internal override bool Begin(GalleyTask t)
        {
            if (!_mug)
                return Refuse("no mug aboard");
            return t.WalkTo(GalleyInventory.Where(_mug), "mug") || Refuse("could not walk to the mug");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!_mug)
                return Fail("the mug is gone");
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat)
            {
                t.MugHomeLocal = boat.InverseTransformPoint(GalleyInventory.Where(_mug));
                t.HasMugHome = true;
            }
            t.Mug = GalleyMug.Create(t, _mug);
            return t.Mug != null ? GalleyStepResult.Done : Fail("could not take a mug");
        }
    }

    /// <summary>Walk to the kettle and pour a mugful of what it brewed.</summary>
    internal sealed class PourStep : GalleyStep
    {
        private readonly ShipItemKettle _kettle;
        private readonly float _units;

        internal PourStep(ShipItemKettle kettle, float units)
        {
            _kettle = kettle;
            _units = units;
        }

        internal override string Status => "pouring";

        internal override bool Begin(GalleyTask t)
        {
            if (!_kettle)
                return Refuse("the kettle is gone");
            return t.WalkTo(_kettle.transform.position, "kettle") || Refuse("could not walk to the kettle");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!_kettle || _kettle.held != null)
                return Fail("the kettle was taken");
            t.Portion = KettlePortion.Pour(_kettle, t.Liquid, _units);
            if (t.Portion == null)
                return Fail("the " + t.DrinkName + " isn't ready");
            return GalleyStepResult.Done;
        }
    }

    /// <summary>
    /// Bring the mug to the Captain: stand in front of them, call out, and hold it out until they click it (and drink)
    /// or a minute passes.
    /// </summary>
    internal sealed class ServeStep : GalleyStep
    {
        private const float RetargetMoveMeters = 1.2f;
        private const float RetargetSeconds = 2f;
        private const float ReachMeters = 1.7f;
        private const float WalkAwayMeters = 3f;

        private enum Stage { Approach, Offer, Drinking }

        private Stage _stage;
        private Vector3 _targetedAt;
        private float _retargetedAt;
        private float _offeredAt;
        private bool _reminded;
        private bool _called;
        private readonly bool _last;
        private readonly bool _hail;

        /// <param name="hail">Offered with a hail, to be taken with a click (Dining Style); else set before the
        /// Captain, taken at once.</param>
        /// <param name="last">The mug holds the last of the kettle: said so, and that another pot is to be had.</param>
        internal ServeStep(bool hail = true, bool last = false)
        {
            _hail = hail;
            _last = last;
        }

        internal override string Status => _stage == Stage.Approach ? "bringing the drink" : _stage == Stage.Offer ? "offering" : null;

        internal override bool Begin(GalleyTask t)
        {
            if (t.Mug == null || t.Portion == null)
                return Refuse("nothing in hand to serve");
            return Retarget(t) || Refuse("could not reach the Captain");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            var context = CrewBoatContextResolver.Resolve();
            if (context == null || !context.PlayerEmbarked)
                return Fail("the Captain is not aboard");
            if (t.Mug == null)
                return Fail("the mug is gone");

            switch (_stage)
            {
                case Stage.Approach:
                    if (GalleyServing.TryGetCaptainFeet(out var feet) && (feet - _targetedAt).magnitude > RetargetMoveMeters
                        && Time.time >= _retargetedAt + RetargetSeconds)
                        Retarget(t);
                    if (!t.Arrived())
                        return GalleyStepResult.Running;
                    if (!InReach(t))
                    {
                        Retarget(t);
                        return GalleyStepResult.Running;
                    }
                    FaceCaptain(t);
                    if (!_hail)
                    {
                        // Set before the Captain: taken at once, as water always was.
                        t.Say(_last ? "steward.serve.last" : "steward.serve.auto");
                        t.Portion.TakeAll();
                        t.Served = true;
                        CrewDebugLog.Debug("Galley", "the Captain has the " + t.DrinkName);
                        return GalleyStepResult.Done;
                    }
                    _stage = Stage.Offer;
                    _offeredAt = Time.time;
                    t.Mug.Offer(true);
                    if (!_called)
                    {
                        t.Say(_last ? "steward.serve.last" : "steward.serve");
                        _called = true;
                    }
                    return GalleyStepResult.Running;

                case Stage.Offer:
                    if (t.Mug.Drinking)
                    {
                        _stage = Stage.Drinking;
                        return GalleyStepResult.Running;
                    }
                    FaceCaptain(t);
                    if (!InReach(t, WalkAwayMeters))
                    {
                        // The Captain walked off: follow with the mug.
                        t.Mug.Offer(false);
                        _stage = Stage.Approach;
                        Retarget(t);
                        return GalleyStepResult.Running;
                    }
                    float offered = Time.time - _offeredAt;
                    if (!_reminded && offered >= GalleyRules.OfferReminderSeconds)
                    {
                        _reminded = true;
                        t.Say("steward.serve.again");
                    }
                    if (offered >= GalleyRules.OfferSeconds)
                    {
                        t.Mug.Offer(false);
                        t.Say(t.Portion != null && !t.Portion.IsDrink ? "steward.serve.declined.food" : "steward.serve.declined");
                        return GalleyStepResult.Done; // what's left goes back (ReturnMugStep)
                    }
                    return GalleyStepResult.Running;

                default:
                    if (t.Mug.Drinking)
                        return GalleyStepResult.Running;
                    if (t.Mug.Drunk)
                    {
                        t.Served = true;
                        return GalleyStepResult.Done;
                    }
                    // Put down half way (the Captain's hands came full): offer it again.
                    _stage = Stage.Offer;
                    _offeredAt = Time.time;
                    t.Mug.Offer(true);
                    return GalleyStepResult.Running;
            }
        }

        private bool Retarget(GalleyTask t)
        {
            if (!GalleyServing.TryGetServePose(out var local, out var rotation, out var feet))
                return false;
            _targetedAt = feet;
            _retargetedAt = Time.time;
            return t.WalkToLocal(local, rotation, "serve captain");
        }

        private static bool InReach(GalleyTask t, float meters = ReachMeters)
        {
            if (!t.TryGetCrewPose(out var position, out _) || !GalleyServing.TryGetCaptainFeet(out var feet))
                return false;
            Vector3 d = feet - position;
            d.y = 0f;
            return d.magnitude <= meters;
        }

        private static void FaceCaptain(GalleyTask t)
        {
            if (GalleyServing.TryGetCaptainFeet(out var feet))
                t.Face(feet);
        }
    }

    /// <summary>
    /// Take the mug back to where the real one stands and put the copy away. What wasn't drunk goes back where it came
    /// from (the kettle, the barrel, the pot) on the way.
    /// </summary>
    internal sealed class ReturnMugStep : GalleyStep
    {
        private bool _toSource;

        internal override string Status => _toSource ? "pouring it back" : "putting the mug away";

        internal override bool Begin(GalleyTask t)
        {
            if (t.Mug == null)
            {
                Skipped = true;
                return true;
            }
            var home = t.Portion?.Home;
            if (home.HasValue)
            {
                _toSource = true;
                return t.WalkTo(home.Value, "pour back") || Refuse("could not walk back");
            }
            return GoHome(t);
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (_toSource)
            {
                t.Portion?.PutBack();
                _toSource = false;
                GoHome(t);
                return GalleyStepResult.Running;
            }
            t.Mug?.Destroy();
            t.Mug = null;
            return GalleyStepResult.Done;
        }

        private bool GoHome(GalleyTask t)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            // Nowhere to go back to: it's put away where they stand.
            if (!t.HasMugHome || !boat)
                return !t.TryGetCrewPose(out var here, out _) || t.WalkTo(here, "put mug away");
            return t.WalkTo(boat.TransformPoint(t.MugHomeLocal), "mug home") || Refuse("could not walk back");
        }
    }
    /// <summary>
    /// Walk to a barrel or bottle and draw a cupful (water, rum, ...) into the mug copy in hand, or a cup if there's none.
    /// </summary>
    internal sealed class DrawStep : GalleyStep
    {
        private readonly ShipItemBottle _bottle;
        private readonly int _units;

        internal DrawStep(ShipItemBottle bottle, int units)
        {
            _bottle = bottle;
            _units = units;
        }

        internal override string Status => "drawing " + (_bottle ? GalleyRules.DrinkName(Mathf.RoundToInt(_bottle.amount)) : "a drink");

        internal override bool Begin(GalleyTask t)
        {
            if (!_bottle)
                return Refuse("the barrel is gone");
            return t.WalkTo(GalleyInventory.Where(_bottle), "draw") || Refuse("could not walk to the barrel");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!_bottle || _bottle.held != null)
                return Fail("the barrel was taken");
            if (t.Mug == null)
                t.Mug = GalleyMug.Create(t, CrewTemporaryItems.FindCupPrefab(), "galley_cup");
            if (t.Mug == null)
                return Fail("could not take a cup");
            // A big draught is drawn from bottle after bottle into the one cup; one that ran dry meanwhile is passed by.
            if (t.Portion is BottlePortion drawn)
                return drawn.DrawMore(_bottle, _units) || drawn.SipsLeft > 0 ? GalleyStepResult.Done : Fail("it ran dry");
            t.Portion = BottlePortion.Draw(_bottle, _units);
            return t.Portion != null ? GalleyStepResult.Done : Fail("it ran dry");
        }
    }

    /// <summary>
    /// Walk to the soup pot and ladle a bowlful into a copy of it (the share the Captain's hunger takes, worked out as
    /// it is ladled); the copy is what the steward brings, and goes back to the pot afterwards.
    /// </summary>
    internal sealed class LadleStep : GalleyStep
    {
        private readonly ShipItemSoup _pot;
        private readonly System.Func<ShipItemSoup, float> _share;

        internal LadleStep(ShipItemSoup pot, System.Func<ShipItemSoup, float> share)
        {
            _pot = pot;
            _share = share;
        }

        internal override string Status => "ladling the soup";

        internal override bool Begin(GalleyTask t)
        {
            if (!_pot)
                return Refuse("the pot is gone");
            return t.WalkTo(_pot.transform.position, "pot") || Refuse("could not walk to the pot");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            if (!_pot || _pot.held != null)
                return Fail("the pot was taken");
            float share = _share != null ? _share(_pot) : 1f;
            if (share <= 0f || _pot.currentWater <= 0f)
                return Fail("the pot is empty");
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat)
            {
                t.MugHomeLocal = boat.InverseTransformPoint(_pot.transform.position);
                t.HasMugHome = true;
            }
            t.Mug = GalleyMug.Create(t, _pot);
            if (t.Mug == null)
                return Fail("could not take a bowl");
            var portion = SoupPortion.Ladle(_pot, share);
            t.Portion = portion;
            if (portion == null)
                return Fail("the pot is empty");
            CrewDebugLog.Debug("Galley", "ladled " + (share * 100f).ToString("0") + "% of the pot (" + portion.Hunger.ToString("0") + " hunger)");
            return GalleyStepResult.Done;
        }
    }

    /// <summary>Walk to the pot with a food item in hand and put it in the soup (ShipItemSoup.InsertFood).</summary>
    /// <summary>
    /// The pot in hand holds soup gone off: tip it all out (as spilling it does, ShipItemSoup.DrinkOrSpill), taking a
    /// moment over it, so a fresh soup can be made in it.
    /// </summary>
    internal sealed class EmptyPotStep : GalleyStep
    {
        private const float Seconds = 2f;
        private float _until;

        internal override string Status => "emptying the spoiled soup";

        internal override bool Begin(GalleyTask t)
        {
            var pot = t.Carried ? t.Carried.GetComponent<ShipItemSoup>() : null;
            if (!pot)
                return Refuse("no pot in hand");
            _until = Time.time + Seconds;
            t.Say("steward.soup.empty");
            return true;
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            var pot = t.Carried ? t.Carried.GetComponent<ShipItemSoup>() : null;
            if (!pot)
                return Fail("the pot was taken");
            if (Time.time < _until)
                return GalleyStepResult.Running;
            CrewDebugLog.Debug("Galley", "emptied '" + pot.name + "': water " + pot.currentWater.ToString("0.#") + ", energy "
                + (pot.currentEnergy + pot.currentUncookedEnergy).ToString("0.#") + ", spoiled " + pot.currentSpoiled.ToString("0.#"));
            pot.currentWater = pot.currentEnergy = pot.currentUncookedEnergy = 0f;
            pot.currentVitamins = pot.currentProtein = pot.currentSpoiled = pot.currentSalted = 0f;
            pot.UpdateLookText();
            pot.itemRigidbodyC?.UpdateMass();
            return GalleyStepResult.Done;
        }
    }

    internal sealed class AddFoodToPotStep : GalleyStep
    {
        private readonly ShipItemSoup _pot;

        internal AddFoodToPotStep(ShipItemSoup pot)
        {
            _pot = pot;
        }

        internal override string Status => "into the pot";

        internal override bool Begin(GalleyTask t)
        {
            if (!_pot)
                return Refuse("the pot is gone");
            return t.WalkTo(_pot.transform.position, "pot") || Refuse("could not walk to the pot");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            var food = t.Carried ? t.Carried.GetComponent<ShipItemFood>() : null;
            if (!food)
                return Fail("no food in hand");
            if (!_pot || _pot.held != null)
                return Fail("the pot was taken");
            // ShipItemSoup.OnItemClick: no more energy than six to a unit of water.
            if (food.GetEnergyPerBite() > _pot.currentWater * SoupRules.EnergyPerWater - (_pot.currentEnergy + _pot.currentUncookedEnergy))
                return Fail("not enough water in the pot");
            t.ForgetCarried(food);
            StoredGoods.MakeSingle(food);
            _pot.InsertFood(food);
            CrewDebugLog.Debug("Galley", "'" + food.name + "' into the soup");
            return GalleyStepResult.Done;
        }
    }

    /// <summary>The food item in hand is what's served: held out as it is (no copy), and eaten in one bite.</summary>
    internal sealed class HoldOutFoodStep : GalleyStep
    {
        internal override bool Begin(GalleyTask t)
        {
            var food = t.Carried;
            if (!food)
                return Refuse("no food in hand");
            if (VirtualCrewManager.IsRotten(food))
                return Refuse("the food has gone off");
            t.Portion = new FoodPortion(t, food);
            t.Mug = GalleyMug.Wrap(t, food);
            Skipped = true;
            return t.Mug != null || Refuse("nothing to hold out");
        }

        internal override GalleyStepResult Tick(GalleyTask t) => GalleyStepResult.Done;
    }

    /// <summary>Walk what is still in hand (food not eaten) back to where it came from and put it there.</summary>
    internal sealed class ReturnCarriedStep : GalleyStep
    {
        internal override string Status => "putting it back";

        internal override bool Begin(GalleyTask t)
        {
            if (!t.Carried || !t.TryGetCarriedHome(out var home))
            {
                Skipped = true;
                t.Mug?.Destroy();
                t.Mug = null;
                return true;
            }
            return t.WalkTo(home, "put back") || Refuse("could not walk back");
        }

        internal override GalleyStepResult Tick(GalleyTask t)
        {
            if (!t.Arrived())
                return GalleyStepResult.Running;
            t.Mug?.Destroy();
            t.Mug = null;
            t.PutCarriedBack();
            return GalleyStepResult.Done;
        }
    }
}
