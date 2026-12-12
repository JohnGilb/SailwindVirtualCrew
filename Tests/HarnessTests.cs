using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using NUnit.Framework;
using SailwindVirtualCrew.Harness;
using UnityEngine;

namespace SailwindVirtualCrew.Tests
{
    [TestFixture]
    public class MiniJsonTests
    {
        [Test]
        public void ParsesObjectsArraysAndScalars()
        {
            var d = (Dictionary<string, object>)MiniJson.Parse("{\"a\": 1.5, \"b\": [true, false, null, \"x\"], \"c\": {\"D\": -2e3}}");
            Assert.That(d["a"], Is.EqualTo(1.5));
            Assert.That((List<object>)d["b"], Is.EqualTo(new object[] { true, false, null, "x" }));
            Assert.That(((Dictionary<string, object>)d["c"])["d"], Is.EqualTo(-2000.0), "keys are case-insensitive");
        }

        [Test]
        public void StringEscapesRoundTrip()
        {
            const string s = "quote \" slash \\ newline \n tab \t unicode \u00e9 control \u0001";
            string json = MiniJson.Write(new Dictionary<string, object> { { "s", s } });
            Assert.That(((Dictionary<string, object>)MiniJson.Parse(json))["s"], Is.EqualTo(s));
        }

        [Test]
        public void WritesUnityVectorsAsArraysAndNaNAsNull()
        {
            Assert.That(MiniJson.Write(new Vector3(1f, 2.5f, -3f)), Is.EqualTo("[1,2.5,-3]"));
            Assert.That(MiniJson.Write(float.NaN), Is.EqualTo("null"));
            Assert.That(MiniJson.Write(ShipRole.Pilot), Is.EqualTo("\"Pilot\""));
        }

        [TestCase("{\"a\":1")]
        [TestCase("[1,2")]
        [TestCase("{\"a\":1} x")]
        [TestCase("tru")]
        public void RejectsMalformedJson(string json)
        {
            Assert.That(() => MiniJson.Parse(json), Throws.InstanceOf<FormatException>());
        }

        [Test]
        public void ArgsAccessors()
        {
            var a = new Args((Dictionary<string, object>)MiniJson.Parse("{\"n\": 2.6, \"b\": \"true\", \"v\": [1,2,3], \"s\": 5}"));
            Assert.That(a.Int("n"), Is.EqualTo(3));
            Assert.That(a.Bool("b"), Is.True);
            Assert.That(a.Vec3("v"), Is.EqualTo(new Vector3(1, 2, 3)));
            Assert.That(a.Str("s"), Is.EqualTo("5"));
            Assert.That(a.Has("missing"), Is.False);
            Assert.That(a.Float("missing", 4f), Is.EqualTo(4f));
            Assert.That(() => new Args((Dictionary<string, object>)MiniJson.Parse("{\"v\":[1,2]}")).Vec3("v"), Throws.ArgumentException);
        }
    }

    [TestFixture]
    public class ReflectTests
    {
        public struct Inner { public float X; public float Y; }

        public class Holder
        {
            public Inner Point;
            private int _secret = 42;
            public int Secret => _secret;
            public string ReadOnlyAuto { get; } = "before";
            public List<Holder> Children = new List<Holder>();
            public Dictionary<string, int> Counts = new Dictionary<string, int> { { "a", 1 } };
            public string Name;
            public ShipRole Role;
            public int Add(int a, int b) => a + b;
            public string Add(string a, string b) => a + "+" + b;
            public static Holder Instance = new Holder { Name = "root" };
        }

        [SetUp]
        public void Reset()
        {
            Holder.Instance = new Holder { Name = "root" };
            Holder.Instance.Children.Add(new Holder { Name = "alpha", Role = ShipRole.Pilot });
            Holder.Instance.Children.Add(new Holder { Name = "beta", Role = ShipRole.Lookout });
        }

        [Test]
        public void ParsesMembersIndexesAndFilters()
        {
            var steps = Reflect.Parse("A.b[3][\"key\"][Name='x y'].c");
            Assert.That(steps.Select(s => s.ToString()), Is.EqualTo(new[] { ".A", ".b", "[3]", "[key]", "[Name=x y]", ".c" }));
        }

