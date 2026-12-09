using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;
using static Nosfy.Compiler.Language.TreeReading;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds a file's rules: their settings, their cases, and the order of the lines in each
    /// rule and case. A case's or rule's effect and fixes bind in <see cref="EffectBinder"/> and
    /// <see cref="FixBinder"/>.
    /// </summary>
    internal sealed class RuleBinder : SectionBinder
    {
        /// <summary>The form of a rule ID: upper-case letters and digits, ending in a digit.</summary>
        private static readonly Regex RuleIdPattern = new Regex("^[A-Z][A-Z0-9]*[0-9]$");

        public RuleBinder(BindSession session)
            : base(session)
        {
        }

        /// <summary>Binds a rule, and checks its ID. No value when the rule has errors.</summary>
        public Bound<BoundRule> Bind(NosfyGrammar.RuleSyntax rule)
        {
            var id = RuleId(rule);
            return BindRule(rule, id, Session.AnalyzerType).After(CheckRuleId(rule, id) is { } problem ? new[] { problem } : Array.Empty<Problem>());
        }

        /// <summary>A rule's ID, or a missing one after 'rule' when the parser found none; the parser reported that.</summary>
        public static Token RuleId(NosfyGrammar.RuleSyntax rule) =>
            rule.Identifier?.Token ?? new Token(TokenKind.Identifier, "", new Span(FirstToken(rule.Node).Span.End, 0));

        /// <summary>Whether an ID has a rule ID's form.</summary>
        public static bool IsRuleId(string id) => RuleIdPattern.IsMatch(id);

        /// <summary>
        /// A rule ID's form, and that no rule before it has it. A missing ID was reported by the
        /// parser.
        /// </summary>
        private Problem? CheckRuleId(NosfyGrammar.RuleSyntax rule, Token id) =>
            id.Text.Length > 0 && !IsRuleId(id.Text) ? Error(id.Span, $"Rule ID '{id.Text}' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)")
            : id.Text.Length > 0 && Session.Facts.FirstRuleWithId.TryGetValue(id.Text, out var first) && first != rule.Node ? Error(id.Span, $"Rule ID '{id.Text}' is already used in this rule set")
            : null;

        /// <summary>A rule's or case's body, as its lines are read: an effect, its examples, its fixes.</summary>
        private sealed class Body
        {
            /// <param name="owner">"rule" or "case", for messages.</param>
            public Body(string owner) => Owner = owner;

            /// <summary>"rule" or "case", for messages.</summary>
            public string Owner { get; }

            /// <summary>Whether a line of the body has been read.</summary>
            public bool Started { get; set; }

            /// <summary>The Effect line, or the Error line of an effect that didn't parse.</summary>
            public Node? Effect { get; set; }

            public List<NosfyGrammar.ExampleSyntax> Examples { get; } = new List<NosfyGrammar.ExampleSyntax>();

            /// <summary>The fixes whose first line parsed.</summary>
            public List<NosfyGrammar.FixSyntax> Fixes { get; } = new List<NosfyGrammar.FixSyntax>();
        }

        /// <param name="Message">The string of the case's `message`, which replaces the rule's.</param>
        private sealed record Case(Token Keyword, Token? Message, Body Body);

        /// <summary>
        /// Reads a rule's lines in the order they stand, finds a line out of the grammar's order,
        /// and binds the rule. The parser keeps a line out of order as a Misplaced node and leaves
        /// it to this (<c>NosfyGrammar.ReportMisplaced</c>). A line that didn't parse has the
        /// parser's error, and no other.
        /// </summary>
        // Rule ::= 'rule' Identifier String INDENT ( Setting NEWLINE )* ( RuleBody | RuleCase ( NEWLINE RuleCase )+ ) DEDENT
        private Bound<BoundRule> BindRule(NosfyGrammar.RuleSyntax rule, Token id, string defaultCategory)
        {
            var droppedAt = DroppedAtErrorsIn(rule.Node);

            // The lines' own problems, in the order the lines stand.
            var lines = new List<Problem>();
            var settings = new List<NosfyGrammar.SettingSyntax>();
            var body = new Body("rule");
            var ruleCases = new List<Case>();

            // A 'case' line makes the rule one with cases, whether or not it parsed.
            var withCases = false;
            foreach (var line in BlockLines(rule.Node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var broken = ReportedByParser(inner, misplaced, Kind.Rule);
                var lineFailed = inner.Kind == Kind.Error || Failed(line);
                if (IsSetting(first))
                {
                    if (inner.Kind == Kind.Setting)
                    {
                        settings.Add(new NosfyGrammar.SettingSyntax(inner));
                        if ((body.Started || withCases) && !lineFailed)
                        {
                            lines.Add(SyntaxError(first.Span, withCases ? "Settings come before the cases" : "Settings come before the effect"));
                        }
                    }
                }
                else if (first.IsKeyword("case"))
                {
                    if (body.Started)
                    {
                        if (!broken)
                        {
                            lines.Add(SyntaxError(first.Span, "A rule has one effect or two or more cases, not both"));
                        }
                    }
                    else
                    {
                        withCases = true;
                        if (inner.Kind == Kind.RuleCase)
                        {
                            var (ruleCase, caseProblems) = ReadCase(inner);
                            ruleCases.Add(ruleCase);
                            lines.AddRange(caseProblems);
                        }
                    }
                }
                else if (withCases && StartsBodyLine(first))
                {
                    if (!broken)
                    {
                        lines.Add(SyntaxError(first.Span, "In a rule with cases, effects, fixes and examples go inside a case"));
                    }
                }
                else if (StartsBodyLine(first))
                {
                    lines.AddRange(BodyLine(body, inner, lineFailed));
                }
            }

            var failed = HeaderError(rule.Node) != null || lines.HasSyntaxErrors() || Failed(rule.Node);
            var lacks = new[]
            {
                ruleCases.Count == 1 && !failed ? SyntaxError(ruleCases[0].Keyword.Span, "A rule with cases needs two or more; move this case's lines into the rule") : null,
                ruleCases.Count == 0 && body.Effect == null && !failed ? SyntaxError(id.Span, $"Rule {id.Text} has no effect; add a 'forbid', 'require' or 'restrict' line") : null,
            };

            // A setting counts the first time; each later one is an error.
            var firstSettings = settings
                .GroupBy(SettingKeyword)
                .Select(same => same.First())
                .ToList();
            var settingErrors = settings
                .Except(firstSettings)
                .Select(setting => Error(setting.Node.Span, $"'{SettingKeyword(setting)}' is set more than once"));
            var severity = firstSettings.Select(s => s.Choice?.Value).OfType<NosfyGrammar.SeveritySettingSyntax>().Select(s => (NosfyGrammar.Severity?)s.Severity).FirstOrDefault();
            var category = firstSettings.Select(s => s.Choice?.Value).OfType<NosfyGrammar.CategorySettingSyntax>().Select(c => c.String?.Text).FirstOrDefault();
            var messageText = firstSettings.Select(s => s.Choice?.Value).OfType<NosfyGrammar.MessageSettingSyntax>().Select(m => m.String?.Token).FirstOrDefault();
            var because = firstSettings.Select(s => s.Choice?.Value).OfType<NosfyGrammar.BecauseSettingSyntax>().Select(b => b.String?.Text).FirstOrDefault();
            var help = firstSettings.Select(s => s.Choice?.Value).OfType<NosfyGrammar.HelpSettingSyntax>().Select(h => h.String?.Text).FirstOrDefault();

            var title = rule.String?.Text ?? "";
            var message = messageText is { } text
                ? MessageBinder.BindMessage(text)
                : Bound<string>.Of(MessageBinder.EscapeFormat(title));
            var cases = ruleCases.Count == 0
                ? BindOnlyBody(body, message, messageText)
                : BindCases(ruleCases, message, messageText);

            return message
                .Zip(cases, (_, boundCases) => new BoundRule(
                    id.Text,
                    title,
                    severity switch
                    {
                        NosfyGrammar.Severity.Error => "Error",
                        NosfyGrammar.Severity.Info => "Info",
                        NosfyGrammar.Severity.Hidden => "Hidden",
                        _ => "Warning",
                    },
                    category ?? defaultCategory,
                    because,
                    help,
                    boundCases))
                .After(droppedAt.Concat(lines).Concat(lacks.OfType<Problem>()).Concat(settingErrors).ToList());
        }

        /// <summary>A setting's keyword, as in "severity".</summary>
        private static string SettingKeyword(NosfyGrammar.SettingSyntax setting) =>
            setting.Node.Children[0] is NosfyGrammar.Leaf leaf ? leaf.Token.Text : "";

        // RuleCase ::= 'case' INDENT ( 'message' String NEWLINE )? RuleBody DEDENT
        /// <summary>Reads a case's lines in the order they stand, and finds a line out of that order.</summary>
        private static (Case Case, IReadOnlyList<Problem> Problems) ReadCase(Node node)
        {
            var problems = new List<Problem>();
            var keyword = FirstToken(node);
            var body = new Body("case");

            // The message the grammar allows is part of the case's node.
            var message = new NosfyGrammar.RuleCaseSyntax(node).String?.Token;
            var brokenMessage = BrokenMessage(node);
            foreach (var line in BlockLines(node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (line == brokenMessage || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var broken = ReportedByParser(inner, misplaced, Kind.RuleCase);
                var lineFailed = inner.Kind == Kind.Error || Failed(line);
                if (IsSetting(first) && first.Text != "message")
                {
                    if (!broken)
                    {
                        problems.Add(SyntaxError(first.Span, $"A case may set only 'message'; '{first.Text}' belongs to the rule"));
                    }
                }
                else if (IsSetting(first))
                {
                    if (inner.Kind == Kind.Setting)
                    {
                        var again = message != null || body.Started;
                        message ??= inner.Find("String")?.Token;
                        if (again && !lineFailed)
                        {
                            problems.Add(SyntaxError(first.Span, "A case's 'message' comes once, before its effect"));
                        }
                    }
                }
                else if (StartsBodyLine(first))
                {
                    problems.AddRange(BodyLine(body, inner, lineFailed));
                }
            }

            if (body.Effect == null && !problems.HasSyntaxErrors() && !Failed(node))
            {
                problems.Add(SyntaxError(keyword.Span, "This case has no effect; add a 'forbid', 'require' or 'restrict' line"));
            }

            return (new Case(keyword, message, body), problems);
        }

        // RuleBody ::= Effect ( NEWLINE Example )* ( NEWLINE Fix )*
        /// <summary>Reads one line of a body, in the order the lines stand. A line out of order is an error, and kept.</summary>
        private static IReadOnlyList<Problem> BodyLine(Body body, Node line, bool lineFailed)
        {
            switch (line.Kind)
            {
                case Kind.Effect:
                case Kind.Error when FirstToken(line) is { Kind: TokenKind.Keyword, Text: "forbid" or "require" or "restrict" }:
                    body.Started = true;
                    if (body.Effect == null)
                    {
                        body.Effect = line;
                    }
                    else if (!lineFailed)
                    {
                        return new[]
                        {
                            SyntaxError(FirstToken(line).Span, body.Owner == "rule"
                                ? "A rule has one effect; for several checks under one ID, use 'case' blocks"
                                : "A case has one effect"),
                        };
                    }

                    break;
                case Kind.Fix:
                    var misplacedFix = body.Effect == null;
                    body.Started = true;
                    if (HeaderError(line) != null)
                    {
                        // The fix's first line didn't parse; it is only its error.
                        break;
                    }

                    body.Fixes.Add(new NosfyGrammar.FixSyntax(line));
                    var order = misplacedFix && !lineFailed
                        ? new[] { SyntaxError(FirstToken(line).Span, "Fixes come after the effect and its examples") }
                        : Array.Empty<Problem>();
                    return order.Concat(FixLineOrder(line)).ToList();
                case Kind.Example:
                    body.Started = true;
                    var afterFix = body.Fixes.Count > 0;
                    body.Examples.Add(new NosfyGrammar.ExampleSyntax(line));
                    if (body.Effect == null && !lineFailed)
                    {
                        return new[] { SyntaxError(FirstToken(line).Span, "Examples come after the effect") };
                    }

                    if (afterFix && !lineFailed)
                    {
                        return new[] { SyntaxError(FirstToken(line).Span, $"A {body.Owner}'s examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block") };
                    }

                    break;
                case Kind.Error:
                    body.Started = true;
                    break;
            }

            return Array.Empty<Problem>();
        }

        // FixBody ::= INDENT FixAction ( NEWLINE FixAction )* ( NEWLINE FixExample )* DEDENT
        //           | INDENT FixExample ( NEWLINE FixExample )* DEDENT
        /// <summary>Each of a fix's actions after its examples, which the parser read out of order.</summary>
        private static IEnumerable<Problem> FixLineOrder(Node fix)
        {
            var inners = FixLines(fix).Select(line => Unwrap(line).Node).ToList();
            return inners
                .Select((inner, i) => (Inner: inner, ExamplesBefore: inners.Take(i).Count(before => before.Kind == Kind.FixExample)))
                .Where(line => line.Inner.Kind == Kind.FixAction && line.ExamplesBefore > 0)
                .Select(line => SyntaxError(FirstToken(line.Inner).Span, "A fix's actions come before its examples"));
        }

        /// <summary>
        /// Whether the parser reported a line: one it couldn't read, or one it read as a line of
        /// the grammar that doesn't belong in a rule or case. Such a line has that error, and no
        /// message about its order.
        /// </summary>
        private static bool ReportedByParser(Node line, Node? misplaced, Kind within) =>
            line.Kind == Kind.Error || (misplaced != null && !NosfyGrammar.IsRuleLine(within, line.Kind));

        /// <summary>A rule without cases: its body is its one case, with the rule's message.</summary>
        /// <param name="message">The rule's message format; its problems are the rule's.</param>
        /// <param name="messageText">The rule's `message`; null when it has none.</param>
        private Bound<ImmutableArray<BoundCase>> BindOnlyBody(Body body, Bound<string> message, Token? messageText)
        {
            var (effect, fixes) = BindBody(body);
            var parts = effect.Zip(fixes, (e, f) => (Effect: e, Fixes: f));
            return parts
                .SelectMany(bound => message.TryGet(out var format)
                    ? MessageBinder.ResolveVariables(format, messageText, bound.Effect, "message", "rule").Select(resolved => ImmutableArray.Create(new BoundCase(resolved, bound.Effect, bound.Fixes)))
                    : Bound<ImmutableArray<BoundCase>>.Failed)
                .Unless(parts.TryGet(out var bound) && message.HasValue && MessageBinder.CheckExpected(messageText, bound.Effect, "message", "rule") is { } expected
                    ? new[] { expected }
                    : Array.Empty<Problem>());
        }

        /// <summary>
        /// Each case is a check of its own, with its own message or the rule's. Of the cases that
        /// flag one kind of occurrence, the first that matches an occurrence reports it. Cases of
        /// different kinds flag different occurrences, so they report independently.
        /// </summary>
        /// <param name="ruleMessage">The rule's message format; its problems are the rule's.</param>
        /// <param name="ruleMessageText">The rule's `message`; null when it has none.</param>
        private Bound<ImmutableArray<BoundCase>> BindCases(List<Case> cases, Bound<string> ruleMessage, Token? ruleMessageText)
        {
            var ruleFormat = ruleMessage.TryGet(out var format) ? Bound<string>.Of(format) : Bound<string>.Failed;
            var bound = cases
                .Select(@case => (Case: @case, Message: @case.Message is { } caseMessage ? MessageBinder.BindMessage(caseMessage) : ruleFormat, Body: BindBody(@case.Body)))
                .ToList();
            return Bound.All(bound, b =>
                {
                    var parts = b.Message.Zip(b.Body.Effect.Zip(b.Body.Fixes, (e, f) => (Effect: e, Fixes: f)), (m, body) => new BoundCase(m, body.Effect, body.Fixes))
                        .SelectMany(c => MessageBinder.ResolveVariables(c.MessageFormat, b.Case.Message ?? ruleMessageText, c.Effect, "message", "case").Select(resolved => c with { MessageFormat = resolved }));
                    var expected = parts.TryGet(out var boundCase) ? MessageBinder.CheckExpected(b.Case.Message ?? ruleMessageText, boundCase.Effect, "message", "case") : null;
                    return parts.Unless(expected is { } problem ? new[] { problem } : Array.Empty<Problem>());
                })
                .Select(all => all.ToImmutableArray());
        }

        /// <summary>A body's effect, and its fixes, which fail when a fix refers to an example the body hasn't.</summary>
        private (Bound<BoundEffect> Effect, Bound<ImmutableArray<BoundFix>> Fixes) BindBody(Body body)
        {
            // An effect that is missing, or didn't parse, has its error already.
            var effect = body.Effect is { Kind: Kind.Effect } node && new NosfyGrammar.EffectSyntax(node) is var syntax
                ? Effects.BindEffect(FirstToken(node), syntax.Body?.ConditionLines ?? Array.Empty<NosfyGrammar.BlockLine>())
                : Bound<BoundEffect>.Failed;
            var fixes = Fixes.BindFixes(body.Fixes, body.Owner, effect);
            return (effect, fixes.Unless(ExampleReferenceErrors(body)));
        }

        /// <summary>
        /// Each `example N` in a fix names one of the body's `example`s, counted from 1. Nonexamples
        /// aren't counted, since a fix needs code that raises the rule.
        /// </summary>
        private static IReadOnlyList<Problem> ExampleReferenceErrors(Body body)
        {
            var owner = body.Owner;
            var count = body.Examples.Count(e => e.Kind == NosfyGrammar.ExampleKind.Example);
            return body.Fixes
                .SelectMany(f => f.FixBody?.FixExamples ?? Array.Empty<NosfyGrammar.FixExampleSyntax>())
                .Select(e => e.Integer?.Token)
                .OfType<Token>()
                .Where(reference => !(int.TryParse(reference.Text, out var n) && n >= 1 && n <= count))
                .Select(reference => Error(reference.Span, count switch
                {
                    0 => $"This {owner} has no examples for 'example {reference.Text}' to refer to; give the fix's example a code block of its own",
                    1 => $"This {owner} has one example, so a fix refers to it as 'example 1'; nonexamples aren't counted",
                    _ => $"This {owner} has {count} examples, so 'example {reference.Text}' refers to none; a fix refers to them as 'example 1' to 'example {count}', counting the {owner}'s examples but not its nonexamples",
                }))
                .ToList();
        }

        /// <summary>
        /// Each dropped <c>at</c> in a rule's or case's effects, as their lines stand in the
        /// block. A line out of order or that didn't parse is read by its first token.
        /// </summary>
        private static IReadOnlyList<Problem> DroppedAtErrorsIn(Node block)
        {
            var brokenMessage = block.Kind == Kind.RuleCase ? BrokenMessage(block) : null;
            var problems = new List<Problem>();
            foreach (var line in BlockLines(block))
            {
                var (inner, _) = Unwrap(line);
                if (line == brokenMessage || FirstLeaf(line)?.Token is not { } first
                    || !(IsSetting(first) || (block.Kind == Kind.Rule && first.IsKeyword("case")) || StartsBodyLine(first)))
                {
                    continue;
                }

                switch (inner.Kind)
                {
                    case Kind.RuleCase:
                        problems.AddRange(DroppedAtErrorsIn(inner));
                        break;

                    // Effect ::= ( 'forbid' | 'require' | 'restrict' ) Body, and Body ::= Line Block? | Block
                    case Kind.Effect when inner.Nodes(Kind.Body).FirstOrDefault() is { } body:
                        var block2 = body.Nodes(Kind.Block).FirstOrDefault();
                        var broken = body.Children.OfType<Node>().Any(c => c.Kind == Kind.Error && (block2 == null || c.Span.Start < block2.Span.Start));
                        if (body.Nodes(Kind.Line).FirstOrDefault() is { } first2 && !broken && first2.ErrorAtEnd() == null)
                        {
                            problems.AddRange(ConditionBinder.DroppedAtErrors(first2));
                        }

                        foreach (var child in block2?.Children.OfType<Node>() ?? Enumerable.Empty<Node>())
                        {
                            problems.AddRange(ConditionBinder.DroppedAtErrors(child));
                        }

                        break;
                }
            }

            return problems;
        }
    }
}
