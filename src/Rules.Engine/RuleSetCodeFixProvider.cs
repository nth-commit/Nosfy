using System;
using System.Collections.Generic;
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

        public sealed override FixAllProvider GetFixAllProvider() => new FixAll(this);

        /// <summary>
        /// Offers the fixes of the case that reported each diagnostic: one code action for each of
        /// a fix's variants, such as each name a rename could give. A TODO marker's diagnostic
        /// shares its rule's ID, and gets none.
        /// </summary>
        public sealed override Task RegisterCodeFixesAsync(CodeFixContext context)
        {
            foreach (var diagnostic in context.Diagnostics.Where(d => !DiagnosticArguments.IsMarker(d)))
            {
                var caseNumber = DiagnosticArguments.Case(diagnostic);
                foreach (var fix in _fixes.Where(f => f.RuleId == diagnostic.Id && f.Case == caseNumber))
                {
                    var document = context.Document;
                    var index = 0;
                    foreach (var variant in fix.Action.Variants(diagnostic))
                    {
                        index++;
                        context.RegisterCodeFix(
                            CodeAction.Create(
                                DiagnosticArguments.Format(fix.Title, diagnostic, variant),
                                async cancellationToken => await MarkNewMarkersAsync(
                                    document.Project.Solution,
                                    await fix.Action.ApplyAsync(document, diagnostic, variant, cancellationToken).ConfigureAwait(false),
                                    fix.RuleId,
                                    cancellationToken).ConfigureAwait(false),
                                RuleFix.KeyFor(fix.EquivalenceKey, index)),
                            diagnostic);
                    }
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// The kind of Roslyn's internal NavigationAnnotation: the IDE puts the caret on the token
        /// that carries it once the code action is applied.
        /// </summary>
        private const string NavigationKind = "CodeAction_Navigation";

        /// <summary>
        /// When a fix leaves TODO markers for its rule, warns in the code action's preview how many,
        /// and puts the caret at the first: on the token after the marker comment, the code left
        /// to finish.
        /// </summary>
        private static async Task<Solution> MarkNewMarkersAsync(Solution before, Solution after, string ruleId, CancellationToken cancellationToken)
        {
            var added = new List<(DocumentId Document, SyntaxToken Token)>();
            foreach (var id in after.GetChanges(before).GetProjectChanges().SelectMany(p => p.GetChangedDocuments()))
            {
                var oldTree = before.GetDocument(id) is { } oldDocument ? await oldDocument.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false) : null;
                var newTree = after.GetDocument(id) is { } newDocument ? await newDocument.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false) : null;
                if (oldTree == null || newTree == null)
                {
                    continue;
                }

                var changed = NewSpans(newTree.GetChanges(oldTree));
                var root = await newTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
                added.AddRange(Markers.In(root)
                    .Where(m => m.RuleId == ruleId && changed.Any(c => c.IntersectsWith(m.Comment.Span) || c.Contains(m.Comment.Span)))
                    .Select(m => (id, CodeAfter(m.Comment))));
            }

            if (added.Count == 0)
            {
                return after;
            }

            var count = added.Count;
            var warning = WarningAnnotation.Create(count == 1 ? "Leaves 1 TODO marker to finish" : $"Leaves {count} TODO markers to finish");
            var (document, token) = added[0];
            var annotatedRoot = await after.GetDocument(document)!.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var annotated = token.WithAdditionalAnnotations(warning, new SyntaxAnnotation(NavigationKind));
            return after.WithDocumentSyntaxRoot(document, annotatedRoot!.ReplaceToken(token, annotated));
        }

        /// <summary>The token after a comment: the one it belongs to, or the next when it trails a token on its line.</summary>
        private static SyntaxToken CodeAfter(SyntaxTrivia comment) =>
            comment.Token.TrailingTrivia.Contains(comment) ? comment.Token.GetNextToken() : comment.Token;

        /// <summary>Where each change's new text lies in the changed text.</summary>
        private static List<Microsoft.CodeAnalysis.Text.TextSpan> NewSpans(IEnumerable<Microsoft.CodeAnalysis.Text.TextChange> changes)
        {
            var spans = new List<Microsoft.CodeAnalysis.Text.TextSpan>();
            var shift = 0;
            foreach (var change in changes.OrderBy(c => c.Span.Start))
            {
                var length = change.NewText?.Length ?? 0;
                spans.Add(new Microsoft.CodeAnalysis.Text.TextSpan(change.Span.Start + shift, length));
                shift += length - change.Span.Length;
            }

            return spans;
        }

        /// <summary>Roslyn's batch fixer, except for fixes that change more than one document's text, such as a rename.</summary>
        private sealed class FixAll : FixAllProvider
        {
            private readonly RuleSetCodeFixProvider _provider;

            public FixAll(RuleSetCodeFixProvider provider) => _provider = provider;

            public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() =>
                WellKnownFixAllProviders.BatchFixer.GetSupportedFixAllScopes();

            public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext)
            {
                var fix = _provider._fixes.FirstOrDefault(f => fixAllContext.CodeActionEquivalenceKey is { } key
                    && (key == f.EquivalenceKey || key.StartsWith(f.EquivalenceKey + "/", StringComparison.Ordinal)));
                return fix == null || !fix.Action.InFixAll
                    ? Task.FromResult<CodeAction?>(null)
                    : WellKnownFixAllProviders.BatchFixer.GetFixAsync(fixAllContext);
            }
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

        /// <summary>A variant's code action: the fix's own key for the first, then the key with "/2", "/3" and so on.</summary>
        public static string KeyFor(string fixKey, int variant) => variant <= 1 ? fixKey : $"{fixKey}/{variant}";
    }

    /// <summary>What a fix does to the document holding a diagnostic. Mirrors FixAction in grammar/rules.ebnf.</summary>
    public abstract class FixAction
    {
        /// <summary>
        /// The code actions the fix offers at a diagnostic, one per variant. A variant fills the
        /// title's {expected}, as with each name a rename could give; null keeps the diagnostic's.
        /// None means the fix doesn't apply there.
        /// </summary>
        public virtual IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            yield return null;
        }

        /// <summary>Whether fix-all may apply the fix: not when it changes other documents, as a rename does.</summary>
        public virtual bool InFixAll => true;

        /// <param name="variant">One of <see cref="Variants"/>.</param>
        public virtual async Task<Solution> ApplyAsync(Document document, Diagnostic diagnostic, string? variant, CancellationToken cancellationToken) =>
            (await ApplyAsync(document, diagnostic, cancellationToken).ConfigureAwait(false)).Project.Solution;

        /// <summary>A fix that changes only the diagnostic's document.</summary>
        public virtual Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken) =>
            Task.FromResult(document);
    }

    /// <summary>
    /// Removes attributes, and their brackets when no other attribute is left in them. The fix
    /// derived from `forbid attribute A` removes the flagged attribute; `remove attribute A`
    /// removes each A, or attribute derived from it, on a declaration.
    /// </summary>
    public sealed class RemoveAttributeFix : FixAction
    {
        private readonly string? _attribute;
        private readonly string[] _imports = Array.Empty<string>();
        private readonly FixPlace _place;

        /// <summary>The derived fix: removes the attribute the diagnostic is on.</summary>
        public RemoveAttributeFix()
        {
        }

        /// <summary>`remove attribute A`: removes each A on the declaration at <paramref name="place"/>.</summary>
        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.Attribute"/>.</param>
        public RemoveAttributeFix(string attribute, FixPlace place, params string[] imports)
        {
            _attribute = attribute;
            _place = place;
            _imports = imports;
        }

        /// <summary>
        /// `remove attribute A` is offered where the declaration has an attribute written with
        /// A's simple name, with or without "Attribute"; applying it checks the type.
        /// </summary>
        public override IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (_attribute == null)
            {
                yield return null;
                yield break;
            }

            if (diagnostic.Location.SourceTree?.GetRoot() is { } root
                && DeclarationSyntax.For(root, diagnostic, _place) is { } declaration
                && Written(declaration).Any(a => Spells(a, _attribute)))
            {
                yield return null;
            }
        }

        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null)
            {
                return document;
            }

            if (_attribute == null)
            {
                var flagged = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true).FirstAncestorOrSelf<AttributeSyntax>();
                return flagged == null ? document : document.WithSyntaxRoot(Remove(root, new[] { flagged }));
            }

            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (model == null || DeclarationSyntax.For(root, diagnostic, _place) is not { } declaration)
            {
                return document;
            }

            var types = SymbolResolver.ResolveAttribute(model.Compilation, _attribute, _imports);
            var matching = Written(declaration)
                .Where(a => model.GetTypeInfo(a, cancellationToken).Type is INamedTypeSymbol type && types.Any(t => SymbolPredicate.IsOrInherits(type, t)))
                .ToList();
            return matching.Count == 0 ? document : document.WithSyntaxRoot(Remove(root, matching));
        }

        /// <summary>The attributes written on the declaration itself, not on its members.</summary>
        private static IEnumerable<AttributeSyntax> Written(SyntaxNode declaration) => declaration switch
        {
            MemberDeclarationSyntax member => member.AttributeLists.SelectMany(l => l.Attributes),
            LocalFunctionStatementSyntax function => function.AttributeLists.SelectMany(l => l.Attributes),
            ParameterSyntax parameter => parameter.AttributeLists.SelectMany(l => l.Attributes),
            TypeParameterSyntax typeParameter => typeParameter.AttributeLists.SelectMany(l => l.Attributes),
            _ => Enumerable.Empty<AttributeSyntax>(),
        };

        /// <summary>Whether the attribute is written with the type's simple name, with or without "Attribute".</summary>
        private static bool Spells(AttributeSyntax attribute, string type)
        {
            var simple = type.Substring(type.LastIndexOf('.') + 1);
            var bare = simple.EndsWith("Attribute", StringComparison.Ordinal) ? simple.Substring(0, simple.Length - "Attribute".Length) : simple;
            var written = attribute.Name switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                SimpleNameSyntax name => name.Identifier.ValueText,
                _ => "",
            };
            return written == bare || written == bare + "Attribute";
        }

        /// <summary>Removes each attribute in turn, keeping the text around brackets that go.</summary>
        private static SyntaxNode Remove(SyntaxNode root, IEnumerable<AttributeSyntax> attributes)
        {
            var annotation = new SyntaxAnnotation();
            root = root.ReplaceNodes(attributes, (_, a) => a.WithAdditionalAnnotations(annotation));
            while (root.GetAnnotatedNodes(annotation).OfType<AttributeSyntax>().FirstOrDefault() is { } attribute)
            {
                if (attribute.Parent is not AttributeListSyntax list)
                {
                    break;
                }

                root = list.Attributes.Count > 1
                    ? root.RemoveNode(attribute, SyntaxRemoveOptions.KeepNoTrivia)!
                    : RemoveList(root, list);
            }

            return root;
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