        [Test]
        public void ResolvesFromATypeNameThroughStaticsListsAndFilters()
        {
            var chain = Reflect.Resolve(Holder.Instance, "Children[Name=BETA].Role");
            Assert.That(chain.Last().Value, Is.EqualTo(ShipRole.Lookout));
            Assert.That(Reflect.Resolve(Holder.Instance, "Children[-1].Name").Last().Value, Is.EqualTo("beta"), "negative index from the end");
            Assert.That(Reflect.Resolve(Holder.Instance, "Counts[\"a\"]").Last().Value, Is.EqualTo(1));
            Assert.That(Reflect.Resolve(Holder.Instance, "_secret").Last().Value, Is.EqualTo(42), "private fields");
        }

        [Test]
        public void ResolvesStaticPathsByTypeName()
        {
            // A real type with a static member: the mod's legendary catalog (internal, reached by reflection).
            var chain = Reflect.Resolve(null, "SailwindVirtualCrew.LegendaryCrewCatalog.All[0].Name");
            Assert.That(chain.Last().Value, Is.EqualTo("Pytheas"));
            Assert.That(Reflect.FindType("PilotController"), Is.EqualTo(typeof(PilotController)), "short names resolve, mod assemblies first");
        }

        [Test]
        public void AssignWritesStructsBackAndConvertsTypes()
        {
            Reflect.Assign(Reflect.Resolve(Holder.Instance, "Point.X"), 3.5);
            Assert.That(Holder.Instance.Point.X, Is.EqualTo(3.5f), "struct copy written back to its holder");
            Reflect.Assign(Reflect.Resolve(Holder.Instance, "Children[0].Role"), "Navigator");
            Assert.That(Holder.Instance.Children[0].Role, Is.EqualTo(ShipRole.Navigator), "enum from name");
            Reflect.Assign(Reflect.Resolve(Holder.Instance, "Counts[\"a\"]"), 9.0);
            Assert.That(Holder.Instance.Counts["a"], Is.EqualTo(9));
            Reflect.Assign(Reflect.Resolve(Holder.Instance, "ReadOnlyAuto"), "after");
            Assert.That(Holder.Instance.ReadOnlyAuto, Is.EqualTo("after"), "getter-only auto-property via its backing field");
        }

        [Test]
        public void ConvertToHandlesUnityTypesAndCollections()
        {
            Assert.That(Reflect.ConvertTo(new List<object> { 1.0, 2.0, 3.0 }, typeof(Vector3)), Is.EqualTo(new Vector3(1, 2, 3)));
            // Four numbers are a raw quaternion. (Three are euler angles, which needs Unity's native math,
            // so that path only runs in game.)
            Assert.That(Reflect.ConvertTo(new List<object> { 0.0, 0.0, 0.0, 1.0 }, typeof(Quaternion)), Is.EqualTo(Quaternion.identity));
            Assert.That(Reflect.ConvertTo(new List<object> { 1.0, 2.0 }, typeof(int[])), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(Reflect.ConvertTo(new List<object> { "a" }, typeof(List<string>)), Is.EqualTo(new List<string> { "a" }));
            Assert.That(Reflect.ConvertTo(null, typeof(int?)), Is.Null);
            Assert.That(() => Reflect.ConvertTo(null, typeof(int)), Throws.ArgumentException);
        }

        [Test]
        public void InvokePicksTheOverloadThatConverts()
        {
            var holder = new List<Reflect.Link> { new Reflect.Link { Value = Holder.Instance, DeclaredType = typeof(Holder) } };
            Assert.That(Reflect.Invoke(holder, "Add", new List<object> { 2.0, 3.0 }), Is.EqualTo(5));
            Assert.That(Reflect.Invoke(holder, "add", new List<object> { "x", "y" }), Is.EqualTo("x+y"), "case-insensitive name");
            Assert.That(() => Reflect.Invoke(holder, "Add", new List<object> { 1.0 }), Throws.ArgumentException.With.Message.Contains("overloads"));
        }

        [Test]
        public void DescribeExpandsToTheRequestedDepth()
        {
            // Each level of nesting, a list included, consumes one depth.
            var d = (Dictionary<string, object>)Reflect.Describe(Holder.Instance, 3);
            Assert.That(d["Name"], Is.EqualTo("root"));
            var children = (List<object>)d["Children"];
            Assert.That(((Dictionary<string, object>)children[1])["Role"], Is.EqualTo("Lookout"));
            Assert.That(Reflect.Describe(Holder.Instance, 0), Does.StartWith("<Holder>"));
            var shallow = (Dictionary<string, object>)Reflect.Describe(Holder.Instance, 1);
            Assert.That((List<object>)shallow["Children"], Has.Count.EqualTo(2).And.All.StartsWith("<Holder>"), "depth 1 lists items as one-line summaries");
        }
    }

