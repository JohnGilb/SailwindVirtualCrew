using System.Collections.Generic;
using SailwindVirtualCrew.Api;

namespace CrewApiSample.Crew
{
    /// <summary>A marker buoy, seen as far off as the light, the weather and the lookout's eyes allow.</summary>
    internal sealed class BuoySightings : ISightingSource
    {
        internal const string KindId = "sample.buoy";

        public string Kind => KindId;
        public string DisplayName => "Marker buoys";
        public SightingImportance DefaultImportance => SightingImportance.Routine;

        public void Sweep(LookoutObserver observer, List<SightingCandidate> into)
        {
            if (!SignalWorld.Buoy) return;
            into.Add(new SightingCandidate
            {
                Key = "buoy",
                WorldPosition = SignalWorld.Buoy.transform.position,
                HeightAboveSea = 1.5f,
                Unidentified = "something floating",
                Identified = "a marker buoy",
            });
        }
    }

    /// <summary>A distress flare: nobody on watch misses one, however far.</summary>
    internal sealed class FlareSightings : ISightingSource
    {
        internal const string KindId = "sample.flare";

        public string Kind => KindId;
        public string DisplayName => "Distress flares";
        public SightingImportance DefaultImportance => SightingImportance.Alarm;

        public void Sweep(LookoutObserver observer, List<SightingCandidate> into)
        {
            if (!SignalWorld.Flare) return;
            into.Add(new SightingCandidate
            {
                Key = "flare",
                WorldPosition = SignalWorld.Flare.transform.position,
                HeightAboveSea = 100f,
                Unidentified = "a light",
                Identified = "a distress flare",
                SeenInstantly = true,
            });
        }
    }
}
