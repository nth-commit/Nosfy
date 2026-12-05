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
Line   ::= 'let' Name '=' Number
         | 'print' Name
```

```csharp
using Rules.ParserGenerator;

[GeneratedParser("calc.ebnf", Terminals = new[] { "Name", "Number", "NEWLINE" })]
internal static partial class Calc
{
    private static partial string? ExpectedLabel(Expectation at) => at switch
    {
        Kind.Line => "a statement",
        _ => null,
    };

    private static partial string? FoundLabel(Token token) => null;
}
```

The class implements the two methods that word a syntax error (see
[Wording errors](#wording-errors)). A grammar with nothing to say returns null from both.

The lexer is yours. It produces `Calc.Token`s, which the generator writes, and ends the
list with an `EndOfFile` token: `new Calc.Token(Calc.TokenKind.Name, "x", new Calc.Span(start, length))`.
`Calc.Parse(tokens)` returns a `Result`: the tree's `Root` and the syntax errors in
`Diagnostics`. See [Tokens](#tokens) for what else the generator gives the lexer.

The generated code uses union types, a C# preview feature of the .NET 11 SDK: the project
needs `<LangVersion>preview</LangVersion>`. A target before .NET 11 lacks the types the
compiler needs for unions (`IUnion` and `UnionAttribute`), and the generator adds them to
the project when it can't find them.

## The attributes

`[GeneratedParser]` writes the token types, a parser and a typed syntax tree.
`[GeneratedLexer]` writes the token types alone, for a class whose parser is hand-written:
`TokenKind`, `Token`, `Span`, `Keywords` and `Punctuation` (see [Tokens](#tokens)).
`GeneratedParserAttribute` derives from `GeneratedLexerAttribute`, so it takes every
option the lexer attribute takes. A class has one of them.

| Property    | Attribute | Default | Meaning |
|-------------|-----------|---------|---------|
| `Grammar`   | both      |         | The `AdditionalFiles` item's file name. |
| `Terminals` | both      | none    | Productions the tokens implement. Each gets a `TokenKind` member. |
| `Lookahead` | parser    | 2       | How many tokens the parser looks ahead to choose an option. |

Neither attribute writes a lexer yet: the lexer that turns text into tokens is yours.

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
  words a syntax error uses for a token ("Expected ..., found *this*"): the parser
  class's `FoundLabel`, or the generator's words when that gives null.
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

`Span`, `Token` and `TokenKind` are nested in the class, so they are as visible as the class.

## The grammar

W3C EBNF: `A ::= ...`, `|`, `?`, `*`, `+`, parentheses, quoted literals, and `/* */`
comments. Character classes (`[a-z]`, `#x20`) may appear in lexical productions only.
The production the grammar defines first is the start production: a whole input is one
of it. The generator ignores a production that the start production doesn't reach.

