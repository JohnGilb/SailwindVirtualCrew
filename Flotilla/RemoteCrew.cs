using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The bodies of the crew posted to the Captain's other ships (docs/Flotilla.md, Her crew aboard): at their rest spots, and
    /// under way a pilot at the helm and a lookout at her lookout station. Only to be looked at: no deck is mapped for them, so
    /// they stand where they are put. They go when the Captain takes her over and the crew's own bodies are there.
    /// </summary>
    internal static class RemoteCrew
    {
        private const float LookSeconds = 1f, SpawnSeconds = 0.2f, UpgradeSeconds = 2f;
        private const int MostUpgrades = 15;
        /// <summary>Further off than this they are posed less often.</summary>
        private const float PosedFullyWithin = 100f;
        private const float PosedEveryFrameWithin = 40f, FarPoseSeconds = 0.04f;
        /// <summary>Boarded, her crew's own bodies are waited for this long.</summary>
        private const float HandOverSeconds = 15f;
        private const float Spacing = 1.5f, FootRoom = 0.3f, LevelWithin = 0.15f, HelmStand = 1.15f;

        private sealed class Place
        {
            internal Vector3 At;
            internal Quaternion Facing = Quaternion.identity;
            internal Transform Wheel;
            internal bool LooksAbout;
        }

        private sealed class Hand
        {
            internal Crewman Crew;
            internal CrewAgent Agent;
            internal Place Place;
            internal float Unposed, NextUpgrade, NextTurn;
            internal int Upgrades;
            internal ICrewBodyAnimator Posed;
            internal Quaternion Looking;
        }

        private sealed class Ship
        {
            internal string Key;
            internal CrewBoatContext Boat;
            internal float BoardedAt = -1f;
            internal readonly List<Hand> Hands = new List<Hand>();
        }

        private static readonly Dictionary<string, Ship> Ships = new Dictionary<string, Ship>();
        // Spots found for those she has no saved rest spot for: theirs for as long as the game runs.
        private static readonly Dictionary<string, Dictionary<string, Place>> Found = new Dictionary<string, Dictionary<string, Place>>();
        private static readonly RaycastHit[] Hits = new RaycastHit[32];
        private static float _nextLook, _nextSpawn;

        private static VirtualCrewManager Manager => VirtualCrewManager.Instance;

        internal static void Tick()
        {
            if (!GameState.playing || GameState.currentlyLoading || Manager == null)
            {
                if (Ships.Count > 0)
                    Clear();
                return;
            }
            if (Time.unscaledTime >= _nextLook)
            {
                _nextLook = Time.unscaledTime + LookSeconds;
                Look();
            }
            if (Ships.Count == 0)
                return;
            SpawnOne();
            foreach (var ship in Ships.Values)
                foreach (var hand in ship.Hands)
                    Pose(ship, hand);
        }

        internal static void Clear()
        {
            foreach (var ship in Ships.Values)
                Remove(ship);
            Ships.Clear();
            Found.Clear();
            _nextLook = _nextSpawn = 0f;
        }

        // ------------------------------------------------------------------ talking to them

        private static Hand Find(Crewman crewman, out Ship aboard)
        {
            aboard = null;
            if (crewman == null || Ships.Count == 0)
                return null;
            foreach (var ship in Ships.Values)
                foreach (var hand in ship.Hands)
                    if (hand.Crew == crewman && hand.Agent != null && hand.Agent.VisualRoot)
                    {
                        aboard = ship;
                        return hand;
                    }
            return null;
        }

        internal static ICrewBodyAnimator BodyOf(Crewman crewman) => Find(crewman, out _)?.Agent.Body;

        internal static bool TryGetPose(Crewman crewman, out Vector3 feet, out Quaternion rotation)
        {
            var hand = Find(crewman, out _);
            feet = hand != null ? hand.Agent.VisualRoot.transform.position : Vector3.zero;
            rotation = hand != null ? hand.Agent.VisualRoot.transform.rotation : Quaternion.identity;
            return hand != null;
        }

        /// <summary>The ship they are seen aboard, when she isn't the one the Captain is with; else null.</summary>
        internal static CrewBoatContext BoatOf(Crewman crewman) =>
            Find(crewman, out var ship) != null && ship.Key != Manager.CurrentVesselKey ? ship.Boat : null;

        /// <summary>The Captain can talk to them: they serve with the Captain, or are seen aboard another of the Captain's ships.</summary>
        internal static bool IsAbout(Crewman crewman) => crewman != null && (Manager.Crew.Contains(crewman) || BoatOf(crewman) != null);

        /// <summary>Those of other ships who answer the Captain in person: the Supercargoes.</summary>
        internal static IEnumerable<Crewman> Answering()
        {
            foreach (var ship in Ships.Values)
                if (ship.Key != Manager.CurrentVesselKey)
                    foreach (var hand in ship.Hands)
                        if (hand.Crew.Role == ShipRole.Supercargo && hand.Agent != null && hand.Agent.VisualRoot)
                            yield return hand.Crew;
        }

        private static void Remove(Ship ship)
        {
            foreach (var hand in ship.Hands)
                hand.Agent?.Destroy();
            ship.Hands.Clear();
        }

        // ------------------------------------------------------------------ who is where

        private static void Look()
        {
            foreach (var top in VesselIdentity.OwnedVessels())
            {
                string key = top && top.gameObject.activeInHierarchy ? VesselIdentity.KeyFor(top) : null;
                if (key == null || key == Manager.CurrentVesselKey || Ships.ContainsKey(key)
                    || FlotillaService.DistanceTo(top) > RemoteCrewRules.ShownWithin || FlotillaShips.PostedTo(key).Count == 0)
                    continue;
                var boat = CrewBoatContextResolver.ResolveFor(top);
                if (boat != null)
                    Ships[key] = new Ship { Key = key, Boat = boat };
            }

            foreach (var ship in Ships.Values.ToList())
            {
                var top = ship.Boat.TopBoat;
                bool gone = !top || !ship.Boat.WorldBoat || !ship.Boat.WalkCol || !top.gameObject.activeInHierarchy || !VesselIdentity.IsOwned(top)
                    || FlotillaService.DistanceTo(top) > RemoteCrewRules.GoneBeyond;
                if (!gone && ship.Key == Manager.CurrentVesselKey)
                    gone = HandOver(ship);
                else if (!gone)
                {
                    ship.BoardedAt = -1f;
                    Muster(ship);
                    gone = ship.Hands.Count == 0;
                }
                if (!gone)
                    continue;
                Remove(ship);
                Ships.Remove(ship.Key);
            }
        }

        // The Captain has her: each body goes as soon as the crewman has their own.
        private static bool HandOver(Ship ship)
        {
            if (ship.BoardedAt < 0f)
                ship.BoardedAt = Time.time;
            var navigation = CrewNavigationCoordinator.Instance;
            for (int i = ship.Hands.Count - 1; i >= 0; i--)
                if (ship.Hands[i].Agent == null || navigation != null && navigation.HasBodyAboard(ship.Hands[i].Crew))
                    Dismiss(ship, i);
            return ship.Hands.Count == 0 || Time.time - ship.BoardedAt > HandOverSeconds;
        }

        private static void Dismiss(Ship ship, int index)
        {
            ship.Hands[index].Agent?.Destroy();
            ship.Hands.RemoveAt(index);
        }

        private static void Muster(Ship ship)
        {
            var posted = FlotillaShips.PostedTo(ship.Key);
            for (int i = ship.Hands.Count - 1; i >= 0; i--)
                if (!posted.Contains(ship.Hands[i].Crew))
                    Dismiss(ship, i);

            var top = ship.Boat.TopBoat;
            var captain = FlotillaService.CaptainOf(ship.Key);
            var ropes = top.GetComponent<BoatMooringRopes>();
            bool underWay = RemoteCrewRules.UnderWay(captain != null, captain != null && captain.Docking, RemoteCaptain.Moored(ropes),
                ropes && ropes.anchor && ropes.anchor.IsSet());
            float hour = FlotillaShips.HourAt(top);
            var pilot = RemoteCrewRules.AtPost(posted, ShipRole.Pilot, underWay, hour);
            var lookout = RemoteCrewRules.AtPost(posted, ShipRole.Lookout, underWay, hour);

            Manager.Vessels.All.TryGetValue(ship.Key, out var record);
            foreach (var crewman in posted)
            {
                var place = (crewman == pilot ? Helm(ship, record) : crewman == lookout ? LookoutStation(record) : null) ?? Rest(ship, record, crewman, posted);
                var hand = ship.Hands.FirstOrDefault(h => h.Crew == crewman);
                if (place == null)
                    continue;
                if (hand == null)
                    ship.Hands.Add(hand = new Hand { Crew = crewman });
                if (hand.Place == null || hand.Place.At != place.At || hand.Place.LooksAbout != place.LooksAbout || hand.Place.Facing != place.Facing)
                    hand.Looking = place.Facing;
                hand.Place = place;
            }
        }

        // ------------------------------------------------------------------ the places

        private static Place Helm(Ship ship, VesselSaveData record)
        {
            var boat = ship.Boat.WorldBoat;
            var wheel = boat.GetComponentsInChildren<GPButtonSteeringWheel>(false).FirstOrDefault(w => CrewStationScanner.RejectReason(w) == null);
            if (!wheel)
                return null;
            var place = new Place { Wheel = wheel.transform, Facing = CrewNavigationCoordinator.GetBowRotation() };
            string station = CrewStationScanner.StableKey("helm", wheel.transform, boat);
            if (record?.customWorkstationLocations != null && record.customWorkstationLocations.TryGetValue(station, out var own) && IsPoint(own?.localPosition))
            {
                place.At = OnDeck(ship, ToVector(own.localPosition));
                return place;
            }
            Vector3 anchor = CrewStationScanner.GetStationAnchorWorld(wheel, "helm");
            Vector3 stand = boat.InverseTransformPoint(anchor + CrewStationScanner.GetStandDirection(wheel.transform, "helm", boat) * HelmStand);
            // The deck under the wheel's own height: anything higher is an awning or the like.
            place.At = Footing(ship, stand + Vector3.up * CrewStationScanner.HelmStandMaxAboveAnchor, 4f, out var deck) ? deck : stand + Vector3.down;
            return place;
        }

        private static Place LookoutStation(VesselSaveData record)
        {
            var s = record?.lookoutStation;
            return s == null || !IsPoint(s.localPosition) ? null : new Place
            {
                At = ToVector(s.localPosition),
                Facing = IsPoint(s.localEulerAngles) ? Quaternion.Euler(ToVector(s.localEulerAngles)) : Quaternion.identity,
                LooksAbout = true,
            };
        }

        private static Place Rest(Ship ship, VesselSaveData record, Crewman crewman, List<Crewman> posted)
        {
            if (record?.crewRestLocations != null && record.crewRestLocations.TryGetValue(crewman.Id, out var saved) && IsPoint(saved?.localPosition))
                return new Place
                {
                    At = OnDeck(ship, ToVector(saved.localPosition)),
                    Facing = IsPoint(saved.localEulerAngles) ? CrewSpaceMapper.DeckFacing(Quaternion.Euler(ToVector(saved.localEulerAngles))) : Quaternion.identity,
                };

            if (!Found.TryGetValue(ship.Key, out var found))
                Found[ship.Key] = found = new Dictionary<string, Place>();
            if (found.TryGetValue(crewman.Id, out var known))
                return known;
            var taken = posted.Where(c => c != crewman).Select(c =>
                record?.crewRestLocations != null && record.crewRestLocations.TryGetValue(c.Id, out var r) && IsPoint(r?.localPosition) ? ToVector(r.localPosition)
                : found.TryGetValue(c.Id, out var f) ? f.At : (Vector3?)null).Where(p => p.HasValue).Select(p => p.Value).ToList();
            var place = FindSpot(ship, taken);
            if (place != null)
                found[crewman.Id] = place;
            return place;
        }

        // Hired for her, they never had a rest spot aboard: somewhere on her open deck, clear of the others.
        private static Place FindSpot(Ship ship, List<Vector3> taken)
        {
            var walk = ship.Boat.WalkCol;
            bool any = false;
            var bounds = new Bounds();
            foreach (var c in walk.GetComponentsInChildren<Collider>(false))
            {
                if (!c.enabled || c.isTrigger || c.bounds.size == Vector3.zero)
                    continue;
                if (!any) bounds = c.bounds;
                else bounds.Encapsulate(c.bounds);
                any = true;
            }
            if (!any)
                return null;

            // Not on a cabin roof or an awning: no higher than the helm's wheel.
            var wheel = ship.Boat.WorldBoat.GetComponentsInChildren<GPButtonSteeringWheel>(false).FirstOrDefault(w => CrewStationScanner.RejectReason(w) == null);
            float highest = wheel ? ship.Boat.WorldBoat.InverseTransformPoint(wheel.transform.position).y : float.MaxValue;
            Place best = null;
            float clearest = -1f;
            for (int i = 0; i < 80 && clearest < Spacing; i++)
            {
                var from = walk.InverseTransformPoint(new Vector3(Random.Range(bounds.min.x, bounds.max.x), bounds.max.y + 1f, Random.Range(bounds.min.z, bounds.max.z)));
                if (!Footing(ship, from, bounds.size.y + 2f, out var at) || at.y > highest || !Level(ship, at))
                    continue;
                float clear = taken.Count == 0 ? float.MaxValue : taken.Min(p => Vector3.Distance(p, at));
                if (clear <= clearest)
                    continue;
                clearest = clear;
                var inboard = new Vector3(0f, 0f, -at.z);
                best = new Place { At = at, Facing = Mathf.Abs(at.z) > 0.5f ? Quaternion.LookRotation(inboard, Vector3.up) : CrewNavigationCoordinator.GetBowRotation() };
            }
            return best;
        }

        private static bool Level(Ship ship, Vector3 at)
        {
            for (int i = 0; i < 4; i++)
            {
                var beside = at + Quaternion.Euler(0f, 90f * i, 0f) * Vector3.forward * FootRoom;
                if (!Footing(ship, beside + Vector3.up * 1.8f, 2.2f, out var ground) || Mathf.Abs(ground.y - at.y) > LevelWithin)
                    return false;
            }
            return true;
        }

        // A saved spot may be a little off the planks.
        private static Vector3 OnDeck(Ship ship, Vector3 local) =>
            Footing(ship, local + Vector3.up * 0.75f, 2f, out var at) ? at : local;

        // The first thing to stand on below a place, all in her own coordinates: her walk collider is a copy that lies level elsewhere.
        private static bool Footing(Ship ship, Vector3 fromLocal, float within, out Vector3 at)
        {
            at = fromLocal;
            var walk = ship.Boat.WalkCol;
            int count = Physics.RaycastNonAlloc(walk.TransformPoint(fromLocal), -walk.up, Hits, within, ~0, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            for (int i = 0; i < count; i++)
                if (Hits[i].distance < nearest && Hits[i].transform.IsChildOf(walk))
                {
                    nearest = Hits[i].distance;
                    at = walk.InverseTransformPoint(Hits[i].point);
                }
            return nearest < float.MaxValue;
        }

        private static bool IsPoint(float[] values) => values != null && values.Length >= 3;

        private static Vector3 ToVector(float[] v) => new Vector3(v[0], v[1], v[2]);

        // ------------------------------------------------------------------ the bodies

        // One at a time: dressing a body takes a while.
        private static void SpawnOne()
        {
            if (Time.unscaledTime < _nextSpawn)
                return;
            foreach (var ship in Ships.Values)
            {
                if (ship.BoardedAt >= 0f || ship.Key == Manager.CurrentVesselKey || !ship.Boat.WorldBoat)
                    continue;
                foreach (var hand in ship.Hands)
                {
                    if (hand.Agent != null && hand.Agent.VisualRoot)
                        continue;
                    // Still drawn aboard the ship the Captain has just left.
                    if (CrewNavigationCoordinator.Instance != null && CrewNavigationCoordinator.Instance.HasBodyAboard(hand.Crew))
                        continue;
                    _nextSpawn = Time.unscaledTime + SpawnSeconds;
                    hand.Agent?.Destroy();
                    hand.Agent = CrewVisualFactory.SpawnVisual(ship.Boat.WorldBoat, hand.Place.At, hand.Place.Facing, hand.Crew.Id, hand.Crew.ModelIndex, hand.Crew);
                    hand.Posed = null;
                    CrewDebugLog.Debug("Flotilla", hand.Crew.Name + " (" + hand.Crew.Role + ") is seen aboard " + ship.Key + " at " + hand.Place.At
                        + (hand.Place.Wheel ? ", at the helm." : hand.Place.LooksAbout ? ", on lookout." : "."));
                    return;
                }
            }
        }

        private static void Pose(Ship ship, Hand hand)
        {
            if (hand.Agent == null || !hand.Agent.VisualRoot)
                return;
            var place = hand.Place;
            if (place.LooksAbout && !PlayClock.Paused)
            {
                if (Time.time >= hand.NextTurn)
                {
                    hand.NextTurn = Time.time + 10f;
                    hand.Looking = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
                }
                hand.Agent.VisualRoot.transform.localRotation = Quaternion.Slerp(hand.Agent.VisualRoot.transform.localRotation, hand.Looking, Time.deltaTime * 1.5f);
            }
            else if (!place.LooksAbout)
                hand.Agent.VisualRoot.transform.localRotation = place.Facing;
            hand.Agent.VisualRoot.transform.localPosition = place.At;

            var body = hand.Agent.Body;
            if (body == null)
            {
                // A simple figure until the Player Model mod is ready to dress them.
                if (hand.Upgrades < MostUpgrades && Time.time >= hand.NextUpgrade && PlayerModelCrewBodies.IsEnabled)
                {
                    hand.NextUpgrade = Time.time + UpgradeSeconds;
                    hand.Upgrades++;
                    CrewVisualFactory.TryUpgradeToAnimatedBody(hand.Agent, hand.Crew);
                }
                return;
            }
            if (PlayClock.Paused && hand.Posed == body)
                return;
            hand.Unposed += Time.deltaTime;
            float off = FlotillaService.DistanceTo(ship.Boat.TopBoat);
            float every = off >= PosedFullyWithin || !CrewSight.Sees(hand.Agent.VisualRoot.transform, body) ? CrewNavigationCoordinator.UnseenPoseSeconds
                : off >= PosedEveryFrameWithin ? FarPoseSeconds : 0f;
            if (hand.Posed == body && hand.Unposed < every)
                return;
            body.SpeedMps = 0f;
            if (place.Wheel)
                body.SetAction(CrewBodyAction.Helm, place.Wheel);
            body.Tick(hand.Unposed);
            hand.Posed = body;
            hand.Unposed = 0f;
        }
    }
}
