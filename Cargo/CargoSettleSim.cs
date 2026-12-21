using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Settled spots: where an item set down flat comes to rest once physics has its way with it.
    ///
    /// The solver's own rules want an item standing on its base on level ground. The corners of a hold often have none
    /// wide enough: a hull curving up on both sides, a bowsprit's heel down the middle. Yet a crate put there by hand
    /// lands on the slope, tips, and wedges itself between the hull and whatever is beside it, perfectly secure. When no
    /// ordinary spot is left in an enclosed hold below the best one found, the solver drops the item flat at the spots
    /// it turned down as hanging or unstable, and simulates what happens next.
    ///
    /// The simulation runs in a physics scene of its own (never stepped by the game), holding static copies of the
    /// structure, cargo and reserved spots near the drop, and one dynamic copy of the item with its real colliders,
    /// mass and materials. A trial is stepped a slice at a time like the rest of the solve. It is kept when the item
    /// comes to rest within MaxSettleTilt of its flat pose, close to where it was dropped, over painted columns of an
    /// enclosed hold, and clear of everything in the game itself. The item is then stowed exactly at that pose.
    ///
    /// Only enclosed holds: cargo on an open deck may be rolled overboard, and a jammed crate is only as secure as what
    /// holds it, so a deck needs spots the ordinary rules accept. Below a deck there's nowhere for it to go.
    /// </summary>
    internal static partial class CargoPackingSolver
    {
        /// <summary>Developer toggle for the settle fallback.</summary>
        internal static bool SettledSpots { get; set; } = true;

        private const string SettleSceneName = "VC_CargoSettle";
        // The furthest an item may end up tilted from the flat pose it was dropped in.
        private const float MaxSettleTilt = 15f;
        // Trials per solve; the rest wait for the next solve (failures are remembered in the plan cache).
        private const int MaxSettleTrials = 24;
        // Another drop of the same pose this close to one already tried this solve ends up the same way.
        private const float SettleSkipRadius = 0.25f;
        // The drop starts this far above where the flat sweep first touched.
        private const float SettleStartLift = 0.005f;
        private const float SettleStep = 0.02f;
        private const int SettleMaxSteps = 200;
        // At rest: within this of where it was this many steps ago. Measured as movement, not speed: an item tipping
        // slowly off an edge starts from nothing and stays under any speed limit for a good while.
        private const int SettleQuietSteps = 25;
        private const float SettleQuietMove = 0.003f;
        private const float SettleQuietTurn = 0.4f;
        // Further than this sideways, or this far down, and it went somewhere else than the spot.
        private const float SettleMaxDrift = 0.6f;
        private const float SettleMaxDrop = 1f;
        // A settled pose rests in contact; physics leaves it a little inside what holds it.
        private const float SettledPenetrationTolerance = 0.015f;
        // Copies are made of everything this far around the item's bounds.
        private const float SettleGatherMargin = 1f;
        // Confirming a settled spot: let it settle again from there for this long, and it must stay put.
        private const int RecheckSteps = 45;
        private const float RecheckDrift = 0.04f;
        private const float RecheckTurn = 4f;
        // Footprint checks stay this far inside the bounds of the settled item (a turned box's bounds overreach it).
        private const float SettleFootprintInset = 0.1f;

        internal enum SettleState
        {
            Running,
            Rested,
            Failed
        }

        private static Scene settleScene;
        private static PhysicsScene settlePhysics;
        private static GameObject settleStaticRoot;
        private static readonly Dictionary<Collider, GameObject> SettleCopies = new Dictionary<Collider, GameObject>();
        private static GameObject settleBodyRoot;
        private static Rigidbody settleBody;
        private static int settleBodyKey;
        private static int settleSteps;
        private static int settleQuiet;
        private static Vector3 settleQuietPosition;
        private static Quaternion settleQuietRotation;
        private static Vector3 settleStart;
        private static Quaternion settleStartRotation;
        private static string settleFailure;
        // The last trial failed only by running out of steps, not by falling or sliding away.
        private static bool settleTimedOut;

        private static int settleTrials;
        private static int settleAccepted;
        private static readonly Stopwatch SettleWatch = new Stopwatch();
        private static readonly List<string> SettleSamples = new List<string>();

        private static void ResetSettleStatistics()
        {
            settleTrials = 0;
            settleAccepted = 0;
            SettleWatch.Reset();
            SettleSamples.Clear();
        }

        private static string DescribeSettleStatistics()
        {
            return settleTrials == 0 ? "" : " settle=" + settleAccepted + "/" + settleTrials + " (" + SettleWatch.Elapsed.TotalMilliseconds.ToString("0") + "ms)";
        }

        private static void RecordSettleSample(Candidate candidate, Vector2 origin, bool accepted)
        {
            if (SettleSamples.Count >= SamplesPerOutcome && !accepted)
                return;

            string pose = settleBody ? Format(settleBody.position) + " tilt " + SettleTilt(candidate).ToString("0.0") : "";
            SettleSamples.Add((accepted ? "accepted" : "rejected (" + settleFailure + ")")
                + " drop=(" + origin.x.ToString("0.00") + ", " + origin.y.ToString("0.00") + ") pose='" + probe.Profiles[candidate.PoseIndex].Pose.Label + "'"
                + " rest=" + pose + " steps=" + settleSteps);
        }

        private static bool NearTriedSettle(List<Vector3> tried, int poseIndex, Vector2 origin)
        {
            foreach (var t in tried)
                if ((int)t.y == poseIndex && Mathf.Abs(t.x - origin.x) < SettleSkipRadius && Mathf.Abs(t.z - origin.y) < SettleSkipRadius)
                    return true;
            return false;
        }

        // The settle scene, made on first use and again if the game unloaded it. Its frame is the walk collider's.
        private static bool EnsureSettleScene()
        {
            if (settleScene.IsValid() && settleScene.isLoaded && settleStaticRoot)
                return true;

            SettleCopies.Clear();
            settleBodyRoot = null;
            settleBody = null;
            settleBodyKey = 0;

            settleScene = SceneManager.GetSceneByName(SettleSceneName);
            if (settleScene.IsValid() && settleScene.isLoaded)
            {
                foreach (var root in settleScene.GetRootGameObjects())
                    Object.Destroy(root);
            }
            else
            {
                settleScene = SceneManager.CreateScene(SettleSceneName, new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            }

            if (!settleScene.IsValid())
                return false;

            settlePhysics = settleScene.GetPhysicsScene();
            settleStaticRoot = new GameObject("VC_SettleStatics");
            SceneManager.MoveGameObjectToScene(settleStaticRoot, settleScene);
            return true;
        }

        // Drops the static copies (they stand for cargo that may since have moved). Deactivated at once, so they are out
        // of the settle scene before Destroy gets to them at the end of the frame.
        private static void ClearSettleStatics()
        {
            foreach (var copy in SettleCopies.Values)
            {
                if (!copy)
                    continue;
                copy.SetActive(false);
                Object.Destroy(copy);
            }
            SettleCopies.Clear();
        }

        // The dynamic copy of the item: its real colliders (with their materials), mass and centre of mass.
        private static bool EnsureSettleBody(ShipItem item, ItemRigidbody body)
        {
            if (!item || !body)
                return false;

            int prefab = item.GetPrefabIndex();
            int key = prefab >= 0 ? prefab + 1 : -item.GetInstanceID();
            if (settleBodyRoot && settleBodyKey == key)
                return true;

            if (settleBodyRoot)
            {
                settleBodyRoot.SetActive(false);
                Object.Destroy(settleBodyRoot);
            }

            settleBodyRoot = new GameObject("VC_SettleBody");
            SceneManager.MoveGameObjectToScene(settleBodyRoot, settleScene);
            settleBodyRoot.layer = body.gameObject.layer;
            settleBodyKey = key;

            int copies = 0;
            foreach (var source in body.GetComponentsInChildren<Collider>(true))
            {
                if (source.isTrigger)
                    continue;
                var holder = MakeSettleHolder(source, settleBodyRoot.transform, body.transform);
                if (CopyColliderShape(source, holder, forceConvex: true))
                    copies++;
                else
                    Object.Destroy(holder);
            }

            settleBody = settleBodyRoot.AddComponent<Rigidbody>();
            var real = body.GetBody();
            if (real)
            {
                settleBody.mass = real.mass;
                settleBody.drag = real.drag;
                settleBody.angularDrag = real.angularDrag;
                settleBody.centerOfMass = real.centerOfMass;
            }
            settleBody.interpolation = RigidbodyInterpolation.None;
            settleBody.collisionDetectionMode = CollisionDetectionMode.Discrete;
            settleBody.isKinematic = false;
            settleBody.useGravity = true;
            return copies > 0;
        }

        // Static copies of everything the solver treats as an obstacle around the item at this pose (boat-local).
        private static void GatherSettleStatics(Vector3 localPosition, Quaternion localRotation)
        {
            Vector3 center = localPosition + localRotation * probe.LocalBounds.center;
            Vector3 e = probe.LocalBounds.extents;
            Vector3 extents = Vector3.zero;
            for (int i = 0; i < 3; i++)
            {
                Vector3 axis = Vector3.zero;
                axis[i] = 1f;
                Vector3 rotated = localRotation * new Vector3(e.x * axis.x, e.y * axis.y, e.z * axis.z);
                extents += new Vector3(Mathf.Abs(rotated.x), Mathf.Abs(rotated.y), Mathf.Abs(rotated.z));
            }
            extents += Vector3.one * SettleGatherMargin;

            int count = Physics.OverlapBoxNonAlloc(walkCol.TransformPoint(center), Vector3.Scale(extents, walkCol.lossyScale),
                OverlapBuffer, walkCol.rotation, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            if (count == OverlapBuffer.Length)
                CrewDebugLog.Debug(Phase, "Settle: the gather around " + Format(localPosition) + " filled the overlap buffer; some obstacles may be missing.");

            for (int i = 0; i < count; i++)
            {
                var source = OverlapBuffer[i];
                if (SettleCopies.ContainsKey(source) || !IsObstacle(source))
                    continue;

                var holder = MakeSettleHolder(source, settleStaticRoot.transform, walkCol);
                if (CopyColliderShape(source, holder, forceConvex: false))
                    SettleCopies[source] = holder;
                else
                    Object.Destroy(holder);
            }
        }

        // An empty object under parent where source is, measured in frame's space.
        private static GameObject MakeSettleHolder(Collider source, Transform parent, Transform frame)
        {
            var holder = new GameObject(source.name);
            holder.layer = source.gameObject.layer;
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = frame.InverseTransformPoint(source.transform.position);
            holder.transform.localRotation = Quaternion.Inverse(frame.rotation) * source.transform.rotation;
            Vector3 scale = source.transform.lossyScale;
            Vector3 frameScale = frame.lossyScale;
            holder.transform.localScale = new Vector3(scale.x / frameScale.x, scale.y / frameScale.y, scale.z / frameScale.z);
            return holder;
        }

        private static bool CopyColliderShape(Collider source, GameObject holder, bool forceConvex)
        {
            Collider copy;
            switch (source)
            {
                case BoxCollider box:
                    var boxCopy = holder.AddComponent<BoxCollider>();
                    boxCopy.center = box.center;
                    boxCopy.size = box.size;
                    copy = boxCopy;
                    break;
                case CapsuleCollider capsule:
                    var capsuleCopy = holder.AddComponent<CapsuleCollider>();
                    capsuleCopy.center = capsule.center;
                    capsuleCopy.radius = capsule.radius;
                    capsuleCopy.height = capsule.height;
                    capsuleCopy.direction = capsule.direction;
                    copy = capsuleCopy;
                    break;
                case SphereCollider sphere:
                    var sphereCopy = holder.AddComponent<SphereCollider>();
                    sphereCopy.center = sphere.center;
                    sphereCopy.radius = sphere.radius;
                    copy = sphereCopy;
                    break;
                case MeshCollider mesh when mesh.sharedMesh != null:
                    var meshCopy = holder.AddComponent<MeshCollider>();
                    meshCopy.convex = forceConvex || mesh.convex;
                    meshCopy.sharedMesh = mesh.sharedMesh;
                    copy = meshCopy;
                    break;
                default:
                    return false;
            }

            copy.sharedMaterial = source.sharedMaterial;
            return true;
        }

        // Puts the item's copy at a boat-local pose, at rest, ready to step.
        private static void BeginSettle(Vector3 localPosition, Quaternion localRotation)
        {
            settleBodyRoot.transform.SetPositionAndRotation(localPosition, localRotation);
            settleBody.position = localPosition;
            settleBody.rotation = localRotation;
            settleBody.velocity = Vector3.zero;
            settleBody.angularVelocity = Vector3.zero;
            settleBody.WakeUp();
            settleSteps = 0;
            settleQuiet = 0;
            settleQuietPosition = localPosition;
            settleQuietRotation = localRotation;
            settleStart = localPosition;
            settleStartRotation = localRotation;
            settleFailure = null;
            settleTimedOut = false;
        }

        // Steps the trial until the item rests, the trial fails, or the slice is spent (then Running: call again).
        private static SettleState StepSettle(bool ignoreSlice = false, int maxSteps = SettleMaxSteps)
        {
            // Gravity is shared by every physics scene; the settle scene works in the walk collider's frame.
            Vector3 gravity = Physics.gravity;
            Physics.gravity = walkCol.InverseTransformDirection(gravity);
            try
            {
                while (true)
                {
                    settlePhysics.Simulate(SettleStep);
                    settleSteps++;

                    Vector3 position = settleBody.position;
                    Vector3 travel = position - settleStart;
                    if (-travel.y > SettleMaxDrop)
                    {
                        settleFailure = "fell " + (-travel.y).ToString("0.00") + "m";
                        return SettleState.Failed;
                    }
                    if (new Vector2(travel.x, travel.z).magnitude > SettleMaxDrift)
                    {
                        settleFailure = "slid " + new Vector2(travel.x, travel.z).magnitude.ToString("0.00") + "m";
                        return SettleState.Failed;
                    }

                    Quaternion rotation = settleBody.rotation;
                    if (Vector3.Distance(position, settleQuietPosition) < SettleQuietMove
                        && Quaternion.Angle(rotation, settleQuietRotation) < SettleQuietTurn)
                    {
                        settleQuiet++;
                    }
                    else
                    {
                        settleQuiet = 0;
                        settleQuietPosition = position;
                        settleQuietRotation = rotation;
                    }

                    if (settleQuiet >= SettleQuietSteps)
                        return SettleState.Rested;

                    if (settleSteps >= maxSteps)
                    {
                        settleFailure = "still moving after " + (settleSteps * SettleStep).ToString("0.0") + "s";
                        settleTimedOut = true;
                        return SettleState.Failed;
                    }

                    if (!ignoreSlice && SliceExpired)
                        return SettleState.Running;
                }
            }
            finally
            {
                Physics.gravity = gravity;
            }
        }

        // How far the settled item is tilted from the flat pose it was dropped in.
        private static float SettleTilt(Candidate candidate)
        {
            var profile = probe.Profiles[candidate.PoseIndex];
            Vector3 localUp = Quaternion.Inverse(profile.Rotation) * Vector3.up;
            return Vector3.Angle(settleBody.rotation * localUp, Vector3.up);
        }

        // The item's bounds corners at a pose: lowest and highest point, and its footprint.
        private static void SettledExtent(Vector3 position, Quaternion rotation, out float minY, out float maxY, out Vector2 min, out Vector2 max)
        {
            minY = float.MaxValue;
            maxY = float.MinValue;
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            Vector3 c = probe.LocalBounds.center, e = probe.LocalBounds.extents;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = position + rotation * (c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z));
                minY = Mathf.Min(minY, corner.y);
                maxY = Mathf.Max(maxY, corner.y);
                min = Vector2.Min(min, new Vector2(corner.x, corner.z));
                max = Vector2.Max(max, new Vector2(corner.x, corner.z));
            }
        }

        // Whether the settled pose is one to stow at; if so, the placement (its candidate fields left for the caller).
        private static bool TryAcceptSettled(Candidate candidate, CargoArea area, out Placement placement)
        {
            placement = default(Placement);
            Vector3 position = settleBody.position;
            Quaternion rotation = settleBody.rotation;
            var profile = probe.Profiles[candidate.PoseIndex];

            float tilt = SettleTilt(candidate);
            if (tilt > MaxSettleTilt)
            {
                settleFailure = "tilted " + tilt.ToString("0") + " deg";
                return false;
            }

            // Over the painted area, in an enclosed hold, under the stack height.
            SettledExtent(position, rotation, out float minY, out float maxY, out Vector2 min, out Vector2 max);
            min += Vector2.one * SettleFootprintInset;
            max -= Vector2.one * SettleFootprintInset;
            var points = new[]
            {
                new Vector2((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f),
                min, max, new Vector2(min.x, max.y), new Vector2(max.x, min.y)
            };
            foreach (var point in points)
            {
                int ix = CargoArea.ToIndex(point.x), iz = CargoArea.ToIndex(point.y);
                if (!area.TryGetColumn(ix, iz, out var runs))
                {
                    settleFailure = "off the painted area at (" + point.x.ToString("0.00") + ", " + point.y.ToString("0.00") + ")";
                    return false;
                }

                bool found = false;
                foreach (var run in runs)
                {
                    if (run.FloorY > maxY || run.CeilingY < minY)
                        continue;
                    if (run.IsOpen)
                    {
                        settleFailure = "open to the sky at (" + point.x.ToString("0.00") + ", " + point.y.ToString("0.00") + ")";
                        return false;
                    }
                    if (maxY > area.EffectiveCeiling(run) + 0.05f)
                    {
                        settleFailure = "above the stack height";
                        return false;
                    }
                    found = true;
                    break;
                }

                if (!found)
                {
                    settleFailure = "painted only at other heights at (" + point.x.ToString("0.00") + ", " + point.y.ToString("0.00") + ")";
                    return false;
                }
            }

            // It must pass the recheck that confirming the spot will run (settling again from this exact pose), with
            // room to spare.
            BeginSettle(position, rotation);
            StepSettle(ignoreSlice: true, maxSteps: RecheckSteps);
            float drift = Vector3.Distance(settleBody.position, position);
            float turn = Quaternion.Angle(settleBody.rotation, rotation);
            settleBody.position = position;
            settleBody.rotation = rotation;
            if (drift > RecheckDrift * 0.5f || turn > RecheckTurn * 0.5f)
            {
                settleFailure = "still creeping (" + drift.ToString("0.000") + "m, " + turn.ToString("0.0") + " deg)";
                return false;
            }

            // Clear of everything in the game itself (the copies may have missed something, or cargo moved).
            MoveProbe(position, rotation);
            penetrationTolerance = SettledPenetrationTolerance;
            try
            {
                lastSweepHit = null;
                if (StartsBlocked(out _))
                {
                    settleFailure = "blocked in the game by " + lastSweepHit;
                    return false;
                }
            }
            finally
            {
                penetrationTolerance = StartPenetrationTolerance;
            }

            placement = new Placement
            {
                PoseLabel = profile.Pose.Label + ", settled " + tilt.ToString("0") + " deg",
                Position = position,
                Rotation = rotation,
                RestBottomY = minY,
                SideContacts = CountSideContacts(),
                Settled = true
            };
            return true;
        }

        // Confirms a settled spot (inside ValidatePose, with the probe acquired and physics entered): the item is still
        // clear there, and settling again from that pose it stays put.
        private static bool RecheckSettled(ShipItem item, ItemRigidbody body, Vector3 position, Quaternion rotation, out string detail)
        {
            MoveProbe(position, rotation);
            penetrationTolerance = SettledPenetrationTolerance;
            try
            {
                lastSweepHit = null;
                if (StartsBlocked(out _))
                {
                    detail = "settled spot blocked by " + lastSweepHit;
                    return false;
                }
            }
            finally
            {
                penetrationTolerance = StartPenetrationTolerance;
            }

            if (!EnsureSettleScene() || !EnsureSettleBody(item, body))
            {
                detail = "can't simulate the item";
                return false;
            }

            ClearSettleStatics();
            try
            {
                GatherSettleStatics(position, rotation);
                BeginSettle(position, rotation);
                var state = StepSettle(ignoreSlice: true, maxSteps: RecheckSteps);
                float drift = Vector3.Distance(settleBody.position, position);
                float turn = Quaternion.Angle(settleBody.rotation, rotation);
                detail = "settled recheck " + state + " drift " + drift.ToString("0.000") + "m turn " + turn.ToString("0.0") + " deg"
                    + (settleFailure != null && state == SettleState.Failed ? " (" + settleFailure + ")" : "");
                // Still creeping at the end of the recheck's short run is fine as long as it hasn't gone anywhere.
                bool wentAway = state == SettleState.Failed && !settleTimedOut;
                return !wentAway && drift <= RecheckDrift && turn <= RecheckTurn;
            }
            finally
            {
                // The statics a solve in progress gathered are gone; it gathers again on its next trial.
                ClearSettleStatics();
            }
        }
    }
}
