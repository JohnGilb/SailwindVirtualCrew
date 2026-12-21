using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew
{
    internal struct LookoutWaveSample
    {
        internal Vector3 SightlineWorldPosition;
        internal float Distance;
        internal float WaveHeight;
        internal float SightlineHeight;
        internal bool BlocksLineOfSight;
    }

    internal struct LookoutVisibilityResult
    {
        internal bool IsVisible;
        internal bool WaveBlocked;
        internal float Distance;
        /// <summary>How far the island is sunk for the observer's eye.</summary>
        internal float CurrentDrop;
        /// <summary>How far the game has sunk it, for the player's camera.</summary>
        internal float PlayerDrop;
        internal float PeakAboveRoot;
        internal float VisibleHeight;
        internal float AngleDeg;
        internal float ThresholdDeg;
        internal float WaveBlockDistance;
        internal float WaveBlockHeight;
        internal float SightlineHeightAtBlock;
        internal float WaveSampleMaxDistance;
        internal float WaveSampleSpacing;
        internal int WaveSampleCount;
        internal Vector3 PeakWorldPosition;
    }

    internal static class LookoutVisibility
    {
        internal const float MaxRendererBaseHeightAboveIsland = 250f;
        internal const float MaxWaveOcclusionDistance = 100f;
        internal const float WaveSampleSpacing = 1f;
        internal const float FirstWaveSampleDistance = 2f;
        internal const float WaveOcclusionClearance = 0.2f;
        internal const int MaxWaveSamples = 100;
        // High points of scattered land checked against the waves before giving up: each check samples the sea 100 times.
        private const int MaxScatteredWaveChecks = 4;

        internal static bool TryEvaluate(
            IslandHorizon island,
            Vector3 observerWorld,
            Crewman lookout,
            float spyglassZoom,
            out LookoutVisibilityResult result,
            List<LookoutWaveSample> waveSamples = null)
        {
            result = new LookoutVisibilityResult();
            waveSamples?.Clear();
            if (island == null || lookout == null)
                return false;

            if (ScatteredLand.Is(island))
            {
                var points = ScatteredLand.HighPoints(island, observerWorld);
                if (points.Count > 0)
                    return TryEvaluateScattered(island, points, observerWorld, lookout, spyglassZoom, out result, waveSamples);
            }

            return TryGetPeakWorldPosition(island, out var peakWorld)
                && TryEvaluatePeak(island, peakWorld, observerWorld, lookout, spyglassZoom, out result, waveSamples);
        }

        // The nearest high point in sight; with none, the one that stands highest to the eye.
        private static bool TryEvaluateScattered(
            IslandHorizon island,
            List<Vector3> points,
            Vector3 observerWorld,
            Crewman lookout,
            float spyglassZoom,
            out LookoutVisibilityResult result,
            List<LookoutWaveSample> waveSamples)
        {
            result = new LookoutVisibilityResult();
            bool found = false;
            int waveChecks = 0;
            Vector3 best = Vector3.zero;
            foreach (var point in points)
            {
                if (!TryEvaluatePeak(island, point, observerWorld, lookout, spyglassZoom, out var seen, null))
                    continue;
                if (!found || seen.IsVisible || seen.AngleDeg > result.AngleDeg)
                {
                    result = seen;
                    best = point;
                    found = true;
                }
                if (seen.IsVisible)
                {
                    ScatteredLand.NoteSighted(island, point);
                    break;
                }
                if (seen.WaveBlocked && ++waveChecks >= MaxScatteredWaveChecks)
                    break;
            }
            // The debug view wants the sight line of the point chosen.
            if (found && waveSamples != null)
                return TryEvaluatePeak(island, best, observerWorld, lookout, spyglassZoom, out result, waveSamples);
            return found;
        }

        private static bool TryEvaluatePeak(
            IslandHorizon island,
            Vector3 peakWorld,
            Vector3 observerWorld,
            Crewman lookout,
            float spyglassZoom,
            out LookoutVisibilityResult result,
            List<LookoutWaveSample> waveSamples)
        {
            result = new LookoutVisibilityResult();

            // The island stands where the game sank it for the player's camera. Sink it again for the observer's
            // own eye (a lookout aloft sees more of it), and move the peak to match for the wave check below.
            float playerDrop = GetInitialHeight(island) - island.transform.localPosition.y;
            float peakAboveRoot = peakWorld.y - island.transform.position.y;
            float currentDrop = Core.LookoutHorizon.Drop(
                Vector3.Distance(island.GetPosition(), observerWorld),
                observerWorld.y,
                island.fullyEmergedDistance,
                island.maxDrop);
            peakWorld.y += playerDrop - currentDrop;

            float distance = Vector3.Distance(peakWorld, observerWorld);
            if (distance <= 0f)
                return false;

            float visibleHeight = peakAboveRoot - currentDrop;
            float angleDeg = Mathf.Atan2(visibleHeight, distance) * Mathf.Rad2Deg;
            // Smoke and fog that mods report make the angle he needs larger (docs/CrewApi.md, Smoke and fog).
            float threshold = Core.SightFactors.Threshold(GetEffectiveVisibilityThreshold(lookout, spyglassZoom),
                Api.CrewLookout.VisibilityBetween(observerWorld, peakWorld));

            result.Distance = distance;
            result.CurrentDrop = currentDrop;
            result.PlayerDrop = playerDrop;
            result.PeakAboveRoot = peakAboveRoot;
            result.VisibleHeight = visibleHeight;
            result.AngleDeg = angleDeg;
            result.ThresholdDeg = threshold;
            result.PeakWorldPosition = peakWorld;

            bool angleVisible = visibleHeight > 0f && angleDeg >= threshold;
            if (!angleVisible && waveSamples == null)
                return true;

            result.WaveBlocked = IsBlockedByWave(
                observerWorld,
                peakWorld,
                out result.WaveBlockDistance,
                out result.WaveBlockHeight,
                out result.SightlineHeightAtBlock,
                out result.WaveSampleMaxDistance,
                out result.WaveSampleSpacing,
                out result.WaveSampleCount,
                waveSamples);
            result.IsVisible = angleVisible && !result.WaveBlocked;
            return true;
        }

        internal static float GetBaseVisibilityThreshold(Crewman lookout)
        {
            float threshold = 1f - lookout.Wisdom * 0.1f;
            if (IsNightwatch()) threshold *= 5f;
            return threshold;
        }

        internal static float GetEffectiveVisibilityThreshold(Crewman lookout, float spyglassZoom)
        {
            return GetBaseVisibilityThreshold(lookout) / Mathf.Max(1f, spyglassZoom);
        }

        internal static string GetIslandKey(IslandHorizon island)
        {
            if (island == null)
                return string.Empty;

            // Index 0 is the loading scene, never an island's: islands added by mods (Terra Incognita) carry it, all of
            // them, so they go by their GameObject name instead (unique, and fixed within a save by its world seed).
            if (island.islandIndex > 0)
                return "scene:" + island.islandIndex;

            string name = island.gameObject != null ? island.gameObject.name : null;
            return !string.IsNullOrEmpty(name)
                ? "name:" + name
                : "instance:" + island.GetInstanceID();
        }

        private struct Peak
        {
            internal bool Found, SceneLoaded;
            internal Vector3 Offset;
            internal float Until;
        }

        // An island's peak hardly changes against the island itself, which the game moves and sinks, and finding it
        // reads the bounds of everything on it: hundreds of objects at a town.
        private const float PeakSeconds = 10f;
        private static readonly Dictionary<IslandHorizon, Peak> Peaks = new Dictionary<IslandHorizon, Peak>();

        private static bool TryGetPeakWorldPosition(IslandHorizon island, out Vector3 peakWorld)
        {
            bool loaded = island.islandIndex > 0 && island.SceneLoaded();
            float now = Time.unscaledTime;
            if (!Peaks.TryGetValue(island, out var peak) || now >= peak.Until || peak.SceneLoaded != loaded)
            {
                if (Peaks.Count > 256)
                    Peaks.Clear();
                bool found = FindPeakWorldPosition(island, out var at);
                // An island just loaded gets its scenery over the next moments.
                bool settling = !found || peak.SceneLoaded != loaded;
                peak = new Peak { Found = found, SceneLoaded = loaded, Offset = at - island.transform.position,
                    Until = now + (settling ? 1f : PeakSeconds * UnityEngine.Random.Range(0.8f, 1.2f)) };
                Peaks[island] = peak;
            }
            peakWorld = peak.Found ? island.transform.position + peak.Offset : Vector3.zero;
            return peak.Found;
        }

        private static bool FindPeakWorldPosition(IslandHorizon island, out Vector3 peakWorld)
        {
            peakWorld = Vector3.zero;
            float maxY = float.MinValue;
            Bounds bestBounds = default(Bounds);
            bool found = false;
            float islandRootY = island.transform.position.y;

            foreach (var renderer in island.GetComponentsInChildren<Renderer>())
                ConsiderRenderer(renderer, islandRootY, ref maxY, ref bestBounds, ref found);
            foreach (var terrain in island.GetComponentsInChildren<Terrain>())
                ConsiderTerrain(terrain, islandRootY, ref maxY, ref bestBounds, ref found);

            if (island.islandIndex > 0 && island.SceneLoaded())
            {
                var scene = SceneManager.GetSceneByBuildIndex(island.islandIndex);
                if (scene.isLoaded)
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        foreach (var renderer in root.GetComponentsInChildren<Renderer>())
                            ConsiderRenderer(renderer, islandRootY, ref maxY, ref bestBounds, ref found);
                        foreach (var terrain in root.GetComponentsInChildren<Terrain>())
                            ConsiderTerrain(terrain, islandRootY, ref maxY, ref bestBounds, ref found);
                    }
            }

            if (!found)
                return false;

            peakWorld = new Vector3(bestBounds.center.x, maxY, bestBounds.center.z);
            return true;
        }

        internal static bool IsPeakCandidateRenderer(Renderer renderer, float islandRootY, float currentMaxY)
        {
            if (renderer == null || renderer.bounds.max.y <= currentMaxY)
                return false;

            if (IsSeagullFlock(renderer) || IsLiveCloth(renderer))
                return false;

            float minHeightAboveIsland = renderer.bounds.min.y - islandRootY;
            return minHeightAboveIsland < MaxRendererBaseHeightAboveIsland;
        }

        // A gull flock hovers tens of metres over its island (Terra Incognita's sits ~88 m up) and its particle
        // bounds would stand in for a peak no one can see. Other particles stay candidates: a volcano's plume is
        // a real landmark. Matched by component: the game's Seagulls, and Terra Incognita's GullFlock by name,
        // since that mod isn't referenced.
        internal static bool IsSeagullFlock(Renderer renderer)
        {
            if (!(renderer is ParticleSystemRenderer))
                return false;

            foreach (var component in renderer.GetComponents<MonoBehaviour>())
            {
                if (component == null)
                    continue;
                if (component is Seagulls)
                    return true;
                string typeName = component.GetType().Name;
                if (typeName == "GullFlock")
                    return true;
            }
            return false;
        }

        // Live cloth (the torn sails on Terra Incognita's wrecks) can have its bounds balloon by hundreds of metres
        // for a moment, which would raise land far below the horizon into sight. The masts still count.
        internal static bool IsLiveCloth(Renderer renderer) =>
            renderer is SkinnedMeshRenderer && renderer.GetComponent<Cloth>() != null;

        internal static bool IsPeakCandidateTerrain(Terrain terrain, float islandRootY, float currentMaxY)
        {
            if (terrain == null || terrain.terrainData == null || !terrain.enabled)
                return false;

            Bounds bounds = GetTerrainWorldBounds(terrain);
            if (bounds.max.y <= currentMaxY)
                return false;

            float minHeightAboveIsland = bounds.min.y - islandRootY;
            return minHeightAboveIsland < MaxRendererBaseHeightAboveIsland;
        }

        internal static Bounds GetTerrainWorldBounds(Terrain terrain)
        {
            if (terrain == null || terrain.terrainData == null)
                return new Bounds(terrain != null ? terrain.transform.position : Vector3.zero, Vector3.zero);

            Bounds local = terrain.terrainData.bounds;
            Vector3 scale = terrain.transform.lossyScale;
            Vector3 size = new Vector3(
                Mathf.Abs(local.size.x * scale.x),
                Mathf.Abs(local.size.y * scale.y),
                Mathf.Abs(local.size.z * scale.z));
            return new Bounds(terrain.transform.TransformPoint(local.center), size);
        }

        private static void ConsiderRenderer(Renderer renderer, float islandRootY, ref float maxY, ref Bounds bestBounds, ref bool found)
        {
            if (!IsPeakCandidateRenderer(renderer, islandRootY, maxY))
                return;

            maxY = renderer.bounds.max.y;
            bestBounds = renderer.bounds;
            found = true;
        }

        private static void ConsiderTerrain(Terrain terrain, float islandRootY, ref float maxY, ref Bounds bestBounds, ref bool found)
        {
            if (!IsPeakCandidateTerrain(terrain, islandRootY, maxY))
                return;

            Bounds bounds = GetTerrainWorldBounds(terrain);
            maxY = bounds.max.y;
            bestBounds = bounds;
            found = true;
        }

        private static bool IsBlockedByWave(
            Vector3 observerWorld,
            Vector3 peakWorld,
            out float blockDistance,
            out float waveHeight,
            out float sightlineHeight,
            out float sampledMaxDistance,
            out float actualSpacing,
            out int sampleCount,
            List<LookoutWaveSample> waveSamples)
        {
            blockDistance = 0f;
            waveHeight = 0f;
            sightlineHeight = 0f;
            sampledMaxDistance = 0f;
            actualSpacing = 0f;
            sampleCount = 0;

            Vector2 observerXZ = new Vector2(observerWorld.x, observerWorld.z);
            Vector2 peakXZ = new Vector2(peakWorld.x, peakWorld.z);
            float horizontalDistance = Vector2.Distance(observerXZ, peakXZ);
            if (horizontalDistance <= FirstWaveSampleDistance)
                return false;

            float maxDistance = Mathf.Min(horizontalDistance - 0.1f, MaxWaveOcclusionDistance);
            float startDistance = Mathf.Min(FirstWaveSampleDistance, maxDistance);
            float sampleSpan = Mathf.Max(0f, maxDistance - startDistance);
            int samples = Mathf.Min(MaxWaveSamples, Mathf.Max(1, Mathf.CeilToInt(sampleSpan / WaveSampleSpacing) + 1));
            if (samples <= 0)
                return false;

            sampledMaxDistance = maxDistance;
            actualSpacing = samples > 1 ? sampleSpan / (samples - 1) : 0f;
            sampleCount = samples;

            bool blocked = false;
            for (int i = 0; i < samples; i++)
            {
                float sampleDistance = samples == 1
                    ? startDistance
                    : startDistance + sampleSpan * i / (samples - 1);
                float t = sampleDistance / horizontalDistance;
                Vector3 samplePoint = Vector3.Lerp(observerWorld, peakWorld, t);
                if (!WaveHeightSampler.TryGetHeight(samplePoint, out float sampledWaveHeight))
                    continue;

                bool blocksLineOfSight = sampledWaveHeight + WaveOcclusionClearance > samplePoint.y;
                if (waveSamples != null)
                {
                    waveSamples.Add(new LookoutWaveSample
                    {
                        SightlineWorldPosition = samplePoint,
                        Distance = sampleDistance,
                        WaveHeight = sampledWaveHeight,
                        SightlineHeight = samplePoint.y,
                        BlocksLineOfSight = blocksLineOfSight
                    });
                }

                if (blocksLineOfSight && !blocked)
                {
                    blockDistance = sampleDistance;
                    waveHeight = sampledWaveHeight;
                    sightlineHeight = samplePoint.y;
                    blocked = true;

                    if (waveSamples == null)
                        return true;
                }
            }

            return blocked;
        }

        private static float GetInitialHeight(IslandHorizon island)
        {
            try { return Traverse.Create(island).Field("initialHeight").GetValue<float>(); }
            catch { return 0f; }
        }

        private static bool IsNightwatch()
        {
            if (Sun.sun == null)
                return false;

            float t = Sun.sun.localTime;
            return t >= 20f || t < 4f;
        }

        private static class WaveHeightSampler
        {
            private static bool _crestInitialized;
            private static bool _crestAvailable;
            private static object _crestHelper;
            private static MethodInfo _crestGetHeight;

            internal static bool TryGetHeight(Vector3 worldPos, out float height)
            {
                if (TryGetCrestHeight(worldPos, out height))
                    return true;

                var ocean = Ocean.Singleton;
                if (ocean != null)
                {
                    height = ocean.GetHeightChoppyAtLocation2(worldPos.x, worldPos.z);
                    return true;
                }

                height = 0f;
                return false;
            }

            private static bool TryGetCrestHeight(Vector3 worldPos, out float height)
            {
                height = 0f;
                EnsureCrestInitialized();
                if (!_crestAvailable)
                    return false;

                try
                {
                    height = (float)_crestGetHeight.Invoke(null, new object[] { _crestHelper, worldPos, 0.6f });
                    return true;
                }
                catch
                {
                    _crestAvailable = false;
                    return false;
                }
            }

            private static void EnsureCrestInitialized()
            {
                if (_crestInitialized)
                    return;

                _crestInitialized = true;
                try
                {
                    var helperType = AccessTools.TypeByName("Crest.SampleHeightHelper");
                    var oceanHeightType = AccessTools.TypeByName("OceanHeight");
                    if (helperType == null || oceanHeightType == null)
                        return;

                    _crestHelper = Activator.CreateInstance(helperType);
                    _crestGetHeight = oceanHeightType.GetMethod(
                        "GetHeight",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { helperType, typeof(Vector3), typeof(float) },
                        null);
                    _crestAvailable = _crestHelper != null && _crestGetHeight != null;
                }
                catch
                {
                    _crestAvailable = false;
                }
            }
        }
    }
}
