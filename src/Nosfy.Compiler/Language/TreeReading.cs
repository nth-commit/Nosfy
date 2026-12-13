using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.Text;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Leaf = Nosfy.Compiler.Language.NosfyGrammar.Leaf;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// Reads the tree <see cref="NosfyGrammar"/> builds: the lines of a rule, case or fix in
    /// the order they stand, the Error and Misplaced nodes the parser puts in place of a line,
    /// and the header, which the parser may have stopped in. <c>Reword</c> words the parser's
    /// errors in those lines; the Binder checks their order.
    /// </summary>
    internal static class TreeReading
    {
        /// <summary>A misplaced line's own node, and the Misplaced node around it.</summary>
        public static (Node Node, Node? Misplaced) Unwrap(Node node)
        {
            node = Lift(node);
            return node.Kind == Kind.Misplaced && node.Children.OfType<Node>().FirstOrDefault() is { } inner ? (inner, node) : (node, null);
        }

        /// <summary>
        /// The Error or Misplaced node a line's node holds when the line was recovered inside
        /// it, as a SelectorItem holding the Example that failed.
        /// </summary>
        public static Node Lift(Node node) =>
            node.Children.Count == 1 && node.Children[0] is Node { Kind: Kind.Error or Kind.Misplaced } inner ? inner : node;

        public static Leaf? FirstLeaf(Node node)
        {
            foreach (var child in node.Children)
            {
                var leaf = child as Leaf ?? (child is Node inner ? FirstLeaf(inner) : null);
                if (leaf != null)
                {
                    return leaf;
                }
            }

            return null;
        }

        public static Token FirstToken(Node node) => FirstLeaf(node)!.Token;

        /// <summary>The node's leaves, in the order they stand in the text.</summary>
        public static IEnumerable<Leaf> Leaves(Node node) =>
            node.Children.SelectMany(c => c is Node inner ? Leaves(inner) : new[] { (Leaf)c });

        /// <summary>
        /// The start of the node's first token at or after <paramref name="position"/>: where a
        /// missing part is. The position itself when the node has none.
        /// </summary>
        public static int NextStart(Node node, int position) =>
            Leaves(node).Select(l => l.Token.Span.Start).Where(s => s >= position).DefaultIfEmpty(position).First();

        /// <summary>An empty token where a part is missing.</summary>
        public static Token Missing(TokenKind kind, int position) => new Token(kind, "", new TextSpan(position, 0));

        /// <summary>The Error node of a line's first part, before the block indented under it.</summary>
        public static Node? HeaderError(Node node)
        {
            foreach (var child in node.Children)
            {
                if (child is Leaf { Terminal: "INDENT" })
                {
                    return null;
                }

                if (child is Node { Kind: Kind.Error } error)
                {
                    return error;
                }
            }

            return null;
        }

        public static bool IsSetting(Token token) =>
            token.Kind == TokenKind.Keyword && token.Text is "severity" or "category" or "message" or "because" or "help";

        public static bool StartsBodyLine(Token token) =>
            token.Kind == TokenKind.Keyword && token.Text is "forbid" or "require" or "fix" or "example" or "nonexample";

        /// <summary>
        /// The lines of a rule's or case's block, in order: settings, cases, the lines of its
        /// body, and the lines the parser couldn't read or read out of place.
        /// </summary>
        public static IEnumerable<Node> BlockLines(Node node)
        {
            var inBlock = false;
            foreach (var child in node.Children)
            {
                if (child is Leaf leaf)
                {
                    inBlock |= leaf.Terminal == "INDENT";
                    continue;
                }

                var inner = (Node)child;
                if (!inBlock)
                {
                    continue;
                }

                if (inner.Kind == Kind.RuleBody)
                {
                    foreach (var line in inner.Children.OfType<Node>())
                    {
                        yield return line;
                    }
                }
                else
                {
                    yield return inner;
                }
            }
        }

        /// <summary>The lines of a fix's block: actions, examples, and the lines the parser couldn't read or read out of place.</summary>
        public static IEnumerable<Node> FixLines(Node fix)
        {
            foreach (var child in fix.Children.OfType<Node>())
            {
                if (child.Kind == Kind.FixBody)
                {
                    foreach (var line in child.Children.OfType<Node>())
                    {
                        yield return line;
                    }
                }
                else if (child.Kind is Kind.Error or Kind.Misplaced)
                {
                    yield return child;
                }
            }
        }

        /// <summary>
        /// The file's lines in order: the header, the aliases and items of the file's body, and
        /// the lines the parser couldn't read or read out of place.
        /// </summary>
        public static IEnumerable<Node> FileLines(NosfyGrammar.FileSyntax file) =>
            file.Node.Children.OfType<Node>().SelectMany(c => c.Kind == Kind.FileBody ? c.Children.OfType<Node>() : new[] { c });

        /// <summary>
        /// The rule set's namespace and version, from the file's first line, and that line. A
        /// header the parser stopped in gives the parts it has, with an empty part where a name
        /// is missing. The namespace is null without one, and the line is null when the first
        /// line isn't a header.
        /// </summary>
        /// <returns>The span is the namespace's; null without one.</returns>
        public static (string? Namespace, TextSpan? Span, Token? Version, Node? Line) ReadHeader(NosfyGrammar.FileSyntax file)
        {
            if (file.Lines.Count == 0 || file.Lines[0].Value is not NosfyGrammar.HeaderSyntax header)
            {
                return (null, null, null, null);
            }

            // Header ::= 'namespace' QualifiedName ( 'version' Integer )? | 'version' Integer
            var node = header.Node;
            if (node.ErrorAtEnd() == null)
            {
                var name = header.Choice?.Value switch
                {
                    NosfyGrammar.NamespaceHeaderSyntax named => named.QualifiedName,
                    _ => null,
                };
                return (
                    name == null ? null : string.Join(".", name.Identifiers.Select(i => i.Text)),
                    name?.Node.Span,
                    node.Find("Integer")?.Token,
                    node);
            }

            var tokens = Leaves(node).Select(l => l.Token).ToList();
            if (tokens[0].IsKeyword("version"))
            {
                return (null, null, tokens.Count > 1 && tokens[1].Kind == TokenKind.Integer ? tokens[1] : Missing(TokenKind.Integer, tokens[0].Span.End), node);
            }

            var i = 1;
            var end = tokens[0].Span.End;
            var nameStart = NextStart(node, end);
            var parts = new List<string>();
            while (true)
            {
                if (i < tokens.Count && tokens[i].Kind == TokenKind.Identifier)
                {
                    parts.Add(tokens[i].Text);
                    end = tokens[i++].Span.End;
                }
                else
                {
                    parts.Add("");
                    break;
                }

                if (i < tokens.Count && tokens[i].IsPunctuation("."))
                {
                    end = tokens[i++].Span.End;
                    continue;
                }

                break;
            }

            Token? version = null;
            if (i < tokens.Count && tokens[i].IsKeyword("version"))
            {
                version = i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Integer ? tokens[i + 1] : Missing(TokenKind.Integer, tokens[i].Span.End);
            }

            return (string.Join(".", parts), TextSpan.FromBounds(nameStart, Math.Max(nameStart, end)), version, node);
        }

        /// <summary>
        /// The line that follows a case's <c>'message'</c> when its string is missing: the
        /// parser's error for the message, which isn't one of the case's lines.
        /// </summary>
        public static Node? BrokenMessage(Node @case)
        {
            var keyword = @case.Find("'message'");
            return keyword != null && @case.Find("String") == null
                ? @case.Children.SkipWhile(c => c != keyword).Skip(1).FirstOrDefault() as Node
                : null;
        }

        /// <summary>
        /// Whether a line or block failed: it holds a line the parser couldn't read, or one it
        /// read out of place and reported. An empty Error where a rule's or case's block ended
        /// early isn't a failure: it is the missing effect or case, which the Binder reports.
        /// </summary>
        public static bool Failed(Node node) =>
            node.Children.Any(c => c is Node inner
                && ((inner.Kind == Kind.Error && !(inner.Children.Count == 0 && NosfyGrammar.EndsBlock(node, inner)))
                    || (inner.Kind == Kind.Misplaced && !(inner.Children.FirstOrDefault() is Node line && NosfyGrammar.IsRuleLine(node.Kind, line.Kind)))
                    || Failed(inner)));

        /// <summary>The keyword a node starts with.</summary>
        public static Token Keyword(Node node) => ((Leaf)node.Children[0]).Token;

        /// <summary>The modifier keyword in a node that holds a Modifier, as written; null when the parser found none.</summary>
        public static string? ModifierText(Node node) =>
            node.First(Kind.Modifier) is { } modifier && (modifier.First(Kind.ModifierKeyword) ?? modifier.First(Kind.Access)) is { } value ? value.Words() : null;
    }
}
