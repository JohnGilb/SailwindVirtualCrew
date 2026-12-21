using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// Which sails to make for the way out: those that drive her on the course she will sail once she has way on, and those
    /// that help get her going without holding her back afterwards. A sail that only drags on the course (a square yard
    /// close-hauled) or adds next to nothing stays furled. Pure arithmetic.
    /// </summary>
    public static class DepartureSails
    {
        /// <summary>A sail must make this share of all the sails' drive to be worth setting.</summary>
        public const float Least = 0.03f;
        private const float Rad = (float)(Math.PI / 180), Bucket = 5f;

        public sealed class Choice
        {
            public bool[] Keep;
            /// <summary>Each sail's forward push (N) on the way out, averaged by distance, and from a standing start in the opening.</summary>
            public float[] OnCourse, Opening;
        }

        /// <param name="model">The ship with every candidate sail set (<see cref="ShipModel.Sails"/>): for her speed on the course.</param>
        /// <param name="sails">Each candidate sail's push at full hoist, trimmed its best.</param>
        public static Choice Choose(ShipModel model, IList<SailPush> sails, DepartureRoute route)
        {
            int n = sails.Count;
            var c = new Choice { Keep = new bool[n], OnCourse = new float[n], Opening = new float[n] };
            if (n == 0) return c;
            var wind = route.Wind;

            // The course: each stretch after the opening by its length, headings to the nearest few degrees.
            var legs = new Dictionary<int, float>();
            var points = route.Points;
            for (int k = Math.Max(1, route.OpeningPoints); k < points.Count; k++)
            {
                if (points[k].Tack) continue;
                float dx = points[k].X - points[k - 1].X, dz = points[k].Z - points[k - 1].Z;
                Add(legs, points[k].Heading, (float)Math.Sqrt(dx * dx + dz * dz));
            }
            if (legs.Count == 0 && points.Count > 0) Add(legs, points[points.Count - 1].Heading, 1f);
            float run = 0f;
            foreach (var leg in legs)
            {
                float heading = leg.Key * Bucket;
                float speed = model.Settled(wind.From - heading, wind.Speed, out _);
                Apparent(wind.From, wind.Speed, heading, speed, out float angle, out float apparent);
                for (int i = 0; i < n; i++)
                {
                    sails[i].At(angle, apparent, out float forward, out _, out _);
                    c.OnCourse[i] += forward * leg.Value;
                }
                run += leg.Value;
            }
            if (run > 0f) for (int i = 0; i < n; i++) c.OnCourse[i] /= run;

            // The opening: dead in the water, so the true wind, on each heading ordered for as long as it is held.
            var orders = route.Opening;
            float held = 0f;
            for (int k = 0; k < orders.Count; k++)
            {
                float until = k + 1 < orders.Count ? orders[k + 1].At : Math.Max(orders[k].At + 1f, route.OpeningSeconds);
                float span = Math.Max(0.1f, until - orders[k].At);
                Apparent(wind.From, wind.Speed, orders[k].Heading, 0f, out float angle, out float apparent);
                for (int i = 0; i < n; i++)
                {
                    sails[i].At(angle, apparent, out float forward, out _, out _);
                    c.Opening[i] += forward * span;
                }
                held += span;
            }
            if (held > 0f) for (int i = 0; i < n; i++) c.Opening[i] /= held;

            float course = 0f, opening = 0f;
            for (int i = 0; i < n; i++)
            {
                course += Math.Max(0f, c.OnCourse[i]);
                opening += Math.Max(0f, c.Opening[i]);
            }
            int best = -1;
            for (int i = 0; i < n; i++)
            {
                c.Keep[i] = c.OnCourse[i] > Least * course || c.OnCourse[i] >= 0f && c.Opening[i] > Least * opening;
                if (best < 0 || c.OnCourse[i] + c.Opening[i] > c.OnCourse[best] + c.Opening[best]) best = i;
            }
            // Something has to go up, or she goes nowhere.
            if (Array.IndexOf(c.Keep, true) < 0) c.Keep[best] = true;
            return c;
        }

        private static void Add(Dictionary<int, float> legs, float heading, float weight)
        {
            float h = heading % 360f;
            if (h < 0f) h += 360f;
            int key = (int)Math.Round(h / Bucket) % (int)(360f / Bucket);
            legs.TryGetValue(key, out float was);
            legs[key] = was + weight;
        }

        /// <summary>The wind over the deck, degrees off the bow (+ to starboard) and m/s, as <see cref="ShipModel"/> has it.</summary>
        public static void Apparent(float windFrom, float windSpeed, float heading, float ahead, out float angle, out float speed)
        {
            float to = (windFrom + 180f - heading) * Rad;
            float wz = windSpeed * (float)Math.Cos(to) - ahead, wx = windSpeed * (float)Math.Sin(to);
            speed = (float)Math.Sqrt(wx * wx + wz * wz);
            angle = (float)Math.Atan2(-wx, -wz) / Rad;
        }
    }
}
