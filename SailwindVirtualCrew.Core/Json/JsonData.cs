using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace SailwindVirtualCrew.Core.Json
{
    /// <summary>
    /// A small JSON library compiled into the core (no package, no Unity): a writer and a reader, and a mapper
    /// between JSON and plain data classes (public instance fields; lists, arrays, string- and int-keyed
    /// dictionaries, enums by name, nested classes). It exists for the mod's save (architecture step 8): plain data
    /// classes in, readable text out, and the same classes back however the assembly is named.
    ///
    /// Floats and doubles are written with "R" (round-trip) in the invariant culture (not a number: 0, as JSON has none), so a value read back is the
    /// value written. Missing members keep their defaults and unknown members are ignored, so a save written by an
    /// older or newer version still loads.
    /// </summary>
    public static class JsonData
    {
        // ------------------------------------------------------------------ objects <-> JSON

        public static string Serialize(object value, bool indented = false)
        {
            var w = new JsonTextWriter(indented);
            WriteValue(w, value);
            return w.ToString();
        }

        public static T Deserialize<T>(string json) => (T)Deserialize(json, typeof(T));

        public static object Deserialize(string json, Type type) => FromTree(Parse(json), type);

        /// <summary>Maps a parsed tree (see <see cref="Parse"/>) onto a type.</summary>
        public static object FromTree(object node, Type type)
        {
            if (node == null)
                return type.IsValueType ? Activator.CreateInstance(type) : null;

            Type nullable = Nullable.GetUnderlyingType(type);
            if (nullable != null)
                return FromTree(node, nullable);

            if (type == typeof(object))
                return node;
            if (type == typeof(string))
                return node as string ?? Convert.ToString(node, CultureInfo.InvariantCulture);
            if (type == typeof(bool))
                return node is bool b ? b : Convert.ToBoolean(node, CultureInfo.InvariantCulture);
            if (type.IsEnum)
                return EnumFromTree(node, type);
            if (type.IsPrimitive || type == typeof(decimal))
                return Convert.ChangeType(node, type, CultureInfo.InvariantCulture);

            if (type.IsArray)
            {
                var items = (List<object>)node;
                Type element = type.GetElementType();
                Array array = Array.CreateInstance(element, items.Count);
                for (int i = 0; i < items.Count; i++)
                    array.SetValue(FromTree(items[i], element), i);
                return array;
            }

            if (type.IsGenericType)
            {
                Type def = type.GetGenericTypeDefinition();
                Type[] args = type.GetGenericArguments();
                if (def == typeof(List<>))
                {
                    var list = (IList)Activator.CreateInstance(type);
                    foreach (var item in (List<object>)node)
                        list.Add(FromTree(item, args[0]));
                    return list;
                }
                if (def == typeof(Dictionary<,>))
                {
                    var dict = (IDictionary)Activator.CreateInstance(type);
                    foreach (var pair in (Dictionary<string, object>)node)
                        dict[KeyFromString(pair.Key, args[0])] = FromTree(pair.Value, args[1]);
                    return dict;
                }
            }

            if (!(node is Dictionary<string, object> members))
                throw new FormatException("expected an object for " + type.Name);
            object result = Activator.CreateInstance(type);
            foreach (FieldInfo field in DataFields(type))
                if (members.TryGetValue(field.Name, out object member))
                    field.SetValue(result, FromTree(member, field.FieldType));
            return result;
        }

        // A name this build does not know (a value added by a newer version) reads as the enum's default, so the
        // rest of the save still loads; fields that matter carry their own id alongside (Crewman role ids).
        private static object EnumFromTree(object node, Type type)
        {
            if (node is string name)
            {
                foreach (string candidate in Enum.GetNames(type))
                    if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase))
                        return Enum.Parse(type, candidate);
                return Activator.CreateInstance(type);
            }
            return Enum.ToObject(type, Convert.ToInt64(node, CultureInfo.InvariantCulture));
        }

        private static object KeyFromString(string key, Type keyType)
        {
            if (keyType == typeof(string)) return key;
            if (keyType.IsEnum) return Enum.Parse(keyType, key, true);
            return Convert.ChangeType(key, keyType, CultureInfo.InvariantCulture);
        }

        private static void WriteValue(JsonTextWriter w, object value)
        {
            switch (value)
            {
                case null: w.Null(); return;
                case string s: w.String(s); return;
                case bool b: w.Bool(b); return;
                case float f: w.Number((float.IsNaN(f) || float.IsInfinity(f) ? 0f : f).ToString("R", CultureInfo.InvariantCulture)); return;
                case double d: w.Number((double.IsNaN(d) || double.IsInfinity(d) ? 0d : d).ToString("R", CultureInfo.InvariantCulture)); return;
                case Enum e: w.String(e.ToString()); return;
            }

            Type type = value.GetType();
            if (type.IsPrimitive || value is decimal)
            {
                w.Number(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }

            if (value is IDictionary dict)
            {
                w.BeginObject();
                var keys = new List<string>();
                var byKey = new Dictionary<string, object>();
                foreach (DictionaryEntry entry in dict)
                {
                    string key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture);
                    keys.Add(key);
                    byKey[key] = entry.Value;
                }
                keys.Sort(StringComparer.Ordinal); // stable output: the same data always writes the same text
                foreach (string key in keys)
                {
                    w.Name(key);
                    WriteValue(w, byKey[key]);
                }
                w.EndObject();
                return;
            }

            if (value is IEnumerable list)
            {
                w.BeginArray();
                foreach (var item in list)
                    WriteValue(w, item);
                w.EndArray();
                return;
            }

            w.BeginObject();
            foreach (FieldInfo field in DataFields(type))
            {
                w.Name(field.Name);
                WriteValue(w, field.GetValue(value));
            }
            w.EndObject();
        }

        /// <summary>An object's members by name, their values as they are (nothing copied): for <see cref="Serialize"/> to write.</summary>
        public static Dictionary<string, object> Members(object value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            var members = new Dictionary<string, object>();
            foreach (FieldInfo field in DataFields(value.GetType()))
                members[field.Name] = field.GetValue(value);
            return members;
        }

        private static readonly ConcurrentDictionary<Type, FieldInfo[]> Fields = new ConcurrentDictionary<Type, FieldInfo[]>();

        private static FieldInfo[] DataFields(Type type) => Fields.GetOrAdd(type, t => FindDataFields(t).ToArray());

        // Public instance fields, base class first, in declaration order; [NonSerialized] ones are skipped.
        private static IEnumerable<FieldInfo> FindDataFields(Type type)
        {
            var chain = new List<Type>();
            for (Type t = type; t != null && t != typeof(object); t = t.BaseType)
                chain.Insert(0, t);
            foreach (Type t in chain)
                foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    if (!f.IsNotSerialized && !f.IsInitOnly)
                        yield return f;
        }

        // ------------------------------------------------------------------ text -> tree

        /// <summary>
        /// Parses JSON text into a tree: objects become Dictionary&lt;string, object&gt;, arrays List&lt;object&gt;,
        /// numbers double (or long when integral and in range), plus string, bool and null.
        /// </summary>
        public static object Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            var p = new Parser(json);
            p.SkipWhitespace();
            object value = p.ReadValue();
            p.SkipWhitespace();
            if (!p.AtEnd)
                throw p.Error("unexpected text after the value");
            return value;
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s) { _s = s; }

            public bool AtEnd => _i >= _s.Length;

            public FormatException Error(string what) => new FormatException("JSON: " + what + " at character " + _i);

            public void SkipWhitespace()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            public object ReadValue()
            {
                if (AtEnd) throw Error("unexpected end");
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw Error("unexpected '" + c + "'");
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw Error("expected " + word);
                _i += word.Length;
            }

            private Dictionary<string, object> ReadObject()
            {
                var result = new Dictionary<string, object>();
                _i++; // {
                SkipWhitespace();
                if (!AtEnd && _s[_i] == '}') { _i++; return result; }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != '"') throw Error("expected a member name");
                    string name = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != ':') throw Error("expected ':'");
                    _i++;
                    SkipWhitespace();
                    result[name] = ReadValue();
                    SkipWhitespace();
                    if (AtEnd) throw Error("unterminated object");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == '}') { _i++; return result; }
                    throw Error("expected ',' or '}'");
                }
            }

            private List<object> ReadArray()
            {
                var result = new List<object>();
                _i++; // [
                SkipWhitespace();
                if (!AtEnd && _s[_i] == ']') { _i++; return result; }
                while (true)
                {
                    SkipWhitespace();
                    result.Add(ReadValue());
                    SkipWhitespace();
                    if (AtEnd) throw Error("unterminated array");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == ']') { _i++; return result; }
                    throw Error("expected ',' or ']'");
                }
            }

            private string ReadString()
            {
                var sb = new StringBuilder();
                _i++; // "
                while (true)
                {
                    if (AtEnd) throw Error("unterminated string");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (AtEnd) throw Error("unterminated escape");
                    char e = _s[_i++];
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
                            if (_i + 4 > _s.Length) throw Error("short \\u escape");
                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw Error("bad escape \\" + e);
                    }
                }
            }

            private object ReadNumber()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                while (_i < _s.Length && "0123456789.eE+-".IndexOf(_s[_i]) >= 0) _i++;
                string text = _s.Substring(start, _i - start);
                if (text.IndexOfAny(new[] { '.', 'e', 'E' }) < 0
                    && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integral))
                    return integral;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                    return number;
                throw Error("bad number '" + text + "'");
            }
        }
    }

    /// <summary>Writes JSON text token by token; commas and (optionally) indentation are handled for the caller.</summary>
    public sealed class JsonTextWriter
    {
        private readonly StringBuilder _sb = new StringBuilder();
        private readonly bool _indented;
        private readonly Stack<bool> _hasItems = new Stack<bool>();
        private bool _afterName;

        public JsonTextWriter(bool indented = false) { _indented = indented; }

        public override string ToString() => _sb.ToString();

        public void BeginObject() { BeforeValue(); _sb.Append('{'); _hasItems.Push(false); }
        public void EndObject() { Close('}'); }
        public void BeginArray() { BeforeValue(); _sb.Append('['); _hasItems.Push(false); }
        public void EndArray() { Close(']'); }

        public void Name(string name)
        {
            BeforeValue();
            Quote(name);
            _sb.Append(_indented ? ": " : ":");
            _afterName = true;
        }

        public void String(string value) { BeforeValue(); Quote(value); }
        public void Bool(bool value) { BeforeValue(); _sb.Append(value ? "true" : "false"); }
        public void Null() { BeforeValue(); _sb.Append("null"); }
        public void Number(string text) { BeforeValue(); _sb.Append(text); }

        private void BeforeValue()
        {
            if (_afterName) { _afterName = false; return; }
            if (_hasItems.Count == 0) return;
            if (_hasItems.Peek()) _sb.Append(',');
            _hasItems.Pop();
            _hasItems.Push(true);
            NewLine();
        }

        private void Close(char bracket)
        {
            bool had = _hasItems.Pop();
            if (had) NewLine();
            _sb.Append(bracket);
        }

        private void NewLine()
        {
            if (!_indented) return;
            _sb.Append('\n');
            _sb.Append(' ', _hasItems.Count * 2);
        }

        private void Quote(string s)
        {
            _sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    case '\b': _sb.Append("\\b"); break;
                    case '\f': _sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else _sb.Append(c);
                        break;
                }
            }
            _sb.Append('"');
        }
    }
}
