# Nosfy language specification

This document defines the Nosfy rule language: the text of a `.nosfy` file, what each construct means, and the mistakes the compiler must report. A `.nosfy` file is a rule set. The compiler turns it into one Roslyn analyzer class and its code fixes, and the example runner checks the file's examples against that analyzer at build time.

The specification is semi-formal. Each construct has its syntax, its meaning, a short example and its edge cases. Section 11 has the grammar in EBNF, and [nosfy.ebnf](../nosfy.ebnf) is the grammar the parser is generated from. Section 12 lists the diagnostics for misuse. Section 13 lists the questions this version leaves open.

Terms used throughout:

- **Occurrence**: one place in C# source that a rule can report: a reference, a conversion, or a part of a declaration (an attribute, a modifier keyword, the accessibility keywords, a name, a file, a base list).
- **Declaration part**: an occurrence that belongs to a declaration: an attribute, a modifier keyword, the accessibility keywords, the declaration's name, the document it is declared in, or its base list.
- **Owning declaration**: the declaration a declaration part belongs to.
- **Subject**: the thing a condition tests: a symbol, a declaration, a type or the occurrence itself.
- **Test**: one condition that holds or doesn't hold for a subject, such as `modifier=static`, `System.Console` or `returns bool`.
- **Clause**: a line under the verb that starts with a clause word (`on`, `inside`, `outside`, `via`, `not via`, `where`) and says where the occurrence is.
- **Code as written**: a test of how a declaration is written checks the keywords it writes, not what C# implies. `modifier=static` doesn't hold for a const, and `access=private` doesn't hold for a field without an access keyword. A symbol from a referenced assembly has no text, so it writes what the compiler records, less what C# implies.
- "Is an error" means the compiler reports a diagnostic and generates no analyzer for the file. Section 12 gives each error's ID and message.

## 1. Overview

````text
namespace Contoso

target "net8.0"

alias Mvc = Microsoft.AspNetCore.Mvc

prelude ```
    namespace Microsoft.AspNetCore.Mvc { public abstract class ControllerBase { } }
    namespace Microsoft.EntityFrameworkCore { public class DbContext { } }
    ```

selector Controller = base Mvc.ControllerBase

rule ARCH001 "Controllers must not use data access directly"
    severity error
    message "{member} uses {symbol} directly; inject an application service instead"

    forbid reference any Microsoft.EntityFrameworkCore.DbContext
        inside Controller

    example "a controller that takes a DbContext" ```
        public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase
        {
            public OrdersController(Microsoft.EntityFrameworkCore.[|DbContext|] db) { }
        }
        ```
````

The file declares the analyzer's namespace, the framework its examples compile against, an alias, a prelude of stub types for the examples, and a selector. The rule forbids references to `DbContext` or any type derived from it, written inside a type whose base types include `ControllerBase`. The example must raise the rule at the marked span and nowhere else.

## 2. Lexical structure

### 2.1 Lines and whitespace

A file is a sequence of lines. Within a line, tokens are separated by spaces. Whitespace between tokens is not significant, except inside a code block (section 2.5) and in the cases below.

Edge cases:

- A tab character in indentation is an error.
- A blank line, or a line holding only a comment, is ignored by the line tree (section 2.3).
- A type variable's `$` and its name have nothing between them: `$T`. A space after `$` is an error.
- A key, its `=` and its value are separate tokens (section 2.10). The conventional form writes nothing between them. Section 13 covers the spaces the compiler accepts there.

### 2.2 Comments

```text
// A comment runs to the end of the line.
rule MIN001 "Read the time through TimeProvider"  // so does this one
/* A block comment runs to the next */
```

`//` starts a comment that runs to the end of the line. `/*` starts a comment that runs to the next `*/`, across lines if need be. A comment marker inside a string, an inline C# template, the brackets after `add` or a code block is part of that text.

Edge cases:

- A `/*` with no `*/` after it is an error.

### 2.3 Indentation and the line tree

The structure of a file is a tree of lines. Each line's indented lines refine it: the lines indented directly under a line are its children. Section 7 says what "refine" means for each kind of parent.

````text
rule ARCH002 "Request handlers must be sealed"      // a top-level line
    severity warning                                // a child of the rule line
    require modifier=sealed                         // a child of the rule line
        on class                                    // a child of the require line
            base MediatR.IRequestHandler<_, _>      // a child of the on line
````

The lexer turns indentation into `NEWLINE`, `INDENT` and `DEDENT` tokens:

1. A line's indentation is the number of spaces before its first token.
2. The lexer keeps a stack of open indentations, starting with 0.
3. At each line that counts, after the first, the lexer emits `NEWLINE` to end the previous line. It then compares the line's indentation with the top of the stack:
    - deeper: it emits `INDENT` and pushes the new indentation;
    - equal: it emits nothing more;
    - shallower: it pops the stack and emits `DEDENT` until the top equals the line's indentation. If no open indentation equals it, the line is an error.
4. At the end of the file, the lexer emits `NEWLINE` to end the last line, then one `DEDENT` for each indentation still open above 0.

The grammar writes the lines under a line as `INDENT Line (NEWLINE Line)* DEDENT`.

Edge cases:

- The first line that counts has indentation 0.
- The width of one level is not fixed. Four spaces is the convention. Sibling lines must have the same indentation.
- A code block spans several lines but is one token of the line that opens it. Its lines do not take part in indentation. The line ends after the closing fence.
- Inside parentheses, line breaks and indentation don't count, so a parameter list (section 2.9) may span lines. Parentheses hold nothing else that could span lines.

### 2.4 Identifiers and keywords

An identifier is a letter or `_`, then letters, digits and `_`. Letters include Unicode letters. Keywords are lowercase and reserved. A keyword of several words joins them with `_`, as in `type_parameter`, `local_function`, `pascal_case`, `private_protected` and `protected_internal`. No keyword contains a hyphen.

Two keyword phrases are two words separated by a space: `declared in` and `not via`.

A name segment spelled like a Nosfy keyword is written with a leading `@`, as in C#: `Contoso.@type`.

Edge cases:

- Keywords are case-sensitive. `Class` is an identifier.
- A hyphen is not a character of the language, so a hyphenated spelling such as `type-parameter` is an error at the `-`.

### 2.5 Strings and C# text

| Form | Holds | Used in |
| --- | --- | --- |
| `"…"` | Text on one line. `\"` writes a quote, `\\` a backslash, `\n` a line break, `\t` a tab. | Titles, messages, metadata, literals, example descriptions, assembly and package names, the new name in `substitute` |
| `` `…` `` | An inline C# template on one line, with no escapes. It ends at the next backtick. | `substitute` |
| ```` ``` ```` … ```` ``` ```` | A C# block. | Preludes, examples, `becomes`, `substitute` |
| `[…]` after `add` | C# attribute text on one line. | `add` fix actions |

A C# block opens with three backticks, optionally followed by `csharp` or `cs`, at the end of the line that owns it. Its content starts on the next line. It ends at the first line whose only text is three backticks. The closing fence's indentation is removed from every line of the content, as in a C# raw string literal.

````text
prelude ```
    namespace Contoso.Clocks
    {
        public interface IClock { System.DateTime Now { get; } }
    }
    ```
````

Edge cases:

- A string can't span lines.
- Inside an inline template, a C# block and the brackets after `add`, quotes need no escaping. Inside the brackets after `add`, a `]` in a string or a nested pair of brackets doesn't end them.
- An inline template can't hold a backtick. A template with one goes in a C# block.
- A language other than `csharp` or `cs` after the opening fence is an error, and so is code on the fence's line.
- Placeholders inside strings and templates are covered in section 2.11.

### 2.6 Names and globs

A name is a sequence of segments separated by `.`: `System.Console.WriteLine`. Each segment is an identifier, optionally with type arguments (section 2.7).

A glob is a name with wildcard segments:

| Segment | Matches |
| --- | --- |
| `*` | Exactly one segment |
| `**` | Zero or more segments |

```text
Contoso.*.Infrastructure      Contoso.Orders.Infrastructure, not Contoso.Infrastructure
Contoso.**.Infrastructure     Contoso.Infrastructure and Contoso.Orders.Api.Infrastructure
Contoso.**                    Contoso and every name below it
**.Main                       Every member or type named Main
```

A file glob is a string in `file=` (section 6.13). In a file glob, `*` matches any run of characters and `?` one character. Neither crosses a directory separator.

Edge cases:

- A glob segment is the whole segment: `Contoso.Order*` is an error.
- A glob that is only `*` or `**` is an error that suggests `any`.

### 2.7 Type arguments

```text
System.Collections.Generic.List<int>
MediatR.IRequestHandler<_, _>
Contoso.IHandler<any Contoso.Command>
Contoso.IHandler<$T>
```

Angle brackets after a name segment hold one type argument per type parameter, separated by commas. Each type argument tests that type argument (section 6.3):

| Written | Matches |
| --- | --- |
| A type name | That type, exactly |
| `any X`, where X is a type name | X or a type derived from it |
| `_` | Any type |
| `..` | Any run of type arguments, none included |
| `$T` | Any type, binding `$T` to it (section 2.8) |

Edge cases:

- Empty type arguments, as in `IHandler<>` or `IHandler<,>`, are an error that suggests `IHandler<_>` or `IHandler<_, _>`.
- A type argument is one of the five forms above. An `or` chain, a kind or any other test is not a type argument.
- A name without type arguments is the type without them (section 6.1). `List<_>` matches the arity-1 `List` only.
- `..` matches any run of type arguments, none included, as it does in a parameter list: `System.Action<..>` matches `Action` and every `Action<…>`, `System.Func<.., bool>` every `Func` whose last type argument is `bool`, and `System.Action<_, ..>` every `Action` with one type argument or more. It goes on a name's last part only, and not beside a type variable, on an attribute type or in a pattern with wildcards (NOSFY002).

### 2.8 Type variables

`$` followed by an identifier is a type variable: `$T`, `$TRequest`. It matches any type and binds to it. Every `$T` in one effect stands for the same type. Section 5.7 says where a type variable may appear and how it binds.

### 2.9 Parameter lists

```text
System.Console.WriteLine(string)
System.Console.WriteLine()
System.String.Join(.., char, ..)
method(.., Contoso.Orders.Order, ..)
```

Parentheses after a name, a pattern or tests that share a line hold a parameter list. Each entry is a type name, matched against one parameter's type, or `..` for any run of parameters, including none. Section 6.4 has the matching rules.

Parentheses have one other use: after `not`, they hold the facets of one name test (section 7.7). They group nothing else.

### 2.10 Literals, keys and `|`

A test that takes a literal or a keyword value is written as a key, `=`, then its value:

```text
prefix="I"
suffix="Async"
word="Manager"|"Helper"
capitalization=pascal_case
modifier=static|const
access=private|none
file="{name}.cs"
```

The keys are `prefix`, `suffix`, `word`, `capitalization`, `modifier`, `access` and `file` in tests, `version` in `package`, `assembly` in `prelude`, and `file` after `example`, `nonexample` and `becomes`. The conventional form writes nothing on either side of `=` and none around `|`.

`|` separates alternatives of one value: `prefix="Is"|"Has"|"Can"` holds when the name starts with any of the three, and `modifier=static|const` when the declaration writes either keyword. `|` joins values only. It never joins tests.

Words that take a condition are followed by it, with no `=`: `reference System.Console`, `on interface`, `returns bool`, `base System.Exception`.

The declarations `alias` and `selector` use `=` with spaces around it: `alias Mvc = Microsoft.AspNetCore.Mvc`.

Edge cases:

- An empty string literal, as in `prefix=""`, is an error. So is a `word=` with no letter or digit, and a file glob with no file name.
- A literal value is a string, except for `capitalization=`, `modifier=` and `access=`, whose values are keywords (sections 6.9, 6.10 and 6.12).

### 2.11 Placeholders and escapes

Messages, fix titles, templates, `$todo` notes and file globs may contain placeholders in braces: `{name}`, `{expected}`, `{$T}`. Section 8 lists them. `{{` writes a literal `{` and `}}` a literal `}`, in messages and templates alike.

```text
message "{declaration} should be named {expected}"
message "Use {{braces}} literally"
```

Edge cases:

- An unknown placeholder is an error.
- A single `{` or `}` that isn't part of a placeholder is an error. Write `{{` or `}}`.
- Inside an example's C# block, `[|` and `|]` mark an expected diagnostic span (section 10). They are not placeholders.

### 2.12 Symbols

| Symbol | Meaning |
| --- | --- |
| `//`, `/* */` | A comment |
| indentation | The lines under a line refine it (section 7) |
| `"…"` | A string |
| `` `…` `` | An inline C# template |
| ```` ``` ```` | A C# block |
| `.` | Separates name segments |
| `*`, `**` | Glob segments in a name; `*` and `?` in a file glob |
| `<…>` | Type arguments |
| `_` | Any one type argument |
| `$T` | A type variable |
| `(…)` | A parameter list. After `not`, the facets of one name |
| `..` | Any run of parameters |
| `,` | Separates type arguments, and parameters |
| `[…]` | An attribute. After `add` in a fix, C# attribute text |
| `=` | Gives a key its value. In `alias` and `selector`, declares a name |
| `\|` | Separates alternatives of one value |
| `{…}` | A placeholder |
| `{{`, `}}` | A literal brace |
| `[\|`, `\|]` | Inside an example's C#: an expected diagnostic span |
| `$todo(…)` | Inside a template: a TODO marker |

## 3. Files and declarations

### 3.1 File structure

```text
namespace Contoso

target "net8.0"
package "Microsoft.EntityFrameworkCore" version="8.0.10"

alias Queryable = System.Linq.Queryable

selector EntryPoint = class modifier=static

rule MIN003 "Read environment variables at startup"
    forbid reference System.Environment.GetEnvironmentVariable
        outside EntryPoint
