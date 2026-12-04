using System.Collections.Generic;
using System.Linq;
using Kind = Rules.Compiler.Language.RulesGrammar.Kind;
using Leaf = Rules.Compiler.Language.RulesGrammar.Leaf;
using Node = Rules.Compiler.Language.RulesGrammar.Node;

namespace Rules.Compiler.Language
{
    /// <summary>
    /// Reads the tree <see cref="RulesGrammar"/> builds: the lines of a rule, case or fix in
    /// the order they stand, and the Error and Misplaced nodes the parser puts in place of a
    /// line. SyntaxBuilder rewords the parser's errors in those lines; the Binder checks their
    /// order.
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
        /// For a line that failed after it read a part of the grammar, as a setting with more
        /// after it: that part, which the line is read as. Otherwise the line itself.
        /// </summary>
        public static Node Partial(Node line) =>
            line.Kind == Kind.Error && line.Children.Count > 0 && line.Children[0] is Node { Kind: not (Kind.Error or Kind.Misplaced) } read
                ? read
                : line;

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
            token.Kind == TokenKind.Keyword && token.Text is "forbid" or "require" or "restrict" or "fix" or "example" or "nonexample";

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
    }
}
