using System;
using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The role registry (architecture step 7).</summary>
    [TestFixture]
    public class RoleTests
    {
        private static RoleRegistry BuiltIns()
        {
            var registry = new RoleRegistry();
            BuiltInRoles.RegisterAll(registry);
            return registry;
        }

        [Test]
        public void EveryBuiltInRoleIsRegisteredByName()
        {
            var registry = BuiltIns();
            foreach (ShipRole role in Enum.GetValues(typeof(ShipRole)))
            {
                if (role == ShipRole.Other) continue;
                Assert.That(registry.IsKnown(role.ToString()), role.ToString());
                Assert.That(BuiltInRoles.ToShipRole(role.ToString()), Is.EqualTo(role));
            }
            Assert.That(registry.Get("ChiefOfficer").DisplayName, Is.EqualTo("First Officer"));
            Assert.That(BuiltInRoles.ToShipRole("mymod.gunner"), Is.EqualTo(ShipRole.Other));
            Assert.That(BuiltInRoles.ToShipRole("Other"), Is.EqualTo(ShipRole.Other));
        }

        [Test]
        public void HireWeightsMatchTheTable()
        {
            var registry = BuiltIns();
            Assert.That(registry.All.Sum(r => r.HireWeight), Is.EqualTo(800));
            Assert.That(registry.All.Sum(r => r.HubHireWeight), Is.EqualTo(800));
            // Roll 0..579 is a deckhand, 580..619 a navigator, ... in table order.
            Assert.That(registry.PickForHire(false, n => 0).Id, Is.EqualTo("Deckhand"));
            Assert.That(registry.PickForHire(false, n => 579).Id, Is.EqualTo("Deckhand"));
            Assert.That(registry.PickForHire(false, n => 580).Id, Is.EqualTo("Navigator"));
            Assert.That(registry.PickForHire(false, n => 799).Id, Is.EqualTo("Steward"));
            Assert.That(registry.PickForHire(true, n => 400).Id, Is.EqualTo("Navigator"));
            Assert.That(registry.All.Where(r => r.Id == "Chef").Single().HireWeight, Is.EqualTo(0), "the chef is not offered yet");
        }

        [Test]
        public void ProfitSharesMatchTheOldTable()
        {
            var registry = BuiltIns();
            int Share(ShipRole r) => registry.Get(r.ToString()).ProfitSharePercent;
            Assert.That(Share(ShipRole.Deckhand), Is.EqualTo(1));
            Assert.That(Share(ShipRole.Quartermaster), Is.EqualTo(2));
            Assert.That(Share(ShipRole.Supercargo), Is.EqualTo(2));
            Assert.That(Share(ShipRole.Lookout), Is.EqualTo(3));
            Assert.That(Share(ShipRole.Pilot), Is.EqualTo(3));
            Assert.That(Share(ShipRole.Navigator), Is.EqualTo(4));
            Assert.That(Share(ShipRole.ChiefOfficer), Is.EqualTo(7));
        }

        [Test]
        public void RegistryRefusesDuplicatesAndAnswersUnknownIds()
        {
            var registry = BuiltIns();
            Assert.Throws<InvalidOperationException>(() => registry.Register(new RoleDefinition { Id = "Deckhand" }));
            registry.Register(new RoleDefinition { Id = "mymod.gunner", DisplayName = "Gunner", PrimaryStats = new[] { "S", "Co" }, OwnerModId = "mymod" });
            Assert.That(registry.Get("mymod.gunner").DisplayName, Is.EqualTo("Gunner"));
            var unknown = registry.Get("othermod.surgeon");
            Assert.That(unknown.IsUnknown, Is.True);
            Assert.That(unknown.Id, Is.EqualTo("othermod.surgeon"));
            Assert.That(unknown.DisplayName, Does.Contain("othermod.surgeon"));
            Assert.That(registry.PickForHire(false, n => n - 1).Id, Is.Not.EqualTo("mymod.gunner"), "a role with no hire weight is never offered");
        }

        [Test]
        public void ACrewmanWithAnUnknownRoleIsKeptThroughASave()
        {
            var d = new Crewman("Bones", ShipRole.Deckhand, new Random(3)).ToSaveData();
            d.roleId = "othermod.surgeon";
            Crewman c = ModSaveTests.ToCrewman(d);
            Assert.That(c.Role, Is.EqualTo(ShipRole.Other), "no built-in duties");
            Assert.That(c.RoleId, Is.EqualTo("othermod.surgeon"));
            Assert.That(c.RoleInfo.IsUnknown, Is.True);
            Assert.That(c.RoleInfo.ProfitSharePercent, Is.EqualTo(1), "paid the base share");
            Assert.That(c.AdvertisedStatLine(), Does.Match(@"^Str: \d+    Dex: \d+$"), "unknown roles fall back to Str/Dex");

            var json = SailwindVirtualCrew.Core.Json.JsonData.Serialize(c.ToSaveData());
            var again = SailwindVirtualCrew.Core.Json.JsonData.Deserialize<CrewmanSaveData>(json);
            Assert.That(again.roleId, Is.EqualTo("othermod.surgeon"), "saved again with its id");
            Assert.That(ModSaveTests.ToCrewman(again).RoleId, Is.EqualTo("othermod.surgeon"));
        }

        [Test]
        public void ALegacySaveWithoutARoleIdUsesTheEnum()
        {
            var d = new Crewman("Ada", ShipRole.Navigator, new Random(7)).ToSaveData();
            d.roleId = null;
            Crewman c = ModSaveTests.ToCrewman(d);
            Assert.That(c.Role, Is.EqualTo(ShipRole.Navigator));
            Assert.That(c.RoleId, Is.EqualTo("Navigator"));
            Assert.That(c.ToSaveData().roleId, Is.EqualTo("Navigator"), "the next save writes the id");
        }

        [Test]
        public void AFutureEnumNameStillLoadsTheRestOfTheSave()
        {
            var json = "{\"name\":\"Nemo\",\"role\":\"Gunner\",\"roleId\":\"mymod.gunner\",\"strength\":4}";
            var d = SailwindVirtualCrew.Core.Json.JsonData.Deserialize<CrewmanSaveData>(json);
            Assert.That(d.strength, Is.EqualTo(4));
            Assert.That(ModSaveTests.ToCrewman(d).RoleId, Is.EqualTo("mymod.gunner"));
        }
    }
}