```

A file has an optional header line, then items in any order: `target`, `package`, `alias`, `assembly`, `prelude`, `selector` and `rule`.

Edge cases:

- The header, when present, is the file's first line.
- Aliases and selectors may be used before the line that declares them.
- Items start at indentation 0.
- Nosfy has no `using`. A `using` line is an error that shows the `alias` to write.

### 3.2 Header: `namespace` and `version`

```text
namespace Contoso.Rules
namespace Contoso.Rules version 1
version 1
```

`namespace` gives the generated analyzer's namespace. The analyzer's class is named after the file, without its extension: `Minimal.nosfy` with `namespace Contoso` compiles to the class `Contoso.Minimal`.

`version` gives the language version. Only version 1 exists, and it is the default.

Edge cases:

- Without a `namespace`, the analyzer takes the analyzers project's root namespace. A file with neither is an error.
- The file name must be a C# identifier that isn't a C# keyword.
- A version other than 1 is an error.

### 3.3 `target`

```text
target "net8.0"
```

The framework whose reference assemblies the preludes and examples compile against. It doesn't change the analyzer, which always targets `netstandard2.0`.

Edge cases:

- One of `netstandard2.0` (the default), `netstandard2.1`, `net472`, `net8.0`, `net9.0` and `net10.0`. Any other value is an error.
- At most one `target` line per file.

### 3.4 `package`

```text
package "Microsoft.EntityFrameworkCore" version="8.0.10"
```

A NuGet package that the preludes and examples compile against. It doesn't change the analyzer.

Edge cases:

- The ID is letters, digits, `.`, `-` and `_`. Any other ID is an error.
- The version is one exact version. A range or a floating version is an error.
- Each package ID appears once per file, compared without case.
- A package that doesn't restore is reported at its line under NuGet's own ID, and the file's examples don't run.

### 3.5 `alias`

```text
alias Mvc = Microsoft.AspNetCore.Mvc
```

A short name for a namespace or type. It is always one line. An alias stands where a name goes: on its own, as the first segment of a longer name or glob, and in type arguments and parameter lists.

```text
alias Gen = System.Collections.Generic

forbid reference Gen.List<Gen.HashSet<_>>
```

Edge cases:

- The right side is a full name. Other aliases don't apply to it, and nothing checks it: the names that start with the alias are checked in full.
- An alias applies to rule text: tests, `remove [X]` in a fix, and `provides` lines. It doesn't apply to C# text in examples, preludes, templates or the brackets after `add`.
- Aliases and selectors share one set of names, and each name is declared once.
- A C# type keyword, such as `int`, can't be an alias name.

### 3.6 `assembly` and `provides`

```text
assembly "Contoso.Orders"
    provides Contoso.Orders.**

assembly "Contoso.Orders.Api"
    provides Contoso.Orders.Api.**
    provides Contoso.Startup
```

Names the project that declares names the rules use but the examples can't see. The example runner accepts a provided name that doesn't resolve in the examples. When the analyzer runs on that assembly, it checks that the assembly declares each provided name.

Edge cases:

- The string is the assembly name, compared without case. Aliases don't apply to it. Each assembly appears once, and has at least one `provides` line.
- `provides N` covers the name N. `provides N.**` covers N and every name under it. Any other glob is an error.
- A generic name takes `_` for each type argument. `N<..>` as the last part covers N at every arity, none included. Any other type argument is an error: `A 'provides' line names a declared type, not a use of it: write '_' for each of its type arguments, or '..' for every arity`.
- When several assemblies cover a name, the longest covering name decides, whatever the order of the lines, and an exact arity wins over `<..>`. The same `provides` line twice is an error.
- In the analyzed assembly, each exact provided name used in a rule or selector, and each `provides N` line, must be declared in its source. A `provides N<..>` line needs one arity of N; each arity a rule or selector names is checked on its own. Each glob that only that assembly can match, and each `provides N.**` line, must match at least one declared namespace, type or member. A miss is reported by the generated analyzer as NOSFY020.

### 3.7 `prelude`

````text
prelude ```
    namespace Microsoft.EntityFrameworkCore { public class DbContext { } }
    ```

prelude assembly="Contoso.Clocks" ```
    namespace Contoso.Clocks { public class SystemClock { } }
    ```
````

C# that the examples compile with, usually stubs of the types the rules name.

- A prelude without `assembly=` compiles into every example of the file.
- A prelude with `assembly="Name"` compiles to its own assembly of that name, which every example references. Use it when a rule depends on `internal` visibility or on which assembly declares a type.

Edge cases:

- Assembly names are dotted names, unique within the file.
- A named prelude sees the named preludes declared before it. It doesn't see the unnamed ones. Unnamed preludes see every named prelude.
- A C# error in a prelude is reported at its place in the `.nosfy` file under its own `CS` ID.

### 3.8 `selector`

````text
selector EntryPoint = class modifier=static

selector Handler
    base MediatR.IRequestHandler<_, _>
    not modifier=abstract

    example "a concrete handler" ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

A selector is a named symbol condition. The one-line form, `selector S = …`, holds one line of tests (section 7.7), and only examples under it. The block form, `selector S` with indented lines, holds lines that all hold (AND), then examples (section 10.3).

A selector is used by its name wherever a test goes (section 6.15). It tests the subject of the position where it is used.

Edge cases:

- A selector holds symbol conditions only. A clause word (`on`, `inside`, `outside`, `via`, `where`) in a selector is an error. `on` and `inside` suggest `declared in`. An occurrence word (`reference`, `conversion`) in a selector is an error.
- A one-line selector with lines of tests under it is an error that suggests the block form.
- A selector that refers to itself, directly or through other selectors, is an error at the use that closes the loop.
- A use of an undeclared selector is an error.
- A selector name doesn't start a longer name. With `selector Controller = …`, `Controller.Foo` is a full name, checked like any other (section 3.11).
- A selector can't have the name of a type or namespace that the examples see, since the name would mean two things. The example runner reports it as NOSFY011.
- A type variable in a selector is NOSFY002.

### 3.9 `rule`

````text
rule MIN002 "Write output through a logger"
    severity error
    message "{member} uses {symbol}; write through ILogger instead"

    forbid reference System.Console

    example "a call to Console.WriteLine" ```
        public class Greeter
        {
            public void Greet() => System.[|Console|].WriteLine("hello");
        }
        ```
````

A rule is an ID, a title, then indented under it, in this order: metadata lines (section 4), one effect (section 5) or two or more `case` blocks, examples (section 10), and fixes (section 9).

Edge cases:

- The ID has the form `[A-Z][A-Z0-9]*[0-9]`, as in `MIN002` or `ARCH10`. It is unique within the file. It is the diagnostic ID.
- The title is the diagnostic descriptor's title. A rule without one is an error.
- A rule without an effect or cases is an error.
- A rule with cases has no effect, examples or fixes of its own outside the cases.
- A line out of order is a syntax error on that line: metadata after the effect, an example after a fix, and so on (section 12.6).

### 3.10 `case`

````text
rule ARCH005 "Serialize with System.Text.Json"
    severity warning
    message "{symbol} is being replaced by System.Text.Json"

    case
        forbid reference Newtonsoft.Json.JsonConvert.SerializeObject(object)

    case
        message "{symbol} is being replaced by System.Text.Json; its settings need translating to JsonSerializerOptions"

        forbid reference Newtonsoft.Json.JsonConvert.SerializeObject(.., Newtonsoft.Json.JsonSerializerSettings, ..)
````

A `case` is a block with an optional `message`, one effect, examples and fixes. Several cases share one rule ID.

For each occurrence, the first case in file order whose effect matches it and whose occurrence kind is that occurrence's kind reports it, as in a C# `switch`. Cases of different occurrence kinds flag different occurrences, so each kind reports on its own. Where two kinds meet at one place, the rule reports once for each: `[Obsolete]` is both an attribute and a reference to `ObsoleteAttribute`.

Edge cases:

- A case may set only `message`, once, before its effect. It replaces the rule's message as a whole. `severity`, `category`, `because` and `help` belong to the rule, and setting one in a case is an error.
- Nothing follows `case` on its line.
- A case's examples are checked against that case's diagnostics only. A case's nonexample may hold an occurrence another case reports.
- A case's fixes apply to that case's diagnostics only.
- A case's type variables are its own.
- A rule with only one case is an error that suggests writing the effect directly under the rule. A rule with an effect and cases is an error.
- Each case has a descriptor of its own, with the rule's ID and settings and the case's message, and the custom tag `RulesCase:n`, where `n` counts the cases from 1.

### 3.11 Name resolution

A name in rule text resolves as follows:

1. A single identifier is a selector, an alias, or a C# type keyword (`bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `nint`, `nuint`, `long`, `ulong`, `short`, `ushort`, `object`, `string`, `void`). A C# type keyword stands for its `System` type.
2. A dotted name whose first segment is an alias stands for the alias's name followed by the rest.
3. Any other dotted name is a full name. It resolves like a C# `cref`: the longest prefix that names a type, then a member of that type. A name that names no type or member may name a namespace.
4. Inside `[…]`, the name may also resolve with `Attribute` appended to its last segment, and only types that derive from `System.Attribute` count. When both `Flag` and `FlagAttribute` are attribute types, `[Flag]` is ambiguous, as in C#.
5. In a type argument, a single identifier is a C# type keyword, an alias, or a type outside any namespace. Selectors don't apply there.

The example runner checks each name without wildcards against the examples' compilation. A name that doesn't resolve is NOSFY011, unless an `assembly` provides it. In brackets, a name must resolve to exactly one attribute type. Globs are not checked by the runner. A non-generic type name that has generic types of the same name gets the warning NOSFY014 (section 6.1).

Edge cases:

- A method name without a parameter list matches every overload, generic ones included. Type arguments narrow it: `M<_>` is the overloads with one type parameter, and `M<..>` every overload, as `M` is.
- Outside a type argument, a type declared in the global namespace, such as `Program`, can be named only through an alias: `alias Entry = Program`. See section 13.

## 4. Rule metadata

```text
rule STYLE001 "Interfaces start with I"
    severity warning
    message "Interface {declaration} should be named {expected}"
    category "Naming"
    because "A leading I tells an interface from a class at the use site."
    help "https://contoso.example/rules/STYLE001"

    require prefix="I" capitalization=pascal_case
        on interface
```

| Line | Meaning | Default |
| --- | --- | --- |
| `severity error`, `warning`, `info` or `hidden` | The default severity | `warning` |
| `message "…"` | The message format, with placeholders (section 8) | The title |
| `category "…"` | The descriptor's category | The analyzer's full class name |
| `because "…"` | The descriptor's long description | None |
| `help "…"` | The help link URI | None |

Edge cases:

- Each line appears at most once per rule, before the effect or the first case. A second one is an error.
- Every rule is enabled by default. `.editorconfig` changes its severity as for any analyzer.

## 5. Effects

### 5.1 Shape

An effect is a verb and an occurrence on one line, then the lines under the verb.

```text
forbid reference type
    System.IO.*
    not System.IO.Path
    inside method not modifier=static
```

The occurrence is always on the verb's line. The lines under the verb are of two kinds:

1. **Tests that narrow the occurrence.** Any line that doesn't start with a clause word. They test what the occurrence's own tests test: the referenced symbol for `reference`, the value's type for `conversion`, and the required base type for `require base`. They come first.
2. **Clauses.** A line that starts with a clause word (section 5.4). They say where the occurrence is, and come after the tests.

No test starts with a clause word, so the two kinds of line can't be confused. An effect with no lines under it is one line: `forbid reference System.Console`.

A declaration part (an attribute, `modifier=`, `access=`, name facets, `file=`) has nothing to narrow, so only clauses go under it, and its declaration is tested under `on`:

```text
forbid modifier=static
    on method
        not [Xunit.Fact]
```

Edge cases:

- A verb with no occurrence on its line is an error. For every reference, write `reference any`.
- A verb followed directly by a name, a selector or a kind, as in `forbid System.Console`, is an error that suggests `forbid reference System.Console`.
- One effect has one occurrence. A second occurrence under the verb is an error that suggests `case` blocks.
- A test after a clause is an error: it is likely a refinement of that clause one level short. Indent it under the clause's line.
- A test under a declaration part is an error that points to `on`.
- Anything after the part on the verb's line, as in `forbid modifier=static class`, is an error that points to `on`.
- A clause in the middle of a line, as in `forbid reference System.Console inside method`, is an error. A clause at the verb's indentation, outside the effect, is an error.
- A clause on a line under another clause's line is an error.
- The tests that narrow the occurrence and the clauses all hold (AND).

### 5.2 Verbs

| Verb | Reports |
| --- | --- |
| `forbid` | Each occurrence that matches the occurrence, the tests under the verb and all clauses |
| `require` | Each declaration that matches `on` and the other clauses and lacks the part |

```text
forbid modifier=partial
    on type

require modifier=sealed
    on class
        base MediatR.IRequestHandler<_, _>
```

Edge cases:

- `require` takes only a declaration part: `[A]`, `modifier=K`, `access=A`, name facets, `file=` or `base`. `require reference` and `require conversion` are errors.
- `require` needs an `on` clause. Without one it is an error.
- `forbid base` and `forbid access=` are not supported (NOSFY002).
- `require not …` is an error: the occurrence is a part, and `not` is not one.

### 5.3 Occurrences

The word after the verb names what the rule flags. A selector or a bare name never decides the occurrence kind.

| Written | Flags | Verbs |
| --- | --- | --- |
| `reference C` | Each reference to a symbol matching C | `forbid` |
| `conversion C1 to C2` | Each value whose type matches C1, used as a type matching C2 that doesn't match C1 | `forbid` |
| `[A]` | Each attribute A, or one deriving from A, on a declaration | `forbid`, `require` |
| `modifier=K` | Each keyword K a declaration writes. One keyword | `forbid`, `require` |
| `access=A` | The accessibility keywords a declaration writes. One value, not `none` | `require` |
| `prefix=`, `suffix=`, `word=`, `capitalization=` | A declaration's name. The facets of one name share the line | `forbid`, `require` |
| `file="glob"` | The document a top-level type is declared in. One glob | `forbid`, `require` |
| `base C` | A declaration's base types | `require` |

#### 5.3.1 `reference`

```text
forbid reference System.DateTime.Now or System.DateTime.UtcNow
```

Flags each reference to a symbol that matches C. The tests in C, and the tests under the verb, test the referenced symbol.

```text
forbid reference type
    Contoso.Infrastructure.*
    not modifier=static
    inside Contoso.Domain.**
```

A reference is a use of a symbol in source, with or without a name:

| Code | References |
| --- | --- |
| A name | The symbol it binds to. `Console.WriteLine` is a reference to `Console` and one to `WriteLine`. `nameof(T)` references `T`. |
| `new T(…)` | The type and its constructor, at `T`. An attribute name, as in `[Audit]`, likewise. |
| `new()`, `base(…)`, `[a, b]` | The constructor. `new()` also references the type it infers. |
| `var` | The type it infers and that type's type arguments, except those the initializer names |
| `new[] { … }` | The element type it infers, with the same exception |
| `M(x)` | A generic method's inferred type arguments, at `M`, with the same exception |
| Operators and conversions | A user-defined operator or conversion, at the operator or the converted value. A built-in operator references nothing. |
| `x[i]` | The indexer, at the brackets. `x[^i]` also references the `Length` or `Count` it counts back from. |
| `foreach` | `GetEnumerator`, `MoveNext`, `Current`, `Dispose` and a user-defined element conversion, at `foreach` |
| `await` | `GetAwaiter`, `IsCompleted` and `GetResult`, at `await` |
| `(a, b) = x` | `Deconstruct`, at `=`, and in `foreach (var (a, b) in xs)` and positional patterns |
| `new C { a, b }` | Each collection initializer element's `Add` |
| Query clauses | The method each clause calls, at the clause's keyword |

