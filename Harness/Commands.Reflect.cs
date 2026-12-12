using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>get / set / call / methods: reflection over game and mod state. See <see cref="Reflect"/>.</summary>
    internal static partial class Commands
    {
        /// <summary>
        /// Root object for a reflection command: {target:'GameObject'} optionally narrowed by
        /// {component:'TypeName'}. Null means the path starts with a type name.
        /// </summary>
        private static object ReflectRoot(Args a)
        {
            if (!a.Has("target")) return null;
            GameObject go = ResolveObject(a.Str("target"));
            if (!go) throw new ArgumentException("no GameObject matches '" + a.Str("target") + "'");
            if (!a.Has("component")) return go;
            string cname = a.Str("component");
            Type ct = Reflect.FindType(cname);
            Component c = ct != null && typeof(Component).IsAssignableFrom(ct)
                ? go.GetComponent(ct)
                : go.GetComponents<Component>().FirstOrDefault(x => x && x.GetType().Name.Equals(cname, StringComparison.OrdinalIgnoreCase));
            if (!c) throw new ArgumentException(Path(go.transform) + " has no component '" + cname + "'");
            return c;
        }

        private static IEnumerator Get(Args a, Reply r)
        {
            object root = ReflectRoot(a);
            string path = a.Str("path", "");
            List<Reflect.Link> chain = Reflect.Resolve(root, path);
            Reflect.Link last = chain[chain.Count - 1];
            var result = new Dictionary<string, object>
            {
                { "path", path },
                { "type", (last.Value?.GetType() ?? last.DeclaredType)?.FullName },
                { "value", Reflect.Describe(last.Value, a.Int("depth", 1), a.Int("maxItems", 50)) },
            };
            if (a.Bool("methods", false))
                result["methods"] = Reflect.Methods(last.Value?.GetType() ?? last.DeclaredType, a.Str("filter"));
            r.Result = result;
            yield break;
        }

        private static IEnumerator Set(Args a, Reply r)
        {
            if (!a.Has("path")) { r.Error = "'path' is required"; yield break; }
            object root = ReflectRoot(a);
            string path = a.Str("path");
            List<Reflect.Link> chain = Reflect.Resolve(root, path);
            if (chain.Count < 2) { r.Error = "path must name a member to assign"; yield break; }
            object old = Reflect.Describe(chain[chain.Count - 1].Value, 0);
            object assigned = Reflect.Assign(chain, a.Raw("value"));
            // Read back through a fresh resolve so property setters that clamp or reject are visible.
            object now;
            try { List<Reflect.Link> again = Reflect.Resolve(root, path); now = Reflect.Describe(again[again.Count - 1].Value, 0); }
            catch (Exception e) { now = "<re-read failed: " + e.Message + ">"; }
            r.Result = new Dictionary<string, object> { { "path", path }, { "old", old }, { "assigned", Reflect.Describe(assigned, 0) }, { "now", now } };
        }

        private static IEnumerator Call(Args a, Reply r)
        {
            if (!a.Has("path")) { r.Error = "'path' is required (… .MethodName)"; yield break; }
            object root = ReflectRoot(a);
            string path = a.Str("path");
            List<Reflect.Step> steps = Reflect.Parse(path);
            Reflect.Step methodStep = steps.LastOrDefault();
            if (methodStep?.Member == null) { r.Error = "path must end in a method name"; yield break; }
            List<Reflect.Link> holder = Reflect.Resolve(root, path, dropLast: 1);
            var callArgs = a.Raw("args") as List<object> ?? (a.Has("args") ? new List<object> { a.Raw("args") } : new List<object>());
            object ret = Reflect.Invoke(holder, methodStep.Member, callArgs);

            bool waited = false;
            if (ret is IEnumerator routine && a.Bool("wait", true))
            {
                // Game coroutines: run to completion inside this command (WaitForSeconds etc. still work).
                waited = true;
                yield return routine;
            }
            r.Result = new Dictionary<string, object>
            {
                { "path", path },
                { "returned", waited ? "<coroutine completed>" : Reflect.Describe(ret, a.Int("depth", 1), a.Int("maxItems", 50)) },
            };
        }

        private static IEnumerator Methods(Args a, Reply r)
        {
            object root = ReflectRoot(a);
            string path = a.Str("path", "");
            Type t;
            if (root == null && Reflect.FindType(path) is Type direct) t = direct;
            else
            {
                List<Reflect.Link> chain = Reflect.Resolve(root, path);
                Reflect.Link last = chain[chain.Count - 1];
                t = last.Value?.GetType() ?? last.DeclaredType;
            }
            r.Result = new Dictionary<string, object> { { "type", t.FullName }, { "methods", Reflect.Methods(t, a.Str("filter")) } };
            yield break;
        }
    }
}
