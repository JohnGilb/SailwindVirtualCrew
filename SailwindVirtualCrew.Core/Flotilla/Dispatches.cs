using System;
using System.Collections.Generic;
using System.Linq;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// An order on paper, on its way to one of the Captain's ships (docs/Flotilla.md, Dispatches). Places are metres in the world's
    /// own frame, x east, z north.
    /// </summary>
    [Serializable]
    public class DispatchSaveData
    {
        /// <summary>Counts up with every one sent: the higher, the newer.</summary>
        public int number;
        public string vesselKey;
        public FlotillaOrderKind kind;
        /// <summary>"Join me here": a Go to the port it was sent from.</summary>
        public bool join;
        public float heading;
        public string placeKey;
        /// <summary>How long the order is good for, from when she reads it.</summary>
        public int days;
        public string fromPort;
        public double sentAtHours;
        /// <summary>Where it has got to, and when that was worked out.</summary>
        public double x, z, movedAtHours;
        /// <summary>What the Captain was told on sending it.</summary>
        public double expectedAtHours;
        /// <summary>Her orders then may take her further off, so that is the earliest.</summary>
        public bool expectedIsEarliest;
        /// <summary>It has reached her; she reads it as soon as somebody can answer.</summary>
        public bool aboard;
        /// <summary>Nothing more comes of it. Kept only because the Captain doesn't know that.</summary>
        public bool over;
    }

    /// <summary>What has become of the ship a dispatch is for.</summary>
    public enum AddresseeState
    {
        /// <summary>Not in the world just now (a game is loading): it waits where it is.</summary>
        NotFound,
        Sailing,
        Sunk,
    }

    public struct Addressee
    {
        public AddresseeState State;
        public double X, Z;
        /// <summary>Crew enough to answer at the hour it is where she lies.</summary>
        public bool Answers;
    }

    /// <summary>
    /// The dispatches on their way: each makes straight for its ship at 8 knots on the sun clock, over land and sea, for as long as
    /// it takes. The last order given wins, however it was given. Nothing tells the Captain that one has arrived.
    /// </summary>
    public sealed class DispatchBook
    {
        public const double DeliveredWithin = 200;
        private const double Knots = 8, KnotMetresASecond = 0.514444;

        private readonly List<DispatchSaveData> _all = new List<DispatchSaveData>();
        private int _last;

        public IReadOnlyList<DispatchSaveData> All => _all;

        /// <param name="hoursASecond">The sun clock's own rate (0.008), not the one sped up by sleep.</param>
        public static double MetresAnHour(double hoursASecond) => Knots * KnotMetresASecond / hoursASecond;

        public DispatchSaveData Send(DispatchSaveData d, double nowHours)
        {
            d.number = ++_last;
            d.sentAtHours = d.movedAtHours = nowHours;
            d.aboard = d.over = false;
            _all.Add(d);
            return d;
        }

        /// <summary>The one the Captain is shown for a ship: the newest they sent since they last saw her. Null: none.</summary>
        public DispatchSaveData Shown(string vesselKey) =>
            _all.Where(d => d.vesselKey == vesselKey).OrderByDescending(d => d.number).FirstOrDefault();

        /// <summary>The Captain has given her an order in person, or stepped aboard.</summary>
        public void Overtaken(string vesselKey) => _all.RemoveAll(d => d.vesselKey == vesselKey);

        /// <summary>She is in sight again: the Captain can see what came of those that are over. The rest still hold.</summary>
        public void Seen(string vesselKey) => _all.RemoveAll(d => d.vesselKey == vesselKey && d.over);

        /// <summary>Moves them all on to <paramref name="nowHours"/> and returns those now read, for the ships to carry out: one a ship at most.</summary>
        public List<DispatchSaveData> Advance(double nowHours, double metresAnHour, Func<string, Addressee> find)
        {
            var read = new List<DispatchSaveData>();
            foreach (var d in _all.OrderBy(o => o.number).ToList())
            {
                if (d.over) continue;
                var ship = find(d.vesselKey);
                double hours = Math.Max(0, nowHours - d.movedAtHours);
                d.movedAtHours = nowHours; // a clock set back moves nothing
                if (ship.State == AddresseeState.NotFound) continue;
                if (ship.State == AddresseeState.Sunk)
                {
                    d.over = true;
                    continue;
                }
                if (!d.aboard) d.aboard = Reaches(d, ship, hours * metresAnHour);
                if (!d.aboard || !ship.Answers) continue;
                d.over = true;
                // Whatever was sent before this one no longer counts, held aboard or still behind her.
                foreach (var older in _all.Where(o => o.vesselKey == d.vesselKey && o.number < d.number)) older.over = true;
                read.RemoveAll(o => o.vesselKey == d.vesselKey);
                read.Add(d);
            }
            return read;
        }

        private static bool Reaches(DispatchSaveData d, Addressee ship, double metres)
        {
            double dx = ship.X - d.x, dz = ship.Z - d.z, off = Math.Sqrt(dx * dx + dz * dz);
            if (off - metres <= DeliveredWithin) return true;
            d.x += dx / off * metres;
            d.z += dz / off * metres;
            return false;
        }

        // ---- saving

        public List<DispatchSaveData> Capture() => _all.Count == 0 ? null : _all.ToList();

        public void Restore(List<DispatchSaveData> saved)
        {
            _all.Clear();
            if (saved != null) _all.AddRange(saved.Where(d => d?.vesselKey != null));
            _last = _all.Count == 0 ? 0 : _all.Max(d => d.number);
        }
    }

    public static class DispatchRules
    {
        private const double MetresADegree = 9000, DegreesAnHour = 15;

        /// <summary>The hour of the day at a ship so far east (metres) of where it is <paramref name="hourHere"/>.</summary>
        public static float LocalHour(double hourHere, double metresEast)
        {
            double h = (hourHere + metresEast / MetresADegree / DegreesAnHour) % 24.0;
            return (float)(h < 0 ? h + 24.0 : h);
        }

        /// <summary>
        /// Hours until it should reach her, from what the Captain knows: where she was last seen, and where her orders then were to
        /// take her (null: nowhere known). She may be anywhere between, so it reckons with the further end.
        /// </summary>
        public static double Hours(double fromX, double fromZ, double seenX, double seenZ, double? boundX, double? boundZ, double metresAnHour)
        {
            double To(double x, double z) => Math.Sqrt((x - fromX) * (x - fromX) + (z - fromZ) * (z - fromZ)) / metresAnHour;
            double seen = To(seenX, seenZ);
            return boundX.HasValue && boundZ.HasValue ? Math.Max(seen, To(boundX.Value, boundZ.Value)) : seen;
        }

        /// <summary>Under way with no known end, she may be further off than she was seen.</summary>
        public static bool IsEarliest(FlotillaOrderKind lastOrder) => lastOrder == FlotillaOrderKind.HoldHeading || lastOrder == FlotillaOrderKind.Follow;

        /// <summary>"6 hours", "8 days".</summary>
        public static string Span(double hours) =>
            hours < 1.5 ? "an hour" : hours < 36 ? Math.Round(hours) + " hours" : Math.Round(hours / 24) + " days";

        /// <summary>"It should reach her in about 6 hours.": the same words whether or not it has, for nobody tells the Captain.</summary>
        public static string Expected(DispatchSaveData d, double nowHours)
        {
            double left = d.expectedAtHours - nowHours;
            return left > 0 ? "It should reach her in " + (d.expectedIsEarliest ? Span(left) + " at the earliest." : "about " + Span(left) + ".")
                : "It should have reached her " + (left > -1 ? "by now." : Span(-left) + " ago" + (d.expectedIsEarliest ? " at the earliest." : "."));
        }
    }
}
