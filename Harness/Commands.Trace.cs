using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SailwindVirtualCrew.Harness
{
    internal static partial class Commands
    {
        /// <summary>
        /// The core's trace (step 3): events and commands the mod recorded, as parsed JSON records. Reaches the
        /// current generation's core through reflection, so it keeps working after a hot reload.
        /// </summary>
        private static IEnumerator TraceCmd(Args a, Reply r)
        {
            long since = (long)a.Num("since", 0);
            int max = a.Int("max", 500);
            string type = a.Str("type");
            object trace = CurrentTrace(out string error);
            if (trace == null) { r.Error = error; yield break; }

            r.Result = ReadTrace(trace, since, max, type);
            yield break;
        }

        internal static object CurrentTrace(out string error)
        {
            error = null;
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            Type runtime = ModAssembly.GetType("SailwindVirtualCrew.CrewRuntime");
            object current = runtime?.GetProperty("Current", any)?.GetValue(null, null);
            if (current == null) { error = "no CrewRuntime (mod not started?)"; return null; }
            object core = runtime.GetProperty("Core", any)?.GetValue(current, null);
            if (core == null) { error = "this generation has no core (built before step 3?)"; return null; }
            return core.GetType().GetProperty("Trace").GetValue(core, null);
        }

        internal static long TraceLastSeq()
        {
            object trace = CurrentTrace(out _);
            return trace == null ? 0 : (long)trace.GetType().GetProperty("LastSeq").GetValue(trace, null);
        }

        /// <summary>{lastSeq, dropped, records:[{seq, g, t, cmd, kind, type, text, data}]}, oldest first.</summary>
        internal static Dictionary<string, object> ReadTrace(object trace, long since, int max, string type = null)
        {
            Type traceType = trace.GetType();
            var records = (IEnumerable)traceType.GetMethod("Since").Invoke(trace, new object[] { since, int.MaxValue });
            // TraceJson lives in the same (possibly renamed) core assembly as the trace.
            Type json = traceType.Assembly.GetType("SailwindVirtualCrew.Core.TraceJson", true);
            MethodInfo lines = json.GetMethods().First(m => m.Name == "Lines");
            string text = (string)lines.Invoke(null, new object[] { records });

            var parsed = new List<object>();
            foreach (string line in text.Split('\n'))
            {
                if (line.Length == 0) continue;
                var record = MiniJson.Parse(line) as Dictionary<string, object>;
                if (record == null) continue;
                if (type != null && !(record.TryGetValue("type", out object t) && Equals(t, type))) continue;
                parsed.Add(record);
            }
            if (parsed.Count > max) parsed = parsed.Skip(parsed.Count - max).ToList();

            return new Dictionary<string, object>
            {
                { "lastSeq", traceType.GetProperty("LastSeq").GetValue(trace, null) },
                { "dropped", traceType.GetProperty("Dropped").GetValue(trace, null) },
                { "records", parsed },
            };
        }
    }
}
