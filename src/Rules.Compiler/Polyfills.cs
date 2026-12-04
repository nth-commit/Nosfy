// Types the C# compiler needs that netstandard2.0 lacks: records and init-only
// properties (IsExternalInit), and union types (IUnion, UnionAttribute). The union
// types match their .NET 11 definitions.

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }

    internal interface IUnion
    {
        object? Value { get; }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
    internal sealed class UnionAttribute : Attribute
    {
    }
}
