using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Looking for crew of a particular trade (docs/CrewSearch.md): word of one from the man who deals in rumors at the tavern, who
    /// may need paying to remember, or one sent for by a port's trader. Whoever is found waits at their port for
    /// <see cref="HoldDays"/>.
    /// </summary>
    internal static class CrewSearch
    {
        private const string Phase = "CrewSearch";
        internal const int HoldDays = 14;
        /// <summary>What it costs to jog a memory, and to have somebody sent for, in Gold Lions.</summary>
        internal const int MemoryPrice = 25, CommissionPrice = 100;
        /// <summary>One sent for knows their trade: truly at least this good at both the stats it goes by.</summary>
        internal const int LeastStat = 3;
        private const int GoldLions = 3;

        internal sealed class Found
        {
            internal Crewman Crew;
            internal Port Port;
        }

        private static readonly GameMoney Money = new GameMoney();
        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        /// <summary>The trades that can be asked for: all that are ever for hire, but for deckhands, who are everywhere.</summary>
        internal static List<RoleDefinition> Roles() =>
            BuiltInRoles.Current.All.Where(r => r.Id != ShipRole.Deckhand.ToString() && !r.IsUnknown && (r.HireWeight > 0 || r.HubHireWeight > 0)).ToList();

        // ------------------------------------------------------------------ rumors

        /// <summary>One of that trade waiting at this port or another of its region or island group, the nearest; null: none. They are held there.</summary>
        internal static Found Nearby(string roleId, Port here)
        {
            foreach (var port in new[] { here }.Concat(Near(TradeDesk.Neighbours(here), here)))
            {
                // Legendary crew are left for the Captain to find.
                var crew = PoolAt(port).FirstOrDefault(c => c.RoleId == roleId && !LegendaryCrewCatalog.IsLegendaryId(c.Id));
                if (crew == null) continue;
                Manager.PortPools.Hold(crew.Id, HoldDays);
                CrewDebugLog.Info(Phase, "A rumor at " + here.GetPortName() + " of " + crew.Name + ", " + roleId + ", at " + port.GetPortName() + ".");
                return new Found { Crew = crew, Port = port };
            }
            return null;
        }

        /// <summary>One nobody had heard of till now, at another port nearby, held there. A port on its own hears of the nearest few.</summary>
        internal static Found Remember(string roleId, Port here)
        {
            var ports = TradeDesk.Neighbours(here);
            if (ports.Count == 0)
                ports = Near(Port.ports.Where(p => p != here && GamePorts.IsReal(p) && p.GetDude()), here).Take(3).ToList();
            var port = ports.Count > 0 ? ports[Random.Range(0, ports.Count)] : here;
            var crew = Manager.NewRecruitOf(roleId);
            Manager.PortPools.Add(port.GetPortName(), port.hubPort, crew, HoldDays);
            CrewDebugLog.Info(Phase, "Paid at " + here.GetPortName() + " to hear of " + crew.Name + ", " + roleId + ", at " + port.GetPortName() + ".");
            return new Found { Crew = crew, Port = port };
        }

        private static List<Crewman> PoolAt(Port port) => Manager.PortPools.PoolAt(port.GetPortName(), port.hubPort);

        private static IEnumerable<Port> Near(IEnumerable<Port> ports, Port here) =>
            ports.OrderBy(p => (p.transform.position - here.transform.position).sqrMagnitude);

        // ------------------------------------------------------------------ sent for

        /// <summary>Has one of that trade sent for: they come walking to the trader here, and are held.</summary>
        internal static Crewman Commission(string roleId, Port here)
        {
            var crew = Manager.NewRecruitOf(roleId);
            crew = crew.WithLeast(LeastStat, crew.RoleInfo.PrimaryStats);
            float walk = PortRecruits.Arrive(crew);
            Manager.PortPools.Add(here.GetPortName(), here.hubPort, crew, HoldDays);
            CrewDebugLog.Info(Phase, crew.Name + ", " + roleId + ", sent for at " + here.GetPortName() + (walk > 0f ? ": " + walk.ToString("0") + " m to walk." : ": already there."));
            return crew;
        }

        // ------------------------------------------------------------------ paying

        /// <summary>The port's own coin; gold where it has none.</summary>
        internal static int CoinOf(Port port) => port.region == PortRegion.none ? GoldLions : (int)port.region;

        internal static int Price(int gold, Port port) => Mathf.Max(1, Money.Convert(gold, GoldLions, CoinOf(port)));

        internal static string PriceText(int gold, Port port) => Price(gold, port) + " " + PlayerGold.GetCurrencyName(CoinOf(port));

        internal static bool CanPay(int gold, Port port) => Money.Balance(CoinOf(port)) >= Price(gold, port);

        internal static bool TryPay(int gold, Port port)
        {
            if (!CanPay(gold, port)) return false;
            int price = Price(gold, port);
            Money.Take(CoinOf(port), price);
            Money.Record(-price, CoinOf(port));
            return true;
        }
    }
}
