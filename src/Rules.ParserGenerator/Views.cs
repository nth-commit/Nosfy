using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace Rules.ParserGenerator
{
    /// <summary>
    /// The typed tree a grammar gets: what each production's view holds, and the names of the
    /// types the generator writes for it. The shape of a production decides it:
    /// <list type="bullet">
    /// <item>A choice of keywords (<c>Severity ::= 'error' | 'warning'</c>) is a <see cref="KeywordShape"/>: an enum.</item>
    /// <item>
    /// A choice whose options can each be named is a <see cref="CaseShape"/>: a union with a case
    /// per option. An option that is one production or terminal is that view, enum or token.
    /// Another option is named by its leading keywords, or by a <c>/*= Name */</c> comment after it,
    /// and gets a view of its own.
    /// </item>
    /// <item>
    /// Anything else is a <see cref="FieldShape"/>: a property per production and terminal it reads.
    /// A choice whose options differ only in their leading keywords
    /// (<c>Locate ::= 'in' OrExpr | 'at' OrExpr</c>) is one too, with an enum Kind for the keyword.
    /// A production whose productions stand on lines of their own
    /// (<c>Block ::= INDENT Line ( NEWLINE Line )* DEDENT</c>) also gets its <see cref="LineList"/>.
    /// </item>
    /// </list>
    /// </summary>
    internal sealed class Views
    {
        private const string Newline = "NEWLINE";
        private const string Indent = "INDENT";
        private const string Dedent = "DEDENT";

        /// <summary>The property of a view that lists its node's lines.</summary>
        public const string LinesProperty = "Lines";

        /// <summary>Member names every view has, which a field can't take.</summary>
        private static readonly HashSet<string> ViewMembers = new HashSet<string>(StringComparer.Ordinal)
        {
            "Node", "From", "Choice", "Value", "Read", "Equals", "GetHashCode", "GetType", "ToString",
        };

        /// <summary>Types the generator always writes into the class.</summary>
        public static readonly ImmutableArray<string> FixedTypes = ImmutableArray.Create(
            "TokenKind", "Span", "Token", "Kind", "Element", "Leaf", "Node", "Diagnostic", "Result",
            "ErrorSyntax", "MisplacedSyntax", "Syntax", "Failure", "Parser", "Keywords", "Punctuation");

        private readonly GrammarFile _file;
        private readonly ImmutableHashSet<string> _terminals;
        private readonly Dictionary<string, ImmutableArray<Keyword>?> _keywords = new Dictionary<string, ImmutableArray<Keyword>?>(StringComparer.Ordinal);

        /// <summary>The productions that stand on lines of their own in each production.</summary>
        private readonly IReadOnlyDictionary<string, LineTargets> _lines;

        private Views(GrammarFile file, ImmutableArray<string> productions, ImmutableHashSet<string> terminals, string className, IReadOnlyDictionary<string, LineTargets> lines)
        {
            _file = file;
            _terminals = terminals;
            _lines = lines;
            Productions = productions;
            Tokens = terminals.Where(t => t is not (Newline or Indent or Dedent)).OrderBy(t => t, StringComparer.Ordinal).ToImmutableArray();

            var reserved = new HashSet<string>(FixedTypes, StringComparer.Ordinal) { className };
            var shapes = ImmutableDictionary.CreateBuilder<string, Shape>(StringComparer.Ordinal);
            foreach (var production in productions)
            {
                shapes[production] = ShapeOf(production, reserved);
            }

            Shapes = shapes.ToImmutable();
            Clashes = FindClashes(reserved);
        }

        /// <summary>The syntactic productions, in ordinal order.</summary>
        public ImmutableArray<string> Productions { get; }

        /// <summary>The terminals that get a typed token: every one but the layout tokens.</summary>
        public ImmutableArray<string> Tokens { get; }

        /// <summary>Each production's shape.</summary>
        public ImmutableDictionary<string, Shape> Shapes { get; }

        /// <summary>Names that more than one generated type would take; the generator writes nothing then.</summary>
        public ImmutableArray<string> Clashes { get; }

        /// <param name="lines">The productions that stand on lines of their own in each production, as the parser reads them.</param>
        public static Views Build(GrammarFile file, ImmutableArray<string> productions, ImmutableHashSet<string> terminals, string className, IReadOnlyDictionary<string, LineTargets> lines) =>
            new Views(file, productions, terminals, className, lines);

        /// <summary>The class a terminal's tokens get: <c>Identifier</c> gives <c>IdentifierToken</c>.</summary>
        public static string TokenType(string terminal) => Emitter.KindName(terminal) + "Token";

        /// <summary>The C# name of a keyword or of keywords one after another: <c>'upper_snake'</c> gives UpperSnake, <c>'local' 'function'</c> LocalFunction.</summary>
        public static string Pascal(IEnumerable<string> words)
        {
            var result = new StringBuilder();
            foreach (var word in words)
            {
                foreach (var part in word.Split(new[] { '_' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    result.Append(char.ToUpperInvariant(part[0])).Append(part.Substring(1));
                }
            }

            return result.ToString();
        }

        /// <summary>The type a field of <paramref name="name"/> holds: a token, an enum, or a view.</summary>
        public string FieldType(string name) =>
            _terminals.Contains(name) ? TokenType(name)
            : Shapes[name] is KeywordShape keywords ? keywords.Enum
            : name + "Syntax";

        // ------------------------------------------------------------ shapes

        private Shape ShapeOf(string production, HashSet<string> reserved)
        {
            var body = _file.Productions[production];
            if (KeywordsOf(production) is { } keywords)
            {
                return new KeywordShape(reserved.Contains(production) ? production + "Keyword" : production, keywords);
            }

            if (body.Value is Alternatives alternatives)
            {
                if (SharedRemainder(production, alternatives) is { } shape)
                {
                    return shape;
                }

                if (Cases(production, alternatives) is { } cases)
                {
                    return new CaseShape(production + "Choice", cases);
                }
            }

            return Fields(production, body, production, _lines.TryGetValue(production, out var lines) ? lines : null);
        }

        /// <summary>
        /// The keywords a production is a choice of, with those of the keyword choices it names
        /// as options: <c>Modifier ::= Accessibility | 'static'</c> holds Accessibility's keywords
        /// and 'static'. Null for a production that isn't a choice of keywords.
        /// </summary>
        private ImmutableArray<Keyword>? KeywordsOf(string production)
        {
            if (_keywords.TryGetValue(production, out var known))
            {
                return known;
            }

            // A production that refers to itself is no choice of keywords.
            _keywords[production] = null;
            if (_file.Productions[production].Value is not Alternatives alternatives)
            {
                return null;
            }

            var result = new List<Keyword>();
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var option = alternatives.Options[i];
                if (Words(option) is { } words)
                {
                    result.Add(new Keyword(NameOf(alternatives, i) ?? Pascal(words), words));
                }
                else if (option.Value is Reference reference
                    && !_terminals.Contains(reference.Name)
                    && _file.Productions.ContainsKey(reference.Name)
                    && KeywordsOf(reference.Name) is { } nested)
                {
                    result.AddRange(nested);
                }
                else
                {
                    return null;
                }
            }

            if (result.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() != result.Count
                || result.Select(k => string.Join(" ", k.Words)).Distinct(StringComparer.Ordinal).Count() != result.Count)
            {
                return null;
            }

            var keywords = result.ToImmutableArray();
            _keywords[production] = keywords;
            return keywords;
        }

        /// <summary>
        /// A choice whose options are the same after their leading keywords:
        /// <c>Locate ::= 'in' OrExpr Locate? | 'at' OrExpr Locate?</c>. Its view holds the
        /// keywords as a Kind and the rest as fields.
        /// </summary>
        private Shape? SharedRemainder(string production, Alternatives alternatives)
        {
            string? rest = null;
            var keywords = new List<Keyword>();
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var items = Items(alternatives.Options[i]);
                var leading = items.TakeWhile(item => item.Value is Literal literal && Emitter.IsKeyword(literal.Text)).Count();
                if (leading == 0 || leading == items.Length)
                {
                    return null;
                }

                var remainder = GrammarAnalysis.Render(new Sequence(items.Skip(leading).ToImmutableArray()));
                if (rest != null && rest != remainder)
                {
                    return null;
                }

                rest = remainder;
                var words = items.Take(leading).Select(item => ((Literal)item.Value!).Text).ToImmutableArray();
                keywords.Add(new Keyword(NameOf(alternatives, i) ?? Pascal(words), words));
            }

            if (keywords.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() != keywords.Count)
            {
                return null;
            }

            var first = new Sequence(Items(alternatives.Options[0]).Skip(keywords[0].Words.Length).ToImmutableArray());
            var fields = Fields(production, first, production);
            return fields with { Kind = new KindGroup(production + "Kind", keywords.ToImmutableArray()), Node = _file.Productions[production] };
        }

        /// <summary>
        /// A case per option, or null when an option can't be named or two options are alike.
        /// An option without a <c>/*= Name */</c> comment is named by its first keyword; options
        /// that share it are named by more of their leading keywords and productions:
        /// <c>'add' 'attribute' ... | 'add' Modifier</c> gives AddAttribute and AddModifier.
        /// </summary>
        private ImmutableArray<Case>? Cases(string production, Alternatives alternatives)
        {
            var named = new List<(int Option, List<string> Parts, int Used)>();
            var names = new string?[alternatives.Options.Length];
            var direct = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var option = alternatives.Options[i];
                if (option.Value is Reference reference)
                {
                    if (!direct.Add(reference.Name))
                    {
                        return null;
                    }

                    continue;
                }

                if (NameOf(alternatives, i) is { } name)
                {
                    names[i] = name;
                    continue;
                }

                var items = Items(option);
                if (items[0].Value is not Literal { Text: var first } || !Emitter.IsKeyword(first))
                {
                    return null;
                }

                var parts = new List<string>();
                foreach (var item in items)
                {
                    if (item.Value is Literal literal && Emitter.IsKeyword(literal.Text))
                    {
                        parts.Add(Pascal(new[] { literal.Text }));
                    }
                    else if (item.Value is Reference r)
                    {
                        parts.Add(r.Name);
                    }
                    else
                    {
                        break;
                    }
                }

                named.Add((i, parts, 1));
            }

            // Options that would share a name take one more part of their start, until no two do.
            while (true)
            {
                var clashing = named
                    .GroupBy(n => string.Concat(n.Parts.Take(n.Used)), StringComparer.Ordinal)
                    .Where(g => g.Count() > 1)
                    .SelectMany(g => g)
                    .ToList();
                if (clashing.Count == 0)
                {
                    break;
                }

                foreach (var option in clashing)
                {
                    if (option.Used == option.Parts.Count)
                    {
                        return null;
                    }

                    named[named.IndexOf(option)] = (option.Option, option.Parts, option.Used + 1);
                }
            }

            foreach (var (option, parts, used) in named)
            {
                names[option] = string.Concat(parts.Take(used));
            }

            if (names.Where(n => n != null).Distinct(StringComparer.Ordinal).Count() != names.Count(n => n != null))
            {
                return null;
            }

            var starts = alternatives.Options.Select(Start).ToList();
            var cases = ImmutableArray.CreateBuilder<Case>();
            for (var i = 0; i < alternatives.Options.Length; i++)
            {
                var option = alternatives.Options[i];
                var test = Test(starts, i);
                if (option.Value is Reference reference)
                {
                    cases.Add(new Case(reference.Name, null, test, GrammarAnalysis.Render(option)));
                }
                else
                {
                    var type = names[i] + production + "Syntax";
                    cases.Add(new Case(null, Fields(production, option, names[i] + production) with { Type = type }, test, GrammarAnalysis.Render(option)));
                }
            }

            return cases.ToImmutable();
        }

        /// <summary>What a node of the option starts with: its leading literals and references.</summary>
        private static ImmutableArray<string> Start(GrammarNode option) =>
            Items(option)
                .TakeWhile(item => item.Value is Literal or Reference)
                .Select(item => item.Value is Literal literal ? $"'{literal.Text}'" : ((Reference)item.Value!).Name)
                .ToImmutableArray();

        /// <summary>The shortest part of option <paramref name="i"/>'s start that no other option starts with.</summary>
        private static ImmutableArray<string> Test(List<ImmutableArray<string>> starts, int i)
        {
            var start = starts[i];
            for (var length = 1; length < start.Length; length++)
            {
                var prefix = start.Take(length);
                if (!starts.Where((other, j) => j != i && other.Length >= length && other.Take(length).SequenceEqual(prefix)).Any())
                {
                    return start.Take(length).ToImmutableArray();
                }
            }

            return start;
        }

        /// <summary>
        /// A view's properties: one for each production and terminal the expression reads, a Kind
        /// for a choice of keywords in it, and a bool for each optional keyword. With
        /// <paramref name="lines"/>, a Lines list of the node's lines, which takes the place of
        /// a field named Lines for a production that stands on them.
        /// </summary>
        private FieldShape Fields(string production, GrammarNode node, string owner, LineTargets? lines = null)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            Count(node, counts, order);

            var taken = new HashSet<string>(ViewMembers, StringComparer.Ordinal);
            LineList? lineList = null;
            if (lines != null)
            {
                taken.Add(LinesProperty);
                lineList = new LineList(production + "Line", lines.Targets, lines.AtStart);
            }

            var fields = ImmutableArray.CreateBuilder<Field>();
            foreach (var name in order)
            {
                if (name is Newline or Indent or Dedent)
                {
                    continue;
                }

                var many = counts[name] > 1;
                var field = many ? Plural(name) : name;
                if (lineList != null && field == LinesProperty && lineList.Targets.Contains(name))
                {
                    // The lines list holds them.
                    continue;
                }

                fields.Add(new Field(Free(field, taken), name, many));
            }

            KindGroup? kind = null;
            var groups = Groups(node).ToList();
            if (groups.Count == 1 && taken.Add("Kind"))
            {
                kind = new KindGroup(owner + "Kind", groups[0]);
            }

            var flags = ImmutableArray.CreateBuilder<Flag>();
            foreach (var keyword in OptionalKeywords(node))
            {
                var name = Pascal(new[] { keyword });
                if (taken.Add(name))
                {
                    flags.Add(new Flag(name, $"'{keyword}'"));
                }
            }

            return new FieldShape(production + "Syntax", fields.ToImmutable(), kind, flags.ToImmutable()) { Lines = lineList, Node = node };
        }

        /// <summary>A property name not yet taken: <paramref name="name"/>, or it with "Part" after it.</summary>
        private static string Free(string name, HashSet<string> taken)
        {
            var result = name;
            while (!taken.Add(result))
            {
                result += "Part";
            }

            return result;
        }

        /// <summary>The choices of keywords in an expression, outside its repeats: <c>( 'forbid' | 'require' )</c>.</summary>
        private IEnumerable<ImmutableArray<Keyword>> Groups(GrammarNode node)
        {
            switch (node)
            {
                case Alternatives alternatives:
                    var keywords = new List<Keyword>();
                    for (var i = 0; i < alternatives.Options.Length; i++)
                    {
                        if (Words(alternatives.Options[i]) is not { } words)
                        {
                            keywords = null;
                            break;
                        }

                        keywords.Add(new Keyword(NameOf(alternatives, i) ?? Pascal(words), words));
                    }

                    if (keywords != null && keywords.Select(k => k.Name).Distinct(StringComparer.Ordinal).Count() == keywords.Count)
                    {
                        yield return keywords.ToImmutableArray();
                    }
                    else
                    {
                        foreach (var option in alternatives.Options)
                        {
                            foreach (var group in Groups(option))
                            {
                                yield return group;
                            }
                        }
                    }

                    break;
                case Sequence sequence:
                    foreach (var item in sequence.Items)
                    {
                        foreach (var group in Groups(item))
                        {
                            yield return group;
                        }
                    }

                    break;
                case Optional optional:
                    foreach (var group in Groups(optional.Item))
                    {
                        yield return group;
                    }

                    break;
            }
        }

        /// <summary>The keywords an expression reads or not: <c>'contains'?</c>.</summary>
        private static IEnumerable<string> OptionalKeywords(GrammarNode node) => Items(node)
            .Select(item => item.Value is Optional { Item.Value: Literal literal } && Emitter.IsKeyword(literal.Text) ? literal.Text : null)
            .Where(k => k != null)
            .Select(k => k!);

        /// <summary>The keywords an option is, one after another; null when it holds anything else.</summary>
        private static ImmutableArray<string>? Words(GrammarNode option)
        {
            var words = ImmutableArray.CreateBuilder<string>();
            foreach (var item in Items(option))
            {
                if (item.Value is not Literal literal || !Emitter.IsKeyword(literal.Text))
                {
                    return null;
                }

                words.Add(literal.Text);
            }

            return words.ToImmutable();
        }

        private static ImmutableArray<GrammarNode> Items(GrammarNode node) =>
            node.Value is Sequence sequence ? sequence.Items : ImmutableArray.Create(node);

        private static string? NameOf(Alternatives alternatives, int option) =>
            alternatives.Names.IsDefault ? null : alternatives.Names[option];

        // ------------------------------------------------------------ names

        /// <summary>Every type name the views take, and the ones more than one would take.</summary>
        private ImmutableArray<string> FindClashes(HashSet<string> reserved)
        {
            var names = new List<string>();
            names.AddRange(Tokens.Select(TokenType));
            foreach (var production in Productions)
            {
                names.Add(production + "Syntax");
                switch (Shapes[production])
                {
                    case KeywordShape keywords:
                        names.Add(keywords.Enum);
                        break;
                    case CaseShape cases:
                        names.Add(cases.Union);
                        names.AddRange(cases.Cases.Where(c => c.View != null).Select(c => c.View!.Type));
                        names.AddRange(cases.Cases.Where(c => c.View?.Kind != null).Select(c => c.View!.Kind!.Enum));
                        break;
                    case FieldShape fields:
                        if (fields.Kind != null)
                        {
                            names.Add(fields.Kind.Enum);
                        }

                        if (fields.Lines != null)
                        {
                            names.Add(fields.Lines.Union);
                        }

                        break;
                }
            }

            return names
                .GroupBy(n => n, StringComparer.Ordinal)
                .Where(g => g.Count() > 1 || reserved.Contains(g.Key))
                .Select(g => g.Key)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToImmutableArray();
        }

        /// <summary>How many times each name can occur in one match of the node, 2 standing for more than one, and the names in order.</summary>
        private static void Count(GrammarNode node, Dictionary<string, int> into, List<string> order)
        {
            foreach (var pair in Counts(node))
            {
                into[pair.Key] = Math.Min(2, pair.Value);
            }

            foreach (var name in Names(node))
            {
                if (!order.Contains(name))
                {
                    order.Add(name);
                }
            }
        }

        private static Dictionary<string, int> Counts(GrammarNode node)
        {
            var result = new Dictionary<string, int>(StringComparer.Ordinal);
            switch (node)
            {
                case Reference r:
                    result[r.Name] = 1;
                    break;
                case Sequence s:
                    foreach (var item in s.Items)
                    {
                        foreach (var pair in Counts(item))
                        {
                            result[pair.Key] = (result.TryGetValue(pair.Key, out var n) ? n : 0) + pair.Value;
                        }
                    }

                    break;
                case Alternatives a:
                    foreach (var option in a.Options)
                    {
                        foreach (var pair in Counts(option))
                        {
                            result[pair.Key] = Math.Max(result.TryGetValue(pair.Key, out var n) ? n : 0, pair.Value);
                        }
                    }

                    break;
                case Optional o:
                    return Counts(o.Item);
                case Repeat r:
                    foreach (var pair in Counts(r.Item))
                    {
                        result[pair.Key] = 2;
                    }

                    break;
            }

            return result;
        }

        private static IEnumerable<string> Names(GrammarNode node) => node switch
        {
            Reference r => new[] { r.Name },
            _ => node.Children.SelectMany(Names),
        };

        private static string Plural(string name) =>
            name.EndsWith("s", StringComparison.Ordinal) || name.EndsWith("x", StringComparison.Ordinal) ? name + "es"
            : name.EndsWith("y", StringComparison.Ordinal) && name.Length > 1 && "aeiou".IndexOf(name[name.Length - 2]) < 0 ? name.Substring(0, name.Length - 1) + "ies"
            : name + "s";
    }

    /// <summary>What a production's view holds.</summary>
    internal union Shape(KeywordShape, CaseShape, FieldShape);

    /// <summary>A choice of keywords: an enum named <paramref name="Enum"/>, and a Value on the view.</summary>
    internal sealed record KeywordShape(string Enum, ImmutableArray<Keyword> Keywords);

    /// <summary>A choice of named options: a union named <paramref name="Union"/>, and a Choice on the view.</summary>
    internal sealed record CaseShape(string Union, ImmutableArray<Case> Cases);

    /// <summary>
    /// An option of a <see cref="CaseShape"/>: a production or terminal (<paramref name="Target"/>)
    /// whose view, enum or token is the case, or a <paramref name="View"/> of its own.
    /// </summary>
    /// <param name="Test">What the option's node starts with, a literal (<c>'add'</c>) or a name per child.</param>
    /// <param name="Text">The option, as the grammar has it.</param>
    internal sealed record Case(string? Target, FieldShape? View, ImmutableArray<string> Test, string Text);

    /// <summary>A view of type <paramref name="Type"/> with a property per field, a Kind, and a bool per flag.</summary>
    internal sealed record FieldShape(string Type, ImmutableArray<Field> Fields, KindGroup? Kind, ImmutableArray<Flag> Flags)
    {
        /// <summary>The list of the node's lines, for a production whose productions stand on lines of their own.</summary>
        public LineList? Lines { get; init; }

        /// <summary>The expression the view reads: the production's, or its option's.</summary>
        public GrammarNode Node { get; init; }
    }

    /// <summary>
    /// The productions that stand on lines of their own in a production, as the parser reads
    /// them, in the order they first occur. The parser puts an Error or Misplaced node where
    /// such a line fails.
    /// </summary>
    /// <param name="AtStart">Whether the production starts with one, as File starts with its header.</param>
    internal sealed record LineTargets(ImmutableArray<string> Targets, bool AtStart);

    /// <summary>
    /// A view's Lines: its node's lines in order, each a case of a union named
    /// <paramref name="Union"/> of the views of <paramref name="Targets"/>, ErrorSyntax and MisplacedSyntax.
    /// </summary>
    internal sealed record LineList(string Union, ImmutableArray<string> Targets, bool AtStart);

    /// <summary>A property named <paramref name="Name"/> for the production or terminal <paramref name="Target"/>; a list when <paramref name="Many"/>.</summary>
    internal sealed record Field(string Name, string Target, bool Many);

    /// <summary>A Kind property, of an enum named <paramref name="Enum"/>, for a choice of keywords inside an expression.</summary>
    internal sealed record KindGroup(string Enum, ImmutableArray<Keyword> Keywords);

    /// <summary>A bool property: whether the node holds the keyword <paramref name="Terminal"/>.</summary>
    internal sealed record Flag(string Name, string Terminal);

    /// <summary>An enum member named <paramref name="Name"/> for a keyword or keywords one after another.</summary>
    internal sealed record Keyword(string Name, ImmutableArray<string> Words);
}
