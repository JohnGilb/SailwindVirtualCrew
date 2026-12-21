using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Who stands where in a team at a station with named places (docs/CrewApi.md, Teams and moving guns), apart from
    /// Unity. The first place is the lead's and is never optional. Required places are taken first, in the order given,
    /// then optional ones in order. A place nobody took is covered by the lead: he does its stages, standing there.
    /// </summary>
    public sealed class TeamPlaces
    {
        private readonly string[] _names;
        private readonly int[] _placeOfCrew;
        private readonly int[] _crewAtPlace;

        private TeamPlaces(string[] names, int[] placeOfCrew, int[] crewAtPlace)
        {
            _names = names;
            _placeOfCrew = placeOfCrew;
            _crewAtPlace = crewAtPlace;
        }

        /// <summary>Why a set of places is refused, or null when it is fine.</summary>
        public static string Check(IReadOnlyList<string> names, IReadOnlyList<bool> optional)
        {
            if (names == null || names.Count == 0)
                return "give at least one place";
            if (optional != null && optional.Count != names.Count)
                return "one optional flag per place";
            if (optional != null && optional[0])
                return "the first place is the lead's and can't be optional";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in names)
            {
                if (string.IsNullOrEmpty(n))
                    return "a place has no name";
                if (!seen.Add(n))
                    return "place '" + n + "' is named twice";
            }
            return null;
        }

        /// <summary>
        /// Places for a team of <paramref name="crew"/>. Unnamed places (plain stand offsets) are numbered "0", "1"...
        /// More crew than places: the extra men share places in turn, as plain stand offsets always have.
        /// </summary>
        public static TeamPlaces Fill(IReadOnlyList<string> names, IReadOnlyList<bool> optional, int crew)
        {
            int count = names?.Count ?? 0;
            if (count == 0)
                throw new ArgumentException("give at least one place", nameof(names));
            crew = Math.Max(0, crew);
            var order = new List<int>(count);
            for (int i = 0; i < count; i++)
                if (i == 0 || optional == null || !optional[i])
                    order.Add(i);
            for (int i = 1; i < count; i++)
                if (optional != null && optional[i])
                    order.Add(i);

            var placeOfCrew = new int[crew];
            var crewAtPlace = new int[count];
            for (int i = 0; i < count; i++)
                crewAtPlace[i] = -1;
            for (int c = 0; c < crew; c++)
            {
                int place = order[c % count];
                placeOfCrew[c] = place;
                if (crewAtPlace[place] < 0)
                    crewAtPlace[place] = c;
            }
            var copy = new string[count];
            for (int i = 0; i < count; i++)
                copy[i] = names[i] ?? i.ToString();
            return new TeamPlaces(copy, placeOfCrew, crewAtPlace);
        }

        public int PlaceCount => _names.Length;
        public int CrewCount => _placeOfCrew.Length;
        public string NameOf(int place) => _names[place];

        /// <summary>The place index for a name, or -1.</summary>
        public int IndexOf(string name)
        {
            for (int i = 0; i < _names.Length; i++)
                if (string.Equals(_names[i], name, StringComparison.Ordinal))
                    return i;
            return -1;
        }

        /// <summary>Where crewman <paramref name="crewIndex"/> (0 = the lead) stands.</summary>
        public int PlaceOf(int crewIndex) => _placeOfCrew[crewIndex];

        /// <summary>Who is at <paramref name="place"/>, or -1 when nobody took it.</summary>
        public int CrewAt(int place) => place >= 0 && place < _crewAtPlace.Length ? _crewAtPlace[place] : -1;

        /// <summary>Who does a stage meant for <paramref name="place"/>: the man there, or the lead when it is empty.</summary>
        public int DoerOf(int place) => CrewAt(place) >= 0 ? CrewAt(place) : (CrewCount > 0 ? 0 : -1);

        /// <summary>Nobody took this place: the lead covers it.</summary>
        public bool IsCovered(int place) => CrewAt(place) < 0;
    }

    /// <summary>What a stage that waits on a condition does next (docs/CrewApi.md, Stages that wait).</summary>
    public enum StageWaitResult
    {
        /// <summary>Not yet: ask again on the next tick.</summary>
        Wait,
        /// <summary>The condition holds: the stage ends as usual.</summary>
        Done,
        /// <summary>The timeout passed first.</summary>
        TimedOut,
    }

    /// <summary>
    /// The clock of a stage with <c>Until</c>, apart from Unity: the condition is asked once per board tick and wins
    /// over the timeout when both fall on the same tick.
    /// </summary>
    public sealed class StageWait
    {
        private readonly double? _timeout;
        private double _elapsed;

        public StageWait(double? timeoutSeconds)
        {
            _timeout = timeoutSeconds.HasValue && timeoutSeconds.Value > 0 ? timeoutSeconds : null;
        }

        /// <summary>Real seconds spent waiting so far.</summary>
        public double Elapsed => _elapsed;

        /// <summary>Progress for the Work Requests bar: the share of the timeout used, or null without one.</summary>
        public double? Progress => _timeout.HasValue ? Math.Min(1.0, _elapsed / _timeout.Value) : (double?)null;

        public StageWaitResult Tick(double dtSeconds, bool conditionMet)
        {
            _elapsed += Math.Max(0, dtSeconds);
            if (conditionMet)
                return StageWaitResult.Done;
            if (_timeout.HasValue && _elapsed >= _timeout.Value)
                return StageWaitResult.TimedOut;
            return StageWaitResult.Wait;
        }
    }
}

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// How mods' visibility factors combine (docs/CrewApi.md, Smoke and fog): each is clamped to 0..1 (a bad number
    /// counts as clear air) and they multiply, so two banks of smoke hinder more than one.
    /// </summary>
    public static class SightFactors
    {
        public static float Combine(IEnumerable<float> factors)
        {
            float total = 1f;
            if (factors == null)
                return total;
            foreach (var f in factors)
                total *= Clamp(f);
            return total;
        }

        public static float Clamp(float factor) =>
            float.IsNaN(factor) || float.IsInfinity(factor) ? 1f : factor < 0f ? 0f : factor > 1f ? 1f : factor;

        /// <summary>A threshold angle the lookout must see something under, made stricter by a factor (0: nothing is seen).</summary>
        public static float Threshold(float threshold, float factor) => factor <= 0f ? float.MaxValue : threshold / factor;
    }
}

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Spots on deck mods keep crew from choosing to rest or stand on (docs/CrewApi.md, Deck spots and routes), apart
    /// from Unity: boat-local circles, by owner. A spot counts on the same deck only: within <see cref="DeckHeight"/>
    /// metres up or down.
    /// </summary>
    public sealed class DeckReservationSet
    {
        public const double DeckHeight = 1.2;

        private sealed class Spot
        {
            public long Id;
            public string Owner;
            public double X, Y, Z, Radius;
        }

        private readonly List<Spot> _spots = new List<Spot>();
        private long _next;

        public int Count => _spots.Count;

        /// <summary>Adds a reserved circle; the id takes it away again.</summary>
        public long Add(string owner, double x, double y, double z, double radius)
        {
            if (string.IsNullOrEmpty(owner)) throw new ArgumentException("give your mod's id", nameof(owner));
            if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius), "a reserved spot needs a radius");
            var spot = new Spot { Id = ++_next, Owner = owner, X = x, Y = y, Z = z, Radius = radius };
            _spots.Add(spot);
            return spot.Id;
        }

        public bool Remove(long id) => _spots.RemoveAll(s => s.Id == id) > 0;

        /// <summary>Takes away all of an owner's spots; how many there were.</summary>
        public int RemoveAll(string owner) => _spots.RemoveAll(s => s.Owner == owner);

        public void Clear() => _spots.Clear();

        /// <summary>Whether a boat-local point falls in a reserved spot, with <paramref name="margin"/> metres to spare.</summary>
        public bool IsReserved(double x, double y, double z, double margin = 0)
        {
            foreach (var s in _spots)
            {
                if (Math.Abs(y - s.Y) > DeckHeight)
                    continue;
                double dx = x - s.X, dz = z - s.Z, r = s.Radius + margin;
                if (dx * dx + dz * dz <= r * r)
                    return true;
            }
            return false;
        }
    }
}

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Turning toward a point about the up axis, within a limit (docs/CrewApi.md, Figures and Aiming): the head for a
    /// stage's LookAt, the body for an aim. Plain numbers in a frame where y is up.
    /// </summary>
    public static class TurnToward
    {
        /// <summary>
        /// The signed angle in degrees, about +y, from (fwdX, fwdZ) to (toX, toZ), clamped to ±<paramref name="maxDeg"/>.
        /// Positive turns toward +x from +z (clockwise seen from above, as Unity's yaw). Zero for a point straight above
        /// or a zero forward.
        /// </summary>
        public static float Yaw(float fwdX, float fwdZ, float toX, float toZ, float maxDeg)
        {
            if (fwdX * fwdX + fwdZ * fwdZ < 1e-10f || toX * toX + toZ * toZ < 1e-10f)
                return 0f;
            double angle = Math.Atan2(toX, toZ) - Math.Atan2(fwdX, fwdZ);
            while (angle > Math.PI) angle -= 2 * Math.PI;
            while (angle < -Math.PI) angle += 2 * Math.PI;
            float deg = (float)(angle * 180.0 / Math.PI);
            return Math.Max(-maxDeg, Math.Min(maxDeg, deg));
        }

        /// <summary>Moves <paramref name="current"/> toward <paramref name="target"/> by at most <paramref name="ratePerSecond"/> × dt.</summary>
        public static float Ease(float current, float target, float ratePerSecond, float dt)
        {
            float step = Math.Max(0f, ratePerSecond * dt);
            if (Math.Abs(target - current) <= step)
                return target;
            return current + Math.Sign(target - current) * step;
        }

        /// <summary>True when the angle from the aim to the target is within <paramref name="toleranceDeg"/>.</summary>
        public static bool OnAim(float aimX, float aimY, float aimZ, float toX, float toY, float toZ, float toleranceDeg)
        {
            double a = Math.Sqrt(aimX * aimX + aimY * aimY + aimZ * aimZ), b = Math.Sqrt(toX * toX + toY * toY + toZ * toZ);
            if (a < 1e-6 || b < 1e-6)
                return false;
            double cos = (aimX * toX + aimY * toY + aimZ * toZ) / (a * b);
            cos = Math.Max(-1.0, Math.Min(1.0, cos));
            return Math.Acos(cos) * 180.0 / Math.PI <= toleranceDeg;
        }
    }
}
