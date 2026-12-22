using System.Collections.Immutable;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// The shared frameworks a `framework` may name, and the targets that have them. The example
    /// runner holds reference assemblies for each pair; a test keeps the lists in step.
    /// </summary>
    public static class SharedFrameworks
    {
        /// <summary>The framework every .NET target has, which `target` brings in by itself.</summary>
        public const string Base = "Microsoft.NETCore.App";

        public static readonly ImmutableArray<string> Supported = ImmutableArray.Create(
            "Microsoft.AspNetCore.App");

        /// <summary>The targets with shared frameworks: .NET, and not .NET Standard or .NET Framework.</summary>
        public static readonly ImmutableArray<string> Targets = ImmutableArray.Create(
            "net8.0",
            "net9.0",
            "net10.0",
            "net11.0");
    }
}