`reference any` flags every reference.

`reference either` and `reference except` take their alternatives or exclusions from the tests under the verb:

```text
forbid reference either
    System.Console
    System.Diagnostics.Debug
    inside Contoso.Domain.**
```

Edge cases:

- A type name in C matches that type only, not its subtypes. Write `any X` to include them.
- A member name in C matches the member and its overrides, and an interface member's implementations (section 6.1).
- A reference to a member is not a reference to its type. `store.Save()` references `Save`, so `reference Contoso.Store` doesn't flag it.
- One place is reported once per rule, for the first symbol there that matches.
- `dynamic`, reflection, the types of implicitly typed lambda parameters, the `Dispose` behind `using`, and generated code are out of reach. Names in documentation comments are not references.

#### 5.3.2 `conversion`

```text
forbid conversion any System.Linq.IQueryable to any System.Collections.IEnumerable
    outside expression
    not via System.Linq.Queryable.*
```

Flags each value whose type matches C1 where the compiler converts it to a type that matches C2 and doesn't match C1. C1 tests the value's type. C2 tests the type it converts to. Above, `db.Orders.ToList()` is flagged: an `IQueryable<Order>` is passed as an `IEnumerable<Order>`. `db.Orders.Where(…)` is not, because the type it converts to still matches C1.

C1 and C2 are each a line of tests, which `or` may join: `conversion class or interface to object`. The tests under the verb narrow C1:

```text
forbid conversion any System.Linq.IQueryable<_> to any System.Collections.IEnumerable
    not any System.Linq.IOrderedQueryable<_>
    inside Pages.**
```

A conversion is any implicit or explicit conversion the compiler applies to a value whose type differs from its target type: an argument, an extension method's receiver, an assignment, a return, a cast, an initializer, a collection element. A `foreach` converts its collection to the type that declares the `GetEnumerator` it calls.

Edge cases:

- When the compiler stacks conversions on one value, the outermost counts. Its source is the value's own type.
- A user-defined conversion is also a reference to its operator.
- A conversion has no derived fix, and `substitute` on a conversion is NOSFY002. A `custom` fix works.
- `on` and `where` with a conversion are errors.

#### 5.3.3 `[A]`

```text
forbid [Mvc.ApiController]
    outside Controller

require [System.Serializable]
    on class
        base System.Exception
```

`forbid [A]` flags each attribute A, or one deriving from A. `require [A]` reports each declaration that `on` matches and that carries no such attribute.

An attribute belongs to the declaration whose attribute list holds it: a field declaration's first variable, a property or event for an accessor's attributes, the method for `[return: …]`, the assembly for `[assembly: …]`. A lambda is not a declaration, so a lambda's attributes belong to the declaration around it.

Edge cases:

- The `Attribute` suffix may be left out (section 3.11).
- The brackets hold one name, without wildcards. Type arguments other than `_` on an attribute type are NOSFY002.

#### 5.3.4 `modifier=K`

```text
forbid modifier=partial
    on type
```

`forbid modifier=K` flags each keyword K that a declaration writes. `require modifier=K` reports each declaration that `on` matches and that doesn't write K. K is one of `static`, `abstract`, `sealed`, `virtual`, `override`, `async`, `readonly`, `partial` and `const`.

Edge cases:

- The occurrence reads the code as written (section 6.10). A struct is sealed but doesn't write `sealed`, so `forbid modifier=sealed` doesn't flag it.
- As an occurrence, `modifier=` takes one keyword. `forbid modifier=static|const` is an error that suggests a `case` for each, and `require modifier=sealed|static` is an error.
- `require modifier=const` is an error: adding the keyword can't make a constant.

#### 5.3.5 `access=A`

```text
require access=internal
    on class
        not nested
```

`require access=A` reports each declaration that `on` matches and that doesn't write the accessibility keywords A, a declaration that writes no access keyword included. A is one of `public`, `internal`, `protected`, `private`, `private_protected` and `protected_internal` (section 6.9).

Edge cases:

- As an occurrence, `access=` takes one value. `require access=public|internal` is an error.
- `require access=none` is an error: there is no keyword to require.
- `forbid access=A` is NOSFY002. Test `access=` under `on`, or require the accessibility each declaration must have.

#### 5.3.6 Name facets

```text
require prefix="I" capitalization=pascal_case
    on interface

forbid word="Manager"|"Helper"|"Util"|"Utils"
    on type
```

The facets on the line form one test of the declaration's name (section 6.12). `forbid` flags each name the test accepts. `require` reports each declaration that `on` matches and whose name the test rejects.

Edge cases:

- `require word=` is an error: no name follows from it. Require a prefix or suffix.
- Only names the author chooses are tested (section 6.12.4).

#### 5.3.7 `file=`

```text
require file="{name}.cs"
    on type not nested
```

Tests the documents a top-level type is declared in. `{name}` is the type's simple name without generic arity.

- `forbid file="G"` flags each declaration of the type in a document whose name matches G, on the type's name there.
- `require file="F"` holds when any declaration of the type is in a document named F, and otherwise reports the type's first declaration.

Edge cases:

- As an occurrence, `file=` takes one glob. `forbid file="A"|"B"` is an error that suggests a `case` for each, and `require file="A"|"B"` is an error.
- In `require`, F can't contain `*` or `?`, since `{expected}` is F with `{name}` filled in.
- An `on` whose declarations can't include a type is an error.
- Documents that Roslyn treats as generated, such as `*.g.cs`, are never reported.

#### 5.3.8 `base C`

```text
require base System.IDisposable
    on class suffix="Connection"
```

Reports each declaration that `on` matches and that has no base class or interface matching C, at any depth. `base` here has the meaning of the `base` test (section 6.5). The `base` on the verb's line is the occurrence. A `base` under `on` tests the declaration.

`base` takes the rest of the line, so alternatives join with `or` after one `base`:

```text
require base Contoso.IHandler<$T> or Contoso.IHandler<$T, _>
    on class
        base Contoso.IValidator<$T>
```

The tests under the verb narrow the required base type, as `class` does here:

```text
require base System.Exception
    class modifier=abstract
    on class
```

Edge cases:

- `require base A or base B` is an error that asks for one `base`.
- Tests under the verb with `base A or B` are an error: they would narrow one alternative only. Give each its own `case`.
- `base` doesn't say whether C is a class or an interface. Add `class` or `interface` where it matters.
- A `base` occurrence has no derived fix.
- A required type that the analyzed project can't have leaves the rule nothing to report.

#### 5.3.9 Which declarations can have a part

`forbid` with no `on` flags the part on any declaration that can have it. `require` tests only the declarations that can have it:

| Part | Declarations |
| --- | --- |
| `modifier=K` | Where C# allows K and doesn't imply it: not a struct for `sealed`, not a static or abstract class, not a record's positional property, not a member the compiler generates |
| `access=A` | Where C# allows an access keyword: not an override, an explicit interface implementation, a static constructor, an operator, a local function, a record's positional property or a member the compiler generates. An interface member can write one, so `require access=public` reports interface members that don't. `protected` and its compounds don't go on a member of a struct or static class |
| `[A]` | Where A's `AttributeUsage` allows it |
| Name facets | Names the author chooses (section 6.12.4) |
| `file=` | Top-level types |
| `base` | Classes, structs, records and interfaces, other than static classes |

An `on` whose kinds, `base` tests, parameter lists and selectors show that no declaration can have the part is an error, as in `require modifier=sealed` with `on namespace`. The same holds for `forbid modifier=`, for a `file=` occurrence, and for `require base` on enums, delegates or members.

#### 5.3.10 Where diagnostics are reported

| Occurrence | `forbid` | `require` |
| --- | --- | --- |
| `reference` | The name. For a use without a name, the place section 5.3.1 gives | |
| `conversion` | The converted value. For a cast or `as`, its operand. For an extension method's receiver, the method's name. | |
| `[A]` | The attribute | The declaration's identifier |
| `modifier=K` | The keyword | The declaration's identifier |
| `access=A` | | The declaration's identifier |
| Name facets | The declaration's identifier | The declaration's identifier |
| `file=` | The type's identifier in that document | The identifier at the type's first declaration |
| `base` | | The identifier, at the first declaration of a partial type. With type variables, the base-list entry that bound them, in whichever partial declaration lists it, or the identifier when a base type brought the binding in |

### 5.4 Clauses

Five clause words say where the occurrence is. Each clause is a line under the verb, after the tests that narrow the occurrence. Its operand is a line of tests, written after the word, refined by the lines indented under it.

