using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;

namespace Rules.Engine
{
    /// <summary>
    /// The fix derived from `require modifier M`: adds the keyword to the flagged declaration, in
    /// the usual order of C# modifiers. An access keyword replaces the declaration's own.
    /// </summary>
    public sealed class AddModifierFix : FixAction
    {
        /// <summary>The usual order of modifiers; the access keywords share the first place.</summary>
        private static readonly string[] Order =
        {
            "public", "static", "extern", "new", "virtual", "abstract", "sealed", "override",
            "readonly", "unsafe", "required", "volatile", "async", "ref", "partial",
        };

        private static readonly string[] Access = { "public", "internal", "protected", "private", "file" };

        private readonly string _keyword;

        public AddModifierFix(string keyword) => _keyword = keyword;

        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || DeclarationSyntax.At(root, diagnostic) is not { } declaration || Modifiers.ListOf(declaration) is not { } modifiers)
            {
                return document;
            }

            var replaced = Access.Contains(_keyword) ? modifiers.Where(m => Access.Contains(m.Text)).ToList() : new List<SyntaxToken>();
            var rank = Rank(_keyword);
            var anchor = modifiers.Where(m => !replaced.Contains(m)).FirstOrDefault(m => Rank(m.Text) > rank);
            if (anchor.IsKind(SyntaxKind.None))
            {
                // After the last modifier: before the keyword or type that follows them.
                anchor = modifiers.Count > 0 ? modifiers.Last().GetNextToken() : DeclarationSyntax.FirstTokenAfterAttributes(declaration, modifiers);
            }

