using System.Collections.Immutable;

namespace Rules.Compiler.Binding
{
    /// <summary>
    /// The target frameworks an `examples target` may name. The example runner holds
    /// reference assemblies for each one; a test keeps the two lists in step.
    /// </summary>
    public static class ExampleTargets
    {
        /// <summary>The target when a file has no `examples target`.</summary>
        public const string Default = "netstandard2.0";

        public static readonly ImmutableArray<string> Supported = ImmutableArray.Create(
            "netstandard2.0",
            "netstandard2.1",
            "net472",
            "net8.0",
            "net9.0",
            "net10.0");
    }
}