| Clause | Holds when | Subject of the operand | Occurrences |
| --- | --- | --- | --- |
| `on D` | The owning declaration matches D | The owning declaration | Declaration parts. Required in `require` |
| `inside D` | A declaration around the occurrence matches D | Each declaration around the occurrence, one at a time | All |
| `outside D` | No declaration around the occurrence matches D | Each declaration around the occurrence, one at a time | All |
| `via M`, `not via M` | The value is (or isn't) passed to a member matching M | The method, constructor, indexer or delegate | `reference`, `conversion` |
| `where C` | The occurrence passes C | The occurrence | `reference` |

Clause words are the only words that switch the subject from the occurrence to its surroundings. Inside a clause's operand, the subject stays the one the table gives, except where a test such as `base`, `returns` or `declared in` switches to a related symbol (section 6).

The clauses hold together (AND), in any order, and so do two clauses of one word. `inside Contoso.Api` and `inside method` hold when some declaration around the occurrence is in `Contoso.Api` and some declaration, maybe another, is a method. `outside A` and `outside B` hold when neither is around, as `outside A or B` does. Two `on`, `via` or `where` lines both hold for the one thing they test. The tests on and under one clause's line describe one declaration that matches all of them.

`not` goes before `via` only. `not inside D` is an error that suggests `outside D`, and `not outside D` one that suggests `inside D`.

#### 5.4.1 `on`

```text
forbid [Annotations.Audit]
    on method
        not [Annotations.Reviewed]
```

The owning declaration of the flagged part matches D. Above, `[Audit]` is flagged on methods that don't carry `[Reviewed]`.

Edge cases:

- `on` applies to declaration parts only. With `reference` or `conversion` it is an error: tests of the referenced symbol go on the occurrence's line or under the verb, and the surroundings go under `inside` or `outside`.
- `require` needs `on`. `forbid` without `on` tests every declaration that can have the part.
- `on either` and `on except` take a block of alternatives or exclusions (section 7).

#### 5.4.2 `inside` and `outside`

```text
forbid reference System.Console
    inside method not modifier=static

forbid reference System.Guid.NewGuid
    outside Contoso.Minimal.Consumer.OrderIds
```

The declarations around an occurrence are every declaration it is written in, from the innermost out, and the namespaces that contain them, up to but not including the global namespace. For a declaration part, the owning declaration counts as around it.

A reference belongs to the innermost declaration it is written in or attached to:

- a parameter's type to the parameter;
- a field's or local's type and initializer to that variable (`int a, b;` to `a`);
- a base type or an attribute to the declaration that lists it;
- an accessor's body to its property or event.

A lambda is not a declaration. Its parameters are.

`inside D` holds when at least one declaration around the occurrence matches D. All of D's tests must hold for that one declaration: `inside method not modifier=static` means "inside a method that doesn't write `static`".

`outside D` holds when no declaration around the occurrence matches D.

```text
forbid [Annotations.Audit]
    inside class
```

Above, `[Audit]` is flagged on a class, and on any member or nested type inside a class.

Edge cases:

- D may be a namespace name or glob. `inside Contoso.Api` holds in `Contoso.Api.Orders` too, since the namespace `Contoso.Api` contains it.
- The global namespace is not a declaration, so `inside any` holds for anything inside a type or a named namespace.
- `inside not …` is an error that suggests `outside …`: every occurrence is inside some declaration that fails a test, such as a namespace around it. `outside not …` is an error that suggests `inside …`: it would need every declaration around the occurrence to match.
- `outside A or B` holds when no declaration around the occurrence matches A or B. Two operands without `or`, as in `outside A B`, are an error that suggests `or`.
- In `inside` and `outside`, including in a selector used there, `file="G"` tests the document the occurrence is written in: the document of the part of each declaration around it. A namespace or partial type declared in other documents too doesn't bring them along.
- `inside expression` and `outside expression` are covered in section 5.6.

#### 5.4.3 `via`

```text
forbid conversion any System.Linq.IQueryable to any System.Collections.IEnumerable
    not via System.Linq.Queryable.*
```

`via M` holds when the value is an argument of a method, constructor, indexer or delegate that matches M. An extension method's receiver is its first argument, so `db.Orders.ToList()` goes via `System.Linq.Enumerable.ToList`. For a reference, the value is the one the reference reads, as `System.DateTime.Now` is an argument in `Log(System.DateTime.Now)`. `not via M` holds when `via M` doesn't.

Edge cases:

- A value that isn't an argument, as in an assignment, a return, a cast or a `foreach`, goes via nothing: `via M` doesn't hold and `not via M` does.
- `via` and `not via` apply to `reference` and `conversion` only. With a declaration part they are an error.
- M is a line of tests on the member, as in `via System.String.Join or constructor`.

#### 5.4.4 `where`

```text
forbid reference System.Threading.Tasks.Task<_>.Result or System.Threading.Tasks.Task.Wait
    where custom InAsyncCode
```

A test on the occurrence itself. Its only test is `custom M`, where M takes a `Reference` (section 6.14).

Edge cases:

- `where` applies to `reference` only. With a conversion or a declaration part it is an error.
- A `custom` under `where` whose method takes an `ISymbol` is an error that suggests putting it under the occurrence.

### 5.5 Subjects at a glance

| Position | Subject |
| --- | --- |
| `reference C`, and the tests under the verb | The referenced symbol |
| `conversion C1 to C2` | C1, and the tests under the verb: the value's type. C2: the type it converts to |
| `require base C`, and the tests under the verb | Each base type of the declaration |
| `on D` | The owning declaration |
| `inside D`, `outside D` | Each declaration around the occurrence |
| `via M` | The member the value is passed to |
| `where C` | The occurrence |
| A selector's body | The subject where the selector is used |
| A line under another line | The subject of the line above |
| `base X` | Each base type of the subject |
| `any X` | The subject, then each base type |
| `declared in X` | Each declaration around the subject symbol |
| `returns X` | The subject's type |
| A type argument | That type argument |
| A parameter list entry | That parameter's type |

### 5.6 Expression trees

```text
forbid reference QueryOperator
    outside expression
```

`expression` is a place an occurrence can be inside: a lambda that the compiler converts to `Expression<TDelegate>`, `LambdaExpression` or another type deriving from `System.Linq.Expressions.Expression`. A query provider translates such a lambda instead of running it. The lambda may enclose the occurrence at any depth, so a delegate lambda nested in an expression lambda is inside the expression too.

Edge cases:

- `expression` is valid only alone on an `inside` or `outside` line, with a `reference` or `conversion` occurrence. With other tests on the line or under it, anywhere else, or with a declaration part, it is an error.
- A lambda converted to a delegate is not an expression.

### 5.7 Type variables in effects

```text
rule MIN010 "Implement a validator on its request's handler"
    message "{declaration} validates {$T} but doesn't handle it"

    require base Contoso.IHandler<$T> or Contoso.IHandler<$T, _>
        on class
            base Contoso.IValidator<$T>
```

A type variable binds in a `base` test under the `on` of a `require base` effect, on the `on` line or a line right under it, where the variable is a whole type argument. The occurrence uses the binding.

- Each construction a `base` test matches is a binding. `class Handler : IValidator<Command>` binds `$T` to `Command`, and must then have a base `IHandler<Command>` or `IHandler<Command, _>`.
- A declaration with several bindings is checked once for each, and each binding that fails reports.
- Every `$T` in one effect is the same type. `base IConverter<$T, $T>` matches `IConverter<int, int>` only.
- `_` matches any type and binds nothing.
- A type parameter binds as itself, so `class Handler<TRequest> : IHandler<TRequest>, IValidator<TRequest>` satisfies MIN010.
- `{$T}` in the message or a fix title prints the bound type.

Edge cases:

- A variable that the occurrence uses and nothing binds is an error. Bind it, or write `_`.
- A variable anywhere else is NOSFY002: in a `forbid`, in a `require` of another part, in a selector, in `inside` or `outside`, inside `or`, `either`, `not` or `except`, on a line under another line, in a test other than `base`, and inside another type argument, as in `IHandler<List<$T>>`.
- A `{$U}` placeholder for a variable the effect doesn't bind is an error.

## 6. Conditions

A condition is made of tests, on lines (section 7). This section defines each test. A test holds or doesn't hold for its subject (section 5.5).

### 6.1 Symbol names

```text
Contoso.Orders.Order
System.DateTime.Now
```

A name without wildcards holds for the symbol it names, and nothing else, with the exceptions below.

Edge cases:

- A type name doesn't include its subtypes. `System.Exception` doesn't match `InvalidOperationException`. Use `any` or `base` (section 6.5).
- A member name holds for the member and its overrides. An interface member's name also holds for its implementations, implicit or explicit, in types that implement the interface. A method of the same name in a type that doesn't implement it doesn't match. This holds in every position.
- A namespace name holds for that namespace, not the namespaces under it. Use a glob, `Contoso.**`, or `declared in`.
- A method name without a parameter list holds for every overload.
- A name without type arguments is the type without them: `System.Threading.Tasks.Task` isn't `Task<int>`, and `System.Threading.Tasks.Task<..>` is both. A name that only generic types have, as `System.Collections.Generic.List`, names nothing; the example runner reports it (NOSFY011) and suggests `List<_>` or `List<..>`. The example runner warns about such a name (NOSFY014) unless the rule also names one of the generic types, or takes the name with `any` or `base` and the generic types derive from it. `base System.Threading.Tasks.Task` holds for a type deriving from `Task<int>`, since `Task<int>` derives from `Task`. A name in a parameter list gets no warning: a parameter is an exact type. The warning suggests `X<..>`, and `any X` too when the generic types derive from X.

### 6.2 Globs

```text
Contoso.**.Infrastructure
**.Main
```

A glob holds for a symbol whose full name matches it (section 2.6).

Edge cases:

- Only namespaces, types and members have a full name. Parameters, locals, type parameters, local functions, lambdas and accessors never match a glob.
- A constructor's name is its type's name: `**.Order.Order`. An explicit interface implementation is named after the member it implements.
- A segment with type arguments, as in `IHandler<_, _>`, matches that arity only. Type arguments other than `_` in a glob are NOSFY002.
- A type doesn't match a glob through its base types.
- The first segment may be an alias.

### 6.3 Type arguments

```text
System.Collections.Generic.List<int>
Contoso.IHandler<any Contoso.Command, _>
Contoso.IHandler<System.Collections.Generic.List<_>>
```

A constructed name holds for that construction. Each type argument tests the corresponding type argument: a name holds for that type exactly, `any X` for X and its subtypes, `_` for any type, and `$T` for any type, binding it.

Edge cases:

- A type argument written as a name matches by identity, not through base types or conversions: `IHandler<object>` doesn't match `IHandler<string>`; `IHandler<any object>` does.
- A type parameter is a type argument of its own. `IHandler<Command, _>` doesn't match `IHandler<TRequest, int>`.
- Nullable annotations don't count: `IHandler<string>` matches `IHandler<string?>`.
- A generic method's name takes type arguments the same way: `System.Linq.Enumerable.Cast<int>`, and `Cast<_>` for the overloads with one type parameter.
- Only a name's last segment may have type arguments other than `_`. `Task<_>.Result` names the property on every construction of `Task<T>`; `Task<int>.Result` is NOSFY002.
- The example runner checks that each type argument names a type.

### 6.4 Parameter lists

```text
System.Console.WriteLine(string)
System.Console.WriteLine()
System.String.Join(.., char, ..)
Newtonsoft.Json.JsonConvert.SerializeObject(.., Newtonsoft.Json.JsonSerializerSettings, ..)
method(.., Contoso.Orders.Order, ..)
```

A parameter list holds for a method, constructor, local function, delegate or indexer whose parameters match it in order. Each entry other than `..` is a type name that matches one parameter's type. `..` matches any run of parameters, including none. Without `..`, the list must match every parameter: `WriteLine(string)` is the overload with one `string` parameter, and `WriteLine()` the one with none.

Edge cases:

- A type name matches as a type argument does, exactly. `M(System.Array)` doesn't match `M(int[])`, and a parameter list can't take `any` (section 13).
- A C# type keyword stands for its `System` type.
- A parameter matches its type as declared or as constructed, so `IEnumerable<_>` matches both `Join(string, IEnumerable<string>)` and `Join<T>(string, IEnumerable<T>)`.
- An extension method's receiver is its first parameter.
- `(.., A, .., B, ..)` means A comes before B. For two types in either order, write `Name(.., A, ..)`, then `Name(.., B, ..)` on a line under it.
- `_` on its own is an error: a parameter list names each type. A kind or other test as an entry is an error.
- `(..)` holds for every parameter list, so it is an error.
- A list may follow a name, a glob, or the last of the tests that share a line, and goes with that test: `access=public method(.., System.Threading.CancellationToken)`.

### 6.5 `base` and `any`

```text
base System.Exception
base MediatR.IRequestHandler<_, _>
base class modifier=abstract
any System.Threading.Tasks.Task
any
```

`base X` holds when a base class or interface of the subject, at any depth, matches X. Each base type is tested on its own, so `base class modifier=abstract` holds for a type with an abstract base class. Interfaces count when the type, a base type or an interface it extends declares them. A type parameter's base types are its constraints.

`any X` holds when the subject matches X, or `base X` holds. It is X or anything that derives from or implements X. `any` alone holds for everything.

```text
selector DataAccess
    either
        any Microsoft.EntityFrameworkCore.DbContext
        any System.Data.IDbConnection
```

`base`, `any`, `declared in` and `returns` take the rest of the line as their operand, as a clause word does. `base A or B` is `base (A or B)`: a type with a base matching A or B. The innermost keyword takes the line: `not base A or B` is `not (base (A or B))`, and `base any A or B` is `base (any (A or B))`.

Edge cases:

- `base X` doesn't hold for X itself.
- Every class, struct, enum and delegate has `object` as a base class, through `System.ValueType`, `System.Enum` or `System.Delegate` where it has those. So `base X` holds for structs, enums and delegates that implement X, and `base class` holds for them too. Add `class` where the kind matters.
- An interface has no base class. `base System.Object` doesn't hold for an interface.
- `base A or base B` is an error that asks for one `base`. To join a `base` test with another test by `or`, put the `base` test last: `B or base A`.
- A `not` in the operand of `base`, `any` or `declared in`, as in `base not X` or `base A or not base B`, is an error that suggests `not base X`, `not any X` or `not declared in X`. `base not X` would hold for almost every type, since `object` is a base that isn't X; `declared in not X` would hold for almost every symbol, since a namespace around it doesn't match. `returns not X` tests one type and is allowed.

### 6.6 `declared in`

```text
selector Infrastructure = declared in Contoso.**.Infrastructure

selector Banned
    either
        BannedType
        declared in BannedType
```

`declared in X` holds when a declaration around the subject symbol, up to its namespaces, matches X. The symbol itself doesn't count. `declared in BannedType` holds for the members and nested types of a banned type. `declared in Contoso.Orders` holds for the types and members of `Contoso.Orders` and of the namespaces inside it.

Edge cases:

- `declared in` tests where a symbol is declared. `inside` tests where an occurrence is written. In a selector, `inside` is an error that suggests `declared in`.
- The global namespace is not a declaration, so `not declared in any` holds for a top-level type.
- `declared in` may stand wherever a test goes.

### 6.7 `returns`

```text
returns bool

returns either
    any System.Threading.Tasks.Task
    System.Threading.Tasks.ValueTask
    System.Threading.Tasks.ValueTask<_>
```

`returns X` holds when the type of the subject matches X: a method's return type, or the type of a property, field, parameter or local. `returns either` and `returns except` take a block, whose lines test the returned type.

Edge cases:

- Constructors, destructors, events and types have no type to test, so `returns` doesn't hold for them.
- `returns System.Array` doesn't hold for `int[]`. Write `returns any System.Array`.
- `returns System.Threading.Tasks.Task` doesn't hold for `Task<int>`, and the example runner warns (NOSFY014, section 6.1).

### 6.8 Kinds

| Keyword | Holds for |
| --- | --- |
| `namespace` | A namespace |
| `type` | Every named type, nested ones included |
| `class` | A class, record classes included |
| `struct` | A struct, record structs included. Not enums, and not `System.Void` |
| `interface`, `enum`, `delegate` | That kind of type |
| `record` | Record classes and record structs |
| `member` | A method, constructor, property, field or event |
| `method` | What a type declares as a method, operators, conversions, destructors and explicit interface implementations included. Not constructors, accessors, local functions or lambdas |
| `constructor` | Instance and static constructors |
| `property` | A property, indexers included |
| `field` | A field, constants and enum members included |
| `event` | An event |
| `parameter` | A parameter |
| `type_parameter` | A generic type parameter |
| `local` | A local variable or local constant, `foreach`, `catch` and pattern variables included |
| `local_function` | A local function |
| `nested` | A type declared inside another type |

### 6.9 `access=`

```text
on field access=private|none
on method access=public
```

`access=A` holds for a declaration that writes the accessibility keywords A:

| Value | Holds for a declaration that writes |
| --- | --- |
| `public` | `public` |
| `internal` | `internal` |
| `protected` | `protected` |
| `private` | `private` |
| `private_protected` | `private protected` |
| `protected_internal` | `protected internal` |
| `none` | No accessibility keyword |

Each value matches those keywords alone: `access=internal` doesn't hold for `protected internal`. `access=none` holds for a declaration that writes no accessibility keyword, whatever C# makes of it: a member without one, which is private, a top-level type without one, which is internal, an interface member, and every parameter, local and namespace. For what C# makes private, write `access=private|none`.

Edge cases:

- `|` separates alternatives, and the test holds when one does.
- A symbol from a referenced assembly writes the accessibility the compiler records, except where C# implies it: an interface or enum member's `public`, and an accessor's when it is its property's.
- A member the compiler generates in source, such as a default constructor or a record's `Equals`, writes nothing: no `access=` value holds for it, not even `access=none`.

### 6.10 `modifier=`

```text
selector Unsealed
    class
    not modifier=sealed|static|abstract

selector Shared = field modifier=static|const
```

`modifier=K` holds for a declaration that writes the keyword K, one of `static`, `abstract`, `sealed`, `virtual`, `override`, `async`, `readonly`, `partial` and `const`. `|` separates alternatives, and the test holds when the declaration writes one of them. A keyword that C# implies doesn't count:

- A const doesn't write `static`. Write `modifier=static|const` for both.
- A struct, enum or delegate doesn't write `sealed`.
- An interface and its members don't write `abstract`, and an interface member with a body doesn't write `virtual`.
- A readonly struct's members, and a property without a setter, don't write `readonly`.

Edge cases:

- A symbol from a referenced assembly has no declaration to read. It writes a keyword when the compiler records it and C# doesn't imply it, by the list above. `async` and `partial` don't survive compilation, so they never hold for one. A member the compiler generates in source writes no keyword, so no `modifier=` value holds for it.
- A bare modifier or access word, as in `inside static`, is an error: write `modifier=static`.
- To test two written keywords together, write two `modifier=` tests: `field modifier=static modifier=readonly`.

### 6.11 Attributes

```text
[Xunit.Fact]
[Annotations.Audit] method
```

`[A]` holds for a declaration that carries attribute A, or one deriving from A. Name resolution follows section 3.11, so the `Attribute` suffix may be left out.

Edge cases:

- On the verb's line, `[A]` is the occurrence and flags the attribute itself (section 5.3.3). Anywhere else it tests the declaration that carries it.
- To flag references to symbols that carry an attribute, test it in the reference or in a selector: `selector Audited = [Contoso.Audit]`, then `forbid reference Audited`.

### 6.12 Name facets

```text
prefix="I" capitalization=pascal_case
suffix="Async"
word="Manager"|"Helper"
```

| Facet | Holds when the name |
| --- | --- |
| `prefix="P"` | Starts with P |
| `suffix="S"` | Ends with S |
| `word="W"` | Contains W as a whole word |
| `capitalization=S` | Has style S, once the prefix and suffix it holds come off |

The facets of one name form one test. They stand side by side on a line, and lines under one parent that each hold only facets join that test too. The prefix and suffix come off before the style is checked, so `prefix="I" capitalization=pascal_case` accepts `IRepository` and rejects `Item`. Alternatives stay apart: each side of `or`, and each line under `either` or `except`, is a name test of its own, so `prefix="I" or suffix="Service"` holds for a name with either.

On the verb's line, the facets test the name a declaration writes. Anywhere else, they test the subject's simple name.

Edge cases:

- A name has at most one of each facet. A second `prefix=` is an error that suggests `|`.
- A name's facets stand side by side. Another test between them, as in `prefix="I" interface capitalization=pascal_case`, is an error.
- `not` before one facet negates it. `not` before several takes them in parentheses: `type not (prefix="I" capitalization=pascal_case)` holds for a type whose name fails the test. `not prefix="I" capitalization=pascal_case` is an error, and so is a `not` between facets.
- Two name tests on one line are an error. With `not`, as in `type not (prefix="I") not (suffix="Impl")`, the error suggests a line for each: two `not` lines each hold, so they exclude names with either facet, while `not (prefix="I" suffix="Impl")` excludes names with both.
- `prefix=` and `suffix=` compare text as written, ordinally. `prefix="I"` alone holds for `Item`. Add a capitalization to compare words: `prefix="I" capitalization=pascal_case` doesn't hold for `Item`.

#### 6.12.1 Words

A name splits into words at `_` and other characters that aren't letters or digits, around runs of digits, and at case changes:

| Name | Words |
| --- | --- |
| `OrderManagerFactory` | `Order`, `Manager`, `Factory` |
| `MAX_RETRIES` | `MAX`, `RETRIES` |
| `IOStream` | `IO`, `Stream` |
| `Http2Client` | `Http`, `2`, `Client` |

`word=` compares whole words, ordinally.

#### 6.12.2 Capitalization styles

The values are those of `.editorconfig` naming styles:

| Value | The rest of the name |
| --- | --- |
| `pascal_case` | Starts with a capital and has no `_`. A two-letter acronym may be all capitals (`IOStream`, `OrderID`); a longer one may not (`HttpClient`, not `HTTPClient`) |
| `camel_case` | As `pascal_case`, but starts with a small letter |
| `all_upper` | Capitals and digits, in words joined by single `_` |
| `all_lower` | Small letters and digits, in words joined by single `_` |
| `first_word_upper` | A capital, then small letters and digits only, as in `Orderline` |

An empty rest satisfies every style, so `prefix="T" capitalization=pascal_case` accepts `T`. An unknown style is an error that lists the five.

#### 6.12.3 `{expected}` for names

For `require` with name facets, `{expected}` is the name that would pass: the name's words, recased to the style, with the prefix and suffix added when missing.

| Name | Facets | `{expected}` |
| --- | --- | --- |
| `MAX_RETRIES` | `capitalization=pascal_case` | `MaxRetries` |
| `count` | `prefix="_" capitalization=camel_case` | `_count` |
| `ORDER_ID` | `capitalization=pascal_case` | `OrderId` |
| `OrderLine` | `capitalization=all_lower` | `order_line` |
| `Item` | `prefix="I"` | `IItem` |
| `Paid` | `prefix="Is"\|"Has" capitalization=pascal_case` | `IsPaid` |
| `Has_lines` | `prefix="Is"\|"Has" capitalization=pascal_case` | `HasLines` |

- A two-letter word in capitals stays so in `pascal_case` and `camel_case` when the name has small letters (`IOStream`), and not otherwise (`ORDER_ID` gives `OrderId`).
- A name holds a prefix when the prefix ends in a character that isn't a letter or digit, or a word of the name starts right after it. `Item` holds no prefix `"I"`. Likewise for a suffix.
- With alternatives, `{expected}` takes the alternative the name holds, or else the first.
- In the title of a fix derived from `forbid prefix=` or `forbid suffix=`, `{expected}` is the name without the prefix or suffix. In any other effect's message or fix title other than a `require`'s, `{expected}` is an error.

#### 6.12.4 Which names are tested

On the verb's line, name facets test names the author chooses: namespaces (each segment of a dotted name), types, enum members, methods, properties, fields, events, parameters (lambdas' included), type parameters, local functions and locals. They skip:

