using System.Linq;
using NUnit.Framework;
using SailwindVirtualCrew.Core.Json;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>What the crew keep per vessel, out of the manager (architecture step 6).</summary>
    [TestFixture]
    public class VesselRecordsTests
    {
        private VesselRecords _v;

        [SetUp]
        public void SetUp()
        {
            _v = new VesselRecords();
            _v.SetCurrent("dhow");
        }

        [Test]
        public void NothingIsKeptWithoutACurrentVessel()
        {
            var none = new VesselRecords();
            none.SetFriendlyName("Ghost");
            none.SetRestLocation("a", new[] { 1f, 2f, 3f }, null);
            Assert.That(none.All, Is.Empty);
            Assert.That(none.Current, Is.Null);
            Assert.That(none.TryGetLookoutStation(out _), Is.False);
        }

        [Test]
        public void NamesPerVesselAndSail()
        {
            _v.SetFriendlyName("Sea Biscuit");
            _v.SetSailName("main", "Big One");
            _v.SetCurrent("cog");
            Assert.That(_v.FriendlyName, Is.Null);
            Assert.That(_v.TryGetSailName("main", out _), Is.False, "per vessel");
            _v.SetCurrent("dhow");
            Assert.That(_v.FriendlyName, Is.EqualTo("Sea Biscuit"));
            Assert.That(_v.TryGetSailName("main", out string n) && n == "Big One", Is.True);
            _v.SetSailName("main", "");
            Assert.That(_v.TryGetSailName("main", out _), Is.False, "an empty name clears it");
        }

        [Test]
        public void GroupsRoundTripWithoutAllSails()
        {
            var g = new SailGroup("Fore", id: "g1");
            g.AddIdentifier("jib");
            _v.StoreGroups(new[] { new SailGroup("All", isAllSails: true), g });
            var back = _v.LoadGroups();
            Assert.That(back.Select(x => (x.Id, x.Name)), Is.EqualTo(new[] { ("g1", "Fore") }));
            Assert.That(back[0].MemberIdentifiers, Is.EquivalentTo(new[] { "jib" }));
        }

        [Test]
        public void PlacesNeedAFullPositionAndACrowsNestAWayUp()
        {
            _v.SetRestLocation("ann", new[] { 1f, 2f }, null);
            Assert.That(_v.TryGetRestLocation("ann", out _, out _), Is.False, "two coordinates is no place");
            _v.SetRestLocation("ann", new[] { 1f, 2f, 3f }, null);
            Assert.That(_v.TryGetRestLocation("ann", out var pos, out var euler) && pos[2] == 3f && euler == null, Is.True);
            Assert.That(_v.HasAnyRestLocation, Is.True);
            _v.ClearRestLocation("ann");
            Assert.That(_v.HasAnyRestLocation, Is.False);

            _v.SetLookoutStation(new[] { 0f, 9f, 0f }, new[] { 0f, 0f, 0f }, isCrowsNest: true, approach: null);
            Assert.That(_v.TryGetLookoutStation(out _), Is.False, "a crow's nest with no way up");
            _v.SetLookoutStation(new[] { 0f, 9f, 0f }, new[] { 0f, 0f, 0f }, isCrowsNest: true, approach: new[] { 0f, 1f, 0f });
            Assert.That(_v.TryGetLookoutStation(out var station) && station.isCrowsNest, Is.True);
            _v.ClearLookoutStation();
            Assert.That(_v.TryGetLookoutStation(out _), Is.False);

            _v.SetWorkstation("helm", new[] { 1f, 1f, 1f }, new[] { 0f, 90f, 0f });
            Assert.That(_v.TryGetWorkstation("helm", out _, out var e) && e[1] == 90f, Is.True);
        }

        [Test]
        public void ABedCanBeKeptForOneOfTheCrew()
        {
            _v.SetBedReserved("item:7", true);
            _v.SetBedCrew("item:7", "ana");
            Assert.That(_v.IsBedReserved("item:7"), Is.False, "no longer the Captain's");
            Assert.That(_v.BedCrew("item:7"), Is.EqualTo("ana"));
            _v.SetBedCrew("item:8", "ana");
            Assert.That(_v.BedCrew("item:7"), Is.Null, "one bed each");
            Assert.That(_v.HasOwnBed("ana"), Is.True);
            _v.SetBedReserved("item:8", true);
            Assert.That(_v.BedCrew("item:8"), Is.Null);
            Assert.That(_v.IsBedReserved("item:8"), Is.True);
            _v.SetBedCrew("item:9", "ben");
            _v.ForgetCrew("ben");
            Assert.That(_v.Current.crewBeds, Is.Null, "gone from the crew");
        }

        [Test]
        public void ReservedBedsArePerVessel()
        {
            Assert.That(_v.IsBedReserved("item:7"), Is.False);
            _v.SetBedReserved("item:7", true);
            _v.SetBedReserved("item:7", true);
            Assert.That(_v.Current.reservedBeds, Is.EqualTo(new[] { "item:7" }));
            _v.SetCurrent("cog");
            Assert.That(_v.IsBedReserved("item:7"), Is.False, "per vessel");
            _v.SetCurrent("dhow");
            _v.SetBedReserved("item:7", false);
            Assert.That(_v.IsBedReserved("item:7"), Is.False);
            _v.SetBedReserved(null, true);
            Assert.That(_v.Current.reservedBeds, Is.Empty);
        }

        [Test]
        public void KeptCargoAndStowedSails()
        {
            _v.SetCargoKept(42, true);
            _v.SetCargoKept(42, true);
            Assert.That(_v.Current.keptCargoInstanceIds, Is.EqualTo(new[] { 42 }));
            _v.SetCargoKept(42, false);
            Assert.That(_v.IsCargoKept(42), Is.False);

            _v.AddStowed(new StowedSailSaveData { sailIdentifier = "main", friendlyName = "Big One" });
            _v.AddStowed(new StowedSailSaveData { sailIdentifier = "main" });
            Assert.That(_v.StowedSails.Count(), Is.EqualTo(1), "once per sail");
            Assert.That(_v.TryGetSailName("main", out string name) && name == "Big One", Is.True, "the name is kept");
            _v.RemoveStowed("main");
            Assert.That(_v.StowedSails, Is.Empty);
        }

        [Test]
        public void FavoritesLoseTheirGroupAndHotkeysStayUnique()
        {
            var group = new SailGroup("Fore", id: "g1");
            var trim = FavoriteAction.Trim(group);
            var custom = FavoriteAction.Custom("Both");
            custom.commands.Add(new FavoriteActionGroupCommand { groupId = "g1" });
            var other = FavoriteAction.Custom("Other");
            other.commands.Add(new FavoriteActionGroupCommand { groupId = "g2" });
            _v.Current.favoriteActions.AddRange(new[] { trim, custom, other });

            _v.SetFavoriteKey(trim, 49);
            _v.SetFavoriteKey(other, 49);
            Assert.That((trim.keyCode, other.keyCode), Is.EqualTo((0, 49)), "the key moves");

            _v.RemoveFavoritesForGroup("g1");
            Assert.That(_v.Current.favoriteActions, Is.EqualTo(new[] { other }), "its own favorites and emptied customs go");
        }

        [Test]
        public void ARecordKeptUnderTheModelNameMovesToTheSaveIndexKeyOnce()
        {
            _v.SetFriendlyName("Swift");
            _v.AdoptLegacy("vessel#12", "dhow");
            Assert.That(_v.CurrentKey, Is.EqualTo("vessel#12"), "the current vessel follows its record");
            Assert.That(_v.All.ContainsKey("dhow"), Is.False);
            Assert.That(_v.FriendlyName, Is.EqualTo("Swift"));

            _v.AdoptLegacy("vessel#40", "dhow");
            Assert.That(_v.All.ContainsKey("vessel#40"), Is.False, "a second dhow does not take the first one's record");
        }

        [Test]
        public void ShipsShowTheirFriendlyNameThenModelName()
        {
            _v.SetModelName("vessel#3", "cog");
            Assert.That(_v.DisplayName("vessel#3"), Is.EqualTo("cog"));
            _v.SetCurrent("vessel#3");
            _v.SetFriendlyName("Albatross");
            Assert.That(_v.DisplayName("vessel#3"), Is.EqualTo("Albatross"));
            Assert.That(_v.DisplayName("vessel#9"), Is.EqualTo("vessel#9"), "unknown vessels show their key");
        }

        [Test]
        public void TheLookoutIgnoresAVesselUntilUnmarked()
        {
            Assert.That(_v.IsLookoutIgnored("dhow"), Is.False, "none to begin with");
            _v.SetLookoutIgnored("vessel#9", false);
            Assert.That(_v.All.ContainsKey("vessel#9"), Is.False, "no record made for nothing");

            _v.SetLookoutIgnored("vessel#3", true);
            Assert.That(_v.IsLookoutIgnored("vessel#3"), Is.True);
            Assert.That(_v.IsLookoutIgnored("dhow"), Is.False, "per vessel");

            var loaded = JsonData.Deserialize<VesselSaveData>(JsonData.Serialize(_v.All["vessel#3"]));
            Assert.That(loaded.lookoutIgnored, Is.True, "kept in the save");

            _v.SetLookoutIgnored("vessel#3", false);
            Assert.That(_v.IsLookoutIgnored("vessel#3"), Is.False);
        }

        [Test]
        public void EveryoneServesUntilLeftOffAndLeftCrewAreForgotten()
        {
            Assert.That(_v.IsCrewActive("dinghy", "a"), Is.True, "on by default, even on a vessel never seen");
            Assert.That(_v.SetCrewActive("dinghy", "a", false), Is.True);
            Assert.That(_v.SetCrewActive("dinghy", "a", false), Is.False, "no change the second time");
            _v.SetCrewActive("dinghy", "b", false);
            Assert.That(_v.IsCrewActive("dinghy", "a"), Is.False);
            Assert.That(_v.IsCrewActive("dhow", "a"), Is.True, "per vessel");

            _v.SetCrewActive("dinghy", "a", true);
            Assert.That(_v.IsCrewActive("dinghy", "a"), Is.True);

            _v.ForgetCrew("b");
            Assert.That(_v.All["dinghy"].inactiveCrewIds, Is.Null, "nothing left to note");

            _v.SetCrewActive("dinghy", "c", false);
            _v.PruneInactiveCrew(new[] { "a" });
            Assert.That(_v.IsCrewActive("dinghy", "c"), Is.True, "crew no longer on the roster are dropped");
        }
    }
}
