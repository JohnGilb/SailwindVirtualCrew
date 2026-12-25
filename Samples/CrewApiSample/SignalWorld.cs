using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CrewApiSample
{
    /// <summary>A lit mark moored at sea, at a place given in the pilot books. It may have dragged since.</summary>
    internal sealed class SeaMark
    {
        internal string Name;
        internal double Latitude, Longitude;            // as charted
        internal double DraggedNorth, DraggedEast;      // degrees
    }

    /// <summary>The mod's own things in the world: a flag locker, flags, a buoy, a flare, sea marks. Knows nothing of Virtual Crew.</summary>
    internal static class SignalWorld
    {
        private const string LockerName = "crewapisample_flag_locker";
        private const float FlareSeconds = 20f;

        /// <summary>What has been hoisted, in order.</summary>
        internal static readonly List<string> Hoisted = new List<string>();
        private static readonly List<GameObject> Flags = new List<GameObject>();

        internal static GameObject Buoy { get; private set; }
        internal static GameObject Flare { get; private set; }

        /// <summary>The flag locker on a boat (its root), put there the first time: just abaft the wheel. Null with no wheel.</summary>
        internal static Transform Locker(Transform boat)
        {
            var there = boat.Find(LockerName);
            if (there) return there;
            var wheel = boat.GetComponentInChildren<GPButtonSteeringWheel>(true);
            if (!wheel) return null;

            var locker = Box(LockerName, new Vector3(0.5f, 0.4f, 0.3f), new Color(0.35f, 0.22f, 0.12f));
            locker.transform.SetPositionAndRotation(wheel.transform.position - boat.forward * 1.2f, boat.rotation);
            locker.transform.SetParent(boat, true);
            var bundle = Box("flag bundle", new Vector3(0.3f, 0.08f, 0.2f), new Color(0.1f, 0.2f, 0.6f));
            bundle.transform.SetPositionAndRotation(locker.transform.position + Vector3.up * 0.25f, boat.rotation);
            bundle.transform.SetParent(locker.transform, true);
            return locker.transform;
        }

        /// <summary>The folded flag on top of the locker: what a crewman holds while bending it on.</summary>
        internal static GameObject Bundle(Transform locker) => locker && locker.childCount > 0 ? locker.GetChild(0).gameObject : null;

        internal static void Hoist(Transform boat, string signal)
        {
            Hoisted.Add(signal);
            var locker = Locker(boat);
            if (!locker) return;
            var flag = Box("signal flag", new Vector3(0.02f, 0.5f, 0.8f), new Color(0.1f, 0.2f, 0.6f));
            flag.transform.SetPositionAndRotation(locker.position + boat.up * (3f + 0.6f * Flags.Count), boat.rotation);
            flag.transform.SetParent(boat, true);
            Flags.Add(flag);
        }

        internal static void StrikeAll()
        {
            foreach (var f in Flags) if (f) Object.Destroy(f);
            Flags.Clear();
            Hoisted.Clear();
        }

        internal static void DropBuoy(Vector3 at)
        {
            RemoveBuoy();
            Buoy = Box("crewapisample_buoy", new Vector3(1f, 3f, 1f), Color.red);
            Place(Buoy, at);
        }

        internal static void RemoveBuoy()
        {
            if (Buoy) Object.Destroy(Buoy);
            Buoy = null;
        }

        internal static void FireFlare(Vector3 at)
        {
            if (Flare) Object.Destroy(Flare);
            Flare = Box("crewapisample_flare", Vector3.one, Color.white);
            Place(Flare, at);
            Object.Destroy(Flare, FlareSeconds);
        }

        /// <summary>The sea marks: places only, with nothing to see.</summary>
        internal static readonly List<SeaMark> Marks = new List<SeaMark>();
        internal const double MarkVisibleMiles = 20;
        private const double MilesPerDegree = 140;      // both ways: the world is flat

        internal static void MoorMark(string name, double latitude, double longitude, double draggedNorth, double draggedEast) => Marks.Add(new SeaMark
        {
            Name = name, Latitude = latitude, Longitude = longitude, DraggedNorth = draggedNorth, DraggedEast = draggedEast,
        });

        internal static void LiftMarks() => Marks.Clear();

        /// <summary>From something to where a mark really is: degrees from true north, and miles.</summary>
        internal static void Sight(Transform from, SeaMark mark, out double bearing, out double miles)
        {
            Vector3 here = FloatingOriginManager.instance.GetGlobeCoords(from);   // x: degrees east, z: degrees north
            double north = mark.Latitude + mark.DraggedNorth - here.z, east = mark.Longitude + mark.DraggedEast - here.x;
            bearing = (Math.Atan2(east, north) * 180 / Math.PI + 360) % 360;
            miles = Math.Sqrt(north * north + east * east) * MilesPerDegree;
        }

        // Under the shifting world, so the floating origin carries it along.
        private static void Place(GameObject thing, Vector3 at)
        {
            at.y = 0f;
            thing.transform.position = at;
            if (FloatingOriginManager.instance)
                thing.transform.SetParent(FloatingOriginManager.instance.transform, true);
        }

        // No collider: one on a boat would change how she floats and what the crew can walk on.
        private static GameObject Box(string name, Vector3 size, Color colour)
        {
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            box.name = name;
            Object.DestroyImmediate(box.GetComponent<Collider>());
            box.transform.localScale = size;
            box.GetComponent<Renderer>().material.color = colour;
            return box;
        }
    }
}