- an override's name, an interface member implementation's name, and the parameters and type parameters of those;
- constructors, destructors, operators, conversions and indexers;
- extern members;
- the implementation part of a partial method or property;
- a positional record's parameters;
- discards;
- a namespace that a referenced assembly also declares;
- code the compiler or a generator produces.

A declaration written in several places, such as a partial type, is tested once, at its first declaration.

### 6.13 `file=`

```text
file="Legacy*.cs"
file="*.g.cs"|"*.Designer.cs"
```

As a test, `file="G"` holds for a symbol with a declaration in a document whose file name, without directories, matches G. `|` separates alternatives.

Edge cases:

- `*` matches any run of characters and `?` one character (section 2.6).
- `{name}` is the symbol's simple name without generic arity. Any other placeholder is an error.
- A `/` or `\` in G is an error.
- Names compare ordinally, case included.
- A symbol from a referenced assembly has no document, so it never matches.
- In `inside` and `outside`, `file=` tests the document the occurrence is written in (section 5.4.2).
- On the verb's line, `file=` behaves as section 5.3.7 says.

### 6.14 `custom`

```text
selector Ledger = custom IsLedger
```

`custom M` calls a static method M on the generated analyzer class. The class is `partial`, so the analyzers project adds methods to it. The method may have any accessibility. Its signature decides what it tests:

| Signature | Tests | Valid in |
| --- | --- | --- |
| `static bool M(ISymbol symbol)` | A symbol | Any position but `where` |
| `static Func<ISymbol, bool> M(Compilation compilation)` | A symbol, with setup once per compilation | Any position but `where` |
| `static bool M(Reference reference)` | An occurrence | `where` |
| `static Func<Reference, bool> M(Compilation compilation)` | An occurrence, with setup | `where` |

`Nosfy.Engine.Reference` has `Symbol`, `Syntax`, `SemanticModel`, `Operation`, `Site` (the declaration the reference is written in or attached to) and `CancellationToken`.

Edge cases:

- No method of that name, no overload with a valid signature, or several, are errors.
- A method that takes a `Reference` outside `where`, or one that takes a symbol inside `where`, is an error.
- A `custom` test runs after the other tests beside it, whatever their order, so it sees only subjects they accept. Two `custom` tests keep their written order.
- In a `forbid reference` effect, a `custom` that no name narrows is a warning (NOSFY005): the analyzer then binds every name in the code. This covers a `custom` among the reference's tests, in a selector the reference uses, and under `inside`. A name narrows it when it is joined to it by AND: a symbol name, a glob with a name in it, or a selector or `or` chain made only of such names. A `custom` under `where` is narrowed by the reference's names.

### 6.15 Selectors as conditions

```text
selector TestMethod = method [Xunit.Fact]

rule STYLE003 "Awaitable methods end with Async"
    require suffix="Async"
        on Awaitable
            except
                TestMethod
                **.Main
```

A selector's name is a test that holds when the selector's body holds for the subject. The body tests the subject of the position where the name is used: under `reference`, the referenced symbol; under `on`, the owning declaration; under `inside`, each declaration around the occurrence.

Edge cases:

- A selector never changes the occurrence kind. `forbid reference S` flags references to symbols that match S, whatever S contains.
- A selector's `declared in` tests where the subject symbol is declared, in every position.
- A selector name goes on a line of its own (section 7.7).

## 7. Logic

### 7.1 Lines and AND

Each line holds one test, an `or` chain, or tests that share a line (section 7.7). The lines under a line refine it. What "refine" means depends only on the parent line:

| Parent | Children |
| --- | --- |
| A verb with its occurrence | Tests that narrow the occurrence, then clauses (section 5.1) |
| A line ending in `either` | Alternatives: one holds |
| A line ending in `except` | Exclusions: none holds |
| Any other line | Further tests ANDed with the line, on the line's subject |

```text
on property
    returns bool
```

Above, the declaration is a property and its type is `bool`.

Edge cases:

- Under a clause's line, the children test the clause's subject.
- Under a line that switches the subject, as `returns X`, `base X`, `any X` or `declared in X`, the children test the line's own subject, not the related symbol: they are ANDed with the line. Only a block after `either` or `except` at the end of such a line tests the related symbol.
- Under a `not X` line, the children are not negated: `not X` and each child hold.

### 7.2 `or`

```text
reference System.DateTime.Now or System.DateTime.UtcNow
on field or local
```

`A or B or C` holds when one of the tests holds. `or` joins single tests on one line.

Edge cases:

- `or` can't span lines. For alternatives of several lines, use `either`.
- Each side of `or` is one test. A side made of tests that share a line, as in `method or property not modifier=static`, is an error that suggests `either`, since it would read two ways.
- `either` and `except` can't be a side of `or`.
- `not` takes the one test after it, so `not A or B` is `(not A) or B`, and `A or not B` is `A or (not B)`.
- `base`, `any`, `declared in` and `returns` take the rest of the chain: `base X or Y` is `base (X or Y)` (section 6.5).

### 7.3 `not`

```text
not modifier=static
not [Annotations.Reviewed]
not System.Console.Error
type not nested
```

`not A` holds when A doesn't. `not` takes the one test after it, or the facets of one name in parentheses (section 6.12). It may stand before any test, and before each of the tests that share a line.

Edge cases:

- `not` before a clause word is allowed only as `not via` (section 5.4). `not inside` and `not outside` are errors that suggest `outside` and `inside`.
- `inside not …` and `outside not …` are errors (section 5.4.2).
- `require not …` is an error (section 5.2).
- For several excluded tests on lines of their own, use `except`.

### 7.4 `either`

```text
either
    any Microsoft.EntityFrameworkCore.DbContext
    any System.Data.IDbConnection
```

`either` holds when one of the lines under it holds. A line under an alternative refines that alternative (AND):

```text
on either
    parameter
    local not modifier=const
```

Above, the declaration is a parameter, or a local that isn't constant.

Edge cases:

- `either` with no lines under it is an error.

### 7.5 `except`

```text
on Awaitable
    except
        TestMethod
        **.Main
```

`except` holds when none of the lines under it holds. A line under an exclusion refines that exclusion (AND), so the exclusion applies only when both hold.

Edge cases:

- `except` has only the block form. With no lines under it, it is an error.
- `inside except` is accepted; section 13 asks whether it should be an error, as `inside not` is.

### 7.6 Keywords that take a block

A keyword that takes a test, followed by `either` or `except` at the end of its line, takes the block below as that test:

```text
returns either
    bool
    System.Nullable<bool>

on except
    nested