            var changes = replaced
                .Select(m => new TextChange(TextSpan.FromBounds(m.SpanStart, m.FullSpan.End), ""))
                .Append(new TextChange(new TextSpan(anchor.SpanStart, 0), _keyword + " "));
            return await DeclarationSyntax.ChangeAsync(document, changes, cancellationToken).ConfigureAwait(false);
        }

        private static int Rank(string keyword)
        {
            if (Access.Contains(keyword))
            {
                return 0;
            }

            var index = Array.IndexOf(Order, keyword);
            return index >= 0 ? index : Order.Length - 2;
        }
    }

    /// <summary>The fix derived from `forbid modifier M`: removes the flagged keyword and the space after it.</summary>
    public sealed class RemoveModifierFix : FixAction
    {
        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var token = root?.FindToken(diagnostic.Location.SourceSpan.Start) ?? default;
            if (token.Span != diagnostic.Location.SourceSpan)
            {
                return document;
            }

            var change = new TextChange(TextSpan.FromBounds(token.SpanStart, token.FullSpan.End), "");
            return await DeclarationSyntax.ChangeAsync(document, new[] { change }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The fix derived from `require attribute A`: adds the attribute in brackets of its own,
    /// after the declaration's other attributes. On a declaration that starts its line the
    /// brackets get a line of their own. The attribute is written by its short name when the
    /// code's usings reach it, and by its full name otherwise.
    /// </summary>
    public sealed class AddAttributeFix : FixAction
    {
        private const string Suffix = "Attribute";

        private readonly string _attribute;
        private readonly string[] _imports;

        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.Attribute"/>.</param>
        public AddAttributeFix(string attribute, params string[] imports)
        {
            _attribute = attribute;
            _imports = imports;
        }

        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || model == null || DeclarationSyntax.At(root, diagnostic) is not { } declaration)
            {
                return document;
            }

            var type = SymbolResolver.ResolveAttribute(model.Compilation, _attribute, _imports).FirstOrDefault();
            if (type == null)
            {
                return document;
            }

            var anchor = DeclarationSyntax.FirstTokenAfterAttributes(declaration, Modifiers.ListOf(declaration));
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            var line = text.Lines.GetLineFromPosition(anchor.SpanStart);
            var indentation = text.ToString(TextSpan.FromBounds(line.Start, anchor.SpanStart));
            var attribute = "[" + Name(type, model, anchor.SpanStart) + "]";
            var inserted = indentation.All(char.IsWhiteSpace)
                ? attribute + NewLine(text) + indentation
                : attribute + " ";
            return await DeclarationSyntax.ChangeAsync(document, new[] { new TextChange(new TextSpan(anchor.SpanStart, 0), inserted) }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The short name when it reaches the type at <paramref name="position"/>; otherwise the full name. Either without "Attribute".</summary>
        private static string Name(INamedTypeSymbol type, SemanticModel model, int position)
        {
            var reached = model.GetSpeculativeSymbolInfo(position, SyntaxFactory.ParseName(type.Name), SpeculativeBindingOption.BindAsTypeOrNamespace).Symbol;
            var name = SymbolEqualityComparer.Default.Equals(reached, type)
                ? type.Name
                : type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted));
            return name.EndsWith(Suffix, StringComparison.Ordinal) && name.Length > Suffix.Length ? name.Substring(0, name.Length - Suffix.Length) : name;
        }

        private static string NewLine(SourceText text) =>
            text.Lines.Count > 1 && text.ToString(TextSpan.FromBounds(text.Lines[0].End, text.Lines[0].EndIncludingLineBreak)) is { Length: > 0 } lineBreak
                ? lineBreak
                : "\n";
    }

    /// <summary>
    /// A rename of the flagged declaration across the solution, as the IDE's rename does. It
    /// changes other documents, so fix-all leaves it out.
    /// </summary>
    public abstract class RenameFix : FixAction
    {
        public override bool InFixAll => false;

        /// <summary>The names the declaration could take, best first; each is a code action.</summary>
        protected abstract IEnumerable<string> Names(string name);

        public override IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            var token = diagnostic.Location.SourceTree?.GetRoot().FindToken(diagnostic.Location.SourceSpan.Start) ?? default;
            if (!token.IsKind(SyntaxKind.IdentifierToken))
            {
                return Enumerable.Empty<string>();
            }

            var name = token.ValueText;
            return Names(name)
                .Where(n => n != name && SyntaxFacts.IsValidIdentifier(n) && SyntaxFacts.GetKeywordKind(n) == SyntaxKind.None)
                .Distinct()
                .ToList();
        }

        public override async Task<Solution> ApplyAsync(Document document, Diagnostic diagnostic, string? variant, CancellationToken cancellationToken)
        {
            var solution = document.Project.Solution;
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (variant == null || root == null || model == null)
            {
                return solution;
            }

            var token = root.FindToken(diagnostic.Location.SourceSpan.Start);
            var declaration = token.Parent?.AncestorsAndSelf().FirstOrDefault(n => Engine.Names.DeclaringKinds.Any(n.IsKind));
            var symbol = declaration == null
                ? null
                : Engine.Names.Declared(declaration, model, cancellationToken).FirstOrDefault(d => d.Identifier.Span == token.Span).Symbol;
            return symbol == null
                ? solution
                : await Renamer.RenameSymbolAsync(solution, symbol, new SymbolRenameOptions(), variant, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The fix derived from `require` with name tests: renames to {expected}. A test with several
    /// alternatives gives a code action for each, the one {expected} names first.
    /// </summary>
    public sealed class RenameToExpectedFix : RenameFix
    {
        private readonly NameShape _shape;

        public RenameToExpectedFix(NameShape shape) => _shape = shape;

        protected override IEnumerable<string> Names(string name) => _shape.Alternatives(name).Where(_shape.Matches);
    }

    /// <summary>The fix derived from `forbid prefix P` or `forbid suffix S`: renames without them.</summary>
    public sealed class RemoveAffixFix : RenameFix
    {
        private readonly NameShape _shape;

        public RemoveAffixFix(NameShape shape) => _shape = shape;

        protected override IEnumerable<string> Names(string name)
        {
            var stripped = _shape.WithoutAffixes(name);
            if (!_shape.Matches(stripped))
            {
                yield return stripped;
            }
        }
    }

    /// <summary>
    /// The fix derived from `require file F`: renames the document to {expected}. A document that
    /// declares other top-level types needs a person to split it, so the fix isn't offered there.
    /// </summary>
    public sealed class RenameDocumentFix : FixAction
    {
        public override bool InFixAll => false;

        public override IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (diagnostic.Location.SourceTree?.GetRoot() is not { } root || DiagnosticArguments.Value(diagnostic, "expected") is not { Length: > 0 })
            {
                yield break;
            }

            var types = TopLevelTypes(root).Select(t => t.Identifier.ValueText).Distinct().Count();
            if (types <= 1)
            {
                yield return null;
            }
        }

        public override Task<Solution> ApplyAsync(Document document, Diagnostic diagnostic, string? variant, CancellationToken cancellationToken)
        {
            var solution = document.Project.Solution;
            if (DiagnosticArguments.Value(diagnostic, "expected") is not { Length: > 0 } name)
            {
                return Task.FromResult(solution);
            }

            solution = solution.WithDocumentName(document.Id, WithFileName(document.Name, name));
            if (document.FilePath != null)
            {
                solution = solution.WithDocumentFilePath(document.Id, WithFileName(document.FilePath, name));
            }

            return Task.FromResult(solution);
        }

        /// <summary>The path with its last part replaced.</summary>
        private static string WithFileName(string path, string fileName) =>
            path.Substring(0, Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\')) + 1) + fileName;

        private static IEnumerable<BaseTypeDeclarationSyntax> TopLevelTypes(SyntaxNode node) =>
            node.ChildNodes().SelectMany(child => child switch
            {
                BaseNamespaceDeclarationSyntax @namespace => TopLevelTypes(@namespace),
                BaseTypeDeclarationSyntax type => new[] { type },
                _ => Enumerable.Empty<BaseTypeDeclarationSyntax>(),
            });
    }

    /// <summary>Finding the declaration a diagnostic flags, and changing its text.</summary>
    internal static class DeclarationSyntax
    {
        /// <summary>
        /// The declaration whose name the diagnostic is at: a member, local function, parameter or
        /// type parameter. A field's variable gives the field.
        /// </summary>
        public static SyntaxNode? At(SyntaxNode root, Diagnostic diagnostic) =>
            root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)
                .AncestorsAndSelf()
                .FirstOrDefault(n => n is MemberDeclarationSyntax or LocalFunctionStatementSyntax or ParameterSyntax or TypeParameterSyntax);

        /// <summary>The declaration's first token after its attributes: its first modifier, or what comes after them.</summary>
        public static SyntaxToken FirstTokenAfterAttributes(SyntaxNode declaration, SyntaxTokenList? modifiers)
        {
            if (modifiers is { Count: > 0 } list)
            {
                return list.First();
            }

            var attributes = declaration switch
            {
                MemberDeclarationSyntax member => member.AttributeLists,
                LocalFunctionStatementSyntax function => function.AttributeLists,
                ParameterSyntax parameter => parameter.AttributeLists,
                TypeParameterSyntax typeParameter => typeParameter.AttributeLists,
                _ => default,
            };
            return attributes.Count > 0 ? attributes.Last().GetLastToken().GetNextToken() : declaration.GetFirstToken();
        }

        public static async Task<Document> ChangeAsync(Document document, IEnumerable<TextChange> changes, CancellationToken cancellationToken)
        {
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            return document.WithText(text.WithChanges(changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length)));
        }
    }
}

