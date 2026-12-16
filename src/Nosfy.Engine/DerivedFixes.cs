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

namespace Nosfy.Engine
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
        private readonly FixPlace _place;

        /// <param name="place">Where the keyword goes: the flagged declaration, as the derived fix does, or around a reference.</param>
        /// <param name="keyword">A modifier keyword, or an `access=` value such as private_protected.</param>
        public AddModifierFix(string keyword, FixPlace place = FixPlace.Declaration)
        {
            _keyword = keyword.Replace('_', ' ');
            _place = place;
        }

        /// <summary>Offered where the declaration can take modifiers and lacks this one.</summary>
        public override IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (diagnostic.Location.SourceTree?.GetRoot() is { } root
                && DeclarationSyntax.For(root, diagnostic, _place) is { } declaration
                && Modifiers.ListOf(declaration) is { } modifiers
                && !Written(modifiers))
            {
                yield return null;
            }
        }

        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || DeclarationSyntax.For(root, diagnostic, _place) is not { } declaration || Modifiers.ListOf(declaration) is not { } modifiers)
            {
                return document;
            }

            var replaced = _keyword.Split(' ').All(Access.Contains) ? modifiers.Where(m => Access.Contains(m.Text)).ToList() : new List<SyntaxToken>();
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

        /// <summary>Whether the declaration writes the keyword already: each of its words, and no other access keyword beside an access.</summary>
        private bool Written(IReadOnlyList<SyntaxToken> modifiers)
        {
            var words = _keyword.Split(' ');
            return words.All(w => modifiers.Any(m => m.Text == w))
                && (!words.All(Access.Contains) || modifiers.Count(m => Access.Contains(m.Text)) == words.Length);
        }

        private static int Rank(string keyword)
        {
            if (Access.Contains(keyword.Split(' ')[0]))
            {
                return 0;
            }

            var index = Array.IndexOf(Order, keyword);
            return index >= 0 ? index : Order.Length - 2;
        }
    }

    /// <summary>The fix derived from `forbid nameof`: writes the string the `nameof` gives in its place.</summary>
    public sealed class NameofLiteralFix : FixAction
    {
        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (root?.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true) is not InvocationExpressionSyntax nameOf
                || model?.GetConstantValue(nameOf, cancellationToken).Value is not string name)
            {
                return document;
            }

            return await DeclarationSyntax.ChangeAsync(document, new[] { new TextChange(nameOf.Span, SymbolDisplay.FormatLiteral(name, quote: true)) }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Removes a keyword and the space after it. The fix derived from `forbid modifier M` removes
    /// the flagged keyword; `remove modifier=M` and `remove access=A` remove M, or each word of
    /// A, as in private_protected, from a declaration's modifiers.
    /// </summary>
    public sealed class RemoveModifierFix : FixAction
    {
        private readonly string? _keyword;
        private readonly FixPlace _place;

        /// <summary>The derived fix: removes the keyword the diagnostic is on.</summary>
        public RemoveModifierFix()
        {
        }

        /// <summary>`remove modifier=M` or `remove access=A`: removes the keyword from the declaration at <paramref name="place"/>.</summary>
        public RemoveModifierFix(string keyword, FixPlace place)
        {
            _keyword = keyword.Replace('_', ' ');
            _place = place;
        }

        public override IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (diagnostic.Location.SourceTree?.GetRoot() is { } root && Keywords(root, diagnostic) is { Count: > 0 })
            {
                yield return null;
            }
        }

        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || Keywords(root, diagnostic) is not { Count: > 0 } tokens)
            {
                return document;
            }

            var changes = tokens.Select(token => new TextChange(TextSpan.FromBounds(token.SpanStart, token.FullSpan.End), "")).ToList();
            return await DeclarationSyntax.ChangeAsync(document, changes, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>The keyword tokens to remove: the flagged one, or each word of the keyword; empty when the declaration doesn't write them all.</summary>
        private List<SyntaxToken> Keywords(SyntaxNode root, Diagnostic diagnostic)
        {
            if (_keyword == null)
            {
                var flagged = root.FindToken(diagnostic.Location.SourceSpan.Start);
                return flagged.Span == diagnostic.Location.SourceSpan && !flagged.IsKind(SyntaxKind.None) ? new List<SyntaxToken> { flagged } : new List<SyntaxToken>();
            }

            if (DeclarationSyntax.For(root, diagnostic, _place) is not { } declaration || Modifiers.ListOf(declaration) is not { } modifiers)
            {
                return new List<SyntaxToken>();
            }

            var found = _keyword.Split(' ').Select(word => modifiers.FirstOrDefault(m => m.Text == word)).ToList();
            return found.All(t => !t.IsKind(SyntaxKind.None)) ? found : new List<SyntaxToken>();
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

        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.AttributeType"/>, after "+" for one written <c>any(A)</c>.</param>
        public AddAttributeFix(string attribute)
        {
            _attribute = attribute;
        }

        public override async Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || model == null || DeclarationSyntax.At(root, diagnostic) is not { } declaration)
            {
                return document;
            }

            var type = SymbolResolver.ResolveAttribute(model.Compilation, _attribute).FirstOrDefault();
            if (type == null)
            {
                return document;
            }

            var anchor = DeclarationSyntax.FirstTokenAfterAttributes(declaration, Modifiers.ListOf(declaration));
            var (changed, _) = await DeclarationSyntax.InsertAttributeAsync(document, declaration, Name(type, model, anchor.SpanStart), cancellationToken).ConfigureAwait(false);
            return changed;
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
            var token = diagnostic.Location.SourceTree?.GetRoot() is { } root ? DeclarationSyntax.NameAt(root, diagnostic.Location.SourceSpan) : default;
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

            var token = DeclarationSyntax.NameAt(root, diagnostic.Location.SourceSpan);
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

    /// <summary>
    /// `substitute "T"` on a rule that flags declarations: renames the declaration to the template,
    /// with {name} its current name.
    /// </summary>
    public sealed class TemplateRenameFix : RenameFix
    {
        private readonly string _format;

        /// <param name="format">The new name, with {0} for the current one.</param>
        public TemplateRenameFix(string format) => _format = format;

        protected override IEnumerable<string> Names(string name)
        {
            yield return string.Format(System.Globalization.CultureInfo.InvariantCulture, _format, name);
        }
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

        /// <summary>
        /// The declaration a fix changes: the flagged one, or for a reference, the member or type
        /// around it.
        /// </summary>
        public static SyntaxNode? For(SyntaxNode root, Diagnostic diagnostic, FixPlace place)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            return place switch
            {
                FixPlace.Site => node.AncestorsAndSelf().FirstOrDefault(n => n is MemberDeclarationSyntax or LocalFunctionStatementSyntax),
                FixPlace.SiteType => node.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault(),
                _ => At(root, diagnostic),
            };
        }

        /// <summary>
        /// The name of the symbol a diagnostic flags: the identifier it is on, or else the name of
        /// the declaration around it, as for a flagged modifier or attribute.
        /// </summary>
        public static SyntaxToken NameAt(SyntaxNode root, TextSpan span)
        {
            var token = root.FindToken(span.Start);
            if (token.IsKind(SyntaxKind.IdentifierToken) && token.Span.Contains(span))
            {
                return token;
            }

            var declaration = root.FindNode(span, getInnermostNodeForTie: true)
                .AncestorsAndSelf()
                .FirstOrDefault(n => n is MemberDeclarationSyntax or LocalFunctionStatementSyntax or ParameterSyntax or TypeParameterSyntax);
            return declaration switch
            {
                BaseTypeDeclarationSyntax type => type.Identifier,
                DelegateDeclarationSyntax @delegate => @delegate.Identifier,
                MethodDeclarationSyntax method => method.Identifier,
                PropertyDeclarationSyntax property => property.Identifier,
                EventDeclarationSyntax @event => @event.Identifier,
                BaseFieldDeclarationSyntax field => field.Declaration.Variables.First().Identifier,
                EnumMemberDeclarationSyntax member => member.Identifier,
                LocalFunctionStatementSyntax function => function.Identifier,
                ParameterSyntax parameter => parameter.Identifier,
                TypeParameterSyntax typeParameter => typeParameter.Identifier,
                _ => default,
            };
        }

        /// <summary>
        /// A template's text for a diagnostic: {0} the flagged symbol's simple name, {1} and {2}
        /// the diagnostic's "target" and "site" arguments, which a template writes as {symbol}
        /// and {member}.
        /// </summary>
        public static string Fill(string format, SyntaxNode root, Diagnostic diagnostic) =>
            string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                format,
                RuleSetAnalyzer.IsNameof(root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true)) && DiagnosticArguments.Value(diagnostic, "name") is { Length: > 0 } named
                    ? named
                    : NameAt(root, diagnostic.Location.SourceSpan).ValueText,
                DiagnosticArguments.Value(diagnostic, "target") ?? "",
                DiagnosticArguments.Value(diagnostic, "site") ?? "");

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

        /// <summary>
        /// Adds an attribute in brackets of its own after the declaration's other attributes, on
        /// a line of its own when the declaration starts its line.
        /// </summary>
        /// <returns>The changed document, and where the attribute is in it, without brackets.</returns>
        public static async Task<(Document Document, TextSpan Attribute)> InsertAttributeAsync(Document document, SyntaxNode declaration, string attribute, CancellationToken cancellationToken)
        {
            var anchor = FirstTokenAfterAttributes(declaration, Modifiers.ListOf(declaration));
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            var line = text.Lines.GetLineFromPosition(anchor.SpanStart);
            var indentation = text.ToString(TextSpan.FromBounds(line.Start, anchor.SpanStart));
            var inserted = indentation.All(char.IsWhiteSpace)
                ? "[" + attribute + "]" + NewLine(text) + indentation
                : "[" + attribute + "] ";
            var changed = await ChangeAsync(document, new[] { new TextChange(new TextSpan(anchor.SpanStart, 0), inserted) }, cancellationToken).ConfigureAwait(false);
            return (changed, new TextSpan(anchor.SpanStart + 1, attribute.Length));
        }

        /// <summary>
        /// Shortens the names written in full in a node, such as global::System.Text.Json.JsonSerializer,
        /// adding the using directives they need.
        /// </summary>
        public static async Task<Document> ShortenAsync(Document document, SyntaxNode node, SyntaxNode replacement, CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null)
            {
                return document;
            }

            replacement = replacement.WithAdditionalAnnotations(
                Microsoft.CodeAnalysis.Simplification.Simplifier.Annotation,
                Microsoft.CodeAnalysis.Simplification.Simplifier.AddImportsAnnotation);
            var changed = document.WithSyntaxRoot(root.ReplaceNode(node, replacement));
            changed = await Microsoft.CodeAnalysis.Editing.ImportAdder.AddImportsAsync(changed, Microsoft.CodeAnalysis.Simplification.Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
            changed = await Microsoft.CodeAnalysis.Simplification.Simplifier.ReduceAsync(changed, Microsoft.CodeAnalysis.Simplification.Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await Microsoft.CodeAnalysis.Formatting.Formatter.FormatAsync(changed, Microsoft.CodeAnalysis.Formatting.Formatter.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        private static string NewLine(SourceText text) =>
            text.Lines.Count > 1 && text.ToString(TextSpan.FromBounds(text.Lines[0].End, text.Lines[0].EndIncludingLineBreak)) is { Length: > 0 } lineBreak
                ? lineBreak
                : "\n";

        public static async Task<Document> ChangeAsync(Document document, IEnumerable<TextChange> changes, CancellationToken cancellationToken)
        {
            var text = await document.GetTextAsync(cancellationToken).ConfigureAwait(false);
            return document.WithText(text.WithChanges(changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length)));
        }
    }
}

