# Files and layout

A `.nosfy` file is one rule set. It compiles to one analyzer class.

```text
namespace Contoso version 1        header (optional)

alias Mvc = Microsoft.AspNetCore.Mvc
target "net8.0"                    items: aliases, target, frameworks, packages, assemblies, preludes, selectors, typesets, rules
framework "Microsoft.AspNetCore.App"
package "Microsoft.EntityFrameworkCore" version="8.0.0"
prelude ``` ... ```
selector Handler ...
typeset Entity = ...
rule ARCH001 "..." ...
```

The header comes first. Items may come after it in any order.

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

## Aliases

```text
alias Mvc = Microsoft.AspNetCore.Mvc
alias Queryable = System.Linq.Queryable
```

A short name for a namespace or type. `Mvc.ControllerBase` then stands for `Microsoft.AspNetCore.Mvc.ControllerBase`, and `Mvc.**` for `Microsoft.AspNetCore.Mvc.**`.

- An alias may go anywhere among the items, even after the rules that use it. It applies to the whole file.
- The target is a full name. Other aliases don't apply to it.
- Aliases, selectors and typesets share one set of names, each used once. A second alias of a name is an error. A C# type keyword can't be an alias.
- An alias stands for the start of a name: `Mvc.ControllerBase`, `Mvc.**`. On its own, it stands for the whole name, so `forbid reference Queryable` uses it as a symbol test.
- An alias works in the names of symbol tests, type arguments, parameter lists, `remove attribute=` and `provides` lines. It doesn't apply to C# code: examples, preludes and templates, those of `add` included.
- Nothing checks the target itself. A name that starts with the alias is checked in full, and a pattern isn't checked, as without an alias.

