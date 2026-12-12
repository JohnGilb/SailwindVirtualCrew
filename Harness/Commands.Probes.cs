using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Feature probes (Phase 3): body pose, texture capture (maps, ledgers, any RenderTexture), and
    /// placement (ground under an object, what it overlaps). Each also has a C# helper for scenarios.
    /// </summary>
    internal static partial class Commands
    {
        // ---------------------------------------------------------------- pose

        internal sealed class PoseInfo
        {
            public string Body, Rig, Posture;
            public float Height, SpineUp = float.NaN;
            public Vector3 BoundsCenter, BoundsSize;
            public Vector3? Head, Hips, Feet;
            public string Bed;
            public float HipsToBed = float.NaN, HipsAboveBedTop = float.NaN;
            public List<object> Bones;

            public Dictionary<string, object> ToDict() => new Dictionary<string, object>
            {
                { "body", Body }, { "rig", Rig }, { "posture", Posture }, { "height", Height },
                { "spineUp", float.IsNaN(SpineUp) ? null : (object)SpineUp },
                { "boundsCenter", BoundsCenter }, { "boundsSize", BoundsSize },
                { "head", Head }, { "hips", Hips }, { "feet", Feet },
                { "bed", Bed }, { "hipsToBed", float.IsNaN(HipsToBed) ? null : (object)HipsToBed },
                { "hipsAboveBedTop", float.IsNaN(HipsAboveBedTop) ? null : (object)HipsAboveBedTop },
                { "bones", Bones },
            };
        }

        /// <summary>
        /// Bone by name. Searches the skinned-mesh skeleton first (mesh groups such as "HeadCoverings" would
        /// otherwise match "head"), exact names before substrings.
        /// </summary>
        private static Transform FindBone(Transform root, params string[] names)
        {
            var skeleton = new List<Transform>();
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.rootBone) skeleton.AddRange(smr.rootBone.GetComponentsInChildren<Transform>(true));
                skeleton.AddRange(smr.bones.Where(b => b));
            }
            skeleton = skeleton.Distinct().ToList();
            IEnumerable<Transform>[] pools = skeleton.Count > 0
                ? new IEnumerable<Transform>[] { skeleton }
                : new IEnumerable<Transform>[] { root.GetComponentsInChildren<Transform>(true) };
            foreach (var pool in pools)
            {
                foreach (string n in names)
                {
                    Transform t = pool.FirstOrDefault(x => x.name.Equals(n, StringComparison.OrdinalIgnoreCase));
                    if (t) return t;
                }
                foreach (string n in names)
                {
                    Transform t = pool.FirstOrDefault(x => x.name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (t) return t;
                }
            }
            return null;
        }

        /// <summary>
        /// Posture of a body: rendered bounds, head/hips/feet from a humanoid Animator or by bone name, how
        /// upright the spine is (spineUp: 1 standing, ~0 lying), and where the hips are relative to a bed.
        /// </summary>
        internal static PoseInfo MeasurePose(GameObject body, Component bed = null, bool bones = false)
        {
            var info = new PoseInfo { Body = Path(body.transform) };
            var rends = body.GetComponentsInChildren<Renderer>().Where(x => x.enabled && x.gameObject.activeInHierarchy && x.GetType().Name != "ParticleSystemRenderer").ToList();
            if (rends.Count > 0)
            {
                Bounds b = rends[0].bounds;
                foreach (Renderer x in rends) b.Encapsulate(x.bounds);
                info.BoundsCenter = b.center; info.BoundsSize = b.size; info.Height = b.size.y;
            }

            Transform head = null, hips = null, lf = null, rf = null;
            Animator anim = body.GetComponentInChildren<Animator>();
            if (anim && anim.isHuman)
            {
                info.Rig = "humanoid";
                head = anim.GetBoneTransform(HumanBodyBones.Head);
                hips = anim.GetBoneTransform(HumanBodyBones.Hips);
                lf = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
                rf = anim.GetBoneTransform(HumanBodyBones.RightFoot);
            }
            if (!head || !hips)
            {
                info.Rig = anim ? "generic" : "none";
                head = head ? head : FindBone(body.transform, "Head", "Neck");
                hips = hips ? hips : FindBone(body.transform, "Hips", "Pelvis");
                lf = lf ? lf : FindBone(body.transform, "Ankle_L", "Foot_L", "LeftFoot", "l_foot");
                rf = rf ? rf : FindBone(body.transform, "Ankle_R", "Foot_R", "RightFoot", "r_foot");
            }
            if (head) info.Head = head.position;
            if (hips) info.Hips = hips.position;
            if (lf || rf) info.Feet = lf && rf ? (lf.position + rf.position) * 0.5f : (lf ? lf.position : rf.position);
            if (head && hips && (head.position - hips.position).sqrMagnitude > 1e-4f)
                info.SpineUp = Vector3.Dot((head.position - hips.position).normalized, Vector3.up);

            // Posture from the spine when bones are known, otherwise from the rendered height.
            if (!float.IsNaN(info.SpineUp))
                info.Posture = info.SpineUp > 0.8f ? (info.Height > 1.3f ? "standing" : "sitting") : info.SpineUp < 0.45f ? "lying" : "reclined";
            else
                info.Posture = info.Height > 1.3f ? "upright" : info.Height < 0.9f ? "low" : "unclear";

            if (bed)
            {
                info.Bed = Path(bed.transform);
                Vector3 hp = info.Hips ?? info.BoundsCenter;
                var cols = bed.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToList();
                if (cols.Count > 0)
                {
                    info.HipsToBed = cols.Min(c => Vector3.Distance(hp, c.ClosestPoint(hp)));
                    info.HipsAboveBedTop = hp.y - cols.Max(c => c.bounds.max.y);
                }
                else
                {
                    // Items aboard keep their working collider on the walk-col copy; use the bed's rendered bounds.
                    var bedRends = bed.GetComponentsInChildren<Renderer>().Where(x => x.enabled).ToList();
                    if (bedRends.Count > 0)
                    {
                        Bounds bb = bedRends[0].bounds;
                        foreach (var x in bedRends) bb.Encapsulate(x.bounds);
                        info.HipsToBed = Vector3.Distance(hp, bb.ClosestPoint(hp));
                        info.HipsAboveBedTop = hp.y - bb.max.y;
                    }
                    else info.HipsToBed = Vector3.Distance(hp, bed.transform.position);
                }
            }

            if (bones)
            {
                info.Bones = body.GetComponentsInChildren<Transform>().Take(250).Select(t => (object)new Dictionary<string, object>
                {
                    { "name", t.name }, { "position", t.position }, { "localEuler", t.localEulerAngles },
                }).ToList();
            }
            return info;
        }

        private static IEnumerator Pose(Args a, Reply r)
        {
            GameObject body = ResolveObject(a.Str("target") ?? "");
            if (!body) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
            Component bed = null;
            if (a.Has("bed"))
            {
                GameObject b = ResolveObject(a.Str("bed"));
                if (!b) { r.Error = "no GameObject matches bed '" + a.Str("bed") + "'"; yield break; }
                bed = b.transform;
            }
            yield return null;
            r.Result = MeasurePose(body, bed, a.Bool("bones", false)).ToDict();
        }

        // ---------------------------------------------------------------- texture capture

        /// <summary>Copy any texture (RenderTexture, unreadable Texture2D) to a PNG via a blit.</summary>
        internal static string SaveTexturePng(Texture tex, string name, int maxSize = 2048)
        {
            int w = tex.width, h = tex.height;
            float scale = Mathf.Min(1f, (float)maxSize / Mathf.Max(w, h));
            int tw = Mathf.Max(1, Mathf.RoundToInt(w * scale)), th = Mathf.Max(1, Mathf.RoundToInt(h * scale));
            var rt = RenderTexture.GetTemporary(tw, th, 0, RenderTextureFormat.ARGB32);
            RenderTexture prev = RenderTexture.active;
            Texture2D outTex = null;
            try
            {
                Graphics.Blit(tex, rt);
                RenderTexture.active = rt;
                outTex = new Texture2D(tw, th, TextureFormat.RGBA32, false);
                outTex.ReadPixels(new Rect(0, 0, tw, th), 0, 0);
                outTex.Apply();
                Directory.CreateDirectory(ShotDir);
                string file = System.IO.Path.Combine(ShotDir, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + (++_shotCounter).ToString("000") + "-" + SanitizeFileName(name) + ".png");
                File.WriteAllBytes(file, outTex.EncodeToPNG());
                return file;
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (outTex) UnityEngine.Object.Destroy(outTex);
            }
        }

        private static IEnumerator TextureCmd(Args a, Reply r)
        {
            GameObject go = ResolveObject(a.Str("target") ?? "");
            if (!go) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
            var rend = go.GetComponentInChildren<Renderer>();
            Camera camOnObject = go.GetComponentInChildren<Camera>();
            Texture tex = null;
            string source;
            if (a.Has("property") || rend)
            {
                if (!rend) { r.Error = Path(go.transform) + " has no Renderer"; yield break; }
                Material[] mats = rend.sharedMaterials;
                int mi = a.Int("material", 0);
                if (mi < 0 || mi >= mats.Length || !mats[mi]) { r.Error = "material index " + mi + " out of range (" + mats.Length + ")"; yield break; }
                string prop = a.Str("property");
                tex = prop != null ? mats[mi].GetTexture(prop) : mats[mi].mainTexture;
                if (!tex && prop == null)
                {
                    // First texture property that is set.
                    foreach (string p in new[] { "_MainTex", "_BaseMap", "_EmissionMap", "_DetailAlbedoMap" })
                        if (mats[mi].HasProperty(p) && mats[mi].GetTexture(p)) { tex = mats[mi].GetTexture(p); prop = p; break; }
                }
                source = Path(rend.transform) + " material[" + mi + "] " + (mats[mi].name) + (prop != null ? " " + prop : " mainTexture");
            }
            else if (camOnObject && camOnObject.targetTexture)
            {
                tex = camOnObject.targetTexture;
                source = Path(camOnObject.transform) + " camera targetTexture";
            }
            else { r.Error = Path(go.transform) + " has no renderer or camera target texture"; yield break; }
            if (!tex) { r.Error = "no texture at " + source; yield break; }
            yield return new WaitForEndOfFrame();
            string file = SaveTexturePng(tex, a.Str("name", go.name), a.Int("maxSize", 2048));
            r.Result = new Dictionary<string, object>
            {
                { "path", file }, { "source", source }, { "texture", tex.name }, { "type", tex.GetType().Name },
                { "width", tex.width }, { "height", tex.height },
            };
        }

        // ---------------------------------------------------------------- placement

        internal static Dictionary<string, object> MeasurePlacement(GameObject go, float probeDown = 5f)
        {
            Bounds b;
            var rends = go.GetComponentsInChildren<Renderer>().Where(x => x.enabled).ToList();
            var cols = go.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToList();
            if (rends.Count > 0) { b = rends[0].bounds; foreach (var x in rends) b.Encapsulate(x.bounds); }
            else if (cols.Count > 0) { b = cols[0].bounds; foreach (var c in cols) b.Encapsulate(c.bounds); }
            else b = new Bounds(go.transform.position, Vector3.one * 0.5f);

            // Ground: first non-trigger hit below the object's footprint centre that is not the object itself.
            Vector3 start = new Vector3(b.center.x, b.max.y + 0.05f, b.center.z);
            RaycastHit ground = Physics.RaycastAll(start, Vector3.down, b.size.y + probeDown, ~0, QueryTriggerInteraction.Ignore)
                .Where(h => !h.collider.transform.IsChildOf(go.transform))
                .OrderBy(h => h.distance).FirstOrDefault();
            bool hasGround = ground.collider != null;

            // Overlaps: solid colliders intersecting a slightly shrunken bounds box (touching the floor is not an overlap).
            Vector3 half = Vector3.Max(b.extents - new Vector3(0.05f, 0.1f, 0.05f), Vector3.one * 0.01f);
            var overlaps = Physics.OverlapBox(b.center + Vector3.up * 0.05f, half, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)
                .Where(c => !c.transform.IsChildOf(go.transform) && !go.transform.IsChildOf(c.transform))
                .Select(c => (object)Path(c.transform)).Distinct().Take(30).ToList();

            return new Dictionary<string, object>
            {
                { "target", Path(go.transform) },
                { "boundsCenter", b.center }, { "boundsSize", b.size }, { "feetY", b.min.y },
                { "ground", hasGround ? Path(ground.collider.transform) : null },
                { "groundY", hasGround ? (object)ground.point.y : null },
                { "gapToGround", hasGround ? (object)(b.min.y - ground.point.y) : null },
                { "groundSlope", hasGround ? (object)Vector3.Angle(ground.normal, Vector3.up) : null },
                { "overlaps", overlaps },
            };
        }

        private static IEnumerator Placement(Args a, Reply r)
        {
            GameObject go = ResolveObject(a.Str("target") ?? "");
            if (!go) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
            yield return new WaitForFixedUpdate();
            r.Result = MeasurePlacement(go, a.Float("probeDown", 5f));
        }
    }
}
