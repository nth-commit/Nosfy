// Union types (IUnion, UnionAttribute) for net10.0, which lacks them. They match
// their .NET 11 definitions, as in src/Rules.Compiler/Polyfills.cs.

namespace System.Runtime.CompilerServices
{
    internal interface IUnion
    {
        object? Value { get; }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
    internal sealed class UnionAttribute : Attribute
    {
    }
}
