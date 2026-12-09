using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the type and member references in a file's conditions and fixes, each with its
    /// leading alias expanded. The aliases are <see cref="AliasFacts"/>.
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

        public Bound<BoundPredicate> BindIs(NosfyGrammar.TypeRefSyntax symbol)
        {
            var parts = symbol.NameParts;
            if (parts.Count == 1 && parts[0].GenericSuffix == null &&
                CSharpTypeNames.TryGetValue(parts[0].Identifier?.Text ?? "", out var metadataName))
            {
                return Bound<BoundPredicate>.Of(new BoundSymbolPredicate(metadataName, symbol.Node.Span, ImmutableArray<BoundName>.Empty));
            }

            return BindSymbol(parts, symbol.Node.Span);
        }

        /// <summary>Lowers a reference, expanding a leading alias.</summary>
        public Bound<BoundPredicate> BindSymbol(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, TextSpan span) =>
            BindReference(reference, Session.Facts.Aliases).Select(bound => (BoundPredicate)new BoundSymbolPredicate(bound.Reference, span, bound.Arguments));

        /// <summary>A type in a parameter list. A C# type keyword stands for its System type.</summary>
        public Bound<BoundTypeName> BindType(NosfyGrammar.TypeRefSyntax type) =>
            BindArgument(type, Session.Facts.Aliases).SelectMany(bound => bound.Reference == TypeArgumentAny
                ? Fail<BoundTypeName>(Error(type.Node.Span, "'_' stands for any type argument; a parameter list names each type"))
                : Bound<BoundTypeName>.Of(new BoundTypeName(bound.Reference, type.Node.Span, bound.Arguments)));

        /// <summary>An attribute's name, as in `[T]`, resolved like any other, with the "Attribute" suffix optional.</summary>
        public Bound<BoundAttributeType> BindAttributeType(NosfyGrammar.TypeRefSyntax reference) =>
            BindReference(reference.NameParts, Session.Facts.Aliases).SelectMany(bound => bound.HasArguments || bound.Reference.Contains("`" + AnyArity)
                ? Fail<BoundAttributeType>(NotSupported(reference.Node.Span, "A type argument on an attribute type"))
                : Bound<BoundAttributeType>.Of(new BoundAttributeType(bound.Reference, reference.Node.Span)));

        /// <summary>
        /// A name in the engine's dotted metadata-style form, with a leading alias expanded, for
        /// `provides`, which names what an assembly declares: its type arguments are all `_`, or
        /// `..` alone on its last part for every arity, as in <c>Contoso.IHandler`*</c>.
        /// </summary>
        public static Bound<string> BindDeclaredName(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, AliasFacts aliases) =>
            BindReference(reference, aliases).SelectMany(bound => bound.HasArguments
                ? Fail<string>(Error(TextSpan.FromBounds(reference[0].Node.Span.Start, reference[reference.Count - 1].Node.Span.End),
                    "A 'provides' line names a declared type, not a use of it: write '_' for each of its type arguments, or '..' for every arity"))
                : Bound<string>.Of(bound.Reference));

        /// <summary>
        /// A name in the engine's dotted metadata-style form, with a leading alias expanded. Type
        /// arguments on its last part follow in brackets, as in <c>Contoso.IHandler`2[Contoso.Command,_]</c>;
        /// a part whose arguments are all <c>_</c> carries only its arity, as in <c>Task`1</c>.
        /// </summary>
        private static Bound<BoundReference> BindReference(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, AliasFacts aliases) =>
            reference.Count == 0 ? Bound<BoundReference>.Failed
            : Bound.All(Enumerable.Range(0, reference.Count), i => BindPart(reference[i], i == reference.Count - 1, aliases))
                .Select(parts => new BoundReference(
                    string.Join(".", aliases.Expand(parts.Select(part => part.Name).ToImmutableArray())),
                    parts.SelectMany(part => part.Arguments).ToImmutableArray()));

        /// <summary>A pattern with wildcards, with a leading alias expanded. It matches full names, so its parts take no type arguments.</summary>
        public Bound<BoundPredicate> BindGlob(NosfyGrammar.PatternSyntax pattern) =>
            Bound.All(pattern.PatternParts, part => part.Choice switch
                {
                    NosfyGrammar.OneSegmentPatternPartSyntax => Bound<string>.Of("*"),
                    NosfyGrammar.AnySegmentsPatternPartSyntax => Bound<string>.Of("**"),
                    NosfyGrammar.NamePartSyntax name => BindPart(name, last: true, Session.Facts.Aliases).SelectMany(bound => bound.Arguments.IsEmpty && !bound.Name.Contains("[") && !bound.Name.Contains("`" + AnyArity)
                        ? Bound<string>.Of(bound.Name)
                        : Fail<string>(NotSupported(name.GenericSuffix!.Node.Span, "A type argument in a pattern with wildcards"))),
                    null => Bound<string>.Failed,
                })
                .Select(parts => (BoundPredicate)new BoundGlobPredicate(Session.Facts.Aliases.Expand(parts.ToImmutableArray()), pattern.Node.Span));

        /// <summary>
        /// A name part in metadata form: <c>List`1</c> for <c>List&lt;_&gt;</c>, and
        /// <c>List`1[System.Int32]</c> for <c>List&lt;int&gt;</c>, with the names its type
        /// arguments mention. Only a name's last part may have type arguments other than <c>_</c>.
        /// </summary>
        private static Bound<(string Name, ImmutableArray<BoundName> Arguments)> BindPart(NosfyGrammar.NamePartSyntax part, bool last, AliasFacts aliases)
        {
            var name = part.Identifier?.Text ?? "";
            switch (part.GenericSuffix)
            {
                case null:
                    return Bound<(string, ImmutableArray<BoundName>)>.Of((name, ImmutableArray<BoundName>.Empty));
                case { OpenArity: > 0 } open:
                    var any = string.Join(", ", Enumerable.Repeat(TypeArgumentAny, open.OpenArity));
                    return Fail<(string, ImmutableArray<BoundName>)>(Error(open.Node.Span, $"Write '{name}<{any}>' for any type arguments; '_' stands for one"));
                default:
                    var suffix = part.GenericSuffix;
                    var arity = suffix.TypeArguments.Count;
                    return Bound.All(suffix.TypeArguments, argument => BindArgument(argument, aliases)).SelectMany(arguments =>
                        arguments.Any(argument => argument.Reference == TypeArgumentsAny)
                            ? BindSpread(name, suffix, arguments, last)
                        : arguments.All(argument => argument.Reference == TypeArgumentAny)
                            ? Bound<(string, ImmutableArray<BoundName>)>.Of(($"{name}`{arity}", ImmutableArray<BoundName>.Empty))
                        : !last
                            ? Fail<(string, ImmutableArray<BoundName>)>(NotSupported(suffix.Node.Span, "A type argument before a name's last part"))
                        : Bound<(string, ImmutableArray<BoundName>)>.Of((
                            $"{name}`{arity}[{string.Join(",", arguments.Select(argument => argument.Reference))}]",
                            arguments.SelectMany(argument => argument.Arguments).ToImmutableArray())));
            }
        }

        /// <summary>
        /// A name part whose type arguments hold <c>..</c>, for any run of them, none included: it
        /// matches the name at every arity whose arguments fit. <c>Action&lt;..&gt;</c> is
        /// <c>Action`*</c>, and <c>Func&lt;.., bool&gt;</c> is <c>Func`*[..,System.Boolean]</c>.
        /// </summary>
        private static Bound<(string Name, ImmutableArray<BoundName> Arguments)> BindSpread(string name, NosfyGrammar.GenericSuffixSyntax suffix, IReadOnlyList<BoundReference> arguments, bool last)
        {
            if (!last)
            {
                return Fail<(string, ImmutableArray<BoundName>)>(NotSupported(suffix.Node.Span, "'..' in the type arguments before a name's last part"));
            }

            if (arguments.Any(argument => argument.Reference.StartsWith("$", System.StringComparison.Ordinal)))
            {
                return Fail<(string, ImmutableArray<BoundName>)>(NotSupported(suffix.Node.Span, "A type variable beside '..'"));
            }

            return Bound<(string, ImmutableArray<BoundName>)>.Of(arguments.All(argument => argument.Reference == TypeArgumentsAny)
                ? ($"{name}`{AnyArity}", ImmutableArray<BoundName>.Empty)
                : ($"{name}`{AnyArity}[{string.Join(",", arguments.Select(argument => argument.Reference))}]", arguments.SelectMany(argument => argument.Arguments).ToImmutableArray()));
        }

        /// <summary>
        /// A type argument: <c>_</c> for any type, <c>..</c> for any run of them, a type variable as written, as in <c>$T</c>, a C#
        /// type keyword for its System type, or a name, with the names it mentions, each of which
        /// must be a type. <c>any X</c> is X's reference after <see cref="AnyPrefix"/>. Where a
        /// variable may stand is checked in <see cref="TypeVariables"/>.
        /// </summary>
        private static Bound<BoundReference> BindArgument(NosfyGrammar.TypeArgumentSyntax argument, AliasFacts aliases) => argument.Choice?.Value switch
        {
            NosfyGrammar.TypeRefSyntax type => BindArgument(type, aliases),
            NosfyGrammar.AnyTypeArgumentsTypeArgumentSyntax => Bound<BoundReference>.Of(new BoundReference(TypeArgumentsAny, ImmutableArray<BoundName>.Empty)),
            NosfyGrammar.AnyTypeArgumentTypeArgumentSyntax { TypeRef: { } type } => BindArgument(type, aliases).SelectMany(bound => bound.Reference == TypeArgumentAny
                ? Fail<BoundReference>(Error(argument.Node.Span, "'_' is any type already, so 'any _' says no more; write '_'"))
                : Bound<BoundReference>.Of(bound with { Reference = AnyPrefix + bound.Reference })),
            NosfyGrammar.VariableTypeArgumentSyntax { Name: { } variable } => Bound<BoundReference>.Of(new BoundReference(variable, ImmutableArray<BoundName>.Empty)),
            _ => Bound<BoundReference>.Failed,
        };

        /// <summary>
        /// A type argument that is a type: <c>_</c> for any type, a C# type keyword for its System
        /// type, or a name, with the names it mentions, each of which must be a type.
        /// </summary>
        private static Bound<BoundReference> BindArgument(NosfyGrammar.TypeRefSyntax argument, AliasFacts aliases)
        {
            var parts = argument.NameParts;
            if (parts.Count == 1 && parts[0].GenericSuffix == null && parts[0].Identifier?.Text is { } single)
            {
                if (single == TypeArgumentAny)
                {
                    return Bound<BoundReference>.Of(new BoundReference(TypeArgumentAny, ImmutableArray<BoundName>.Empty));
                }

                if (CSharpTypeNames.TryGetValue(single, out var metadataName))
                {
                    return Bound<BoundReference>.Of(new BoundReference(metadataName, ImmutableArray<BoundName>.Empty));
                }
            }

            return BindReference(parts, aliases).Select(bound => new BoundReference(
                bound.Reference,
                bound.Arguments.Insert(0, new BoundName(BoundNames.Definition(bound.Reference), argument.Node.Span, BoundNameKind.Type))));
        }

        /// <summary>
        /// A reference in C# form, for messages: <c>Contoso.IHandler&lt;Contoso.Command, _&gt;</c> for
        /// <c>Contoso.IHandler`2[Contoso.Command,_]</c>, with a C# type keyword for its System type.
        /// </summary>
        public static string Display(string reference)
        {
            var position = 0;
            return Display(reference, ref position);
        }

        private static string Display(string reference, ref int position)
        {
            var start = position;
            while (position < reference.Length && reference[position] is not ('[' or ',' or ']'))
            {
                position++;
            }

            var name = reference.Substring(start, position - start);
            var any = name.StartsWith(AnyPrefix, System.StringComparison.Ordinal);
            if (any)
            {
                name = name.Substring(AnyPrefix.Length);
            }

            List<string>? arguments = null;
            if (position < reference.Length && reference[position] == '[')
            {
                arguments = new List<string>();
                do
                {
                    position++;
                    arguments.Add(Display(reference, ref position));
                }
                while (position < reference.Length && reference[position] == ',');

                position++;
            }

            if (arguments == null && CSharpTypeNames.FirstOrDefault(keyword => keyword.Value == name).Key is { } keyword)
            {
                return any ? "any " + keyword : keyword;
            }

            var parts = name.Split('.');
            for (var i = 0; i < parts.Length; i++)
            {
                var tick = parts[i].IndexOf('`');
                if (tick >= 0 && parts[i].Substring(tick + 1) == AnyArity)
                {
                    parts[i] = $"{parts[i].Substring(0, tick)}<{string.Join(", ", i == parts.Length - 1 && arguments != null ? arguments : new List<string> { TypeArgumentsAny })}>";
                }
                else if (tick >= 0 && int.TryParse(parts[i].Substring(tick + 1), out var arity))
                {
                    var shown = i == parts.Length - 1 && arguments != null ? arguments : Enumerable.Repeat(TypeArgumentAny, arity);
                    parts[i] = $"{parts[i].Substring(0, tick)}<{string.Join(", ", shown)}>";
                }
            }

            return (any ? "any " : "") + string.Join(".", parts);
        }

        /// <summary>A type argument that stands for any type.</summary>
        private const string TypeArgumentAny = "_";

        /// <summary>A type argument that stands for any run of them, none included.</summary>
        private const string TypeArgumentsAny = "..";

        /// <summary>The arity of a name part whose type arguments hold <c>..</c>: any arity.</summary>
        internal const string AnyArity = "*";

        /// <summary>Marks a type argument written as <c>any X</c>, as the engine's TypePattern reads it.</summary>
        private const string AnyPrefix = "+";

        /// <param name="Reference">As for <see cref="BoundSymbolPredicate.Reference"/>.</param>
        /// <param name="Arguments">The names the type arguments mention, as for <see cref="BoundSymbolPredicate.Arguments"/>.</param>
        private sealed record BoundReference(string Reference, ImmutableArray<BoundName> Arguments)
        {
            public bool HasArguments => Reference.Contains("[");
        }
    }
}
