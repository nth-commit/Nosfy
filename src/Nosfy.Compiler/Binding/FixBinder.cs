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
                                ? MessageBinder.ResolveVariables(bound.Title, fixTitle, titled, "fix title", owner, bound.Action.Value is BoundDerivedFix).Select(title => new BoundFix(title, bound.Action))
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
                    case BoundForbidAttribute or BoundForbidModifier or BoundRequireModifier or BoundRequireAttribute or BoundRequireName or BoundRequireFile or BoundForbidNameof:
                    case BoundForbidName { Name: var shape } when !shape.Prefixes.IsEmpty || !shape.Suffixes.IsEmpty:
                        return Bound<BoundFixAction>.Of(new BoundDerivedFix(bound));
                    case BoundForbidFile:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid file' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundForbidBase:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid base' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundForbidMultiple:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid multiple' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundCounterpart { Require: var required }:
                        return Fail<BoundFixAction>(Error(title.Span, $"A '{(required ? "require" : "forbid")} counterpart' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundForbidValue:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid value' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundForbidStringContent:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid string_content' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundForbidConversion:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid conversion' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundDeclaredType { Returns: var returns, Require: var required }:
                        return Fail<BoundFixAction>(Error(title.Span, $"A '{(required ? "require" : "forbid")} {(returns ? "return" : "type")}' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundRequireRelation:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'require base' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    case BoundForbidName:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid name=', 'forbid name_case=' or 'forbid name_word=' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
                    default:
                        return Fail<BoundFixAction>(Error(title.Span, "A 'forbid reference' rule has no fix of its own; write the fix's actions on lines under 'fix'"));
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
                case NosfyGrammar.CustomFixActionFixActionSyntax custom:
                    return custom.Identifier is { } method ? BindCustomFix(method.Token) : failed;
                case NosfyGrammar.SubstituteFixActionFixActionSyntax substitute:
                    return TemplateToken(substitute.Template) is { } template ? BindSubstitute(template, action.Node.Span, effect) : failed;
                case NosfyGrammar.AddCodeFixActionFixActionSyntax addCode:
                    return addCode.Template?.Choice switch
                    {
                        NosfyGrammar.StringToken text => Fail<BoundFixAction>(Error(text.Token.Span, $"'add' takes the C# it inserts between backticks, as in 'add `[{(text.Text.Length > 0 ? text.Text : "System.Serializable")}]`'")),
                        _ when TemplateToken(addCode.Template) is { } addTemplate => BindAddAttribute(addTemplate, addCode.FixPlace, action.Node.Span, effect),
                        _ => failed,
                    };
                case NosfyGrammar.RemoveAttributeFixActionFixActionSyntax removeAttribute:
                    return removeAttribute.SymbolTest is { } removedAttribute
                        ? from attribute in References.BindOneAttribute(removedAttribute, "'remove attribute='", "write a 'remove' line for each")
                          from place in BindPlace(removeAttribute.FixPlace, effect, action.Node.Span, $"remove attribute={removedAttribute}")
                          select (BoundFixAction)new BoundRemoveAttributeFix(attribute, place)
                        : failed;
                case NosfyGrammar.AddModifierFixActionFixActionSyntax addModifier:
                    return ModifierText(action) is { } added
                        ? BindPlace(addModifier.FixPlace, effect, action.Node.Span, $"add {EffectBinder.Written(addModifier.Modifier!.Node)}").Select(place => (BoundFixAction)new BoundModifierFix(added, Add: true, place))
                        : failed;
                case NosfyGrammar.RemoveModifierFixActionFixActionSyntax removeModifier:
                    return ModifierText(action) is { } removed
                        ? BindPlace(removeModifier.FixPlace, effect, action.Node.Span, $"remove {EffectBinder.Written(removeModifier.Modifier!.Node)}").Select(place => (BoundFixAction)new BoundModifierFix(removed, Add: false, place))
                        : failed;
                default:
                    return failed;
            }
        }

        /// <summary>The inline code or code block of a template; null when the parser found neither.</summary>
        private static Token? TemplateToken(NosfyGrammar.TemplateSyntax? template) => template?.Choice switch
        {
            NosfyGrammar.StringToken text => text.Token,
            NosfyGrammar.InlineCodeToken code => code.Token,
            NosfyGrammar.CodeBlockToken code => code.Token,
            _ => null,
        };

        /// <summary>The modifier keyword of an 'add' or 'remove' action, as written.</summary>
        private static string? ModifierText(NosfyGrammar.FixActionSyntax action) =>
            action.Node.First(NosfyGrammar.Kind.Modifier) is { } modifier && (modifier.First(NosfyGrammar.Kind.ModifierKeyword) ?? modifier.First(NosfyGrammar.Kind.Access)) is { } value ? value.Words() : null;

        /// <summary>
        /// `add` with C# adds the attributes its brackets hold, one or several separated by commas.
        /// Where a rule flags references it goes on the member around the reference (`to member`,
        /// the default) or its type (`to type`); otherwise on the flagged declaration.
        /// </summary>
        private Bound<BoundFixAction> BindAddAttribute(Token template, NosfyGrammar.FixPlaceSyntax? target, TextSpan span, Bound<BoundEffect> effect) =>
            Templates.Expand(template).SelectMany(code => BindAddAttribute(template, code, target, span, effect));

        private Bound<BoundFixAction> BindAddAttribute(Token template, TemplateBinder.TemplateCode code, NosfyGrammar.FixPlaceSyntax? target, TextSpan span, Bound<BoundEffect> effect)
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
                        return Fail<BoundFixAction>(Error(Templates.TemplatePlace(template, token.Span, 0, text.Length, map), "'add' takes C# attributes in one pair of brackets, separated by commas, as in 'add `[global::System.Obsolete]`'"));
                }
            }

            var attributes = bracketed
                ? text.Substring(tokens[0].Span.End, tokens[tokens.Count - 1].SpanStart - tokens[0].Span.End).Trim()
                : text;
            if (attributes.Length == 0)
            {
                return Fail<BoundFixAction>(Error(template.Span, "'add' takes C# attributes in one pair of brackets, separated by commas, as in 'add `[global::System.Obsolete]`'"));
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

            return BindPlace(target, effect, span, $"add `{text}`").Select(place => (BoundFixAction)new BoundAddAttributeFix(TemplateBinder.ToFormat(attributes), place));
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
        /// The declaration an action changes, as a FixPlace member's name: the flagged
        /// declaration, where the rule flags declarations, or around a flagged reference or
        /// conversion, the member (`to member` or `from member`, the default) or its type
        /// (`to type` or `from type`). A failed effect fails it, with no error of its own.
        /// </summary>
        /// <param name="target">The action's place; null without one.</param>
        private static Bound<string> BindPlace(NosfyGrammar.FixPlaceSyntax? target, Bound<BoundEffect> effect, TextSpan span, string action)
        {
            if (!effect.TryGet(out var bound))
            {
                return Bound<string>.Failed;
            }

            // A conversion and a nameof, like a reference, are in a member's code.
            var references = bound.Value is BoundForbidUse or BoundForbidConversion or BoundForbidNameof;
            var words = target?.Node.Words();
            var type = words != null && words.EndsWith("type", StringComparison.Ordinal);
            return (target, references) switch
            {
                (null, true) => Bound<string>.Of("Site"),
                (null, false) => Bound<string>.Of("Declaration"),
                (_, false) => Fail<string>(Error(target.Node.Span, $"'{words}' says where '{action}' acts around a flagged reference or conversion, and this rule flags {EffectBinder.Flags(bound)}; leave it out to change the flagged declaration")),
                _ when (action.StartsWith("add", StringComparison.Ordinal) ? "to" : "from") is var expected && !words!.StartsWith(expected, StringComparison.Ordinal) =>
                    Fail<string>(Error(target.Node.Span, $"Write '{expected} {(type ? "type" : "member")}' after '{action.Split(' ')[0]}'")),
                _ => Bound<string>.Of(type ? "SiteType" : "Site"),
            };
        }

        /// <summary>
        /// `substitute T` does what fits the rule. On a rule that flags references it replaces the
        /// flagged reference with the template's C#: a call with its arguments, a member access with
        /// its receiver, or a name; on a rule that flags `nameof`, the whole `nameof`. Each `$todo` becomes a TODO marker comment. On a rule that flags
        /// declarations by name, file or relation it renames the declaration.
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
                        return Fail<BoundFixAction>(NotSupported(span, "'substitute' for a rule that flags conversions", "write the change in C#, as a 'custom' fix"));
                    case BoundForbidStringContent:
                        return Fail<BoundFixAction>(NotSupported(span, "'substitute' for a rule that flags lines of string content", "write the change in C#, as a 'custom' fix"));
                    case var bound when bound.Value is not (BoundForbidUse or BoundForbidNameof):
                        return BindRename(template, effect);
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
        /// `substitute "T"` on a rule that flags declarations renames the declaration across the
        /// solution: T is the new name, with {name} for the current one.
        /// </summary>
        private Bound<BoundFixAction> BindRename(Token template, Bound<BoundEffect> effect)
        {
            return Templates.Expand(template).SelectMany(code =>
            {
                var (text, _) = code.Trimmed();
                var problem = code.HasTodo
                    ? "a name has no room for a $todo"
                    : text.Contains("__rules_symbol__") || text.Contains("__rules_member__")
                        ? "a new name holds only {name}"
                    : !Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(text.Replace(TemplateBinder.NameStandIn, "Name"))
                      || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(text) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
                        ? "this one isn't a C# name"
                        : null;
                return problem != null
                    ? Fail<BoundFixAction>(Error(template.Span, $"On a rule that flags declarations, 'substitute' gives the new name, as in \"{{name}}Async\"; {problem}"))
                    : effect.HasValue ? Bound<BoundFixAction>.Of(new BoundRenameFix(TemplateBinder.ToFormat(text))) : Bound<BoundFixAction>.Failed;
            });
        }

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
