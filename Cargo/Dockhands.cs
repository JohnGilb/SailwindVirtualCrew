using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Dockhands: townsfolk the Supercargo pays to help with the cargo (off by default, in the Supercargo window). Once
    /// every deckhand is busy, loads and sales still waiting go to citizens hauling crates near the boat. They set down
    /// what they carry, do the same jobs the deckhands do (<see cref="HaulLoadTask"/>, <see cref="HaulSellTask"/>) and,
    /// with none left, step ashore and go back to their own affairs (docs/Citizens.md).
    ///
    /// To the task board a dockhand is a <see cref="Crewman"/> who isn't on the roster: nothing that goes through the
    /// crew (shifts, pay, beds, saving) knows them. At work they have a crew body like anyone aboard, with the citizen's
    /// own body in it (<see cref="DockhandBody"/>); ashore between jobs they have none and stand among the citizens.
    /// Each item is paid for as it's delivered, at the price agreed when the job was given (<see cref="DockhandRules"/>).
    /// </summary>
    internal static class Dockhands
    {
        private const string Phase = "Dockhands";
        // How far from where a job starts people are found.
        private const float HireRange = 60f;
        private const float LeapSpeed = 2.75f;
        // Going ashore: long enough for any deck; and how long to look for a way off before giving them up.
        private const float WalkToRailSeconds = 30f;
        private const float StrandedSeconds = 20f;
        // A drawn body this far from where its walking agent waits is being walked ashore by its job.
        private const float ApartDistance = 1.5f;
        // The shore's NavMesh this near their feet is what they stand on; and this near, they can get back to it (a
        // trader may stand a little off it, as walks to them allow).
        private const float AshoreReach = 1.2f;
        private const float NearShoreReach = 5f;
        private const float CannotPayCooldown = 120f;
        // Nobody knows their stats; an average pair of hands.
        private const int Stat = 3;

        private sealed class Dockhand
        {
            internal Citizen Citizen;
            internal Crewman Crew;
            internal CrewTask Job;
            internal int Price, Currency;
            internal bool Paid;
            /// <summary>Has a crew body: on deck, or at a job.</summary>
            internal bool Aboard;
            /// <summary>Their crew body was cleared away under them (a change of boat): they may be standing on nothing.</summary>
            internal bool Adrift;

            // Going ashore once there's no more to do.
            internal bool ToRail;
            internal ShoreRoute Way;
            internal ShoreWalk Leap;
            internal float LeavingSince, StrandedSince;

            internal bool Free => Job == null && Leap == null && Citizen.Doing == Citizen.Step.Hired;
        }

        private static readonly List<Dockhand> _hands = new List<Dockhand>();
        private static readonly GameMoney _money = new GameMoney();
        private static float _nextCannotPay;

        private static SupercargoSettings Settings => VirtualCrewManager.Instance.Settings.Supercargo;

        /// <summary>Some are hired and the boat is still here for them to work on.</summary>
        internal static bool AtWork => _hands.Count > 0 && ShoreRoute.IsBoatHeld();
        internal static int Count => _hands.Count;

        internal static bool Is(ICrewMember member) => Of(member) != null;

        private static Dockhand Of(ICrewMember member)
        {
            for (int i = 0; i < _hands.Count; i++)
                if (ReferenceEquals(_hands[i].Crew, member))
                    return _hands[i];
            return null;
        }

        // ---------------------------------------------------------------- giving out work

        /// <summary>Once a second, after the task board has given the deckhands what they can take.</summary>
        internal static void Assign()
        {
            var mgr = VirtualCrewManager.Instance;
            if (_hands.Count == 0 && !Settings.HireDockhands || !Citizens.Present || mgr.Tasks == null)
                return;
            foreach (var hand in _hands.Where(h => !h.Citizen.Out || !h.Citizen.Body.Object).ToList())
                Lose(hand);
            if (mgr.IsHaulSellSuspendedForSave)
                return;

            // The ship's own deckhands first: the board has just given them all it could.
            int charisma = SupercargoCharisma();
            bool hiring = Settings.HireDockhands && charisma > 0 && !mgr.IsPanicActive && ShoreRoute.IsBoatHeld()
                && !mgr.Crew.Any(c => VirtualCrewManager.IsDeckhand(c) && !c.IsOccupied);
            var work = hiring ? OpenWork(mgr) : new List<CrewTask>();

            // Those still setting down a crate take the next jobs when they're done.
            int coming = _hands.Count(h => h.Citizen.Doing == Citizen.Step.Lifting);
            int hired = 0;
            foreach (var job in work)
            {
                var item = ItemOf(job);
                if (!TryGetPrice(item, charisma, out int price, out int currency))
                    continue;
                // A sale pays for its own carrying; a load has to be paid for from the purse.
                if (job is HaulLoadTask && !CanPay(price, currency))
                {
                    SayCannotPay();
                    continue;
                }
                if (!ShoreRoute.TryFind(item.transform.position, out var way, null, forLeave: false, quiet: true))
                    break;

                // Whoever is nearest to where the job starts.
                Vector3 start = job is HaulLoadTask ? item.transform.position : way.DockWorld;
                var hand = _hands.Where(h => h.Free).OrderBy(h => (Citizens.WorldPosition(h.Citizen) - start).sqrMagnitude).FirstOrDefault();
                if (hand == null)
                {
                    if (coming > 0)
                    {
                        coming--;
                        continue;
                    }
                    var citizen = Citizens.Haulers(start, HireRange).OrderBy(c => (Citizens.WorldPosition(c) - start).sqrMagnitude).FirstOrDefault();
                    if (citizen == null)
                        break;
                    hand = Hire(citizen);
                    hired++;
                    if (!hand.Free)
                        continue;
                }
                Give(hand, job, way, price, currency);
            }

            if (hired > 0 && hired == _hands.Count)
                CargoLoadService.Announce("bark.cargo.dockhands", new LineContext().Set("count", hired),
                    "Hired " + hired + (hired == 1 ? " dockhand" : " dockhands") + " to help with the cargo");

            // More may be coming: loads whose spots are still being worked out.
            bool more = work.Count > 0 || hiring && mgr.HaulLoadTasks.Any(t => t.Status == CrewTaskStatus.Open && !t.HasSpot && !t.IsScavenging);
            if (!more)
                foreach (var hand in _hands.Where(h => h.Free && !h.ToRail).ToList())
                    SendHome(hand);
        }

        // Loads (with a spot to put them) and sales nobody has taken, in the order they were asked for.
        private static List<CrewTask> OpenWork(VirtualCrewManager mgr) =>
            mgr.HaulLoadTasks.Where(t => t.HasSpot && !t.IsScavenging).Cast<CrewTask>()
                .Concat(mgr.HaulSellTasks)
                .Where(t => t.Status == CrewTaskStatus.Open && !t.Cancelling && ItemOf(t))
                .OrderBy(t => t.Id)
                .ToList();

        private static ShipItem ItemOf(CrewTask job) => job is HaulLoadTask load ? load.Item : (job as HaulSellTask)?.Item;

        private static Dockhand Hire(Citizen citizen)
        {
            var crew = new Crewman(citizen.Name, ShipRole.Other, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat, Stat);
            crew.SetRoleId("Dockhand");
            crew.SetVoice(citizen.Voice);
            var hand = new Dockhand { Citizen = citizen, Crew = crew };
            _hands.Add(hand);
            CrewDebugLog.Debug(Phase, "Hired " + citizen.Describe());
            Citizens.Hire(citizen);
            return hand;
        }

        private static void Give(Dockhand hand, CrewTask job, ShoreRoute way, int price, int currency)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            if (hand.ToRail)
            {
                navigation.Cancel(hand);
                hand.ToRail = false;
            }
            hand.StrandedSince = 0f;
            bool ashore = !hand.Aboard;
            if (ashore)
            {
                // The job finds them already on it, standing ashore (HaulLoadTask.OnBegin, HaulSellTask.OnBegin).
                if (!navigation.TryBeginBoarding(job, hand.Crew, way.BoatAnchorLocal, OnDeck(way.DockWorld, way.BoatAnchorWorld),
                        Citizens.WorldPosition(hand.Citizen), Citizens.Facing(hand.Citizen)))
                {
                    navigation.DropActor(hand.Crew);
                    return;
                }
                hand.Aboard = true;
                hand.Adrift = false;
            }
            hand.Job = job;
            hand.Price = price;
            hand.Currency = currency;
            hand.Paid = false;
            if (VirtualCrewManager.Instance.Tasks.AssignNow(job, hand.Crew))
            {
                CrewDebugLog.Debug(Phase, hand.Crew.Name + " takes '" + job.Label + "' for " + price + " (currency " + currency + ") from " + (ashore ? "ashore" : "on deck"));
                return;
            }
            hand.Job = null;
            navigation.Cancel(job);
            if (ashore)
                StepAshore(hand, Citizens.WorldPosition(hand.Citizen), Citizens.Facing(hand.Citizen));
        }

        // Facing from one place to another, in the boat's frame.
        private static Quaternion OnDeck(Vector3 from, Vector3 to) =>
            Quaternion.Inverse(CrewBoatContextResolver.GetActiveWorldBoat().rotation) * ShoreWalk.LookRotation(from, to, Quaternion.identity);

        // ---------------------------------------------------------------- called by the jobs

        /// <summary>The citizen's body for a dockhand's new crew body, or null for anyone else.</summary>
        internal static ICrewBodyAnimator BodyFor(Crewman crewman, Transform root)
        {
            var hand = Of(crewman);
            return hand != null && hand.Citizen.Body.Object ? new DockhandBody(hand.Citizen.Body, root) : null;
        }

        /// <summary>A dockhand stoops this frame, to lift cargo or set it down; nothing for anyone else.</summary>
        internal static void Stoop(Crewman crewman, float amount)
        {
            if (Is(crewman) && CrewNavigationCoordinator.Instance.TryGetCrewBody(crewman) is DockhandBody body)
                body.Stoop = Mathf.Clamp01(amount);
        }

        /// <summary>The item is stowed or sold: a dockhand is paid for it.</summary>
        internal static void Delivered(Crewman crewman)
        {
            var hand = Of(crewman);
            if (hand == null || hand.Paid || hand.Job == null)
                return;
            hand.Paid = true;
            Pay(hand.Price, hand.Currency);
        }

        /// <summary>The purse has this much over what those at work are still to have for their loads.</summary>
        internal static bool CanPay(int price, int currency) => _money.Balance(currency) - Owed(currency) >= price;

        /// <summary>Pays for one item carried, or as much of it as there is.</summary>
        internal static void Pay(int price, int currency)
        {
            int amount = Mathf.Min(price, _money.Balance(currency));
            if (amount <= 0)
                return;
            _money.Take(currency, amount);
            _money.Record(-amount, currency);
            if (UISoundPlayer.instance)
                UISoundPlayer.instance.PlayGoldSound();
        }

        /// <summary>
        /// Their job is over, one way or another: they stay where they are, ashore (a sale, a load that came to nothing)
        /// or on deck. Called as it finishes, with the body still where the job last put it.
        /// </summary>
        internal static void OnJobOver(CrewTask job)
        {
            Dockhand hand = null;
            foreach (var h in _hands)
                if (h.Job == job)
                    hand = h;
            if (hand == null)
                return;
            hand.Job = null;

            var navigation = CrewNavigationCoordinator.Instance;
            if (!navigation.TryGetCrewWorldPose(hand.Crew, out var drawn, out var facing) || !navigation.TryGetCrewAgentPosition(hand.Crew, out var agent))
            {
                // The crew's bodies were cleared away (a change of boat): theirs is back among the citizens.
                SetAdrift(hand);
                return;
            }
            // A sale ends in front of the trader.
            if (job is HaulSellTask && hand.Paid)
                StepAshore(hand, ShoreLeaveSpots.TryGround(drawn, out var floor) ? floor : drawn, facing);
            else if (Vector3.Distance(drawn, agent) > ApartDistance && TryShore(drawn, AshoreReach, out var ground))
                StepAshore(hand, ground, facing);
        }

        private static void SetAdrift(Dockhand hand)
        {
            hand.Aboard = false;
            hand.Adrift = true;
        }

        private static bool TryShore(Vector3 world, float reach, out Vector3 ground)
        {
            ground = world;
            if (!ShoreNavMesh.TrySnap(world, reach, out var snapped))
                return false;
            ground = ShoreLeaveSpots.TryGround(snapped, out var floor) ? floor : snapped;
            return true;
        }

        private static void StepAshore(Dockhand hand, Vector3 ground, Quaternion facing)
        {
            hand.Aboard = false;
            CrewNavigationCoordinator.Instance.DropActor(hand.Crew);
            Citizens.SetPlace(hand.Citizen, ground, facing);
        }

        // ---------------------------------------------------------------- going home

        private static void SendHome(Dockhand hand)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            if (!hand.Aboard)
            {
                if (!TryShore(Citizens.WorldPosition(hand.Citizen), NearShoreReach, out var ground))
                {
                    Lose(hand);
                    return;
                }
                if (hand.Adrift)
                    Citizens.SetPlace(hand.Citizen, ground, Citizens.Facing(hand.Citizen));
                LetGo(hand);
                return;
            }
            if (!navigation.TryGetCrewWorldPose(hand.Crew, out var at, out _))
            {
                SetAdrift(hand);   // next time
                return;
            }

            if (ShoreRoute.TryFind(at, out hand.Way, null, forLeave: false, quiet: true)
                && navigation.TryBeginRolePositioning(hand, hand.Crew, hand.Way.BoatAnchorLocal, OnDeck(hand.Way.BoatAnchorWorld, hand.Way.DockWorld), "dockhand going ashore"))
            {
                hand.ToRail = true;
                hand.LeavingSince = Time.time;
                hand.StrandedSince = 0f;
                return;
            }

            // No way ashore: the boat has left with them.
            if (hand.StrandedSince <= 0f)
                hand.StrandedSince = Time.time;
            else if (Time.time - hand.StrandedSince > StrandedSeconds)
                Lose(hand);
        }

        /// <summary>Every frame, before the crew's bodies move: those going ashore.</summary>
        internal static void Tick()
        {
            if (_hands.Count == 0 || !Citizens.Present)
                return;
            for (int i = _hands.Count - 1; i >= 0; i--)
            {
                var hand = _hands[i];
                if (hand.Leap != null)
                    StepLeap(hand);
                else if (hand.ToRail)
                    StepToRail(hand);
            }
        }

        private static void StepToRail(Dockhand hand)
        {
            var navigation = CrewNavigationCoordinator.Instance;
            if (!navigation.IsTracking(hand) || !ShoreRoute.IsBoatHeld())
            {
                // Cleared away under them, or cast off: look again (SendHome).
                navigation.Cancel(hand);
                hand.ToRail = false;
                return;
            }
            if (!navigation.IsPositioningComplete(hand) && Time.time - hand.LeavingSince < WalkToRailSeconds)
                return;
            navigation.TryStopOwnerMotion(hand);
            Vector3 from = hand.Way.BoatAnchorWorld, to = hand.Way.DockWorld;
            Quaternion facing = ShoreWalk.LookRotation(from, to, Quaternion.identity);
            hand.ToRail = false;
            hand.Leap = ShoreWalk.Single(from, facing, to, facing, ShoreWalk.JumpHeight, LeapSpeed);
            hand.Leap.Start();
        }

        private static void StepLeap(Dockhand hand)
        {
            Vector3 dock = hand.Way.DockWorld;
            if (hand.Leap.TrySample(out var position, out var rotation, out _, out bool done) && !done
                && CrewNavigationCoordinator.Instance.TrySetPoseOverrideWorld(hand, position, rotation))
                return;
            hand.Leap = null;
            StepAshore(hand, TryShore(dock, AshoreReach, out var ground) ? ground : dock, ShoreWalk.LookRotation(hand.Way.BoatAnchorWorld, dock, Quaternion.identity));
            LetGo(hand);
        }

        private static void LetGo(Dockhand hand)
        {
            _hands.Remove(hand);
            Citizens.LetGo(hand.Citizen);
            CrewDebugLog.Debug(Phase, hand.Crew.Name + " is done and goes back to their own affairs.");
        }

        // Gone with no way back: the boat left, or their body did.
        private static void Lose(Dockhand hand)
        {
            CrewDebugLog.Debug(Phase, hand.Crew.Name + " can't get back to the port.");
            Dismiss(hand, "the dockhand is gone");
        }

        // Out of it now; an item in hand goes straight back where it came from.
        private static void Dismiss(Dockhand hand, string why)
        {
            if (hand.Job is HaulLoadTask load)
                load.Abort(why);
            else if (hand.Job is HaulSellTask sale)
                sale.AbortAndUnmark();
            hand.Job = null;
            CrewNavigationCoordinator.Instance.DropActor(hand.Crew);
            _hands.Remove(hand);
            Citizens.Discard(hand.Citizen);
        }

        /// <summary>All of them, now: the port's people are going, or the mod is.</summary>
        internal static void DismissAll(string why)
        {
            foreach (var hand in _hands.ToList())
                Dismiss(hand, why);
        }

        // ---------------------------------------------------------------- money

        private static int Owed(int currency) => _hands.Where(h => h.Job is HaulLoadTask && !h.Paid && h.Currency == currency).Sum(h => h.Price);

        // The best of the supercargos awake; 0 with none.
        private static int SupercargoCharisma()
        {
            int best = 0;
            foreach (var c in VirtualCrewManager.Instance.Crew)
                if (c.Role == ShipRole.Supercargo && !c.IsExhausted && !(c.CurrentTask?.IsRest ?? false))
                    best = Mathf.Max(best, c.Charisma);
            return best;
        }

        /// <summary>What carrying an item costs here, and in which coin; false away from any port.</summary>
        internal static bool TryGetPrice(ShipItem item, int charisma, out int price, out int currency)
        {
            price = 0;
            currency = 0;
            if (!item || !SupercargoTradeService.TryFindNearestPortDude(out var dude) || !dude.GetPort())
                return false;
            var carrier = CarrierAt(dude);
            int porters = 0;
            if (carrier)
            {
                currency = (int)carrier.currency;
                porters = carrier.GetTransportPrice(item);
            }
            else
            {
                // No porters at this port: what they ask at any small one, in the region's coin.
                var region = dude.GetPort().region;
                currency = region == PortRegion.none ? (int)Currency.gold : (int)region;
                if (CurrencyMarket.instance)
                    porters = Mathf.RoundToInt(CurrencyMarket.instance.GetBuyPriceInCurrency((Currency)currency,
                        (121f + item.mass) * SmallPortMultiplier * 0.016f, withConversionFee: false));
            }
            price = DockhandRules.Price(porters, charisma);
            return true;
        }

        private const float SmallPortMultiplier = 2f;
        private const float CarrierRange = 300f;
        private const float CarrierRetrySeconds = 10f;

        private static PortDude _carrierFor;
        private static CargoCarrier _carrier;
        private static float _nextCarrierSearch;

        // The port's cargo service: the one whose man stands nearest its trader (their numbers aren't the ports').
        private static CargoCarrier CarrierAt(PortDude dude)
        {
            if (_carrierFor == dude && (_carrier || Time.unscaledTime < _nextCarrierSearch))
                return _carrier;
            _carrierFor = dude;
            _carrier = null;
            _nextCarrierSearch = Time.unscaledTime + CarrierRetrySeconds;
            var carriers = CargoCarrier.carriers;
            if (carriers == null)
                return null;
            float nearest = CarrierRange;
            foreach (var man in Object.FindObjectsOfType<CargoTransportDude>())
            {
                float distance = Vector3.Distance(man.transform.position, dude.transform.position);
                if (distance >= nearest || man.carrierIndex < 0 || man.carrierIndex >= carriers.Length || !carriers[man.carrierIndex])
                    continue;
                nearest = distance;
                _carrier = carriers[man.carrierIndex];
            }
            return _carrier;
        }

        private static void SayCannotPay()
        {
            if (Time.unscaledTime < _nextCannotPay)
                return;
            _nextCannotPay = Time.unscaledTime + CannotPayCooldown;
            CargoLoadService.Announce("bark.cargo.dockhands_cannot_pay", null, "Not enough money for dockhands");
        }

        /// <summary>The line under the toggle in the Supercargo window. Not what they charge: that would give away the supercargo's charisma.</summary>
        internal static string StatusLabel()
        {
            if (SupercargoCharisma() <= 0)
                return "Dockhands: no supercargo awake";
            if (!Citizens.Enabled)
                return "Dockhands: citizens are switched off";
            return "Dockhands: " + (_hands.Count > 0 ? _hands.Count + " at work" : "none at work");
        }

        /// <summary>For the harness.</summary>
        internal static List<string> Describe() => _hands.Select(h => h.Crew.Name + ": "
            + (h.Job != null ? h.Job.Label : h.Leap != null || h.ToRail ? "going ashore" : h.Citizen.Doing.ToString())
            + (h.Aboard ? " (crew body)" : " (ashore)") + " " + h.Price + "/" + h.Currency + (h.Paid ? " paid" : "")).ToList();
    }
}
