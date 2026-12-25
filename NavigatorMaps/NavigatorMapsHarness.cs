using System;
using System.IO;
using System.Linq;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// Validation harness hooks for navigator maps (public, so `eval` snippets can call them; the rest is internal).
    /// Not used by the mod itself.
    /// </summary>
    public static class NavigatorMapsHarness
    {
        private static NavigatorMapService Service => NavigatorMapService.Instance;

        public static string Status()
        {
            var s = Service;
            var mgr = VirtualCrewManager.Instance;
            if (s == null || mgr == null) return "no service";
            var sb = new StringBuilder();
            sb.AppendLine("track " + s.Track.Count + " fix(es); last port " + (s.LastPortName ?? "-") + " @" + s.LastPortHours.ToString("0.0")
                + "; now " + CrewReactions.GameHoursNow.ToString("0.0") + " h, local " + (Sun.sun ? Sun.sun.localTime.ToString("0.00") : "?"));
            foreach (var e in s.Track.Skip(Math.Max(0, s.Track.Count - 5)))
                sb.AppendLine("  " + NavigationRules.TrackLabel(e) + " " + (e.HasLatitude ? e.Latitude.ToString("0.00") : "-") + "," + (e.HasLongitude ? e.Longitude.ToString("0.00") : "-") + " h=" + e.lastReadingHours.ToString("0.0"));
            sb.AppendLine("navigators: " + string.Join(", ", NavigatorMapService.Navigators().Select(c => c.Name + (c.CurrentTask != null ? "[" + c.CurrentTask.Label + "]" : "")).ToArray())
                + "; posted " + (mgr.Navigator?.Name ?? "-"));
            sb.AppendLine("charting kit aboard: " + NavigatorMapService.HasChartingKitAboard());
            sb.AppendLine("charted islands: " + string.Join(", ", mgr.NavigatorLog.PlottedIslands().Select(i => i.Key + "=" + i.DisplayName).ToArray()));
            sb.AppendLine("coastlines: " + Coastlines.Status());
            sb.AppendLine("dialog: " + NavigatorMapDialog.State());
            sb.AppendLine("island surveys: " + string.Join(", ", s.SurveyedIslands.Select(k => k + " (" + s.SurveySize(k) + " chars)").ToArray())
                + (IslandSurveyCapture.Busy ? "; taking one: " + IslandSurveyCapture.Current.Status : "")
                + "; moored at " + (NavigatorMapDialog.MooredIslandKey(out _) ?? "-"));
            foreach (var kv in s.Maps)
            {
                var item = s.Items.FirstOrDefault(i => i.InstanceId == kv.Key);
                var task = item ? s.TaskFor(item) : null;
                sb.AppendLine("map #" + kv.Key + ": " + kv.Value.islands.Count + " island(s), " + kv.Value.fixes.Count + " fix(es), handled to D"
                    + kv.Value.trackHandledThroughDay + ", centre " + kv.Value.centerLatitude.ToString("0.00") + "," + kv.Value.centerLongitude.ToString("0.00")
                    + " span " + kv.Value.spanDegrees.ToString("0.0") + ", " + kv.Value.settings.paper + " paper"
                    + (kv.Value.depth != null ? ", depth chart of " + kv.Value.depth.islandKey + " (" + kv.Value.settings.tide + " tide, " + kv.Value.settings.wind
                        + " wind, draft " + kv.Value.depth.draft.ToString("0.00") + " m, " + (kv.Value.depth.hullOutline?.Length / 2 ?? 0) + " hull points)" : "")
                    + (item ? "; item " + (item.IsOnDisplay ? "on display" : item.IsUnfolded ? "unfolded, not on display" : "folded") + (item.Item.held ? ", held" : "") : "; no item")
                    + (task != null ? "; task " + task + " " + (task.Progress.HasValue ? (task.Progress.Value * 100).ToString("0") + "%" : "") : ""));
            }
            return sb.ToString();
        }

        public static string OpenDialog() => NavigatorMapDialog.OpenFor(VirtualCrewManager.Instance.Navigator) ? NavigatorMapDialog.State() : "couldn't open: " + NavigatorMapDialog.State();
        public static string Answer(int choice) => NavigatorMapDialog.HarnessAnswer(choice);
        public static string Frame(float lat, float lon, float span, bool confirm) => NavigatorMapDialog.HarnessFrame(lat, lon, span, confirm);
        public static string DepthFrame(float x, float z, float height, bool confirm) => NavigatorMapDialog.HarnessDepthFrame(x, z, height, confirm);
        /// <summary>Answers the naming question: this name, or null for none. The chart is then handed over.</summary>
        public static string NameChart(string name) => NavigatorMapDialog.HarnessName(name);
        public static string ChartName(int instanceId) => Find(instanceId)?.Item.description;

        /// <summary>Asks for a scroll case: its instance id, or 0 (hands full).</summary>
        public static int GiveScrollCase()
        {
            var box = Service.Cases.GiveToPlayer();
            return box ? box.InstanceId : 0;
        }

        /// <summary>Asks for a scroll case in the Charts conversation, as the Captain would: the held case's instance id, or 0.</summary>
        public static int AskForScrollCase()
        {
            if (!NavigatorMapDialog.OpenFor(VirtualCrewManager.Instance.Navigator))
                return 0;
            NavigatorMapDialog.HarnessAnswer(2);
            var pointer = NavigatorMapService.PlayerPointer();
            var held = pointer ? pointer.GetHeldItem() : null;
            var box = held ? held.GetComponent<ScrollCaseItem>() : null;
            return box ? box.InstanceId : 0;
        }

        /// <summary>Lets go of whatever is in hand.</summary>
        public static void DropHeld()
        {
            var pointer = NavigatorMapService.PlayerPointer();
            var held = pointer ? pointer.GetHeldItem() : null;
            if (!held) return;
            held.OnDrop();
            pointer.DropItem();
        }

        /// <summary>Puts the held chart to a case, as a click does. The chart still in hand, or 0.</summary>
        public static int StowHeld(int caseId)
        {
            var box = FindCase(caseId);
            var map = NavigatorMapService.HeldMap();
            if (box && map) box.Item.OnItemClick(map.Item);
            return HeldMapId();
        }

        /// <summary>Takes a case's closest chart, as a click on a nailed one does. The chart in hand, or 0.</summary>
        public static int TakeClosest(int caseId)
        {
            var box = FindCase(caseId);
            if (box) box.TakeClosest(NavigatorMapService.PlayerPointer());
            return HeldMapId();
        }

        /// <summary>The charts in a case, in its order.</summary>
        public static int[] ChartsIn(int caseId)
        {
            var box = FindCase(caseId);
            return box ? box.Inventory.containedItems.Select(c => NavigatorMapService.InstanceIdOf(c)).ToArray() : new int[0];
        }

        private static ScrollCaseItem FindCase(int caseId) => Service.Cases.Items.FirstOrDefault(c => c.InstanceId == caseId);

        public static string CancelDialog() => NavigatorMapDialog.HarnessCancel();
        public static string DialogState() => NavigatorMapDialog.State();

        /// <summary>The navigator map in hand is set down unfolded, face up, <paramref name="metres"/> in front of the camera.</summary>
        public static string PlaceHeldMap(float metres, float height)
        {
            var item = NavigatorMapService.HeldMap();
            if (item == null) return "no navigator map in hand";
            var pointer = NavigatorMapService.PlayerPointer();
            pointer.DropItem();
            var cam = Camera.main.transform;
            Vector3 ahead = Vector3.ProjectOnPlane(cam.forward, Vector3.up).normalized;
            item.transform.position = cam.position + ahead * metres + Vector3.up * height;
            // The face (local -Z... the map's normal) up.
            item.transform.rotation = Quaternion.LookRotation(Vector3.down, ahead);
            return "placed map #" + item.InstanceId + " at " + item.transform.position;
        }

        public static string SetFolded(int instanceId, bool folded)
        {
            var item = Find(instanceId);
            if (!item) return "no map #" + instanceId;
            if (item.IsUnfolded == !folded) return "already " + (folded ? "folded" : "unfolded");
            item.Item.OnAltActivate();
            return item.IsUnfolded ? "unfolded" : "folded";
        }

        public static int QueueUpdates() => Service.QueueUpdates("harness");

        public static string Redraw(int instanceId)
        {
            var item = Find(instanceId);
            if (!item) return "no map #" + instanceId;
            return Service.RequestRedraw(item, out string reason) ? "redraw queued" : "refused: " + reason;
        }

        public static string Return(int instanceId)
        {
            var item = Find(instanceId);
            return item && Service.ReturnMap(item) ? "returned" : "no map #" + instanceId;
        }

        /// <summary>Adds a voyage-track day (for scenarios without real noon readings).</summary>
        public static string AddTrackDay(int localDay, float lat, float lon, double hours)
        {
            Service.RecordOnTrack(new NavigatorShipLogEntrySaveData
            {
                name = NavigationRules.SessionName(localDay, false, 1), localDay = localDay, number = 1, noon = true, lastReadingHours = hours,
                latitudeSum = lat, latitudeCount = 1, longitudeSum = lon, longitudeCount = 1,
            });
            return "track " + Service.Track.Count;
        }

        public static string SayFix() => NavigatorReports.SayFix(VirtualCrewManager.Instance.Navigator);
        public static string SayTide() => SimpleTidesBridge.TryNow(out var tide)
            ? NavigatorReports.SayTide(VirtualCrewManager.Instance.Navigator, tide) : "no tides";
        public static string SayCourse() => NavigatorReports.SayCourse(VirtualCrewManager.Instance.Navigator);
        public static string SayDestination() => NavigatorReports.SayDestination(VirtualCrewManager.Instance.Navigator);

        public static string BakeCoast(int index) => Coastlines.BakeNow(index);
        public static string CoastStatus() => Coastlines.Status();
        /// <summary>Takes shapes from the old shared cache for islands this game lacks (0: all); see Coastlines.ImportLegacy.</summary>
        public static string ImportLegacyCoasts(int index) => Coastlines.ImportLegacy(index);

        /// <summary>Writes a map's face (or the framing preview when 0) to a PNG; returns the path.</summary>
        public static string SaveFace(int instanceId, string path)
        {
            var item = Find(instanceId);
            if (!item) return "no map #" + instanceId;
            item.Render();
            var rt = item.Texture as RenderTexture;
            if (!rt) return "no texture";
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // ImageConversion lives in a module the mod doesn't reference.
            var conversion = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
            var encode = conversion?.GetMethod("EncodeToPNG", new[] { typeof(Texture2D) });
            if (encode == null) return "no ImageConversion";
            File.WriteAllBytes(path, (byte[])encode.Invoke(null, new object[] { tex }));
            UnityEngine.Object.Destroy(tex);
            return path;
        }

        public static int[] MapIds() => Service.Maps.Keys.ToArray();

        /// <summary>The navigator map in the Captain's hand, or 0.</summary>
        public static int HeldMapId() => NavigatorMapService.HeldMap()?.InstanceId ?? 0;
        public static int Fixes(int instanceId) => Service.RecordFor(instanceId)?.fixes.Count ?? -1;
        public static int Islands(int instanceId) => Service.RecordFor(instanceId)?.islands.Count ?? -1;
        public static int HandledThroughDay(int instanceId) => Service.RecordFor(instanceId)?.trackHandledThroughDay ?? int.MinValue;
        public static bool OnDisplay(int instanceId) { var i = Find(instanceId); return i && i.IsOnDisplay; }
        public static bool HasFace(int instanceId) { var i = Find(instanceId); return i && i.Texture != null; }
        /// <summary>The sheet's scale as shown (1 for the game's own sheet), and its face texture's width.</summary>
        public static string Paper(int instanceId) { var i = Find(instanceId); return i ? i.PaperState : "no item"; }
        public static int LatestTrackDay() => NavigatorMapRules.NewestDay(Service.Track);
        public static bool KitAboard() => NavigatorMapService.HasChartingKitAboard();
        public static double GameHours() => CrewReactions.GameHoursNow;

        public static bool LatestFix(out float latitude, out float longitude)
        {
            var fix = Service.LatestFix(needPosition: true);
            latitude = fix?.Latitude ?? 0f;
            longitude = fix?.Longitude ?? 0f;
            return fix != null;
        }

        /// <summary>The map's task as "Redraw:Working:42" (kind, status, percent), or null.</summary>
        public static string Task(int instanceId)
        {
            var item = Find(instanceId);
            var t = item ? Service.TaskFor(item) : null;
            return t == null ? null : (t.IsRedraw ? "Redraw" : "Update") + ":" + t.Status + ":" + (t.Progress.HasValue ? (t.Progress.Value * 100).ToString("0") : "-");
        }

        /// <summary>Puts the map in the Captain's hand (as picking it up does).</summary>
        public static bool PickUp(int instanceId)
        {
            var item = Find(instanceId);
            var pointer = NavigatorMapService.PlayerPointer();
            if (!item || pointer == null || pointer.GetHeldItem() != null) return false;
            pointer.PickUpItem(item.Item);
            return true;
        }

        public static string LastTaskOutcome(int instanceId) =>
            _outcomes.TryGetValue(instanceId, out var o) ? o : null;

        private static readonly System.Collections.Generic.Dictionary<int, string> _outcomes = new System.Collections.Generic.Dictionary<int, string>();
        internal static void RecordOutcome(int instanceId, string outcome) => _outcomes[instanceId] = outcome;

        private static NavigatorMapItem Find(int instanceId) => Service.Items.FirstOrDefault(i => i.InstanceId == instanceId);
    }
}