Nosfy has no `using`. A `using` line is an error that shows the `alias` to write. See [Name resolution](conditions.md#name-resolution).

## Target

```text
target "net8.0"
```

The framework whose reference assemblies the preludes and examples compile against. It doesn't change the analyzer, which always targets `netstandard2.0`. One of `netstandard2.0` (the default), `netstandard2.1`, `net472`, `net8.0`, `net9.0`, `net10.0` and `net11.0`. At most one per file.

## Frameworks

```text
framework "Microsoft.AspNetCore.App"
```

A shared framework whose reference assemblies the preludes and examples compile against, beside the target's. A shared framework ships with .NET, and no NuGet package carries it, so ASP.NET Core's types need a `framework` line, not a `package`. It doesn't change the analyzer.

- The one framework is `Microsoft.AspNetCore.App`.
- It needs a .NET target: `net8.0`, `net9.0`, `net10.0` or `net11.0`. Its version is the target's.
- Each framework appears once per file.
- The runner carries the frameworks' reference assemblies, as it carries the targets', so a framework needs no restore and no feed.

## Packages

```text
package "Microsoft.EntityFrameworkCore" version="8.0.0"
package "Microsoft.AspNetCore.Mvc.Core" version="2.3.0"
```

A NuGet package that the preludes and examples compile against, so its types need no stubs. It doesn't change the analyzer.

- The string is the package's ID. `version=` gives one exact version. Ranges (`[8.0.0,9.0.0)`) and floating versions (`8.*`) are errors, so every build compiles the examples against the same assemblies.
- A file has any number of packages. Each ID appears once, compared without case.
- The example runner restores the packages for the file's `target`, with NuGet's own restore in the runner's process. The packages' compile assemblies join the target's reference assemblies, with those of their dependencies. An assembly the target already has, such as a `System.*` package on `net8.0`, is left out.
- Restore reads `nuget.config` from the rules project's folder up, so private feeds and their credentials work as they do for the project. A feed that needs a credential provider, such as Azure Artifacts, uses it without prompting, as in a non-interactive build. Packages download to the global packages folder.
- Restore runs once per target and set of packages. The runner remembers the restored assemblies under `obj/nosfy/packages/`, and later builds read that list without restoring. `dotnet clean` doesn't remove it. Delete the folder to restore again.
- NuGet's vulnerability audit doesn't run for these packages. They are only compiled against, never shipped.
- A package that doesn't restore is reported at its `package` line under NuGet's own ID, such as `NU1101` for an unknown package or `NU1202` for one without assemblies for the target. The file's examples don't run.

The first build after adding a package needs the package's feed, unless the package is already in the global packages folder. With the packages already downloaded, a restore adds about 0.2 s to that build. Builds after it take no longer than without packages, and don't load NuGet.

A package and a prelude can be used together: the preludes see the packages' types.

## Assemblies

```text
assembly "Contoso.Orders"
    provides Contoso.Orders.**

assembly "Contoso.Orders.Api"
    provides Contoso.Orders.Api.**
    provides Contoso.Startup
```

Says which project declares a name that the examples can't see. The analyzers project can't reference the projects it checks, so without this, a rule that names one of their types needs a stub in a prelude. The stub is copied from the rule, so a typo in the rule still resolves.

- The string is the project's assembly name, compared without case. It is quoted because it isn't a symbol name: it may hold hyphens, as in `"my-app.api"`, and aliases don't apply to it. Each assembly appears once.
- `provides N` covers the name N. `provides N.**` covers N and everything under it. Other wildcards are errors, `provides N.*` included.
- A member of a provided type needs a line of its own, as `provides Contoso.Orders.Repo.Delete`, or a line that covers everything under the type, as `provides Contoso.Orders.Repo.**`. `provides Contoso.Orders.Repo` covers the type alone, so a rule that names `Contoso.Orders.Repo.Delete` is NOSFY011 without one of those lines.
- An attribute's name in a rule may leave out the `Attribute` suffix that its `provides` line writes, as C# lets `[X]` do: `attribute=Contoso.Audit.Audited` with `provides Contoso.Audit.AuditedAttribute`.
- A generic name takes `_` for each type argument, as in `provides Contoso.IHandler<_, _>`. `provides Contoso.IHandler<..>` covers `IHandler` at every arity, none included, as `..` does in a test. Any other type argument is an error, since a `provides` line names a declared type, not a use of it.
- Assemblies may overlap. The longest name that covers a reference decides its assembly, whatever the order in the file. An exact arity wins over `<..>`, so with `provides Contoso.IHandler<..>` in one assembly and `provides Contoso.IHandler<_, _>` in another, `IHandler<_, _>` belongs to the second. Above, `Contoso.Orders.Order` belongs to `Contoso.Orders`, and `Contoso.Orders.Api.Startup` to `Contoso.Orders.Api`. If `Contoso.Orders` declares a type in the `Contoso.Orders.Api` namespace, give it an exact line, as in `provides Contoso.Orders.Api.Extensions`. The same line twice is an error.
- The example runner accepts a provided name that doesn't resolve in the examples. An example whose code uses provided names that nothing declares gets stubs for them, as does every example whose compilation lacks a provided type the rules test; see [Stubs for provided names](examples.md#stubs-for-provided-names).
- When the analyzer runs on the assembly, each exact name in a rule or selector that the assembly provides, and each `provides N` line, must be declared in its source. One that isn't is NOSFY020. A `provides N<..>` line needs one arity of N, and each arity a rule or selector names is checked on its own, so a rule that names `IHandler<_, _>` reports when only `IHandler<_>` is left. A name with a parameter list, as `Contoso.Orders.Repo.Get(System.Guid)`, also needs an overload declared there that the list matches.
- Each glob in a rule or selector that only the assembly can match, and each `provides N.**` line, must match at least one namespace, type or member its source declares. One that doesn't is NOSFY020 too.
- Only one assembly can match a glob when that assembly provides everything under the names before the first wildcard, and no other assembly provides a name under them. Above, `Contoso.Orders.Api.**` is checked. `Contoso.Orders.**.Startup` may match in either assembly and `Contoso.**.Infrastructure` in any, so they aren't.
- A rule can't ban a provided name or glob before the code exists, or after the last of it is deleted: the check fails until the rule goes too.
- Names that start with an alias are covered by their full names, in rules and in `provides` lines.

[samples/Minimal](../samples/Minimal) has an example: MIN005 names a class of the app's, and renaming the class fails the app's build.

The check runs only where the analyzer does. An assembly name that no project has, or a project that doesn't reference the analyzers, leaves its names unchecked. The check runs at the end of a compilation, so it shows in a build, and in an IDE only when that analyzes the whole solution.

## Preludes

````text
prelude ```
    namespace Microsoft.EntityFrameworkCore
    {
        public class DbContext { }
    }
    ```

prelude assembly="Contoso.Stubs" ```
    namespace Contoso.Stubs { public class Clock { } }
    ```
````

C# that the examples compile with, usually stubs for the types the rules name, so examples compile without real package references.

- An unnamed prelude is added to every example's compilation in the file.
- A prelude with `assembly="Name"` compiles to a separate assembly of that name, which every example references. Use one when a rule depends on `internal` visibility or on which assembly declares a type. Names are dotted (`Contoso.Stubs`) and unique within the file.
- A named prelude can reference the named preludes declared before it. It can't see the unnamed preludes' types, because those compile into each example. Unnamed preludes see every named prelude.

Prelude C# errors are reported at their place in the `.nosfy` file, under their own `CS` IDs. See [Examples](examples.md#when-examples-run).

## Selectors, typesets and rules

[Selectors](conditions.md#selectors) name a set of filters. [Typesets](conditions.md#typesets) name a set of types. [Rules](rules.md) report diagnostics.

## Layout

Indentation is part of the syntax. A block is the lines indented under the line that opens it:

```text
rule ARCH001 "Controllers don't touch the database"
    severity error
    forbid reference DataAccess
        inside Controller
```

- Indent with spaces. A tab is an error.
- The file's first line isn't indented.
- A line's indentation is the column of its first token. A line indented deeper than the line before it opens a block. A line at the same indentation continues the block. A shallower line closes blocks until its indentation matches an open one; a mismatch is an error.
- Blank lines and lines holding only comments don't count.
- Inside parentheses, line breaks and indentation don't count, so a [parameter list](conditions.md#parameter-lists) may span lines.
- A value continues on the next line when the line ends with `|` or the next line starts with `|`, and the next line is indented deeper than the line the value starts on. After a key's `=` at the end of a line, each line of the value starts with `|`. See [Values](conditions.md#values).

The lexer turns line structure into `NEWLINE`, `INDENT` and `DEDENT` tokens, which the grammar refers to. Elsewhere, whitespace and comments may appear between any two tokens.

## Lexical elements

| Element | Form |
|---|---|
| Comment | `// to the end of the line` or `/* ... */` |
| Identifier | Letters, digits and `_`, not starting with a digit. A leading `@` escapes a keyword: `Foo.@event` |
| String | `"..."`, on one line. Escapes: `\"`, `\\`, `\n`, `\t` |
| Integer | Digits |
| Inline code | C# between two backticks, on one line, with no escapes: `` substitute `System.DateTime.UtcNow` ``. See [Templates](fixes.md#templates) |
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
