using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Rules.ParserGenerator;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// The parser generated from grammar/rules.ebnf, with the Token, TokenKind, keywords and
    /// punctuation the lexer reads.
    /// </summary>
    [GeneratedParser(
        "rules.ebnf",
        Terminals = ["Identifier", "String", "Integer", "CodeBlock", "NEWLINE", "INDENT", "DEDENT"],
        Lookahead = 2)]
    public static partial class RulesGrammar
    {
        /// <summary>
        /// A span of a .rules file. This part converts it to and from Roslyn's
        /// <see cref="TextSpan"/>, which diagnostics and the syntax records use.
        /// </summary>
        public readonly partial struct Span
        {
            public static implicit operator TextSpan(Span span) => new(span.Start, span.Length);

            public static implicit operator Span(TextSpan span) => new(span.Start, span.Length);
        }

        /// <summary>
        /// The words a syntax error uses for the token it found. Text is keyword or punctuation
        /// text; an identifier's name without '@'; a string's decoded content; an integer's
        /// digits; a code block's content with the fence indentation removed.
        /// </summary>
        private static partial string? FoundLabel(Token token) => token.Kind switch
        {
            TokenKind.EndOfFile => "the end of the file",
            TokenKind.Keyword => $"'{token.Text}'",
            TokenKind.Punctuation => $"'{token.Text}'",
            TokenKind.Identifier => $"identifier '{token.Text}'",
            TokenKind.String => token.Text.Length <= 30 ? $"string \"{token.Text}\"" : $"string \"{token.Text.Substring(0, 27)}...\"",
            TokenKind.Integer => $"number {token.Text}",
            TokenKind.CodeBlock => "code block",
            TokenKind.Newline => "the end of the line",
            TokenKind.Indent => "an indented line",
            TokenKind.Dedent => "the end of the line",
            TokenKind.Error => $"'{token.Text}'",
            _ => null,
        };

        /// <summary>
        /// The words a syntax error uses for what it expected: a kind of token, a production, or
        /// a place in the grammar. Null keeps the generator's words, which list the tokens.
        /// </summary>
        private static partial string? ExpectedLabel(Expectation at) => at switch
        {
            TokenKind.Identifier => "a name",
            TokenKind.String => "a string",
            TokenKind.Integer => "a number",
            TokenKind.CodeBlock => "a code block",

            Kind.Line or Kind.Body or Kind.Factor or Kind.Primary or Kind.SelectorItem => "a condition",
            Kind.File => "'namespace', 'using', 'rule', 'selector', 'prelude' or 'target'",
            Kind.Item => "'rule', 'selector', 'prelude' or 'target'",
            Kind.Setting => "a setting",
            Kind.Severity => "error, warning, info or hidden",
            Kind.FixAction => "a fix action ('add', 'remove', 'substitute', 'todo' or 'custom')",
            Kind.Template => "a string or code block template",
            Kind.Modifier => "a modifier",
            Kind.Case => "pascal, camel, upper_snake or lower_snake",
            Kind.PatternPart => "a name",

            Position.Header_QualifiedName => "the rule set's namespace",
            Position.Header_Version_Integer or Position.Header_Version_Integer2 => "a version number",
            Position.Selector_Identifier => "a selector name",
            Position.Selector_Choice => "a condition",
            Position.Target_String => "a target framework",
            Position.Rule_Identifier => "a rule ID",
            Position.Rule_String => "a rule title",
            Position.Rule_Indent => "the rule's settings and effect, indented on the lines below",
            Position.RuleCase_Indent => "the case's effect, indented on the lines below",
            Position.Fix_String => "a fix title",
            Position.FixAction_String => "a note",
            Position.FixAction_Identifier => "a method name",
            Position.FixTarget_Choice => "'symbol', 'site' or 'site type'",
            Position.Primary_String => "a file name glob",
            Position.Primary_Either_Block => "the conditions of 'either', one per line, indented on the lines below",
            Position.Primary_Neither_Block => "the conditions of 'neither', one per line, indented on the lines below",
            Position.Primary_Custom_Identifier => "a method name",
            Position.FixExample_Choice => "a code block, or the number of one of the rule's examples, as in 'example 1'",
            Position.FixExample_Newline or Position.FixExample_Becomes => "'becomes' on the next line, at the same indentation as 'example', with the code once the fix has run",
            Position.FileName_String => "a file path",

            _ => null,
        };

        /// <summary>
        /// A rule's, a case's or a fix's lines out of order. The grammar gives their order, and the
        /// parser keeps such a line as a Misplaced node without reporting it: the Binder reads it
        /// where it stands and says where it belongs.
        /// </summary>
        static partial void ReportMisplaced(Kind within, Kind line, ref bool report) =>
            report = !IsRuleLine(within, line);

        /// <summary>Whether <paramref name="line"/> is a line of a rule, case or fix, read out of order in <paramref name="within"/>.</summary>
        internal static bool IsRuleLine(Kind within, Kind line) => within switch
        {
            Kind.Rule or Kind.RuleBody => line is Kind.Setting or Kind.RuleCase or Kind.Effect or Kind.Fix or Kind.Example,
            Kind.RuleCase => line is Kind.Setting or Kind.Effect or Kind.Fix or Kind.Example,
            Kind.FixBody => line is Kind.FixAction or Kind.FixExample,
            _ => false,
        };

        /// <summary>
        /// Whether <paramref name="error"/>, in <paramref name="node"/>, stands where a rule's or
        /// case's block ended before its effect or second case: in its block, at its end.
        /// </summary>
        internal static bool EndsBlock(Node node, Node error) =>
            node.Kind == Kind.RuleBody
            || (node.Kind is Kind.Rule or Kind.RuleCase && node.Children.TakeWhile(c => c != error).Any(c => c is Leaf { Terminal: "INDENT" }));

        public sealed partial class RuleSyntax
        {
            /// <summary>
            /// The rule's body, or each case's body in order. A line the parser read out of
            /// order is in neither; the Binder reports it.
            /// </summary>
            public IReadOnlyList<RuleBodySyntax> Bodies => RuleBody is { } body
                ? new[] { body }
                : RuleCases.Select(c => c.RuleBody).OfType<RuleBodySyntax>().ToList();
        }

        /// <summary>Body ::= Line Block? | Block</summary>
        public sealed partial class BodySyntax
        {
            /// <summary>
            /// The lines of the conditions, joined by AND: the first line, then the block's. A
            /// line that didn't parse is an <see cref="ErrorConditionSyntax"/>; its error is
            /// already reported.
            /// </summary>
            public ImmutableArray<ConditionLineSyntax> ConditionLines
            {
                get
                {
                    var lines = ImmutableArray.CreateBuilder<ConditionLineSyntax>();
                    Node? line = null, broken = null, block = null;
                    foreach (var child in Node.Children.OfType<Node>())
                    {
                        switch (child.Kind)
                        {
                            case Kind.Line when child.ErrorAtEnd() != null:
                                // A line the parser stopped in keeps what it read, and ends with the Error node.
                                line = child;
                                broken = child;
                                break;
                            case Kind.Line:
                                line = child;
                                break;
                            case Kind.Error when block == null:
                                broken = child;
                                break;
                            case Kind.Block:
                                block = child;
                                break;
                        }
                    }

                    if (broken != null)
                    {
                        var from = line?.Span.Start ?? broken.Span.Start;
                        lines.Add(new ErrorConditionSyntax(TextSpan.FromBounds(from, broken.Span.End)));
                    }
                    else if (line != null)
                    {
                        lines.Add(new LineSyntax(line));
                    }

                    foreach (var child in block?.Children.OfType<Node>() ?? Enumerable.Empty<Node>())
                    {
                        var inner = TreeReading.Lift(child);
                        lines.Add(inner.Kind == Kind.Line && inner.ErrorAtEnd() == null && !inner.Nodes(Kind.Error).Any()
                            ? new LineSyntax(inner)
                            : new ErrorConditionSyntax(child.Span));
                    }

                    if (lines.Count == 0)
                    {
                        lines.Add(new ErrorConditionSyntax(new TextSpan(Node.Span.Start, 0)));
                    }

                    return lines.ToImmutable();
                }
            }
        }

        /// <summary>Fix ::= 'fix' String FixBody?</summary>
        public sealed partial class FixSyntax
        {
            /// <summary>
            /// True when the fix has no action lines, so it is derived from the effect. A line
            /// that isn't an example is an action, even when it fails.
            /// </summary>
            public bool Derived
            {
                get
                {
                    var exampleFailed = false;
                    foreach (var line in TreeReading.FixLines(Node))
                    {
                        var (inner, _) = TreeReading.Unwrap(line);
                        if (TreeReading.FirstLeaf(line)?.Token is not { } first || first.IsKeyword("nonexample"))
                        {
                            continue;
                        }

                        if (first.IsKeyword("becomes") && exampleFailed)
                        {
                            // The 'becomes' block of an example whose first part failed.
                            exampleFailed = false;
                            continue;
                        }

                        exampleFailed = false;
                        if (first.IsKeyword("example"))
                        {
                            exampleFailed = inner.Kind != Kind.FixExample || inner.ErrorAtEnd() != null;
                            continue;
                        }

                        return false;
                    }

                    return true;
                }
            }
        }

        /// <summary>FixExample ::= 'example' ( String? FileName? CodeBlock | Integer ) NEWLINE 'becomes' FileName? CodeBlock</summary>
        public sealed partial class FixExampleSyntax
        {
            /// <summary>The first block's path, from <c>in "path"</c> before <c>becomes</c>.</summary>
            public Token? Path => Side(after: false).Path;

            /// <summary>The first block; null for <c>example N</c>, which takes the Nth of the body's examples.</summary>
            public Token? Before => Side(after: false).Code;

            /// <summary>The path after <c>becomes</c>: the document's once the fix has run.</summary>
            public Token? AfterPath => Side(after: true).Path;

            /// <summary>The block after <c>becomes</c>: the code once the fix has run.</summary>
            public Token? After => Side(after: true).Code;

            private (Token? Path, Token? Code) Side(bool after)
            {
                var becomes = false;
                Token? path = null, code = null;
                foreach (var child in Node.Children)
                {
                    switch (child)
                    {
                        case Leaf { Terminal: "'becomes'" }:
                            becomes = true;
                            break;
                        case Leaf { Terminal: "CodeBlock" } leaf when becomes == after:
                            code = leaf.Token;
                            break;
                        case Node { Kind: Kind.FileName } file when becomes == after:
                            path = file.Find("String")?.Token;
                            break;
                    }
                }

                return (path, code);
            }
        }

        /// <summary>GenericSuffix ::= '&lt;' ','* '&gt;' | '&lt;' TypeRef ( ',' TypeRef )* '&gt;'</summary>
        public sealed partial class GenericSuffixSyntax
        {
            /// <summary>The arity of an open generic suffix: <c>&lt;,&gt;</c> is 2. Zero for a closed one.</summary>
            public int OpenArity => TypeRefs.Count > 0 ? 0 : 1 + Node.FindAll("','").Count();
        }

        /// <summary>A type reference as written, without spaces: <c>System.Collections.Generic.List&lt;int&gt;</c>.</summary>
        public sealed partial class TypeRefSyntax
        {
            public override string ToString() => string.Join(".", NameParts);
        }

        public sealed partial class NamePartSyntax
        {
            public override string ToString()
            {
                var name = Identifier?.Text ?? "";
                return GenericSuffix switch
                {
                    null => name,
                    { OpenArity: > 0 } open => $"{name}<{new string(',', open.OpenArity - 1)}>",
                    { } closed => $"{name}<{string.Join(", ", closed.TypeRefs)}>",
                };
            }
        }

        /// <summary>A pattern as written, wildcards included: <c>Contoso.**.Infrastructure</c>.</summary>
        public sealed partial class PatternSyntax
        {
            /// <summary>Whether a part is <c>*</c> or <c>**</c>.</summary>
            public bool HasWildcards => PatternParts.Any(p => p.Choice is not RulesGrammar.NamePartSyntax);

            public override string ToString() => string.Join(".", PatternParts);
        }

        public sealed partial class PatternPartSyntax
        {
            public override string ToString() => Choice switch
            {
                NamePartSyntax name => name.ToString(),
                OneSegmentPatternPartSyntax => "*",
                AnySegmentsPatternPartSyntax => "**",
                null => "",
            };
        }
    }
}
