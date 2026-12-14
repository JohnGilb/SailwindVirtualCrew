using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The people of a port (docs/Citizens.md): while the player is in or near one, a dozen or so (more at a higher density) walk its streets, look
    /// over the stalls, carry crates, sit, drink, stop for a word and remark on the Captain. They are scenery: no
    /// colliders, nothing saved, and they exist only around the player (<see cref="CitizenRules.ShouldCull"/>).
    ///
    /// Cost is kept down by doing the expensive things once and a little at a time: looks are merged from the port's own
    /// characters (<see cref="CitizenLooks"/>) and places found (<see cref="CitizenSpots"/>) within a budget a frame,
    /// at most one citizen plans a walk each frame, and bodies out of sight or far off are posed seldom.
    /// What they do is in CitizensLife.cs.
    /// </summary>
    internal static partial class Citizens
    {
        private const string Phase = "Citizens";
        private const float CheckInterval = 1f;
        // The player this near a trader brings out his port's people; they go once the player is this far from him.
        private const float ShowRange = 130f;
        private const float HideRange = 230f;
        // Setting up (looks, places) may take this long a frame.
        private const double SetupMilliseconds = 1.0;
        // The port's scenery must have been there this long before its streets are baked (colliders arrive late); a port
        // that never reports any is taken as it is after the longer wait.
        private const float SceneryPatience = 3f;
        private const float NoSceneryPatience = 20f;
        // The town fills up this long after the player arrives; from then on people turn up one at a time.
        private const float FillSeconds = 6f;
        private const int FillAtOnce = 4;
        // Beyond this many looks a large crowd shares them; each is a mesh of its own.
        private const int MostLooks = 40;

        // Bodies nearer than this move every frame; further off, every few frames.
        private const float FullDetail = 22f, HalfDetail = 45f;
        private const float ShadowRange = 28f;
        // Nobody appears in view nearer than this (or than the second, while the town fills).
        private const float HideByDistance = 70f, HideByDistanceFilling = 25f;
        private const float NearestSpawn = 9f;
        private const int MostCrates = 5, MostCratesInCrowd = 12;

        private static PortDude _dude;
        private static GameObject _root;
        private static System.Random _random;
        private static CitizenLooks _looks;
        private static CitizenSpots _spots, _surveying;
        private static CitizenSpeech _speech;
        private static IEnumerator _makingLooks, _survey;
        private static int _surveyedVersion, _surveyedCrowd, _looksAskedFor;
        private static float _nextCheck;
        private static float _sceneryAt, _arrivedAt, _fillingUntil;
        private static readonly List<Citizen> _out = new List<Citizen>();
        private static readonly List<CitizenBody> _resting = new List<CitizenBody>();
        private static readonly List<CitizenCrate> _crates = new List<CitizenCrate>();
        private static List<GameObject> _cratePrefabs;
        // The player's eyes, in the port's frame, and how much they're on the waterfront (0 to 1).
        private static Vector3 _player;
        private static float _waterfront;
        private static Camera _camera;

        internal static bool Enabled => Plugin.CitizensEnabled == null || Plugin.CitizensEnabled.Value;
        /// <summary>The density set for the kind of port the player is at (the game's own hubs, or any other).</summary>
        private static float Density
        {
            get
            {
                var port = _dude ? _dude.GetPort() : null;
                var entry = port && port.hubPort ? Plugin.CitizensHubDensity : Plugin.CitizensSmallPortDensity;
                return entry != null ? entry.Value : 1f;
            }
        }
        private static int Most => CitizenRules.Crowd(Density);
        private static float CullDistance => Plugin.CitizensDistance != null ? Plugin.CitizensDistance.Value : 90f;
        private static double Hour => Sun.sun ? Sun.sun.localTime : 12.0;
        private static Vector3 Origin => _root.transform.position;

        // ---------------------------------------------------------------- for the harness and other systems

        /// <summary>The port whose people are out, or null.</summary>
        internal static string ActivePort => _dude && _dude.GetPort() ? _dude.GetPort().GetPortName() : null;

        internal static List<Citizen> Out => _out;

        /// <summary>A port's people are about, or getting ready to be.</summary>
        internal static bool Present => _root;

        internal static Dictionary<string, object> Describe() => new Dictionary<string, object>
        {
            ["port"] = ActivePort,
            ["looks"] = _looks?.Ready.Count ?? 0,
            ["donors"] = _looks?.Donors ?? 0,
            ["partsRead"] = _looks?.PartsRead ?? 0,
            ["spots"] = _spots?.Describe(),
            ["out"] = _out.Count,
            ["wanted"] = Wanted(),
            ["density"] = Density,
            ["waterfront"] = _waterfront,
            ["carrying"] = _out.Count(c => c.Crate != null),
            ["crates"] = _crates.Count,
            ["people"] = _out.Select(c => c.Describe()).ToList(),
            ["saying"] = _speech?.Showing(),
            ["said"] = _speech?.Said ?? 0,
            ["lastSaid"] = _speech?.LastSaid,
            ["hails"] = Hails,
            ["remarks"] = RemarksMade,
        };

        /// <summary>Whether a citizen other than <paramref name="who"/> has a place within <paramref name="spacing"/> of here (crew on leave ask).</summary>
        internal static bool IsTaken(object who, Vector3 world, float spacing)
        {
            if (!_root)
                return false;
            Vector3 local = world - Origin;
            foreach (var c in _out)
                if (c != who && c.Spot != null && Flat(c.Spot.Stand - local).sqrMagnitude < spacing * spacing)
                    return true;
            return false;
        }

        // ---------------------------------------------------------------- frame

        internal static void Tick()
        {
            if (!ReferenceEquals(_dude, null) && (!_dude || !_root))
                Leave();   // the port went, and everything under it

            if (Time.unscaledTime >= _nextCheck)
            {
                _nextCheck = Time.unscaledTime + CheckInterval;
                Check();
            }
            if (!_root)
                return;

            SetUp();
            float dt = Mathf.Min(PlayClock.DeltaTime, 0.1f);
            if (dt <= 0f || !_camera || _spots == null)
                return;
            _player = _camera.transform.position - Origin;
            TickLife(dt);
            _speech.Tick();
        }

        internal static void Shutdown() => Leave();

        // Once a second: which port, whether its streets are baked and looked over, and how many should be about.
        private static void Check()
        {
            _camera = Camera.main;
            if (!Enabled || !_camera || !Refs.charController || GameState.currentlyLoading)
            {
                Leave();
                return;
            }
            Vector3 player = _camera.transform.position;
            PortDude nearest = NearestDude(player, out float distance);
            // Not while some of them carry the ship's cargo: their work is at the boat, wherever the Captain has gone.
            if (_dude && !Dockhands.AtWork && (nearest != _dude && distance < ShowRange || Vector3.Distance(player, _dude.transform.position) > HideRange))
                Leave();
            if (!_dude && nearest && distance < ShowRange)
                Arrive(nearest);
            if (!_dude || !SceneryThere())
                return;

            if (Most <= 0 && _spots == null)
                return;
            ShoreNavMesh.SetTownWanted(_dude);
            // Again for a larger crowd: the places were found for fewer.
            if (_survey == null && ShoreNavMesh.CoversTown(_dude) && (_surveyedVersion != ShoreNavMesh.Version || Most > _surveyedCrowd))
            {
                _surveyedVersion = ShoreNavMesh.Version;
                _surveyedCrowd = Most;
                _surveying = new CitizenSpots(_root.transform, _dude, _random, Most);
                _survey = _surveying.Survey();
            }
            if (_spots == null || _looks.Ready.Count == 0)
                return;
            if (_fillingUntil < 0f)
                _fillingUntil = PlayClock.Now + Mathf.Max(FillSeconds, 2f + Wanted() / (float)FillAtOnce);
            _player = player - Origin;
            _waterfront = _spots.Bollards.Count == 0 ? 0f : (float)CitizenRules.Waterfront(_spots.Bollards.Min(b => Vector3.Distance(b, _player)));
            Cull();
            KeepCrates();
            Populate();
        }

        private static void Arrive(PortDude dude)
        {
            _dude = dude;
            _root = new GameObject("VC_Citizens");
            // Under the port, so the floating origin carries everyone; its own axes are the world's.
            _root.transform.SetParent(dude.GetPort().transform, true);
            _root.transform.position = dude.transform.position;
            _root.transform.rotation = Quaternion.identity;
            _random = new System.Random();
            _speech = new CitizenSpeech(_root.transform);
            _looks = new CitizenLooks(_random);
            _surveyedVersion = -1;
            _surveyedCrowd = _looksAskedFor = 0;
            _waterfront = 0f;
            _sceneryAt = _fillingUntil = -1f;
            _arrivedAt = Time.unscaledTime;
            ArriveLife();
            CrewDebugLog.Debug(Phase, "The Captain is near " + ActivePort + ".");
        }

        private static void Leave()
        {
            if (ReferenceEquals(_dude, null) && !_root)
                return;
            // First: those at work are under the boat, with the ship's cargo in their hands.
            Dockhands.DismissAll("the port's people have gone");
            ShoreNavMesh.SetTownWanted(null);
            _speech?.Destroy();
            _speech = null;
            foreach (var c in _out)
                c.Out = false;
            _out.Clear();
            _resting.Clear();
            _crates.Clear();
            _looks?.Destroy();
            _looks = null;
            _spots = _surveying = null;
            _survey = _makingLooks = null;
            _dude = null;
            if (_root) Object.Destroy(_root);
            _root = null;
        }

        // The island's buildings are a scene of their own that streams in; its colliders settle a moment later.
        private static bool SceneryThere()
        {
            if (_sceneryAt < 0f)
            {
                var horizon = _dude.GetPort().GetComponentInParent<IslandHorizon>();
                if (horizon && horizon.islandIndex > 0 && SceneManager.GetSceneByBuildIndex(horizon.islandIndex).isLoaded)
                    _sceneryAt = Time.unscaledTime;
                else if (Time.unscaledTime - _arrivedAt >= NoSceneryPatience)
                    _sceneryAt = Time.unscaledTime - SceneryPatience;
            }
            return _sceneryAt >= 0f && Time.unscaledTime - _sceneryAt >= SceneryPatience;
        }

        // Looks and places, a little a frame.
        private static void SetUp()
        {
            int looks = Most > 0 ? Mathf.Min(Most + 4, MostLooks) : 0;
            if (_makingLooks == null && looks > _looksAskedFor && _sceneryAt >= 0f && Time.unscaledTime - _sceneryAt >= SceneryPatience)
            {
                _looksAskedFor = looks;
                _makingLooks = _looks.Make(_dude, CitizenSpots.TownRadius + 30f, looks);
            }
            if (_survey == null && _makingLooks == null)
                return;

            // The bake was dropped under it (moored, leave given): look again when there's a new one.
            if (_survey != null && (!ShoreNavMesh.IsReady || ShoreNavMesh.Version != _surveyedVersion))
            {
                _survey = null;
                _surveying = null;
                _surveyedVersion = -1;
            }
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalMilliseconds < SetupMilliseconds && (_survey != null || _makingLooks != null))
            {
                if (_makingLooks != null)
                {
                    if (!_makingLooks.MoveNext())
                        _makingLooks = null;
                }
                else if (!_survey.MoveNext())
                {
                    _survey = null;
                    if (_surveying.Found)
                        TakeOver(_surveying);
                    _surveying = null;
                }
            }
        }

        // New places after a bake: people finish what they're at where they are, and crates stay where they stand.
        private static void TakeOver(CitizenSpots spots)
        {
            _spots = spots;
            foreach (var crate in _crates)
            {
                if (crate.At == null)
                    continue;
                var old = crate.At;
                crate.At = _spots.CrateSpots.FirstOrDefault(s => s.TakenBy == null && (s.Stand - old.Stand).sqrMagnitude < 1f) ?? old;
                crate.At.TakenBy = crate;
            }
        }

        // ---------------------------------------------------------------- how many, and where they come from

        private static int Wanted() =>
            _spots == null ? 0 : CitizenRules.Population(Most, _spots.Shops.Count, _spots.Places, Hour);

        private static void Cull()
        {
            int spare = _out.Count - Wanted();
            for (int i = _out.Count - 1; i >= 0; i--)
            {
                var c = _out[i];
                if (c.Enlisted)
                    continue;
                c.Distance = Vector3.Distance(c.Position, _player);
                // Near enough, and nobody to send home: no need to look.
                if (spare <= 0 && c.Distance <= CullDistance)
                    continue;
                bool seen = InView(c.Position);
                // Too far; or more people than the hour calls for, and this one is out of sight.
                if (CitizenRules.ShouldCull(c.Distance, seen, CullDistance) || spare > 0 && !seen && c.Distance > NearestSpawn)
                {
                    Remove(c);
                    spare--;
                }
            }
        }

        private static void Populate()
        {
            int wanted = Wanted();
            if (_out.Count >= wanted || !ShoreNavMesh.IsReady)
                return;
            bool filling = PlayClock.Now < _fillingUntil;
            // Later on one at a time, or a few when many are missing (morning, or the density was raised).
            int atOnce = filling ? FillAtOnce : Mathf.Min(FillAtOnce, 1 + (wanted - _out.Count) / 8);
            for (int i = 0; i < atOnce && _out.Count < wanted; i++)
                if (!Appear(filling))
                    return;
        }

        // Someone new, already at some place or other, where the player can't see them appear.
        private static bool Appear(bool filling)
        {
            var places = _spots.Strolls.Concat(_spots.Seats).Concat(_spots.Stalls.Where(s => ShoreLeaveSpots.IsOpen(s.Shop))).ToList();
            for (int attempt = 0; attempt < 10 && places.Count > 0; attempt++)
            {
                var spot = places[_random.Next(places.Count)];
                float distance = Vector3.Distance(spot.Stand, _player);
                if (distance < NearestSpawn || distance > CullDistance * 0.85f || !IsFree(null, spot)
                    || distance < (filling ? HideByDistanceFilling : HideByDistance) && InView(spot.Stand))
                    continue;

                CitizenBody body;
                if (_resting.Count > 0)
                {
                    body = _resting[_resting.Count - 1];
                    _resting.RemoveAt(_resting.Count - 1);
                    body.Object.SetActive(true);
                }
                else
                    body = new CitizenBody(_root.transform, (float)_random.NextDouble());
                var look = NextLook();
                body.SetLook(look);
                body.Rest();

                float now = PlayClock.Now;
                var c = new Citizen
                {
                    Out = true,
                    Body = body,
                    Female = look.Female,
                    Name = NextName(look.Female),
                    Pace = Random(0.87f, 1.13f),
                    Gait = CitizenRules.RollGait(_random.NextDouble()),
                    Position = spot.Stand,
                    Yaw = YawTo(spot.Stand, spot.LookAt, 0f),
                    Distance = distance,
                    WayOut = spot.WayIn,
                    NextHail = now + 5f,
                    NextRemark = now + 4f,
                };
                c.Voice = VoiceRoll.Roll(c.Name + _random.Next(), look.Female);
                _out.Add(c);
                Take(c, spot);
                Settle(c);
                c.Until = now + Random(3f, 25f);
                // On the waterfront many turn up with a load already, bound for somewhere near the Captain.
                if (spot.Activity == CitizenActivity.Stroll && _crates.Count < MostCratesNow && _random.NextDouble() < 0.5 * _waterfront * CitizenRules.HourShare(Hour))
                {
                    var crate = NewCrate();
                    if (crate != null)
                    {
                        crate.Object.localPosition = c.Position + Vector3.up;
                        c.Crate = crate;
                        body.HoldCrate(crate.Object, crate.Half);
                        c.Until = now;
                    }
                }
                return true;
            }
            return false;
        }

        private static CitizenLook NextLook()
        {
            // One nobody wears, or in a large crowd one the fewest do.
            var worn = _looks.Ready.Select(l => _out.Count(c => c.Body.Look == l)).ToList();
            int fewest = worn.Min();
            var free = _looks.Ready.Where((l, i) => worn[i] == fewest).ToList();
            return free[_random.Next(free.Count)];
        }

        private static string NextName(bool female)
        {
            var all = CitizenNames.For(female);
            var names = all.Where(n => _out.All(c => c.Name != n)).ToList();
            return names.Count > 0 ? names[_random.Next(names.Count)] : all[_random.Next(all.Count)];
        }

        private static void Remove(Citizen c)
        {
            c.Out = false;
            _speech.Forget(c);
            Part(c);
            Let(c);
            if (c.Crate != null)
            {
                c.Body.ReleaseCrate();
                DropCrate(c.Crate);
            }
            foreach (var crate in _crates)
                if (crate.Wanted == c)
                    crate.Wanted = null;
            c.Body.DropItem();
            c.Body.Object.SetActive(false);
            _resting.Add(c.Body);
            _out.Remove(c);
        }

        // ---------------------------------------------------------------- hired as dockhands

        /// <summary>Those carrying a crate, or off to fetch one, within <paramref name="range"/> of a place; not the ones stooping for it just now.</summary>
        internal static IEnumerable<Citizen> Haulers(Vector3 world, float range)
        {
            if (!_root || _spots == null)
                return Enumerable.Empty<Citizen>();
            Vector3 local = world - Origin;
            return _out.Where(c => c.Hauling && !c.Enlisted && c.Doing != Citizen.Step.Lifting
                && (c.Position - local).sqrMagnitude < range * range);
        }

        internal static Vector3 WorldPosition(Citizen c) => c.Position + Origin;
        internal static Quaternion Facing(Citizen c) => Quaternion.Euler(0f, c.Yaw, 0f);

        /// <summary>Takes them from their own affairs; what they carry they set down first (<see cref="Citizen.Step.Hired"/> once free).</summary>
        internal static void Hire(Citizen c)
        {
            Part(c);
            Let(c);
            foreach (var crate in _crates)
                if (crate.Wanted == c)
                    crate.Wanted = null;
            c.Enlisted = true;
            c.Path = null;
            c.WayOut = null;
            // Where they're drawn, if they had stepped aside for someone.
            c.Position = c.Body.Root.localPosition;
            c.Aside = c.AsideWanted = 0f;
            c.Body.Speed = c.Body.Running = 0f;
            c.Body.LookAt = null;
            if (c.Crate == null)
            {
                c.Doing = Citizen.Step.Hired;
                return;
            }
            // Right where they are, for someone else to pick up.
            Take(c, new CitizenSpot { Stand = c.Position, LookAt = c.Position + Forward(c), Activity = CitizenActivity.Haul });
            Settle(c);
        }

        /// <summary>Back to their own affairs, from where they stand.</summary>
        internal static void LetGo(Citizen c)
        {
            c.Enlisted = false;
            c.Activity = CitizenActivity.None;
            if (c.Doing != Citizen.Step.Lifting)
            {
                c.Doing = Citizen.Step.Idle;
                c.Until = PlayClock.Now + Random(0.5f, 2f);
            }
        }

        /// <summary>Where a dockhand is now, as their job has it (world).</summary>
        internal static void SetPlace(Citizen c, Vector3 world, Quaternion facing)
        {
            if (!_root)
                return;
            c.Position = world - Origin;
            Vector3 forward = Flat(facing * Vector3.forward);
            if (forward.sqrMagnitude > 1e-4f)
                c.Yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            c.Aside = c.AsideWanted = 0f;
        }

        /// <summary>A dockhand with no way back to the port: gone, as those left behind are.</summary>
        internal static void Discard(Citizen c)
        {
            c.Enlisted = false;
            if (!c.Out)
                return;
            if (c.Body.Object)
            {
                Remove(c);
                return;
            }
            // The boat went, and their body under it.
            c.Out = false;
            _speech?.Forget(c);
            _out.Remove(c);
        }

        /// <summary>A body that worked aboard, back under the port; with the port gone it goes too.</summary>
        internal static void TakeBack(CitizenBody body)
        {
            if (_root)
                body.Root.SetParent(_root.transform, true);
            else
                body.Destroy();
        }

        private static readonly float[] SeenHeights = { 1.6f, 0.8f };

        // On screen (or just off it) with nothing solid in between.
        private static bool InView(Vector3 local)
        {
            Vector3 feet = local + Origin, eye = _camera.transform.position;
            foreach (float height in SeenHeights)
            {
                Vector3 p = feet + Vector3.up * height;
                Vector3 v = _camera.WorldToViewportPoint(p);
                if (v.z > 0f && v.x > -0.06f && v.x < 1.06f && v.y > -0.1f && v.y < 1.1f && !ShoreLeaveSpots.IsBlocked(eye, p))
                    return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- crates

        // More on the waterfront, for a good part of those about; always with places left to set them down.
        private static int MostCratesNow => Mathf.Min(_spots.CrateSpots.Count / 2,
            Mathf.RoundToInt(Mathf.Lerp(Mathf.Clamp(Most / 4, MostCrates, MostCratesInCrowd), Mathf.Max(MostCrates, Wanted() * 0.45f), _waterfront)));

        // One at random; on the waterfront the nearest to the player of a few.
        private static T ForPlayer<T>(List<T> from, System.Func<T, Vector3> at)
        {
            var best = from[_random.Next(from.Count)];
            for (int i = 0; i < 4 && _random.NextDouble() < _waterfront; i++)
            {
                var other = from[_random.Next(from.Count)];
                if ((at(other) - _player).sqrMagnitude < (at(best) - _player).sqrMagnitude)
                    best = other;
            }
            return best;
        }

        // A few crates about the port for people to move; replaced out of sight when one goes with its carrier.
        private static void KeepCrates()
        {
            if (_crates.Count >= MostCratesNow)
                return;
            var free = _spots.CrateSpots.Where(s => s.TakenBy == null).ToList();
            if (free.Count == 0)
                return;
            var spot = ForPlayer(free, s => s.Stand);
            bool filling = PlayClock.Now < _fillingUntil;
            if (Vector3.Distance(spot.Stand, _player) < (filling ? HideByDistanceFilling : HideByDistance) && InView(spot.Stand))
                return;
            var crate = NewCrate();
            if (crate == null)
                return;
            crate.At = spot;
            spot.TakenBy = crate;
            Vector3 at = spot.Stand;
            if (ShoreLeaveSpots.TryGround(_spots.World(at), out var ground))
                at.y = _spots.Local(ground).y;
            crate.Object.localPosition = at + Vector3.up * crate.Half.y;
            crate.Object.localRotation = Quaternion.Euler(0f, _random.Next(360), 0f);
        }

        private static CitizenCrate NewCrate()
        {
            if (_cratePrefabs == null || _cratePrefabs.Count == 0)
                _cratePrefabs = CitizenProps.CratePrefabs();
            if (_cratePrefabs.Count == 0)
                return null;
            var copy = CitizenProps.Copy(_cratePrefabs[_random.Next(_cratePrefabs.Count)], _root.transform, "crate", out var bounds);
            if (!copy)
                return null;
            foreach (Transform piece in copy)
                piece.localPosition -= bounds.center;
            var crate = new CitizenCrate { Object = copy, Half = bounds.extents };
            _crates.Add(crate);
            return crate;
        }

        private static void DropCrate(CitizenCrate crate)
        {
            if (crate.At != null && crate.At.TakenBy == crate)
                crate.At.TakenBy = null;
            if (crate.Object) Object.Destroy(crate.Object.gameObject);
            _crates.Remove(crate);
        }

        // ---------------------------------------------------------------- helpers

        private static PortDude NearestDude(Vector3 from, out float distance)
        {
            PortDude nearest = null;
            distance = float.MaxValue;
            if (Port.ports == null)
                return null;
            foreach (var port in Port.ports)
            {
                var dude = GamePorts.IsReal(port) ? port.GetDude() : null;
                if (!dude || !dude.gameObject.activeInHierarchy)
                    continue;
                float d = Vector3.Distance(from, dude.transform.position);
                if (d < distance)
                {
                    distance = d;
                    nearest = dude;
                }
            }
            return nearest;
        }

        private static float YawTo(Vector3 from, Vector3 to, float fallback)
        {
            Vector3 d = Flat(to - from);
            return d.sqrMagnitude > 0.0025f ? Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg : fallback;
        }

        private static float Random(float lo, float hi) => lo + (float)_random.NextDouble() * (hi - lo);

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }
    }
}