A comment of the form `/*= Name */` after an option of a choice names the option in the
typed tree (see [Options](#options)): `'(' Line ')' /*= Parenthesized */`.

Other comments are documentation. They change nothing the parser does, and land only in
the generated code's doc comments:

- The comments after a production, up to a blank line, are the `<remarks>` of its view.
  A lexical production's go on its `TokenKind` member and its typed token.
- In a production that is a choice, the comments after an option, before the next `|`,
  are the option's, and so are those on the same line as the last option. An option with
  a view of its own gets them as its `<remarks>`; the production's view lists the others
  after the option they follow.

The words a syntax error uses are in C#, in the class (see [Wording errors](#wording-errors)).
An older grammar's `/*: "label" */` comment is an ordinary comment now.

## The tree

`Node` has a `Kind`, a `Span` and `Children`, which are `Node`s and `Leaf`s. A `Leaf`
holds a token and the terminal it was read as. Every token of the input is in the tree,
in order, layout tokens included.

### Typed views

Each production `X` also gets a view, `XSyntax`, a partial class over an `X` node:
`FileSyntax.From(result.Root)`. What the view holds depends on the production's shape.

| Shape | The generator writes |
|-------|----------------------|
| A choice of keywords: `Severity ::= 'error' \| 'warning'` | `enum Severity { Error, Warning }`, and a `Value` on `SeveritySyntax`. Keywords one after another are joined: `'local' 'function'` is `LocalFunction`. An option that is another choice of keywords adds its keywords. |
| A choice of named options: `Line ::= 'let' Name '=' Number \| 'print' Name` | `union LineChoice(LetLineSyntax, PrintLineSyntax)`, and a `Choice` on `LineSyntax`. See [Options](#options). |
| A choice whose options differ only in their leading keywords: `Locate ::= 'in' Name \| 'at' Name` | `enum LocateKind { In, At }`, a `Kind`, and the fields of the rest. |
| Anything else | A property per production and terminal the production reads. |

A view's properties:

- A named terminal is a typed token, such as `NameToken`, with `Text`, `Span` and its
  `Leaf`. The class is partial, so a language can add the value the text stands for.
- A production is its view, or its enum if it is a choice of keywords.
- What can occur more than once is an `IReadOnlyList`, named in the plural: `Lets`.
  Separators such as `','` get no property.
- A choice of keywords inside a production, `( 'forbid' | 'require' ) Body`, is a `Kind`
  of `enum EffectKind`.
- An optional keyword, `'contains'?`, is a `bool` named after it: `Contains`.
- `NEWLINE`, `INDENT` and `DEDENT` get no property.

A single production or token is null when the node lacks it. The parser leaves a node
without a part it needs only when it stopped reading the node (see
[Errors and recovery](#errors-and-recovery)).

Every public member has a doc comment. A property's quotes the production with a `^`
after each place the property reads: `The String at the ^ in Rule ::= 'rule' Identifier String ^ INDENT ...`.

### Options

A choice gets a union when every option can be named:

- An option that is one production or terminal is that production's view (or enum) or
  that terminal's token: `Item ::= Rule | Selector` gives `union ItemChoice(RuleSyntax, SelectorSyntax)`.
- An option that starts with a keyword is named after the keyword. Options that would
  share a name take more of their start: `'add' 'attribute' Name | 'add' Modifier`
  gives `AddAttribute` and `AddModifier`.
- A `/*= Name */` comment after an option names it.

An option with a name gets a view of its own, named after the option and the
production: `AddAttributeFixActionSyntax`. It wraps the same node. A choice with an
option that can't be named, or with the same production twice, gets fields instead.

A switch over `Choice` must handle each option:

```csharp
string Show(Calc.LineSyntax line) => line.Choice switch
{
    Calc.LetLineSyntax let => "let " + let.Name!.Text,
    Calc.PrintLineSyntax print => "print " + print.Name!.Text,
    null => "broken",
};
```

`Choice` is null when the parser put an `Error` or `Misplaced` node in place of the
option.

### Every node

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
};
```

`ErrorSyntax.Tokens` holds the tokens the parser skipped. `MisplacedSyntax.Line` is the line's
view, read as the line of the grammar it is.

## Errors and recovery

`NEWLINE`, `INDENT` and `DEDENT` are layout tokens. With them in `Terminals`, the parser
recovers from an error by lines:

- A production that only stands on a line of its own is a line. When one fails, the
  parser reports the error and skips to the line's end and the lines indented under it.
  A line that fails at its first token is an `Error` node of the line's tokens. A line
  that fails partway keeps the nodes it read, with an `Error` node of the skipped tokens
  at the end of the innermost one: `let x = ;` is a `Let` node holding `'let'`, `x`, `'='`
  and the `Error`. `node.ErrorAtEnd()` finds that `Error` node, or gives null for a node
  the parser read to its end.
- A line that reads as a line of the grammar from somewhere else becomes a `Misplaced`
  node, with that line's tree inside it.
- A line followed by an indented block fails in its first part without losing the block.
  The parser reports the first part and still reads the block.
- A line where the start production can't go on, as a first line that nothing starts, is
  reported and skipped, and the parser reads the start production again after it. The
  error names what the start production starts with: its label, or else its first tokens.

Each error reads "Expected ..., found ...". A token of kind `Error` is one the lexer has
reported, so the parser reports no error after it on the same line. A `Diagnostic` holds the
error's `Span` and `Message`, the `Error` or `Misplaced` `Node` the parser put in the tree,
the `Position` where the parse failed (`At`), what it `Expected` and what it `Found`, and
the `Path` of nodes from the root to the one that holds the node.

A grammar can give an order that a later pass checks with a message of its own. The class
can implement `ReportMisplaced` to keep such lines from being reported. The parser calls it
for each misplaced line, with the production the line stands in and the production it reads
as. The `Misplaced` node stays in the tree either way. With this grammar, a `let` after a
`print` is a misplaced `Let` in a `Block`:

```ebnf
Block  ::= 'block' INDENT Let ( NEWLINE Let )* ( NEWLINE Print )* DEDENT
```

```csharp
internal static partial class Calc
{
    // A checker of its own reports a 'let' after a 'print'.
    static partial void ReportMisplaced(Kind within, Kind line, ref bool report) =>
        report = !(within == Kind.Block && line == Kind.Let);
}
```

### Lines

A production whose body holds lines gets `Lines`: each line in order, with the `Error` and
`Misplaced` nodes in their place. Its type is a union of the line productions and the two
error views. `Block` above gets:

```csharp
public union BlockLine(LetSyntax, PrintSyntax, ErrorSyntax, MisplacedSyntax);
public IReadOnlyList<BlockLine> Lines { get; }
```

A switch over a line must handle each case:

```csharp
string Show(Calc.BlockLine line) => line switch
{
    Calc.LetSyntax let => "let " + let.Name!.Text,
    Calc.PrintSyntax print => "print " + print.Name!.Text,
    Calc.ErrorSyntax => "a broken line",
    Calc.MisplacedSyntax => "a line out of place",
};
```

`Lets` and `Prints` still hold the lines that parsed in place. A production's own field
named `Lines` gives way to the union list. `Lines` reads only the production's own lines:
a line inside a nested production is in that production's `Lines`.

## Wording errors

A syntax error reads "Expected {what}, found {token}". The class words both halves with two
methods it implements:

```csharp
private static partial string? ExpectedLabel(Expectation at);
private static partial string? FoundLabel(Token token);
```

Null keeps the generator's words: it lists the tokens (`Expected 'let' or 'print'`), and
names a token by its text or kind.

`Expectation` is a union of three keys, which the generator writes from the grammar:

```csharp
public union Expectation(Position, Kind, TokenKind);
```

- `Position` has a member for each place in a syntactic production where the parser can
  expect something: each literal, each reference and each parenthesized choice. A member is
  named `{Production}_{Item}`: `Line_Equals`, `Line_Number`. A keyword is its words in Pascal
  case, punctuation its name (`Dot`, `OpenParen`), a terminal its `TokenKind` name, and a
  choice `Choice`. When that name isn't unique in the production, the token before the item
  joins it: `Line_Let_Name` and `Line_Print_Name`. Choices are numbered instead (`_Choice2`), and a name
  still not unique gets a number. Each member's doc comment quotes the production with a
  `^` after the place.
- `Kind` is the production the parser expected.
- `TokenKind` is the kind of token it expected.

The parser asks for the place first. When it expected a production or a kind of token
there, it asks for that next. It asks only when it reports an error. A renamed production
or place breaks the build at the label that names it.

```csharp
private static partial string? ExpectedLabel(Expectation at) => at switch
{
    TokenKind.Name => "a name",
    Kind.Line => "a statement",
    Position.Line_Equals => "'=' and the value",
    _ => null,
};
```

The class can also implement `Reword`, which gets each error once the tree is built and can
reword it or drop it:

```csharp
static partial void Reword(Diagnostic error, ref Diagnostic? report);
```

`report` starts as `error`. Setting it to null drops the error. `error.Expecting(words)` is
the error with what it expected in other words, and `error.With(span, message)` is the
error with another message. `error.Path` holds the nodes from the root to the one that holds
the error's node, so a reword can depend on where the error stands.

```csharp
static partial void Reword(Diagnostic error, ref Diagnostic? report)
{
    if (error.At == Position.Line_Number)
    {
        report = error.Expecting("the value, a number");
    }
}
```

## Build errors

| ID    | Meaning |
|-------|---------|
| PG001 | No `AdditionalFiles` item has the grammar's name. |
| PG002 | The grammar can't be read, defines no productions, names a production it doesn't define, or names an option outside a choice. |
| PG003 | `Lookahead` tokens don't decide a choice. The message names the production and the options that start alike. |
| PG004 | The class isn't a top-level partial class. |
| PG005 | `Lookahead` is below 1. |
| PG006 | Two generated types would share a name, such as an option's view and a production's. Rename the production, or name the option with `/*= Name */`. |
| PG007 | A `Terminals` entry is listed twice, or is named `EndOfFile`, `Error`, `Keyword` or `Punctuation`. |
| PG008 | A class has both `[GeneratedLexer]` and `[GeneratedParser]`. |

## Future

- **Infer `Terminals`.** The generator could read the tokens from the grammar. The shape of a
  production doesn't tell a token apart: `Identifier ::= '@'? IdentStart IdentPart*` and
  `Prelude ::= 'prelude' String? CodeBlock` both hold a literal and references to productions
  with character classes. XPath 3.1 lists its tokens in a section of their own (A.2.1
  Terminal Symbols), and a grammar here could mark such a section for the generator to read.
  The productions there that a syntactic production refers to would be the terminals. The
  rest would be helpers with no `TokenKind` member.
- **Generate the lexer.** `[GeneratedLexer]` could write a lexer from the grammar's lexical
  productions, which already give tokens such as `Identifier` and `String` with character
  classes. Layout (`INDENT` and `DEDENT`), decoding a token's text, and the wording of lexical
  errors differ by language, so they would be options or partial methods.
- **Choose `Lookahead`.** A tool could find the smallest lookahead that decides every
  choice of a grammar, by checking each count from 1 up until PG003 reports nothing. It could
  also list the choices that need more than one token, as `LookaheadTests` does for the rules
  grammar.
