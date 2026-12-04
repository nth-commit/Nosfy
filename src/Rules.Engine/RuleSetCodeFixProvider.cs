using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Rules.Engine
{
    /// <summary>
    /// Base class of every generated code fix provider. The generated subclass sits beside the
    /// rule set's analyzer, in the same assembly, and passes its fixes to the constructor. The
    /// analyzer never touches these types, so the compiler can load it without the Workspaces
    /// assembly.
    /// </summary>
    public abstract class RuleSetCodeFixProvider : CodeFixProvider
    {
        private readonly ImmutableArray<RuleFix> _fixes;

        protected RuleSetCodeFixProvider(params RuleFix[] fixes)
        {
            _fixes = fixes.ToImmutableArray();
            FixableDiagnosticIds = _fixes.Select(f => f.RuleId).Distinct().ToImmutableArray();
        }

        public sealed override ImmutableArray<string> FixableDiagnosticIds { get; }

        public sealed override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

        /// <summary>Offers the fixes of the case that reported each diagnostic.</summary>
        public sealed override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            foreach (var diagnostic in context.Diagnostics)
            {
                var caseNumber = DiagnosticArguments.Case(diagnostic);
                foreach (var fix in _fixes.Where(f => f.RuleId == diagnostic.Id && f.Case == caseNumber))
                {
                    var document = context.Document;
                    context.RegisterCodeFix(
                        CodeAction.Create(
                            DiagnosticArguments.Format(fix.Title, diagnostic),
                            cancellationToken => fix.Action.ApplyAsync(document, diagnostic, cancellationToken),
                            fix.EquivalenceKey),
                        diagnostic);
                }
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>One `fix` of a rule or case: one code action.</summary>
    public sealed class RuleFix
    {
        /// <param name="caseNumber">The case the fix belongs to, from 1; a rule without cases has one.</param>
        /// <param name="fixNumber">The fix's place among its case's fixes, from 1.</param>
        /// <param name="title">The code action's title, with message placeholders numbered as in the message.</param>
        public RuleFix(string ruleId, int caseNumber, int fixNumber, string title, FixAction action)
        {
            RuleId = ruleId;
            Case = caseNumber;
            Number = fixNumber;
            Title = title;
            Action = action;
        }

        public string RuleId { get; }

        public int Case { get; }

        public int Number { get; }

        public string Title { get; }

        public FixAction Action { get; }

        /// <summary>Tells this fix apart from the rule's others, for fix-all and for the example runner.</summary>
        public string EquivalenceKey => KeyFor(RuleId, Case, Number);

        public static string KeyFor(string ruleId, int caseNumber, int fixNumber) => $"{ruleId}.{caseNumber}.{fixNumber}";
    }

    /// <summary>What a fix does to the document holding a diagnostic. Mirrors FixAction in grammar/rules.ebnf.</summary>
    public abstract class FixAction
    {
        public abstract Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken);
    }

    /// <summary>
    /// The fix derived from `forbid attribute A`: removes the flagged attribute, and its brackets
    /// when it is the only attribute in them.
    /// </summary>
    public sealed class RemoveAttributeFix : FixAction
    {
        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var attribute = root?.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true).FirstAncestorOrSelf<AttributeSyntax>();
            if (root == null || attribute?.Parent is not AttributeListSyntax list)
            {
                return document;
            }

            return document.WithSyntaxRoot(list.Attributes.Count > 1
                ? root.RemoveNode(attribute, SyntaxRemoveOptions.KeepNoTrivia)!
                : RemoveList(root, list));
        }

        /// <summary>
        /// Removes brackets and their attribute. The text before them, such as a comment or blank
        /// line, moves to the next token. When the brackets end their line, the next line keeps
        /// its indentation; otherwise the next token takes the brackets' place on the line.
        /// </summary>
        private static SyntaxNode RemoveList(SyntaxNode root, AttributeListSyntax list)
        {
            var next = list.GetLastToken().GetNextToken();
            var before = list.GetLeadingTrivia();
            var endsLine = list.GetTrailingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
            var leading = endsLine
                ? TrimEnd(before).AddRange(next.LeadingTrivia)
                : before.AddRange(TrimStart(next.LeadingTrivia));

            var replaced = root.ReplaceToken(next, next.WithLeadingTrivia(leading));
            var moved = (AttributeListSyntax)replaced.FindNode(list.Span);
            return replaced.RemoveNode(moved, SyntaxRemoveOptions.KeepNoTrivia)!;
        }

        private static SyntaxTriviaList TrimEnd(SyntaxTriviaList trivia)
        {
            var count = trivia.Count;
            while (count > 0 && trivia[count - 1].IsKind(SyntaxKind.WhitespaceTrivia))
            {
                count--;
            }

            return SyntaxFactory.TriviaList(trivia.Take(count));
        }

        private static SyntaxTriviaList TrimStart(SyntaxTriviaList trivia) =>
            SyntaxFactory.TriviaList(trivia.SkipWhile(t => t.IsKind(SyntaxKind.WhitespaceTrivia)));
    }

    /// <summary>
    /// `custom Name`: a static method in the rules project,
    /// <c>static Task&lt;Document&gt; Name(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)</c>.
    /// </summary>
    public sealed class CustomFix : FixAction
    {
        private readonly Func<Document, Diagnostic, CancellationToken, Task<Document>> _method;

        public CustomFix(Func<Document, Diagnostic, CancellationToken, Task<Document>> method) => _method = method;

        public override Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken) =>
            _method(document, diagnostic, cancellationToken);
    }
}
