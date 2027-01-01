using System.Collections.Generic;
using HarmonyLib;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the player points at to hire a crewman waiting by a port trader: the look text says who they are,
    /// and the Crew - Primary key (<see cref="CrewKeys.Primary"/>) hires them. See <see cref="PortRecruits"/>.
    /// </summary>
    internal sealed class RecruitPointer : GoPointerButton
    {
        internal Crewman Crewman;
    }

    /// <summary>
    /// In-world hiring: the crew waiting for hire at a port stand around its trader while the player is near,
    /// each saying what they are good at (their role's advertised stats in words, <see cref="RecruitPitch"/>).
    /// Looking at one and pressing the hire key hires them in person. Crew fired at a port join its pool and walk
    /// from where they stood aboard (deck, a jump to the dock, then the port's NavMesh) to a spot by the trader.
    ///
    /// The bodies are visual only, parented under the port so the floating origin carries them; the pool in
    /// <see cref="VirtualCrewManager.PortPools"/> stays the source of truth and is re-read once a second.
    /// </summary>
    internal static class PortRecruits
    {
        private const string Phase = "Recruits";
        private const float CheckInterval = 1f;
        // The player this close to a trader brings out his port's recruits; they go once the player is further than HideRange.
        private const float ShowRange = 120f;
        private const float HideRange = 150f;
        // A crewman fired with the player or the boat this close to a trader waits at his port.
        private const float FiringRange = 100f;
        // Bodies further than this from the camera stop animating (walkers always animate).
        private const float AnimateRange = 45f;
        // How long a look for whether the Captain can see a recruit stands.
        private const float SightSeconds = 0.15f;
        private const float SpeechRange = 4f;
        private const float SpeechMinFacing = 0.55f;
        private const int SpeechWrap = 30;
        // A recruit who spoke this recently shows their pitch at once when looked at again, without saying it twice.
        private const float SpeechRepeatSeconds = 30f;
        // A recruit this close who isn't being looked at calls out once a visit (recruit.hail), shown this long.
        private const float HailRange = 6f;
        private const float HailShowSeconds = 4f;
        private const float FaceRange = 6f;
        private const float WalkSpeed = 1.6f;
        private const float JumpSpeed = 3f;
        private const float JumpHeight = 0.9f;
        private const float TurnDegreesPerSecond = 240f;
        // A fired crewman's pose waits this long for their port's recruits to come out.
        private const float FiredPoseSeconds = 30f;
        // Fired further than this from their spot with no way ashore, they simply appear there.
        private const float MaxStraightWalk = 40f;
        private const float PointerHeight = 1.1f;

        // Standing spots: rings round the trader, clear of the corridor in front of him where the player trades.
        private static readonly float[] SpotRadii = { 1.8f, 2.4f, 3.0f, 3.6f, 4.2f, 5.0f, 6.0f, 7.0f };
        private const float SpotAngleStep = 15f;
        private const float CorridorHalfWidth = 1.1f;
        private const float SpotSpacing = 0.85f;
        private const float SpotMaxStep = 0.5f;
        // The floor under a spot in use moving more than this means the port's colliders changed under it.
        private const float SpotFloorTolerance = 0.05f;
        // Walls this close on both sides make a doorway or passage nobody should stand in.
        private const float PassageHalfWidth = 0.9f;
        // Spots he can't see (behind a wall, outside the office) only once these are used up.
        private const float HiddenSpotPenalty = 1000f;

        private sealed class Recruit
        {
            internal Crewman Crew;
            internal CrewAgent Agent;
            internal RecruitPointer Pointer;
            internal Collider PointerCollider;
            internal int Spot = -1;
            // Walking: points in the root's frame, which segments are jumps, the point walked to and the time on it.
            internal List<Vector3> Path;
            internal List<bool> Jumps;
            internal int Next;
            internal float SegmentTime;
            internal Vector3 LastPosition;
            internal float Unposed = CrewNavigationCoordinator.UnseenPoseSeconds; // posed before they are first drawn
            // What the last look found, and until when it stands.
            internal bool Seen;
            internal float SeenUntil;
            internal Transform Root => Agent != null && Agent.VisualRoot ? Agent.VisualRoot.transform : null;
            internal bool Walking => Path != null;
        }

        private struct FiredPose
        {
            internal string Port;
            internal bool HasPose;
            /// <summary>They come from the town, not from the ship.</summary>
            internal bool Ashore;
            internal Vector3 World;
            internal Quaternion Rotation;
            internal float Time;
        }

        private static PortDude _dude;
        private static Port _port;
        private static string _portName;
        private static GameObject _root;
        private static Transform _trader;
        private static readonly List<Recruit> _recruits = new List<Recruit>();
        private static readonly Dictionary<string, FiredPose> _fired = new Dictionary<string, FiredPose>();
        private static readonly List<Vector3> _spots = new List<Vector3>();
        private static float _nextCheck;
        private static bool _warnedNoSpot;
        private static SpeechBalloon _speech;
        private static SpeechVoice _voice;
        private static Utterance _utterance;
        private static readonly Dictionary<string, float> _spokeAt = new Dictionary<string, float>();
        private static Recruit _speaker;
        private static bool _speakerHailing;
        private static float _hailedAt;
        private static readonly HashSet<string> _hailed = new HashSet<string>();
        private static float _speechAlpha;

        // ---------------------------------------------------------------- queries (harness, tests)

        /// <summary>The port whose recruits are out, or null.</summary>
        internal static string ActivePort() => _portName;

        internal static List<Crewman> Recruits()
        {
            var list = new List<Crewman>(_recruits.Count);
            foreach (var r in _recruits)
                list.Add(r.Crew);
            return list;
        }

        internal static GameObject Body(Crewman crewman)
        {
            var r = Find(crewman);
            return r?.Root ? r.Root.gameObject : null;
        }

        internal static bool IsWalking(Crewman crewman) => Find(crewman)?.Walking ?? false;

        internal static string Pitch(Crewman crewman) => Find(crewman) != null ? PitchOf(crewman) : null;

        /// <summary>The trader whose recruits are out (his model, which stands on the floor), or null.</summary>
        internal static Transform Trader() => _trader;

        /// <summary>The speech line shown now, or null.</summary>
        internal static string SpeechShown() =>
            _speech != null && _speech.Active && _speaker != null ? _speaker.Crew.Name + ": " + _speech.Text : null;

        /// <summary>
        /// The speech label's reveal ("12/57"), whether it is still being said aloud ("speaking") and the voice
        /// playing ("audio"); null when nothing is shown. For harness scenarios.
        /// </summary>
        internal static string SpeechProgress() =>
            _speech != null && _speech.Active && _speaker != null
                ? _speech.Revealed + "/" + _speech.Text.Length + (_utterance != null ? " speaking" : "") + (_voice != null && _voice.IsPlaying ? " audio" : "")
                : null;

        /// <summary>Re-reads the pool now instead of within the second.</summary>
        internal static void CheckNow() => _nextCheck = 0f;

        // ---------------------------------------------------------------- manager hooks

        private static string _firingPort;
        private static float _firingPortAt = -1f;

        /// <summary>
        /// The port the crew can be let go at now, or null: the one whose trader the Captain is dealing with, one on the
        /// island they stand on, or the one the ship is moored or anchored at. Looked up at most once a second.
        /// </summary>
        internal static string FiringPortName()
        {
            var port = VirtualCrewManager.Instance?.CurrentPort;
            if (port != null)
                return port.GetPortName();
            float now = Time.unscaledTime;
            if (_firingPortAt >= 0f && now - _firingPortAt < CheckInterval && now >= _firingPortAt)
                return _firingPort;
            _firingPortAt = now;
            return _firingPort = FindFiringPort();
        }

        private static string FindFiringPort()
        {
            if (!GameState.playing || GameState.currentlyLoading || Port.ports == null)
                return null;
            var island = IslandLandings.IslandUnderfoot();
            if (island != null && TryGetPlayerPosition(out var player))
            {
                Port nearest = null;
                float best = float.MaxValue;
                foreach (var port in Port.ports)
                {
                    if (!GamePorts.IsReal(port) || !port.GetDude() || FlotillaHomes.IslandOf(port) != island)
                        continue;
                    float d = Vector3.Distance(player, port.GetDude().transform.position);
                    if (d < best)
                    {
                        best = d;
                        nearest = port;
                    }
                }
                if (nearest)
                    return nearest.GetPortName();
            }
            bool held = MooringLocator.IsCurrentBoatMooredFast() || MooringLocator.IsCurrentBoatAnchoredFast();
            return held && SupercargoTradeService.TryFindNearestPortDude(out var dude) && dude.GetPort() ? dude.GetPort().GetPortName() : null;
        }

        /// <summary>The port a crewman fired now waits at: the trader nearest the player or the boat, within reach.</summary>
        internal static string NearbyPortName()
        {
            if (TryGetPlayerPosition(out var player) && TryFindNearestDude(player, out var dude, out float distance) && distance <= FiringRange)
                return dude.GetPort().GetPortName();
            if (SupercargoTradeService.TryFindNearestPortDude(out var boatDude) && boatDude.GetPort())
                return boatDude.GetPort().GetPortName();
            return null;
        }

        /// <summary>
        /// <paramref name="crewman"/> was just hired: their body by the trader goes now (their body aboard takes over
        /// from where it stood, see <see cref="BoardTask"/>). False when they had no body out here.
        /// </summary>
        internal static bool TakeHiredBody(Crewman crewman, out Vector3 world, out Quaternion rotation)
        {
            world = Vector3.zero;
            rotation = Quaternion.identity;
            var r = Find(crewman);
            if (r == null)
                return false;
            var root = r.Root;
            bool had = root;
            if (had)
            {
                world = root.position;
                rotation = root.rotation;
            }
            if (_speaker == r)
                HideSpeech();
            r.Agent?.Destroy();
            _recruits.Remove(r);
            return had;
        }

        /// <summary>A crewman was fired and now waits at <paramref name="port"/>: they walk there from where they stood.</summary>
        internal static void OnFired(Crewman crewman, string port, bool hasPose, Vector3 world, Quaternion rotation, bool ashore = false)
        {
            if (crewman == null || string.IsNullOrEmpty(port))
                return;
            _fired[crewman.Id] = new FiredPose { Port = port, HasPose = hasPose, Ashore = ashore, World = world, Rotation = rotation, Time = PlayClock.Now };
            _nextCheck = 0f;
        }

        /// <summary>There is room by the trader for one more to stand.</summary>
        internal static bool HasRoom => _root && FreeSpot() >= 0;

        /// <summary>
        /// A crewman the trader has sent for is about to be added to the pool here: they come walking from somewhere in the town the
        /// Captain can't see. Where no way in is known, they are simply there. Returns the metres they have to walk (0: none).
        /// </summary>
        internal static float Arrive(Crewman crewman)
        {
            _nextCheck = 0f;
            var cam = Camera.main;
            if (!_trader || !cam || !ShoreNavMesh.IsReady)
                return 0f;
            var random = new System.Random();
            float best = 0f;
            Vector3 from = Vector3.zero;
            for (int i = 0; i < 40; i++)
            {
                if (!ShoreNavMesh.TrySampleRandom(_trader.position, 45f, random, out var point)
                    || !ShoreNavMesh.TryPathLength(point, _trader.position, out float length) || length < 12f || length > 80f)
                    continue;
                // Out of sight is best; failing that, the furthest off.
                Vector3 eye = cam.transform.position, chest = point + Vector3.up * 1.2f;
                bool hidden = Physics.Linecast(eye, chest, SolidMask(), QueryTriggerInteraction.Ignore);
                float score = (hidden ? 100f : 0f) + (hidden ? 40f - Mathf.Abs(30f - length) : length);
                if (score <= best)
                    continue;
                best = score;
                from = point;
            }
            if (best <= 0f)
                return 0f;
            _fired[crewman.Id] = new FiredPose { Port = _portName, HasPose = true, Ashore = true, World = from,
                Rotation = Facing(from, _trader.position, Quaternion.identity), Time = PlayClock.Now };
            return ShoreNavMesh.TryPathLength(from, _trader.position, out float walk) ? walk : 0f;
        }

        /// <summary>
        /// A crewman just fired says <paramref name="text"/> as they go (react.crew_fired), over their head as a recruit,
        /// if they turn up as one within a few seconds.
        /// </summary>
        internal static void Farewell(Crewman crewman, string text) => SayAsRecruit(crewman, text, "react.crew_fired.farewell");

        /// <summary>
        /// <paramref name="crewman"/>, waiting here as a recruit (or about to be), says <paramref name="text"/> over their
        /// head next, ahead of any pitch; <paramref name="reason"/> is the section, for the trace.
        /// </summary>
        internal static void SayAsRecruit(Crewman crewman, string text, string reason)
        {
            if (crewman != null && !string.IsNullOrEmpty(text))
                _farewells[crewman.Id] = new QueuedLine { Text = text, At = PlayClock.Now, Reason = reason };
        }

        private sealed class QueuedLine
        {
            internal string Text;
            internal float At;
            internal string Reason;
        }

        private const float FarewellSeconds = 10f;
        // A queued line (farewell, refusal) is up and holds the speech until it has been shown its while.
        private static bool _queuedShowing;
        // Lines a recruit says next, ahead of their pitch: a fired crewman's farewell, a refusal to be hired.
        private static readonly Dictionary<string, QueuedLine> _farewells = new Dictionary<string, QueuedLine>();

        /// <summary>
        /// Hire a recruit in person (the hire key, or the harness). A refusal is the recruit's to give, in their own
        /// words (recruit.refused); joining, the new hire's welcome (react.crew_hired). The banner only when there's no
        /// speech to show it.
        /// </summary>
        internal static bool TryHire(Crewman crewman) => HireFor(crewman, null);

        /// <summary>The same, to work on one of the Captain's ships (docs/Flotilla.md); null: with the Captain.</summary>
        internal static bool HireFor(Crewman crewman, string vesselKey)
        {
            var mgr = VirtualCrewManager.Instance;
            if (crewman == null || mgr == null)
                return false;
            if (!mgr.CanHireRecruitInPerson(crewman, _portName, out string reason, vesselKey))
            {
                if (!SayRefusal(crewman, reason))
                    Notify(reason);
                CrewCommands.HireRecruit(CommandSource.Player("in person"), crewman, _portName, vesselKey); // records the refusal
                return false;
            }
            if (!CrewCommands.HireRecruit(CommandSource.Player("in person"), crewman, _portName, vesselKey))
                return false;
            // Hired for another ship they are off to join her, with nobody of the flagship's to thank the Captain.
            if (mgr.Roster.IsAboard(crewman))
                CrewAnnounce.UnlessSpoken("react.crew_hired", crewman.Name + " joins the crew.", 4f);
            else
                Notify(crewman.Name + " joins the crew of " + mgr.Vessels.DisplayName(vesselKey ?? mgr.CurrentVesselKey) + ".");
            _nextCheck = 0f;
            return true;
        }

        // The recruit turns the Captain down themselves: the roster has no room for their role, or they aren't waiting
        // here. False (banner instead) when there's no line for it or speech is off.
        private static bool SayRefusal(Crewman crewman, string reason)
        {
            if (!CrewSpeech.Enabled || string.IsNullOrEmpty(reason) || Find(crewman) == null || !Find(crewman).Root)
                return false;
            string why = reason.StartsWith("No more than", System.StringComparison.Ordinal) ? "role_full"
                : reason.Contains("not waiting") ? "not_waiting" : null;
            if (why == null)
                return false;
            var ctx = RecruitPitch.Context(crewman, new LineContext().Set("port", _portName ?? "").Set("reason", why)
                .WithSpeaker(crewman, CrewSpeech.IsFemale(crewman)));
            string text = CrewSpeech.Picker.Pick("recruit.refused", ctx)?.Text;
            if (string.IsNullOrEmpty(text))
                return false;
            SayAsRecruit(crewman, text, "recruit.refused");
            return true;
        }

        // ---------------------------------------------------------------- tick

        internal static void Tick()
        {
            if (_dude && !_root)
                Reset(); // the scene went, and the bodies with it

            if (PlayClock.Now >= _nextCheck)
            {
                _nextCheck = PlayClock.Now + CheckInterval;
                Check();
            }

            if (_recruits.Count == 0)
            {
                HideSpeech();
                return;
            }

            float dt = Time.deltaTime;
            Vector3 camera = Camera.main ? Camera.main.transform.position : Vector3.zero;
            bool havePlayer = TryGetPlayerPosition(out var player);
            for (int i = 0; i < _recruits.Count; i++)
                TickRecruit(_recruits[i], dt, camera, havePlayer, player);

            TickHireKey();
            TickSpeech(camera);
        }

        internal static void Shutdown() => Reset();

        private static void Check()
        {
            var mgr = VirtualCrewManager.Instance;
            ExpireFiredPoses();
            if (mgr == null || !TryGetPlayerPosition(out var player))
            {
                Reset();
                return;
            }

            bool keep = _dude && Vector3.Distance(player, _dude.transform.position) <= HideRange;
            if (TryFindNearestDude(player, out var nearest, out float distance) && distance <= ShowRange && nearest != _dude)
            {
                if (!keep || distance < Vector3.Distance(player, _dude.transform.position))
                {
                    Activate(nearest);
                    keep = true;
                }
            }
            if (!keep)
            {
                Reset();
                return;
            }

            RecheckSpots();
            // No spots yet (the port's floors not there when the recruits came out): look again each check.
            if (_spots.Count == 0)
            {
                FindSpots();
                if (_spots.Count > 0)
                {
                    _warnedNoSpot = false;
                    CrewDebugLog.Debug(Phase, "Found " + _spots.Count + " standing spots at " + _portName + " on a later look");
                }
            }
            Sync(mgr.PortPools.PoolAt(_portName, _port.hubPort));
        }

        // A port's buildings can get their colliders after the recruits came out (at Neverdin the office floor was
        // missing at first, so the floor ray fell through to the terrain 0.36 m below and recruits stood in the
        // boards). Once a second, check the floor under every spot in use; if it moved, find the spots again.
        private static void RecheckSpots()
        {
            if (!_root || _recruits.Count == 0)
                return;
            int mask = SolidMask();
            foreach (var r in _recruits)
            {
                if (r.Spot < 0 || r.Spot >= _spots.Count)
                    continue;
                Vector3 spot = _root.transform.TransformPoint(_spots[r.Spot]);
                bool floor = Physics.Raycast(spot + Vector3.up * 1.5f, Vector3.down, out var hit, 3f, mask, QueryTriggerInteraction.Ignore);
                if (floor && Mathf.Abs(hit.point.y - spot.y) <= SpotFloorTolerance)
                    continue;
                CrewDebugLog.Debug(Phase, "The floor under " + r.Crew.Name + "'s spot at " + _portName + " changed ("
                    + (floor ? (hit.point.y - spot.y).ToString("+0.00;-0.00") + " m, " + hit.collider.name : "gone")
                    + "); finding the spots again");
                // The floor can go for a moment (at Gold Rock City it vanished under every spot at once); finding
                // nothing then would send every recruit away for good, so keep the old spots and look again next check.
                var previous = new List<Vector3>(_spots);
                FindSpots();
                if (_spots.Count == 0)
                {
                    _spots.AddRange(previous);
                    CrewDebugLog.Debug(Phase, "No floor round the trader at " + _portName + " just now; keeping the old spots");
                    return;
                }
                ReassignSpots();
                return;
            }
        }

        private static void ReassignSpots()
        {
            foreach (var r in _recruits)
                r.Spot = -1;
            foreach (var r in _recruits)
            {
                r.Spot = FreeSpot();
                if (r.Spot < 0)
                    continue;
                Vector3 local = _spots[r.Spot];
                if (r.Walking)
                    r.Path[r.Path.Count - 1] = local;
                else if (r.Root)
                {
                    r.Root.position = _root.transform.TransformPoint(local);
                    r.LastPosition = r.Root.position;
                }
            }
            // No room now for the rest; Sync brings them back if a spot frees.
            for (int i = _recruits.Count - 1; i >= 0; i--)
            {
                var r = _recruits[i];
                if (r.Spot >= 0)
                    continue;
                if (_speaker == r)
                    _speaker = null;
                r.Agent?.Destroy();
                _recruits.RemoveAt(i);
            }
        }

        private static void Activate(PortDude dude)
        {
            Reset();
            _dude = dude;
            _port = dude.GetPort();
            _portName = _port.GetPortName();
            _trader = dude.transform.Find("Modular NPC") ?? dude.transform;
            _root = new GameObject("VC_Recruits_" + _portName);
            // Keeping world scale and rotation: the frame is only there so the floating origin carries the bodies.
            _root.transform.SetParent(_port.transform, true);
            _root.transform.position = _trader.position;
            _root.transform.rotation = Quaternion.identity;
            FindSpots();
            CrewDebugLog.Debug(Phase, "Recruits out at " + _portName + ": " + _spots.Count + " standing spots");
        }

        private static void Reset()
        {
            foreach (var r in _recruits)
                r.Agent?.Destroy();
            _recruits.Clear();
            _farewells.Clear();
            _queuedShowing = false;
            _spots.Clear();
            _speaker = null;
            _voice?.Destroy();
            _voice = null;
            _utterance = null;
            _spokeAt.Clear();
            _hailed.Clear();
            _speakerHailing = false;
            if (_root)
                Object.Destroy(_root);
            _root = null;
            _speech?.Destroy();
            _speech = null;
            _dude = null;
            _port = null;
            _portName = null;
            _trader = null;
            _warnedNoSpot = false;
        }

        // Bodies for exactly the crew in the pool.
        private static void Sync(List<Crewman> pool)
        {
            for (int i = _recruits.Count - 1; i >= 0; i--)
            {
                var r = _recruits[i];
                if (pool.Contains(r.Crew) && r.Root)
                    continue;
                if (_speaker == r)
                    _speaker = null;
                r.Agent?.Destroy();
                _recruits.RemoveAt(i);
            }

            foreach (var crewman in pool)
            {
                if (crewman == null || Find(crewman) != null)
                    continue;
                var r = Spawn(crewman);
                if (r != null)
                    _recruits.Add(r);
            }

            // Bodies built before the Player Model mod's template loaded get their animated body now.
            foreach (var r in _recruits)
                if (r.Agent != null && r.Agent.Body == null)
                    CrewVisualFactory.TryUpgradeToAnimatedBody(r.Agent, r.Crew);
        }

        private static Recruit Spawn(Crewman crewman)
        {
            int spot = FreeSpot();
            if (spot < 0)
            {
                if (!_warnedNoSpot)
                    CrewDebugLog.Warn(Phase, "No free spot by the trader at " + _portName + " for " + crewman.Name);
                _warnedNoSpot = true;
                return null;
            }

            Vector3 spotWorld = _root.transform.TransformPoint(_spots[spot]);
            Vector3 startWorld = spotWorld;
            Quaternion startRotation = Facing(spotWorld, _trader.position + Flat(_trader.forward) * 2.5f, Quaternion.identity);
            List<Vector3> path = null;
            List<bool> jumps = null;
            if (_fired.TryGetValue(crewman.Id, out var fired) && fired.Port == _portName)
            {
                _fired.Remove(crewman.Id);
                // Crew idle aboard often have no body; they come off the boat where the deckhands go ashore.
                Vector3 from = fired.World;
                bool haveFrom = fired.HasPose || TryGetBoatLanding(out from);
                if (haveFrom && TryBuildWalk(from, spotWorld, fired.Ashore, out path, out jumps))
                {
                    startWorld = from;
                    startRotation = fired.HasPose ? fired.Rotation : Facing(from, path.Count > 1 ? _root.transform.TransformPoint(path[path.Count > 2 ? 2 : 1]) : spotWorld, startRotation);
                }
            }

            var agent = CrewVisualFactory.SpawnVisual(_root.transform, _root.transform.InverseTransformPoint(startWorld),
                Quaternion.Inverse(_root.transform.rotation) * startRotation, "recruit-" + crewman.Id, crewman.ModelIndex, crewman);
            var r = new Recruit
            {
                Crew = crewman,
                Agent = agent,
                Spot = spot,
                LastPosition = startWorld,
            };
            if (path != null)
            {
                r.Path = path;
                r.Jumps = jumps;
                r.Next = 1;
            }
            AddPointer(r);
            CrewDebugLog.Debug(Phase, crewman.Name + " waits at " + _portName + (r.Walking ? " (walking there, " + path.Count + " points)" : ""));
            return r;
        }

        private static void AddPointer(Recruit r)
        {
            var go = new GameObject("VC_RecruitPointer");
            go.layer = PointerLayer();
            go.transform.SetParent(r.Root, false);
            go.transform.localPosition = Vector3.up * PointerHeight;
            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.center = Vector3.up * (0.9f - PointerHeight);
            capsule.height = 1.8f;
            capsule.radius = 0.3f;
            // Not a trigger: the pointer's ray ignores triggers. Walking, it is off so it doesn't shove cargo.
            capsule.enabled = !r.Walking;
            r.PointerCollider = capsule;
            // GoPointerButton requires a Renderer (for its outline); Renderer is abstract, so add an empty one first.
            go.AddComponent<MeshRenderer>();
            r.Pointer = go.AddComponent<RecruitPointer>();
            r.Pointer.Crewman = r.Crew;
            string role = r.Crew.RoleInfo?.DisplayName ?? r.Crew.RoleId;
            r.Pointer.lookText = r.Crew.Name + ", " + role + "\n" + RecruitPitch.QualityLine(r.Crew);
        }

        private static void TickRecruit(Recruit r, float dt, Vector3 camera, bool havePlayer, Vector3 player)
        {
            var root = r.Root;
            if (!root)
                return;

            if (r.Walking)
                StepWalk(r, root, dt);
            else if (havePlayer)
            {
                Vector3 target = (player - root.position).sqrMagnitude <= FaceRange * FaceRange
                    ? player
                    : _trader.position + Flat(_trader.forward) * 2.5f;
                Quaternion want = Facing(root.position, target, root.rotation);
                root.rotation = Quaternion.RotateTowards(root.rotation, want, TurnDegreesPerSecond * dt);
            }

            var body = r.Agent.Body;
            if (body == null)
                return;
            bool near = (root.position - camera).sqrMagnitude <= AnimateRange * AnimateRange;
            if (!near && !r.Walking)
                return;
            float speed = dt > 0f ? Vector3.Distance(Flat(root.position), Flat(r.LastPosition)) / dt : 0f;
            r.LastPosition = root.position;
            body.SpeedMps = speed;
            if (!r.Walking && (root.position - camera).sqrMagnitude <= FaceRange * FaceRange)
                body.SetLookTarget(camera);
            // Out of view they are posed less often.
            r.Unposed += dt;
            if (r.Unposed < CrewNavigationCoordinator.UnseenPoseSeconds && !CrewSight.Sees(root, body))
                return;
            body.Tick(r.Unposed);
            r.Unposed = 0f;
        }

        private static void StepWalk(Recruit r, Transform root, float dt)
        {
            Vector3 from = _root.transform.TransformPoint(r.Path[r.Next - 1]);
            Vector3 to = _root.transform.TransformPoint(r.Path[r.Next]);
            bool jump = r.Jumps[r.Next];
            float length = Vector3.Distance(from, to);
            float duration = Mathf.Max(0.15f, length / (jump ? JumpSpeed : WalkSpeed));
            r.SegmentTime += dt;
            float t = Mathf.Clamp01(r.SegmentTime / duration);
            Vector3 position = Vector3.Lerp(from, to, t);
            if (jump)
                position.y += Mathf.Sin(t * Mathf.PI) * Mathf.Max(JumpHeight, length * 0.2f);
            root.position = position;
            Quaternion want = Facing(from, to, root.rotation);
            root.rotation = Quaternion.RotateTowards(root.rotation, want, TurnDegreesPerSecond * dt);

            if (t < 1f)
                return;
            r.SegmentTime = 0f;
            r.Next++;
            if (r.Next < r.Path.Count)
                return;

            // Arrived.
            root.position = _root.transform.TransformPoint(_spots[r.Spot]);
            r.Path = null;
            r.Jumps = null;
            if (r.PointerCollider)
                r.PointerCollider.enabled = true;
            CrewDebugLog.Debug(Phase, r.Crew.Name + " reached the trader at " + _portName);
        }

        /// <summary>The player points at a recruit, so Crew - Primary hires them.</summary>
        internal static bool AnyLookedAt()
        {
            foreach (var r in _recruits)
                if (r.Pointer && r.Pointer.IsLookedAt())
                    return true;
            return false;
        }

        private static void TickHireKey()
        {
            if (!CrewKeys.Down(CrewKeys.Primary) || ConversationRules.AnyOpen
                || TextInputHotkeySuppressor.ShouldSuppressFavoriteActionHotkeys)
                return;
            foreach (var r in _recruits)
            {
                if (r.Pointer && r.Pointer.IsLookedAt())
                {
                    // Another ship of the Captain's in reach: the recruit asks which they'd work on.
                    if (!HiringDialog.Ask(r.Crew))
                        TryHire(r.Crew);
                    return;
                }
            }
        }

        // ---------------------------------------------------------------- speech

        // The recruit looked at, else the nearest standing one in front of the camera, says their pitch over their head.
        // Failing that, the nearest one close by who hasn't spoken yet this visit calls out once (the hail), so a
        // player walking past without looking hears them.
        private static void TickSpeech(Vector3 camera)
        {
            var cam = Camera.main;
            Recruit best = null, hail = null;
            float bestDistance = SpeechRange, hailDistance = HailRange;
            if (cam && !GameState.sleeping)
            {
                foreach (var r in _recruits)
                {
                    var root = r.Root;
                    if (!root || r.Walking)
                        continue;
                    if (r.Pointer && r.Pointer.IsLookedAt())
                    {
                        best = r;
                        break;
                    }
                    Vector3 toHead = root.position + Vector3.up * 1.6f - camera;
                    float distance = toHead.magnitude;
                    if (distance < 0.01f)
                        continue;
                    // Nobody speaks up who the Captain can't see: not through a wall, and no hail from out of view.
                    if (distance >= hailDistance && distance >= bestDistance)
                        continue;
                    if (Time.unscaledTime >= r.SeenUntil)
                    {
                        r.Seen = CanSee(cam, r);
                        r.SeenUntil = Time.unscaledTime + SightSeconds * UnityEngine.Random.Range(0.8f, 1.2f);
                    }
                    if (!r.Seen)
                        continue;
                    if (distance < bestDistance && Vector3.Dot(cam.transform.forward, toHead / distance) >= SpeechMinFacing)
                    {
                        best = r;
                        bestDistance = distance;
                    }
                    else if (distance < hailDistance && !_hailed.Contains(r.Crew.Id) && !SpokeRecently(r.Crew))
                    {
                        hail = r;
                        hailDistance = distance;
                    }
                }
            }

            // A queued line goes first, walking or not: a crewman just let go says their parting word, a recruit turns
            // the Captain down. It stays up while it's said, whoever is looked at meanwhile.
            string farewell = null, farewellReason = null;
            foreach (var r in _recruits)
            {
                if (!r.Root || !_farewells.TryGetValue(r.Crew.Id, out var f))
                    continue;
                _farewells.Remove(r.Crew.Id);
                if (PlayClock.Now - f.At > FarewellSeconds)
                    break;
                best = r;
                farewell = f.Text;
                farewellReason = f.Reason;
                break;
            }
            if (farewell == null && _queuedShowing && _speaker != null && _speaker.Root && PlayClock.Now - _hailedAt < HailShowSeconds)
                best = _speaker;
            else if (farewell == null)
                _queuedShowing = false;

            bool hailing = farewell != null || _queuedShowing;
            if (best == null)
            {
                // A hail already under way finishes before another recruit can call out.
                if (_speaker != null && _speakerHailing && _speaker.Root && PlayClock.Now - _hailedAt < HailShowSeconds)
                    best = _speaker;
                else
                    best = hail;
                hailing = best != null;
            }

            if (best == null)
            {
                HideSpeech();
                return;
            }

            EnsureSpeech();
            if (best != _speaker || hailing != _speakerHailing || farewell != null)
            {
                _queuedShowing = farewell != null;
                _speaker = best;
                _speakerHailing = hailing;
                _speechAlpha = 0f;
                _voice.Stop();
                _utterance = null;
                // Either way they've spoken to the player this visit: no hail after this.
                _hailed.Add(best.Crew.Id);
                string text;
                if (farewell != null)
                {
                    _hailedAt = PlayClock.Now;
                    text = RecruitPitch.Wrap(farewell, SpeechWrap);
                    if (CrewSpeech.Enabled)
                        _utterance = CrewSpeech.Say(best.Crew, text, farewellReason ?? "react.crew_fired.farewell", _voice);
                }
                else if (hailing)
                {
                    _hailedAt = PlayClock.Now;
                    var ctx = new LineContext().Set("port", _portName ?? "").WithSpeaker(best.Crew, CrewSpeech.IsFemale(best.Crew));
                    text = CrewSpeech.Picker.Pick(RecruitPitch.HailKey, RecruitPitch.Context(best.Crew, ctx))?.Text;
                    if (string.IsNullOrEmpty(text))
                    {
                        HideSpeech();
                        return;
                    }
                    text = RecruitPitch.Wrap(text, SpeechWrap);
                    if (CrewSpeech.Enabled)
                        _utterance = CrewSpeech.Say(best.Crew, text, "recruit.hail", _voice);
                }
                else
                {
                    text = RecruitPitch.Wrap(PitchOf(best.Crew), SpeechWrap);
                    // Said aloud, letter by letter, unless they said it moments ago; then it just shows.
                    if (CrewSpeech.Enabled && !SpokeRecently(best.Crew))
                    {
                        _utterance = CrewSpeech.Say(best.Crew, text, "recruit.pitch", _voice);
                        _spokeAt[best.Crew.Id] = PlayClock.Now;
                    }
                }
                _speech.SetText(text, hidden: _utterance != null);
            }
            if (_utterance != null)
            {
                _speech.Reveal(_utterance.Revealed(PlayClock.Now));
                if (_utterance.Finished(PlayClock.Now))
                    _utterance = null;
            }
            _speech.Active = true;
            _speechAlpha = Mathf.MoveTowards(_speechAlpha, 1f, PlayClock.DeltaTime * 3f);
            _speech.SetAlpha(_speechAlpha);
            _speech.Place(best.Root.position + Vector3.up * 1.85f);
            _voice.Follow(best.Root.position + Vector3.up * 1.6f);
        }

        // Heights on a recruit the Captain might see: head, chest, knees.
        private static readonly float[] SightHeights = { 1.6f, 1.1f, 0.5f };

        /// <summary>
        /// Whether the Captain can see <paramref name="r"/>: some part of them (head, chest or knees) is on screen with
        /// nothing solid in between (recruits inside the trader's office, the player outside, can't).
        /// </summary>
        private static bool CanSee(Camera cam, Recruit r) // up to three rays; see SightSeconds
        {
            var root = r.Root;
            if (!cam || !root)
                return false;
            Vector3 eye = cam.transform.position;
            int mask = SolidMask();
            foreach (float height in SightHeights)
            {
                Vector3 point = root.position + Vector3.up * height;
                Vector3 view = cam.WorldToViewportPoint(point);
                if (view.z <= 0f || view.x < 0f || view.x > 1f || view.y < 0f || view.y > 1f)
                    continue;
                if (!Physics.Linecast(eye, point, mask, QueryTriggerInteraction.Ignore))
                    return true;
            }
            return false;
        }

        // The pitch from the lines files (Lines/recruits.txt), in their own words; the same every time for a recruit.
        private static string PitchOf(Crewman crew) =>
            RecruitPitch.Pitch(crew, CrewSpeech.Lines,
                new LineContext().Set("port", _portName ?? "").WithSpeaker(crew, CrewSpeech.IsFemale(crew)));

        private static bool SpokeRecently(Crewman crew) =>
            _spokeAt.TryGetValue(crew.Id, out float at) && PlayClock.Now - at < SpeechRepeatSeconds;

        private static void HideSpeech()
        {
            _speaker = null;
            _speakerHailing = false;
            _utterance = null;
            _voice?.Stop();
            if (_speech != null)
                _speech.Active = false;
        }

        private static void EnsureSpeech()
        {
            if (_speech != null && _speech.Root)
                return;
            _speech = SpeechBalloon.Create("VC_RecruitSpeech");
            var mouth = new GameObject("VC_RecruitVoice");
            mouth.transform.SetParent(_root.transform, false);
            _voice?.Destroy();
            _voice = new SpeechVoice(mouth, spatial: true);
        }

        // ---------------------------------------------------------------- places

        // Free floor round the trader that he can see (not behind a wall), clear to stand in and level with him.
        private static void FindSpots()
        {
            _spots.Clear();
            Vector3 c = _trader.position;
            Vector3 forward = Flat(_trader.forward).sqrMagnitude > 0.01f ? Flat(_trader.forward).normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            var candidates = new List<KeyValuePair<float, Vector3>>();
            foreach (float radius in SpotRadii)
            {
                for (float deg = 0f; deg < 360f; deg += SpotAngleStep)
                {
                    Vector3 dir = Quaternion.Euler(0f, deg, 0f) * forward;
                    float offFront = Vector3.Angle(forward, dir);
                    // Not between him and the customer, nor at his elbow on that side.
                    if (Vector3.Dot(dir * radius, forward) > -0.5f && Mathf.Abs(Vector3.Dot(dir * radius, right)) < CorridorHalfWidth)
                        continue;
                    Vector3 p = c + dir * radius;
                    if (!Physics.Raycast(p + Vector3.up * 1.5f, Vector3.down, out var hit, 3f, SolidMask(), QueryTriggerInteraction.Ignore))
                        continue;
                    if (Mathf.Abs(hit.point.y - c.y) > SpotMaxStep || Vector3.Angle(hit.normal, Vector3.up) > 25f)
                        continue;
                    if (hit.collider.GetComponentInParent<RecruitPointer>())
                        continue;
                    if (Physics.CheckCapsule(hit.point + Vector3.up * 0.4f, hit.point + Vector3.up * 1.7f, 0.28f, SolidMask(), QueryTriggerInteraction.Ignore))
                        continue;
                    if (IsNarrow(hit.point))
                        continue;
                    bool hidden = Physics.Linecast(c + Vector3.up * 1.2f, hit.point + Vector3.up * 1.2f, SolidMask(), QueryTriggerInteraction.Ignore);
                    // Beside him first (where the player sees them coming up to trade), then further round, nearer first.
                    float score = radius * 10f + Mathf.Abs(90f - offFront) * 0.5f + (hidden ? HiddenSpotPenalty : 0f);
                    candidates.Add(new KeyValuePair<float, Vector3>(score, hit.point));
                }
            }
            candidates.Sort((a, b) => a.Key.CompareTo(b.Key));
            foreach (var candidate in candidates)
            {
                bool spaced = true;
                foreach (var s in _spots)
                    if ((_root.transform.TransformPoint(s) - candidate.Value).sqrMagnitude < SpotSpacing * SpotSpacing)
                    {
                        spaced = false;
                        break;
                    }
                if (spaced)
                    _spots.Add(_root.transform.InverseTransformPoint(candidate.Value));
            }
        }

        // Everything solid but the recruits' own pointer colliders (which would hide their own floor and spot).
        private static int SolidMask()
        {
            int layer = PointerLayer();
            return layer > 0 ? ~(1 << layer) : ~0;
        }

        // The game's pointer ray (GoPointer.DoRaycast) uses this layer mask.
        private const int GamePointerMask = -604165;
        private static int _pointerLayer = -1;

        // A layer the pointer's ray hits but the player walks through, so recruits never block a door or the counter.
        private static int PointerLayer()
        {
            if (_pointerLayer >= 0)
                return _pointerLayer;
            var controller = Refs.charController;
            if (!controller)
                return 0;
            int player = controller.gameObject.layer;
            _pointerLayer = 0;
            int best = int.MaxValue;
            var candidates = new List<string>();
            for (int layer = 1; layer < 32; layer++)
            {
                if ((GamePointerMask & (1 << layer)) == 0 || !Physics.GetIgnoreLayerCollision(player, layer))
                    continue;
                string name = LayerMask.LayerToName(layer);
                candidates.Add(layer + " '" + name + "'");
                // An unused layer first; a named one (some tool may raycast it) next; Unity's UI layer last.
                int rank = name == "" ? 0 : name == "UI" ? 2 : 1;
                if (rank < best)
                {
                    best = rank;
                    _pointerLayer = layer;
                }
            }
            CrewDebugLog.Debug(Phase, "Recruit pointer layer " + _pointerLayer + " ('" + LayerMask.LayerToName(_pointerLayer) + "'), player layer "
                + player + ", candidates: " + (candidates.Count > 0 ? string.Join(", ", candidates.ToArray()) : "none, so recruits are solid"));
            return _pointerLayer;
        }

        // A doorway or passage: walls close on two opposite sides. Someone standing there would block the way.
        private static bool IsNarrow(Vector3 floor)
        {
            Vector3 chest = floor + Vector3.up * 1.1f;
            for (int deg = 0; deg < 180; deg += 30)
            {
                Vector3 dir = Quaternion.Euler(0f, deg, 0f) * Vector3.forward;
                if (Physics.Raycast(chest, dir, PassageHalfWidth, SolidMask(), QueryTriggerInteraction.Ignore)
                    && Physics.Raycast(chest, -dir, PassageHalfWidth, SolidMask(), QueryTriggerInteraction.Ignore))
                    return true;
            }
            return false;
        }

        private static int FreeSpot()
        {
            for (int i = 0; i < _spots.Count; i++)
            {
                bool taken = false;
                foreach (var r in _recruits)
                    if (r.Spot == i)
                    {
                        taken = true;
                        break;
                    }
                if (!taken)
                    return i;
            }
            return -1;
        }

        // From the deck: to the way ashore, a jump to the dock, then round the buildings to the spot. From ashore
        // (or with no way ashore), only a short walk; otherwise false and they simply appear at their spot.
        private static bool TryBuildWalk(Vector3 from, Vector3 to, bool ashore, out List<Vector3> path, out List<bool> jumps)
        {
            var world = new List<Vector3> { from };
            jumps = new List<bool> { false };
            Vector3 landFrom = from;
            if (!ashore && ShoreRoute.TryFind(from, out var route))
            {
                Vector3 anchor = route.BoatAnchorWorld;
                Vector3 dock = route.DockWorld;
                world.Add(anchor);
                jumps.Add(false);
                world.Add(dock);
                jumps.Add(true);
                landFrom = dock;
            }
            else if (!ashore && Vector3.Distance(from, to) > MaxStraightWalk)
            {
                path = null;
                jumps = null;
                return false;
            }

            if (ShoreNavMesh.TryBuildWalk(landFrom, to, 0f, out var points))
            {
                for (int i = 1; i < points.Count; i++)
                {
                    world.Add(points[i]);
                    jumps.Add(false);
                }
            }
            else
            {
                world.Add(to);
                jumps.Add(false);
            }

            path = new List<Vector3>(world.Count);
            foreach (var p in world)
                path.Add(_root.transform.InverseTransformPoint(p));
            return true;
        }

        // The spot aboard the active boat where crew step ashore (its mooring, or a landing when anchored).
        private static bool TryGetBoatLanding(out Vector3 world)
        {
            world = Vector3.zero;
            var boat = CrewBoatContextResolver.GetActiveWorldBoat();
            if (!boat || !ShoreRoute.TryFind(boat.position, out var route))
                return false;
            world = route.BoatAnchorWorld;
            return true;
        }

        // ---------------------------------------------------------------- helpers

        private static Recruit Find(Crewman crewman)
        {
            foreach (var r in _recruits)
                if (r.Crew == crewman)
                    return r;
            return null;
        }

        private static void ExpireFiredPoses()
        {
            if (_fired.Count == 0)
                return;
            List<string> old = null;
            foreach (var pair in _fired)
                if (PlayClock.Now - pair.Value.Time > FiredPoseSeconds)
                    (old ?? (old = new List<string>())).Add(pair.Key);
            if (old != null)
                foreach (var id in old)
                    _fired.Remove(id);
        }

        // The camera, not the character controller: aboard, the controller walks a copy of the boat elsewhere.
        private static bool TryGetPlayerPosition(out Vector3 position)
        {
            var cam = Camera.main;
            position = cam ? cam.transform.position : Vector3.zero;
            return cam && Refs.charController;
        }

        private static bool TryFindNearestDude(Vector3 from, out PortDude nearest, out float distance)
        {
            nearest = null;
            distance = float.MaxValue;
            if (Port.ports == null)
                return false;
            foreach (var port in Port.ports)
            {
                if (!GamePorts.IsReal(port))
                    continue;
                var dude = port.GetDude();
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

        private static Quaternion Facing(Vector3 from, Vector3 to, Quaternion fallback)
        {
            Vector3 direction = Flat(to - from);
            return direction.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(direction.normalized, Vector3.up) : fallback;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v;
        }

        private static void Notify(string message)
        {
            if (!string.IsNullOrEmpty(message))
                NotificationUi.instance?.ShowNotification(message);
        }
    }
}
