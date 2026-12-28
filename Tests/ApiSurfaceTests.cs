using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using SailwindVirtualCrew.Api;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// The Crew API's public surface (docs/CrewApi.md): every type in the SailwindVirtualCrew.Api namespaces and
    /// every type marked [PublicApi], with their public and protected members, compared with Tests/ApiSurface.txt.
    ///
    /// When the surface changes on purpose, run the tests once with VC_UPDATE_API_SURFACE=1 to rewrite the snapshot.
    /// VirtualCrewApi.ApiVersion is bumped once between two releases, however often the surface changes in between:
    /// mods only ever see the released ones. So the rewrite is refused only when the surface breaks faith with the last
    /// release, the snapshot in the newest git tag (reachable from HEAD) that has one: since then an addition needs a
    /// higher version, and a removal or change a higher major. Fetch the tags (git fetch --tags) after a release made
    /// on GitHub. Before the first release with a snapshot, and without git, each rewrite needs a bump.
    ///
    /// Beta areas ([BetaApi], e.g. downtime) are left out of that and kept in Tests/ApiSurface.Beta.txt, one section
    /// per area headed by its BetaVersion. A beta area may change in any version, but each change needs its
    /// BetaVersion bumped (then VC_UPDATE_API_SURFACE=1, as above), and no stable type may name a beta type.
    /// </summary>
    [TestFixture]
    public class ApiSurfaceTests
    {
        private const string SnapshotName = "ApiSurface.txt";
        private const string BetaSnapshotName = "ApiSurface.Beta.txt";
        private const BindingFlags Declared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        [Test]
        public void TheSurfaceMatchesTheSnapshot()
        {
            string path = SnapshotPath();
            string actual = Describe();
            string expected = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : null;
            if (expected == actual)
                return;

            string version = VersionLine();
            bool update = Environment.GetEnvironmentVariable("VC_UPDATE_API_SURFACE") == "1";
            string tag = LastReleaseWithSnapshot(out string released);
            string verdict = RewriteVerdict(tag != null ? released : null, expected, actual);
            if (update && verdict == null)
            {
                File.WriteAllText(path, actual);
                Assert.Pass("snapshot rewritten for " + version);
            }

            string diff = Diff(expected ?? "", actual);
            Assert.Fail(verdict == null
                ? "The API surface changed, and " + version + " covers it: rerun with VC_UPDATE_API_SURFACE=1 to accept it.\n" + diff
                : "The API surface changed" + (tag != null ? " since release " + tag : "") + ": " + verdict + "\nThen rerun with VC_UPDATE_API_SURFACE=1.\n" + diff);
        }

        // Null when the snapshot may be rewritten: against the last release if there is one, else the snapshot itself.
        internal static string RewriteVerdict(string released, string snapshot, string actual) =>
            released != null ? ReleaseVerdict(released, actual)
            : snapshot == null || FirstLine(snapshot) != FirstLine(actual) ? null
            : "bump VirtualCrewApi.ApiVersion (minor to add, major to change or remove).";

        [TestCase("ApiVersion 1.1\n\nA\n  m\n", "ApiVersion 1.2\n\nA\n  m\n  n\n", "ApiVersion 1.2\n\nA\n  m\n  n\n  o\n", true, TestName = "One bump covers every addition until the next release")]
        [TestCase("ApiVersion 1.1\n\nA\n  m\n", "ApiVersion 1.2\n\nA\n  m\n  n\n", "ApiVersion 1.2\n\nA\n  m\n", true, TestName = "What was never released may go again")]
        [TestCase("ApiVersion 1.2\n\nA\n  m\n", "ApiVersion 1.2\n\nA\n  m\n", "ApiVersion 1.2\n\nA\n  m\n  n\n", false, TestName = "After a release the next addition needs a bump")]
        [TestCase(null, "ApiVersion 1.2\n\nA\n  m\n", "ApiVersion 1.2\n\nA\n  m\n  n\n", false, TestName = "With no release to go by each rewrite needs a bump")]
        public void RewriteRules(string released, string snapshot, string actual, bool ok)
        {
            Assert.That(RewriteVerdict(released, snapshot, actual) == null, Is.EqualTo(ok));
        }

        [Test]
        public void TheBetaSurfaceMatchesItsSnapshot()
        {
            string path = SnapshotPath(BetaSnapshotName);
            string actual = DescribeBeta();
            string expected = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : "";
            if (expected == actual)
                return;

            string verdict = BetaVerdict(expected, actual);
            bool update = Environment.GetEnvironmentVariable("VC_UPDATE_API_SURFACE") == "1";
            if (update && verdict == null)
            {
                File.WriteAllText(path, actual);
                Assert.Pass("beta snapshot rewritten");
            }
            Assert.Fail((verdict ?? "The beta surface changed and every changed area has a new BetaVersion: rerun with VC_UPDATE_API_SURFACE=1 to accept it.")
                + "\n" + Diff(expected, actual));
        }

        [TestCase("Beta a 1\n\nT\n  m\n", "Beta a 2\n\nT\n  n\n", true, TestName = "A beta change with its BetaVersion bumped passes")]
        [TestCase("Beta a 1\n\nT\n  m\n", "Beta a 1\n\nT\n  n\n", false, TestName = "A beta change without a bump fails")]
        [TestCase("Beta a 1\n\nT\n  m\n", "Beta a 0\n\nT\n  n\n", false, TestName = "A lower BetaVersion fails")]
        [TestCase("Beta a 1\n\nT\n  m\n", "", true, TestName = "An area that graduated or went passes")]
        [TestCase("", "Beta a 1\n\nT\n  m\n", true, TestName = "A new area passes")]
        [TestCase("Beta a 1\n\nT\n  m\n", "Beta a 1\n\nT\n  m\n\nBeta b 1\n\nU\n  m\n", true, TestName = "A new area after an unchanged one passes")]
        [TestCase("Beta a 1\n\nT\n  m\nBeta b 1\n\nU\n  m\n", "Beta a 1\n\nT\n  m\nBeta b 1\n\nU\n  n\n", false, TestName = "Each area is judged on its own")]
        public void BetaRules(string before, string after, bool ok)
        {
            Assert.That(BetaVerdict(before, after) == null, Is.EqualTo(ok));
        }

        // Null when every beta area that changed has a higher BetaVersion; otherwise what's wrong.
        internal static string BetaVerdict(string before, string after)
        {
            var was = BetaSections(before);
            var problems = new List<string>();
            foreach (var area in BetaSections(after))
            {
                if (!was.TryGetValue(area.Key, out var old) || old.Body == area.Value.Body)
                    continue;
                if (area.Value.Version <= old.Version)
                    problems.Add("beta area '" + area.Key + "' changed without a BetaVersion bump (was " + old.Version + ", now " + area.Value.Version + ")");
            }
            return problems.Count == 0 ? null : string.Join("\n", problems) + ": bump its BetaVersion, then rerun with VC_UPDATE_API_SURFACE=1.";
        }

        private struct BetaSection
        {
            internal int Version;
            internal string Body;
        }

        // "Beta <area> <version>" lines split the snapshot into areas.
        private static Dictionary<string, BetaSection> BetaSections(string text)
        {
            var sections = new Dictionary<string, BetaSection>();
            string area = null;
            int version = 0;
            var body = new StringBuilder();
            void Close() { if (area != null) sections[area] = new BetaSection { Version = version, Body = body.ToString().TrimEnd('\n') }; }
            foreach (var line in text.Split('\n'))
            {
                if (line.StartsWith("Beta ", StringComparison.Ordinal))
                {
                    Close();
                    var parts = line.Split(' ');
                    area = parts.Length > 1 ? parts[1] : "";
                    version = parts.Length > 2 && int.TryParse(parts[2], out int v) ? v : 0;
                    body.Clear();
                }
                else
                    body.Append(line).Append('\n');
            }
            Close();
            return sections;
        }

        [Test]
        public void EveryBetaAreaHasABetaVersion()
        {
            var missing = BetaAreas().Where(a => BetaVersionOf(a) == null).ToList();
            Assert.That(missing, Is.Empty, "each beta area needs a public static readonly int BetaVersion on one of its types");
        }

        [Test]
        public void StableTypesDoNotNameBetaTypes()
        {
            // A stable member that takes or returns a beta type would lock it, or break when it changes.
            var beta = new HashSet<Type>(ContractTypes().Where(IsBeta));
            var leaks = new List<string>();
            foreach (var type in ContractTypes().Where(t => !IsBeta(t)))
            {
                if (type.BaseType != null && beta.Contains(type.BaseType) || type.GetInterfaces().Any(beta.Contains))
                    leaks.Add(type.Name + " derives from a beta type");
                foreach (var member in Members(type))
                    foreach (var used in TypesUsedBy(member))
                        if (beta.Contains(used))
                            leaks.Add(type.Name + "." + member.Name + " uses " + used.FullName);
            }
            Assert.That(leaks, Is.Empty);
        }

        [Test]
        public void TheSurfaceKeepsFaithWithTheLastRelease()
        {
            string tag = LastReleaseWithSnapshot(out string released);
            if (tag == null)
                Assert.Pass("no release carries " + SnapshotName + " yet: nothing to keep faith with");
            string verdict = ReleaseVerdict(released, Describe());
            Assert.That(verdict, Is.Null, "Since release " + tag + ": " + verdict);
        }

        [TestCase("ApiVersion 1.0\n\nA\n  m\n", "ApiVersion 1.0\n\nA\n  m\n", true, TestName = "Unchanged at the same version")]
        [TestCase("ApiVersion 1.0\n\nA\n  m\n", "ApiVersion 1.0\n\nA\n  m\n  n\n", false, TestName = "An addition without a bump fails")]
        [TestCase("ApiVersion 1.0\n\nA\n  m\n", "ApiVersion 1.1\n\nA\n  m\n  n\n", true, TestName = "An addition with a minor bump passes")]
        [TestCase("ApiVersion 1.0\n\nA\n  m\n  n\n", "ApiVersion 1.1\n\nA\n  m\n", false, TestName = "A removal with a minor bump fails")]
        [TestCase("ApiVersion 1.0\n\nA\n  m\n  n\n", "ApiVersion 2.0\n\nA\n  m\n", true, TestName = "A removal with a major bump passes")]
        [TestCase("ApiVersion 1.2\n\nA\n  m\n", "ApiVersion 1.1\n\nA\n  m\n  n\n", false, TestName = "A lower version fails")]
        public void ReleaseRules(string released, string actual, bool ok)
        {
            Assert.That(ReleaseVerdict(released, actual) == null, Is.EqualTo(ok));
        }

        // Null when the surface keeps faith with the released one; otherwise what's wrong.
        internal static string ReleaseVerdict(string released, string actual)
        {
            string Body(string s) { int i = s.IndexOf('\n'); return i < 0 ? "" : s.Substring(i + 1); }
            Version Ver(string s) => Version.Parse(FirstLine(s).Substring("ApiVersion ".Length).Trim());
            if (Body(released) == Body(actual))
                return null;
            Version was = Ver(released), now = Ver(actual);
            // A member line belongs to the type header above it, so the same signature on another type is another line.
            var keyed = new Func<string, HashSet<string>>(text =>
            {
                var set = new HashSet<string>();
                string type = "";
                foreach (var line in Body(text).Split('\n'))
                {
                    if (line.Length == 0)
                        continue;
                    if (!line.StartsWith("  ", StringComparison.Ordinal))
                        type = line;
                    set.Add(type + " | " + line);
                }
                return set;
            });
            var after = keyed(actual);
            var gone = keyed(released).Where(l => !after.Contains(l)).ToList();
            if (gone.Count > 0 && now.Major <= was.Major)
                return "removed or changed without a major bump (released " + was + ", now " + now + "):\n- " + string.Join("\n- ", gone.Take(20));
            if (now <= was)
                return "added to without a bump (released " + was + ", now " + now + "): bump VirtualCrewApi.ApiVersion's minor.";
            return null;
        }

        // The newest tag reachable from HEAD whose tree has the snapshot; null without git or such a tag.
        private static string LastReleaseWithSnapshot(out string snapshot)
        {
            snapshot = null;
            string dir = Path.GetDirectoryName(SnapshotPath());
            string tags = Git(dir, "tag --merged HEAD --sort=-creatordate");
            if (tags == null)
                return null;
            foreach (var tag in tags.Split('\n').Select(t => t.Trim()).Where(t => t.Length > 0))
            {
                string text = Git(dir, "show " + tag + ":Tests/" + SnapshotName);
                if (text != null && text.StartsWith("ApiVersion ", StringComparison.Ordinal))
                {
                    snapshot = text.Replace("\r\n", "\n");
                    return tag;
                }
            }
            return null;
        }

        private static string Git(string dir, string args)
        {
            try
            {
                var info = new System.Diagnostics.ProcessStartInfo("git", args)
                {
                    WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                };
                using (var p = System.Diagnostics.Process.Start(info))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0 ? output : null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        [Test]
        public void TheContractDoesNotExposeInternalTypes()
        {
            // A member of the contract may only use contract types, the BCL, Unity, or the game's goods and markets: otherwise a mod would be
            // bound to one of VC's internals through it.
            var contract = new HashSet<Type>(ContractTypes());
            var leaks = new List<string>();
            foreach (var type in contract)
                foreach (var member in Members(type))
                    foreach (var used in TypesUsedBy(member))
                        if (!IsAllowed(used, contract))
                            leaks.Add(type.Name + "." + member.Name + " uses " + used.FullName);
            Assert.That(leaks, Is.Empty);
        }

        // ------------------------------------------------------------------ describing the surface

        private static string VersionLine() => "ApiVersion " + VirtualCrewApi.ApiVersion;

        // The stable contract: everything but the beta areas.
        private static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append(VersionLine()).Append('\n');
            AppendTypes(sb, ContractTypes().Where(t => !IsBeta(t)));
            return sb.ToString();
        }

        // The beta areas, each headed by "Beta <area> <BetaVersion>".
        private static string DescribeBeta()
        {
            var sb = new StringBuilder();
            foreach (var area in BetaAreas())
            {
                sb.Append("Beta ").Append(area).Append(' ').Append(BetaVersionOf(area)?.ToString() ?? "?").Append('\n');
                AppendTypes(sb, ContractTypes().Where(t => AreaOf(t) == area));
            }
            return sb.ToString();
        }

        private static void AppendTypes(StringBuilder sb, IEnumerable<Type> types)
        {
            foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                sb.Append('\n').Append(TypeHeader(type)).Append('\n');
                foreach (var line in Members(type).Select(Signature).OrderBy(s => s, StringComparer.Ordinal))
                    sb.Append("  ").Append(line).Append('\n');
            }
        }

        private static string AreaOf(Type t) => t.GetCustomAttribute<BetaApiAttribute>(false)?.Area;

        private static bool IsBeta(Type t) => AreaOf(t) != null;

        private static IEnumerable<string> BetaAreas() =>
            ContractTypes().Select(AreaOf).Where(a => a != null).Distinct().OrderBy(a => a, StringComparer.Ordinal);

        // The area's BetaVersion: a public static readonly int on one of its types.
        private static int? BetaVersionOf(string area)
        {
            foreach (var type in ContractTypes().Where(t => AreaOf(t) == area))
            {
                var field = type.GetField("BetaVersion", BindingFlags.Public | BindingFlags.Static);
                if (field != null && field.FieldType == typeof(int) && field.IsInitOnly)
                    return (int)field.GetValue(null);
            }
            return null;
        }

        private static IEnumerable<Type> ContractTypes() =>
            new[] { typeof(VirtualCrewApi).Assembly, typeof(StationTask).Assembly }.SelectMany(a => a.GetTypes()).Where(t =>
                (t.IsPublic || t.IsNestedPublic)
                && !t.IsDefined(typeof(NotPublicApiAttribute), false)
                && (t.Namespace != null && (t.Namespace == "SailwindVirtualCrew.Api" || t.Namespace.StartsWith("SailwindVirtualCrew.Api.", StringComparison.Ordinal))
                    || t.IsDefined(typeof(PublicApiAttribute), false)));

        private static IEnumerable<MemberInfo> Members(Type type)
        {
            foreach (var m in type.GetMembers(Declared))
            {
                if (m.IsDefined(typeof(NotPublicApiAttribute), false) || m is Type)
                    continue;
                if (m is FieldInfo field && field.IsSpecialName)
                    continue;   // an enum's value__
                if (m is MethodBase method && (method.IsSpecialName && !(method is ConstructorInfo) && !method.Name.StartsWith("op_", StringComparison.Ordinal)))
                    continue;   // property and event accessors: the property or event is listed
                if (IsVisible(m))
                    yield return m;
            }
        }

        private static bool IsVisible(MemberInfo m)
        {
            switch (m)
            {
                case FieldInfo f: return f.IsPublic || f.IsFamily || f.IsFamilyOrAssembly;
                case MethodBase b: return b.IsPublic || b.IsFamily || b.IsFamilyOrAssembly;
                case PropertyInfo p: return new[] { p.GetMethod, p.SetMethod }.Any(a => a != null && (a.IsPublic || a.IsFamily || a.IsFamilyOrAssembly));
                case EventInfo e: return e.AddMethod != null && (e.AddMethod.IsPublic || e.AddMethod.IsFamily);
                default: return false;
            }
        }

        private static string TypeHeader(Type t)
        {
            string kind = t.IsEnum ? "enum" : t.IsInterface ? "interface" : t.IsValueType ? "struct"
                : typeof(Delegate).IsAssignableFrom(t) ? "delegate" : t.IsAbstract && t.IsSealed ? "static class"
                : t.IsAbstract ? "abstract class" : t.IsSealed ? "sealed class" : "class";
            var bases = new List<string>();
            if (t.BaseType != null && t.BaseType != typeof(object) && t.BaseType != typeof(ValueType) && t.BaseType != typeof(Enum)
                && t.BaseType != typeof(MulticastDelegate))
                bases.Add(Name(t.BaseType));
            bases.AddRange(t.GetInterfaces().Select(Name).OrderBy(s => s, StringComparer.Ordinal));
            return kind + " " + t.FullName + (bases.Count > 0 ? " : " + string.Join(", ", bases) : "");
        }

        private static string Signature(MemberInfo m)
        {
            switch (m)
            {
                case FieldInfo f:
                    if (f.DeclaringType.IsEnum)
                        return f.Name + " = " + Convert.ToInt64(f.GetRawConstantValue());
                    return Access(f.IsPublic) + (f.IsLiteral ? "const " : f.IsStatic ? "static " : "") + (f.IsInitOnly ? "readonly " : "")
                        + Name(f.FieldType) + " " + f.Name;
                case PropertyInfo p:
                    var accessors = new List<string>();
                    if (p.GetMethod != null && (p.GetMethod.IsPublic || p.GetMethod.IsFamily)) accessors.Add(Access(p.GetMethod.IsPublic) + "get");
                    if (p.SetMethod != null && (p.SetMethod.IsPublic || p.SetMethod.IsFamily)) accessors.Add(Access(p.SetMethod.IsPublic) + "set");
                    var accessor = p.GetMethod ?? p.SetMethod;
                    string index = p.GetIndexParameters().Length > 0 ? "[" + Params(p.GetIndexParameters()) + "]" : "";
                    return Modifiers(accessor) + Name(p.PropertyType) + " " + p.Name + index + " { " + string.Join("; ", accessors) + " }";
                case EventInfo e:
                    return Modifiers(e.AddMethod) + "event " + Name(e.EventHandlerType) + " " + e.Name;
                case ConstructorInfo c:
                    return Access(c.IsPublic) + (c.IsStatic ? "static " : "") + ".ctor(" + Params(c.GetParameters()) + ")";
                case MethodInfo mi:
                    string generic = mi.IsGenericMethod ? "<" + string.Join(", ", mi.GetGenericArguments().Select(Name)) + ">" : "";
                    string constraints = string.Concat(mi.GetGenericArguments().SelectMany(g =>
                        g.GetGenericParameterConstraints().Select(c => " where " + g.Name + " : " + Name(c))));
                    return Modifiers(mi) + Name(mi.ReturnType) + " " + mi.Name + generic + "(" + Params(mi.GetParameters()) + ")" + constraints;
                default:
                    return m.ToString();
            }
        }

        private static string Access(bool isPublic) => isPublic ? "" : "protected ";

        private static string Modifiers(MethodInfo m)
        {
            if (m == null) return "";
            string s = Access(m.IsPublic);
            if (m.IsStatic) s += "static ";
            else if (m.DeclaringType.IsInterface) s += "";
            else if (m.IsAbstract) s += "abstract ";
            else if (m.IsVirtual && !m.IsFinal) s += m.GetBaseDefinition() == m ? "virtual " : "override ";
            return s;
        }

        private static string Params(ParameterInfo[] ps) =>
            string.Join(", ", ps.Select(p => (p.IsOut ? "out " : p.ParameterType.IsByRef ? "ref " : "") + Name(p.ParameterType)
                + " " + p.Name + (p.HasDefaultValue ? " = " + (p.DefaultValue ?? "null") : "")));

        private static string Name(Type t)
        {
            if (t.IsByRef) return Name(t.GetElementType());
            if (t.IsArray) return Name(t.GetElementType()) + "[]";
            if (t.IsGenericParameter) return t.Name;
            if (t.IsGenericType)
            {
                if (t.GetGenericTypeDefinition() == typeof(Nullable<>))
                    return Name(t.GetGenericArguments()[0]) + "?";
                string bare = t.Name.Substring(0, t.Name.IndexOf('`'));
                return (t.Namespace != null ? t.Namespace + "." : "") + bare + "<" + string.Join(", ", t.GetGenericArguments().Select(Name)) + ">";
            }
            return t.FullName ?? t.Name;
        }

        // ------------------------------------------------------------------ leaks

        private static IEnumerable<Type> TypesUsedBy(MemberInfo m)
        {
            switch (m)
            {
                case FieldInfo f: return Expand(f.FieldType);
                case PropertyInfo p: return Expand(p.PropertyType).Concat(p.GetIndexParameters().SelectMany(i => Expand(i.ParameterType)));
                case EventInfo e: return Expand(e.EventHandlerType);
                case MethodInfo mi: return Expand(mi.ReturnType).Concat(mi.GetParameters().SelectMany(i => Expand(i.ParameterType)));
                case ConstructorInfo c: return c.GetParameters().SelectMany(i => Expand(i.ParameterType));
                default: return Enumerable.Empty<Type>();
            }
        }

        private static IEnumerable<Type> Expand(Type t)
        {
            if (t.IsByRef || t.IsArray) return Expand(t.GetElementType());
            if (t.IsGenericParameter) return Enumerable.Empty<Type>();
            if (t.IsGenericType) return new[] { t.GetGenericTypeDefinition() }.Concat(t.GetGenericArguments().SelectMany(Expand));
            return new[] { t };
        }

        // The game's own types that hooks on goods and trade have to speak of. Add to these only with a reason.
        private static readonly Type[] GameTypes = { typeof(ShipItem), typeof(IslandMarket) };

        private static bool IsAllowed(Type t, HashSet<Type> contract)
        {
            if (contract.Contains(t) || GameTypes.Contains(t)) return true;
            string ns = t.Namespace ?? "";
            return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)
                || ns == "UnityEngine" || ns.StartsWith("UnityEngine.", StringComparison.Ordinal);
        }

        // ------------------------------------------------------------------ files

        private static string SnapshotPath(string name = SnapshotName, [CallerFilePath] string thisFile = null) =>
            Path.Combine(Path.GetDirectoryName(thisFile), name);

        private static string FirstLine(string s)
        {
            int i = s.IndexOf('\n');
            return i < 0 ? s : s.Substring(0, i);
        }

        private static string Diff(string expected, string actual)
        {
            var was = new HashSet<string>(expected.Split('\n'));
            var now = new HashSet<string>(actual.Split('\n'));
            var sb = new StringBuilder();
            foreach (var line in expected.Split('\n').Where(l => l.Length > 0 && !now.Contains(l)).Take(40))
                sb.Append("- ").Append(line).Append('\n');
            foreach (var line in actual.Split('\n').Where(l => l.Length > 0 && !was.Contains(l)).Take(40))
                sb.Append("+ ").Append(line).Append('\n');
            return sb.ToString();
        }
    }
}
