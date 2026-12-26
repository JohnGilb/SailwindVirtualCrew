using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Small JSON reader/writer so the harness has no Newtonsoft dependency in-game.
    /// Reads into Dictionary&lt;string, object&gt;, List&lt;object&gt;, double, string, bool, null.
    /// Writes dictionaries, lists, primitives, Vector3/Quaternion (as arrays) and anonymous-ish
    /// IDictionary values.
    /// </summary>
    internal static class MiniJson
    {
        // ---------------- reading ----------------

        public static object Parse(string json)
        {
            if (json == null) return null;
            int i = 0;
            object v = ReadValue(json, ref i);
            SkipWs(json, ref i);
            if (i != json.Length) throw new FormatException("Trailing characters at " + i);
            return v;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static object ReadValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
            char c = s[i];
            if (c == '{') return ReadObject(s, ref i);
            if (c == '[') return ReadArray(s, ref i);
            if (c == '"') return ReadString(s, ref i);
            if (c == 't' && Match(s, ref i, "true")) return true;
            if (c == 'f' && Match(s, ref i, "false")) return false;
            if (c == 'n' && Match(s, ref i, "null")) return null;
            return ReadNumber(s, ref i);
        }

        private static bool Match(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException("Bad literal at " + i);
            i += word.Length;
            return true;
        }

        private static Dictionary<string, object> ReadObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++;
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                SkipWs(s, ref i);
                string key = ReadString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':' at " + i);
                i++;
                d[key] = ReadValue(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated object");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; return d; }
                throw new FormatException("Expected ',' or '}' at " + i);
            }
        }

        private static List<object> ReadArray(string s, ref int i)
        {
            var l = new List<object>();
            i++;
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l; }
            while (true)
            {
                l.Add(ReadValue(s, ref i));
                SkipWs(s, ref i);
                if (i >= s.Length) throw new FormatException("Unterminated array");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; return l; }
                throw new FormatException("Expected ',' or ']' at " + i);
            }
        }

        private static string ReadString(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("Expected string at " + i);
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: throw new FormatException("Bad escape at " + i);
                }
            }
            throw new FormatException("Unterminated string");
        }

        private static double ReadNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (start == i) throw new FormatException("Unexpected character '" + s[i] + "' at " + i);
            return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // ---------------- writing ----------------

        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object v, int depth)
        {
            if (depth > 32) { sb.Append("\"<max depth>\""); return; }
            if (v == null) { sb.Append("null"); return; }
            if (v is UnityEngine.Object uo && uo == null) { sb.Append("null"); return; }
            if (v is string str) { WriteString(sb, str); return; }
            if (v is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (v is float f) { WriteNumber(sb, f); return; }
            if (v is double d) { WriteNumber(sb, d); return; }
            if (v is int || v is long || v is short || v is byte || v is uint || v is ulong || v is ushort || v is sbyte)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is decimal m) { sb.Append(m.ToString(CultureInfo.InvariantCulture)); return; }
            if (v is Enum) { WriteString(sb, v.ToString()); return; }
            if (v is Vector3 v3) { sb.Append('['); WriteNumber(sb, v3.x); sb.Append(','); WriteNumber(sb, v3.y); sb.Append(','); WriteNumber(sb, v3.z); sb.Append(']'); return; }
            if (v is Vector2 v2) { sb.Append('['); WriteNumber(sb, v2.x); sb.Append(','); WriteNumber(sb, v2.y); sb.Append(']'); return; }
            if (v is Quaternion q) { WriteValue(sb, EulerAngles(q), depth); return; }
            if (v is IDictionary dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(kv.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    WriteValue(sb, kv.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }
            if (v is IEnumerable seq)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in seq)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item, depth + 1);
                }
                sb.Append(']');
                return;
            }
            WriteString(sb, v.ToString());
        }

        // Calls into the engine, which the unit tests don't have. Inlined into WriteValue (as Release builds do), it would
        // stop all of WriteValue from compiling there, whatever is written.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Vector3 EulerAngles(Quaternion q) => q.eulerAngles;

        private static void WriteNumber(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
            sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteNumber(StringBuilder sb, float f)
        {
            if (float.IsNaN(f) || float.IsInfinity(f)) { sb.Append("null"); return; }
            sb.Append(Math.Round(f, 4).ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    /// <summary>Typed accessors over a parsed JSON args object.</summary>
    internal sealed class Args
    {
        private readonly Dictionary<string, object> _d;

        public Args(Dictionary<string, object> d)
        {
            _d = d ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        }

        public bool Has(string key) => _d.ContainsKey(key) && _d[key] != null;

        public object Raw(string key) => Has(key) ? _d[key] : null;

        public string Str(string key, string fallback = null) =>
            Has(key) ? Convert.ToString(_d[key], CultureInfo.InvariantCulture) : fallback;

        public double Num(string key, double fallback = 0) =>
            Has(key) ? Convert.ToDouble(_d[key], CultureInfo.InvariantCulture) : fallback;

        public int Int(string key, int fallback = 0) => (int)Math.Round(Num(key, fallback));

        public float Float(string key, float fallback = 0f) => (float)Num(key, fallback);

        public bool Bool(string key, bool fallback = false)
        {
            if (!Has(key)) return fallback;
            object v = _d[key];
            if (v is bool b) return b;
            if (v is string s) return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
            return Convert.ToDouble(v, CultureInfo.InvariantCulture) != 0;
        }

        public Vector3? Vec3(string key)
        {
            if (!Has(key)) return null;
            var list = _d[key] as List<object>;
            if (list == null || list.Count != 3) throw new ArgumentException("'" + key + "' must be [x, y, z]");
            return new Vector3(
                Convert.ToSingle(list[0], CultureInfo.InvariantCulture),
                Convert.ToSingle(list[1], CultureInfo.InvariantCulture),
                Convert.ToSingle(list[2], CultureInfo.InvariantCulture));
        }
    }
}
