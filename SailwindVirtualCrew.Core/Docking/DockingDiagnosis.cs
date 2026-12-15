using System.Linq;

namespace SailwindVirtualCrew.Core.Docking
{
    /// <summary>What kept the crew from docking, as they tell the Captain. Each has lines of its own (<see cref="DockingDiagnosis.LineKey"/>).</summary>
    public enum DockingTrouble
    {
        /// <summary>Nothing in particular to blame.</summary>
        Unknown,

        // ---- nowhere to lie
        /// <summary>No quay with bollards that suit her.</summary>
        NoQuay,
        /// <summary>Other vessels lie where she could.</summary>
        BerthsTaken,
        /// <summary>The quay is too shallow for her at any tide.</summary>
        BerthsShallow,
        /// <summary>The quay has the water for her at high tide, not when she would be there.</summary>
        BerthsDry,
        /// <summary>The same, and where the tide would let her lie there are other vessels.</summary>
        BerthsDryAndTaken,

        // ---- no way to a berth
        /// <summary>Shallows or land all the way across.</summary>
        Shoals,
        /// <summary>Other vessels close the way.</summary>
        VesselsInTheWay,
        /// <summary>There is water all the way, but too narrow for her to be worked through, or no room to swing in to the berth.</summary>
        NoRoom,
        /// <summary>A way in she could sail in a stronger wind.</summary>
        LittleWind,
        /// <summary>Water enough, but no way to sail in with this wind under the Captain's wind and tacking policies, which ask more than she needs.</summary>
        Policies,
        /// <summary>Water enough, but no way to sail in with this wind.</summary>
        Wind,

        // ---- the run in went wrong
        Aground,
        /// <summary>She lost her way short of the berth.</summary>
        Stopped,
        /// <summary>She couldn't be kept on the way in.</summary>
        Astray,
        NoPilot,
        /// <summary>No mooring line was made fast.</summary>
        NoLines,
        /// <summary>The island isn't where it was reckoned to be.</summary>
        NotThere,
    }

    /// <summary>
    /// Why there is no way in to a berth (docs/AutoDocking.md, section 6). Read off the harbour as it was drawn for the planning:
    /// nothing is drawn or searched again.
    /// </summary>
    public static class DockingDiagnosis
    {
        /// <summary>Water beside the hull, metres: what the planner wants on the way, and the least that still lets her through.</summary>
        private const float Comfortable = 2.5f, Squeeze = 0.3f;
        /// <summary>The Captain's policies keep her this much further off the wind than she can sail, degrees: they count.</summary>
        private const float Strict = 5f;

        /// <summary>
        /// Says why planning in this harbour gave <paramref name="refusal"/>. Whether more wind would do is for the caller, who
        /// tries that anyway.
        /// </summary>
        public static DockingTrouble Explain(DockingHarbour harbour, DockingShip ship, DockingWind wind, float fromX, float fromZ,
            float goalX, float goalZ, DockingRefusal refusal)
        {
            if (refusal == DockingRefusal.None) return DockingTrouble.Unknown;
            var planner = new DockingPlanner(harbour, ship, wind);
            planner.FindBerths(goalX, goalZ, DockingPlanner.MostExtraWalk);
            if (planner.Berths.Count == 0) return planner.WhyNoBerth();

            var ends = planner.Berths.Select(b => new[] { b.ArriveX, b.ArriveZ }).ToList();
            if (harbour.Joins(fromX, fromZ, ends, ship.HalfBeam + Comfortable))
                // There is water enough all the way, so it is the wind that keeps her from sailing it.
                return wind.Limit > ship.CloseHauled + Strict || ship.CanTack && !wind.MayTack ? DockingTrouble.Policies : DockingTrouble.Wind;
            if (harbour.Joins(fromX, fromZ, ends, ship.HalfBeam + Squeeze)) return DockingTrouble.NoRoom;
            return harbour.Vessels.Count > 0 && harbour.Joins(fromX, fromZ, ends, ship.HalfBeam + Squeeze, throughVessels: true)
                ? DockingTrouble.VesselsInTheWay : DockingTrouble.Shoals;
        }