```

This works after `reference` (whose block is the tests under the verb), `require base` (likewise), `on`, `inside`, `outside`, `via`, `not via`, `where`, `not`, `returns`, `base`, `any` and `declared in`.

### 7.7 What may share a line

Two forms put more than one test on a line:

- **Tests without an operand**: a kind, `[A]`, `modifier=`, `access=`, `file=` and the facets of one name. They share a line in any order, each with an optional `not` before it, and each holds (AND): `type not nested`, `class not modifier=abstract access=public`, `[Xunit.Fact] method access=public`, `field access=private|none not modifier=static|const`, `interface prefix="I" capitalization=pascal_case file="I*.cs"`. A parameter list may follow the last of them and goes with it. The docs write the kind first, then attributes, then `key=` tests, though examples also put an attribute first.
- **An `or` chain** of single tests: `System.DateTime.Now or System.DateTime.UtcNow`.

A keyword and its operand share a line: `returns bool`, `base class modifier=abstract`, `declared in Contoso.**`, `not modifier=static`, `on interface`. The operand of `base`, `any`, `returns` and `declared in` is the rest of the line.

A test with an operand (`base`, `any`, `returns`, `declared in`), a name or pattern, `custom` and a selector name each go on a line of their own, so a `not` after them would have no clear operand. `class System.IO.File` and `class base System.Exception` are errors: write the second test on a line under the first.

Parentheses hold a parameter list, and a name's facets after `not`. They group nothing else.

## 8. Messages and placeholders

```text
message "{member} uses {symbol}; write through ILogger instead"
```

A message is a string with placeholders. Each placeholder has one meaning:

| Placeholder | Value | Available for |
| --- | --- | --- |
| `{rule}` | The rule ID | Every rule |
| `{symbol}` | The symbol a `reference` refers to | `reference` |
| `{declaration}` | The owning declaration of a flagged part | Declaration parts |
| `{member}` | The member or type the occurrence is written in. For a declaration part, the owning declaration | Every rule |
| `{attribute}` | The flagged or required attribute's class | `[A]` |
| `{modifier}` | The flagged or required keyword | `modifier=K`, `access=A` |
| `{file}` | The document's file name | `file=` |
| `{from}`, `{to}` | A conversion's source and target types | `conversion` |
| `{expected}` | What a `require` asks for: the name or file name that would pass, the keyword, the attribute, or the base type (in C# form when it is one name, as in `Contoso.IHandler<Contoso.Command, _>`, and as written otherwise) | `require`, and the title of a fix derived from `forbid prefix=` or `forbid suffix=` |
| `{name}` | The simple name of `{declaration}` or `{symbol}` | Every rule but `conversion` |
| `{$T}` | The type `$T` is bound to | Effects that bind `$T` |

`{symbol}`, `{declaration}`, `{member}`, `{from}`, `{to}` and `{$T}` write a symbol in full, as the C# compiler's messages do: `Contoso.App.Checkout.Total(Contoso.Infra.Store)`. A parameter, local or type parameter is written by its name.

Edge cases:

- An unknown placeholder is an error.
- A placeholder used where the table gives it no value is an error. `{declaration}` in a `reference` rule's message is one, and so is `{expected}` in a `forbid` rule's message.
- Fix titles take the same placeholders as messages.

## 9. Fixes

````text
fix "Seal {declaration}"
    example 1
    becomes ```
        public sealed class GetOrderHandler : MediatR.IRequestHandler<int, string> { }
        ```
````

A `fix "Title"` becomes a code fix in the IDE. A rule (or case) may have several, after its examples. A fix holds actions, one per line, then examples. The title takes message placeholders.

### 9.1 Derived fixes

A fix with no actions is derived from the effect:

| Effect | Derived fix |
| --- | --- |
| `require [A]` | Adds `[A]` |
| `forbid [A]` | Removes the attribute |
| `require modifier=K` | Adds K |
| `forbid modifier=K` | Removes K |
| `require access=A` | Writes A in place of the declaration's access keywords, or adds it where it has none |
| `require` with name facets | Renames to `{expected}`, one code action per alternative |
| `forbid prefix=` | Renames to the name without the prefix |
| `forbid suffix=` | Renames to the name without the suffix |
| `require file=` | Renames the document to `{expected}` |

Any other effect has no derived fix: `forbid reference`, `forbid conversion`, `require base`, `forbid file=`, `forbid capitalization=` and `forbid word=`. A fix with no actions on one of them is an error.

Edge cases:

- An added modifier goes in the usual C# order: access, `static`, `extern`, `new`, `virtual`, `abstract`, `sealed`, `override`, `readonly`, `unsafe`, `required`, `volatile`, `async`, `ref`, `partial`. `require access=private_protected` writes `private protected`.
- A removed modifier takes the space after it. The result may not compile, as when `abstract` comes off a member without a body.
- An added attribute goes after the declaration's other attributes, on a line of its own when the declaration starts its line. It is written with its short name when the document's usings reach the type, and in full otherwise, without `Attribute` either way. No using is added.
- A rename whose result isn't an identifier, is a keyword, or still matches a `forbid`, isn't offered.
- The document rename is offered only when the document declares no other top-level type.

### 9.2 Actions

| Action | Effect |
| --- | --- |
| `substitute "{name}Async"` | On a rule that flags declarations by their names, files or base types: renames the owning declaration across the solution. The string is the new name; `{name}` is the current one |
| ``substitute `…` ``, or `substitute` and a C# block | On a `reference` rule: replaces the flagged reference with the C# |
| `add M` | Adds the modifier keyword M |
| `remove M` | Removes the modifier keyword M |
| `add [C#]` | Adds the attributes the brackets hold, as C# |
| `remove [A]` | Removes each attribute A, or one deriving from A |
| `custom M` | Calls `static Task<Document> M(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)` |

`substitute` replaces what the rule flags, so what it does depends on the effect.

```text
fix "Use JsonSerializer.Serialize"
    substitute `global::System.Text.Json.JsonSerializer.Serialize($todo("Pass the value to serialize"))`

fix "Add Async to {declaration}"
    substitute "{name}Async"

fix "Make {declaration} a controller"
    add [global::Microsoft.AspNetCore.Mvc.Route("api/[controller]")]
    custom AddControllerBase
```

The actions apply in order, as one code action. Each action gets the diagnostic moved past the code the actions before it changed. The fix is offered where every action is.

Edge cases:

- `substitute` on a rule that flags attributes or modifiers is an error. On a `conversion` rule it is NOSFY002; a `custom` fix writes the change.
- A rename by `substitute` is a string. It can't contain `$todo`, `{symbol}` or `{member}`, and the result must be a C# name.
- A replacement by `substitute` replaces the code the reference writes: a call with its arguments, a member access with its receiver, a type name with what qualifies it. It isn't offered in a using directive or after `?.`.
- M in `add M` and `remove M` is `public`, `internal`, `protected`, `private`, or one of the keywords of `modifier=`. An added access keyword replaces the declaration's own.
- `add [C#]` holds what goes inside one pair of attribute brackets: one attribute, or several separated by commas. It takes the template's placeholders and `$todo`. Aliases don't apply inside it. A second pair of brackets on the line is an error, and so are empty brackets.
- `remove [A]` takes one name, as `[A]` does in a test. It is offered where the declaration has an attribute written with A's simple name.
- `add M` is offered where the declaration lacks M. `remove M` is offered where it has it.

### 9.3 Fix places

```text
fix "Mark {member} as reviewed"
    add [global::Annotations.Reviewed] to member

fix "Make the type static"
    add static to type
```

For a declaration part, `add` and `remove` act on the owning declaration. For a `reference` or `conversion` rule, they act on a declaration around the occurrence:

| After `add` | After `remove` | Declaration |
| --- | --- | --- |
| `to member` (the default) | `from member` (the default) | The member around the occurrence |
| `to type` | `from type` | The type around the occurrence |

Edge cases:

- `add` takes `to`, and `remove` takes `from`. `remove … to type` is an error that suggests `from type`.
- A place on a declaration-part rule is an error: leave it out to change the flagged declaration.
- A place other than `member` or `type` is an error.

### 9.4 Templates and TODO markers

A template is the C# in `substitute`, as an inline template or a block, or the C# between the brackets of `add [...]`. After placeholders are filled in and each `$todo` is written as its comment, a `substitute` template parses as a C# expression, or as a type where the reference is a type name in a type-only position.

| Text | Means |
| --- | --- |
| `{name}` | The flagged symbol's simple name |
| `{symbol}` | The referenced symbol, as a message prints it |
| `{member}` | The member the occurrence is written in, as a message prints it |
| `{{`, `}}` | A literal brace |
| `$todo("note")` | A TODO comment marking a span left for a person |
| `$todo("note", code)` | The same, in front of `code` |

`$todo("note")` writes `/* TODO(<RuleId>): note */`. The note may use `{name}`, `{symbol}` and `{member}`. A comment of the form `TODO(<RuleId>): note` that names a rule of the file raises that rule on the comment, with the message `Left to finish: note`, so work a fix leaves stays visible until a person deletes the marker. In a rule with cases, markers use the rule's ID. A code action that writes markers says so in its preview.

Edge cases:

- Any other placeholder, a single brace, a `$todo` without a quoted note, and a `$todo(` without its `)` are errors. An empty template is an error.
- Any other `$` is C#, so `$"…"` needs no escape. Parentheses nest, so a `$todo`'s code may contain calls.
- Write type names in full, as `global::System.Text.Json.JsonSerializer`. The fix adds a using directive and writes the short form.
- In an interpolation hole, a `global::` name goes in parentheses, since C# reads the first `:` as a format: `$"{{(global::System.DateTime.UtcNow)}}"`. Without them it is an error.
- A C# syntax error in a template is reported under its own `CS` ID, at its place in the template.

### 9.5 Fix-all and renames

- Fix-all applies a fix to every diagnostic it covers. It covers a fix when it covers every action.
- A rename by `substitute`, renames derived from name facets, and document renames use solution-wide rename. Fix-all leaves these out.
- A fix with one code action per alternative gives the first the equivalence key `<RuleId>.<case>.<fix>`, and the others that key with `/2`, `/3` and so on.
- Each diagnostic carries its case's number and the placeholders' values in its properties, so the code fix offers the reporting case's fixes and fills in their titles.

## 10. Examples

Examples are C# that a rule must or must not report. They run at every build, and a failing one fails the build (NOSFY010).

### 10.1 Rule examples

````text
example "a call to DateTime.Now" file="Clock.cs" ```
    public class Clock
    {
        public System.DateTime Read() => System.DateTime.[|Now|];
    }
    ```

nonexample "TimeProvider is the replacement" ```
    public class Clock
    {
        public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();
    }
    ```
````

| Form | Passes when |
| --- | --- |
| `example` with `[\| \|]` spans | The rule reports at every marked span and nowhere else |
| `example` without spans | The rule reports at least once |
| `nonexample` | The rule reports nothing |

The description is optional and is shown when the example fails. `file="path"` is the document's path, relative to the project, and defaults to `Example.cs`. Rules that test `file=` need it.

Edge cases:

- Examples come after the effect and before the fixes.
- Each example compiles with the file's preludes and packages, against its target, and is checked against this rule (or case) only. Compiler errors fail the example. Diagnostics of other rules are ignored.
- An example also fails when the analyzer throws on its code.
- A nonexample with `[| |]` spans fails.
- Removing every span from an example changes what it checks: it then passes when the rule reports anywhere in its code. To see an example fail, as when checking that a rule catches a mistake, change its code or move a span.
- A `becomes` block after a rule's example is an error: only an example inside a fix has one.

### 10.2 Fix examples

````text
fix "Rename the file to {expected}"
    example file="Orders/Service.cs" ```
        namespace Orders { public class [|OrderService|] { } }
        ```
    becomes file="Orders/OrderService.cs" ```
        namespace Orders { public class OrderService { } }
        ```
````

Inside a fix, `example` and its block are followed by `becomes` and a block, on the next line at the same indentation. The first block is checked as an example. The fix is applied to each diagnostic in it, one at a time, and the result must equal the `becomes` block, which must raise no diagnostic of the rule.

`example N` with no block takes as its first block, with its path, the Nth `example` of the same case, or of the rule when it has no cases. It counts from 1 and skips nonexamples. That example is checked once, as an example; when it fails, the fix's example isn't run.

```text
fix "Seal {declaration}"
    example 1
    becomes ```
        public sealed class GetOrderHandler : MediatR.IRequestHandler<int, string> { }
        ```
```

Edge cases:

- An `example N` with no Nth example in scope is an error that says how many examples there are.
- `becomes file="path"` is the path after the fix. It defaults to the first block's path, and the fixed document's path must equal it, so a fix that renames the document needs it.
- When the fix has one code action per alternative, the example applies the first.
- A fix has no nonexamples. A nonexample inside a fix is an error.
- An example in a fix without a `becomes` block is an error.
- A `becomes` block may have the compile errors that code left at TODO markers causes: errors in the code after a marker, and a call's complaints about its arguments when a marker is among them. Any other compile error fails it. The markers in a `becomes` block don't count as raising the rule.

### 10.3 Selector examples

````text
selector Handler
    base MediatR.IRequestHandler<_, _>
    not modifier=abstract

    example "a concrete handler" ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

| Form | Passes when |
| --- | --- |
| `example` with `[\| \|]` spans | Of the symbols the example declares, the selector matches exactly the marked ones |
| `example` without spans | The selector matches at least one symbol the example declares |
| `nonexample` | The selector matches no symbol the example declares |

Edge cases:

- A selector's examples come after its tests. A selector written with `=` keeps its test on that line and its examples under it.
- A span covers a name. A span on a reference checks that the selector matches the symbol it refers to. A span that isn't a name fails the example.
- The checked symbols are those declared in the example's source. Implicit ones, such as default constructors, aren't checked.
- A symbol declared in several places counts as marked when any of its names is marked.

### 10.4 When examples run

After the rule set builds, the example runner checks each file the compiler accepted, in stages, each only when the one before it passed:

1. The packages restore for the file's target.
2. The preludes compile.
3. Every name a selector or rule uses resolves (NOSFY011), unless an `assembly` provides it. A selector named like a type or namespace the examples see is NOSFY011 too. A non-generic type name with generic types of the same name is the warning NOSFY014.
4. The examples run (NOSFY010). A rule's examples run once the rule's own names resolve, and a selector's once its names resolve.

The runner reports each problem at its place in the `.nosfy` file. A warning doesn't fail the run.

## 11. Grammar

The grammar uses W3C EBNF: `::=` defines, `?` `*` `+` mean optional, zero or more and one or more, `'x'` is a keyword or punctuation, and `|` separates alternatives. `NEWLINE`, `INDENT` and `DEDENT` come from the lexer (section 2.3). This is a readable form of [nosfy.ebnf](../nosfy.ebnf), which the parser is generated from; it agrees with it production by production, with some productions folded together.

```ebnf
/* File structure */
File            ::= ( Header ( NEWLINE FileBody )? | FileBody )?
FileBody        ::= Item ( NEWLINE Item )*
Header          ::= 'namespace' QualifiedName ( 'version' INTEGER )?
                  | 'version' INTEGER
Item            ::= Alias | Selector | Prelude | Target | Package | Assembly | Rule

Alias           ::= 'alias' IDENT '=' QualifiedName
Selector        ::= 'selector' IDENT ( '=' Tests SelectorBlock? | SelectorBlock )
SelectorBlock   ::= INDENT SelectorItem ( NEWLINE SelectorItem )* DEDENT
SelectorItem    ::= Line | Example
Prelude         ::= 'prelude' ( 'assembly' '=' STRING )? CODE_BLOCK
Target          ::= 'target' STRING
Package         ::= 'package' STRING 'version' '=' STRING
Assembly        ::= 'assembly' STRING INDENT Provides ( NEWLINE Provides )* DEDENT
Provides        ::= 'provides' Pattern

/* Rules */
Rule            ::= 'rule' IDENT STRING
                    INDENT ( Setting NEWLINE )* ( RuleBody | Case ( NEWLINE Case )+ ) DEDENT
RuleBody        ::= Effect ( NEWLINE Example )* ( NEWLINE Fix )*
Case            ::= 'case' INDENT ( 'message' STRING NEWLINE )? RuleBody DEDENT
Setting         ::= 'severity' ( 'error' | 'warning' | 'info' | 'hidden' )
                  | 'category' STRING | 'message' STRING | 'because' STRING | 'help' STRING

/* Effects */
Effect          ::= ( 'forbid' | 'require' ) Occurrence
                    ( INDENT EffectLine ( NEWLINE EffectLine )* DEDENT )?
EffectLine      ::= Clause | Line
Occurrence      ::= 'reference' Tests
                  | 'conversion' Tests 'to' Tests
                  | Part
Part            ::= Facet+
                  | 'modifier' '=' Modifiers
                  | 'access' '=' Accesses
                  | '[' TypeRef ']'
                  | 'file' '=' Literals
                  | 'base' Tests
Clause          ::= 'not'? ClauseWord Line
ClauseWord      ::= 'on' | 'inside' | 'outside' | 'via' | 'where'

/* Conditions */
Block           ::= INDENT Line ( NEWLINE Line )* DEDENT
Line            ::= Tests Block?
Tests           ::= Test ( 'or' Test )*
Test            ::= 'not' Test
                  | 'either' | 'except'
                  | 'base' Test | 'any' Test? | 'declared' 'in' Test | 'returns' Test
                  | 'custom' IDENT
                  | 'expression'
                  | DeclarationHeader
                  | Pattern Parameters?
DeclarationHeader ::= HeaderPart ( 'not'? HeaderPart )* Parameters?
HeaderPart      ::= '[' TypeRef ']'
                  | 'modifier' '=' Modifiers
                  | 'access' '=' Accesses
                  | 'file' '=' Literals
                  | '(' Facet+ ')'
                  | Facet
                  | Kind
Kind            ::= 'namespace' | 'type' | 'class' | 'struct' | 'interface' | 'record' | 'enum'
                  | 'delegate' | 'member' | 'method' | 'constructor' | 'property' | 'field'
                  | 'event' | 'parameter' | 'type_parameter' | 'local_function' | 'local' | 'nested'
Modifiers       ::= ModifierKeyword ( '|' ModifierKeyword )*
ModifierKeyword ::= 'static' | 'abstract' | 'sealed' | 'virtual' | 'override'
                  | 'async' | 'readonly' | 'partial' | 'const'
Accesses        ::= Access ( '|' Access )*
Access          ::= Accessibility | 'private_protected' | 'protected_internal' | 'none'
Accessibility   ::= 'public' | 'internal' | 'protected' | 'private'
Parameters      ::= '(' ( Parameter ( ',' Parameter )* )? ')'
Parameter       ::= '..' | TypeRef

/* Names */
Facet           ::= ( 'prefix' | 'suffix' | 'word' ) '=' Literals
                  | 'capitalization' '=' Style ( '|' Style )*
Style           ::= 'pascal_case' | 'camel_case' | 'all_upper' | 'all_lower' | 'first_word_upper'
Literals        ::= STRING ( '|' STRING )*
Pattern         ::= PatternPart ( '.' PatternPart )*
PatternPart     ::= NamePart | '*' | '**'
TypeRef         ::= NamePart ( '.' NamePart )*
NamePart        ::= IDENT GenericSuffix?
GenericSuffix   ::= '<' ','* '>'                                   /* an error that suggests '_' */
                  | '<' TypeArgument ( ',' TypeArgument )* '>'
TypeArgument    ::= TypeRef | '..' | 'any' TypeRef | '$' IDENT
QualifiedName   ::= IDENT ( '.' IDENT )*

/* Fixes */
Fix             ::= 'fix' STRING
                    ( INDENT ( FixAction ( NEWLINE FixAction )* ( NEWLINE FixExample )*
                             | FixExample ( NEWLINE FixExample )* ) DEDENT )?
FixAction       ::= 'substitute' ( STRING | INLINE_CSHARP | CODE_BLOCK )
                  | 'add' CSHARP_ATTRIBUTES FixPlace?
                  | 'add' Modifier FixPlace?
                  | 'remove' '[' TypeRef ']' FixPlace?
                  | 'remove' Modifier FixPlace?
                  | 'custom' IDENT
Modifier        ::= Accessibility | ModifierKeyword
FixPlace        ::= ( 'to' | 'from' ) ( 'member' | 'type' )

/* Examples */
Example         ::= ( 'example' | 'nonexample' ) STRING? FileName? CODE_BLOCK
FixExample      ::= 'example' ( STRING? FileName? CODE_BLOCK | INTEGER )
                    NEWLINE 'becomes' FileName? CODE_BLOCK
FileName        ::= 'file' '=' STRING

/* Template text: the content of a substitute template, after the lexer */
TemplateText    ::= ( TemplateChar | Placeholder | '{{' | '}}' | Todo | '(' TemplateText ')' )*
TemplateChar    ::= [^{}()]
Placeholder     ::= '{' IDENT '}'
Todo            ::= '$todo(' STRING ( ',' TemplateText )? ')'
```

Tokens:

| Token | Form |
| --- | --- |
| `IDENT` | A letter or `_`, then letters, digits and `_`. Letters include Unicode letters. `@` before a keyword makes it an identifier |
| `STRING` | `"…"` on one line, with `\"`, `\\`, `\n`, `\t` |
| `INTEGER` | Digits |
| `INLINE_CSHARP` | `` ` `` C# text on one line, with no backtick, `` ` `` |
| `CODE_BLOCK` | Three backticks, optional `csharp` or `cs`, the lines up to a line holding only three backticks |
| `CSHARP_ATTRIBUTES` | After `add`, `[` C# text `]` on one line, with nested brackets and strings balanced |
| Comments | `//` to the end of the line, and `/*` to `*/` |

The rule ID is an `IDENT`; its form is checked after parsing. Inside parentheses the lexer emits no layout tokens.

The grammar accepts some text that later checks reject. Those checks are in section 12, among them: the order of a rule's lines, which clauses go with which occurrence, a test after a clause or under a part, the reach of `base`, `any`, `returns` and `declared in` over the rest of an `or` chain, the grouping of a name's facets and the `not` before them, an `or` side of several tests, `inside not` and `outside not`, one value in an occurrence's `modifier=`, `access=` and `file=`, `require access=none`, type arguments and type variables where they aren't supported, and placeholder use.

## 12. Diagnostics

Each diagnostic is reported at the text it names. Where a correct form exists, its message shows it. The messages quoted below are the compiler's, with the names from its feature tests.

| ID | Severity | Reported by | Means |
| --- | --- | --- | --- |
| NOSFY001 | Error | Compiler | Syntax error, lexical errors and the order of a rule's lines included |
| NOSFY002 | Error | Compiler | A feature the grammar accepts but the compiler doesn't support yet |
| NOSFY003 | Error | Compiler | Invalid rule definition: a check made after parsing failed |
| NOSFY004 | Error | Compiler | The compiler threw: a bug in Nosfy |
| NOSFY005 | Warning | Compiler | A `custom` condition that no name narrows |
| NOSFY010 | Error | Example runner | An example or nonexample failed its check, or its code made the analyzer throw |
| NOSFY011 | Error | Example runner | A name that doesn't resolve in the examples' compilation, or a selector with the name of a type or namespace there |
| NOSFY012 | Error | Example runner | A package restore that failed without a NuGet error |
| NOSFY013 | Error | Example runner | The analyzer assembly didn't load |
| NOSFY014 | Warning | Example runner | A non-generic type name that has generic types of the same name |
| NOSFY020 | Error | Generated analyzer | A name or glob that an `assembly` provides and its source doesn't declare |
| `NU….` | Error | Example runner | A package that doesn't restore, under NuGet's own ID |
| `CS….` | Error | Both | A C# error in a fix template (compiler), or in a prelude, example or `becomes` block (runner), under its own ID |

The compiler generates no analyzer for a file with errors. A line reports at most one syntax error, and a line with a syntax error reports no NOSFY003.

### 12.1 Layout and lexical

| Mistake | ID | Message |
| --- | --- | --- |
| A tab in indentation | NOSFY001 | `Indent with spaces, not tabs` |
| A line indented deeper where no block may open | NOSFY001 | `Expected the end of the line, found an indented line` |
| A line shallower than the line before it that matches no open indentation | NOSFY001 | `This line's indentation matches no enclosing line` |
| An unterminated string, comment or template | NOSFY001 | `Unterminated string`, `Unterminated comment`, ``Unterminated template; close it with ` on the same line, or use a ``` block for C# on several lines`` |
| An unterminated code block | NOSFY001 | ``Unterminated code block; close it with ``` on a line of its own`` |
| Code after a block's opening fence | NOSFY001 | ``A code block's opening ``` ends its line; the code starts on the next line`` |
| A code block language other than `csharp` or `cs` | NOSFY001 | `Unexpected code block language 'python'; use csharp or cs` |
| A character the lexer can't read, as the `-` in `type-parameter` | NOSFY001 | `Unexpected character '-'` |
| A space after `$` | NOSFY001 | `'$' starts a type variable, and its name follows with nothing between, as in 'IHandler<$T>'` |
| A `using` line | NOSFY001 | `There is no 'using'; write names in full, or shorten them with 'alias', as in 'alias Mvc = Microsoft.AspNetCore.Mvc'` |
| An unknown `capitalization=` value | NOSFY001 | `Expected pascal_case, camel_case, all_upper, all_lower or first_word_upper, found identifier 'snake_case'` |
| An unknown `modifier=` value | NOSFY001 | `Expected 'static', 'abstract', 'sealed', 'virtual', 'override', 'async', 'readonly', 'partial' or 'const', found …` |
| A bare modifier word, as in `inside static` | NOSFY001 | `Expected a test, such as a name, a kind or 'modifier=static', found 'static'` |
| An empty literal | NOSFY003 | `An empty prefix holds for every name; give the text it must have`; `A word has at least one letter or digit; give the word to look for`; `A file glob needs a file name to match, as in "{name}.cs"` |
| A lone `*` or `**` as a name | NOSFY003 | `'*' needs a dotted name, as in 'Contoso.*'; write 'any' to match every symbol` |
| Empty type arguments, as in `Dictionary<,>` | NOSFY003 | `Write 'Dictionary<_, _>' for any type arguments; '_' stands for one` |
| A directory in a file glob | NOSFY003 | `A file glob matches a document's file name, and directories aren't compared; leave out the directories` |
| A placeholder other than `{name}` in a file glob | NOSFY003 | `Unknown placeholder '{type}' in a file glob; use {name}, the type's simple name` |

### 12.2 Lines and logic

| Mistake | ID | Message |
| --- | --- | --- |
| A test with an operand, a name or a pattern after other tests on a line, as in `class System.IO.File` in a selector | NOSFY001 | `Expected the end of the line, found identifier 'System'; …` with advice for the line's position |
| Another test between a name's facets | NOSFY003 | `A name's facets are one test, so they stand side by side on the line` |
| `not` before several facets, as in `type not prefix="I" capitalization=pascal_case` | NOSFY003 | `'not' takes all of a name's facets, so they go in parentheses after it: 'not (prefix="I" capitalization=pascal_case)'` |
| `not` between facets | NOSFY003 | `'not' takes all of a name's facets, so it goes before them, with the facets in parentheses: 'not (prefix="I" capitalization=pascal_case)'` |
| Two negated name tests on one line | NOSFY003 | `A line holds one name test; to exclude names that match either, put this one on a line of its own, as 'not (suffix="Impl")'` |
| Parentheses around facets without `not` | NOSFY003 | `Parentheses hold a name's facets after 'not'; without 'not', write the facets side by side` |
| An `or` side of several tests, as in `method or property not modifier=static` | NOSFY003 | `'or' joins single tests, and this side has several; for alternatives of several tests each, write 'either' with one alternative on each line under it` |
| `either` or `except` as a side of `or` | NOSFY003 | `'either' takes its alternatives on the lines indented under it, so it can't be one side of 'or'; put the other tests among them` |
| `either` or `except` with no lines under it | NOSFY003 | `'either' takes its alternatives on the lines indented under it, one per line` |
| `base A or base B` (likewise `any`, `returns`, `declared in`) | NOSFY003 | `'base' takes every test after it on the line, so write it once, as in 'base A or B'` |
| A second facet of one kind, as in `prefix="I" prefix="T"` | NOSFY003 | `A name has one 'prefix=', and this is its second; give the alternatives in one, separated by '\|', as in 'prefix="A"\|"B"'` |
| An undeclared selector or alias | NOSFY003 | `No selector or alias is named 'Unknown'; write a symbol's full name, as in 'Contoso.Orders.Unknown', or declare a selector, as in 'selector Unknown = class'` |

### 12.3 Effects

| Mistake | ID | Message |
| --- | --- | --- |
| A verb with no occurrence | NOSFY001 | `A 'forbid' needs what it forbids on its line, as in 'forbid reference System.Console'; to forbid every reference in a place, write 'forbid reference any' with 'inside Contoso.Domain' under it` |
| A verb followed by a name, as in `forbid System.Console` | NOSFY001 | `Expected what the effect flags: 'reference', 'conversion', an attribute such as '[System.Obsolete]', 'modifier', a name test such as 'suffix="Async"', 'file=' or 'base', found identifier 'System'; to report where a symbol is used, write 'reference' before it, as in 'forbid reference System.Console'` |
| A second occurrence under the verb | NOSFY001 | `An effect has one occurrence, on the verb's line; for several checks under one ID, use 'case' blocks` |
| More tests after a part on the verb's line, as in `forbid modifier=static class` | NOSFY001 | `Expected the end of the line, found 'class'; the part an effect flags stands alone on the verb's line, so test its declaration on a line under it, as in 'on class'` |
| A test under a part | NOSFY003 | `A modifier has nothing to narrow, so the lines under it are clauses; test its declaration under 'on', as in 'on class'` |
| A test after a clause | NOSFY003 | `Tests that narrow the occurrence come before the clauses; to refine the 'inside' line, indent this line under it` |
| Tests under `require base A or B` | NOSFY003 | `Tests under 'base X or Y' would narrow only one of them; give each its own 'case'` |
| A clause in the middle of a line, or under another clause's line | NOSFY001 | `'inside' is a clause, so it goes on a line of its own, indented under the verb; …` |
| A clause outside an effect | NOSFY001 | `'inside' is a clause of an effect, so it goes under 'forbid' or 'require', indented` |
| `require reference` or `require conversion` | NOSFY003 | `A 'require' needs the part each declaration must have, such as 'modifier=sealed' or 'base System.IDisposable'; to report references, write 'forbid reference …'` |
| `require` without `on` | NOSFY003 | `A 'require' needs 'on' to say which declarations must have 'modifier=sealed', as in 'require modifier=sealed' with 'on class' under it` |
| `on` with `reference` or `conversion` | NOSFY003 | `'on' tests the declaration that owns a part, such as a modifier; …` |
| `via` with a declaration part | NOSFY003 | `'via' tests what a value is passed to, so it goes with 'reference' or 'conversion', and this effect flags a modifier` |
| `where` with a conversion or a declaration part | NOSFY003 | `'where' tests a reference with a 'custom' method that takes a Reference, and this effect flags a conversion` |
| `not inside`, `not outside` | NOSFY003 | `'not inside' is 'outside'; write 'outside Contoso.Api'` |
| `base not X`, `any not X`, `declared in not X` | NOSFY003 | `'base not X' would hold for almost every type, since 'object' is a base that isn't X; 'base' takes every test after it on the line, so to test that no base is X, write 'not base X'` |
| `inside not X` | NOSFY003 | `'inside not …' would hold inside any declaration that doesn't match, such as a namespace around it; write 'outside Contoso.Api' for no declaration around it to match` |
| `outside not X` | NOSFY003 | `'outside not …' would need every declaration around the occurrence to match, the namespaces around it too; write 'inside Contoso.Cli' for a declaration around it to match` |
| Two operands on an `outside` line | NOSFY001 | `Expected the end of the line, found identifier 'Contoso'; for either of two places, join them with 'or', as in 'outside Contoso.Cli or Contoso.Web'` |
| `expression` outside a clause | NOSFY003 | `'expression' is a place an occurrence can be written in, so it goes after a clause: 'inside expression' or 'outside expression'` |
| `expression` with other tests | NOSFY003 | `'expression' stands alone on an 'inside' or 'outside' line; put the other tests on a clause line of their own` |
| `inside expression` with a declaration part | NOSFY003 | `A declaration isn't written in an expression lambda, so 'inside expression' goes with 'reference' or 'conversion', and this effect flags an attribute` |
| An `on` whose declarations can't have the part | NOSFY003 | `This rule's declarations are namespaces, which can't be 'sealed', so it would never report; 'modifier=sealed' goes on classes, methods, properties and events` |
| `require modifier=const` | NOSFY003 | `A const needs a constant value, so adding the keyword can't meet 'require modifier=const'; use 'forbid' for the declarations that must not be const` |
| Several values in an occurrence | NOSFY003 | `A 'forbid modifier=' takes one keyword; for several, use a 'case' for each`; `A 'require access=' gives the one accessibility each declaration must have`; `A 'require file=' gives the one file name each type must be declared in` |
| `require access=none` | NOSFY003 | `A 'require' asks for a keyword, and 'access=none' is the lack of one; write 'require access=' with the keyword each declaration must have` |
| `require word=` | NOSFY003 | `A 'require' with 'word=' can't say which name would satisfy it; require a 'prefix=' or 'suffix=', or use 'word=' in a 'forbid'` |
| `require file=` with `*` or `?` | NOSFY003 | `A 'require file=' with a wildcard can't say which file name would satisfy it; give the whole name, as in 'file="{name}.cs"'` |
| A type variable that the occurrence uses and nothing binds | NOSFY003 | `Nothing binds '$T'; bind it in a 'base' line under 'on', as in 'on class' with 'base IValidator<$T>' under it, or write '_' for any type` |

### 12.4 Selectors, names and declarations

| Mistake | ID | Message |
| --- | --- | --- |
| A clause word in a selector | NOSFY001 | `'inside' is a clause of an effect, and a selector tests a symbol on its own; to test the declarations around it, write 'declared in', as in 'declared in Contoso.Domain'` |
| `reference` or `conversion` in a selector | NOSFY001 | `Expected a test, such as a name, a kind or 'modifier=static', found 'conversion'; …` |
| A selector written with `=` and lines of tests under it | NOSFY001 | `A selector written with '=' has its test on that line, and only examples under it; to write its tests on lines of their own, leave out the '=' and indent them under the selector's name` |
| A selector that refers to itself | NOSFY003 | `Selector 'Ping' refers to itself: Ping -> Pong -> Ping` |
| A name declared twice as an alias or selector | NOSFY003 | `A selector named 'Controller' is already defined`; `An alias is already named 'Orders'; a selector needs a name of its own` |
| A C# type keyword as an alias | NOSFY003 | `'bool' is a C# type keyword, so it can't be an alias` |
| An alias without `=` | NOSFY001 | `Expected '=', as in 'alias Mvc = Microsoft.AspNetCore.Mvc', found identifier 'System'` |
| A `provides` line with a glob other than `N.**`, or with type arguments | NOSFY003 | `'provides' takes an exact name, or one followed by '.**' for everything under it, as in 'Contoso.Orders.**'` |
| An assembly or `provides` line given twice | NOSFY003 | `The assembly 'contoso.orders' is already described; put its 'provides' lines together`; `'Contoso.Orders.**' is already provided by the assembly 'Contoso.Orders'` |
| A package ID or version that isn't valid, a range, or a floating version | NOSFY003 | `A package's version is one exact version, as in '8.0.0', so every build compiles the examples against the same assemblies; '1.*' floats` |
| A package given twice | NOSFY003 | `The package 'contoso.clocks' is already referenced` |
| A named prelude given twice | NOSFY003 | `A prelude named 'Contoso.Stubs' is already defined` |
| An unknown target, or a second one | NOSFY003 | `Unknown target 'net7.0'; use one of netstandard2.0, netstandard2.1, net472, net8.0, net9.0, net10.0`; `A file has at most one 'target'` |
| A file name that isn't a C# identifier | NOSFY003 | `A rules file's name is its analyzer's class name, so 'class' must be a C# identifier that isn't a keyword; rename the file, as in 'Class.nosfy'` |
| An unknown language version | NOSFY003 | `Unknown language version 2; this compiler understands version 1` |
| A parameter list entry that isn't a type name or `..` | NOSFY001 | `Expected '..' or a name, found 'class'; a parameter list holds parameter types and '..', as in 'Join(.., char, ..)'` |
| `_` or `(..)` as a parameter list | NOSFY003 | `'_' stands for any type argument; a parameter list names each type`; `'(..)' holds for every parameter list; leave it out, or list a type to look for, as in '(.., string, ..)'` |
| A `custom` with no method, no valid signature, or several | NOSFY003 | `'custom Missing' calls a static method Missing on the partial class Contoso.Custom.Invalid, and it has none; add one such as 'static bool Missing(ISymbol symbol)'` |
| A `custom` taking a `Reference` outside `where` | NOSFY003 | `'custom InAsync' takes a Reference, which tests the occurrence itself, so it follows 'where', as in 'where custom InAsync'; here it tests a symbol, so take an ISymbol instead` |
| A `custom` taking a symbol under `where` | NOSFY003 | `'where' tests the occurrence itself, so its 'custom IsDomain' takes a Reference, as in 'static bool IsDomain(Reference reference)'; to test the referenced symbol, put 'custom IsDomain' under the occurrence` |
| A `custom` in a `forbid reference` that no name narrows | NOSFY005 | `'custom IsObsolete' runs on every reference in the project. Refine the selection to reduce calls to the custom method.` |

### 12.5 Messages and fixes

| Mistake | ID | Message |
| --- | --- | --- |
| An unknown placeholder | NOSFY003 | `Unknown placeholder '{nope}' in message; use {rule}, {symbol}, {declaration}, {member}, {attribute}, {modifier}, {file}, {from}, {to}, {expected} or {name}` |
| A placeholder with no value for the rule's occurrence | NOSFY003 | `'{declaration}' prints the declaration that owns a flagged part, such as a modifier, and this message is for a rule that flags references` |
| `{expected}` outside a `require` | NOSFY003 | `The '{expected}' placeholder is what a 'require' asks for, and this message is for a rule that flags references` |
| A `{$U}` the effect doesn't bind | NOSFY003 | `Unknown placeholder '{$U}' in message; this rule's effect binds {$T}` |
| A single `{` in a message or template | NOSFY003 | `A '{' in message starts a placeholder; write '{{' for a brace of its own` |
| A fix with no actions on an effect with no derived fix | NOSFY003 | `There is no autofix for a rule that forbids a reference, as 'forbid reference System.Console'. The body of the fix must be defined` |
| `substitute` on an attribute or modifier rule | NOSFY003 | `'substitute' replaces a flagged reference or renames a flagged declaration, and this rule flags attributes` |
| A rename by `substitute` with a `$todo`, or that isn't a C# name | NOSFY003 | `On a rule that flags declarations, 'substitute' gives the new name, as in "{name}Async"; a name has no room for a $todo` |
| An unknown placeholder in a template or note | NOSFY003 | `Unknown placeholder '{receiver}' in a fix template; use {name}, {symbol} or {member}, and '{{' and '}}' for braces of their own` |
| A malformed `$todo` | NOSFY003 | `A $todo starts with its note in quotes, on one line and without '*/', as in $todo("Translate the settings")`; `This template's $todo( has no closing ')'` |
| An empty `substitute` template | NOSFY003 | `A 'substitute' template is a C# expression once its $todo markers are written, and this one is empty` |
| A `global::` name in an interpolation hole | NOSFY003 | `In an interpolation hole, C# reads the first ':' of 'global::' as the start of a format; put the expression in parentheses, as in {{(global::System.DateTime.UtcNow)}}` |
| Two pairs of brackets after `add` | NOSFY001 | `Write the attributes in one pair of brackets, separated by commas, as in 'add [System.Obsolete, System.Serializable]'` |
| Empty brackets after `add` | NOSFY003 | `The brackets of 'add [...]' hold C# attributes, separated by commas, as in 'add [global::System.Obsolete]'` |
| A place on a declaration-part rule | NOSFY003 | `'to member' says where 'add [global::System.Obsolete]' acts around a flagged reference or conversion, and this rule flags declarations that lack something; leave it out to change the flagged declaration` |
| `remove … to …` | NOSFY003 | `Write 'from type' after 'remove'` |
| A place other than `member` or `type` | NOSFY001 | `Expected 'member' or 'type', found identifier 'symbol'` |
| A `custom` fix with the wrong signature | NOSFY003 | `A fix's 'custom IsConsole' can't call static bool IsConsole(ISymbol symbol); it calls 'static Task<Document> IsConsole(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)'` |

### 12.6 Rules, cases and examples

| Mistake | ID | Message |
| --- | --- | --- |
| A rule's lines out of order | NOSFY001 | `Settings come before the effect` (or `before the cases`); `Examples come after the effect`; `Fixes come after the effect and its examples`; `A rule's examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block`; `A fix's actions come before its examples`; `A selector's tests come before its examples` |
| A rule without an effect | NOSFY001 | `Rule RUL004 has no effect; add a 'forbid' or 'require' line` |
| A rule without a title | NOSFY001 | `Expected a rule title, found the end of the line` |
| A metadata line twice | NOSFY003 | `'severity' is set more than once` |
| A rule ID of the wrong form, or used twice | NOSFY003 | `Rule ID 'rul2' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)`; `Rule ID 'RUL001' is already used in this rule set` |
| An unknown severity | NOSFY001 | `Expected error, warning, info or hidden, found identifier 'fatal'` |
| A rule with one case | NOSFY001 | `A rule with cases needs two or more; move this case's lines into the rule` |
| A rule with an effect and cases | NOSFY001 | `A rule has one effect or two or more cases, not both` |
| A case setting anything but `message` | NOSFY001 | `A case may set only 'message'; 'severity' belongs to the rule` |
| A `becomes` block after a rule's example | NOSFY001 | `Only an example inside a 'fix' has a 'becomes' block; indent the example under the fix it shows` |
| An example in a fix without `becomes` | NOSFY001 | `Expected 'becomes' on the next line, at the same indentation as 'example', with the code once the fix has run, found the end of the line` |
| A nonexample in a fix | NOSFY001 | `A fix's examples show what it writes, so a fix has no nonexamples; put the nonexample in the rule` |
| `example N` with no Nth example | NOSFY003 | `This case has 2 examples, so 'example 3' refers to none; a fix refers to them as 'example 1' to 'example 2', counting the case's examples but not its nonexamples` |
| An example with no code block | NOSFY001 | `Expected a code block, found the end of the line` |

