using System;
using System.Collections.Generic;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>What keeps the crew from taking her out, as they tell the Captain. Each has lines of its own (<see cref="DepartureDiagnosis.LineKey"/>).</summary>
    public enum DepartureTrouble
    {
        /// <summary>Nothing in particular to blame.</summary>
        Unknown,

        // ---- before the lines are off: she stays tied up
        /// <summary>She points into the wind, and can't be swung far enough out of it.</summary>
        HeadToWind,
        /// <summary>Too little water under her where she lies.</summary>
        Shallow,
        /// <summary>Other vessels or the quay leave her no room to get under way.</summary>
        HemmedIn,
        LittleWind,
        /// <summary>A way out she could sail but for the Captain's wind and tacking policies.</summary>
        Policies,
        /// <summary>She could get under way, but there is no way to open water with this wind.</summary>
        NoWayOut,
        /// <summary>Sail couldn't be set.</summary>
        NoSail,
        /// <summary>A mooring line wasn't cast off.</summary>
        LinesFast,

        // ---- on the way out
        NoPilot,
        Aground,
        /// <summary>She wouldn't gather way, or lost it.</summary>
        Stopped,
        /// <summary>She couldn't be kept on the way out.</summary>
        Astray,
    }

    /// <summary>Why there is no way out of harbour (docs/Departure.md), and the words for it.</summary>
    public static class DepartureDiagnosis
    {
        /// <summary>The wind a ship gets under way in without trouble, m/s.</summary>
        private const float FairWind = 7f;

        /// <summary>
        /// Says why planning from <paramref name="starts"/> gave <paramref name="refusal"/>, by planning again as if the wind were
        /// stronger and as if the Captain had no policies.
        /// </summary>
        public static DepartureTrouble Explain(DockingHarbour harbour, DockingShip ship, ShipModel model, DockingWind wind,
            IReadOnlyList<DepartureStart> starts, DepartureRefusal refusal)
        {
            if (refusal == DepartureRefusal.None) return DepartureTrouble.Unknown;
            if (starts.Count == 0) return DepartureTrouble.HemmedIn;
            if (refusal == DepartureRefusal.NoRoom)
            {
                // Nowhere she may begin: only water is wanting, unless the town or another vessel is in the way.
                foreach (var s in starts)
                    if (!float.IsPositiveInfinity(harbour.SeaNeeded(s.X, s.Z, s.Heading * (float)(Math.PI / 180), 0f, out bool vessel)) && !vessel)
                        return DepartureTrouble.Shallow;
                return DepartureTrouble.HemmedIn;
            }
            var free = DockingWind.Under(ship, wind.From, wind.Speed, 0, 0, !ship.CanTack);
            if ((free.Limit < wind.Limit - 1f || free.MayTack && !wind.MayTack) && DeparturePlanner.Plan(harbour, ship, model, free, starts, out _) != null)
                return DepartureTrouble.Policies;
            if (refusal == DepartureRefusal.HeadToWind) return DepartureTrouble.HeadToWind;
            var stronger = wind;
            stronger.Speed = FairWind;
            if (wind.Speed < FairWind * 0.75f && DeparturePlanner.Plan(harbour, ship, model, stronger, starts, out _) != null)
                return DepartureTrouble.LittleWind;
            return refusal == DepartureRefusal.NoOpening ? DepartureTrouble.HemmedIn : DepartureTrouble.NoWayOut;
        }

        /// <summary>What went wrong on the way out, by how the helm gave up.</summary>
        public static DepartureTrouble Of(DockingFailure failure)
        {
            switch (failure)
            {
                case DockingFailure.None: return DepartureTrouble.Unknown;
                case DockingFailure.Aground: return DepartureTrouble.Aground;
                case DockingFailure.StoppedShort:
                case DockingFailure.NoHeadway: return DepartureTrouble.Stopped;
                default: return DepartureTrouble.Astray;
            }
        }

        /// <summary>The section of the lines files the crew tell the Captain from.</summary>
        public static string LineKey(DepartureTrouble trouble)
        {
            const string key = "fo.depart.fail";
            switch (trouble)
            {
                case DepartureTrouble.HeadToWind: return key + ".head_to_wind";
                case DepartureTrouble.Shallow: return key + ".shallow";
                case DepartureTrouble.HemmedIn: return key + ".hemmed_in";
                case DepartureTrouble.LittleWind: return key + ".little_wind";
                case DepartureTrouble.Policies: return key + ".policies";
                case DepartureTrouble.NoWayOut: return key + ".no_way";
                case DepartureTrouble.NoSail: return key + ".no_sail";
                case DepartureTrouble.LinesFast: return key + ".lines";
                case DepartureTrouble.NoPilot: return key + ".no_pilot";
                case DepartureTrouble.Aground: return key + ".aground";
                case DepartureTrouble.Stopped: return key + ".stopped";
                case DepartureTrouble.Astray: return key + ".astray";
                default: return key;
            }
        }

        /// <summary>The same for a notice, when there is nobody to say it.</summary>
        public static string Notice(DepartureTrouble trouble)
        {
            switch (trouble)
            {
                case DepartureTrouble.HeadToWind: return "The ship points into the wind, and there is no room to swing her out of it.";
                case DepartureTrouble.Shallow: return "There is too little water under the ship on this tide.";
                case DepartureTrouble.HemmedIn: return "There is no room to get the ship under way from here.";
                case DepartureTrouble.LittleWind: return "There is too little wind to sail out of here.";
                case DepartureTrouble.Policies: return "The crew can't sail out of here with this wind under your wind and tacking policies.";
                case DepartureTrouble.NoWayOut: return "There is no way out to open water that the ship can sail in this wind.";
                case DepartureTrouble.NoSail: return "The sails couldn't be set.";
                case DepartureTrouble.LinesFast: return "A mooring line couldn't be cast off.";
                case DepartureTrouble.NoPilot: return "There is nobody at the helm to take the ship out.";
                case DepartureTrouble.Aground: return "The ship has run aground on the way out.";
                case DepartureTrouble.Stopped: return "The ship won't gather way.";
                case DepartureTrouble.Astray: return "The crew couldn't keep the ship on the way out.";
                default: return "The crew can't take the ship out of here.";
            }
        }
    }
}
