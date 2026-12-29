using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using NUnit.Framework;
using SailwindVirtualCrew.Harness;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>The rename step of a hot reload, on the real build: a build it can't handle would leave the game without the mod.</summary>
    public class AssemblyRenamerTests
    {
        private const string Core = "SailwindVirtualCrew.Core";

        private static string Built(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, name + ".dll");

        [Test]
        public void TheBuildCanBeRenamedWithItsCore()
        {
            var core = new RenamedAssembly(Core + ".g2", AssemblyRenamer.Rename(Built(Core), Core + ".g2"));
            byte[] mod = AssemblyRenamer.Rename(Built("SailwindVirtualCrew"), "SailwindVirtualCrew.g2",
                new Dictionary<string, RenamedAssembly> { { Core, core } });

            using (var definition = AssemblyDefinition.ReadAssembly(new MemoryStream(mod)))
            {
                Assert.That(definition.Name.Name, Is.EqualTo("SailwindVirtualCrew.g2"));
                var references = definition.MainModule.AssemblyReferences.Select(r => r.Name).ToList();
                Assert.That(references, Does.Contain(Core + ".g2"));
                Assert.That(references, Does.Not.Contain(Core));

                // A default whose type is a core enum: Cecil has to find the renamed core to write it.
                var pose = definition.MainModule.GetType("SailwindVirtualCrew.Api.WorkStage").Methods
                    .Single(m => m.Name == "Work").Parameters.Single(p => p.Name == "pose");
                Assert.That(pose.ParameterType.Scope.Name, Is.EqualTo(Core + ".g2"));
                Assert.That(pose.HasConstant, Is.True, "the default survives");
                Assert.That(pose.Constant, Is.EqualTo((int)Api.CrewPose.Work));
            }
        }

        /// <summary>A bridge mod's build follows a crew reload: it needs both renamed assemblies. The bridges are peer repositories.</summary>
        [TestCase("RealisticSkiesCrew")]
        [TestCase("ClimateCrew")]
        public void ABridgeIsBoundToTheReloadedCrew(string bridge)
        {
            string path = PeerBuild(bridge);
            if (path == null) Assert.Ignore("no build of " + bridge + " beside this repository");
            const string mod = "SailwindVirtualCrew";
            var crew = new Dictionary<string, RenamedAssembly>();
            crew[Core] = new RenamedAssembly(Core + ".g2", AssemblyRenamer.Rename(Built(Core), Core + ".g2"));
            crew[mod] = new RenamedAssembly(mod + ".g2", AssemblyRenamer.Rename(Built(mod), mod + ".g2", crew));

            using (var definition = AssemblyDefinition.ReadAssembly(new MemoryStream(AssemblyRenamer.Rename(path, bridge + ".g2", crew))))
            {
                Assert.That(definition.Name.Name, Is.EqualTo(bridge + ".g2"));
                var references = definition.MainModule.AssemblyReferences.Select(r => r.Name).ToList();
                Assert.That(references, Does.Contain(Core + ".g2").And.Not.Contain(Core).And.Not.Contain(mod));
                Assert.That(definition.MainModule.GetType(bridge + ".Plugin"), Is.Not.Null);
            }
        }

        private static string PeerBuild(string name)
        {
            for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
                foreach (string configuration in new[] { "Release", "Debug" })
                {
                    string path = Path.Combine(dir.FullName, name, "bin", configuration, name + ".dll");
                    if (File.Exists(path)) return path;
                }
            return null;
        }
    }
}
