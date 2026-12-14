namespace SailwindVirtualCrew.Core
{
    // Events published by the mod. Plain data: ids and names, no game types. Each says what already happened.
    // Task events (created, assigned, transitioned, finished) arrive with the task contract in step 4.

    /// <summary>A command started; every state change it makes follows in the trace until its scope ends.</summary>
    public sealed class CommandIssued : ICrewEvent
    {
        public long CommandId;
        public long ParentId;
        public CommandSource Source;
        public string Name;
        public string Detail;
        public override string ToString() => Name + (Detail != null ? " " + Detail : "") + " [" + Source + "]";
    }

    /// <summary>A command could not be carried out; nothing changed.</summary>
    public sealed class CommandRejected : ICrewEvent
    {
        public long CommandId;
        public CommandSource Source;
        public string Name;
        public string Reason;
        public override string ToString() => Name + " rejected: " + Reason + " [" + Source + "]";
    }

    public sealed class CrewHired : ICrewEvent
    {
        public string CrewId;
        public string Name;
        public string Role;
        public override string ToString() => Name + " (" + Role + ") hired";
    }

    public sealed class CrewFired : ICrewEvent
    {
        public string CrewId;
        public string Name;
        public string Role;
        public override string ToString() => Name + " (" + Role + ") fired";
    }

    /// <summary>A crewman took or left a standing post (pilot at the helm, lookout on watch).</summary>
    public sealed class PostChanged : ICrewEvent
    {
        public string Post;     // "pilot", "lookout"
        public string CrewId;   // null when the post was vacated
        public string Name;
        public override string ToString() => Post + ": " + (Name ?? "vacant");
    }

    /// <summary>A trade good the crew has a share in (bought while they were aboard) was sold.</summary>
    public sealed class CargoSold : ICrewEvent
    {
        public int InstanceId;
        public int Profit;          // sale price less the purchase price converted to the sale currency; may be negative
        public int Currency;
        public int SharePaid;       // what the crew were paid, all together
        public string BoughtAt;     // null when unknown (bought before ports were recorded)
        public string SoldAt;
        public override string ToString() => "cargo " + InstanceId + " sold at " + (SoldAt ?? "?") + " (bought at " + (BoughtAt ?? "?") + "), profit " + Profit + ", shares " + SharePaid;
    }

    /// <summary>The pilot reached the destination the autopilot was steering for, and now holds the last course.</summary>
    public sealed class AutopilotArrived : ICrewEvent
    {
        public string Destination;
        public bool LookoutMark;    // it was the land the lookout was tracking, not a plotted island
        public override string ToString() => "autopilot arrived near " + Destination + (LookoutMark ? " (the lookout's mark)" : "");
    }

    /// <summary>
    /// The autopilot changed course by itself: steering for a destination (a new fix, or the wind), or holding a heading
    /// under the Pilot's Wind Response policy (Destination null).
    /// </summary>
    public sealed class AutopilotRerouted : ICrewEvent
    {
        public string Destination;
        public double From;         // compass headings, degrees
        public double To;
        public string Reason;       // "wind" (beating: the island is upwind), "tack" (changing tack, bow through the wind),
                                    // "wear" (changing tack the long way: running off first), "course" (a new fix or sighting),
                                    // "headed" (Wind Response: bearing off a heading the wind has come round onto),
                                    // "freed" (Wind Response: back on the ordered heading)
        public override string ToString() => "autopilot reroute" + (Destination != null ? " to " + Destination : "") + ": " + From.ToString("0") + " -> " + To.ToString("0") + " (" + Reason + ")";
    }

    /// <summary>The autopilot's order changed (heading, wind angle, destination, engaged or not).</summary>
    /// <summary>
    /// The navigator finished a reading (or couldn't take one). Method is the tool's name; Reason when it failed:
    /// "rain", "storm", "weather" (can't see) or "time" (missed its window). Island when the reading plotted one.
    /// </summary>
    public sealed class NavigationReading : ICrewEvent
    {
        public string CrewId;
        public string Method;
        public bool Failed;
        public string Reason;
        public bool HasLatitude, HasLongitude;
        public double Latitude, Longitude;
        public string Island;
        /// <summary>A chip log reading: the speed in knots as the navigator read it.</summary>
        public bool HasSpeed;
        public double Knots;
        public override string ToString() =>
            "navigation " + Method + (Failed ? " failed (" + Reason + ")" : (HasSpeed ? " " + Knots.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " kn" : "") + (HasLatitude ? " lat " + Latitude.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "")
                + (HasLongitude ? " lon " + Longitude.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "") + (Island != null ? " at " + Island : ""));
    }

    public sealed class AutopilotOrderChanged : ICrewEvent
    {
        public string Mode;         // "none", "heading", "wind", "destination"
        public double Value;        // compass heading, or apparent wind angle off the bow (negative: port), in degrees
        public string Destination;  // destination name in "destination" mode
        public bool Engaged;
        public string Manoeuvre;    // "tack" or "wear" while she is being brought round to the order that way, else null
        public string Cause;        // why it let go, when not engaged: "player_wheel" (the Captain took the wheel), "shipyard" (the boat went into a shipyard), else null
        public override string ToString() =>
            Mode == "destination" ? "autopilot -> " + Destination + (Engaged ? " (engaged)" : "")
            : Mode == "none" ? "autopilot: no order" + (Engaged ? " (engaged)" : "")
            : "autopilot " + Mode + " " + Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + (Engaged ? " (engaged)" : "");
    }
}
