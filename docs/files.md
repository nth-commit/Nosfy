# Files and layout

A `.nosfy` file is one rule set. It compiles to one analyzer class.

```text
namespace Contoso version 1        header (optional)

using Microsoft.EntityFrameworkCore     usings
using Mvc = Microsoft.AspNetCore.Mvc

target "net8.0"                    items: target, packages, preludes, selectors, rules
package "Microsoft.EntityFrameworkCore" "8.0.0"
prelude ``` ... ```
selector Handler ...
rule ARCH001 "..." ...
```

The order is fixed: the header, then the usings, then the items. Items may come in any order.

## Header

```text
namespace Contoso
namespace Contoso version 1
version 1
```

- `namespace` is the generated analyzer's namespace. Without it, the analyzer takes the analyzers project's `RootNamespace`. A file with neither is an error.
- The analyzer's class is named after the file, without its extension. `Minimal.nosfy` with `namespace Contoso` compiles to `Contoso.Minimal`, in `Contoso.Minimal.g.cs`. The file name must be a C# identifier that isn't a keyword.
- `version` is the language version. Only version 1 exists, and it is the default.
- The header must be the file's first line.

## Usings

```text
using Microsoft.EntityFrameworkCore
using Mvc = Microsoft.AspNetCore.Mvc
```

A `using` imports a namespace or declares an alias, as a C# using directive does. Usings come after the header and before any item. See [Name resolution](conditions.md#name-resolution) for how names use them.

## Target

```text
target "net8.0"
```

The framework whose reference assemblies the preludes and examples compile against. It doesn't change the analyzer, which always targets `netstandard2.0`. One of `netstandard2.0` (the default), `netstandard2.1`, `net472`, `net8.0`, `net9.0` and `net10.0`. At most one per file.

## Packages

```text
package "Microsoft.EntityFrameworkCore" "8.0.0"
package "Microsoft.AspNetCore.Mvc.Core" "2.3.0"
```

A NuGet package that the preludes and examples compile against, so its types need no stubs. It doesn't change the analyzer.

- The first string is the package's ID. The second is one exact version. Ranges (`[8.0.0,9.0.0)`) and floating versions (`8.*`) are errors, so every build compiles the examples against the same assemblies.
- A file has any number of packages. Each ID appears once, compared without case.
- The example runner restores the packages for the file's `target`, with NuGet's own restore in the runner's process. The packages' compile assemblies join the target's reference assemblies, with those of their dependencies. An assembly the target already has, such as a `System.*` package on `net8.0`, is left out.
- Restore reads `nuget.config` from the rules project's folder up, so private feeds and their credentials work as they do for the project. A feed that needs a credential provider, such as Azure Artifacts, uses it without prompting, as in a non-interactive build. Packages download to the global packages folder.
- Restore runs once per target and set of packages. The runner remembers the restored assemblies under `obj/nosfy/packages/`, and later builds read that list without restoring. `dotnet clean` doesn't remove it. Delete the folder to restore again.
- NuGet's vulnerability audit doesn't run for these packages. They are only compiled against, never shipped.
- A package that doesn't restore is reported at its `package` line under NuGet's own ID, such as `NU1101` for an unknown package or `NU1202` for one without assemblies for the target. The file's examples don't run.

The first build after adding a package needs the package's feed, unless the package is already in the global packages folder. With the packages already downloaded, a restore adds about 0.2 s to that build. Builds after it take no longer than without packages, and don't load NuGet.

A package and a prelude can be used together: the preludes see the packages' types.

## Preludes

````text
prelude ```
    namespace Microsoft.EntityFrameworkCore
    {
        public class DbContext { }
    }
    ```

prelude "Contoso.Stubs" ```
    namespace Contoso.Stubs { public class Clock { } }
    ```
````

C# that the examples compile with, usually stubs for the types the rules name, so examples compile without real package references.

- An unnamed prelude is added to every example's compilation in the file.
- A named prelude compiles to a separate assembly of that name, which every example references. Use one when a rule depends on `internal` visibility or on which assembly declares a type. Names are dotted (`Contoso.Stubs`) and unique within the file.
- A named prelude can reference the named preludes declared before it. It can't see the unnamed preludes' types, because those compile into each example. Unnamed preludes see every named prelude.

Prelude C# errors are reported at their place in the `.nosfy` file, under their own `CS` IDs. See [Examples](examples.md#when-examples-run).

## Selectors and rules

[Selectors](conditions.md#selectors) name a set of symbols. [Rules](rules.md) report diagnostics.

## Layout

Indentation is part of the syntax. A block is the lines indented under the line that opens it:

```text
rule ARCH001 "Controllers don't touch the database"
    severity error
    forbid DataAccess
        in Controller
```

- Indent with spaces. A tab is an error.
- The file's first line isn't indented.
- A line's indentation is the column of its first token. A line indented deeper than the line before it opens a block. A line at the same indentation continues the block. A shallower line closes blocks until its indentation matches an open one; a mismatch is an error.
- Blank lines and lines holding only comments don't count.
- Inside parentheses, line breaks and indentation don't count, so a parenthesized condition may span lines.

The lexer turns line structure into `NEWLINE`, `INDENT` and `DEDENT` tokens, which the grammar refers to. Elsewhere, whitespace and comments may appear between any two tokens.

## Lexical elements

| Element | Form |
|---|---|
| Comment | `// to the end of the line` or `/* ... */` |
| Identifier | Letters, digits and `_`, not starting with a digit. A leading `@` escapes a keyword: `Foo.@event` |
| String | `"..."`, on one line. Escapes: `\"`, `\\`, `\n`, `\t` |
| Integer | Digits |
| Code block | A fence of three backticks, as below |

Keywords are lowercase, case-sensitive and reserved. A C# name that is also a Nosfy keyword is written with a leading `@`, as in C#.

A code block opens with three backticks, optionally followed by `csharp` or `cs`, and ends at the first line whose only text is three backticks. The closing fence's indentation is stripped from every line, as in a C# raw string literal:

````text
    example ```
        public class Clock { }
        ```
````

## Grammar

[nosfy.ebnf](../nosfy.ebnf) is the syntax, in [W3C EBNF](https://www.w3.org/TR/xml/#sec-notation):

| Notation | Meaning |
|---|---|
| `A ::= B` | Definition |
| `A?` `A*` `A+` | Optional, zero or more, one or more |
| `'x'` | A keyword or punctuation |
| `[abc]` `[^abc]` | A character class, a negated character class |
| `/*= Name */` | The C# name of the option before it, in the generated syntax tree |

The compiler's parser is generated from this file. Its last section, Template text, describes the content of a fix [template](fixes.md#templates). The docs in this folder describe what the grammar can't: meaning, name resolution and the checks the compiler makes after parsing.
