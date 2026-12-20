using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>The syntax that holds string text: literals of every form, and interpolated strings.</summary>
        private static readonly SyntaxKind[] StringKinds =
        {
            SyntaxKind.StringLiteralExpression,
            SyntaxKind.Utf8StringLiteralExpression,
            SyntaxKind.InterpolatedStringExpression,
        };

        /// <summary>
        /// `forbid string_content "G"` tests each line of a string's value. A string is the largest
        /// expression of literals and interpolated strings joined by `+`, and its leftmost literal
        /// analyzes it, so it is read once. Each hole is one <see cref="StringContent.Hole"/>. A
        /// line is tested without the whitespace at its ends, and a blank line is never flagged.
        /// The rule reports at the literal or text part the line starts in, once per place.
        /// </summary>
        private static void AnalyzeStringContent(SyntaxNodeAnalysisContext context, StringContentRule[] rules)
        {
            var node = (ExpressionSyntax)context.Node;
            var root = node;
            while (root.Parent is ExpressionSyntax outer && IsText(outer))
            {
                root = outer;
            }

            if (Leftmost(root) != node)
            {
                return;
            }

            var cancellationToken = context.CancellationToken;
            var model = context.SemanticModel;
            var text = new StringBuilder();
            var owners = new List<int>();
            var spans = new List<TextSpan>();
            var holes = new List<InterpolationSyntax?>();
            Read(root);

            var place = Place.Of(root.SyntaxTree);
            var type = model.Compilation.GetSpecialType(SpecialType.System_String);
            var operation = model.GetOperation(root, cancellationToken);
            ISymbol? scope = null;
            var scopeFound = false;
            string? site = null;
            var reported = new HashSet<(StringContentRule, int)>();
            var value = text.ToString();
            for (var start = 0; start <= value.Length;)
            {
                var end = value.IndexOf('\n', start);
                if (end < 0)
                {
                    end = value.Length;
                }

                var first = start;
                var last = end;
                while (first < last && char.IsWhiteSpace(value[first]))
                {
                    first++;
                }

                while (last > first && char.IsWhiteSpace(value[last - 1]))
                {
                    last--;
                }

                if (first < last)
                {
                    var line = value.Substring(first, last - first);
                    var at = first;
                    while (at < last && value[at] == StringContent.Hole)
                    {
                        at++;
                    }

                    if (at == last)
                    {
                        at = first;
                    }

                    var owner = owners[at];
                    StringContent? content = null;
                    foreach (var rule in rules)
                    {
                        if (reported.Contains((rule, owner)))
                        {
                            continue;
                        }

                        // The first case that matches reports, with that case's message.
                        foreach (var @case in rule.Cases)
                        {
                            if (!@case.Globs.Any(glob => glob.Matches(line)))
                            {
                                continue;
                            }

                            if (@case.UsesScope && !scopeFound)
                            {
                                scope = DeclarationAround(model, root, cancellationToken);
                                scopeFound = true;
                            }

                            content ??= new StringContent(
                                line,
                                Enumerable.Range(first, last - first).Where(i => value[i] == StringContent.Hole).Select(i => holes[owners[i]]!).ToImmutableArray(),
                                root,
                                operation,
                                Location.Create(root.SyntaxTree, spans[owner]),
                                model,
                                cancellationToken);
                            ReferenceContext? reference = null;
                            if (@case.UsesReference)
                            {
                                reference = operation != null ? new ReferenceContext(root, operation, model, cancellationToken) : new ReferenceContext(root, model, cancellationToken);
                                reference.Content = content;
                            }

                            if (!@case.Occurrence(type, scope, reference, place))
                            {
                                continue;
                            }

                            site ??= DescribeSite(model.GetEnclosingSymbol(root.SpanStart, cancellationToken));
                            context.ReportDiagnostic(DiagnosticArguments.Create(@case.Descriptor, content.Location, @case.Number, "", line.Replace(StringContent.Hole.ToString(), "{…}"), site));
                            reported.Add((rule, owner));
                            break;
                        }
                    }
                }

                start = end + 1;
            }

            // Appends a piece of text, or a hole, and the place each of its characters is written.
            void Append(string piece, TextSpan span, InterpolationSyntax? hole)
            {
                spans.Add(span);
                holes.Add(hole);
                text.Append(piece);
                owners.AddRange(Enumerable.Repeat(spans.Count - 1, piece.Length));
            }

            void Read(ExpressionSyntax expression)
            {
                switch (expression)
                {
                    case ParenthesizedExpressionSyntax parenthesized:
                        Read(parenthesized.Expression);
                        break;
                    case BinaryExpressionSyntax binary:
                        Read(binary.Left);
                        Read(binary.Right);
                        break;
                    case LiteralExpressionSyntax literal:
                        Append(literal.Token.ValueText, literal.Token.Span, null);
                        break;
                    case InterpolatedStringExpressionSyntax interpolated:
                        // Roslyn applies a text part's escapes, but leaves a brace doubled; a raw string doesn't double them.
                        var doubled = interpolated.StringStartToken.IsKind(SyntaxKind.InterpolatedStringStartToken) || interpolated.StringStartToken.IsKind(SyntaxKind.InterpolatedVerbatimStringStartToken);
                        foreach (var part in interpolated.Contents)
                        {
                            if (part is InterpolatedStringTextSyntax piece)
                            {
                                var written = piece.TextToken.ValueText;
                                Append(doubled ? written.Replace("{{", "{").Replace("}}", "}") : written, piece.Span, null);
                            }
                            else if (part is InterpolationSyntax hole)
                            {
                                Append(StringContent.Hole.ToString(), hole.Span, hole);
                            }
                        }

                        break;
                }
            }
        }

        /// <summary>Whether an expression is string text: a literal, an interpolated string, or such joined by `+`, in parentheses or not.</summary>
        private static bool IsText(ExpressionSyntax expression) => expression switch
        {
            LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.StringLiteralExpression) || literal.IsKind(SyntaxKind.Utf8StringLiteralExpression),
            InterpolatedStringExpressionSyntax => true,
            ParenthesizedExpressionSyntax parenthesized => IsText(parenthesized.Expression),
            BinaryExpressionSyntax binary => binary.IsKind(SyntaxKind.AddExpression) && IsText(binary.Left) && IsText(binary.Right),
            _ => false,
        };

        /// <summary>The first literal or interpolated string of string text.</summary>
        private static ExpressionSyntax Leftmost(ExpressionSyntax expression) => expression switch
        {
            ParenthesizedExpressionSyntax parenthesized => Leftmost(parenthesized.Expression),
            BinaryExpressionSyntax binary => Leftmost(binary.Left),
            _ => expression,
        };

        private sealed class StringContentRule
        {
            public StringContentRule(RuleDefinition rule, StringContentCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public StringContentCase[] Cases { get; }
        }

        /// <summary>`forbid string_content "G"`.</summary>
        private sealed class StringContentCase
        {
            public StringContentCase(int number, DiagnosticDescriptor descriptor, ImmutableArray<ContentGlob> globs, SymbolTest occurrence, bool usesScope, bool usesReference)
            {
                Number = number;
                Descriptor = descriptor;
                Globs = globs;
                Occurrence = occurrence;
                UsesScope = usesScope;
                UsesReference = usesReference;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public ImmutableArray<ContentGlob> Globs { get; }

            /// <summary>The clauses and `custom=` filters, tested with System.String as the symbol.</summary>
            public SymbolTest Occurrence { get; }

            public bool UsesScope { get; }

            public bool UsesReference { get; }
        }
    }
}
