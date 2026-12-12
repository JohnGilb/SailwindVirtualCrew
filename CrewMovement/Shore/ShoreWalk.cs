using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// A scripted walk between the boat and the shore, in world space: straight walks with a slight bob, leaps between
    /// the deck and the dock, and walks round the port's buildings on its NavMesh (<see cref="ShoreNavMesh"/>). Built
    /// once, then sampled every frame from <see cref="Start"/>. Shared by the deckhands' haul to the trader
    /// (<see cref="HaulSellTask"/>) and a new hire's walk aboard (<see cref="BoardTask"/>).
    /// </summary>
    internal sealed class ShoreWalk
    {
        internal const float JumpHeight = 1.15f;
        // Walks run at constant speed, the top speed the eased movement used to reach (smoothstep peaks at 1.5x its
        // average), so a deckhand is at full pace from the moment they land on the dock. Jumps keep the easing.
        private const float WalkSpeedFactor = 1.5f;
        // Walking bobs once per this much ground covered.
        private const float StrideLength = 1.4f;
        private const float JumpArcPerMeter = 0.2f;
        private const float MaxJumpSeconds = 3f;

        private sealed class Segment
        {
            internal Vector3 Start;
            internal Quaternion StartRotation;
            internal Vector3 End;
            internal Quaternion EndRotation;
            internal float Duration;
            internal float ArcHeight;
            internal int Bobs;
            // Carrying on the shore, the route is the cargo's and the crewman walks this far below it, on the ground.
            internal float CrewDrop;
        }

        private readonly List<Segment> _segments = new List<Segment>();
        private int _index;
        private float _startTime;

        /// <summary>The segment being walked now (0 before the first ends).</summary>
        internal int Index => _index;

        internal int Count => _segments.Count;

        /// <summary>A walk of one piece, straight (or a leap, with <paramref name="arcHeight"/>).</summary>
        internal static ShoreWalk Single(Vector3 start, Quaternion startRotation, Vector3 end, Quaternion endRotation, float arcHeight, float speed)
        {
            var walk = new ShoreWalk();
            walk.Add(start, startRotation, end, endRotation, arcHeight, speed);
            return walk;
        }

        /// <summary>
        /// From ashore back aboard: round the port's buildings to <paramref name="dock"/>, then a leap to
        /// <paramref name="boatAnchor"/> on deck (all world space).
        /// </summary>
        internal static ShoreWalk Aboard(Vector3 start, Quaternion startRotation, Vector3 dock, Vector3 boatAnchor, float speed)
        {
            Quaternion boatRotation = LookRotation(dock, boatAnchor, startRotation);
            var walk = new ShoreWalk();
            walk.AddShoreWalk(start, startRotation, dock, LookRotation(start, dock, startRotation), speed, 0f);
            walk.Add(dock, boatRotation, boatAnchor, boatRotation, JumpHeight, speed);
            return walk;
        }

        /// <summary>A straight piece, or a leap with <paramref name="arcHeight"/> above 0 (longer leaps arc higher).</summary>
        internal void Add(Vector3 start, Quaternion startRotation, Vector3 end, Quaternion endRotation, float arcHeight, float speed)
        {
            _segments.Add(CreateSegment(start, startRotation, end, endRotation, arcHeight, speed));
        }

        /// <summary>
        /// A walk ashore: around buildings on the port's NavMesh when there's a path, straight otherwise. Carrying,
        /// the route is the cargo's, <paramref name="lift"/> above the ground, with the crewman walking on the ground.
        /// </summary>
        internal void AddShoreWalk(Vector3 start, Quaternion startRotation, Vector3 end, Quaternion endRotation, float speed, float lift)
        {
            if (!ShoreNavMesh.TryBuildWalk(start, end, lift, out var points, out string detail))
            {
                CrewDebugLog.Warn("ShoreWalk", "No NavMesh walk from " + start + " to " + end + " (" + detail + "); walking straight.");
                Add(start, startRotation, end, endRotation, 0f, speed);
                return;
            }

            // Each piece turns towards the next one as it goes, so the heading is continuous through corners.
            Quaternion rotation = startRotation;
            for (int i = 1; i < points.Count; i++)
            {
                Quaternion next = i + 1 < points.Count ? LookRotation(points[i], points[i + 1], rotation) : endRotation;
                var segment = CreateSegment(points[i - 1], rotation, points[i], next, 0f, speed);
                segment.CrewDrop = lift;
                _segments.Add(segment);
                rotation = next;
            }
        }

        /// <summary>
        /// Moves the whole walk by <paramref name="delta"/>: the floating origin shifted the world while it was being
        /// walked (long walks ashore on leave).
        /// </summary>
        internal void Translate(Vector3 delta)
        {
            for (int i = 0; i < _segments.Count; i++)
            {
                var segment = _segments[i];
                segment.Start += delta;
                segment.End += delta;
                _segments[i] = segment;
            }
        }

        /// <summary>Where the walk ends (world), or null when it has no pieces.</summary>
        internal Vector3? End => _segments.Count > 0 ? _segments[_segments.Count - 1].End : (Vector3?)null;

        /// <summary>Starts (or restarts) the walk from its first piece now.</summary>
        internal void Start()
        {
            _index = 0;
            _startTime = Time.time;
        }

        /// <summary>
        /// The pose now. False once there is nothing left to walk. <paramref name="done"/> is true on the frame the
        /// last piece ends (the pose is then its end). <paramref name="crewDrop"/>: how far below the pose the crewman
        /// walks (carrying cargo ashore).
        /// </summary>
        internal bool TrySample(out Vector3 position, out Quaternion rotation, out float crewDrop, out bool done)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            crewDrop = 0f;
            done = true;
            if (_index >= _segments.Count)
                return false;

            var segment = _segments[_index];
            float rawT = segment.Duration <= 0f ? 1f : Mathf.Clamp01((Time.time - _startTime) / segment.Duration);
            float t = segment.ArcHeight > 0f ? rawT * rawT * (3f - 2f * rawT) : rawT;
            position = Vector3.Lerp(segment.Start, segment.End, t);
            if (segment.ArcHeight > 0f)
                position.y += Mathf.Sin(rawT * Mathf.PI) * segment.ArcHeight;
            else
                position.y += Mathf.Sin(rawT * Mathf.PI * 2f * segment.Bobs) * 0.035f;
            rotation = Quaternion.Slerp(segment.StartRotation, segment.EndRotation, t);
            crewDrop = segment.CrewDrop;

            if (rawT < 1f)
            {
                done = false;
                return true;
            }

            _index++;
            _startTime = Time.time;
            done = _index >= _segments.Count;
            return true;
        }

        /// <summary>How far along the walk, 0..1, by pieces.</summary>
        internal float Progress
        {
            get
            {
                if (_segments.Count == 0)
                    return 0f;
                var segment = _segments[Mathf.Clamp(_index, 0, _segments.Count - 1)];
                float segmentProgress = segment.Duration <= 0f ? 1f : Mathf.Clamp01((Time.time - _startTime) / segment.Duration);
                return Mathf.Clamp01((_index + segmentProgress) / _segments.Count);
            }
        }

        internal static Quaternion LookRotation(Vector3 from, Vector3 to, Quaternion fallback)
        {
            Vector3 direction = to - from;
            direction.y = 0f;
            return direction.sqrMagnitude > 0.001f
                ? Quaternion.LookRotation(direction.normalized, Vector3.up)
                : fallback;
        }

        private static Segment CreateSegment(Vector3 start, Quaternion startRotation, Vector3 end, Quaternion endRotation, float arcHeight, float speed)
        {
            float distance = Vector3.Distance(start, end);
            float duration = distance / Mathf.Max(0.1f, arcHeight > 0f ? speed : speed * WalkSpeedFactor);
            if (arcHeight > 0f)
            {
                // Longer leaps (ashore from an anchored boat) arc higher and don't take forever.
                arcHeight = Mathf.Max(arcHeight, distance * JumpArcPerMeter);
                duration = Mathf.Min(duration, MaxJumpSeconds);
            }
            return new Segment
            {
                Start = start,
                StartRotation = startRotation,
                End = end,
                EndRotation = endRotation,
                // Walking goes at a steady top speed; see WalkSpeedFactor.
                Duration = Mathf.Max(0.2f, duration),
                ArcHeight = arcHeight,
                Bobs = Mathf.Max(1, Mathf.RoundToInt(distance / StrideLength))
            };
        }
    }
}
