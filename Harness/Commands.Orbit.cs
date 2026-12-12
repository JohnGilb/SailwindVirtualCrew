using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>Observer rig: several views around one subject composed into a single contact sheet.</summary>
    internal static partial class Commands
    {
        /// <summary>
        /// The enabled cameras Unity draws after <paramref name="cam"/>. Cameras of equal depth draw in the order
        /// they were registered, and giving a camera a target texture and taking it away again registers it anew,
        /// at the end. The game's UI camera has the main camera's depth and only clears depth, so once the main
        /// camera has been rendered into a texture it draws last and its skybox wipes out the pause menu and the
        /// Tab panel. See <see cref="RestoreDrawOrder"/>.
        /// </summary>
        internal static List<Camera> CamerasDrawnAfter(Camera cam)
        {
            var after = new List<Camera>();
            if (!cam)
                return after;
            Camera[] all = Camera.allCameras;
            int index = Array.IndexOf(all, cam);
            for (int i = index + 1; index >= 0 && i < all.Length; i++)
                after.Add(all[i]);
            return after;
        }

        /// <summary>Registers these cameras anew, in order, so they draw after the camera again.</summary>
        internal static void RestoreDrawOrder(List<Camera> drawnAfter)
        {
            foreach (Camera c in drawnAfter)
            {
                if (!c || !c.enabled)
                    continue;
                c.enabled = false;
                c.enabled = true;
            }
        }

        /// <summary>
        /// Render the real main camera (with its image effects) from a temporary pose into a new
        /// texture. Caller destroys the texture. Must run after WaitForEndOfFrame.
        /// </summary>
        internal static Texture2D RenderMainCameraAt(Vector3 pos, Quaternion rot, float? fov, int width, int height, float flash = 0f)
        {
            Camera cam = Camera.main;
            List<Camera> drawnAfter = CamerasDrawnAfter(cam);
            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            RenderTexture prevTarget = cam.targetTexture, prevActive = RenderTexture.active;
            float prevFov = cam.fieldOfView;
            Vector3 prevPos = cam.transform.position;
            Quaternion prevRot = cam.transform.rotation;
            GameObject flashLight = flash > 0f ? CreateFlash(pos, flash) : null;
            try
            {
                cam.transform.SetPositionAndRotation(pos, rot);
                if (fov.HasValue) cam.fieldOfView = fov.Value;
                cam.targetTexture = rt;
                cam.aspect = (float)width / height;
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                return tex;
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RestoreDrawOrder(drawnAfter);
                cam.ResetAspect();
                cam.fieldOfView = prevFov;
                cam.transform.SetPositionAndRotation(prevPos, prevRot);
                RenderTexture.active = prevActive;
                RenderTexture.ReleaseTemporary(rt);
                if (flashLight) UnityEngine.Object.DestroyImmediate(flashLight);
            }
        }

        /// <summary>Temporary point light at the camera so night and below-deck subjects are visible.</summary>
        internal static GameObject CreateFlash(Vector3 at, float intensity)
        {
            var go = new GameObject("VCHarness.Flash");
            go.transform.position = at;
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 25f;
            light.intensity = intensity;
            light.shadows = LightShadows.None;
            light.renderMode = LightRenderMode.ForcePixel;
            return go;
        }

        private static IEnumerator Orbit(Args a, Reply r)
        {
            if (!Camera.main) { r.Error = "no main camera"; yield break; }
            GameObject target = ResolveObject(a.Str("target") ?? "");
            if (!target) { r.Error = "no GameObject matches '" + a.Str("target") + "'"; yield break; }
            int count = Mathf.Clamp(a.Int("count", 4), 1, 16);
            int columns = Mathf.Clamp(a.Int("columns", count <= 4 ? 2 : 4), 1, count);
            int rows = (count + columns - 1) / columns;
            int w = a.Int("tileWidth", 640), h = a.Int("tileHeight", 360);
            float dist = a.Float("distance", 6f), elevation = a.Float("elevation", 20f), start = a.Float("startAzimuth", 0f);
            float? fov = a.Has("fov") ? a.Float("fov") : (float?)null;
            // Azimuths are relative to the target's facing unless world:true.
            float baseYaw = a.Bool("world", false) ? 0f : target.transform.eulerAngles.y;
            Vector3 focus = target.transform.position + (a.Vec3("targetOffset") ?? Vector3.zero);

            yield return new WaitForEndOfFrame();
            const int gap = 4;
            var sheet = new Texture2D(columns * w + (columns - 1) * gap, rows * h + (rows - 1) * gap, TextureFormat.RGB24, false);
            var fill = new Color32[sheet.width * sheet.height];
            for (int i = 0; i < fill.Length; i++) fill[i] = new Color32(32, 32, 32, 255);
            sheet.SetPixels32(fill);

            var views = new List<object>();
            for (int i = 0; i < count; i++)
            {
                float az = start + 360f / count * i;
                Quaternion orbit = Quaternion.Euler(elevation, baseYaw + az, 0f);
                Vector3 pos = focus + orbit * Vector3.back * dist;
                Quaternion rot = Quaternion.LookRotation(focus - pos, Vector3.up);
                Texture2D tile = RenderMainCameraAt(pos, rot, fov, w, h, a.Float("flash", 0f));
                int col = i % columns, row = i / columns;
                // Texture rows start at the bottom; put view 0 at the top-left.
                int x = col * (w + gap), y = sheet.height - (row + 1) * h - row * gap;
                sheet.SetPixels(x, y, w, h, tile.GetPixels());
                UnityEngine.Object.Destroy(tile);
                views.Add(new Dictionary<string, object> { { "index", i }, { "azimuth", az }, { "cameraPosition", pos } });
            }
            sheet.Apply();
            Directory.CreateDirectory(ShotDir);
            string file = System.IO.Path.Combine(ShotDir,
                DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + (++_shotCounter).ToString("000") + "-" + SanitizeFileName(a.Str("name", "orbit")) + ".png");
            File.WriteAllBytes(file, sheet.EncodeToPNG());
            int sw = sheet.width, sh = sheet.height;
            UnityEngine.Object.Destroy(sheet);
            r.Result = new Dictionary<string, object>
            {
                { "path", file }, { "width", sw }, { "height", sh }, { "target", Path(target.transform) },
                { "layout", columns + "x" + rows + ", row-major from top-left; azimuth 0 = behind the target (looking along its forward) unless world:true" },
                { "views", views },
            };
        }
    }
}
