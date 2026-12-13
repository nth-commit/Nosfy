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

        /// <summary>Lowers a reference, expanding a leading alias.</summary>
        public Bound<BoundPredicate> BindSymbol(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, TextSpan span) =>
            BindReference(reference, Scope).Select(bound => (BoundPredicate)new BoundSymbolPredicate(bound.Reference, span, bound.Arguments));

        /// <summary>Whether a single name is a selector's, and no alias's.</summary>
        private bool IsSelector(string name) =>
            Session.Facts.Selectors.ByName.ContainsKey(name) && !Session.Facts.Aliases.Targets.ContainsKey(name);

        /// <summary>The file's aliases, selectors and typesets, as a type test in the engine's encoding sees them.</summary>
        private NameScope Scope => new NameScope(Session.Facts.Aliases, IsSelector, ExpandTypeset);

        /// <summary>
        /// A typeset's name in a type argument or a parameter list, whose test the engine reads
        /// from a string: the typeset's value, encoded in its place, as if written there. Null
        /// when the name isn't a typeset's. A typeset refers to it as to any typeset, so a loop is
        /// an error at the name. A value the encoding can't hold, as one with `declared_in()`, is
        /// an error at the name.
        /// </summary>
        /// <param name="place">What holds it, for errors, as in "A type argument".</param>
        private Bound<BoundReference>? ExpandTypeset(NosfyGrammar.IdentifierToken name, string place)
        {
            if (!Session.Facts.Selectors.IsTypeset(name.Text, Session.Facts.Aliases))
            {
                return null;
            }

            if (Selectors.Refer(name) is (_, { } loop))
            {
                return Fail<BoundReference>(loop);
            }

            // A typeset that failed has its errors where it is declared.
            if (Selectors.ConditionOf(name.Text) == null
                || new NosfyGrammar.TypesetSyntax(Session.Facts.Selectors.Typesets[name.Text]).SymbolTest is not { } value)
            {
                return Bound<BoundReference>.Failed;
            }

            // A scan's members are known only at analysis, so the engine finds it by its marker.
            if (TypesetBinder.IsScan(new NosfyGrammar.TypesetSyntax(Session.Facts.Selectors.Typesets[name.Text])))
            {
                return Bound<BoundReference>.Of(new BoundReference(ScanMarker + name.Text, ImmutableArray<BoundName>.Empty));
            }

            var encoded = EncodeTest(value, Scope, place, variable: false);
            if (encoded.HasValue)
            {
                return encoded;
            }

            var first = encoded.Problems.FirstOrDefault(problem => problem.IsError);
            return first == null
                ? Bound<BoundReference>.Failed
                : Fail<BoundReference>(new Problem(first.Stage, name.Span, $"Typeset '{name.Text}' can't stand in {Lower(place)} here, since its value can't: {Lower(first.Message)}", first.IsError, first.Code));
        }

        private static string Lower(string place) => char.ToLowerInvariant(place[0]) + place.Substring(1);

        /// <summary>
        /// A type test in a parameter list, in the engine's encoding: a C# type keyword stands for
        /// its System type, and the test may hold `|`, `any()`, `base()`, `not()` and kinds of type.
        /// </summary>
        /// <param name="place">What holds it, for errors, as in "A parameter list".</param>
        public Bound<BoundTypeName> BindTypeTest(NosfyGrammar.SymbolTestSyntax test, string place) =>
            EncodeTest(test, Scope, place, variable: false)
                .Select(bound => new BoundTypeName(bound.Reference, test.Node.Span, bound.Arguments));

        /// <summary>An attribute's name, resolved like any other, with the "Attribute" suffix optional.</summary>
        public Bound<BoundAttributeType> BindAttributeType(NosfyGrammar.PatternSyntax pattern, bool derived = false) =>
            BindReference(pattern.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), Scope)
                .SelectMany(bound => bound.HasArguments || bound.Reference.Contains("`")
                    ? Fail<BoundAttributeType>(NotSupported(pattern.Node.Span, "A type argument on an attribute type"))
                    : Bound<BoundAttributeType>.Of(new BoundAttributeType(bound.Reference, pattern.Node.Span, derived)));

        /// <summary>
        /// The one attribute an effect's or a fix's `attribute=` names: A, exactly, or `any(A)`, for
        /// A and the attributes deriving from it.
        /// </summary>
        /// <param name="written">The key as written before the value, for errors, as in "'attribute=' on the verb's line".</param>
        /// <param name="several">What to write for several attributes.</param>
        public Bound<BoundAttributeType> BindOneAttribute(NosfyGrammar.SymbolTestSyntax test, string written, string several)
        {
            if (test.SymbolAlts.Count > 1)
            {
                return Fail<BoundAttributeType>(Error(test.Node.Span, $"{written} takes one attribute; for several, {several}"));
            }

            var alt = test.SymbolAlts[0];
            var derived = false;
            if (alt.Choice?.Value is NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest.SymbolAlts: { Count: 1 } inner })
            {
                alt = inner[0];
                derived = true;
            }

            return alt.Choice?.Value is NosfyGrammar.NameTestSyntax { Parameters: null, Pattern: { HasWildcards: false } pattern }
                && !(pattern.PatternParts.Count == 1 && (pattern.PatternParts[0].Choice is NosfyGrammar.NamePartSyntax { Identifier.Text: "_" } || IsSelector(pattern.ToString()) || Session.Facts.Selectors.IsTypeset(pattern.ToString(), Session.Facts.Aliases)))
                ? BindAttributeType(pattern, derived)
                : Fail<BoundAttributeType>(Error(test.Node.Span, $"{written} takes an attribute's name, as in 'attribute=System.Obsolete', or 'any(A)' for A and the attributes deriving from it"));
        }

        /// <summary>
        /// A name in the engine's dotted metadata-style form, with a leading alias expanded, for
        /// `provides`, which names what an assembly declares: its type arguments are all `_`, or
        /// `..` alone on its last part for every arity, as in <c>Contoso.IHandler`*</c>.
        /// </summary>
        public static Bound<string> BindDeclaredName(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, AliasFacts aliases) =>
            BindReference(reference, new NameScope(aliases, _ => false, (_, _) => null)).SelectMany(bound => bound.HasArguments
                ? Fail<string>(Error(TextSpan.FromBounds(reference[0].Node.Span.Start, reference[reference.Count - 1].Node.Span.End),
                    "A 'provides' line names a declared type, not a use of it: write '_' for each of its type arguments, or '..' for every arity"))
                : Bound<string>.Of(bound.Reference));

        /// <summary>
        /// A name in the engine's dotted metadata-style form, with a leading alias expanded. Type
        /// arguments on its last part follow in brackets, as in <c>Contoso.IHandler`2[Contoso.Command,_]</c>;
        /// a part whose arguments are all <c>_</c> carries only its arity, as in <c>Task`1</c>.
        /// </summary>
        private static Bound<BoundReference> BindReference(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, NameScope scope) =>
            reference.Count == 0 ? Bound<BoundReference>.Failed
            : Bound.All(Enumerable.Range(0, reference.Count), i => BindPart(reference[i], i == reference.Count - 1, scope))
                .Select(parts => new BoundReference(
                    string.Join(".", scope.Aliases.Expand(parts.Select(part => part.Name).ToImmutableArray())),
                    parts.SelectMany(part => part.Arguments).ToImmutableArray()));

        /// <summary>A pattern with wildcards, with a leading alias expanded. It matches full names, so its parts take no type arguments.</summary>
        public Bound<BoundPredicate> BindGlob(NosfyGrammar.PatternSyntax pattern) =>
            Bound.All(pattern.PatternParts, part => part.Choice switch
                {
                    NosfyGrammar.OneSegmentPatternPartSyntax => Bound<string>.Of("*"),
                    NosfyGrammar.AnySegmentsPatternPartSyntax => Bound<string>.Of("**"),
                    NosfyGrammar.NamePartSyntax name => BindPart(name, last: true, Scope).SelectMany(bound => bound.Arguments.IsEmpty && !bound.Name.Contains("[") && !bound.Name.Contains("`" + AnyArity)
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
        private static Bound<(string Name, ImmutableArray<BoundName> Arguments)> BindPart(NosfyGrammar.NamePartSyntax part, bool last, NameScope scope)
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
                    return Bound.All(suffix.TypeArguments, argument => BindArgument(argument, scope)).SelectMany(arguments =>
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
        /// A type argument: <c>..</c> for any run of them, or a type test. A type variable, as in
        /// <c>$T</c>, stands as the whole argument; where it may stand is checked in
        /// <see cref="TypeVariables"/>.
        /// </summary>
        private static Bound<BoundReference> BindArgument(NosfyGrammar.TypeArgumentSyntax argument, NameScope scope) => argument.Choice?.Value switch
        {
            NosfyGrammar.AnyTypeArgumentsTypeArgumentSyntax => Bound<BoundReference>.Of(new BoundReference(TypeArgumentsAny, ImmutableArray<BoundName>.Empty)),
            NosfyGrammar.SymbolTestSyntax test => EncodeTest(test, scope, "A type argument", variable: true),
            _ => Bound<BoundReference>.Failed,
        };

        /// <summary>
        /// A type test in the engine's encoding (see <see cref="BoundTypeName.Reference"/>), with
        /// the names it mentions, each of which must be a type.
        /// </summary>
        /// <param name="place">What holds it, for errors, as in "A type argument".</param>
        /// <param name="variable">Whether a type variable may stand as the whole test.</param>
        private static Bound<BoundReference> EncodeTest(NosfyGrammar.SymbolTestSyntax test, NameScope scope, string place, bool variable)
        {
            var alone = test.SymbolAlts.Count == 1;
            return Bound.All(test.SymbolAlts, alt => EncodeAlternative(alt, scope, place, variable && alone))
                .Select(alts => alts.Count == 1 ? alts[0] : new BoundReference(
                    string.Join("|", alts.Select(a => a.Reference)),
                    alts.SelectMany(a => a.Arguments).ToImmutableArray()));
        }

        private static Bound<BoundReference> EncodeAlternative(NosfyGrammar.SymbolAltSyntax alt, NameScope scope, string place, bool variable)
        {
            var span = alt.Node.Span;
            Bound<BoundReference> Wrap(string prefix, NosfyGrammar.SymbolTestSyntax operand, string function)
            {
                if (operand.SymbolAlts.Any(a => a.Choice?.Value is NosfyGrammar.NotSymbolSymbolAltSyntax) && function != "not")
                {
                    return Fail<BoundReference>(Error(operand.Node.Span, $"'{function}(not(…))' would hold for almost every type; write 'not({function}(…))'"));
                }

                return EncodeTest(operand, scope, place, variable: false).SelectMany(inner => function == "any" && inner.Reference == TypeArgumentAny
                    ? Fail<BoundReference>(Error(span, "'_' is any type already, so 'any(_)' says no more; write '_'"))
                    : Bound<BoundReference>.Of(inner with { Reference = $"{prefix}({inner.Reference})" }));
            }

            switch (alt.Choice?.Value)
            {
                case NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: null }:
                    // `_` is any type in a type argument or a parameter list; `any` alone is every symbol, a subject.
                    return Fail<BoundReference>(Error(span, $"{place} writes any type as '_'; 'any' alone stands for every symbol, after 'is=' or on an occurrence's or clause's line"));
                case NosfyGrammar.AnySymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    return Wrap(AnyPrefix, operand, "any");
                case NosfyGrammar.BaseSymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    return Wrap("^", operand, "base");
                case NosfyGrammar.NotSymbolSymbolAltSyntax { SymbolTest: { } operand }:
                    return Wrap("!", operand, "not");
                case NosfyGrammar.DeclaredInSymbolSymbolAltSyntax:
                    return Fail<BoundReference>(NotSupported(span, "'declared_in()' in a type argument or a parameter list"));
                case NosfyGrammar.VariableSymbolSymbolAltSyntax { Identifier: { } name }:
                    return variable
                        ? Bound<BoundReference>.Of(new BoundReference("$" + name.Text, ImmutableArray<BoundName>.Empty))
                        : Fail<BoundReference>(Error(span, $"A type variable stands for a whole type argument, as in 'IHandler<${name.Text}>'"));
                case NosfyGrammar.ExpressionSymbolSymbolAltSyntax:
                    return Fail<BoundReference>(Error(span, $"{place} tests a type, and 'expression' is a place an occurrence can be written in"));
                case NosfyGrammar.SymbolKind:
                    var kind = alt.Node.Words();
                    return ConditionBinder.NotTypeKind(kind) is { } what
                        ? Fail<BoundReference>(Error(span, $"{place} tests a type, and '{kind}' is {what}"))
                        : Bound<BoundReference>.Of(new BoundReference("#" + kind, ImmutableArray<BoundName>.Empty));
                case NosfyGrammar.NameTestSyntax { Parameters: { } list }:
                    return Fail<BoundReference>(Error(list.Node.Span, $"A parameter list goes after a member's name, and {char.ToLowerInvariant(place[0])}{place.Substring(1)} tests a type"));
                case NosfyGrammar.NameTestSyntax { Pattern: { HasWildcards: true } pattern }:
                    return Fail<BoundReference>(NotSupported(pattern.Node.Span, "A pattern with wildcards in a type argument or a parameter list"));
                case NosfyGrammar.NameTestSyntax { Pattern: { } pattern }:
                    var parts = pattern.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList();
                    if (parts.Count == 1 && parts[0].GenericSuffix == null && parts[0].Identifier is { Text: var single } identifier)
                    {
                        if (single == TypeArgumentAny)
                        {
                            return Bound<BoundReference>.Of(new BoundReference(TypeArgumentAny, ImmutableArray<BoundName>.Empty));
                        }

                        if (CSharpTypeNames.TryGetValue(single, out var metadataName))
                        {
                            return Bound<BoundReference>.Of(new BoundReference(metadataName, ImmutableArray<BoundName>.Empty));
                        }

                        if (scope.IsSelector(single))
                        {
                            return Fail<BoundReference>(Error(span, $"A selector is a whole value, so '{single}' can't stand in {Lower(place)}; write the types, joined with '|', or declare them as a typeset, as in 'typeset {single} = …'"));
                        }

                        if (scope.Typeset(identifier, place) is { } typeset)
                        {
                            return typeset;
                        }
                    }

                    return BindReference(parts, scope).Select(bound => new BoundReference(
                        bound.Reference,
                        bound.Arguments.Insert(0, new BoundName(BoundNames.Definition(bound.Reference), pattern.Node.Span, BoundNameKind.Type))));
                default:
                    return Bound<BoundReference>.Failed;
            }
        }

        /// <summary>
        /// A type test in C# form, for messages: <c>Contoso.IHandler&lt;Contoso.Command, _&gt;</c> for
        /// <c>Contoso.IHandler`2[Contoso.Command,_]</c>, with a C# type keyword for its System type,
        /// and <c>any(A)|class</c> for <c>+(A)|#class</c>.
        /// </summary>
        public static string Display(string reference)
        {
            var alternatives = SplitTop(reference, '|');
            if (alternatives.Count > 1)
            {
                return string.Join("|", alternatives.Select(Display));
            }

            foreach (var (prefix, word) in new[] { (AnyPrefix, "any"), ("^", "base"), ("!", "not") })
            {
                if (reference.StartsWith(prefix + "(", System.StringComparison.Ordinal) && reference.EndsWith(")", System.StringComparison.Ordinal))
                {
                    return $"{word}({Display(reference.Substring(prefix.Length + 1, reference.Length - prefix.Length - 2))})";
                }
            }

            if (reference.StartsWith("#", System.StringComparison.Ordinal) || reference.StartsWith(ScanMarker, System.StringComparison.Ordinal))
            {
                return reference.Substring(1);
            }

            var open = reference.IndexOf('[');
            var name = open < 0 ? reference : reference.Substring(0, open);
            var arguments = open < 0 ? null : SplitTop(reference.Substring(open + 1, reference.Length - open - 2), ',')
                .Select(a => a is TypeArgumentAny or TypeArgumentsAny || a.StartsWith("$", System.StringComparison.Ordinal) ? a : Display(a))
                .ToList();
            if (arguments == null && CSharpTypeNames.FirstOrDefault(keyword => keyword.Value == name).Key is { } keyword)
            {
                return keyword;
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

            return string.Join(".", parts);
        }

        /// <summary>Splits an encoded test at <paramref name="separator"/> outside brackets and parentheses.</summary>
        private static List<string> SplitTop(string text, char separator)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '[' or '(')
                {
                    depth++;
                }
                else if (c is ']' or ')')
                {
                    depth--;
                }
                else if (c == separator && depth == 0)
                {
                    parts.Add(text.Substring(start, i - start));
                    start = i + 1;
                }
            }

            parts.Add(text.Substring(start));
            return parts;
        }

        /// <summary>A type argument that stands for any type.</summary>
        private const string TypeArgumentAny = "_";

        /// <summary>A type argument that stands for any run of them, none included.</summary>
        private const string TypeArgumentsAny = "..";

        /// <summary>The arity of a name part whose type arguments hold <c>..</c>: any arity.</summary>
        internal const string AnyArity = "*";

        /// <summary>Marks a type test written as <c>any(X)</c>, as the engine's TypeTest reads it.</summary>
        private const string AnyPrefix = "+";

        /// <summary>Marks a typeset that scans, by its name, as the engine's TypeTest reads it: <c>@Entity</c>.</summary>
        internal const string ScanMarker = "@";

        /// <param name="Reference">As for <see cref="BoundSymbolPredicate.Reference"/>.</param>
        /// <param name="Arguments">The names the type arguments mention, as for <see cref="BoundSymbolPredicate.Arguments"/>.</param>
        private sealed record BoundReference(string Reference, ImmutableArray<BoundName> Arguments)
        {
            public bool HasArguments => Reference.Contains("[");
        }

        /// <summary>What a single name in a type test may stand for besides a type.</summary>
        /// <param name="IsSelector">Whether it is a selector's, which can't stand in the engine's encoding.</param>
        /// <param name="Typeset">A typeset's value in the engine's encoding, for its name and what holds it; null for a name that isn't a typeset's.</param>
        private sealed record NameScope(
            AliasFacts Aliases,
            System.Func<string, bool> IsSelector,
            System.Func<NosfyGrammar.IdentifierToken, string, Bound<BoundReference>?> Typeset);
    }
}
