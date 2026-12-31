using System;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// The skeleton a citizen's body is built on: 17 bones instead of the game's 80, at the joints of the game's own
    /// "Modular NPC" rig. Every character mesh in the game is bound to that rig in the same T-pose (centimetres, feet on
    /// the ground, facing +z, right arm along +x), so the joints are constants. Each bone's axes are the body's own
    /// (right, up, forward) in the T-pose, which keeps the posing code in <see cref="CitizenBody"/> plain.
    /// </summary>
    internal static class CitizenRig
    {
        internal const int Hips = 0, Spine = 1, Chest = 2, Neck = 3, Head = 4;
        internal const int ArmL = 5, ForearmL = 6, HandL = 7, ArmR = 8, ForearmR = 9, HandR = 10;
        internal const int ThighL = 11, ShinL = 12, FootL = 13, ThighR = 14, ShinR = 15, FootR = 16;
        internal const int Count = 17;

        internal static readonly string[] Names =
        {
            "Hips", "Spine", "Chest", "Neck", "Head",
            "ArmL", "ForearmL", "HandL", "ArmR", "ForearmR", "HandR",
            "ThighL", "ShinL", "FootL", "ThighR", "ShinR", "FootR",
        };

        internal static readonly int[] Parents =
        {
            -1, Hips, Spine, Chest, Neck,
            Chest, ArmL, ForearmL, Chest, ArmR, ForearmR,
            Hips, ThighL, ShinL, Hips, ThighR, ShinR,
        };

        /// <summary>Joint positions in the T-pose, metres.</summary>
        internal static readonly Vector3[] Joints =
        {
            new Vector3(0f, 0.8763f, 0f),
            new Vector3(0f, 0.9790f, -0.0155f),
            new Vector3(0f, 1.3375f, -0.0327f),
            new Vector3(0f, 1.4490f, -0.0242f),
            new Vector3(0f, 1.5691f, -0.0048f),
            new Vector3(-0.1910f, 1.3904f, -0.0484f),
            new Vector3(-0.5292f, 1.3609f, -0.0532f),
            new Vector3(-0.7996f, 1.3609f, -0.0342f),
            new Vector3(0.1910f, 1.3904f, -0.0484f),
            new Vector3(0.5292f, 1.3609f, -0.0532f),
            new Vector3(0.7996f, 1.3609f, -0.0342f),
            new Vector3(-0.0990f, 0.8316f, -0.0205f),
            new Vector3(-0.1116f, 0.4325f, -0.0205f),
            new Vector3(-0.1144f, 0.0557f, -0.0369f),
            new Vector3(0.0990f, 0.8316f, -0.0205f),
            new Vector3(0.1116f, 0.4325f, -0.0205f),
            new Vector3(0.1144f, 0.0557f, -0.0369f),
        };

        internal static readonly Matrix4x4[] Bindposes = BuildBindposes();

        private static Matrix4x4[] BuildBindposes()
        {
            var m = new Matrix4x4[Count];
            for (int i = 0; i < Count; i++)
                m[i] = Matrix4x4.Translate(-Joints[i]);
            return m;
        }

        /// <summary>The citizen bone a bone of the game's rig moves with (fingers with the hand, eyes with the head, and so on).</summary>
        internal static int BoneFor(string gameBone)
        {
            if (string.IsNullOrEmpty(gameBone))
                return Hips;
            bool left = gameBone.IndexOf("_L", StringComparison.Ordinal) >= 0;
            if (gameBone.StartsWith("Hips", StringComparison.Ordinal)) return Hips;
            if (gameBone == "Spine_03") return Chest;
            if (gameBone.StartsWith("Spine", StringComparison.Ordinal)) return Spine;
            if (gameBone == "Neck") return Neck;
            if (gameBone.StartsWith("Head", StringComparison.Ordinal) || gameBone.StartsWith("Eye", StringComparison.Ordinal)) return Head;
            if (gameBone.StartsWith("Shoulder_Attachment", StringComparison.Ordinal)) return left ? ArmL : ArmR;
            if (gameBone.StartsWith("Shoulder", StringComparison.Ordinal)) return left ? ArmL : ArmR;
            if (gameBone.StartsWith("Elbow", StringComparison.Ordinal)) return left ? ForearmL : ForearmR;
            if (gameBone.StartsWith("Hand", StringComparison.Ordinal)) return left ? HandL : HandR;
            if (IsFinger(gameBone)) return IsRightFinger(gameBone) ? HandR : HandL;
            if (gameBone.StartsWith("UpperLeg", StringComparison.Ordinal)) return left ? ThighL : ThighR;
            if (gameBone.StartsWith("LowerLeg", StringComparison.Ordinal) || gameBone.StartsWith("Knee", StringComparison.Ordinal)) return left ? ShinL : ShinR;
            if (gameBone.StartsWith("Ankle", StringComparison.Ordinal) || gameBone.StartsWith("Ball", StringComparison.Ordinal)
                || gameBone.StartsWith("Toes", StringComparison.Ordinal)) return left ? FootL : FootR;
            return Chest;   // clavicles, back, cape and chest attachments
        }

        /// <summary>"Thumb_01", "IndexFinger_02", "Finger_03"; the right hand's carry a " 1".</summary>
        internal static bool IsFinger(string bone) =>
            bone.IndexOf("Finger", StringComparison.Ordinal) >= 0 || bone.StartsWith("Thumb", StringComparison.Ordinal);

        internal static bool IsRightFinger(string bone) => bone.EndsWith(" 1", StringComparison.Ordinal);
    }

    /// <summary>One mesh of the game's modular characters, read back: vertices in metres on <see cref="CitizenRig"/>'s bones.</summary>
    internal sealed class CitizenPart
    {
        internal Vector3[] Vertices;
        internal Vector3[] Normals;
        internal Vector2[] Uv;
        internal int[] Triangles;
        internal BoneWeight[] Weights;
    }

    /// <summary>
    /// Reads the game's character meshes, which aren't CPU-readable: a <see cref="SkinnedMeshRenderer"/> bakes them into
    /// a mesh that is. Baking again with a bone moved shows how far each vertex follows it, which is that bone's weight,
    /// so a part can be rebound to our own skeleton and parts from several characters merged into a single mesh.
    /// Each part is read once and takes a fraction of a millisecond.
    /// </summary>
    internal sealed class CitizenPartReader
    {
        private const float CmToM = 0.01f;
        // How far a bone is moved to read its weights (cm).
        private const float Probe = 100f;
        // The game's hands are spread flat; each finger joint is bent this much (degrees), for hands at rest and on mugs.
        private const float FingerCurl = 24f;
        private const float ThumbCurl = 8f;

        private readonly Dictionary<Mesh, CitizenPart> _parts = new Dictionary<Mesh, CitizenPart>();
        private readonly List<Transform> _dummies = new List<Transform>();
        private readonly List<Vector3> _rest = new List<Vector3>();
        private readonly List<Vector3> _moved = new List<Vector3>();
        private readonly List<Vector3> _normals = new List<Vector3>();
        private readonly List<Vector2> _uv = new List<Vector2>();
        private GameObject _host;
        private SkinnedMeshRenderer _renderer;
        private Mesh _baked;

        internal int Count => _parts.Count;

        internal bool Has(Mesh mesh) => mesh && _parts.ContainsKey(mesh);

        /// <summary>The part for a character's mesh, read now if it hasn't been; null when it can't be read.</summary>
        internal CitizenPart Read(SkinnedMeshRenderer source)
        {
            var mesh = source ? source.sharedMesh : null;
            if (!mesh)
                return null;
            if (_parts.TryGetValue(mesh, out var part))
                return part;
            try
            {
                part = Extract(mesh, source.bones);
            }
            catch (Exception e)
            {
                CrewDebugLog.Warn("Citizens", "Couldn't read '" + mesh.name + "': " + e.Message);
            }
            _parts[mesh] = part;   // null too: not tried again
            return part;
        }

        internal void Destroy()
        {
            _parts.Clear();
            _dummies.Clear();
            if (_host) UnityEngine.Object.Destroy(_host);
            if (_baked) UnityEngine.Object.Destroy(_baked);
            _host = null;
            _baked = null;
            _renderer = null;
        }

        private CitizenPart Extract(Mesh mesh, Transform[] sourceBones)
        {
            var bind = mesh.bindposes;
            int n = bind.Length;
            if (n == 0 || sourceBones == null || sourceBones.Length < n || mesh.vertexCount == 0)
                return null;
            var names = new string[n];
            var rest = new Matrix4x4[n];
            for (int i = 0; i < n; i++)
            {
                names[i] = sourceBones[i] ? sourceBones[i].name : "";
                rest[i] = bind[i].inverse;
            }
            if (InMetres(names, rest)) ToTPose(names, rest);
            else PutOnRig(names, rest);

            EnsureHost(n);
            var bones = new Transform[n];
            for (int i = 0; i < n; i++)
            {
                bones[i] = _dummies[i];
                Pose(bones[i], rest[i]);
            }
            _renderer.sharedMesh = mesh;
            _renderer.bones = bones;
            _renderer.rootBone = null;

            Bake(_rest);
            int count = _rest.Count;
            var weight = new float[count * CitizenRig.Count];
            // Three bones a bake: one moved along each axis.
            for (int first = 0; first < n; first += 3)
            {
                for (int k = 0; k < 3 && first + k < n; k++)
                    bones[first + k].localPosition += Axis(k) * Probe;
                Bake(_moved);
                for (int k = 0; k < 3 && first + k < n; k++)
                {
                    int bone = CitizenRig.BoneFor(names[first + k]);
                    for (int v = 0; v < count; v++)
                        weight[v * CitizenRig.Count + bone] += Mathf.Max(0f, (_moved[v][k] - _rest[v][k]) / Probe);
                    Pose(bones[first + k], rest[first + k]);
                }
            }

            CurlFingers(names, rest, bones);
            Bake(_moved);
            _baked.GetNormals(_normals);
            _baked.GetUVs(0, _uv);

            var part = new CitizenPart
            {
                Vertices = new Vector3[count],
                Normals = new Vector3[count],
                Uv = new Vector2[count],
                Triangles = _baked.triangles,
                Weights = new BoneWeight[count],
            };
            for (int v = 0; v < count; v++)
            {
                part.Vertices[v] = _moved[v] * CmToM;
                part.Normals[v] = v < _normals.Count ? _normals[v].normalized : Vector3.up;
                part.Uv[v] = v < _uv.Count ? _uv[v] : Vector2.zero;
                part.Weights[v] = TopTwo(weight, v * CitizenRig.Count);
            }
            return part;
        }

        // One of the game's meshes (Chr_Torso_Female_20) was made 11 m to the side of the rig and 1.4 m under it, its own
        // bones with it. The game's skinning hides that; ours would leave the torso over there.
        private static void PutOnRig(string[] names, Matrix4x4[] rest)
        {
            int hips = Array.IndexOf(names, "Hips");
            if (hips < 0)
                return;
            Vector3 off = (Vector3)rest[hips].GetColumn(3) - CitizenRig.Joints[CitizenRig.Hips] / CmToM;
            if (off.sqrMagnitude < 1f)
                return;
            for (int i = 0; i < rest.Length; i++)
                rest[i] = Matrix4x4.Translate(-off) * rest[i];
        }

        // Clothes another mod makes in code (Cape Mercy's coats, mittens, trousers and boots) are in metres, not centimetres.
        private static bool InMetres(string[] names, Matrix4x4[] rest)
        {
            int hips = Array.IndexOf(names, "Hips"), spine = Array.IndexOf(names, "Spine_01");
            return hips >= 0 && spine >= 0 && (rest[hips].GetColumn(3) - rest[spine].GetColumn(3)).magnitude < 1f;
        }

        // Those are also cut with the arms hanging: each arm is brought out to where the game's clothes have it.
        private static void ToTPose(string[] names, Matrix4x4[] rest)
        {
            var from = new Vector3[names.Length];
            for (int i = 0; i < names.Length; i++) from[i] = rest[i].GetColumn(3);
            foreach (string side in new[] { "_L", "_R" })
            {
                int arm = Array.IndexOf(names, "Shoulder" + side), forearm = Array.IndexOf(names, "Elbow" + side), hand = Array.IndexOf(names, "Hand" + side);
                if (arm < 0 || forearm < 0 || hand < 0)
                    continue;
                Quaternion upper = Turn(from[arm], from[forearm], "Shoulder" + side, "Elbow" + side);
                Quaternion lower = Turn(from[forearm], from[hand], "Elbow" + side, "Hand" + side);
                rest[arm] = Moved(from[arm], upper, "Shoulder" + side) * rest[arm];
                rest[forearm] = Moved(from[forearm], lower, "Elbow" + side) * rest[forearm];
                rest[hand] = Moved(from[hand], lower, "Hand" + side) * rest[hand];
            }
            for (int i = 0; i < rest.Length; i++)
                rest[i] = Matrix4x4.Scale(Vector3.one / CmToM) * rest[i];
        }

        private static Vector3 Joint(string bone) => CitizenRig.Joints[CitizenRig.BoneFor(bone)];

        private static Quaternion Turn(Vector3 from, Vector3 to, string bone, string next) =>
            Quaternion.FromToRotation(to - from, Joint(next) - Joint(bone));

        private static Matrix4x4 Moved(Vector3 from, Quaternion turn, string bone) =>
            Matrix4x4.Translate(Joint(bone)) * Matrix4x4.Rotate(turn) * Matrix4x4.Translate(-from);

        // The game skins with two bones a vertex.
        private static BoneWeight TopTwo(float[] weight, int at)
        {
            int a = 0, b = 0;
            float wa = -1f, wb = -1f;
            for (int i = 0; i < CitizenRig.Count; i++)
            {
                float w = weight[at + i];
                if (w > wa) { b = a; wb = wa; a = i; wa = w; }
                else if (w > wb) { b = i; wb = w; }
            }
            if (wa <= 0f)
                return new BoneWeight { boneIndex0 = CitizenRig.Chest, weight0 = 1f };
            wb = Mathf.Max(0f, wb);
            float sum = wa + wb;
            return new BoneWeight { boneIndex0 = a, weight0 = wa / sum, boneIndex1 = b, weight1 = wb / sum };
        }

        private static void CurlFingers(string[] names, Matrix4x4[] rest, Transform[] bones)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (!CitizenRig.IsFinger(names[i]))
                    continue;
                // Every joint up the same finger turns this one too, each about its own place in the T-pose.
                string finger = names[i].Substring(0, names[i].IndexOf('_'));
                bool right = CitizenRig.IsRightFinger(names[i]);
                float degrees = (finger == "Thumb" ? ThumbCurl : FingerCurl) * (right ? -1f : 1f);
                int joint = names[i][finger.Length + 2] - '0';
                Matrix4x4 m = Matrix4x4.identity;
                for (int j = 1; j <= joint; j++)
                {
                    int at = Array.IndexOf(names, finger + "_0" + j + (right ? " 1" : ""));
                    if (at < 0)
                        continue;
                    Vector3 pivot = rest[at].GetColumn(3);
                    m = m * Matrix4x4.Translate(pivot) * Matrix4x4.Rotate(Quaternion.AngleAxis(degrees, Vector3.forward)) * Matrix4x4.Translate(-pivot);
                }
                Pose(bones[i], m * rest[i]);
            }
        }

        private void Bake(List<Vector3> into)
        {
            _renderer.BakeMesh(_baked);
            _baked.GetVertices(into);
        }

        private void EnsureHost(int bones)
        {
            if (!_host)
            {
                _host = new GameObject("VC_CitizenMeshReader");
                _renderer = _host.AddComponent<SkinnedMeshRenderer>();
                _renderer.enabled = false;
                _renderer.quality = SkinQuality.Bone4;
                _baked = new Mesh { name = "VC_CitizenBake" };
                _dummies.Clear();
            }
            while (_dummies.Count < bones)
            {
                var t = new GameObject("VC_CitizenMeshBone").transform;
                t.SetParent(_host.transform, false);
                _dummies.Add(t);
            }
        }

        private static void Pose(Transform t, Matrix4x4 m)
        {
            t.localPosition = m.GetColumn(3);
            t.localRotation = m.rotation;
            t.localScale = m.lossyScale;   // 1 but for clothes that aren't the game's
        }

        private static Vector3 Axis(int k) => k == 0 ? Vector3.right : k == 1 ? Vector3.up : Vector3.forward;
    }
}
