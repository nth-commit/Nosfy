using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;

namespace Rules.ExampleRunner
{
    /// <summary>The reference assemblies each `examples target` compiles against.</summary>
    public static class ReferenceAssemblies
    {
        private static readonly ConcurrentDictionary<string, ImmutableArray<MetadataReference>> Cache =
            new ConcurrentDictionary<string, ImmutableArray<MetadataReference>>();

        /// <summary>The targets this runner holds references for; Rules.Compiler.Binding.ExampleTargets lists the same.</summary>
        public static ImmutableArray<string> Targets { get; } = ImmutableArray.Create(
            "netstandard2.0", "netstandard2.1", "net472", "net8.0", "net9.0", "net10.0");

        /// <param name="target">A target framework moniker from <see cref="Targets"/>.</param>
        public static ImmutableArray<MetadataReference> For(string target) => Cache.GetOrAdd(target, Load);

        private static ImmutableArray<MetadataReference> Load(string target) => target switch
        {
            "netstandard2.0" => Of(NetStandard20.References.All),
            "netstandard2.1" => Of(NetStandard21.References.All),
            "net472" => Of(Net472.References.All),
            "net8.0" => Of(Net80.References.All),
            "net9.0" => Of(Net90.References.All),
            "net10.0" => Of(Net100.References.All),
            _ => throw new ArgumentException($"No reference assemblies for examples target '{target}'.", nameof(target)),
        };

        private static ImmutableArray<MetadataReference> Of(IEnumerable<PortableExecutableReference> references) =>
            references.Cast<MetadataReference>().ToImmutableArray();
    }
}