    [TestFixture]
    public class EvalSplitTests
    {
        [TestCase("1+2", -1)]
        [TestCase("var a = 1; a + 1", 9)]
        [TestCase("var s = \"a;b\"; s", 13)]
        [TestCase("for (int i = 0; i < 3; i++) { x(); } y", 35)]
        [TestCase("var l = new List<int> { 1, 2 }.Count", -1)]
        [TestCase("// c;\nz", -1)]
        [TestCase("var v = @\"q\"\";\"; v", 15)]
        public void FindsTheLastTopLevelStatementBoundary(string code, int expected)
        {
            Assert.That(Eval.LastTopLevelSemicolon(code), Is.EqualTo(expected));
        }
    }

    [TestFixture]
    public class HarnessOptionsTests
    {
        [Test]
        public void InertWithoutTheFlag()
        {
            Assert.That(HarnessOptions.Parse(new[] { "Sailwind.exe" }).Enabled, Is.False);
        }

        [Test]
        public void RefusesToRunWithoutASandbox()
        {
            Assert.That(() => HarnessOptions.Parse(new[] { "x", "-vcHarness" }), Throws.InvalidOperationException);
        }

        [Test]
        public void ParsesTheLauncherArguments()
        {
            var o = HarnessOptions.Parse(new[] { "x", "-vcHarness", "-vcHarnessSandbox", "C:\\sb", "-vcHarnessPort", "50000",
                "-vcHarnessWindow", "BOTTOM", "-vcHarnessFps", "15", "-vcHarnessMute", "0", "-screen-width", "800", "-screen-height", "600",
                "-vcHarnessCsc", "C:\\csc.exe" });
            Assert.That(o.Enabled, Is.True);
            Assert.That(o.Port, Is.EqualTo(50000));
            Assert.That(o.WindowMode, Is.EqualTo("bottom"));
            Assert.That(o.TargetFps, Is.EqualTo(15));
            Assert.That(o.Mute, Is.False);
            Assert.That(o.Width, Is.EqualTo(800));
            Assert.That(o.Height, Is.EqualTo(600));
            Assert.That(o.CscPath, Is.EqualTo("C:\\csc.exe"));
            Assert.That(o.OutputDir, Does.StartWith("C:\\sb"), "output defaults inside the sandbox");
        }
    }

    [TestFixture]
    public class LogCaptureTests
    {
        private static readonly ManualLogSource Source = new ManualLogSource("test");

        private static void Log(LogCapture c, LogLevel level, string text) => c.LogEvent(null, new LogEventArgs(text, level, Source));

        [Test]
        public void FiltersBySeverityAndTextAndPagesBySequence()
        {
            var c = new LogCapture();
            Log(c, LogLevel.Info, "hello");
            Log(c, LogLevel.Error, "boom in SailwindVirtualCrew");
            Log(c, LogLevel.Warning, "careful");
            var errors = c.Read(0, null, LogLevel.Error, 100, out long next, out bool truncated);
            Assert.That(errors.Select(e => e.Text), Is.EqualTo(new[] { "boom in SailwindVirtualCrew" }));
            Assert.That(truncated, Is.False);
            Assert.That(next, Is.EqualTo(4));
            Assert.That(c.Read(0, "CAREFUL", LogLevel.All, 100, out _, out _).Count, Is.EqualTo(1), "text filter ignores case");
            Log(c, LogLevel.Info, "later");
            Assert.That(c.Read(next, null, LogLevel.All, 100, out _, out _).Select(e => e.Text), Is.EqualTo(new[] { "later" }));
        }

        [Test]
        public void ReportsTruncationWhenTheRingWraps()
        {
            var c = new LogCapture();
            for (int i = 0; i < 20005; i++) Log(c, LogLevel.Info, "x" + i);
            var lines = c.Read(1, null, LogLevel.All, 5, out _, out bool truncated);
            Assert.That(truncated, Is.True, "asked from seq 1 but the oldest lines were overwritten");
            Assert.That(lines.First().Text, Is.EqualTo("x5"));
        }
    }
}
