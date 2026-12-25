namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// One of the navigator's instruments: what it is, what it measures, when it works and when the First Officer asks for
    /// it (docs/CrewApi.md, "Navigator: instruments"). Every one the crew know is in <see cref="Instruments"/>; there is
    /// one object for each, so they compare by reference.
    /// </summary>
    public sealed class Instrument
    {
        internal Instrument(string id, string label, string itemName)
        {
            Id = id;
            Label = label;
            ItemName = itemName;
        }

        /// <summary>What saves and policies know it by: mod id, a dot, a name. Never changes.</summary>
        public string Id { get; }
        /// <summary>As windows, reports and logs name it: "Sun Compass".</summary>
        public string Label { get; }
        /// <summary>The game item it is.</summary>
        public string ItemName { get; }

        public bool MeasuresLatitude { get; internal set; }
        public bool MeasuresLongitude { get; internal set; }
        /// <summary>It measures the ship's speed, not where it is.</summary>
        public bool MeasuresSpeed { get; internal set; }
        /// <summary>It can't be read through rain or storm.</summary>
        public bool NeedsSky { get; internal set; } = true;

        /// <summary>The local hours it works in, the last excluded; any hour when they are the same.</summary>
        public float FromLocalHour { get; internal set; }
        public float UntilLocalHour { get; internal set; }

        /// <summary>Game hours it is spent for after a reading.</summary>
        public float SpentHours { get; internal set; } = 2f;

        /// <summary>The local hour the First Officer asks for a reading at; null for none.</summary>
        public float? OrderedAt { get; internal set; }
        /// <summary>Its place among those asked for at the same hour, lowest first.</summary>
        public int OrderPlace { get; internal set; }

        /// <summary>The value older saves and the event bus know one of ours by; null for any other.</summary>
        public NavigationMethod? OldMethod { get; internal set; }
        /// <summary>As <see cref="NavigationReading"/> names it.</summary>
        public string EventName => OldMethod?.ToString() ?? Id;

        public bool WorksAt(float localHour) => WatchClock.IsHourInWindow(localHour, FromLocalHour, UntilLocalHour);

        public override string ToString() => Label;
    }
}
