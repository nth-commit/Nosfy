using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds a body's fixes: each fix's title and actions, or the fix derived from the effect.
    /// Templates expand in <see cref="TemplateBinder"/>.
    /// </summary>
    internal sealed class FixBinder : SectionBinder
    {
        public FixBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>A body's fixes, in order. A fix's examples are checked by the example runner.</summary>
        /// <param name="owner">"rule" or "case", for messages.</param>
        /// <param name="effect">The body's effect; a failed one fails each fix with no error of its own.</param>
        public Bound<ImmutableArray<BoundFix>> BindFixes(IReadOnlyList<NosfyGrammar.FixSyntax> fixes, string owner, Bound<BoundEffect> effect) =>
            Bound.All(fixes, fix =>
                {
                    // A fix whose first line didn't parse isn't in the body, so the title is there.
                    var fixTitle = fix.String!.Token;
                    return MessageBinder.BindMessage(fixTitle, "fix title")
                        .Zip(BindFixAction(fix, fixTitle, effect), (title, action) => (Title: title, Action: action))
                        .SelectMany(bound => effect.TryGet(out var flagged) && MessageBinder.CheckExpected(fixTitle, flagged, "fix title", owner, bound.Action.Value is BoundDerivedFix) is { } expected
                            ? Fail<BoundFix>(expected)
                            : effect.TryGet(out var titled)
                                ? MessageBinder.ResolveVariables(bound.Title, fixTitle, titled, "fix title", owner).Select(title => new BoundFix(title, bound.Action))
                                : Bound<BoundFix>.Of(new BoundFix(bound.Title, bound.Action)));
                })
                .Select(bound => bound.ToImmutableArray());

        /// <summary>
        /// What a fix does. A fix without actions is derived from the effect, when the effect says
        /// what the code should be. Of the actions, only `custom` is built: other changes are
        /// written in C# until the language earns them.
        /// </summary>
        private Bound<BoundFixAction> BindFixAction(NosfyGrammar.FixSyntax fix, Token title, Bound<BoundEffect> effect)
        {
            if (fix.Derived)
            {
                if (!effect.TryGet(out var bound))
                {
                    return Bound<BoundFixAction>.Failed;
                }

                switch (bound)
                {
                    case BoundForbidAttribute or BoundForbidModifier or BoundRequireModifier or BoundRequireAttribute or BoundRequireName or BoundRequireFile:
                    case BoundForbidName { Name: var shape } when !shape.Prefixes.IsEmpty || !shape.Suffixes.IsEmpty:
                        return Bound<BoundFixAction>.Of(new BoundDerivedFix(bound));
                    case BoundForbidFile:
                        return Fail<BoundFixAction>(Error(title.Span, "There is no autofix for a rule 'forbid file …'. The body of the fix must be defined"));
                    case BoundForbidConversion:
                        return Fail<BoundFixAction>(Error(title.Span, "There is no autofix for a rule 'forbid … as …'. The body of the fix must be defined"));
                    case BoundRequireRelation require:
                        return Fail<BoundFixAction>(Error(title.Span, $"There is no autofix for a rule 'require {(require.Relation == BoundRelation.Implements ? "implements" : "derives")} …'. The body of the fix must be defined"));
                    case BoundForbidName:
                        return Fail<BoundFixAction>(Error(title.Span, "There is no autofix for a rule 'forbid case …' or 'forbid word …'. The body of the fix must be defined"));
                    default:
                        return Fail<BoundFixAction>(Error(title.Span, "There is no autofix for a rule that forbids a reference, as 'forbid System.Console'. The body of the fix must be defined"));
                }
            }

            var actions = fix.FixBody?.FixActions ?? Array.Empty<NosfyGrammar.FixActionSyntax>();
            if (actions.Count == 0)
            {
                // The parser reported the body's errors.
                return Bound<BoundFixAction>.Failed;
            }

            // Several actions apply in order, as one code action.
            return Bound.All(actions, a => BindAction(a, effect))
                .Select(bound => bound.Count == 1 ? bound[0] : new BoundSequenceFix(bound.ToImmutableArray()));
        }

        /// <summary>One action of a fix. An action whose parts are missing has a syntax error, and binds to nothing.</summary>
        private Bound<BoundFixAction> BindAction(NosfyGrammar.FixActionSyntax action, Bound<BoundEffect> effect)
        {
            var failed = Bound<BoundFixAction>.Failed;
            switch (action.Choice)
            {
                case NosfyGrammar.CustomFixActionSyntax custom:
                    return custom.Identifier is { } method ? BindCustomFix(method.Token) : failed;
                case NosfyGrammar.SubstituteFixActionSyntax substitute:
                    return TemplateToken(substitute.Template) is { } substituteTemplate ? BindSubstitute(substituteTemplate, action.Node.Span, effect) : failed;
                case NosfyGrammar.AddAttributeFixActionSyntax addAttribute:
                    return TemplateToken(addAttribute.Template) is { } addTemplate ? BindAddAttribute(addTemplate, addAttribute.FixTarget?.Kind, action.Node.Span, effect) : failed;
                case NosfyGrammar.RemoveAttributeFixActionSyntax removeAttribute:
                    return removeAttribute.TypeRef is { } typeRef
                        ? from attribute in References.BindAttributeType(typeRef)
                          from place in BindPlace(removeAttribute.FixTarget?.Kind, effect, action.Node.Span, "remove attribute")
                          select (BoundFixAction)new BoundRemoveAttributeFix(attribute, place)
                        : failed;
                case NosfyGrammar.AddModifierFixActionSyntax addModifier:
                    return ModifierText(action) is { } added
                        ? BindPlace(addModifier.FixTarget?.Kind, effect, action.Node.Span, $"add {added}").Select(place => (BoundFixAction)new BoundModifierFix(added, Add: true, place))
                        : failed;
                case NosfyGrammar.RemoveModifierFixActionSyntax removeModifier:
                    return ModifierText(action) is { } removed
                        ? BindPlace(removeModifier.FixTarget?.Kind, effect, action.Node.Span, $"remove {removed}").Select(place => (BoundFixAction)new BoundModifierFix(removed, Add: false, place))
                        : failed;
                case NosfyGrammar.RemoveStatementFixActionSyntax:
                    return Fail<BoundFixAction>(NotSupported(action.Node.Span, "'remove statement'"));
                case NosfyGrammar.TodoFixActionSyntax:
                    return Fail<BoundFixAction>(NotSupported(action.Node.Span, "'todo'"));
                default:
                    return failed;
            }
        }

        /// <summary>The string or code block of a template; null when the parser found neither.</summary>
        private static Token? TemplateToken(NosfyGrammar.TemplateSyntax? template) => template?.Choice switch
        {
            NosfyGrammar.StringToken text => text.Token,
            NosfyGrammar.CodeBlockToken code => code.Token,
            _ => null,
        };

        /// <summary>The modifier keyword of an 'add' or 'remove' action, as written.</summary>
        private static string? ModifierText(NosfyGrammar.FixActionSyntax action) =>
            action.Node.First(NosfyGrammar.Kind.Modifier) is { } modifier ? modifier.Words() : null;

        /// <summary>
        /// `add attribute "T"` adds the attributes the template writes, one or several separated
        /// by commas, in brackets of their own; the template may write those brackets itself. Where a rule flags
        /// references it goes on the member around the reference (`on site`, the default) or its
        /// type (`on site type`); otherwise on the flagged declaration (`on symbol`).
        /// </summary>
        private Bound<BoundFixAction> BindAddAttribute(Token template, NosfyGrammar.FixTargetKind? target, TextSpan span, Bound<BoundEffect> effect) =>
            Templates.Expand(template).SelectMany(code => BindAddAttribute(template, code, target, span, effect));

        private Bound<BoundFixAction> BindAddAttribute(Token template, TemplateBinder.TemplateCode code, NosfyGrammar.FixTargetKind? target, TextSpan span, Bound<BoundEffect> effect)
        {
            var (text, map) = code.Trimmed();

            // The attributes may come in one pair of brackets of the template's own. Any other
            // square bracket outside parentheses would split them into several pairs.
            var tokens = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseTokens(text)
                .Where(t => !Microsoft.CodeAnalysis.CSharpExtensions.IsKind(t, Microsoft.CodeAnalysis.CSharp.SyntaxKind.EndOfFileToken))
                .ToList();
            var bracketed = tokens.Count >= 2
                && Microsoft.CodeAnalysis.CSharpExtensions.IsKind(tokens[0], Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenBracketToken)
                && Microsoft.CodeAnalysis.CSharpExtensions.IsKind(tokens[tokens.Count - 1], Microsoft.CodeAnalysis.CSharp.SyntaxKind.CloseBracketToken);
            var depth = 0;
            foreach (var token in bracketed ? tokens.Skip(1).Take(tokens.Count - 2) : tokens)
            {
                switch (Microsoft.CodeAnalysis.CSharp.CSharpExtensions.Kind(token))
                {
                    case Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenParenToken:
                        depth++;
                        break;
                    case Microsoft.CodeAnalysis.CSharp.SyntaxKind.CloseParenToken:
                        depth--;
                        break;
                    case Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenBracketToken or Microsoft.CodeAnalysis.CSharp.SyntaxKind.CloseBracketToken when depth <= 0:
                        return Fail<BoundFixAction>(Error(Templates.TemplatePlace(template, token.Span, 0, text.Length, map), "An 'add attribute' template must be valid C# for a single attribute (or attribute list)"));
                }
            }

            var attributes = bracketed
                ? text.Substring(tokens[0].Span.End, tokens[tokens.Count - 1].SpanStart - tokens[0].Span.End).Trim()
                : text;
            if (attributes.Length == 0)
            {
                return Fail<BoundFixAction>(Error(template.Span, "An 'add attribute' template must be valid C# for a single attribute (or attribute list)"));
            }

            var before = bracketed ? "" : "[";
            var after = bracketed ? "" : "]";
            var unit = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseCompilationUnit($"{before}{text}{after} class C {{ }}");
            var errors = unit.GetDiagnostics().Select(d =>
                (d.Id, Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), Span: d.Location.SourceSpan, d.Severity));
            if (CSharpProblems(template, errors, unit, before.Length, text.Length, map) is { Count: > 0 } problems)
            {
                return Fail<BoundFixAction>(problems);
            }

            return BindPlace(target, effect, span, "add attribute").Select(place => (BoundFixAction)new BoundAddAttributeFix(TemplateBinder.ToFormat(attributes), place));
        }

        /// <summary>A template's C# errors; without any, each `global::` that starts an interpolation hole.</summary>
        private IReadOnlyList<Problem> CSharpProblems(
            Token template,
            IEnumerable<(string Id, string Message, TextSpan Span, Microsoft.CodeAnalysis.DiagnosticSeverity Severity)> errors,
            Microsoft.CodeAnalysis.SyntaxNode root,
            int before,
            int length,
            int[] map) =>
            Templates.CSharpErrors(template, errors, before, length, map) is { Count: > 0 } csharp
                ? csharp
                : Templates.GlobalInInterpolation(template, root, before, length, map);

        /// <summary>
        /// The declaration an action changes, as a FixPlace member's name: the flagged declaration
        /// (`on symbol`, the default where the rule flags declarations), or around a flagged
        /// reference, the member (`on site`, the default there) or its type (`on site type`).
        /// A failed effect fails it, with no error of its own.
        /// </summary>
        /// <param name="target">The action's 'on' target; null without one.</param>
        private static Bound<string> BindPlace(NosfyGrammar.FixTargetKind? target, Bound<BoundEffect> effect, TextSpan span, string action)
        {
            if (!effect.TryGet(out var bound))
            {
                return Bound<string>.Failed;
            }

            // A conversion, like a reference, is in a member's code.
            var references = bound.Value is BoundForbidUse or BoundForbidConversion;
            return target switch
            {
                NosfyGrammar.FixTargetKind.Symbol when references =>
                    Fail<string>(NotSupported(span, $"'{action} … on symbol' for a rule that flags {EffectBinder.Flags(bound)}")),
                NosfyGrammar.FixTargetKind.Site or NosfyGrammar.FixTargetKind.SiteType when !references =>
                    Fail<string>(Error(span, $"'on site' and 'on site type' are for a rule that flags references, and this rule flags {EffectBinder.Flags(bound)}; leave the target out to change the flagged declaration")),
                NosfyGrammar.FixTargetKind.SiteType => Bound<string>.Of("SiteType"),
                NosfyGrammar.FixTargetKind.Site => Bound<string>.Of("Site"),
                null when references => Bound<string>.Of("Site"),
                _ => Bound<string>.Of("Declaration"),
            };
        }

        /// <summary>
        /// `substitute T` replaces the flagged reference with the template's C#: a call with its
        /// arguments, a member access with its receiver, or a name. Each `$todo` becomes a TODO
        /// marker comment. Placeholders such as `{name}` aren't built yet.
        /// </summary>
        /// <param name="span">The action's line, for errors about the action as a whole.</param>
        private Bound<BoundFixAction> BindSubstitute(Token template, TextSpan span, Bound<BoundEffect> effect)
        {
            if (effect.TryGet(out var flagged))
            {
                switch (flagged)
                {
                    case BoundForbidAttribute or BoundForbidModifier:
                        return Fail<BoundFixAction>(Error(span, $"'substitute' replaces a flagged reference or renames a flagged declaration, and this rule flags {EffectBinder.Flags(flagged)}"));
                    case BoundForbidConversion:
                        return Fail<BoundFixAction>(NotSupported(span, "'substitute' for a rule that flags conversions"));
                    case var bound when bound.Value is not BoundForbidUse:
                        return BindRename(template, bound);
                }
            }

            return Templates.Expand(template).SelectMany(code =>
            {
                var (text, map) = code.Trimmed();
                if (text.Length == 0)
                {
                    return Fail<BoundFixAction>(Error(template.Span, "A 'substitute' template is a C# expression once its $todo markers are written, and this one is empty"));
                }

                // Roslyn puts "Unexpected token" for text after the expression on the whole expression;
                // the C# compiler would point at the text after it.
                var expression = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(text);
                var skipped = expression.GetTrailingTrivia().FirstOrDefault(t => Microsoft.CodeAnalysis.CSharpExtensions.IsKind(t, Microsoft.CodeAnalysis.CSharp.SyntaxKind.SkippedTokensTrivia));
                var errors = expression.GetDiagnostics().Select(d =>
                    (d.Id, Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
                     Span: d.Id == "CS1073" && skipped.Span.Length > 0 ? skipped.Span : d.Location.SourceSpan,
                     d.Severity));
                if (CSharpProblems(template, errors, expression, 0, text.Length, map) is { Count: > 0 } problems)
                {
                    return Fail<BoundFixAction>(problems);
                }

                return effect.HasValue
                    ? Bound<BoundFixAction>.Of(new BoundSubstituteFix(TemplateBinder.ToFormat(text)))
                    : Bound<BoundFixAction>.Failed;
            });
        }

        /// <summary>
        /// `substitute T` on a rule that flags declarations, by what they lack or by their names,
        /// renames the declaration across the solution: T is the new name, with {name} for the
        /// current one.
        /// </summary>
        private Bound<BoundFixAction> BindRename(Token template, BoundEffect effect) =>
            Templates.Expand(template).SelectMany(code =>
            {
                var (text, _) = code.Trimmed();
                var problem = code.HasTodo
                    ? "a name has no room for a $todo"
                    : !Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(text.Replace(TemplateBinder.NameStandIn, "Name"))
                      || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(text) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
                        ? "this one isn't a C# name"
                        : null;
                return problem != null
                    ? Fail<BoundFixAction>(Error(template.Span, $"'substitute' on a rule that flags {EffectBinder.Flags(effect)} renames the declaration, so its template is the new name, as in \"{{name}}Async\"; {problem}"))
                    : Bound<BoundFixAction>.Of(new BoundRenameFix(TemplateBinder.ToFormat(text)));
            });

        /// <summary>`custom Name` as a fix action binds to a static method on the analyzer's partial class.</summary>
        private Bound<BoundFixAction> BindCustomFix(Token method)
        {
            var name = method.Text;
            var signature = $"static Task<Document> {name}(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)";
            if (Session.Customs == null)
            {
                return Bound<BoundFixAction>.Of(new BoundCustomFix(name));
            }

            var overloads = Session.Customs.Find(Session.AnalyzerType, name);
            return overloads.IsEmpty ? Fail<BoundFixAction>(Error(method.Span, $"'custom {name}' calls a static method {name} on the partial class {Session.AnalyzerType}, and it has none; add '{signature}'"))
                : !overloads.Any(o => o.Form == CustomForm.Fix) ? Fail<BoundFixAction>(Error(method.Span, $"A fix's 'custom {name}' can't call {overloads[0].Signature}; it calls '{signature}'"))
                : Bound<BoundFixAction>.Of(new BoundCustomFix(name));
        }
    }
}