### 12.7 Not supported (NOSFY002)

| Feature | Message |
| --- | --- |
| `forbid base` | `'forbid base' is not supported by this version of the rules compiler; to flag where a type is used as a base, write 'forbid reference' with the type, or test 'base' under 'on'` |
| `forbid access=` | `'forbid access=' is not supported by this version of the rules compiler; test 'access=' under 'on', or write 'require access=' with the accessibility each declaration must have` |
| `substitute` on a conversion rule | `'substitute' for a rule that flags conversions is not supported by this version of the rules compiler; write the change in C#, as a 'custom' fix` |
| Type arguments other than `_` before a name's last segment, on an attribute type, or in a glob | `A type argument in a pattern with wildcards is not supported by this version of the rules compiler`, and likewise |
| A type variable outside a `base` line under the `on` of a `require base` | `A type variable in a 'forbid' is not supported by this version of the rules compiler`, and likewise for a selector, a `require` of another part, a test other than a `base` line under `on`, and a variable inside another type argument |

### 12.8 Example runner and generated analyzer

| Problem | ID | Message |
| --- | --- | --- |
| A failing example | NOSFY010 | The rule's ID and the example's description, then what the check expected and found, as in `EXM001 example "marked in the wrong place": expected EXM001 at 'System' (3,28), but it was reported at 'Console' (3,35)` |
| A name that doesn't resolve and that no `assembly` provides | NOSFY011 | `'System.Consol' doesn't name a namespace, type or member in the examples' references (netstandard2.0)` |
| A name without type arguments that only generic types have | NOSFY011 | `'System.Collections.Generic.List' names only generic types, as System.Collections.Generic.List<T>, and a name without type arguments is a type without them; write 'System.Collections.Generic.List<_>' for that arity, or 'System.Collections.Generic.List<..>' for every arity` |
| A name in brackets that isn't one attribute type | NOSFY011 | `'Annotations.Flag' is ambiguous between Contoso.Annotations.Flag and Contoso.Annotations.FlagAttribute; write the full name, with the 'Attribute' suffix for the type that has it` |
| A selector named like a type or namespace the examples see | NOSFY011 | `Selector 'Handler' has the name of the type Handler in the examples' references (netstandard2.0) or preludes, so 'Handler' would mean two things; give the selector another name` |
| A non-generic type name with generic types of the same name | NOSFY014 (warning) | `'System.Threading.Tasks.Task' is System.Threading.Tasks.Task alone, not System.Threading.Tasks.Task<TResult>; write 'any System.Threading.Tasks.Task' for both`, or for a generic type that doesn't derive from it, `… write 'System.Action or System.Action<_>' for both` |
| A provided name or glob the analyzed assembly doesn't declare | NOSFY020 | Reported by the generated analyzer when it runs on that assembly |

