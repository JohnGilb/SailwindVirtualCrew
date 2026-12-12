using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace SailwindVirtualCrew.Core
{
    /// <summary>
    /// Writes trace records as JSON lines, for example
    /// {"seq":12,"g":5218.3,"t":41.2,"cmd":3,"kind":"Event","type":"CrewFired","text":"...","data":{"CrewId":"..."}}.
    /// Event fields are written generically, so a new event type needs no writer code. Used by the harness's
    /// `trace` command now and by reports in step 9.
    /// </summary>
    public static class TraceJson
    {
        public static string Lines(IEnumerable<TraceRecord> records)
        {
            var sb = new StringBuilder();
            foreach (TraceRecord r in records)
            {
                Write(sb, r);
                sb.Append('\n');
            }
            return sb.ToString();
        }

        public static void Write(StringBuilder sb, TraceRecord r)
        {
            sb.Append("{\"seq\":").Append(r.Seq.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"g\":").Append(r.GameHours.ToString("0.#####", CultureInfo.InvariantCulture));
            sb.Append(",\"t\":").Append(r.RealSeconds.ToString("0.###", CultureInfo.InvariantCulture));
            if (r.CommandId != 0)
                sb.Append(",\"cmd\":").Append(r.CommandId.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"kind\":");
            String(sb, r.Kind.ToString());
            if (r.Payload == null)
            {
                sb.Append('}');
                return;
            }

            sb.Append(",\"type\":");
            String(sb, r.Payload is string ? "Note" : r.Payload.GetType().Name);
            sb.Append(",\"text\":");
            String(sb, r.Payload.ToString());
            if (!(r.Payload is string))
            {
                sb.Append(",\"data\":{");
                bool first = true;
                foreach (FieldInfo f in r.Payload.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    String(sb, f.Name);
                    sb.Append(':');
                    Value(sb, f.GetValue(r.Payload));
                }
                sb.Append('}');
            }
            sb.Append('}');
        }

        private static void Value(StringBuilder sb, object v)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (v is string s) { String(sb, s); return; }
            if (v is double d) { sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return; }
            if (v is float f) { sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return; }
            if (v is int i) { sb.Append(i.ToString(CultureInfo.InvariantCulture)); return; }
            if (v is long l) { sb.Append(l.ToString(CultureInfo.InvariantCulture)); return; }
            String(sb, v.ToString());
        }

        public static void String(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\"");
                else if (c == '\\') sb.Append("\\\\");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            sb.Append('"');
        }
    }
}
