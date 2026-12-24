using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A place on the rail where the game lets water in (its WaveSplashZone), and how deep under it has been.</summary>
    internal sealed class RailPlace
    {
        internal readonly WaveSplashZone Zone;
        private readonly WaveSampler _water = new WaveSampler();

        /// <summary>How deep it is under now (m, - when clear of the water); null while Crest has no answer.</summary>
        internal float? Depth;
        /// <summary>The deepest <see cref="Watch"/> has seen since this was last cleared.</summary>
        internal float? Deepest;

        internal RailPlace(WaveSplashZone zone)
        {
            Zone = zone;
        }

        /// <summary>Call every frame: a wave over the rail can come and go in a few.</summary>
        internal void Watch()
        {
            Depth = null;
            if (!Zone)
                return;
            // As WaveSplashZone.Update works out what to hand BoatDamage.Overflow.
            Vector3 at = Zone.transform.position;
            Depth = WaterAt(_water, at) + Zone.verticalOffset - at.y;
            if (Depth.HasValue && !(Deepest >= Depth))
                Deepest = Depth;
        }

        // Crest has no answer for a new sampler's first frames: 0 from it then.
        internal static float? WaterAt(WaveSampler sampler, Vector3 position)
        {
            float height = sampler.Height(position);
            return height != 0f ? height : (float?)null;
        }
    }
}