namespace Nosfy.Engine
{
    /// <summary>
    /// `substitute `T`` on a rule that flags references: replaces the flagged reference with C#. A call is replaced with its
    /// arguments, a member access with its receiver, and a type name with what qualifies it;
    /// where only a type can go, T is a type. Names written in full, as in global::System.Text.Json.JsonSerializer, get a
    /// using directive and their short form.
    /// </summary>
    public sealed class SubstituteFix : FixAction
    {
        private readonly string _code;

        /// <param name="code">The C# to write, its TODO markers written as comments, as a format: see <see cref="DeclarationSyntax.Fill"/>.</param>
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

            var code = DeclarationSyntax.Fill(_code, root, diagnostic);
            SyntaxNode replacement = target is TypeSyntax type && SyntaxFacts.IsInTypeOnlyContext(type)
                ? SyntaxFactory.ParseTypeName(code)
                : SyntaxFactory.ParseExpression(code);
            // The reference's own comments go around the template's, such as a TODO marker before it.
            replacement = replacement
                .WithLeadingTrivia(target.GetLeadingTrivia().AddRange(replacement.GetLeadingTrivia()))
                .WithTrailingTrivia(replacement.GetTrailingTrivia().AddRange(target.GetTrailingTrivia()));
            return await DeclarationSyntax.ShortenAsync(document, target, replacement, cancellationToken).ConfigureAwait(false);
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

namespace Nosfy.Engine
{
    /// <summary>The declaration an action changes: FixTarget in nosfy.ebnf.</summary>
    public enum FixPlace
    {
        /// <summary>The flagged declaration: `on symbol`, the default where the rule flags declarations.</summary>
        Declaration,

