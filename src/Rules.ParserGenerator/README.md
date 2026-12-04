# Rules.ParserGenerator

A C# source generator that writes a parser from a W3C EBNF grammar. The parser is
predictive: it looks a fixed number of tokens ahead and never backtracks. It builds a
syntax tree with a typed view per production, and recovers from syntax errors line by
line. The generated code needs only the base class library.

It was written for the `.rules` language of this repository
([grammar/rules.ebnf](../../grammar/rules.ebnf)), and works for any grammar whose
tokens a lexer of your own produces.

## Use

Reference the package, add the grammar as an `AdditionalFiles` item, and mark a
top-level partial class:

```xml
<ItemGroup>
  <PackageReference Include="Rules.ParserGenerator" Version="0.1.0" PrivateAssets="all" />
  <AdditionalFiles Include="calc.ebnf" />
</ItemGroup>
```

```ebnf
File   ::= Line ( NEWLINE Line )*
Line   ::= /*: "a statement" */ 'let' Name '=' Number
         | 'print' Name
```

```csharp
using Rules.ParserGenerator;

[GeneratedParser("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
internal static partial class Calc
{
}
```

The lexer is yours. It produces `Calc.Token`s, which the generator writes, and ends the
list with an `EndOfFile` token: `new Calc.Token(Calc.TokenKind.Name, "x", new Calc.Span(start, length))`.
`Calc.Parse(tokens)` returns a `Result`: the tree's `Root` and the syntax errors in
`Diagnostics`. See [Tokens](#tokens) for what else the generator gives the lexer.

The generated code uses C# 9 features (target-typed conditional expressions). A project
on netstandard2.0 or .NET Framework needs `<LangVersion>9</LangVersion>` or later.

## The attribute

| Property    | Default | Meaning |
|-------------|---------|---------|
| `Grammar`   |         | The `AdditionalFiles` item's file name. |
| `Terminals` | none    | Productions the tokens implement. Each gets a `TokenKind` member. |
| `Lookahead` | 2       | How many tokens the parser looks ahead to choose an option. |
| `Unions`    | false   | Gives a choice of productions a union type. See [Unions](#unions). |

## Tokens

The generator writes these into the class, from the grammar:

- `TokenKind`: `EndOfFile`, `Error`, `Keyword`, `Punctuation`, and one member per named
  terminal. `NEWLINE`, `INDENT` and `DEDENT` become `Newline`, `Indent` and `Dedent`.
- `Span`, a readonly struct: a `Start` and a `Length` in the input, and the `End` after
  them. `Span.FromBounds(start, end)` makes one from two positions. Tokens, nodes and
  syntax errors each have a `Span`.
- `Token`, a readonly struct: its `Kind`, its `Text`, and its `Span`. Tokens compare by
  value. `Is(kind, text)`, `IsKeyword(text)` and
  `IsPunctuation(text)` test a token's kind and text together. `Describe()` gives the
  words a syntax error uses for a token ("Expected ..., found *this*").
- `Keywords`, the words the grammar quotes, and `Punctuation`, the other literals,
  longest first. `IsKeyword(word)` tests a word. A lexer reads a quoted word as a
  `Keyword` token and other quoted text as a `Punctuation` token.

A named terminal reads a token of its kind. A quoted literal such as `'let'` reads a
`Keyword` or `Punctuation` token whose `Text` is `let`. An identifier that happens to read
`let` doesn't match it.

`Span` and `Token` are partial, so a language can add to them in a file of its own. A
project that uses Roslyn can convert `Span` to and from Roslyn's `TextSpan`:

```csharp
internal static partial class Calc
{
    public readonly partial struct Span
    {
        public static implicit operator TextSpan(Span span) => new TextSpan(span.Start, span.Length);

        public static implicit operator Span(TextSpan span) => new Span(span.Start, span.Length);
    }
}
```

A partial part of `Token` can change how
errors name a token, with `partial void Describe(ref string description)`. The generator
writes a default description, and this method gets it and can replace it:

```csharp
internal static partial class Calc
{
    public readonly partial struct Token
    {
        partial void Describe(ref string description)
        {
            if (Kind == TokenKind.Name)
            {
                description = $"name '{Text}'";
            }
        }
    }
}
```

`Span`, `Token` and `TokenKind` are nested in the class, so they are as visible as the class.

## The grammar

W3C EBNF: `A ::= ...`, `|`, `?`, `*`, `+`, parentheses, quoted literals, and `/* */`
comments. Character classes (`[a-z]`, `#x20`) may appear in lexical productions only.
The production the grammar defines first is the start production: a whole input is one
of it. The generator ignores a production that the start production doesn't reach.

A comment of the form `/*: "a statement" */` names what a syntax error expects:

- at the start of a production's body, for the production;
- after a literal, a reference or a closing parenthesis, for that item.

Without one, the error lists the tokens: `Expected 'let' or 'print', found ...`.

## The tree

`Node` has a `Kind`, a `Span` and `Children`, which are `Node`s and `Leaf`s. A `Leaf`
holds a token and the terminal it was read as. Every token of the input is in the tree,
in order. Each production `X` also gets a `XSyntax` struct, a typed view of an `X` node:
`FileSyntax.From(result.Root)`.

## Unions

With `Unions = true`, a production whose options are all productions gets a union type
of their views. For `Line ::= Let | Print`, the generator writes
`union LineChoice(LetSyntax, PrintSyntax)` and gives `LineSyntax` a `Choice` property.
A switch over it must handle each option:

```csharp
string Show(Calc.LineSyntax line) => line.Choice switch
{
    Calc.LetSyntax let => "let " + let.Name!.Token.Text,
    Calc.PrintSyntax print => "print " + print.Name!.Token.Text,
    null => "broken",
};
```

`Choice` is null when the parser put an `Error` or `Misplaced` node in place of the
option. A production with a literal among its options, or the same option twice, gets
no union.

The generator also writes `union Syntax`, with a case for every production's view, and
`ErrorSyntax` and `MisplacedSyntax` for the nodes the parser puts in place of a line it
can't read or that stands in the wrong place. `Syntax.From(node)` gives any node its view,
so a switch over it covers every kind of node:

```csharp
string Name(Calc.Node node) => Calc.Syntax.From(node) switch
{
    Calc.ErrorSyntax error => "a broken line",
    Calc.MisplacedSyntax misplaced => "a misplaced line",
    Calc.FileSyntax => "a file",
    Calc.LineSyntax => "a line",
    Calc.LetSyntax => "a let",
    Calc.PrintSyntax => "a print",
};
```

`ErrorSyntax.Tokens` holds the broken line's tokens. `MisplacedSyntax.Line` is the line's
view, read as the line of the grammar it is.

Union types are a C# preview feature of the .NET 11 SDK: the project needs
`<LangVersion>preview</LangVersion>`. A target before .NET 11 lacks the types the
compiler needs for them (`IUnion` and `UnionAttribute`). The generator adds them to
the project when it can't find them.

## Errors and recovery

`NEWLINE`, `INDENT` and `DEDENT` are layout tokens. With them in `Terminals`, the parser
recovers from an error by lines:

- A production that only stands on a line of its own is a line. When one fails, the
  parser reports the error, keeps an `Error` node of the line's tokens, and skips to
  the line's end and the lines indented under it.
- A line that reads as a line of the grammar from somewhere else becomes a `Misplaced`
  node, with that line's tree inside it.
- A line followed by an indented block fails in its first part without losing the block.
  The parser reports the first part and still reads the block.
- A line where the start production can't go on, as a first line that nothing starts, is
  reported and skipped, and the parser reads the start production again after it. The
  error names what the start production starts with: its label, or else its first tokens.

Each error reads "Expected ..., found ...". A token of kind `Error` is one the lexer has
reported, so the parser reports no error after it on the same line.

## Build errors

| ID    | Meaning |
|-------|---------|
| PG001 | No `AdditionalFiles` item has the grammar's name. |
| PG002 | The grammar can't be read, defines no productions, or names a production it doesn't define. |
| PG003 | `Lookahead` tokens don't decide a choice. The message names the production and the options that start alike. |
| PG004 | The class isn't a top-level partial class. |
| PG005 | `Lookahead` is below 1. |
| PG006 | A warning: a choice has an option named `Choice`, which the view already has a property for. That production gets no union. |
| PG007 | A `Terminals` entry is listed twice, or is named `EndOfFile`, `Error`, `Keyword` or `Punctuation`. |

## Future

- **Infer `Terminals`.** The generator could read the tokens from the grammar. The shape of a
  production doesn't tell a token apart: `Identifier ::= '@'? IdentStart IdentPart*` and
  `Prelude ::= 'prelude' String? CodeBlock` both hold a literal and references to productions
  with character classes. XPath 3.1 lists its tokens in a section of their own (A.2.1
  Terminal Symbols), and a grammar here could mark such a section for the generator to read.
  The productions there that a syntactic production refers to would be the terminals. The
  rest would be helpers with no `TokenKind` member.
- **Choose `Lookahead`.** A tool could find the smallest lookahead that decides every
  choice of a grammar, by checking each count from 1 up until PG003 reports nothing. It could
  also list the choices that need more than one token, as `LookaheadTests` does for the rules
  grammar.
