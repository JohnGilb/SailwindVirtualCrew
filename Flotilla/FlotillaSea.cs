using System.Collections.Generic;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the remote captains know of the sea round them, looked over once a second for all of them: every ship afloat and
    /// how she moves, and the water the flagship has sailed. Places are metres from one fixed island, as the game moves its
    /// origin, and only things that move together can be measured against each other.
    /// </summary>
    internal static class FlotillaSea
    {
        /// <summary>Ships further from the Captain than this concern nobody in the flotilla (metres).</summary>
        private const float Range = 2000f;
        private const float FlagshipSmoothing = 5f, SpeedSmoothing = 3f;
        /// <summary>Further than this in one look, and it is another ship: Economy Overhaul uses its hulls again.</summary>
        private const float JumpSpeed = 30f, JumpMetres = 50f;
        /// <summary>A new flagship's track starts this long, astern of her (docs/Formations.md, section 5).</summary>
        private const float SeededTrack = 1500f;

        internal sealed class Contact
        {
            internal Transform Root;
            internal Rigidbody Body;
            /// <summary>One of the Captain's ships; else null.</summary>
            internal string Key;
            internal SeaShip Ship;
            internal float HalfBeam;
            internal int Look;
        }

        // By instance id; null for what isn't a ship, so it is only looked at once.
        private static readonly Dictionary<int, Contact> Contacts = new Dictionary<int, Contact>();
        private static readonly List<int> Gone = new List<int>();
        private static Transform _mark;
        private static float _lookedAt;
        private static int _look;
        private static BoatMooringRopes _ropes;

        internal static Contact Flagship { get; private set; }
        internal static float FlagshipSpeed { get; private set; }
        internal static bool FlagshipHeldFast { get; private set; }
        /// <summary>By a line to something ashore, rather than by her anchor.</summary>
        internal static bool FlagshipMoored { get; private set; }
        internal static readonly FollowTrack Track = new FollowTrack();
        /// <summary>Counts the flagships taken up: a new one lays the formation out afresh.</summary>
        internal static int FlagshipsTaken { get; private set; }
        internal static IEnumerable<Contact> Ships => Contacts.Values;

        /// <summary>The game is moving everything: nothing can be measured for the moment.</summary>
        internal static bool Shifting => FloatingOriginManager.ShiftingThisFrame || GameState.waitingForShift;
        internal static bool Known => _mark;
        /// <summary>What places are measured from.</summary>
        internal static Transform Origin => _mark;

        internal static Vector2 Place(Vector3 world) => new Vector2(world.x - _mark.position.x, world.z - _mark.position.z);
        internal static Vector3 World(float x, float z) => new Vector3(_mark.position.x + x, 0f, _mark.position.z + z);

        internal static Contact Find(Transform top) => top && Contacts.TryGetValue(top.GetInstanceID(), out var c) ? c : null;

        internal static void Reset()
        {
            Contacts.Clear();
            Track.Clear();
            Flagship = null;
            _mark = null;
            _ropes = null;
            FlagshipSpeed = 0f;
            FlagshipMoored = false;
            _lookedAt = 0f;
            FlagshipFigures.Reset();
        }

        /// <summary>Returns whether it looked: once a second, and not while the game moves its origin.</summary>
        internal static bool Tick()
        {
            float passed = Time.time - _lookedAt;
            if (passed < 1f || Shifting || !Refs.shiftingWorld || !Camera.main)
                return false;
            if (!_mark)
            {
                Reset();
                // The nearest: the smaller the numbers, the finer they are.
                float nearest = float.MaxValue;
                foreach (var island in Object.FindObjectsOfType<IslandHorizon>())
                {
                    float off = Vector3.Distance(island.transform.position, Camera.main.transform.position);
                    if (off >= nearest || !island.transform.IsChildOf(Refs.shiftingWorld))
                        continue;
                    nearest = off;
                    _mark = island.transform;
                }
                if (!_mark)
                    return false;
            }
            _lookedAt = Time.time;
            _look++;

            Vector3 captain = Camera.main.transform.position;
            float sea = DockingSurvey.SeaNow();
            foreach (Transform root in Refs.shiftingWorld)
            {
                Vector3 at = root.position;
                if (!root.gameObject.activeInHierarchy || FlotillaService.CaptainOf(root) == null && (Mathf.Abs(at.y - sea) > LookoutShips.AfloatMetres
                    || Mathf.Abs(at.x - captain.x) > Range || Mathf.Abs(at.z - captain.z) > Range))
                    continue;
                int id = root.GetInstanceID();
                if (!Contacts.TryGetValue(id, out var contact))
                    Contacts[id] = contact = LookoutShips.IsShip(root) ? Meet(root) : null;
                if (contact != null)
                    Observe(contact, passed);
            }
            foreach (var pair in Contacts)
                if (pair.Value != null && pair.Value.Look != _look)
                    Gone.Add(pair.Key);
            foreach (int id in Gone)
                Contacts.Remove(id);
            Gone.Clear();

            WatchFlagship(passed);
            return true;
        }

        private static void WatchFlagship(float passed)
        {
            var top = CrewBoatContextResolver.GetActiveTopBoat();
            var flagship = Find(top);
            if (flagship != null && (Flagship == null || flagship.Root != Flagship.Root))
            {
                Track.Seed(flagship.Ship.X, flagship.Ship.Z, flagship.Ship.Heading, SeededTrack);
                FlagshipsTaken++;
                FlagshipSpeed = flagship.Ship.Speed;
                _ropes = top.GetComponent<BoatMooringRopes>();
            }
            Flagship = flagship;
            if (flagship == null)
            {
                FlagshipFigures.Update(null, passed, false);
                return;
            }
            FlagshipSpeed += (flagship.Ship.Speed - FlagshipSpeed) * (1f - Mathf.Exp(-passed / FlagshipSmoothing));
            // The game counts a set anchor here too.
            FlagshipHeldFast = _ropes && _ropes.AnyRopeMoored();
            FlagshipMoored = RemoteCaptain.Moored(_ropes);
            FlagshipFigures.Update(flagship, passed, !FlagshipHeldFast && !FlotillaService.FlagshipManoeuvring);
            Track.Add(flagship.Ship.X, flagship.Ship.Z);
        }

        private static Contact Meet(Transform root)
        {
            var size = DockingSurvey.ReadVessel(root, Vector3.zero);
            return new Contact
            {
                Root = root, Body = root.GetComponent<Rigidbody>(), HalfBeam = size.HalfWidth,
                Ship = new SeaShip { HalfLength = size.HalfLength },
            };
        }

        private static void Observe(Contact c, float passed)
        {
            Vector2 at = Place(c.Root.position), was = new Vector2(c.Ship.X, c.Ship.Z), speed;
            bool seen = c.Look == _look - 1 && (at - was).magnitude < JumpSpeed * passed + JumpMetres;
            // She may be bought, or sold, meanwhile.
            c.Key = VesselIdentity.IsOwned(c.Root) ? VesselIdentity.KeyFor(c.Root) : null;
            var run = FlotillaService.CaptainOf(c.Root);
            if (run != null && run.Holds)
                speed = run.Velocity;
            else if (c.Key != null && c.Body && !c.Body.isKinematic)
                speed = new Vector2(c.Body.velocity.x, c.Body.velocity.z);
            else if (seen)
                // The game's traders are moved about without a speed to read.
                speed = Vector2.Lerp(new Vector2(c.Ship.VelocityX, c.Ship.VelocityZ), (at - was) / passed, 1f - Mathf.Exp(-passed / SpeedSmoothing));
            else
                speed = Vector2.zero;
            c.Look = _look;
            c.Ship.X = at.x;
            c.Ship.Z = at.y;
            c.Ship.VelocityX = speed.x;
            c.Ship.VelocityZ = speed.y;
            c.Ship.Heading = c.Root.eulerAngles.y;
            c.Ship.Mate = c.Key != null;
        }
    }
}
