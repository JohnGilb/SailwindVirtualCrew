using System;
using System.Linq;
using System.Threading.Tasks;
using SailwindVirtualCrew.Core;
using SailwindVirtualCrew.Core.Docking;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The flagship measured against her own figures, once a second, so that frozen followers are given what she gets beyond
    /// them (<see cref="FlagshipGauge"/>). Her figures are the ones kept for her as one of the flotilla, else worked out afresh.
    /// </summary>
    internal static class FlagshipFigures
    {
        private static readonly FlagshipGauge Gauge = new FlagshipGauge();
        private static SpeedTable Table = new SpeedTable();
        private static Transform _of;
        private static Task<float[][]> _working;

        /// <summary>For a frozen ship following the flagship: 1 or more.</summary>
        internal static float Boost => Gauge.Boost;

        internal static void Update(FlotillaSea.Contact flagship, float passed, bool measurable)
        {
            if (flagship == null || !flagship.Root)
            {
                Gauge.Update(0f, 0f, passed);
                return;
            }
            if (flagship.Root != _of)
                Take(flagship);
            TakeWorked();
            float expected = 0f;
            if (measurable && Table.Known)
            {
                Vector3 wind = Wind.currentWind;
                float from = RemoteCourse.Compass(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg);
                expected = Table.Expected(RemoteCourse.Delta(flagship.Ship.Heading, from), wind.magnitude);
            }
            float was = Gauge.Boost;
            Gauge.Update(flagship.Ship.Speed, expected, passed);
            if (Mathf.Round(Gauge.Boost * 20f) != Mathf.Round(was * 20f))
                CrewDebugLog.Debug("Flotilla", "The flagship makes " + flagship.Ship.Speed.ToString("F1") + " m/s against " + expected.ToString("F1")
                    + " by her figures: followers out of sight sail at " + Gauge.Boost.ToString("F2") + " of theirs.");
        }

        internal static void Reset()
        {
            Gauge.Reset();
            Table = new SpeedTable();
            _of = null;
            _working = null;
        }

        // Her figures as one of the flotilla, if she has been; else read off her now, all sail set, on another thread.
        private static void Take(FlotillaSea.Contact flagship)
        {
            _of = flagship.Root;
            _working = null;
            Gauge.Reset();
            Table = new SpeedTable();
            if (flagship.Key != null && VirtualCrewManager.Instance.Vessels.All.TryGetValue(flagship.Key, out var record)
                && record?.flotillaState?.speeds != null)
            {
                Table.Load(record.flotillaState.speeds, record.flotillaState.speedFactor);
                if (Table.Known)
                    return;
            }
            try
            {
                var sails = flagship.Root.GetComponentsInChildren<Sail>(true).ToList();
                var model = ShipReader.Read(new CrewBoatContext { TopBoat = flagship.Root }, out string why, sails);
                if (model == null)
                    CrewDebugLog.Info("Flotilla", "The flagship's speeds can't be worked out: " + why + ".");
                else
                    _working = Task.Run(() =>
                    {
                        var ship = new DockingShip();
                        ShipFigures.Work(model, 8f, ship);
                        return ship.Speeds;
                    });
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Flotilla", "The flagship's speeds can't be worked out: " + e.Message);
            }
        }

        private static void TakeWorked()
        {
            if (_working == null || !_working.IsCompleted)
                return;
            if (_working.Status == TaskStatus.RanToCompletion)
                Table.Set(_working.Result);
            else
                CrewDebugLog.Warn("Flotilla", "The flagship's speeds can't be worked out: " + _working.Exception?.GetBaseException().Message);
            _working = null;
        }
    }
}