namespace Rules.Engine
{
    /// <summary>
    /// `substitute T`: replaces the flagged reference with C#. A call is replaced with its
    /// arguments, a member access with its receiver, and a type name with what qualifies it;
    /// where only a type can go, T is a type. Names written in full, as in global::System.Text.Json.JsonSerializer, get a
    /// using directive and their short form.
    /// </summary>
    public sealed class SubstituteFix : FixAction
    {
        private readonly string _code;

        /// <param name="code">The C# to write, its TODO markers written as comments.</param>
        public SubstituteFix(string code) => _code = code;

        public override System.Collections.Generic.IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (diagnostic.Location.SourceTree?.GetRoot() is { } root && Target(root, diagnostic.Location.SourceSpan) != null)
            {
                yield return null;
            }
        }

        public override async System.Threading.Tasks.Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, System.Threading.CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || Target(root, diagnostic.Location.SourceSpan) is not { } target)
            {
                return document;
            }

            SyntaxNode replacement = target is TypeSyntax type && SyntaxFacts.IsInTypeOnlyContext(type)
                ? SyntaxFactory.ParseTypeName(_code)
                : SyntaxFactory.ParseExpression(_code);
            // The reference's own comments go around the template's, such as a TODO marker before it.
            replacement = replacement
                .WithLeadingTrivia(target.GetLeadingTrivia().AddRange(replacement.GetLeadingTrivia()))
                .WithTrailingTrivia(replacement.GetTrailingTrivia().AddRange(target.GetTrailingTrivia()))
                .WithAdditionalAnnotations(Microsoft.CodeAnalysis.Simplification.Simplifier.Annotation, Microsoft.CodeAnalysis.Simplification.Simplifier.AddImportsAnnotation);
            var changed = document.WithSyntaxRoot(root.ReplaceNode(target, replacement));
            changed = await Microsoft.CodeAnalysis.Editing.ImportAdder.AddImportsAsync(changed, Microsoft.CodeAnalysis.Simplification.Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
            changed = await Microsoft.CodeAnalysis.Simplification.Simplifier.ReduceAsync(changed, Microsoft.CodeAnalysis.Simplification.Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await Microsoft.CodeAnalysis.Formatting.Formatter.FormatAsync(changed, Microsoft.CodeAnalysis.Formatting.Formatter.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// The expression a reference at <paramref name="span"/> writes: a name with what qualifies
        /// it, then the call it names. Null in a using directive, or where the reference writes no
        /// expression.
        /// </summary>
        private static SyntaxNode? Target(SyntaxNode root, Microsoft.CodeAnalysis.Text.TextSpan span)
        {
            var node = root.FindNode(span, getInnermostNodeForTie: true);
            while (true)
            {
                switch (node.Parent)
                {
                    case MemberAccessExpressionSyntax access when access.Name == node:
                    case QualifiedNameSyntax qualified when qualified.Right == node:
                    case AliasQualifiedNameSyntax alias when alias.Name == node:
                        node = node.Parent;
                        continue;
                }

                break;
            }

            if (node.Parent is InvocationExpressionSyntax invocation && invocation.Expression == node)
            {
                node = invocation;
            }

            return node is ExpressionSyntax && !node.AncestorsAndSelf().Any(n => n is UsingDirectiveSyntax or MemberBindingExpressionSyntax)
                ? node
                : null;
        }
    }
}
