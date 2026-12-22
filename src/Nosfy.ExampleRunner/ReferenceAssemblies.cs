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
    /// <summary>The reference assemblies each `target` compiles against, with those of each `framework`.</summary>
    public static class ReferenceAssemblies
    {
        private static readonly ConcurrentDictionary<string, ImmutableArray<MetadataReference>> Cache =
            new ConcurrentDictionary<string, ImmutableArray<MetadataReference>>();

        /// <summary>The targets this runner holds references for; Nosfy.Compiler.Binding.TargetFrameworks lists the same.</summary>
        public static ImmutableArray<string> Targets { get; } = ImmutableArray.Create(
            "netstandard2.0", "netstandard2.1", "net472", "net8.0", "net9.0", "net10.0", "net11.0");

        /// <summary>The shared frameworks this runner holds references for, each for every target in <see cref="FrameworkTargets"/>; Nosfy.Compiler.Binding.SharedFrameworks lists the same.</summary>
        public static ImmutableArray<string> Frameworks { get; } = ImmutableArray.Create("Microsoft.AspNetCore.App");

        /// <summary>The targets with shared frameworks.</summary>
        public static ImmutableArray<string> FrameworkTargets { get; } = ImmutableArray.Create("net8.0", "net9.0", "net10.0", "net11.0");

        /// <param name="target">A target framework moniker from <see cref="Targets"/>.</param>
        public static ImmutableArray<MetadataReference> For(string target) => Cache.GetOrAdd(target, Load);

        /// <summary>
        /// The target's references, then each framework's that the target lacks. A framework's
        /// package holds the target's assemblies too, as a shared framework's app sees them, so
        /// an assembly with the name of one already added is left out.
        /// </summary>
        /// <param name="target">A target from <see cref="FrameworkTargets"/> when there are frameworks.</param>
        /// <param name="frameworks">Names from <see cref="Frameworks"/>.</param>
        public static ImmutableArray<MetadataReference> For(string target, IEnumerable<string> frameworks)
        {
            var names = frameworks.ToList();
            return names.Count == 0
                ? For(target)
                : Cache.GetOrAdd(target + "+" + string.Join("+", names), _ => names.Aggregate(For(target), (references, framework) =>
                {
                    var have = new HashSet<string>(references.Select(NameOf), StringComparer.OrdinalIgnoreCase);
                    return references.AddRange(Cache.GetOrAdd(target + "/" + framework, __ => LoadFramework(target, framework)).Where(r => !have.Contains(NameOf(r))));
                }));
        }

        /// <summary>An assembly's name, from its file name, as the packages give it.</summary>
        internal static string NameOf(MetadataReference reference) =>
            Path.GetFileNameWithoutExtension((reference as PortableExecutableReference)?.FilePath ?? reference.Display ?? "");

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

        /// <summary>A framework's references for a target, read from a package of their own, as <see cref="Load"/> reads a target's.</summary>
        private static ImmutableArray<MetadataReference> LoadFramework(string target, string framework)
        {
            try
            {
                return (framework, target) switch
                {
                    ("Microsoft.AspNetCore.App", "net8.0") => AspNet80References(),
                    ("Microsoft.AspNetCore.App", "net9.0") => AspNet90References(),
                    ("Microsoft.AspNetCore.App", "net10.0") => AspNet100References(),
                    ("Microsoft.AspNetCore.App", "net11.0") => AspNet110References(),
                    _ => throw new ArgumentException($"No reference assemblies for framework '{framework}' on target '{target}'.", nameof(framework)),
                };
            }
            catch (FileNotFoundException)
            {
                throw new ArgumentException($"This host has no reference assemblies for framework '{framework}' on target '{target}'.", nameof(framework));
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> AspNet80References() => Of(AspNet80.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> AspNet90References() => Of(AspNet90.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> AspNet100References() => Of(AspNet100.References.All);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ImmutableArray<MetadataReference> AspNet110References() => Of(AspNet110.References.All);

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
