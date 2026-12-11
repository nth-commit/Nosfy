using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Basic.Reference.Assemblies;
using Microsoft.CodeAnalysis;

namespace Nosfy.ExampleRunner
{
    /// <summary>The reference assemblies each `target` compiles against.</summary>
    public static class ReferenceAssemblies
    {
        private static readonly ConcurrentDictionary<string, ImmutableArray<MetadataReference>> Cache =
            new ConcurrentDictionary<string, ImmutableArray<MetadataReference>>();

        /// <summary>The targets this runner holds references for; Nosfy.Compiler.Binding.TargetFrameworks lists the same.</summary>
        public static ImmutableArray<string> Targets { get; } = ImmutableArray.Create(
            "netstandard2.0", "netstandard2.1", "net472", "net8.0", "net9.0", "net10.0", "net11.0");

        /// <param name="target">A target framework moniker from <see cref="Targets"/>.</param>
        public static ImmutableArray<MetadataReference> For(string target) => Cache.GetOrAdd(target, Load);

        /// <summary>
        /// Each target's references come from a package of their own, read in a method of its
        /// own, so a host may leave out the packages of targets it doesn't offer, as the browser
        /// playground does: only the target asked for loads its assembly.
        /// </summary>
        private static ImmutableArray<MetadataReference> Load(string target)
        {
            try
            {
                return target switch
                {
                    "netstandard2.0" => NetStandard20References(),
                    "netstandard2.1" => NetStandard21References(),
                    "net472" => Net472References(),
                    "net8.0" => Net80References(),
                    "net9.0" => Net90References(),
                    "net10.0" => Net100References(),
                    "net11.0" => Net110References(),
                    _ => throw new ArgumentException($"No reference assemblies for target '{target}'.", nameof(target)),
                };
            }
            catch (FileNotFoundException)
            {
                // No inner exception: a caller that reports the base exception names the target, not the package.
                throw new ArgumentException($"This host has no reference assemblies for target '{target}'.", nameof(target));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> NetStandard20References() => Of(NetStandard20.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> NetStandard21References() => Of(NetStandard21.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> Net472References() => Of(Net472.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> Net80References() => Of(Net80.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> Net90References() => Of(Net90.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> Net100References() => Of(Net100.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> Net110References() => Of(Net110.References.All);

        private static ImmutableArray<MetadataReference> Of(IEnumerable<PortableExecutableReference> references) =>
            references.Cast<MetadataReference>().ToImmutableArray();
    }
}
