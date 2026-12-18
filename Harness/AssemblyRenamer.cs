using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;

namespace SailwindVirtualCrew.Harness
{
    /// <summary>
    /// Gives a build a unique assembly name for a hot reload, without loading it. Needs no game, so the tests run it
    /// on the real build.
    /// </summary>
    internal static class AssemblyRenamer
    {
        /// <summary>
        /// The build at <paramref name="path"/>, named <paramref name="newName"/>. Its references to the assemblies in
        /// <paramref name="renamedReferences"/> (by their built names) point at those renamed copies instead.
        /// </summary>
        internal static byte[] Rename(string path, string newName, IDictionary<string, RenamedAssembly> renamedReferences = null)
        {
            using (var resolver = new Resolver(renamedReferences))
            using (var input = new MemoryStream(File.ReadAllBytes(path)))
            {
                resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                using (var definition = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { AssemblyResolver = resolver }))
                using (var output = new MemoryStream())
                {
                    definition.Name.Name = newName;
                    definition.MainModule.Name = newName + ".dll";
                    if (renamedReferences != null)
                        foreach (AssemblyNameReference reference in definition.MainModule.AssemblyReferences)
                            if (renamedReferences.TryGetValue(reference.Name, out RenamedAssembly renamed))
                                reference.Name = renamed.Name;
                    definition.Write(output);
                    return output.ToArray();
                }
            }
        }

        /// <summary>
        /// Cecil looks up an enum from another assembly to write a parameter default of its type. A renamed reference
        /// is in no folder, so it is read from its renamed bytes.
        /// </summary>
        private sealed class Resolver : BaseAssemblyResolver
        {
            private readonly Dictionary<string, byte[]> _renamed = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            private readonly Dictionary<string, AssemblyDefinition> _resolved = new Dictionary<string, AssemblyDefinition>(StringComparer.Ordinal);

            internal Resolver(IDictionary<string, RenamedAssembly> renamed)
            {
                if (renamed != null)
                    foreach (RenamedAssembly assembly in renamed.Values)
                        _renamed[assembly.Name] = assembly.Bytes;
            }

            public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
            {
                if (_resolved.TryGetValue(name.Name, out AssemblyDefinition known))
                    return known;
                AssemblyDefinition found = _renamed.TryGetValue(name.Name, out byte[] bytes)
                    ? AssemblyDefinition.ReadAssembly(new MemoryStream(bytes), new ReaderParameters { AssemblyResolver = this })
                    : base.Resolve(name, parameters);
                _resolved[name.Name] = found;
                return found;
            }

            protected override void Dispose(bool disposing)
            {
                foreach (AssemblyDefinition definition in _resolved.Values)
                    definition.Dispose();
                _resolved.Clear();
                base.Dispose(disposing);
            }
        }
    }

    /// <summary>A build renamed for a hot reload, not yet loaded.</summary>
    internal sealed class RenamedAssembly
    {
        internal readonly string Name;
        internal readonly byte[] Bytes;

        internal RenamedAssembly(string name, byte[] bytes)
        {
            Name = name;
            Bytes = bytes;
        }
    }
}
