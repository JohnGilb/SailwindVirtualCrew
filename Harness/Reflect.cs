using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Reflection paths for the get/set/call commands.
    ///
    /// Syntax: <c>root(.member | [index] | [Member=value])*</c>
    ///   root   - a type name (short or full) followed by a static member: <c>Sun.sun.globalTime</c>,
    ///            <c>SailwindVirtualCrew.VirtualCrewManager.Instance.Crew</c>; or omitted when the command
    ///            supplies a root object (<c>target</c> GameObject + optional <c>component</c> type).
    ///   member - field or property, public or not, instance or static, searched up the base types.
    ///   [3]    - list/array index; ["key"] dictionary key; [Name=Silas] first element whose member's
    ///            string form equals the value (case-insensitive).
    /// Writing through a struct (<c>transform.position.x</c> style) writes the modified copy back
    /// up the chain until it reaches a reference type.
    /// </summary>
    internal static class Reflect
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        // ------------------------------------------------------------ type lookup

        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);

        /// <summary>Find a loaded type by full name, then by short name (game and mod assemblies first).</summary>
        public static Type FindType(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (TypeCache.TryGetValue(name, out Type cached)) return cached;
            Type found = null;
            IEnumerable<Assembly> assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic)
                .OrderBy(a => AssemblyRank(a.GetName().Name));
            foreach (Assembly a in assemblies)
            {
                found = a.GetType(name, false, true);
                if (found != null) break;
            }
            if (found == null)
            {
                foreach (Assembly a in assemblies)
                {
                    Type[] types;
                    try { types = a.GetTypes(); }
                    catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                    found = types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal))
                         ?? types.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (found != null) break;
                }
            }
            if (found != null) TypeCache[name] = found;
            return found;
        }

        private static int AssemblyRank(string name)
        {
            switch (name)
            {
                case "Assembly-CSharp": return 0;
                case "SailwindVirtualCrew": return 1;
                case "UnityEngine.CoreModule": return 2;
                case "UnityEngine.PhysicsModule": return 3;
                case "SailwindVirtualCrew.Harness": return 4;
                default: return name.StartsWith("UnityEngine") ? 5 : name.StartsWith("System") || name == "mscorlib" ? 7 : 6;
            }
        }

        // ------------------------------------------------------------ path parsing

        internal sealed class Step
        {
            public string Member;      // .member
            public object Index;       // [3] (int) or ["key"] (string)
            public string FilterMember; // [Member=value]
            public string FilterValue;
            public override string ToString() =>
                Member != null ? "." + Member : FilterMember != null ? "[" + FilterMember + "=" + FilterValue + "]" : "[" + Index + "]";
        }

        public static List<Step> Parse(string path)
        {
            var steps = new List<Step>();
            int i = 0;
            path = path ?? "";
            while (i < path.Length)
            {
                char c = path[i];
                if (c == '.') { i++; continue; }
                if (c == '[')
                {
                    int close = FindClose(path, i);
                    string inner = path.Substring(i + 1, close - i - 1).Trim();
                    i = close + 1;
                    if (inner.Length >= 2 && (inner[0] == '"' || inner[0] == '\'') && inner[inner.Length - 1] == inner[0])
                        steps.Add(new Step { Index = inner.Substring(1, inner.Length - 2) });
                    else if (int.TryParse(inner, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                        steps.Add(new Step { Index = n });
                    else
                    {
                        int eq = inner.IndexOf('=');
                        if (eq <= 0) throw new FormatException("bad index '[" + inner + "]': use [3], [\"key\"] or [Member=value]");
                        string v = inner.Substring(eq + 1).Trim();
                        if (v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[v.Length - 1] == v[0]) v = v.Substring(1, v.Length - 2);
                        steps.Add(new Step { FilterMember = inner.Substring(0, eq).Trim(), FilterValue = v });
                    }
                    continue;
                }
                int start = i;
                while (i < path.Length && path[i] != '.' && path[i] != '[') i++;
                steps.Add(new Step { Member = path.Substring(start, i - start).Trim() });
            }
            return steps;
        }

        private static int FindClose(string s, int open)
        {
            char quote = '\0';
            for (int i = open + 1; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                if (c == '"' || c == '\'') { quote = c; continue; }
                if (c == ']') return i;
            }
            throw new FormatException("unclosed '[' in path");
        }

        // ------------------------------------------------------------ evaluation

        /// <summary>One resolved link: the value, and how to write it back into its container.</summary>
        internal sealed class Link
        {
            public object Container;   // null for statics
            public Type ContainerType;
            public Step Step;
            public MemberInfo Member;  // field/property for member steps
            public object Value;
            public Type DeclaredType;
        }

        /// <summary>
        /// Resolve a path. When <paramref name="root"/> is null the path must start with a type name;
        /// the longest dotted prefix that names a loaded type wins.
        /// </summary>
        public static List<Link> Resolve(object root, string path, int dropLast = 0)
        {
            List<Step> steps = Parse(path);
            var chain = new List<Link>();
            int first = 0;
            if (root == null)
            {
                Type t = null;
                for (int n = steps.Count - dropLast; n >= 1; n--)
                {
                    if (steps.Take(n).Any(s => s.Member == null)) continue;
                    t = FindType(string.Join(".", steps.Take(n).Select(s => s.Member)));
                    if (t != null) { first = n; break; }
                }
                if (t == null) throw new ArgumentException("path must start with a type name (e.g. Sun.sun.globalTime) or the command needs 'target'");
                chain.Add(new Link { Value = null, DeclaredType = t, ContainerType = t });
            }
            else
            {
                chain.Add(new Link { Value = root, DeclaredType = root.GetType() });
            }

            for (int i = first; i < steps.Count - dropLast; i++)
            {
                Link prev = chain[chain.Count - 1];
                Step step = steps[i];
                bool isStaticHolder = i == first && root == null;
                object container = isStaticHolder ? null : prev.Value;
                Type containerType = isStaticHolder ? prev.DeclaredType : prev.Value?.GetType();
                if (!isStaticHolder && (container == null || UnityBits.IsDestroyed(container)))
                    throw new NullReferenceException("null at '" + StepsToString(steps, i) + "'");
                chain.Add(Apply(container, containerType, step));
            }
            return chain;
        }

        private static string StepsToString(List<Step> steps, int upTo) =>
            string.Concat(steps.Take(upTo).Select(s => s.ToString())).TrimStart('.');

        private static Link Apply(object container, Type type, Step step)
        {
            var link = new Link { Container = container, ContainerType = type, Step = step };
            if (step.Member != null)
            {
                MemberInfo m = FindMember(type, step.Member);
                if (m == null)
                {
                    // GameObject/Component convenience: ".CrewAgent" fetches a component by type name.
                    if (container is UnityEngine.Object && UnityBits.TryComponent(container, step.Member, out object comp, out Type ct))
                    {
                        link.Value = comp;
                        link.DeclaredType = ct;
                        return link;
                    }
                    throw new MissingMemberException(type.FullName + " has no field or property '" + step.Member + "'");
                }
                link.Member = m;
                if (m is FieldInfo f) { link.Value = f.GetValue(f.IsStatic ? null : container); link.DeclaredType = f.FieldType; }
                else
                {
                    var p = (PropertyInfo)m;
                    MethodInfo getter = p.GetGetMethod(true);
                    if (getter == null) throw new MemberAccessException(type.FullName + "." + step.Member + " has no getter");
                    link.Value = p.GetValue(getter.IsStatic ? null : container, null);
                    link.DeclaredType = p.PropertyType;
                }
                return link;
            }

            if (step.FilterMember != null)
            {
                if (!(container is IEnumerable seq)) throw new ArgumentException("[" + step.FilterMember + "=...] needs a collection");
                foreach (object item in seq)
                {
                    if (item == null) continue;
                    MemberInfo m = FindMember(item.GetType(), step.FilterMember);
                    object v = m is FieldInfo f ? f.GetValue(item) : m is PropertyInfo p ? p.GetValue(item, null) : null;
                    if (v != null && string.Equals(Convert.ToString(v, CultureInfo.InvariantCulture), step.FilterValue, StringComparison.OrdinalIgnoreCase))
                    {
                        link.Value = item;
                        link.DeclaredType = item.GetType();
                        return link;
                    }
                }
                throw new KeyNotFoundException("no element with " + step.FilterMember + "=" + step.FilterValue);
            }

            if (container is IDictionary dict)
            {
                object key = ConvertKey(step.Index, dict);
                if (!dict.Contains(key)) throw new KeyNotFoundException("no key '" + step.Index + "'");
                link.Value = dict[key];
                link.DeclaredType = link.Value?.GetType() ?? typeof(object);
                return link;
            }
            if (container is IList list && step.Index is int idx)
            {
                if (idx < 0) idx += list.Count;
                if (idx < 0 || idx >= list.Count) throw new IndexOutOfRangeException("index " + step.Index + " outside 0.." + (list.Count - 1));
                link.Step = new Step { Index = idx };
                link.Value = list[idx];
                link.DeclaredType = type.IsArray ? type.GetElementType() : link.Value?.GetType() ?? typeof(object);
                return link;
            }
            if (container is IEnumerable e && step.Index is int k)
            {
                object item = e.Cast<object>().ElementAtOrDefault(k);
                link.Value = item;
                link.DeclaredType = item?.GetType() ?? typeof(object);
                return link;
            }
            throw new ArgumentException(type.FullName + " cannot be indexed with [" + step.Index + "]");
        }

        private static object ConvertKey(object index, IDictionary dict)
        {
            Type dt = dict.GetType();
            Type keyType = dt.IsGenericType ? dt.GetGenericArguments()[0] : typeof(object);
            return ConvertTo(index, keyType);
        }

        public static MemberInfo FindMember(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                FieldInfo f = t.GetField(name, flags);
                if (f != null) return f;
                PropertyInfo p = t.GetProperties(flags).FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0);
                if (p != null) return p;
            }
            // Case-insensitive fallback.
            for (Type t = type; t != null; t = t.BaseType)
            {
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly | BindingFlags.IgnoreCase;
                FieldInfo f = t.GetField(name, flags);
                if (f != null) return f;
                PropertyInfo p = t.GetProperties(flags).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) && x.GetIndexParameters().Length == 0);
                if (p != null) return p;
            }
            return null;
        }

        // ------------------------------------------------------------ writing

        /// <summary>Assign <paramref name="jsonValue"/> at the end of the chain, writing structs back up.</summary>
        public static object Assign(List<Link> chain, object jsonValue)
        {
            Link last = chain[chain.Count - 1];
            object converted = ConvertTo(jsonValue, last.DeclaredType);
            object value = converted;
            for (int i = chain.Count - 1; i >= 1; i--)
            {
                Link link = chain[i];
                object container = link.Container;
                WriteInto(container, link, value);
                // Structs were copied out of their parent; write the modified copy back.
                if (container == null || !container.GetType().IsValueType || i == 1) break;
                value = container;
            }
            return converted;
        }

        private static void WriteInto(object container, Link link, object value)
        {
            if (link.Member is FieldInfo f)
            {
                if (f.IsLiteral) throw new MemberAccessException(f.Name + " is const");
                f.SetValue(f.IsStatic ? null : container, value);
                return;
            }
            if (link.Member is PropertyInfo p)
            {
                MethodInfo setter = p.GetSetMethod(true);
                if (setter == null)
                {
                    // Auto-property without a setter: write its backing field.
                    FieldInfo backing = FindMember(p.DeclaringType, "<" + p.Name + ">k__BackingField") as FieldInfo;
                    if (backing == null) throw new MemberAccessException(p.Name + " is read-only");
                    backing.SetValue(backing.IsStatic ? null : container, value);
                    return;
                }
                p.SetValue(setter.IsStatic ? null : container, value, null);
                return;
            }
            if (container is IDictionary dict) { dict[ConvertKey(link.Step.Index, dict)] = value; return; }
            if (container is IList list && link.Step.Index is int idx) { list[idx] = value; return; }
            throw new InvalidOperationException("cannot assign through " + link.Step);
        }

        // ------------------------------------------------------------ calls

        public static object Invoke(List<Link> holderChain, string methodName, List<object> jsonArgs)
        {
            Link holder = holderChain[holderChain.Count - 1];
            bool isStaticHolder = holderChain.Count == 1 && holder.Value == null;
            Type type = isStaticHolder ? holder.DeclaredType : holder.Value?.GetType();
            object target = isStaticHolder ? null : holder.Value;
            if (type == null) throw new NullReferenceException("method target is null");
            jsonArgs = jsonArgs ?? new List<object>();

            var candidates = new List<MethodInfo>();
            for (Type t = type; t != null; t = t.BaseType)
                candidates.AddRange(t.GetMethods(All | BindingFlags.DeclaredOnly)
                    .Where(m => string.Equals(m.Name, methodName, StringComparison.OrdinalIgnoreCase) && !m.IsGenericMethodDefinition));
            if (candidates.Count == 0) throw new MissingMethodException(type.FullName + " has no method '" + methodName + "'");

            Exception lastError = null;
            foreach (MethodInfo m in candidates.OrderBy(m => m.Name == methodName ? 0 : 1))
            {
                ParameterInfo[] ps = m.GetParameters();
                int required = ps.Count(p => !p.IsOptional);
                if (jsonArgs.Count < required || jsonArgs.Count > ps.Length) continue;
                if (!m.IsStatic && target == null) continue;
                object[] call = new object[ps.Length];
                try
                {
                    for (int i = 0; i < ps.Length; i++)
                        call[i] = i < jsonArgs.Count ? ConvertTo(jsonArgs[i], ps[i].ParameterType) : ps[i].DefaultValue;
                }
                catch (Exception e) { lastError = e; continue; }
                try
                {
                    object result = m.Invoke(m.IsStatic ? null : target, call);
                    // What came back by ref and out parameters.
                    for (int i = 0; i < jsonArgs.Count; i++)
                        if (ps[i].ParameterType.IsByRef)
                            jsonArgs[i] = call[i];
                    return result;
                }
                catch (TargetInvocationException e) { throw e.InnerException ?? e; }
            }
            throw new ArgumentException("no overload of " + type.Name + "." + methodName + " takes these " + jsonArgs.Count + " argument(s)"
                + (lastError != null ? " (" + lastError.Message + ")" : "") + "; overloads: "
                + string.Join("; ", candidates.Select(Signature)));
        }

        public static string Signature(MethodInfo m) =>
            (m.IsStatic ? "static " : "") + m.ReturnType.Name + " " + m.Name + "(" +
            string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) + ")";

        // ------------------------------------------------------------ conversion

        public static object ConvertTo(object json, Type type)
        {
            if (type == typeof(object)) return json;
            Type underlying = Nullable.GetUnderlyingType(type);
            if (json == null)
            {
                if (!type.IsValueType || underlying != null) return null;
                throw new ArgumentException("null is not a valid " + type.Name);
            }
            if (underlying != null) type = underlying;
            if (type.IsInstanceOfType(json) && !(json is double)) return json;

            List<object> list = json as List<object>;
            if (type == typeof(Vector3)) { float[] f = Floats(list, 3, "Vector3"); return new Vector3(f[0], f[1], f[2]); }
            if (type == typeof(Vector2)) { float[] f = Floats(list, 2, "Vector2"); return new Vector2(f[0], f[1]); }
            if (type == typeof(Quaternion))
            {
                if (list != null && list.Count == 4) { float[] q = Floats(list, 4, "Quaternion"); return new Quaternion(q[0], q[1], q[2], q[3]); }
                float[] e = Floats(list, 3, "Quaternion (euler)"); return UnityBits.Euler(e[0], e[1], e[2]);
            }
            if (type == typeof(Color))
            {
                if (list == null || list.Count < 3) throw new ArgumentException("Color needs [r,g,b] or [r,g,b,a]");
                float[] c = Floats(list, list.Count, "Color");
                return new Color(c[0], c[1], c[2], c.Length > 3 ? c[3] : 1f);
            }
            if (type.IsEnum)
            {
                if (json is string s) return Enum.Parse(type, s, true);
                return Enum.ToObject(type, Convert.ToInt64(json, CultureInfo.InvariantCulture));
            }
            if (typeof(UnityEngine.Object).IsAssignableFrom(type) && json is string objName)
                return UnityBits.ObjectByName(objName, type);
            if (type.IsArray && list != null)
            {
                Type et = type.GetElementType();
                Array arr = Array.CreateInstance(et, list.Count);
                for (int i = 0; i < list.Count; i++) arr.SetValue(ConvertTo(list[i], et), i);
                return arr;
            }
            if (list != null && type.IsGenericType && typeof(IList).IsAssignableFrom(type))
            {
                Type et = type.GetGenericArguments()[0];
                var l = (IList)Activator.CreateInstance(type);
                foreach (object o in list) l.Add(ConvertTo(o, et));
                return l;
            }
            if (json is IConvertible && typeof(IConvertible).IsAssignableFrom(type))
                return Convert.ChangeType(json, type, CultureInfo.InvariantCulture);
            throw new ArgumentException("cannot convert " + MiniJson.Write(json) + " to " + type.FullName);
        }

        private static float[] Floats(List<object> list, int n, string what)
        {
            if (list == null || list.Count != n) throw new ArgumentException(what + " needs an array of " + n + " numbers");
            return list.Select(o => Convert.ToSingle(o, CultureInfo.InvariantCulture)).ToArray();
        }

        // ------------------------------------------------------------ describing values

        /// <summary>
        /// Turn any value into JSON-friendly data. Primitives, enums and Unity vectors pass through;
        /// Unity objects become a short reference; collections list up to <paramref name="maxItems"/>;
        /// other objects expand their fields and properties while <paramref name="depth"/> &gt; 0.
        /// </summary>
        public static object Describe(object v, int depth = 1, int maxItems = 50)
        {
            if (v == null) return null;
            if (UnityBits.IsDestroyed(v)) return null;
            Type t = v.GetType();
            if (v is string || v is bool || t.IsPrimitive || v is decimal) return v;
            if (v is Enum) return v.ToString();
            if (v is Vector3 || v is Vector2 || v is Quaternion) return v;
            if (v is Color col) return new[] { col.r, col.g, col.b, col.a };
            if (v is Vector4 v4) return new[] { v4.x, v4.y, v4.z, v4.w };
            if (v is Delegate d) return "<delegate " + d.Method.Name + ">";

            if (v is UnityEngine.Object && (depth <= 0 || v is GameObject || v is Transform))
                return UnityBits.Describe(v, depth);

            if (v is IDictionary dict)
            {
                var o = new Dictionary<string, object>();
                int n = 0;
                foreach (DictionaryEntry kv in dict)
                {
                    if (n++ >= maxItems) { o["$truncated"] = dict.Count; break; }
                    o[Convert.ToString(kv.Key, CultureInfo.InvariantCulture)] = depth > 0 ? Describe(kv.Value, depth - 1, maxItems) : Short(kv.Value);
                }
                return o;
            }
            if (v is IEnumerable seq && !(v is Transform))
            {
                var list = new List<object>();
                int n = 0, total = 0;
                foreach (object item in seq)
                {
                    total++;
                    if (n >= maxItems) continue;
                    list.Add(depth > 0 ? Describe(item, depth - 1, maxItems) : Short(item));
                    n++;
                }
                if (total > n) list.Add("<" + (total - n) + " more of " + total + ">");
                return list;
            }

            if (depth <= 0) return Short(v);

            var fields = new Dictionary<string, object> { { "$type", t.FullName } };
            if (v is UnityEngine.Object) UnityBits.AddIdentity(v, fields);
            foreach (MemberInfo m in DescribableMembers(t))
            {
                string name = m.Name;
                if (name.EndsWith("k__BackingField")) continue;
                try
                {
                    object val = m is FieldInfo f ? f.GetValue(v) : ((PropertyInfo)m).GetValue(v, null);
                    fields[name] = Describe(val, depth - 1, maxItems);
                }
                catch (Exception e)
                {
                    fields[name] = "<" + (e.InnerException ?? e).GetType().Name + ">";
                }
            }
            return fields;
        }

        private static IEnumerable<MemberInfo> DescribableMembers(Type t)
        {
            var seen = new HashSet<string>();
            bool unity = typeof(UnityEngine.Object).IsAssignableFrom(t);
            for (Type x = t; x != null && x != typeof(object); x = x.BaseType)
            {
                // For Unity types only show the user-level fields (MonoBehaviour and below hold engine plumbing).
                if (unity && (x == typeof(MonoBehaviour) || x == typeof(Behaviour) || x == typeof(Component) || x == typeof(UnityEngine.Object))) break;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                foreach (FieldInfo f in x.GetFields(flags))
                {
                    if (f.Name.EndsWith("k__BackingField"))
                    {
                        // Show auto-properties under their property name instead.
                        continue;
                    }
                    if (seen.Add(f.Name)) yield return f;
                }
                foreach (PropertyInfo p in x.GetProperties(flags))
                {
                    if (p.GetIndexParameters().Length > 0 || p.GetGetMethod(true) == null) continue;
                    if (unity && x.Namespace != null && x.Namespace.StartsWith("UnityEngine")) continue;
                    if (seen.Add(p.Name)) yield return p;
                }
            }
        }

        private static object Short(object v)
        {
            if (v == null) return null;
            if (v is UnityEngine.Object) return UnityBits.IsDestroyed(v) ? null : UnityBits.Ref(v);
            Type t = v.GetType();
            if (v is string || v is bool || t.IsPrimitive || v is decimal || v is Vector3 || v is Vector2 || v is Quaternion) return v;
            if (v is Enum) return v.ToString();
            if (v is ICollection c) return "<" + t.Name + " count=" + c.Count + ">";
            string s;
            try { s = v.ToString(); } catch { s = null; }
            return s == null || s == t.FullName ? "<" + t.Name + ">" : "<" + t.Name + "> " + s;
        }

        /// <summary>Method list for a value or type, for discovery.</summary>
        public static List<object> Methods(Type t, string filter)
        {
            return t.GetMethods(All)
                .Where(m => !m.IsSpecialName && m.DeclaringType != typeof(object) && m.DeclaringType != typeof(UnityEngine.Object)
                            && m.DeclaringType != typeof(Component) && m.DeclaringType != typeof(MonoBehaviour) && m.DeclaringType != typeof(Behaviour))
                .Where(m => filter == null || m.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => (object)Signature(m))
                .Distinct()
                .OrderBy(s => (string)s)
                .ToList();
        }
    }

    /// <summary>
    /// Every direct Unity engine call Reflect makes, kept out of line. .NET Framework (the unit tests) cannot
    /// bind Unity's native calls, and it fails a whole method when compiling it if the method contains one, so
    /// Reflect's pure paths must not contain them. In game this changes nothing.
    /// </summary>
    internal static class UnityBits
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsDestroyed(object v) => v is UnityEngine.Object o && o == null;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool TryComponent(object container, string typeName, out object component, out Type type)
        {
            component = null;
            type = null;
            GameObject go = container as GameObject ?? (container as Component)?.gameObject;
            Type ct = go ? Reflect.FindType(typeName) : null;
            if (ct == null || !typeof(Component).IsAssignableFrom(ct)) return false;
            component = go.GetComponent(ct);
            type = ct;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Quaternion Euler(float x, float y, float z) => Quaternion.Euler(x, y, z);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static object ObjectByName(string objName, Type type)
        {
            // A GameObject name or path; component types are fetched from that object.
            GameObject go = Commands.ResolveObject(objName);
            if (!go) throw new ArgumentException("no GameObject matches '" + objName + "'");
            if (type == typeof(GameObject)) return go;
            if (type == typeof(Transform)) return go.transform;
            Component comp = go.GetComponent(type);
            if (!comp) throw new ArgumentException(objName + " has no " + type.Name);
            return comp;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static object Describe(object v, int depth)
        {
            if (v is GameObject go)
                return new Dictionary<string, object>
                {
                    { "$type", "GameObject" }, { "path", Commands.Path(go.transform) }, { "active", go.activeInHierarchy },
                    { "position", go.transform.position },
                    { "components", go.GetComponents<Component>().Where(c => c).Select(c => c.GetType().Name).ToList() },
                };
            if (v is Transform tr)
                return new Dictionary<string, object>
                {
                    { "$type", v.GetType().Name }, { "path", Commands.Path(tr) }, { "position", tr.position }, { "euler", tr.eulerAngles },
                    { "localPosition", tr.localPosition }, { "localEuler", tr.localEulerAngles }, { "childCount", tr.childCount },
                };
            return Ref(v);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AddIdentity(object v, Dictionary<string, object> fields)
        {
            var o = (UnityEngine.Object)v;
            fields["$name"] = o.name;
            if (o is Component c) fields["$path"] = Commands.Path(c.transform);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static object Ref(object v)
        {
            var o = (UnityEngine.Object)v;
            if (o is Component c) return "<" + o.GetType().Name + "> " + Commands.Path(c.transform);
            if (o is GameObject g) return "<GameObject> " + Commands.Path(g.transform);
            return "<" + o.GetType().Name + "> " + o.name;
        }
    }
}
