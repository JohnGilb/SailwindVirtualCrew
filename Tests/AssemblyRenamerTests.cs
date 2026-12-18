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
    }
}
