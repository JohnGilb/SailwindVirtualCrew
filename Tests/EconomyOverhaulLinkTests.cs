using System;
using System.Linq;
using HarmonyLib;
using NUnit.Framework;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// Economy Overhaul (1.2.4) finds these members of ours by name and signature (its VirtualCrewCompatibility). When one
    /// changes it only logs a warning and goes without: loans aren't repaid, damage isn't priced, pay isn't counted.
    /// </summary>
    public class EconomyOverhaulLinkTests
    {
        private static Type Ours(string name) => typeof(Plugin).Assembly.GetType("SailwindVirtualCrew." + name, true);

        [TestCase("SupercargoTradeService", "TrySellCargoAtPort", typeof(bool), "item,market,goodIndex", typeof(ShipItem), typeof(IslandMarket), typeof(int))]
        [TestCase("SupercargoTradeService", "GetSellPrice", typeof(int), null, typeof(IslandMarket), typeof(int), typeof(int))]
        [TestCase("VirtualCrewManager", "RecordCargoSale", typeof(void), null, typeof(ShipItem), typeof(int), typeof(int))]
        [TestCase("VirtualCrewManager", "RecordCargoPurchase", typeof(void), null, typeof(ShipItem), typeof(int), typeof(int))]
        public void TheMethodsItLooksForAreThere(string type, string name, Type returns, string parameterNames, params Type[] parameters)
        {
            var method = AccessTools.Method(Ours(type), name, parameters);
            Assert.That(method, Is.Not.Null);
            Assert.That(method.ReturnType, Is.EqualTo(returns));
            // Its patch takes the arguments by name.
            if (parameterNames != null)
                Assert.That(string.Join(",", method.GetParameters().Select(p => p.Name)), Is.EqualTo(parameterNames));
        }

        [Test]
        public void TheStewardsWaterIsThere()
        {
            var method = AccessTools.Method(Ours("VirtualCrewManager"), "IsStewardWaterSource");
            Assert.That(method?.ReturnType, Is.EqualTo(typeof(bool)));
            Assert.That(method.GetParameters()[0].ParameterType, Is.EqualTo(typeof(ShipItemBottle)));
            Assert.That(method.GetParameters()[0].Name, Is.EqualTo("bottle"));
        }

        [Test]
        public void ThePayRecordsAreThere()
        {
            foreach (string name in new[] { "PendingEconomySale", "PendingEconomyPurchase" })
                Assert.That(AccessTools.Field(Ours("CrewPayPatchState"), name)?.IsStatic, Is.True, name);
            Assert.That(AccessTools.PropertyGetter(Ours("VirtualCrewManager"), "Instance")?.IsStatic, Is.True);
        }

        /// <summary>Its trade office offers crew and hires them by adding to our list.</summary>
        [Test]
        public void WhatItsTradeOfficeHiresWithIsThere()
        {
            var manager = Ours("VirtualCrewManager");
            Assert.That(typeof(System.Collections.IList).IsAssignableFrom(AccessTools.Property(manager, "Crew")?.PropertyType), Is.True);
            Assert.That(AccessTools.Property(manager, "FirstOfficerCount")?.PropertyType, Is.EqualTo(typeof(int)));
            Assert.That(typeof(Crewman).FullName, Is.EqualTo("SailwindVirtualCrew.Crewman"));
            Assert.That(typeof(ShipRole).FullName, Is.EqualTo("SailwindVirtualCrew.ShipRole"));
            Assert.That(typeof(Crewman).GetConstructor(new[] { typeof(string), typeof(ShipRole), typeof(Random) }), Is.Not.Null);
            foreach (string role in new[] { "Deckhand", "Navigator", "Pilot", "ChiefOfficer", "Chef", "Quartermaster", "Supercargo", "Lookout", "Steward" })
                Assert.That(Enum.IsDefined(typeof(ShipRole), role), Is.True, role);
        }

        /// <summary>It asks to load after us, so a dependency of ours on it is a cycle, and then BepInEx loads no mods at all.</summary>
        [Test]
        public void WeDoNotDependOnIt() =>
            Assert.That(typeof(Plugin).GetCustomAttributesData()
                .Where(a => a.AttributeType.Name == "BepInDependency")
                .Select(a => (string)a.ConstructorArguments[0].Value), Has.None.EqualTo("DogEggz.EconomyOverhaul"));
    }
}