## 13. Unresolved

These questions are open in this version of the language. The rest of the specification describes what the compiler does today.

1. **Types in the global namespace.** A single identifier is a selector, an alias or a C# type keyword, so outside a type argument a type declared in the global namespace, such as `Program`, can be named only through an alias: `alias Entry = Program`. Whether `global::Program` should parse, or the error for an undeclared selector should suggest the alias, is not decided.
2. **`substitute` on conversions.** `substitute` on a conversion rule is NOSFY002. Whether it should replace the converted value, and what its template's placeholders are then, is not decided.
3. **Parameter list entries.** An entry is a type name or `..`. Whether an entry may be any test, as in `M(any System.IO.Stream)` or `M(class)`, is not decided. Nor is whether a list can test `ref`, `out`, `in` and `params`.
4. **`inside except` and `outside except`.** `inside except` followed by X and Y holds inside any declaration that is neither X nor Y, which is almost everywhere, as with `inside not`. `outside except` holds only where every declaration around is X or Y. Both are accepted. Whether they are errors that suggest `outside either` and `inside either` is not decided.
5. **`via` on non-values.** For a reference, `via M` tests the value the reference reads. What it tests for a reference that is not an expression with a value, such as a type name or a method group, is not decided.
6. **Word separators.** Whether a word separator other than `_` can be chosen for `all_upper`, `all_lower` and the recasing of `{expected}`, as `.editorconfig`'s `word_separator` allows.
7. **Spaces around `=` and `|`.** A key, its `=` and its value are separate tokens, and the compiler accepts spaces between them, as in `prefix = "I"`, and around `|`. The docs write none. Whether the compiler should reject the spaces is not decided.
