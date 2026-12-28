using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A steward's galley work (docs/Galley.md): a list of <see cref="GalleyStep"/>s run in order (walk to the kettle,
    /// pick it up, fill it, set it on the stove, feed the fire, fetch a mug, pour, serve...). A <see cref="GalleyJob"/>
    /// issues one for each part of an order that needs hands. If it ends early, whatever the steward carries goes back
    /// where it came from, a poured drink goes back in the kettle, and the mug copy goes. The quartermaster packs loose
    /// food with it too (<see cref="LooseFood"/>).
    /// </summary>
    public sealed class GalleyTask : CrewTask
    {
        internal const int StewardPriority = 0;
        private const string Phase = "Galley";
        // A walk with a body gets this long before the step goes ahead from wherever the steward got to.
        private const float WalkTimeoutSeconds = 45f;
        private const float CarryAhead = 0.55f;
        private const float CarryHeight = 0.95f;

        private readonly List<GalleyStep> _steps;
        private readonly string _label;
        private readonly string _barkKey;
        private int _index = -1;
        private bool _positioning;
        private bool _concreteWalk;
        private float _walkStarted;
        private float _walkFallbackSeconds;
        private Vector3 _walkTarget;
        // Facing someone after a walk: where the steward stands (boat-local), held so turning never moves them.
        private bool _faceAnchored;
        private Vector3 _faceAnchorLocal;
        private Quaternion _faceRotation;

        // What the steward carries, and where it goes back to if the task ends early.
        private ShipItem _carried;
        private CarriedCargo _cargo;
        private CrateInventory _carriedCrate;
        private StoveCookTrigger _carriedSlot;
        // The bundle, hook or line it came from, if it did; and where to stand to put it back.
        private StoredGoods.Place _carriedFrom;
        private Vector3 _carriedStandLocal;
        private Vector3 _carriedLocalPosition;
        private Quaternion _carriedLocalRotation;
        private Quaternion _carriedTurn = Quaternion.identity;

        internal GalleyTask(string label, int liquid, IEnumerable<GalleyStep> steps, string barkKey = null, IEnumerable<object> claims = null,
                            string kind = null)
        {
            _label = label;
            Liquid = liquid;
            Kind = kind;
            _steps = steps.ToList();
            _barkKey = barkKey;
            ClaimedItems = claims != null ? claims.Where(c => c != null).ToList() : new List<object>();
        }

        // ---------------------------------------------------------------- board

        public override string Label => _label;
        public override int Priority => StewardPriority;
        public override bool CanBeDoneBy(ICrewMember member) => member is Crewman c && c.Role == Role;
        // The most rested one goes.
        public override double EstimateCost(ICrewMember member) =>
            member is Crewman c && c.MaxStamina > 0 ? -(double)c.CurrentStamina / c.MaxStamina : 0;
        public override IEnumerable<object> Claims => ClaimedItems;
        public override string StatusText => Current?.Status;

        /// <summary>Whose work it is.</summary>
        internal ShipRole Role = ShipRole.Steward;
        /// <summary>Called once the task is over, however it ended.</summary>
        internal System.Action Ended;
        public Crewman AssignedCrewman => Assigned.FirstOrDefault() as Crewman;
        internal List<object> ClaimedItems { get; }
        /// <summary>The drink this work is for (a LiquidType index; 0 for soup and food).</summary>
        internal int Liquid { get; }
        /// <summary>What it is for, so the same work isn't asked twice ("water", "food"), or null.</summary>
        internal string Kind { get; }
        /// <summary>What is being served, as said aloud: the portion's name once there is one.</summary>
        internal string DrinkName => Portion?.Name ?? Dish ?? GalleyRules.DrinkName(Liquid);
        /// <summary>The dish when it isn't a drink ("soup"), for barks before anything is served.</summary>
        internal string Dish;
        /// <summary>A measured oblivion (NANDTweaks' Drunken Sleep): the extra hours' sleep the drink is poured for; 0 for a tot.</summary>
        internal int OblivionHours;

        /// <summary>What kind of thing is served, for the lines: brew, soup, food, water or alcohol.</summary>
        internal string DishKind
        {
            get
            {
                var category = Portion?.Category;
                if (category == null)
                    category = Dish == "soup" ? DiningCategory.Soup : Liquid == GalleyRules.Water ? DiningCategory.Water
                        : GalleyRules.IsAlcohol(Liquid) ? DiningCategory.Alcohol : GalleyRules.IsBrew(Liquid) ? DiningCategory.Stimulants
                        : DiningCategory.Food;
                switch (category.Value)
                {
                    case DiningCategory.Soup: return "soup";
                    case DiningCategory.Water: return "water";
                    case DiningCategory.Alcohol: return "alcohol";
                    case DiningCategory.Food: return "food";
                    default: return "brew";
                }
            }
        }
        /// <summary>The bark when the steward sets off (ChatterSystem), or null.</summary>
        internal string BarkKey => _barkKey;
        internal GalleyStep Current => _index >= 0 && _index < _steps.Count ? _steps[_index] : null;
        internal string StepName => Current?.GetType().Name;

        /// <summary>What is served (see <see cref="GalleyPortion"/>): what's left of it goes back if not taken.</summary>
        internal GalleyPortion Portion;
        /// <summary>The mug copy the steward holds (see <see cref="GalleyMug"/>).</summary>
        internal GalleyMug Mug;
        /// <summary>Boat-local place of the real mug the copy was taken from.</summary>
        internal Vector3 MugHomeLocal;
        internal bool HasMugHome;
        /// <summary>The Captain drank what was served.</summary>
        internal bool Served;

        // ---------------------------------------------------------------- lifecycle

        protected override void OnBegin()
        {
            CrewDebugLog.Debug(Phase, AssignedCrewman?.Name + " begins '" + _label + "' (" + _steps.Count + " steps)");
            Advance();
        }

        protected override void OnTick(double dtSeconds)
        {
            var step = Current;
            if (step == null)
                return;

            GalleyStepResult result;
            try
            {
                result = step.Tick(this);
            }
            catch (System.Exception e)
            {
                CrewDebugLog.Warn(Phase, step.GetType().Name + " threw: " + e);
                Fail("something went wrong in the galley");
                return;
            }

            if (Status == CrewTaskStatus.Finished)
                return;
            if (result == GalleyStepResult.Failed)
                Fail(step.FailReason ?? "the galley work could not be done");
            else if (result == GalleyStepResult.Done)
                Advance();
        }

        protected override void OnFrame(double dtSeconds)
        {
            if (_carried && _cargo != null && _cargo.IsSuspended && !CarriedOffered)
                HoldCarriedAtCrew();
            Mug?.Frame(this);
            Current?.Frame(this);
        }

        protected override void OnFinished()
        {
            bool completed = Result?.Outcome == CrewTaskOutcome.Completed;
            if (!completed)
                CrewDebugLog.Debug(Phase, "'" + _label + "' ended at " + (StepName ?? "start") + ": " + Result);

            ReturnCarried();
            Portion?.PutBack();
            Mug?.Destroy();
            Mug = null;
            CrewNavigationCoordinator.Instance.Cancel(this);
            CrewNavigationCoordinator.Instance.Complete(this);
            Ended?.Invoke();
        }

        private void Advance()
        {
            while (Status != CrewTaskStatus.Finished)
            {
                _index++;
                var step = Current;
                if (step == null)
                {
                    Complete();
                    return;
                }

                if (!step.Begin(this))
                {
                    Fail(step.FailReason ?? "the galley work could not be done");
                    return;
                }
                // A step with nothing to do (no water needed) is done at once.
                if (!step.Skipped)
                    return;
            }
        }

        // ---------------------------------------------------------------- walking

        /// <summary>Walks the steward to stand by <paramref name="world"/>, facing it. False if they can't set off.</summary>
        internal bool WalkTo(Vector3 world, string label)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            var crewman = AssignedCrewman;
            if (!boat || crewman == null)
                return false;

            Vector3 local = boat.InverseTransformPoint(world);
            Quaternion rotation = Quaternion.identity;
            if (CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out var from, out _)
                || CrewNavigationCoordinator.Instance.TryGetCrewWorldPose(crewman, out from, out _))
            {
                Vector3 toward = boat.InverseTransformDirection(world - from);
                toward.y = 0f;
                if (toward.sqrMagnitude > 0.001f)
                    rotation = Quaternion.LookRotation(toward.normalized, Vector3.up);
            }
            return WalkToLocal(local, rotation, label);
        }

        internal bool WalkToLocal(Vector3 local, Quaternion localRotation, string label)
        {
            var nav = CrewNavigationCoordinator.Instance;
            _concreteWalk = _positioning
                ? nav.TryRetargetRolePositioning(this, local, localRotation, "galley " + label)
                : nav.TryBeginRolePositioning(this, AssignedCrewman, local, localRotation, "galley " + label);
            _positioning = _positioning || _concreteWalk;
            _faceAnchored = false;
            _walkStarted = Time.time;
            _walkFallbackSeconds = Mathf.Max(1f, 7f - (AssignedCrewman?.Dexterity ?? 3));
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            _walkTarget = boat ? boat.TransformPoint(local) : Vector3.zero;
            if (Status == CrewTaskStatus.Working)
                StartPositioning();
            return true;
        }

        /// <summary>The walk started by <see cref="WalkTo"/> has arrived (or given up trying).</summary>
        internal bool Arrived()
        {
            bool arrived = _concreteWalk
                ? CrewNavigationCoordinator.Instance.IsPositioningComplete(this) || Time.time >= _walkStarted + WalkTimeoutSeconds
                : Time.time >= _walkStarted + _walkFallbackSeconds;
            if (arrived && Status == CrewTaskStatus.Positioning)
                StartWorking();
            return arrived;
        }

        internal Vector3 WalkTarget => _walkTarget;

        internal bool TryGetCrewPose(out Vector3 position, out Quaternion rotation)
        {
            if (CrewNavigationCoordinator.Instance.TryGetOwnerWorldPose(this, out position, out rotation))
                return true;
            return CrewNavigationCoordinator.Instance.TryGetCrewWorldPose(AssignedCrewman, out position, out rotation);
        }

        /// <summary>
        /// Turns the steward (where they stand since the last walk) to face <paramref name="world"/>; only when they are
        /// more than a little off, so they don't twitch as the Captain sways.
        /// </summary>
        internal void Face(Vector3 world, float toleranceDegrees = 20f)
        {
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat)
                return;
            if (!_faceAnchored)
            {
                if (!TryGetCrewPose(out var here, out var rotation))
                    return;
                _faceAnchorLocal = boat.InverseTransformPoint(here);
                _faceRotation = Quaternion.Inverse(boat.rotation) * rotation;
                _faceAnchored = true;
            }

            Vector3 position = boat.TransformPoint(_faceAnchorLocal);
            Vector3 direction = world - position;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.001f)
                return;
            Quaternion want = Quaternion.LookRotation(direction.normalized, Vector3.up);
            Quaternion have = boat.rotation * _faceRotation;
            if (Quaternion.Angle(Flatten(have), want) < toleranceDegrees)
                return;
            _faceRotation = Quaternion.Inverse(boat.rotation) * want;
            CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(this, position, want);
        }

        // ---------------------------------------------------------------- carrying a real item

        internal ShipItem Carried => _carried;

        /// <summary>The carried item is in the Captain's hands (<see cref="GalleyMug"/> moves it): not held at the steward.</summary>
        internal bool CarriedOffered;

        /// <summary>Moves what the steward carries (and its physics body) to a world pose.</summary>
        internal void MoveCarried(Vector3 position, Quaternion rotation) => _cargo?.MoveTo(position, rotation);

        /// <summary>What was carried is gone (eaten): nothing to put back.</summary>
        internal void ForgetCarried(ShipItem item)
        {
            if (!item || item != _carried)
                return;
            CrewNavigationCoordinator.Instance.ReleaseHeldItemThisFrame(this);
            _carried = null;
            _cargo = null;
            _carriedCrate = null;
            _carriedSlot = null;
            _carriedFrom = null;
            CarriedOffered = false;
        }

        /// <summary>Boat-local place the carried item came from (to walk it back).</summary>
        internal bool TryGetCarriedHome(out Vector3 world)
        {
            world = Vector3.zero;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!_carried || !boat)
                return false;
            world = _carriedCrate ? _carriedCrate.transform.position : boat.TransformPoint(_carriedStandLocal);
            return true;
        }

        /// <summary>Puts what is carried back where it came from, now (a step that walked it there).</summary>
        internal void PutCarriedBack() => ReturnCarried();

        /// <summary>
        /// Takes <paramref name="item"/> into the steward's hands: out of its crate or stove slot, or off its hook, if need
        /// be. Of a bundle, one piece: <see cref="Carried"/> is then that piece.
        /// </summary>
        internal bool PickUp(ShipItem item)
        {
            if (!item || _carried)
                return false;

            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            Vector3 stand = GalleyInventory.Where(item);
            item = StoredGoods.Take(item, out _carriedFrom);
            if (!item)
                return false;

            _carriedCrate = null;
            _carriedSlot = null;
            if (GalleyInventory.IsInCrate(item) && GalleyInventory.TryGetOpenCrate(item, out var crate))
            {
                crate.WithdrawItem(item);
                item.transform.position = crate.transform.position;
                item.transform.rotation = crate.transform.rotation;
                _carriedCrate = crate;
            }

            var cookable = item.GetComponent<CookableFood>();
            if (cookable && cookable.isInTrigger())
            {
                _carriedSlot = cookable.GetCurrentCookTrigger();
                cookable.TakeOutOfCooker();
            }

            if (boat)
            {
                _carriedLocalPosition = boat.InverseTransformPoint(item.transform.position);
                _carriedLocalRotation = Quaternion.Inverse(boat.rotation) * item.transform.rotation;
                _carriedStandLocal = boat.InverseTransformPoint(stand);
            }

            // A pot, kettle or bottle is carried square to the steward. The Player Model mod reads a crewmate's tilt of
            // what they hold from the pitch of its forward axis against their view, so one turned away from them
            // (more than a quarter turn) reads as tipped right over and is drawn upside down: a pot spills it all.
            if (IsOpenVessel(item))
                _carriedTurn = Quaternion.identity;
            else if (TryGetCrewPose(out _, out var crewRotation))
                _carriedTurn = Quaternion.Inverse(Flatten(crewRotation)) * Flatten(item.transform.rotation);
            else
                _carriedTurn = Quaternion.identity;

            _carried = item;
            _cargo = new CarriedCargo(item);
            _cargo.Suspend();
            CarriedCargo.ClearMissionOutline(item);
            HoldCarriedAtCrew();
            CrewDebugLog.Debug(Phase, AssignedCrewman?.Name + " picks up '" + item.name + "'");
            return true;
        }

        /// <summary>
        /// The steward lets go of what they carry, where it is now (physics back on), for a step that puts it somewhere
        /// (a stove slot, the fire). Returns the item.
        /// </summary>
        internal ShipItem Release()
        {
            var item = _carried;
            _cargo?.Restore();
            // Held earlier this frame, the body would still pose it into the hands after this step puts it down.
            CrewNavigationCoordinator.Instance.ReleaseHeldItemThisFrame(this);
            _carried = null;
            _cargo = null;
            _carriedCrate = null;
            _carriedSlot = null;
            _carriedFrom = null;
            return item;
        }

        private void HoldCarriedAtCrew()
        {
            if (!_carried || !TryGetCrewPose(out var position, out var rotation))
                return;
            Quaternion facing = Flatten(rotation);
            _cargo.MoveTo(position + facing * Vector3.forward * CarryAhead + Vector3.up * CarryHeight, facing * _carriedTurn);
            CrewNavigationCoordinator.Instance.HoldItemThisFrame(this, _carried);
        }

        // Ended early with something in hand: it goes back to its crate, its stove slot, its bundle or hook, or where it lay.
        private void ReturnCarried()
        {
            if (!_carried)
            {
                _carried = null;
                _cargo = null;
                return;
            }

            var item = _carried;
            var crate = _carriedCrate;
            var slot = _carriedSlot;
            var from = _carriedFrom;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (boat)
                _cargo.MoveTo(boat.TransformPoint(_carriedLocalPosition), boat.rotation * _carriedLocalRotation);
            Release();
            StoredGoods.PutBack(item, from);

            if (crate)
            {
                crate.InsertItem(item);
                if (CrateInventoryUI.instance && CrateInventoryUI.instance.showingUI && CrateInventoryUI.instance.currentCrate == crate)
                    CrateInventoryUI.instance.RefreshButtons();
            }
            else if (slot && slot.currentFood == null && !slot.stove.held)
            {
                var cookable = item.GetComponent<CookableFood>();
                if (cookable)
                    cookable.InsertIntoCookTrigger(slot);
            }
            CrewDebugLog.Debug(Phase, "'" + item.name + "' put back");
        }

        // ---------------------------------------------------------------- speech

        internal string Say(string key, LineContext ctx = null)
        {
            var c = AssignedCrewman;
            if (c == null)
                return "nobody";
            ctx = (ctx ?? CrewChats.Situation()).Set("drink", DrinkName).Set("dish", DishKind)
                .Set("oblivion", OblivionHours > 0 ? "yes" : "no").Set("hours", StewardOrderDialog.HoursText(OblivionHours));
            string result = ChatterSystem.TrySay(c, key, ctx, 1.0, null, 0, force: true, loud: true);
            CrewDebugLog.Debug(Phase, key + " " + c.Name + ": " + result);
            return result;
        }

        private static bool IsOpenVessel(ShipItem item) =>
            item.GetComponent<ShipItemSoup>() || item.GetComponent<ShipItemKettle>() || item.GetComponent<ShipItemBottle>();

        private static Quaternion Flatten(Quaternion rotation)
        {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            return forward.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(forward.normalized, Vector3.up) : Quaternion.identity;
        }

        public override string ToString() => _label + " [" + (StepName ?? "-") + "]";
    }
}