        /// <summary>The member that holds the flagged reference: `on site`, the default for references.</summary>
        Site,

        /// <summary>The type that holds the flagged reference: `on site type`.</summary>
        SiteType,
    }

    /// <summary>
    /// `add attribute "T"`: adds the attributes the template writes, one or several separated by
    /// commas, in brackets of their own. Names written in full get a using directive and their
    /// short form.
    /// </summary>
    public sealed class AddAttributeTemplateFix : FixAction
    {
        private readonly string _attribute;
        private readonly FixPlace _place;

        /// <param name="attribute">The C# inside the brackets, one attribute or several, as a format: see <see cref="DeclarationSyntax.Fill"/>.</param>
        public AddAttributeTemplateFix(string attribute, FixPlace place)
        {
            _attribute = attribute;
            _place = place;
        }

        public override System.Collections.Generic.IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (diagnostic.Location.SourceTree?.GetRoot() is { } root && DeclarationSyntax.For(root, diagnostic, _place) != null)
            {
                yield return null;
            }
        }

        public override async System.Threading.Tasks.Task<Document> ApplyAsync(Document document, Diagnostic diagnostic, System.Threading.CancellationToken cancellationToken)
        {
            var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            if (root == null || DeclarationSyntax.For(root, diagnostic, _place) is not { } declaration)
            {
                return document;
            }

            var attribute = DeclarationSyntax.Fill(_attribute, root, diagnostic);
            var (changed, span) = await DeclarationSyntax.InsertAttributeAsync(document, declaration, attribute, cancellationToken).ConfigureAwait(false);
            var changedRoot = await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
            var list = changedRoot?.FindNode(span).FirstAncestorOrSelf<AttributeListSyntax>();
            return list == null
                ? changed
                : await DeclarationSyntax.ShortenAsync(changed, list, list, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A fix of several actions, applied in order as one code action. Each action gets the
    /// diagnostic moved to where the code before it went.
    /// </summary>
    public sealed class SequenceFix : FixAction
    {
        private readonly FixAction[] _actions;

        public SequenceFix(params FixAction[] actions) => _actions = actions;

        public override bool InFixAll => _actions.All(a => a.InFixAll);

        public override System.Collections.Generic.IEnumerable<string?> Variants(Diagnostic diagnostic)
        {
            if (_actions.All(a => a.Variants(diagnostic).Any()))
            {
                yield return null;
            }
        }

        public override async System.Threading.Tasks.Task<Solution> ApplyAsync(Document document, Diagnostic diagnostic, string? variant, System.Threading.CancellationToken cancellationToken)
        {
            var solution = document.Project.Solution;
            var current = diagnostic;
            foreach (var action in _actions)
            {
                var before = solution.GetDocument(document.Id);
                if (before == null)
                {
                    break;
                }

                var oldTree = await before.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
                solution = await action.ApplyAsync(before, current, action.Variants(current).FirstOrDefault(), cancellationToken).ConfigureAwait(false);
                var newTree = solution.GetDocument(document.Id) is { } after ? await after.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false) : null;
                if (oldTree != null && newTree != null && newTree != oldTree)
                {
                    current = Moved(current, newTree.GetChanges(oldTree), newTree);
                }
            }

            return solution;
        }

        /// <summary>The diagnostic in the changed tree: its span moved past the changes before it, and grown or shrunk by those inside it.</summary>
        private static Diagnostic Moved(Diagnostic diagnostic, System.Collections.Generic.IEnumerable<Microsoft.CodeAnalysis.Text.TextChange> changes, SyntaxTree tree)
        {
            var span = diagnostic.Location.SourceSpan;
            int start = span.Start, length = span.Length;
            foreach (var change in changes)
            {
                var delta = change.NewText!.Length - change.Span.Length;
                if (change.Span.End <= span.Start)
                {
                    start += delta;
                }
                else if (change.Span.Start < span.End)
                {
                    length = System.Math.Max(0, length + delta);
                }
            }

            return Diagnostic.Create(
                diagnostic.Id,
                diagnostic.Descriptor.Category,
                diagnostic.GetMessage(),
                diagnostic.Severity,
                diagnostic.DefaultSeverity,
                diagnostic.Descriptor.IsEnabledByDefault,
                diagnostic.WarningLevel,
                diagnostic.Descriptor.Title,
                diagnostic.Descriptor.Description,
                diagnostic.Descriptor.HelpLinkUri,
                Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(start, length)),
                diagnostic.AdditionalLocations,
                diagnostic.Descriptor.CustomTags,
                diagnostic.Properties);
        }
    }
}
