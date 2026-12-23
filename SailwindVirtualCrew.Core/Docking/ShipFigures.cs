using System;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>
    /// Works the docking figures (<see cref="DockingShip"/>) out of a <see cref="ShipModel"/>: it sails, turns, tacks and coasts
    /// the model as the docking rules will the ship. Takes some tens of milliseconds; safe on a worker thread.
    /// </summary>
    public static class ShipFigures
    {
        private const float Dt = 0.05f, Rad = (float)(Math.PI / 180);
        /// <summary>A route's turns are drawn this much wider than she turns at the pilot's hand, and no tighter than the least.</summary>
        private const float Wider = 1.9f, LeastTurn = 30f, LeastTack = 15f, WidestTurn = 200f;
        private const float ClosestEver = 40f, WidestClose = 75f, OffTheEdge = 5f;
        /// <summary>
        /// The model tacks better than the ships do: its sails don't fly aback and are trimmed at once. The large dhow took 70 m
        /// against its 60 and went down to 0.97 m/s against 1.47, the junk to 0.22 against 0.98, and the brig missed stays where
        /// the model came through at 0.58 after 80 s. So a tack counts only if it goes well here, and is reckoned slower and wider.
        /// </summary>
        private const float SlowestTack = 0.8f, LongestTack = 60f, TackSlower = 0.7f, TackWider = 1.15f;

        /// <summary>Fills in the sailing figures of <paramref name="ship"/> for this wind; her hull stays as measured.</summary>
        public static void Work(ShipModel model, float windSpeed, DockingShip ship)
        {
            float wind = Math.Max(2f, Math.Min(20f, windSpeed));
            var speeds = new float[DockingShip.Winds.Length][];
            for (int w = 0; w < speeds.Length; w++)
            {
                speeds[w] = new float[DockingShip.Angles.Length];
                for (int a = 0; w > 0 && a < speeds[w].Length; a++)
                    speeds[w][a] = Speed(model, DockingShip.Angles[a], DockingShip.Winds[w]);
            }
            ship.Speeds = speeds;

            // The closest course worth sailing is the one that makes the most to windward. (Not a share of her speed with the wind
            // abeam: a ship seen to go faster there would be thought to point worse.)
            ship.CloseHauled = WidestClose;
            float most = 0f;
            for (float a = ClosestEver; a < WidestClose; a += 5f)
            {
                float made = Speed(model, a, wind) * (float)Math.Cos(a * Rad);
                if (made <= most) continue;
                most = made;
                ship.CloseHauled = a + OffTheEdge;
            }

            float radius = TurnRadius(model);
            ship.TurnRadius = Math.Min(WidestTurn, Math.Max(LeastTurn, Wider * radius));
            Coasting(model, ship);
            Tack(model, wind, radius, ship);
        }

        // The worse of the two tacks, as a lopsided rig is better on one; none where the rudder can't hold her on the course.
        private static float Speed(ShipModel model, float offWind, float windSpeed)
        {
            float least = float.MaxValue;
            foreach (float side in new[] { offWind, -offWind })
            {
                float v = model.Settled(side, windSpeed, out float rudder);
                least = Math.Min(least, Math.Abs(rudder) >= 0.95f * model.MostRudder ? 0f : v);
            }
            return least;
        }

        /// <summary>Radius of a quarter turn at the pilot's hand, coasting in no wind: the rudder's bite goes with her speed, so it fits any.</summary>
        private static float TurnRadius(ShipModel model)
        {
            var s = new ShipModel.State { Ahead = 3f };
            while (s.Heading < 80f && s.Run < 1000f && s.Ahead > 0.2f)
            {
                model.Pilot(ref s, 90f, Dt);
                model.Step(ref s, Dt, 0f, 0f, model.Furled);
            }
            return s.Heading < 10f ? WidestTurn : s.Run / (s.Heading * Rad);
        }

        /// <summary>The way she loses for each metre, sails struck.</summary>
        private static void Coasting(ShipModel model, DockingShip ship)
        {
            // Straight, without wind: from 3 m/s down to 1.
            var s = new ShipModel.State { Ahead = 3f };
            while (s.Ahead > 1f && s.Run < 2000f) model.Step(ref s, Dt, 0f, 0f, model.Furled, true);
            ship.Drag = (float)Math.Log(3f / Math.Max(0.1f, s.Ahead)) / Math.Max(1f, s.Run);

            // Turning at the route's radius: what more a quarter turn costs, for each degree.
            float run = ship.TurnRadius * 90f * Rad;
            s = new ShipModel.State { Ahead = 2f };
            while (s.Run < run && s.Ahead > 0.2f)
            {
                model.Pilot(ref s, Math.Min(90f, s.Run / ship.TurnRadius / Rad + 5f), Dt);
                model.Step(ref s, Dt, 0f, 0f, model.Furled);
            }
            ship.TurnDrag = Math.Max(0.001f, ((float)Math.Log(2f / Math.Max(0.1f, s.Ahead)) - ship.Drag * s.Run) / 90f);

            // The wind from ahead, 8 m/s, at the speed she comes in with: how much more it slows her in a second.
            var head = new ShipModel.State { Ahead = 1.5f };
            var calm = head;
            for (int i = 0; i < 40; i++)
            {
                model.Step(ref head, Dt, 0f, 8f, model.Furled, true);
                model.Step(ref calm, Dt, 0f, 0f, model.Furled, true);
            }
            ship.WindDrag = Math.Max(0f, (calm.Ahead - head.Ahead) / (40 * Dt));
        }

        private static void Tack(ShipModel model, float wind, float radius, DockingShip ship)
        {
            ship.CanTack = true;
            ship.TackSpeed = float.MaxValue;
            ship.TackRadius = LeastTack;
            foreach (float side in new[] { 1f, -1f })
            {
                // The wind blows from 0; she goes from one close course through it to the other.
                float from = -side * ship.CloseHauled, to = -from;
                var s = new ShipModel.State { Heading = from, Ahead = model.Settled(-from, wind, out _) };
                float time = 0;
                while (Math.Abs(DockingHelm.Delta(s.Heading, to)) > 10f && time < LongestTack && s.Ahead > SlowestTack)
                {
                    model.Pilot(ref s, to, Dt);
                    model.Step(ref s, Dt, 0f, wind, model.Sails);
                    time += Dt;
                }
                if (Math.Abs(DockingHelm.Delta(s.Heading, to)) > 10f)
                {
                    ship.CanTack = false;
                    ship.TackSpeed = 1f;
                    ship.TackRadius = Math.Max(LeastTack, radius);
                    return;
                }
                ship.TackSpeed = Math.Min(ship.TackSpeed, TackSlower * s.Run / Math.Max(1f, time));
                ship.TackRadius = Math.Max(ship.TackRadius, TackWider * s.Run / ((2 * ship.CloseHauled - 10f) * Rad));
            }
        }
    }
}
