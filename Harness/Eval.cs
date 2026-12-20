using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// C# snippets for the eval command.
    ///
    /// The game's Unity player runtime has assembly-level Reflection.Emit disabled
    /// (AssemblyBuilder.DefineDynamicAssembly throws PlatformNotSupportedException), so an in-process
    /// compiler such as mcs cannot emit code. Instead the snippet is wrapped in a static method and
    /// compiled by Roslyn (csc.exe, path from -vcHarnessCsc) against exactly the assemblies the game has
    /// loaded, on a worker thread; the DLL is then loaded from bytes and run on the main thread.
    /// The csc compiler server (-shared) keeps a warm compile around half a second.
    /// </summary>
    internal static class Eval
    {
        private static int _counter;

        private const string Usings =
            "using System; using System.Linq; using System.Collections; using System.Collections.Generic;\n" +
            "using UnityEngine; using HarmonyLib; using SailwindVirtualCrew; using SailwindVirtualCrew.Harness;\n" +
            "using Object = UnityEngine.Object; using Random = UnityEngine.Random; using Debug = UnityEngine.Debug;\n";

        public sealed class Compiled
        {
            public MethodInfo Entry;
            public string Warnings;
            public double CompileSeconds;
            public string Form;
        }

        /// <summary>
        /// Compile <paramref name="code"/>. Forms tried in order:
        /// a trailing expression is returned ("var b = GameState.currentBoat; b.name");
        /// if that expression is void, it runs as a statement and H.Result is returned;
        /// code ending in ';' or '}' runs as statements and returns H.Result (or its own 'return').
        /// The result is delivered through <paramref name="done"/> on the calling coroutine.
        /// </summary>
        public static IEnumerator Compile(string code, Action<Compiled> done, Action<string> fail)
        {
            string csc = HarnessPlugin.Options.CscPath;
            if (string.IsNullOrEmpty(csc) || !File.Exists(csc)) { fail("no C# compiler: launch with -vcHarnessCsc <path to Roslyn csc.exe> (the launcher finds Visual Studio's)"); yield break; }

            code = code.TrimEnd();
            // Keep the original text (and its newlines) in every form so error line numbers match.
            int split = LastTopLevelSemicolon(code);
            string head = split >= 0 ? code.Substring(0, split + 1) : "";
            string tail = split >= 0 ? code.Substring(split + 1) : code;
            bool hasTail = tail.Trim().Length > 0;
            bool looksLikeStatements = code.EndsWith(";") || code.EndsWith("}");

            var forms = new List<KeyValuePair<string, string>>();
            if (hasTail) forms.Add(new KeyValuePair<string, string>("expression", head + " return (object)(" + tail + "\n);"));
            forms.Add(new KeyValuePair<string, string>("statements", code + (hasTail && !looksLikeStatements ? "\n;" : "\n") + " return H.Result;"));

            string firstErrors = null, lastErrors = null;
            foreach (var form in forms)
            {
                string result = null, errors = null, warnings = null, dll = null;
                double seconds = 0;
                var worker = new Thread(() =>
                {
                    try { result = CompileOnWorker(csc, form.Value, out dll, out errors, out warnings, out seconds); }
                    catch (Exception e) { errors = e.GetType().Name + ": " + e.Message; }
                }) { IsBackground = true, Name = "VCHarness eval compile" };
                worker.Start();
                while (worker.IsAlive) yield return null;

                if (result != null)
                {
                    Assembly asm = Assembly.Load(File.ReadAllBytes(dll));
                    MethodInfo entry = asm.GetType(result).GetMethod("Run", BindingFlags.Public | BindingFlags.Static);
                    done(new Compiled { Entry = entry, Warnings = warnings, CompileSeconds = seconds, Form = form.Key });
                    yield break;
                }
                if (firstErrors == null) firstErrors = errors;
                lastErrors = errors;
            }
            // Report the errors of the form the code most likely meant.
            string report = looksLikeStatements || (firstErrors ?? "").Contains("void") ? lastErrors : firstErrors;
            fail("compile error:\n" + report);
        }

        /// <summary>Runs csc. Returns the generated type name, or null with <paramref name="errors"/> set.</summary>
        private static string CompileOnWorker(string csc, string body, out string dll, out string errors, out string warnings, out double seconds)
        {
            int n = Interlocked.Increment(ref _counter);
            string stamp = DateTime.Now.ToString("HHmmss") + "_" + n;
            string typeName = "VCHarnessSnippet_" + stamp;
            string dir = System.IO.Path.Combine(HarnessPlugin.Options.OutputDir, "eval");
            Directory.CreateDirectory(dir);
            string src = System.IO.Path.Combine(dir, "snippet_" + stamp + ".cs");
            dll = System.IO.Path.Combine(dir, "snippet_" + stamp + ".dll");
            string rsp = System.IO.Path.Combine(dir, "references.rsp");

            File.WriteAllText(src,
                Usings +
                "public static class " + typeName + "\n{\n    public static object Run()\n    {\n#line 1 \"snippet\"\n" +
                body + "\n#line default\n    }\n}\n");
            if (!File.Exists(rsp) || _referencesDirty) WriteReferences(rsp);

            var psi = new ProcessStartInfo(csc,
                "-nologo -shared -noconfig -nostdlib+ -target:library -langversion:latest -optimize- -warn:1 -nowarn:162,1701,1702 " +
                "-out:\"" + dll + "\" @\"" + rsp + "\" \"" + src + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = dir,
            };
            var sw = Stopwatch.StartNew();
            string output;
            using (Process p = Process.Start(psi))
            {
                output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                seconds = Math.Round(sw.Elapsed.TotalSeconds, 2);
                string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                errors = string.Join("\n", lines.Where(l => l.Contains(": error ")).Select(Clean).ToArray());
                warnings = string.Join("\n", lines.Where(l => l.Contains(": warning ")).Select(Clean).ToArray());
                if (warnings.Length == 0) warnings = null;
                if (p.ExitCode != 0 || !File.Exists(dll))
                {
                    if (errors.Length == 0) errors = output.Trim();
                    return null;
                }
            }
            errors = null;
            return typeName;
        }

        private static string Clean(string line)
        {
            // "D:\...\snippet_x.cs(3,5): error CS0103: ..." / "snippet(3,5): error ..." -> "snippet(3,5): error ..."
            return Regex.Replace(line, @"^.*?(snippet(_[\d_]+\.cs)?)\(", "snippet(").Trim();
        }

        private static bool _referencesDirty = true;

        /// <summary>Reference every loaded assembly that has a file, one per simple name.</summary>
        private static void WriteReferences(string rsp)
        {
            var sb = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.IsDynamic) continue;
                string loc;
                try { loc = a.Location; } catch { continue; }
                if (string.IsNullOrEmpty(loc) || !File.Exists(loc)) continue;
                string name = a.GetName().Name;
                if (name.StartsWith("snippet_") || name.StartsWith("VCHarnessSnippet") || !seen.Add(name)) continue;
                // After a hot reload, snippets compile against the newest generation instead of the torn-down first one.
                if (name == "SailwindVirtualCrew" && Commands.ModGeneration > 1 && Commands.ModDllPath != null)
                    loc = Commands.ModDllPath;
                if (name == Commands.CoreName && Commands.ModGeneration > 1 && Commands.CoreDllPath != null)
                    loc = Commands.CoreDllPath;
                sb.Append("-r:\"").Append(loc).Append("\"\n");
            }
            File.WriteAllText(rsp, sb.ToString());
            _referencesDirty = false;
        }

        /// <summary>Call after a new plugin/assembly may have loaded; the reference list is rebuilt next compile.</summary>
        public static void InvalidateReferences() => _referencesDirty = true;

        internal static int LastTopLevelSemicolon(string s)
        {
            int depth = 0, last = -1;
            char quote = '\0';
            bool verbatim = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (quote != '\0')
                {
                    if (c == '\\' && !verbatim) { i++; continue; }
                    if (c == quote)
                    {
                        if (verbatim && i + 1 < s.Length && s[i + 1] == '"') { i++; continue; }
                        quote = '\0';
                    }
                    continue;
                }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                if (c == '"' || c == '\'') { quote = c; verbatim = i > 0 && s[i - 1] == '@'; continue; }
                if (c == '(' || c == '{' || c == '[') depth++;
                else if (c == ')' || c == '}' || c == ']')
                {
                    depth--;
                    // A block statement ending at top level ("for (…) { … }") followed by another
                    // statement or the final expression is also a boundary. An initializer's '}'
                    // is followed by '.', ')', an operator or ';' instead.
                    if (c == '}' && depth == 0)
                    {
                        int j = i + 1;
                        while (j < s.Length && char.IsWhiteSpace(s[j])) j++;
                        if (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_' || s[j] == '@' || s[j] == '(' || s[j] == '"')) last = i;
                    }
                }
                else if (c == ';' && depth == 0) last = i;
            }
            return last;
        }
    }

    /// <summary>Helpers for eval snippets. Everything here is public so snippet code can use it.</summary>
    public static class H
    {
        /// <summary>Set this from a statement-only snippet to return a value.</summary>
        public static object Result;

        /// <summary>Values kept between eval calls (each snippet is a separate assembly): H.Vars["boat"] = ….</summary>
        public static readonly Dictionary<string, object> Vars = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public static GameObject Find(string nameOrPath) => Commands.ResolveObject(nameOrPath);

        public static T Comp<T>(string nameOrPath) where T : Component
        {
            GameObject go = Commands.ResolveObject(nameOrPath);
            return go ? go.GetComponent<T>() : null;
        }

        public static List<GameObject> FindAll(string nameSubstring, bool includeInactive = false) =>
            Resources.FindObjectsOfTypeAll<Transform>()
                .Where(t => t && t.hideFlags == HideFlags.None && t.gameObject.scene.IsValid()
                            && (includeInactive || t.gameObject.activeInHierarchy)
                            && t.name.IndexOf(nameSubstring, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(t => t.gameObject).ToList();

        public static string Path(Component c) => c ? Commands.Path(c.transform) : null;
        public static string Path(GameObject g) => g ? Commands.Path(g.transform) : null;

        /// <summary>Read a (possibly private) member path on an object: H.Get(agent, "_task.Status").</summary>
        public static object Get(object target, string path)
        {
            var chain = Reflect.Resolve(target, path);
            return chain[chain.Count - 1].Value;
        }

        /// <summary>Read a static path, including internal types: H.Get("SailwindVirtualCrew.CrewMovement.SomeInternal.Field").</summary>
        public static object Get(string staticPath)
        {
            var chain = Reflect.Resolve(null, staticPath);
            return chain[chain.Count - 1].Value;
        }

        public static T Get<T>(object target, string path) => (T)Get(target, path);

        public static void Set(object target, string path, object value) => Reflect.Assign(Reflect.Resolve(target, path), value);
        public static void Set(string staticPath, object value) => Reflect.Assign(Reflect.Resolve(null, staticPath), value);

        /// <summary>Call a (possibly private) method: H.Call(embarker, "PlayerDisembark").</summary>
        public static object Call(object target, string method, params object[] args)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            var chain = new List<Reflect.Link> { new Reflect.Link { Value = target, DeclaredType = target.GetType() } };
            return Invoke(chain, method, args);
        }

        // Out and ref parameters come back in the caller's array.
        private static object Invoke(List<Reflect.Link> chain, string method, object[] args)
        {
            var list = (args ?? new object[0]).ToList();
            object result = Reflect.Invoke(chain, method, list);
            for (int i = 0; i < list.Count; i++)
                if (!ReferenceEquals(args[i], list[i]))
                    args[i] = list[i];
            return result;
        }

        /// <summary>Call a static method on any loaded type, including internal ones.</summary>
        public static object CallStatic(string typeName, string method, params object[] args)
        {
            Type t = Reflect.FindType(typeName) ?? throw new ArgumentException("no type " + typeName);
            var chain = new List<Reflect.Link> { new Reflect.Link { Value = null, DeclaredType = t } };
            return Invoke(chain, method, args);
        }

        public static Type Type(string name) => Reflect.FindType(name);

        /// <summary>JSON-friendly dump of any value (same format as the get command).</summary>
        public static object Describe(object value, int depth = 1) => Reflect.Describe(value, depth);

        public static void Log(object message) => HarnessPlugin.Log.LogInfo("[eval] " + message);

        // Coroutine helpers: return one of these (or your own IEnumerator) from a snippet and the
        // reply waits for it. Set H.Result inside to return a value.
        public static IEnumerator Seconds(float realtimeSeconds)
        {
            float end = Time.realtimeSinceStartup + realtimeSeconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        public static IEnumerator Frames(int frames)
        {
            for (int i = 0; i < frames; i++) yield return null;
        }

        public static IEnumerator WaitUntil(Func<bool> condition, float timeoutSec = 30f)
        {
            float end = Time.realtimeSinceStartup + timeoutSec;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > end) throw new TimeoutException("H.WaitUntil timed out after " + timeoutSec + "s");
                yield return null;
            }
        }

        /// <summary>Run <paramref name="first"/>, then return <paramref name="then"/>() (e.g. wait, then capture a value).</summary>
        public static IEnumerator Then(IEnumerator first, Func<object> then)
        {
            yield return first;
            Result = then();
        }
    }
}
