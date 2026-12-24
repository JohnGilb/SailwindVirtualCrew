using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using SailwindVirtualCrew.Core;
using UnityEngine;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// What the Captain's other ships did, for Report Issue and the session archive (docs/Flotilla.md, Logs): a vessel record for
    /// each in the diagnostic log's own format (see <see cref="DiagnosticRecorder"/>; CrewLogReplay reads it), with how she is run
    /// beside it; every log line about her; and the last times they went alongside or put out, route and all.
    /// Added to each snapshot: md mode, do what she is doing, st the heading she steers for, sp the speed wanted, pa pushed ahead,
    /// aside (m/s²) and round (°/s²), jb jobs left, off metres from the Captain, dk docking stage, rt metres left and off the route.
    /// </summary>
    internal static class RemoteLog
    {
        private const float DockingSeconds = 1f, LiveSeconds = 2f, ReckonedSeconds = 10f, StillSeconds = 60f, HeaderSeconds = 10f;
        private const int PassagesKept = 10;

        private sealed class Record
        {
            internal string Key, Name;
            internal readonly LogRing Ring = new LogRing(0);
            internal List<ICommonSailActions> Sails = new List<ICommonSailActions>();
            internal float NextHeader;
            // Real seconds at normal speed, fewer when time is sped up (RecorderPace).
            internal float UntilSnapshot;
            internal string Header, Doing, Plan, Wind;
            internal RemoteMode? Mode;
            internal FlotillaOrderSaveData Order;
            internal bool Started;
            internal int Orders;
        }

        private sealed class PassageRecord
        {
            internal string Key;
            internal readonly StringBuilder Text = new StringBuilder();
        }

        private static readonly object Lock = new object();
        private static readonly Dictionary<string, Record> Records = new Dictionary<string, Record>();
        private static readonly List<PassageRecord> Passages = new List<PassageRecord>();

        // Half of what the flagship's record may take, for each ship.
        private static long Capacity => ReportBuffers.Vessel.Capacity / 2;

        internal static long Size { get { lock (Lock) return Records.Values.Sum(r => r.Ring.Size); } }

        private static Record Of(string key)
        {
            lock (Lock)
                return key != null && Records.TryGetValue(key, out var r) ? r : null;
        }

        private static void Write(Record r, DiagJson json, bool header = false) => r.Ring.Add(json.ToString(), header);

        private static DiagJson Line(string kind) => DiagJson.Record(kind, DiagnosticRecorder.GameHours());

        // ------------------------------------------------------------------ every frame

        internal static void Tick(RemoteCaptain captain)
        {
            long capacity = Capacity;
            if (capacity <= 0)
                return;
            float now = Time.realtimeSinceStartup;
            var r = Of(captain.Key);
            if (r == null)
            {
                r = new Record { Key = captain.Key };
                lock (Lock)
                    Records[captain.Key] = r;
            }
            if (r.Ring.Capacity != capacity)
                r.Ring.Capacity = capacity;
            if (now >= r.NextHeader)
            {
                r.NextHeader = now + HeaderSeconds;
                WriteHeader(r, captain);
            }
            r.UntilSnapshot -= RecorderPace.Advance(Time.unscaledDeltaTime, Time.timeScale);
            Changes(r, captain, now);
            // Nothing changes while the game is paused, and the record is only so long.
            if (r.UntilSnapshot > 0f || Time.timeScale == 0f)
                return;
            r.UntilSnapshot = captain.Mode == RemoteMode.None ? StillSeconds : !captain.Live ? ReckonedSeconds : captain.InPassage ? DockingSeconds : LiveSeconds;
            Snapshot(r, captain, now);
        }

        private static void Changes(Record r, RemoteCaptain c, float now)
        {
            var order = c.Order;
            if (!r.Started || !ReferenceEquals(order, r.Order))
            {
                r.Started = true;
                r.Order = order;
                Write(r, Line("o").Int("id", ++r.Orders).Str("src", "player").Str("via", "Flotilla").Str("txt", Orders(order)));
            }
            if (r.Mode != c.Mode)
            {
                Write(r, Line("m").Str("txt", "Mode " + (r.Mode?.ToString() ?? "-") + " -> " + c.Mode));
                r.Mode = c.Mode;
                r.UntilSnapshot = 0f;
            }
            string doing = c.Doing;
            // The heading in it follows every shift of the wind: the snapshots have that.
            string bare = new string(doing.Where(ch => !char.IsDigit(ch)).ToArray());
            if (bare != r.Doing)
            {
                r.Doing = bare;
                Write(r, Line("m").Str("txt", "She is " + (doing.Length == 0 ? "idle" : doing)));
            }
            if (c.Sails.LastPlan != r.Plan)
            {
                r.Plan = c.Sails.LastPlan;
                Write(r, Line("m").Str("txt", "Sail plan: " + r.Plan));
            }
        }

        private static void WriteHeader(Record r, RemoteCaptain c)
        {
            r.Name = VirtualCrewManager.Instance.Vessels.DisplayName(c.Key) ?? c.Top.name;
            var sails = c.Sails.All.Where(s => s.getRealSail()).ToList();
            string rig = "[" + string.Join(",", sails.Select((s, i) => DiagnosticRecorder.DescribeSail(i, s, c.Top)).ToArray()) + "]";
            string crew = "[" + string.Join(",", FlotillaShips.PostedTo(c.Key).Select((m, i) => DiagJson.Object().Int("i", i).Str("id", m.Id).Str("n", m.Name)
                .Str("r", m.Role.ToString()).Str("sh", m.Shift.DisplayName()).ToString()).ToArray()) + "]";
            string orders = DiagnosticRecorder.DescribeStandingOrders((state, sail) => c.Sails.Orders.TryGet(state, sail.getDefaultIdentifier(), out var t) ? t : null, sails);
            string body = r.Name + rig + crew + orders;
            if (body == r.Header)
                return;
            r.Header = body;
            r.Sails = sails;
            Write(r, Line("hdr").Int("v", 1).Str("mod", Plugin.PLUGIN_VERSION).Str("game", Application.version)
                .Str("wall", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")).Str("boat", r.Name).Str("vessel", c.Key).Bool("remote", true)
                .Raw("sails", rig).Raw("crew", crew).Raw("so", orders).Raw("cfg", "{}"), header: true);
        }

        private static void Snapshot(Record r, RemoteCaptain c, float now)
        {
            var top = c.Top;
            Vector3 wind = Wind.currentWind, felt = wind - (c.Live ? c.Body.velocity : new Vector3(c.Velocity.x, 0f, c.Velocity.y));
            felt.y = 0f;
            float awa = Vector3.SignedAngle(-top.forward, felt, Vector3.up);
            string state = WindAngleUtils.ClassifyStandingOrderWindState(awa).ToString();
            if (state != r.Wind)
            {
                if (r.Wind != null)
                    Write(r, Line("m").Str("txt", "Wind state " + r.Wind + " → " + state));
                r.Wind = state;
            }
            Vector3 real = FloatingOriginManager.instance ? FloatingOriginManager.instance.ShiftingPosToRealPos(top.position) : top.position;
            var damage = top.GetComponent<BoatDamage>();
            StringBuilder set = new StringBuilder("["), hinges = new StringBuilder("[");
            for (int i = 0; i < r.Sails.Count; i++)
            {
                if (i > 0)
                {
                    set.Append(',');
                    hinges.Append(',');
                }
                DiagnosticRecorder.AppendSailValues(set, r.Sails[i]);
                var sail = r.Sails[i].getRealSail();
                var hinge = sail ? sail.GetComponent<HingeJoint>() : null;
                if (hinge) DiagJson.AppendNumber(hinges, hinge.angle, 1); else hinges.Append("null");
            }
            var json = Line("s").Num("rt", now, 2).Num("hdg", c.Heading).Num("sog", c.Velocity.magnitude * 1.94384f)
                .Raw("pos", "[" + N(real.x, "0") + "," + N(real.z, "0") + "]")
                .Num("twd", Mathf.Repeat(Mathf.Atan2(-wind.x, -wind.z) * Mathf.Rad2Deg, 360f)).Num("tws", new Vector2(wind.x, wind.z).magnitude * 1.94384f)
                .Num("awa", awa).Num("heel", Mathf.Abs(c.Heel)).Str("ws", state).Num("wl", damage ? damage.waterLevel * 100f : 0f)
                .Raw("sl", set.Append(']').ToString()).Raw("ha", hinges.Append(']').ToString())
                .Str("md", c.Mode.ToString()).Str("do", c.Doing).Num("st", c.SteeringFor);
            if (c.AskedSpeed.HasValue)
                json.Num("sp", c.AskedSpeed.Value, 2);
            json.Raw("pa", "[" + N(c.PushAhead, "0.00") + "," + N(c.PushAside, "0.00") + "," + N(c.PushTurn, "0.0") + "]")
                .Int("jb", c.Sails.JobsLeft).Num("off", FlotillaService.DistanceTo(top), 0);
            if (damage && damage.hullDamage > 0.001f)
                json.Num("dmg", damage.hullDamage, 3);
            if (c.DockingStage != "None")
                json.Str("dk", c.DockingStage);
            if (c.Passage != null)
                json.Raw("rt", "[" + N(c.Passage.Remaining, "0") + "," + N(c.Passage.Side, "0.0") + "]");
            else if (c.Route != null)
                json.Raw("rt", "[" + N((float)c.Route.Left, "0") + "," + N((float)c.Route.Off, "0.0") + "]");
            Write(r, json);
        }

        private static string N(float v, string f) => float.IsNaN(v) || float.IsInfinity(v) ? "null" : v.ToString(f, CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ what happens to them

        /// <summary>Every line the mod logs about the flotilla: one about a ship goes into her record too. Any thread.</summary>
        internal static void Logged(string message)
        {
            if (message == null || message.StartsWith("Sail plan:", StringComparison.Ordinal))
                return;
            List<Record> about;
            lock (Lock)
                about = Records.Values.Where(r => message.StartsWith(r.Key, StringComparison.Ordinal) || !string.IsNullOrEmpty(r.Name) && message.StartsWith(r.Name, StringComparison.Ordinal)).ToList();
            foreach (var r in about)
                Write(r, Line("m").Str("txt", message));
        }

        /// <summary>She sets off alongside or out: a record of its own, with the way she is to go (metres from the island).</summary>
        internal static void Begin(string key, string plan, List<SailwindVirtualCrew.Core.Docking.CreepPoint> way)
        {
            var p = new PassageRecord { Key = key };
            p.Text.AppendLine(DateTime.Now.ToString("HH:mm:ss") + " " + VirtualCrewManager.Instance.Vessels.DisplayName(key) + " (" + key + "), game hour "
                + DiagnosticRecorder.GameHours().ToString("F2", CultureInfo.InvariantCulture));
            p.Text.AppendLine("  " + plan);
            p.Text.Append("  way:");
            foreach (var w in way)
                p.Text.Append(" " + N(w.X, "0") + "," + N(w.Z, "0") + "/" + N(w.Heading, "0"));
            p.Text.AppendLine();
            lock (Lock)
            {
                Passages.Add(p);
                if (Passages.Count > PassagesKept)
                    Passages.RemoveAt(0);
            }
            var r = Of(key);
            if (r != null)
                Write(r, Line("m").Str("txt", "Sets off: " + plan));
        }

        internal static void Event(string key, string what)
        {
            if (RemoteCaptain.Charts.TryGetValue(key, out var chart) && !chart.Ended)
                chart.Tell(what);
            lock (Lock)
                Passages.LastOrDefault(p => p.Key == key)?.Text.AppendLine("  " + DateTime.Now.ToString("HH:mm:ss") + " " + what);
            var r = Of(key);
            if (r != null)
                Write(r, Line("m").Str("txt", what));
        }

        // ------------------------------------------------------------------ for the report

        /// <summary>A ship's record (tests, the harness): the first whose key or name has this in it; null: none.</summary>
        internal static LogRing Ring(string ship)
        {
            lock (Lock)
                return Records.Values.FirstOrDefault(r => string.IsNullOrEmpty(ship) || Has(r.Key, ship) || Has(r.Name, ship))?.Ring;
        }

        private static bool Has(string text, string part) => text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Each ship's record, by the name of its file.</summary>
        internal static List<KeyValuePair<string, List<string>>> Files()
        {
            List<Record> all;
            lock (Lock)
                all = Records.Values.ToList();
            var files = new List<KeyValuePair<string, List<string>>>();
            foreach (var r in all.Where(r => r.Ring.Count > 0))
            {
                string bare = new string(((r.Name ?? "") + "-" + r.Key).Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
                files.Add(new KeyValuePair<string, List<string>>("flotilla/" + (bare.Length > 60 ? bare.Substring(0, 60) : bare) + "-" + (files.Count + 1) + ".jsonl", r.Ring.Snapshot()));
            }
            return files;
        }

        /// <summary>The last times they went alongside or put out; null: none did.</summary>
        internal static string PassagesText()
        {
            lock (Lock)
                return Passages.Count == 0 ? null : "The flotilla going alongside and putting out, oldest first. Places are metres east,north of the island / heading.\r\n\r\n"
                    + string.Join("\r\n", Passages.Select(p => p.Text.ToString()).ToArray());
        }

        private static string Orders(FlotillaOrderSaveData o)
        {
            if (o == null)
                return "no orders";
            string text = FlotillaService.Describe(o);
            if (o.placeKey != null) text += " [" + o.placeKey + "]";
            if (o.arrived) text += ", arrived";
            if (o.atPort) text += ", in port";
            if (o.docked) text += ", docked";
            if (o.moored) text += ", moored out of sight";
            if (o.gaveUp != FlotillaOrderKind.None) text += ", gave up " + o.gaveUp;
            if (o.why != null) text += " as " + o.why;
            if (o.endsAtHours > 0) text += ", until hour " + o.endsAtHours.ToString("F1", CultureInfo.InvariantCulture);
            return text;
        }

        /// <summary>For the report's summary: every ship of the Captain's but the one they are on.</summary>
        internal static string Summary()
        {
            var sb = new StringBuilder();
            var mgr = VirtualCrewManager.Instance;
            var ships = VesselIdentity.OwnedVessels().Where(s => s).Select(s => new { Ship = s, Key = VesselIdentity.KeyFor(s) })
                .Where(s => s.Key != null && s.Key != mgr.CurrentVesselKey).ToList();
            sb.AppendLine("flotilla (" + ships.Count + " other ships):");
            foreach (var s in ships)
            {
                var c = FlotillaService.CaptainOf(s.Key);
                var posted = FlotillaShips.PostedTo(s.Key);
                mgr.Vessels.All.TryGetValue(s.Key, out var record);
                Vector3 at = FloatingOriginManager.instance ? FloatingOriginManager.instance.ShiftingPosToRealPos(s.Ship.position) : s.Ship.position;
                sb.AppendLine("  " + mgr.Vessels.DisplayName(s.Key) + " (" + s.Key + "), " + FlotillaShips.SizeOf(s.Key) + ", " + N(FlotillaService.DistanceTo(s.Ship), "0") + " m off at " + N(at.x, "0") + ", " + N(at.z, "0"));
                sb.AppendLine("    order: " + Orders(record?.flotillaOrder) + "; home " + (FlotillaHomes.Of(s.Key) ?? "none"));
                if (c != null)
                    sb.AppendLine("    " + c.Mode + ", " + (c.Doing.Length == 0 ? "idle" : c.Doing) + ", heading " + N(c.Heading, "0") + " for " + N(c.SteeringFor, "0") + ", " + N(c.Velocity.magnitude, "0.0") + " m/s, "
                        + c.Sails.SailsSet + " sails set, docking " + c.DockingStage + (c.Anchored ? ", anchored" : "") + (RemoteCaptain.Moored(s.Ship.GetComponent<BoatMooringRopes>()) ? ", made fast" : ""));
                if (record?.flotillaState != null && record.flotillaState.seenAtHours > 0)
                    sb.AppendLine("    last seen at hour " + record.flotillaState.seenAtHours.ToString("F1", CultureInfo.InvariantCulture) + (record.flotillaState.lostAtHours > 0 ? ", lost sight of the flagship" : "")
                        + (record.flotillaState.news == null ? "" : ", news: " + record.flotillaState.news));
                string dispatch = DispatchOffice.Line(s.Key);
                if (!string.IsNullOrEmpty(dispatch))
                    sb.AppendLine("    dispatch: " + dispatch);
                sb.AppendLine("    crew (" + posted.Count + "): " + string.Join(", ", posted.Select(p => p.Name + " [" + p.RoleId + ", " + p.Shift + "]").ToArray()));
            }
            return sb.ToString();
        }
    }
}
