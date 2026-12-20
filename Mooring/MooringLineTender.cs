using System;
using System.Collections.Generic;
using System.Linq;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>A tended line in the save: which vessel, which of its lines, and the reach it is kept at.</summary>
    [Serializable]
    public class TendedLineSaveData
    {
        public int boatSceneIndex;
        public int ropeIndex;
        public float reach;
    }

    /// <summary>
    /// Tending the lines after Heave In: a deckhand aboard keeps each tended line at the length that holds the hull
    /// where it was hove to as the water rises and falls (tides from Simple Tides reach 4 m, about a metre an hour at
    /// their fastest, faster still while the Captain sleeps). The tender keeps each line's horizontal reach constant
    /// and lets the height between fairlead and cleat change: L = sqrt(reach² + (height + swell)²) + slack, the height
    /// smoothed over the swell and the swell's own rise and fall allowed for, so the hull is neither hung from the dock
    /// at low water nor held down at high. Anyone else changing a line (the Captain with the scroll wheel, the game
    /// itself after a load) sets a new reach rather than being fought. A line cast off, or moved to another cleat, is
    /// no longer tended. Runs whether or not the Captain is aboard, while the vessel has a deckhand.
    /// </summary>
    internal static class MooringLineTender
    {
        private const string Phase = "Mooring";
        private const float Interval = 0.25f;
        private const float HeightSmoothing = 4f;    // seconds
        private const float SwellMemory = 30f;       // seconds
        private const float RebaselineTolerance = 0.03f;
        private const float PendingRestoreSeconds = 90f;

        private sealed class Tended
        {
            internal PickupableBoatMooringRope Rope;
            internal GPButtonDockMooring Cleat;
            internal float Reach;
            internal float LastLength;
            internal float SmoothedHeight;
            internal float Swell;
            internal bool Started;
            internal bool Rebaseline;
            internal float Adjusted;
            /// <summary>Restored from the save: keep the saved reach through the game re-making the line.</summary>
            internal bool HoldReach;
            internal float FloatingSince = -1f;
        }

        private static readonly List<Tended> _lines = new List<Tended>();
        private static List<TendedLineSaveData> _pending;
        private static float _pendingUntil;
        private static float _next;
        private static float _lastFrame = -1f;

        internal static int Count => _lines.Count;

        internal static bool IsTended(PickupableBoatMooringRope rope) => _lines.Any(t => t.Rope == rope);

        /// <summary>Starts tending a moored line at its present length.</summary>
        internal static void Tend(PickupableBoatMooringRope rope)
        {
            if (!rope || !rope.IsMoored())
                return;
            Release(rope);
            _lines.Add(new Tended
            {
                Rope = rope,
                Cleat = HeaveInSurvey.FindCleat(rope),
                Rebaseline = true,
            });
        }

        /// <summary>Stops tending a line (it is being worked, or was cast off).</summary>
        internal static void Release(PickupableBoatMooringRope rope)
        {
            _lines.RemoveAll(t => t.Rope == rope);
        }

        internal static void Clear()
        {
            _lines.Clear();
            _pending = null;
        }

        internal static void Frame()
        {
            float now = Time.time;
            if (now < _next)
                return;
            float dt = _lastFrame < 0f ? Interval : Mathf.Min(2f, now - _lastFrame);
            _lastFrame = now;
            _next = now + Interval;

            RestorePending();
            if (_lines.Count == 0)
                return;

            // Someone has to tend them: with no deckhand in the crew the lines are left as they lie.
            var hands = new Dictionary<Rigidbody, bool>();

            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                var t = _lines[i];
                if (!t.Rope || !t.Rope.IsMoored() || (t.Cleat && Vector3.Distance(t.Cleat.transform.position, t.Rope.transform.position) > 0.5f))
                {
                    _lines.RemoveAt(i);
                    continue;
                }
                var body = t.Rope.GetBoatRigidbody();
                if (!body)
                    continue;
                if (!hands.TryGetValue(body, out bool tended))
                    hands[body] = tended = HandsAboard(body.transform);
                Tend(t, dt, tended);
            }
        }

        // One of the Captain's other ships has a crew of her own (docs/Flotilla.md).
        private static bool HandsAboard(Transform ship)
        {
            var mgr = VirtualCrewManager.Instance;
            if (mgr == null)
                return false;
            string key = VesselIdentity.KeyFor(ship);
            bool others = key != null && key != mgr.CurrentVesselKey && VesselIdentity.IsOwned(ship) && FlotillaShips.PostedTo(key).Any(mgr.IsDeckhandCapable);
            return others || mgr.Crew.Any(mgr.IsDeckhandCapable);
        }

        private static void Tend(Tended t, float dt, bool hands)
        {
            float length = HeaveInSurvey.Length(t.Rope);
            float height = HeaveInSurvey.Height(t.Rope);

            // The height between the line's ends, smoothed over the swell, and how far the swell moves it.
            if (!t.Started)
            {
                t.SmoothedHeight = height;
                t.Started = true;
            }
            else
            {
                t.SmoothedHeight += (height - t.SmoothedHeight) * (1f - Mathf.Exp(-dt / HeightSmoothing));
            }
            t.Swell = Mathf.Max(Mathf.Abs(height - t.SmoothedHeight), t.Swell * Mathf.Exp(-dt / SwellMemory));

            if (HeaveInSurvey.InPlayersHands(t.Rope))
            {
                t.Rebaseline = true;
                return;
            }

            if (t.HoldReach)
            {
                // The game sets the line to its run once the hull floats free after a load: wait that out.
                var body = t.Rope.GetBoatRigidbody();
                t.LastLength = length;
                if (!body || body.isKinematic)
                {
                    t.FloatingSince = -1f;
                    return;
                }
                if (t.FloatingSince < 0f)
                    t.FloatingSince = Time.time;
                if (Time.time - t.FloatingSince < 3f)
                    return;
                t.HoldReach = false;
            }

            // A length someone else set (the Captain, or the game re-making the line after a load) is the new reach.
            if (t.Rebaseline || Mathf.Abs(length - t.LastLength) > RebaselineTolerance)
            {
                t.Reach = MooringHeaveRules.ReachFromLength(length, Mathf.Abs(t.SmoothedHeight) + t.Swell);
                t.LastLength = length;
                t.Rebaseline = false;
                return;
            }

            if (!hands || t.Rope.GetBoatRigidbody() == null || t.Rope.GetBoatRigidbody().isKinematic)
                return;

            float wanted = MooringHeaveRules.TendLength(t.Reach, t.SmoothedHeight, t.Swell);
            if (!MooringHeaveRules.ShouldTend(length, wanted))
                return;

            float now = HeaveInSurvey.SetLength(t.Rope, wanted);
            t.Adjusted += Mathf.Abs(now - t.LastLength);
            t.LastLength = now;
            if (t.Adjusted >= 0.5f)
            {
                CrewDebugLog.Debug(Phase, "Tending " + t.Rope.name + ": length " + now.ToString("0.00")
                    + " m (reach " + t.Reach.ToString("0.00") + ", height " + t.SmoothedHeight.ToString("0.00")
                    + ", swell " + t.Swell.ToString("0.00") + ")");
                t.Adjusted = 0f;
            }
        }

        // ------------------------------------------------------------------ save

        internal static List<TendedLineSaveData> Capture()
        {
            var result = new List<TendedLineSaveData>();
            foreach (var t in _lines)
            {
                if (!t.Rope || !t.Rope.IsMoored())
                    continue;
                var body = t.Rope.GetBoatRigidbody();
                var saveable = body ? body.GetComponent<SaveableObject>() : null;
                var ropes = body ? body.GetComponent<BoatMooringRopes>() : null;
                int index = ropes != null && ropes.ropes != null ? Array.IndexOf(ropes.ropes, t.Rope) : -1;
                if (!saveable || index < 0)
                    continue;
                result.Add(new TendedLineSaveData { boatSceneIndex = saveable.sceneIndex, ropeIndex = index, reach = t.Reach });
            }
            // Lines still waiting to be found after a load are kept, so a save made straight away loses nothing.
            if (_pending != null)
                result.AddRange(_pending);
            return result;
        }

        internal static void Restore(List<TendedLineSaveData> saved)
        {
            _lines.Clear();
            _pending = saved != null && saved.Count > 0 ? new List<TendedLineSaveData>(saved) : null;
            _pendingUntil = Time.realtimeSinceStartup + PendingRestoreSeconds;
        }

        // After a load the vessels and their lines come up over a few frames, and the game re-makes each line at the
        // distance it finds: the saved reach is what the tender then keeps.
        private static void RestorePending()
        {
            if (_pending == null)
                return;
            if (Time.realtimeSinceStartup > _pendingUntil)
            {
                CrewDebugLog.Debug(Phase, "Gave up re-finding " + _pending.Count + " tended line(s) after the load");
                _pending = null;
                return;
            }

            foreach (var ropes in UnityEngine.Object.FindObjectsOfType<BoatMooringRopes>())
            {
                var saveable = ropes.GetComponent<SaveableObject>();
                if (!saveable || ropes.ropes == null)
                    continue;
                foreach (var entry in _pending.Where(p => p.boatSceneIndex == saveable.sceneIndex).ToList())
                {
                    if (entry.ropeIndex < 0 || entry.ropeIndex >= ropes.ropes.Length)
                    {
                        _pending.Remove(entry);
                        continue;
                    }
                    var rope = ropes.ropes[entry.ropeIndex];
                    if (!rope || !rope.IsMoored())
                        continue;
                    Tend(rope);
                    var t = _lines.Last();
                    t.Reach = entry.reach;
                    t.LastLength = HeaveInSurvey.Length(rope);
                    t.Rebaseline = false;
                    t.HoldReach = true;
                    _pending.Remove(entry);
                }
            }
            if (_pending.Count == 0)
                _pending = null;
        }
    }
}
