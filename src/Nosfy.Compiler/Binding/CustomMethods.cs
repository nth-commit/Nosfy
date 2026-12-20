using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nosfy.Compiler.Binding
{
    /// <summary>How `custom Name` calls its method, by the method's signature.</summary>
    public enum CustomForm
    {
        /// <summary>`static bool Name(ISymbol symbol)`.</summary>
        Symbol,

        /// <summary>`static Func&lt;ISymbol, bool&gt; Name(Compilation compilation)`.</summary>
        SymbolSetup,

        /// <summary>`static bool Name(Reference reference)`.</summary>
        Reference,

        /// <summary>`static Func&lt;Reference, bool&gt; Name(Compilation compilation)`.</summary>
        ReferenceSetup,

        /// <summary>`static bool Name(StringContent content)`.</summary>
        StringContent,

        /// <summary>`static Func&lt;StringContent, bool&gt; Name(Compilation compilation)`.</summary>
        StringContentSetup,

        /// <summary>
        /// A fix action: `static Task&lt;Document&gt; Name(Document document, Diagnostic diagnostic,
        /// CancellationToken cancellationToken)`. Never a condition.
        /// </summary>
        Fix,
    }

    /// <summary>A method on a partial class in the rules project.</summary>
    /// <param name="Type">The class's full name, as in "Contoso.Minimal".</param>
    /// <param name="Form">How `custom` calls it; null when its signature fits no form.</param>
    /// <param name="Signature">The method as C# shows it, for messages.</param>
    public sealed record CustomMethod(string Type, string Name, CustomForm? Form, string Signature);

    /// <summary>
    /// The methods `custom` may bind to: those declared on partial classes in the rules project's
    /// source. Equal catalogs compare equal, so the generator reruns only when one changes.
    /// </summary>
    public sealed class CustomMethods : IEquatable<CustomMethods>
    {
        private const string ISymbolType = "global::Microsoft.CodeAnalysis.ISymbol";
        private const string ReferenceType = "global::Nosfy.Engine.Reference";
        private const string StringContentType = "global::Nosfy.Engine.StringContent";
        private const string CompilationType = "global::Microsoft.CodeAnalysis.Compilation";
        private const string DocumentTaskType = "global::System.Threading.Tasks.Task<global::Microsoft.CodeAnalysis.Document>";
        private static readonly string[] FixParameterTypes =
        {
            "global::Microsoft.CodeAnalysis.Document",
            "global::Microsoft.CodeAnalysis.Diagnostic",
            "global::System.Threading.CancellationToken",
        };

        /// <summary>A method as declared, with `static`, return type and parameters: "static int Count(ISymbol symbol)".</summary>
        private static readonly SymbolDisplayFormat SignatureFormat = new SymbolDisplayFormat(
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            memberOptions: SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters,
            parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeParamsRefOut,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

        private readonly ImmutableArray<CustomMethod> _methods;

        public CustomMethods(IEnumerable<CustomMethod> methods) =>
            _methods = methods.OrderBy(m => m.Type, StringComparer.Ordinal)
                .ThenBy(m => m.Name, StringComparer.Ordinal)
                .ThenBy(m => m.Signature, StringComparer.Ordinal)
                .ToImmutableArray();

        /// <summary>The overloads named <paramref name="name"/> on <paramref name="type"/>.</summary>
        public ImmutableArray<CustomMethod> Find(string type, string name) =>
            _methods.Where(m => m.Type == type && m.Name == name).ToImmutableArray();

        /// <summary>Reads the catalog from a compilation's source: ordinary methods of partial classes.</summary>
        public static CustomMethods From(Compilation compilation, CancellationToken cancellationToken)
        {
            var methods = new List<CustomMethod>();
            var pending = new Stack<INamespaceOrTypeSymbol>();
            pending.Push(compilation.Assembly.GlobalNamespace);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = pending.Pop();
                foreach (var member in current.GetMembers())
                {
                    if (member is INamespaceSymbol ns)
                    {
                        pending.Push(ns);
                    }
                    else if (member is INamedTypeSymbol { TypeKind: TypeKind.Class } type && IsPartial(type, cancellationToken))
                    {
                        var name = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                        foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary))
                        {
                            methods.Add(new CustomMethod(
                                name,
                                method.Name,
                                FormOf(method),
                                method.ToDisplayString(SignatureFormat)));
                        }
                    }
                }
            }

            return new CustomMethods(methods);
        }

        private static bool IsPartial(INamedTypeSymbol type, CancellationToken cancellationToken) =>
            type.DeclaringSyntaxReferences.Any(r =>
                r.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

        private static CustomForm? FormOf(IMethodSymbol method)
        {
            if (method.IsStatic && !method.IsGenericMethod && Full(method.ReturnType) == DocumentTaskType &&
                method.Parameters.Select(p => p.RefKind == RefKind.None ? Full(p.Type) : null).SequenceEqual(FixParameterTypes))
            {
                return CustomForm.Fix;
            }

            if (!method.IsStatic || method.IsGenericMethod || method.Parameters.Length != 1 || method.Parameters[0].RefKind != RefKind.None)
            {
                return null;
            }

            var parameter = Full(method.Parameters[0].Type);
            if (method.ReturnType.SpecialType == SpecialType.System_Boolean)
            {
                return parameter switch
                {
                    ISymbolType => CustomForm.Symbol,
                    ReferenceType => CustomForm.Reference,
                    StringContentType => CustomForm.StringContent,
                    _ => null,
                };
            }

            if (parameter != CompilationType)
            {
                return null;
            }

            return Full(method.ReturnType) switch
            {
                "global::System.Func<" + ISymbolType + ", bool>" => CustomForm.SymbolSetup,
                "global::System.Func<" + ReferenceType + ", bool>" => CustomForm.ReferenceSetup,
                "global::System.Func<" + StringContentType + ", bool>" => CustomForm.StringContentSetup,
                _ => null,
            };
        }

        private static string Full(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        public bool Equals(CustomMethods? other) => other != null && _methods.SequenceEqual(other._methods);

        public override bool Equals(object? obj) => Equals(obj as CustomMethods);

        public override int GetHashCode() => _methods.Aggregate(_methods.Length, (hash, m) => unchecked(hash * 31 + m.GetHashCode()));
    }
}
