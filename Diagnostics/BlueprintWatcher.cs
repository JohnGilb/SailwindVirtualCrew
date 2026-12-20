using System.Threading;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Keeps <see cref="ReportBuffers.Blueprints"/> up to date through a session: takes the active vessel's blueprint
    /// when the player changes boat, when a boat leaves the shipyard, and when its part options change (a refit).
    ///  - Waits a few seconds after the change, so parts and components that arrive just after (late colliders, other
    ///    mods' components) are in, and for the crew runtime to have baked the boat (so the blueprint has the NavMesh
    ///    and work spots it uses), or a while longer without one for a boat the crew never walk on. Never forces a bake.
    ///  - Takes it a few milliseconds a frame (<see cref="VesselBlueprint.Job"/>), so changing boat doesn't hitch, and
    ///    compresses it on a worker thread.
    /// The Captain's other ships under orders are taken once each, the first time the game sails them.
    /// </summary>
    internal static class BlueprintWatcher
    {
        private const float CheckIntervalSeconds = 2f;
        private const float SettleSeconds = 8f;
        private const float MaxWaitForBakeSeconds = 25f;
        private const double SliceMs = 4.0;

        private static float _nextCheck;
        private static int _capturedBoat;
        private static int _pendingBoat;
        private static float _pendingSince = -1f;
        private static string _pendingReason;
        private static bool _shipyardSeen;
        private static VesselBlueprint.Job _job;
        private static string _jobReason;
        private static int _jobBoat;
        private static string _capturedFit, _jobFit;
        private static readonly System.Collections.Generic.HashSet<int> Remote = new System.Collections.Generic.HashSet<int>();
        private static bool _remoteJob;

        /// <summary>True while a blueprint is being taken a slice a frame.</summary>
        internal static bool Busy => _job != null;

        /// <summary>Called every frame.</summary>
        internal static void Tick()
        {
            if (_job != null)
            {
                StepJob();
                return;
            }
            if (ReportBuffers.Blueprints.Capacity <= 0)
                return;
            float now = Time.realtimeSinceStartup;
            if (now < _nextCheck)
                return;
            _nextCheck = now + CheckIntervalSeconds;

            // A boat in the shipyard is mid-edit: take it once it is out.
            if (GameState.currentShipyard != null)
            {
                _shipyardSeen = true;
                _pendingSince = -1f;
                return;
            }

            Transform top = CrewBoatContextResolver.GetActiveTopBoat();
            if (!top)
                return;
            int id = top.GetInstanceID();
            // Part options can also change outside a shipyard visit we saw (another mod, a load): the same signal the
            // crew runtime rebuilds the deck map on.
            string fit = FitSignature(top);
            bool refit = id == _capturedBoat && fit != _capturedFit;
            if (id == _capturedBoat && !_shipyardSeen && !refit)
            {
                TakeRemote();
                return;
            }

            if (id != _pendingBoat || _pendingSince < 0f)
            {
                _pendingBoat = id;
                _pendingSince = now;
                _pendingReason = id != _capturedBoat ? (_capturedBoat == 0 ? "first vessel" : "vessel change")
                    : _shipyardSeen ? "left the shipyard" : "refit";
            }
            float waited = now - _pendingSince;
            if (waited < SettleSeconds)
                return;
            if (!CrewNavigationCoordinator.Instance.IsReadyFor(top) && waited < MaxWaitForBakeSeconds)
                return;

            _jobReason = _shipyardSeen && id == _capturedBoat ? "left the shipyard" : _pendingReason;
            _jobBoat = id;
            _jobFit = fit;
            _pendingSince = -1f;
            _shipyardSeen = false;
            _job = VesselBlueprint.Begin(_jobReason, prepare: false, withPreview: false, sliceMs: SliceMs);
            if (_job == null)
            {
                _capturedBoat = id;
                _capturedFit = fit;
            }
        }

        // One of the other ships, while there is nothing to take of the Captain's own.
        private static void TakeRemote()
        {
            foreach (var captain in FlotillaService.All)
            {
                if (!captain.Live || !captain.Top || !Remote.Add(captain.Top.GetInstanceID()))
                    continue;
                _job = VesselBlueprint.BeginFor(captain.Top, "flotilla", SliceMs);
                _jobReason = "flotilla";
                _remoteJob = _job != null;
                return;
            }
        }

        private static string FitSignature(Transform top)
        {
            var parts = top.GetComponent<BoatCustomParts>();
            if (!parts || parts.availableParts == null)
                return "";
            var sb = new System.Text.StringBuilder(parts.availableParts.Count * 3);
            foreach (var p in parts.availableParts)
                sb.Append(p.activeOption).Append(',');
            return sb.ToString();
        }

        private static void StepJob()
        {
            if (!_job.Step())
                return;
            var result = _job.Result;
            _job = null;
            if (!_remoteJob)
            {
                _capturedBoat = _jobBoat;
                _capturedFit = _jobFit;
            }
            _remoteJob = false;
            if (result != null)
                Keep(result, _jobReason);
        }

        /// <summary>Takes the active vessel's blueprint into the ring now, all at once (tests).</summary>
        internal static void Take(string reason) =>
            Keep(VesselBlueprint.Capture(reason, prepare: false, withPreview: false), reason);

        /// <summary>Keeps a blueprint already taken (a report's) in the ring.</summary>
        internal static void Keep(VesselBlueprint bp, string reason)
        {
            if (bp == null)
                return;
            DiagnosticRecorder.Mark("blueprint " + bp.Hash + " (" + reason + "): " + bp.VesselName);
            CrewDebugLog.Debug("Blueprint", bp.Summary + " reason=" + reason + " ms=" + bp.TimingJson);
            if (ReportBuffers.Blueprints.Touch(bp.Hash, bp.CapturedLocal, reason))
                return;

            var entry = new BlueprintRing.Entry
            {
                Hash = bp.Hash, VesselKey = bp.VesselKey, VesselName = bp.VesselName, Reason = reason, Summary = bp.Summary,
                FirstLocal = bp.CapturedLocal, LastLocal = bp.CapturedLocal, JsonLength = bp.Json.Length,
            };
            string json = bp.Json;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    entry.Gzip = BlueprintRing.Compress(json);
                    ReportBuffers.Blueprints.Add(entry);
                }
                catch (System.Exception e)
                {
                    CrewDebugLog.Warn("Blueprint", "Could not keep a blueprint: " + e.Message);
                }
            });
        }

        /// <summary>Forget the boat taken last, so the next check takes the active one again (tests, a new game).</summary>
        internal static void Reset()
        {
            _capturedBoat = 0;
            _capturedFit = null;
            _pendingSince = -1f;
            _shipyardSeen = false;
            _nextCheck = 0f;
            _job = null;
            _remoteJob = false;
            Remote.Clear();
        }
    }
}
