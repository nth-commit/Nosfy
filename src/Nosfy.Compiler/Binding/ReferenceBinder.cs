using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the type and member references in a file's conditions and fixes: a reference keeps
    /// the file's imports, or has its leading alias expanded. The usings are <see cref="UsingFacts"/>.
    /// </summary>
    internal sealed class ReferenceBinder : SectionBinder
    {
        /// <summary>C# type keywords, which a condition may name on their own.</summary>
        public static readonly Dictionary<string, string> CSharpTypeNames = new Dictionary<string, string>
        {
            ["bool"] = "System.Boolean",
            ["byte"] = "System.Byte",
            ["sbyte"] = "System.SByte",
            ["char"] = "System.Char",
            ["decimal"] = "System.Decimal",
            ["double"] = "System.Double",
            ["float"] = "System.Single",
            ["int"] = "System.Int32",
            ["uint"] = "System.UInt32",
            ["nint"] = "System.IntPtr",
            ["nuint"] = "System.UIntPtr",
            ["long"] = "System.Int64",
            ["ulong"] = "System.UInt64",
            ["short"] = "System.Int16",
            ["ushort"] = "System.UInt16",
            ["object"] = "System.Object",
            ["string"] = "System.String",
            ["void"] = "System.Void",
        };

        public ReferenceBinder(BindSession session)
            : base(session)
        {
        }

        public NosfyGrammar.Bound<BoundPredicate> BindIs(NosfyGrammar.TypeRefSyntax symbol)
        {
            var parts = symbol.NameParts;
            if (parts.Count == 1 && parts[0].GenericSuffix == null &&
                CSharpTypeNames.TryGetValue(parts[0].Identifier?.Text ?? "", out var metadataName))
            {
                return NosfyGrammar.Bound<BoundPredicate>.Of(new BoundSymbolPredicate(metadataName, ImmutableArray<string>.Empty, symbol.Node.Span));
            }

            return BindSymbol(parts, symbol.Node.Span);
        }

        /// <summary>
        /// Lowers a reference, expanding a leading alias. Without one, the reference keeps
        /// the file's imports, searched when it doesn't resolve as written (see Name
        /// resolution in docs/conditions.md).
        /// </summary>
        public NosfyGrammar.Bound<BoundPredicate> BindSymbol(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, TextSpan span) =>
            BindName(reference).Select(name => (BoundPredicate)new BoundSymbolPredicate(name.Reference, name.Imports, span));

        /// <summary>`attribute T`'s name, resolved like any other, with the "Attribute" suffix optional.</summary>
        public NosfyGrammar.Bound<BoundAttributeType> BindAttributeType(NosfyGrammar.TypeRefSyntax reference) =>
            BindName(reference.NameParts).Select(name => new BoundAttributeType(name.Reference, name.Imports, reference.Node.Span));

        /// <summary>A name in metadata form, with a leading alias expanded, and the imports to search when it has none.</summary>
        public NosfyGrammar.Bound<(string Reference, ImmutableArray<string> Imports)> BindName(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference)
        {
            if (reference.Count == 0)
            {
                return NosfyGrammar.Bound<(string, ImmutableArray<string>)>.Failed;
            }

            var first = reference[0];
            var firstName = first.Identifier?.Text ?? "";
            return BindSymbolReference(reference).Select(name =>
                first.GenericSuffix == null && Session.Facts.Usings.Aliases.TryGetValue(firstName, out var aliased)
                    ? (aliased + name.Substring(firstName.Length), ImmutableArray<string>.Empty)
                    : (name, Session.Facts.Usings.Imports));
        }

        /// <summary>
        /// A pattern with wildcards. It matches fully qualified names as written, so `using`
        /// doesn't apply.
        /// </summary>
        public static NosfyGrammar.Bound<BoundPredicate> BindGlob(NosfyGrammar.PatternSyntax pattern) =>
            NosfyGrammar.Bound.All(pattern.PatternParts, part => part.Choice switch
                {
                    NosfyGrammar.OneSegmentPatternPartSyntax => NosfyGrammar.Bound<string>.Of("*"),
                    NosfyGrammar.AnySegmentsPatternPartSyntax => NosfyGrammar.Bound<string>.Of("**"),
                    NosfyGrammar.NamePartSyntax name when name.GenericSuffix is { TypeRefs.Count: > 0 } =>
                        Fail<string>(NotSupported(name.Node.Span, "A closed generic type reference")),
                    NosfyGrammar.NamePartSyntax name => NosfyGrammar.Bound<string>.Of(MetadataName(name)),
                    null => NosfyGrammar.Bound<string>.Failed,
                })
                .Select(parts => (BoundPredicate)new BoundGlobPredicate(parts.ToImmutableArray()));

        /// <summary>Lowers a SymbolRef to the engine's dotted metadata-style form; the first closed generic stops it.</summary>
        private static NosfyGrammar.Bound<string> BindSymbolReference(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference) =>
            reference.FirstOrDefault(part => part.GenericSuffix is { TypeRefs.Count: > 0 }) is { } closed
                ? Fail<string>(NotSupported(closed.Node.Span, "A closed generic type reference"))
                : NosfyGrammar.Bound<string>.Of(string.Join(".", reference.Select(MetadataName)));

        /// <summary>A name part in metadata form: <c>List`1</c> for <c>List&lt;&gt;</c>.</summary>
        private static string MetadataName(NosfyGrammar.NamePartSyntax part)
        {
            var name = part.Identifier?.Text ?? "";
            return part.GenericSuffix is { OpenArity: > 0 } open ? $"{name}`{open.OpenArity}" : name;
        }
    }
}
