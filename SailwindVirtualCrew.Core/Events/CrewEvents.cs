using System.Collections.Generic;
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

    /// <summary>A crewman began or ended a downtime activity (docs/CrewApi.md, Downtime).</summary>
    public sealed class DowntimeChanged : ICrewEvent
    {
        public string CrewId;
        public string ActivityId;
        public string PlaceKey;  // the place taken, or null (the deck; always null when ended)
        public string How;       // began, ended
        public string Why;       // rolled, forced, finished, called, placelost, held, failed
        public override string ToString() => CrewId + " " + How + " " + ActivityId + (PlaceKey != null ? " at " + PlaceKey : "") + " (" + Why + ")";
    }

    /// <summary>A crewman's figure was built, remade, re-dressed or removed (docs/CrewApi.md, Figures).</summary>
    public sealed class FigureChanged : ICrewEvent
    {
        public string CrewId;
        public string How;      // built, remade, redressed, removed
        public override string ToString() => CrewId + " figure " + How;
    }

    /// <summary>A crewman was knocked down, or got up again (docs/CrewApi.md, Crew being hit).</summary>
    public sealed class KnockDownChanged : ICrewEvent
    {
        public string CrewId;
        public bool Down;
        public string Reason;   // the mod's, when he went down
        public override string ToString() => CrewId + (Down ? " knocked down" : " up again") + (Reason != null ? " (" + Reason + ")" : "");
    }

    /// <summary>The ship's alert level changed (docs/CrewApi.md, Alerts): raised, cleared, expired or stood down.</summary>
    public sealed class AlertChanged : ICrewEvent
    {
        public string AlertId;   // the alert that caused the change ("vc.allhands", "dw.battle")
        public string RaisedBy;  // the mod or "vc"
        public int From;         // Api.AlertLevel values
        public int To;
        public string Reason;    // the alert's text; why it ended when it ended
        public string How;       // raised, renewed, cleared, expired, stood down
        public override string ToString() => AlertId + " " + How + ": " + From + " -> " + To + (Reason != null ? " (" + Reason + ")" : "");
    }

    /// <summary>A ship control was held or let go (docs/CrewApi.md, Control holds).</summary>
    public sealed class ControlChanged : ICrewEvent
    {
        public int Kind;         // Api.ControlKind values
        public string KeyId;     // the sail's identifier for a sail
        public string HolderId;  // "dw.shot_away"
        public string ModId;
        public int Strength;     // Api.HoldStrength values
        public string Reason;
        public string How;       // taken, renewed, released, lapsed
        public override string ToString() => (KeyId ?? ((Api.ControlKind)Kind).ToString()) + " " + How + " by " + HolderId + " (" + (Api.HoldStrength)Strength + ")";
    }

    /// <summary>An operation started, changed stage or ended (docs/CrewApi.md, First officer: operations).</summary>
    public sealed class OperationChanged : ICrewEvent
    {
        public string OperationId;   // "dw.clear_for_action"
        public string Label;
        public string Stage;
        public int Status;           // Api.OperationStatus values
        public string Outcome;
        public string How;           // started, stage, finished, failed, stopped
        public override string ToString() => OperationId + " " + How + (Stage != null ? " (" + Stage + ")" : "") + (Outcome != null ? ": " + Outcome : "");
    }

    /// <summary>The lookout sighted, made out or lost sight of something a mod watches for (docs/CrewApi.md, Lookout: sighting sources).</summary>
    public sealed class SightingChanged : ICrewEvent
    {
        public string SightingKind;  // "dw.pirate"
        public string Key;
        public string Thing;         // what the lookout calls it now
        public bool Identified;
        public double Bearing, Distance;
        public string How;           // sighted, identified, lost
        public override string ToString() => SightingKind + " " + Key + " " + How + ": " + Thing + " " + System.Math.Round(Bearing) + "° " + System.Math.Round(Distance) + " m";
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
        public string DestinationKey; // its island key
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
        public string DestinationKey; // its island key, with Destination
        public double From;         // compass headings, degrees
        public double To;
        public string Reason;       // "wind" (beating: the island is upwind), "tack" (changing tack, bow through the wind),
                                    // "wear" (changing tack the long way: running off first), "course" (a new fix or sighting),
                                    // "land" (keeping clear of charted land on the way),
                                    // "headed" (Wind Response: bearing off a heading the wind has come round onto),
                                    // "freed" (Wind Response: back on the ordered heading)
        public bool PatienceOver;   // with "headed": the wind hasn't changed; the pilot has held the Captain's order near it long enough
        public override string ToString() => "autopilot reroute" + (Destination != null ? " to " + Destination : "") + ": " + From.ToString("0") + " -> " + To.ToString("0") + " (" + Reason + ")";
    }

    /// <summary>The autopilot's order changed (heading, wind angle, destination, engaged or not).</summary>
    /// <summary>
    /// The navigator finished a reading (or couldn't take one). Method is the tool's name; Reason when it failed:
    /// "rain", "storm", "weather" (can't see), "time" (missed its window) or "nothing" (a mod's, with nothing to measure). Island when the reading plotted one.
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
        /// <summary>The plotted island's key (LookoutVisibility.GetIslandKey), with <see cref="Island"/>.</summary>
        public string IslandKey;
        /// <summary>When it was taken: game hours (day * 24 + hour).</summary>
        public double Hours;
        /// <summary>A fix: how far it may be off, degrees on either axis (NavigationRules.FixErrorDegrees); else 0.</summary>
        public double ErrorDegrees;
        /// <summary>A chip log reading: the speed in knots as the navigator read it.</summary>
        public bool HasSpeed;
        public double Knots;
        /// <summary>The instrument (<see cref="Core.Instrument.Id"/> and Label).</summary>
        public string InstrumentId, InstrumentName;
        /// <summary>A fix: its sight session's name, what that comes to so far, and every reading in it, oldest first.</summary>
        public string Session;
        public bool SessionHasLatitude, SessionHasLongitude;
        public Api.SightShape SessionShape;
        /// <summary>What a mod's instrument measured, by name; else null.</summary>
        public string Measured;
        public double SessionLatitude, SessionLongitude, SessionErrorDegrees;
        public List<SightReadingSaveData> SessionReadings;
        public override string ToString() =>
            "navigation " + Method + (Failed ? " failed (" + Reason + ")" : (HasSpeed ? " " + Knots.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " kn" : "") + (HasLatitude ? " lat " + Latitude.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "")
                + (HasLongitude ? " lon " + Longitude.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "") + (Island != null ? " at " + Island : ""));
    }

    public sealed class AutopilotOrderChanged : ICrewEvent
    {
        public string Mode;         // "none", "heading", "wind", "destination", "departure" (the crew are taking her out of harbour)
        public double Value;        // compass heading, or apparent wind angle off the bow (negative: port), in degrees
        public string Destination;  // destination name in "destination" mode
        public string DestinationKey; // its island key, with Destination
        public bool Engaged;
        public string Manoeuvre;    // "tack" or "wear" while she is being brought round to the order that way, else null
        public string Cause;        // why it let go, when not engaged: "player_wheel" (the Captain took the wheel), "shipyard" (the boat went into a shipyard), else null
        public string CloseToWind;  // the Captain has just ordered her closer to the wind than the Wind Response policy: "hold", or "tack" or "wear" when she comes round to it; else null
        public double PointsCloser; // with CloseToWind: points nearer the wind than she was steered, to the half; 0 or less when not nearer
        public override string ToString() =>
            Mode == "destination" ? "autopilot -> " + Destination + (Engaged ? " (engaged)" : "")
            : Mode == "departure" ? "autopilot: leaving harbour" + (Engaged ? " (engaged)" : "")
            : Mode == "none" ? "autopilot: no order" + (Engaged ? " (engaged)" : "")
            : "autopilot " + Mode + " " + Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + (Engaged ? " (engaged)" : "");
    }

    /// <summary>
    /// The navigator's records changed (for the API's CrewNavigatorRecordsChanged). What: "loaded" (a save loaded: read
    /// everything again), "island_sighted" (a sight added at IslandKey), "island_changed" (a sight struck, or the island
    /// renamed), "reckoning_leg" (a chip reading added a leg to ChainId), "reckoning_started" (ChainId began: a fix, or
    /// casting off from IslandKey), "reckoning_ended" (ChainId ended: moored at IslandKey, or a change of vessel).
    /// </summary>
    public sealed class NavigatorRecordsChanged : ICrewEvent
    {
        public string What;
        public string IslandKey;
        public int ChainId;
        public override string ToString() => "navigator records " + What + (IslandKey != null ? " " + IslandKey : "") + (ChainId != 0 ? " chain #" + ChainId : "");
    }
}