        /// <summary>What went wrong on the run in, by how the helm gave up.</summary>
        public static DockingTrouble Of(DockingFailure failure)
        {
            switch (failure)
            {
                case DockingFailure.None: return DockingTrouble.Unknown;
                case DockingFailure.Aground: return DockingTrouble.Aground;
                case DockingFailure.StoppedShort:
                case DockingFailure.NoHeadway: return DockingTrouble.Stopped;
                default: return DockingTrouble.Astray;
            }
        }

        /// <summary>The section of the lines files the crew tell the Captain from.</summary>
        public static string LineKey(DockingTrouble trouble)
        {
            const string key = "fo.dock.fail";
            switch (trouble)
            {
                case DockingTrouble.NoQuay: return key + ".no_quay";
                case DockingTrouble.BerthsTaken: return key + ".taken";
                case DockingTrouble.BerthsShallow: return key + ".shallow";
                case DockingTrouble.BerthsDry: return key + ".low_water";
                case DockingTrouble.BerthsDryAndTaken: return key + ".low_water_taken";
                case DockingTrouble.Shoals: return key + ".shoals";
                case DockingTrouble.VesselsInTheWay: return key + ".vessels";
                case DockingTrouble.NoRoom: return key + ".no_room";
                case DockingTrouble.LittleWind: return key + ".little_wind";
                case DockingTrouble.Policies: return key + ".policies";
                case DockingTrouble.Wind: return key + ".wind";
                case DockingTrouble.Aground: return key + ".aground";
                case DockingTrouble.Stopped: return key + ".stopped";
                case DockingTrouble.Astray: return key + ".astray";
                case DockingTrouble.NoPilot: return key + ".no_pilot";
                case DockingTrouble.NoLines: return key + ".no_lines";
                case DockingTrouble.NotThere: return key + ".not_there";
                default: return key;
            }
        }

        /// <summary>The same for a notice, when there is nobody to say it.</summary>
        public static string Notice(DockingTrouble trouble)
        {
            switch (trouble)
            {
                case DockingTrouble.NoQuay: return "There is no quay here that suits the ship.";
                case DockingTrouble.BerthsTaken: return "Other vessels have taken the berths.";
                case DockingTrouble.BerthsShallow: return "The water at the quay is too shallow for the ship.";
                case DockingTrouble.BerthsDry: return "The quay is too shallow for the ship on this tide.";
                case DockingTrouble.BerthsDryAndTaken: return "The quay is too shallow for the ship on this tide, and other vessels have the deeper berths.";
                case DockingTrouble.Shoals: return "Shallows bar the way to the berths.";
                case DockingTrouble.VesselsInTheWay: return "Other vessels bar the way to the berths.";
                case DockingTrouble.NoRoom: return "There isn't room to work the ship in to a berth.";
                case DockingTrouble.LittleWind: return "There is too little wind to sail in to a berth.";
                case DockingTrouble.Policies: return "The crew can't sail in to a berth with this wind under your wind and tacking policies.";
                case DockingTrouble.Wind: return "The crew can't sail in to a berth with the wind from here.";
                case DockingTrouble.Aground: return "The ship has run aground on the way in.";
                case DockingTrouble.Stopped: return "The ship has stopped short of the berth.";
                case DockingTrouble.Astray: return "The crew couldn't keep the ship on the way in.";
                case DockingTrouble.NoPilot: return "There is nobody at the helm to dock the ship.";
                case DockingTrouble.NoLines: return "The crew couldn't make a mooring line fast.";
                case DockingTrouble.NotThere: return "The island isn't where it was reckoned to be.";
                default: return "The crew can't figure out how to get into port.";
            }
        }
    }
}
