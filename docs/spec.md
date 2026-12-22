# Nosfy language specification

This document defines the Nosfy rule language: the text of a `.nosfy` file, what each construct means, and the mistakes the compiler must report. A `.nosfy` file is a rule set. The compiler turns it into one Roslyn analyzer class and its code fixes, and the example runner checks the file's examples against that analyzer at build time.

The specification is semi-formal. Each construct has its syntax, its meaning, a short example and its edge cases. Section 11 has the grammar in EBNF, and [nosfy.ebnf](../nosfy.ebnf) is the grammar the parser is generated from. Section 12 lists the diagnostics for misuse. Section 13 lists the questions this version leaves open.

Terms used throughout:

- **Occurrence**: one place in C# source that a rule can report: a reference, a conversion, or a part of a declaration (an attribute, a modifier keyword, the accessibility keywords, a name, a file, a base list).
- **Declaration part**: an occurrence that belongs to a declaration: an attribute, a modifier keyword, the accessibility keywords, the declaration's name, the document it is declared in, or its base list.
- **Owning declaration**: the declaration a declaration part belongs to.
- **Subject**: the thing a condition tests: a symbol, a declaration, a type or the occurrence itself.
- **Filter**: one condition that holds or doesn't hold for a subject, written `key=value`, such as `modifier=static`, `is=System.Console` or `return=bool`, or a declared selector's name alone, such as `Controller`.
- **Symbol test**: a value that tests a symbol or a type, such as `System.Console`, `any(System.Exception)` or `class|struct`. `is=`, `attribute=`, `return=`, `type=`, `base=` and `declared_in=` take one, and so do type arguments, parameter list entries and the subjects of an occurrence.
- **Clause**: a line under the verb that starts with a clause word (`on`, `inside`, `not inside`, `via`, `not via`, `where`, `not where`) and says where the occurrence is.
- **Code as written**: `modifier=` checks the keywords a declaration writes, not what C# implies. `modifier=static` doesn't hold for a const. A symbol from a referenced assembly has no text, so it writes what the compiler records, less what C# implies. `access=` is the exception: it is the accessibility C# works out (section 6.9).
- "Is an error" means the compiler reports a diagnostic and generates no analyzer for the file. Section 12 gives each error's ID and message.

## 1. Overview

````text
namespace Contoso

target "net8.0"
framework "Microsoft.AspNetCore.App"
package "Microsoft.EntityFrameworkCore" version="8.0.0"

alias Mvc = Microsoft.AspNetCore.Mvc

selector Controller = base=Mvc.ControllerBase

rule ARCH001 "Controllers must not use data access directly"
    severity error
    message "{member} uses {symbol} directly; inject an application service instead"

    forbid reference any(Microsoft.EntityFrameworkCore.DbContext)
        inside Controller

    example "a controller that takes a DbContext" ```
        public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase
        {
            public OrdersController(Microsoft.EntityFrameworkCore.[|DbContext|] db) { }
        }
        ```
````

The file declares the analyzer's namespace, the target its examples compile against, the shared framework and the NuGet package they also reference, an alias, and a selector. The rule forbids references to `DbContext` or any type derived from it, written inside a type whose base types include `ControllerBase`. The example must raise the rule at the marked span and nowhere else.

## 2. Lexical structure

### 2.1 Lines and whitespace

A file is a sequence of lines. Within a line, tokens are separated by spaces. Whitespace between tokens is not significant, except inside a code block (section 2.5) and in the cases below.

Edge cases:

- A tab character in indentation is an error.
- A blank line, or a line holding only a comment, is ignored by the line tree (section 2.3).
- A type variable's `$` and its name have nothing between them: `$T`. A space after `$` is an error.
- A key, its `=` and its value are separate tokens (section 2.10), with nothing between them. A value has no spaces outside brackets (section 2.10).

### 2.2 Comments

```text
// A comment runs to the end of the line.
rule MIN001 "Read the time through TimeProvider"  // so does this one
/* A block comment runs to the next */
```

`//` starts a comment that runs to the end of the line. `/*` starts a comment that runs to the next `*/`, across lines if need be. A comment marker inside a string, an inline C# template or a code block is part of that text.

Edge cases:

- A `/*` with no `*/` after it is an error.

### 2.3 Indentation and the line tree

The structure of a file is a tree of lines: the lines indented directly under a line are its children. Section 7 says what the lines under a line mean for each kind of parent.

````text
rule ARCH002 "Request handlers must be sealed"      // a top-level line
    severity warning                                // a child of the rule line
    require modifier sealed                         // a child of the rule line
        on class                                    // a child of the require line
            where base=MediatR.IRequestHandler<_, _>   // a child of the on line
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
- Inside parentheses, line breaks and indentation don't count, so a parameter list (section 2.9) may span lines.
- A value continues on the next line when the line ends with `|` or the next line starts with `|`, and the next line is indented deeper than the line the value starts on (section 2.10). The lexer emits no `NEWLINE` or `INDENT` there.

### 2.4 Identifiers and keywords

An identifier is a letter or `_`, then letters, digits and `_`. Letters include Unicode letters. Keywords are lowercase and reserved. A keyword of several words joins them with `_`, as in `type_parameter`, `local_function`, `pascal_case`, `private_protected` and `protected_internal`. No keyword contains a hyphen.

`not` before a clause word is a separate word: `not inside`, `not via`, `not where`.

A name segment spelled like a Nosfy keyword is written with a leading `@`, as in C#: `Contoso.@type`.

Edge cases:

- Keywords are case-sensitive. `Class` is an identifier.
- A hyphen is not a character of the language, so a hyphenated spelling such as `type-parameter` is an error at the `-`.

### 2.5 Strings and C# text

| Form | Holds | Used in |
| --- | --- | --- |
| `"…"` | Text on one line. `\"` writes a quote, `\\` a backslash, `\n` a line break, `\t` a tab. | Titles, messages, metadata, literals, example descriptions, assembly and package names, the new name in `substitute` |
| `` `…` `` | An inline C# template on one line, with no escapes. It ends at the next backtick. | `substitute`, `add` |
| ```` ``` ```` … ```` ``` ```` | A C# block. | Preludes, examples, `becomes`, `substitute`, `add` |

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
- Inside an inline template and a C# block, quotes need no escaping.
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
- A name or glob is one form of a symbol test (section 6). Section 6.0 lists the others.

### 2.7 Type arguments

```text
System.Collections.Generic.List<int>
MediatR.IRequestHandler<_, _>
Contoso.IHandler<any(Contoso.Command)>
Contoso.IHandler<int|long>
Contoso.IHandler<$T>
```

Angle brackets after a name segment hold one type argument per type parameter, separated by commas. Each type argument is a type test (section 6.3):

| Written | Matches |
| --- | --- |
| A type name | That type, exactly |
| `any(X)` | X or a type derived from it |
| `A\|B` | A or B |
| `not(X)` | Any type but X |
| `_` | Any type |
| `..` | Any run of type arguments, none included |
| `$T` | Any type, binding `$T` to it (section 2.8) |

Edge cases:

- Empty type arguments, as in `IHandler<>` or `IHandler<,>`, are an error that suggests `IHandler<_>` or `IHandler<_, _>`.
- A type argument is a type test. A member kind or member name, a selector and `declared_in()` are errors there.
- Spaces are allowed inside `<…>`.
- A name without type arguments is the type without them (section 6.1). `List<_>` matches the arity-1 `List` only.
- `..` matches any run of type arguments, none included, as it does in a parameter list: `System.Action<..>` matches `Action` and every `Action<…>`, `System.Func<.., bool>` every `Func` whose last type argument is `bool`, and `System.Action<_, ..>` every `Action` with one type argument or more. It goes on a name's last part only, and not on an attribute type or in a pattern with wildcards (NOSFY002). A type variable may stand beside it, as in `IHandler<$T, ..>` (section 5.7).

### 2.8 Type variables

`$` followed by an identifier is a type variable: `$T`, `$TRequest`. It matches any type and binds to it. Every `$T` in one effect stands for the same type. Section 5.7 says where a type variable may appear and how it binds.

### 2.9 Parameter lists

```text
System.Console.WriteLine(string)
System.Console.WriteLine()
System.String.Join(.., char, ..)
method(.., Contoso.Orders.Order, ..)
```

Parentheses after a name or a pattern, or after `parameters=`, hold a parameter list. Each entry is a type test, matched against one parameter's type, or `..` for any run of parameters, including none. Section 6.4 has the matching rules.

Parentheses also follow the functions of a symbol test: `any(…)`, `base(…)`, `not(…)` and `declared_in(…)` (section 6.0).

### 2.10 Keys, values and `|`

A filter is a key, `=`, then its value, or a declared selector's name alone (section 6.15):

```text
is=class|struct
attribute=Xunit.Fact
return=any(System.Threading.Tasks.Task)
base=System.Exception
declared_in=Contoso.**
parameters=(.., char, ..)
custom=InAsyncCode
name_prefix="I"
name_word="Manager"|"Helper"
name_case=pascal_case
modifier=static|const
access=private|protected
file="{name}.cs"
```

The filter keys are `is`, `attribute`, `return`, `base`, `declared_in`, `parameters`, `custom`, `name`, `name_prefix`, `name_suffix`, `name_word`, `name_case`, `modifier`, `access` and `file`. Other keys are `version` in `package`, `assembly` in `prelude`, and `file` after `example`, `nonexample` and `becomes`.

`|` separates alternatives of one value: `name_prefix="Is"|"Has"|"Can"` holds when the name starts with any of the three, `modifier=static|const` when the declaration writes either keyword, and `is=class|struct` when the symbol is either. `|` joins values only. `or` joins filters (section 7.2).

A value has no spaces outside brackets. Inside `<…>` and `(…)`, spaces are allowed, so `IHandler<$T, _>` and `parameters=(.., char, ..)` keep their usual spelling.

A long value goes on lines of its own. After a key's `=` at the end of a line, the value is on the lines below, indented deeper than the line the key is on, and each of them starts with `|`. A line may hold several alternatives:

```text
selector QueryOperator = is=
    |Queryable.First
    |Queryable.FirstOrDefault
    |Queryable.Min|Queryable.Max
```

The lines that start with `|` continue the value, so in a selector written with `=` the lines after them are the selector's examples, as usual. A value may also continue after a line that ends with `|`, on lines indented deeper than the one it starts on:

```text
where is=Queryable.First|Queryable.FirstOrDefault|
    Queryable.Single|Queryable.SingleOrDefault
```

The declarations `alias`, `selector` and `typeset` use `=` with spaces around it: `alias Mvc = Microsoft.AspNetCore.Mvc`.

Edge cases:

- A space in a value, or around `=` or `|`, is an error. `return=any System.Threading.Tasks.Task` suggests `any(System.Threading.Tasks.Task)`.
- The lines of a value are at one indentation, deeper than the line the value starts on. A line that starts with `|` at any other indentation is an error, and so is a `|` at the end of the last line of a rule or selector.
- A line that ends with `|` followed by a line that starts with `|` is an error that asks for one `|`.
- A key's `=` at the end of a line with no lines starting with `|` under it is an error.
- A `|` before the first alternative on the same line, as in `is=|A`, is an error. It starts a line only.
- An empty string literal, as in `name_prefix=""`, is an error. So is a `name_word=` with no letter or digit, and a file glob with no file name.
- A literal value is a string, except for `name_case=`, `modifier=` and `access=`, whose values are keywords (sections 6.9, 6.10 and 6.12).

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
| indentation | The lines under a line belong to it (section 7) |
| `"…"` | A string |
| `` `…` `` | An inline C# template |
| ```` ``` ```` | A C# block |
| `.` | Separates name segments |
| `*`, `**` | Glob segments in a name; `*` and `?` in a file glob |
| `<…>` | Type arguments |
| `_` | Any one type argument or parameter |
| `any` | Any symbol, after `is=` or on an occurrence's or clause's line |
| `$T` | A type variable |
| `(…)` | A parameter list. After `any`, `base`, `not` and `declared_in`, a symbol test |
| `..` | Any run of parameters |
| `,` | Separates type arguments, and parameters |
| `=` | Gives a key its value. In `alias`, `selector` and `typeset`, declares a name |
| `\|` | Separates alternatives of one value. At the end of a line, continues the value on the next |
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

selector EntryPoint = is=class modifier=static

typeset Clock = System.DateTime|System.DateTimeOffset

rule MIN003 "Read environment variables at startup"
    forbid reference System.Environment.GetEnvironmentVariable
        not inside EntryPoint
```

A file has an optional header line, then items in any order: `target`, `framework`, `package`, `alias`, `assembly`, `prelude`, `selector`, `typeset` and `rule`.

Edge cases:

- The header, when present, is the file's first line.
- Aliases, selectors and typesets may be used before the line that declares them.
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

### 3.3 `target` and `framework`

```text
target "net8.0"
framework "Microsoft.AspNetCore.App"
```

`target` names the framework whose reference assemblies the preludes and examples compile against. `framework` adds a shared framework's reference assemblies to the target's. Neither changes the analyzer, which always targets `netstandard2.0`.

A shared framework ships with .NET, and no NuGet package carries it, so a `package` can't bring it in. ASP.NET Core is one: on .NET, `Microsoft.AspNetCore.Mvc.ControllerBase` needs `framework "Microsoft.AspNetCore.App"`.

Edge cases:

- The target is one of `netstandard2.0` (the default), `netstandard2.1`, `net472`, `net8.0`, `net9.0`, `net10.0` and `net11.0`. Any other value is an error.
- At most one `target` line per file.
- The framework is `Microsoft.AspNetCore.App`. Any other value is an error. `Microsoft.NETCore.App` is an error too, since the target brings it in.
- A framework needs a .NET target: `net8.0`, `net9.0`, `net10.0` or `net11.0`. The framework's version is the target's, as `Microsoft.AspNetCore.App` 8.0 on `net8.0`.
- Each framework appears once per file. The name is written as .NET writes it.
- A `framework` line may come before the `target` line.
- A package assembly with the name of one of the framework's is left out, as with the target's.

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
- An alias applies to rule text: symbol tests, `remove attribute=X` in a fix, and `provides` lines. It doesn't apply to C# text in examples, preludes or templates, those of `add` included.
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
- `provides N` covers the name N. `provides N.**` covers N and every name under it. Any other glob is an error. A member of a provided type needs a line of its own, as `provides Contoso.Orders.Repo.Delete`, or `provides Contoso.Orders.Repo.**`: `provides Contoso.Orders.Repo` covers the type alone.
- An attribute's name in a rule may leave out the `Attribute` suffix that its `provides` line writes, as C# lets `[X]` do.
- A generic name takes `_` for each type argument. `N<..>` as the last part covers N at every arity, none included. Any other type argument is an error: `A 'provides' line names a declared type, not a use of it: write '_' for each of its type arguments, or '..' for every arity`.
- When several assemblies cover a name, the longest covering name decides, whatever the order of the lines, and an exact arity wins over `<..>`. The same `provides` line twice is an error.
- In the analyzed assembly, each exact provided name used in a rule or selector, and each `provides N` line, must be declared in its source. A `provides N<..>` line needs one arity of N; each arity a rule or selector names is checked on its own. Each glob that only that assembly can match, and each `provides N.**` line, must match at least one declared namespace, type or member. A provided name with a parameter list needs an overload declared there that the list matches. A miss is reported by the generated analyzer as NOSFY020.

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
selector EntryPoint = is=class modifier=static

selector Handler
    base=MediatR.IRequestHandler<_, _>
    not modifier=abstract

    example "a concrete handler" ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

A selector is a named set of filters. The one-line form, `selector S = …`, holds one line of filters, and only examples under it. The block form, `selector S` with indented lines, holds lines of filters that all hold (AND), then examples (section 10.3). A selector's body holds the same lines as a `where`, without the word. The facets of a name on its lines join one test of the name, as on the `where` lines of one clause (section 6.12).

A selector is used by its name alone as a filter, as in `where Controller`, or as a value or alternative of `is=` or of a key that takes a type test, as in `is=TestMethod|**.Main` or `return=AbstractClass` (section 6.15). It tests the subject of the position where it is used.

A selector holds filters; a named set of types is a typeset (section 3.9). A selector whose only filter is an `is=` of types is the warning NOSFY007, which suggests the typeset to declare.

Edge cases:

- A selector holds filters only. A clause word (`on`, `inside`, `via`, `where`) in a selector is an error. `on` and `inside` suggest `declared_in=`. An occurrence word (`reference`, `conversion`) in a selector is an error.
- A one-line selector with lines of tests under it is an error that suggests the block form.
- A selector that refers to itself, directly or through other selectors, is an error at the use that closes the loop.
- A use of an undeclared selector is an error.
- Selectors, typesets and aliases share one set of names.
- A selector name doesn't start a longer name. With `selector Controller = …`, `Controller.Foo` is a full name, checked like any other (section 3.12).
- A selector can't have the name of a type or namespace that the examples see, since the name would mean two things. The example runner reports it as NOSFY011.
- A type variable in a selector is NOSFY002.

### 3.9 `typeset`

````text
typeset DataAccess = any(Microsoft.EntityFrameworkCore.DbContext)|any(System.Data.IDbConnection)

typeset AwaitableType =
    |any(System.Threading.Tasks.Task)
    |System.Threading.Tasks.ValueTask
    |System.Threading.Tasks.ValueTask<_>

    example "the awaitable types" ```
        public class Jobs
        {
            System.Threading.Tasks.[|Task|] a;
            System.Threading.Tasks.[|ValueTask|] b;
        }
        ```
````

A typeset is a named type test. Its value, after `=`, is a type test (section 6.0): names, globs, `any()`, `base()`, `not()`, `declared_in()`, kinds of type, C# type keywords, `_` inside type arguments, other typesets, and `|` between alternatives. It continues over lines that start with `|`, as any value does (section 2.10). It holds for a type the test holds for, and means nothing else. Examples go under it (section 10.3).

A typeset's name is a type test, so it goes wherever one goes: after `is=`, `attribute=`, `type=`, `return=`, `base=` and `declared_in=`; inside `<…>` and in parameter lists, where a selector can't go; on an occurrence's line and either side of a conversion; on clause lines; among a value's alternatives; and in another typeset's value. In a selector it stands after `is=`, as in `selector EntityClass = is=Entity modifier=sealed`.

| A selector | A typeset |
| --- | --- |
| Filters, a predicate over the subject where it is used | A value: a set of types |
| `where Controller`, or `is=Controller` among other alternatives | `where is=Entity`; never alone after `where` |
| Not inside `<…>` or a parameter list | Inside `<…>` and parameter lists too |

Edge cases:

- A kind of member, as `method`, a namespace kind, or a member's parameter list in a typeset's value is an error: `A typeset holds types, and 'method' is a kind of member; for members, declare a selector`. A member's name is checked as in any type test.
- A selector's name in a typeset's value is an error. A selector is a predicate with filters a type test doesn't hold.
- A typeset's name alone after `where` is an error that suggests `is=`: `'Entity' is a typeset, a set of types; write 'where is=Entity'`. A name alone after `where` stays a selector's.
- After `via`, which names a method, a typeset is an error.
- A typeset that refers to itself, directly or through other typesets, is an error at the use that closes the loop: `'Stored' refers to itself through 'Entity'; a typeset can't contain itself`.
- Inside `<…>` and in a parameter list, a typeset stands for its value, as if written there. A value that can't stand there, as one with `declared_in()` or `any` alone, is an error at the typeset's name. A scan stands there by its name, and analysis finds its members (section 3.9.1).
- Only examples go under a typeset of this form. An `on` line is an error that names the scan form, and any other clause is an error.
- A typeset can't have the name of a type or namespace that the examples see (NOSFY011), as for a selector.
- A type variable among other alternatives is an error: `A scan's value is '$T' alone; combine sets in another typeset, as 'typeset Stored = Entity|OwnedType'`. A type variable inside the value, as in `List<$T>`, is NOSFY002.

#### 3.9.1 The scan form

````text
// An entity is the T of a DbSet<T> property on a DbContext, in this project or one it references.
typeset Entity = $T
    on property
        where type=Microsoft.EntityFrameworkCore.DbSet<$T>
        where declared_in=any(Microsoft.EntityFrameworkCore.DbContext)

    example "the T of a DbSet property" ```
        public class [|Order|] { public int Id { get; set; } }
        public class Note { public int Id { get; set; } }

        public class Shop : Microsoft.EntityFrameworkCore.DbContext
        {
            public Microsoft.EntityFrameworkCore.DbSet<Order> Orders => Set<Order>();
        }
        ```
````

A typeset whose value is a type variable alone is a scan. The `on` lines under it name the declarations to read, with `where` lines under each, as under an effect's `on` (section 5.4.1). `on` lines are alternatives, so the set is the union of what each binds. Examples come after the `on` lines.

The variable binds in a `type=`, `return=` or `base=` filter of those `where` lines, where it is a whole type argument, as it binds in `base=` under `require base` (section 5.7). Each declaration the lines hold for binds it once for each construction the filter matches, and beside `..` once for each place the variable can take: `type=` and `return=` test the type the declaration holds or returns, and `base=` each of its base classes and interfaces. The set holds the bound types, compared by their definition, so `DbSet<Order>` adds `Order`, and `DbSet<Line<int>>` adds `Line<TKey>`, which then holds for `Line<string>` too.

The scan reads the declarations of the compilation, and those of each referenced assembly that the compilation sees: public and protected ones, and internal ones when the assembly gives the compilation access. It reads types, their members, and the parameters of methods, constructors and indexers. It builds the set the first time a rule asks, once per compilation, and rules then test one type at a time.

Edge cases:

- A type parameter binds nothing: a `DbSet<TEntity>` on a generic context adds no entity, and neither does the `DbSet<TItem>` of `class Store<TItem> : DbContext`.
- A variable bound by two filters of one line is one type, as in an effect. A second variable, as `$U` in `base=IPair<$T, $U>`, binds the same way and adds nothing to the set.
- An `on` line where nothing binds the variable is an error: `Nothing binds '$T'; bind it in 'type=', 'return=' or 'base=', as 'where type=Contoso.DbSet<$T>'`.
- The variable in any other place is NOSFY002: under `not` or `not where`, beside `or`, in a filter of another key, and inside another type argument, as in `DbSet<List<$T>>`.
- A scan without `on` lines is an error: `'typeset Entity = $T' scans the declarations its 'on' lines name; add one, as 'on property'`. `not on`, `inside`, `via` and an unindented `where` under a scan are errors, and so is an `on` line after the examples.
- `on local`, `on local_function` and `on type_parameter` are NOSFY002: a referenced assembly doesn't carry those declarations.
- The scan skips a referenced assembly that can't declare a match: one that doesn't reach, through its references at any depth, the assembly of a type that a line's filters name and that must hold. Those names are the values of `type=`, `return=` and `base=`, and the names under `any()` and `base()` in `is=` and `declared_in=`, in a filter that stands on its own on a `where` line. Above, an assembly that doesn't reference EF Core. The skip changes the cost, never the set.
- A scan's name goes wherever a type test goes. Inside `<…>` and in a parameter list it stands as itself, since its members are known only at analysis. The generated code holds a marker for it, `@Entity`, which the engine resolves; a rule file writes the name alone, where a leading `@` only escapes a keyword, as in `Contoso.@type` (section 2.4).
- The two forms don't mix: `typeset Stored = Entity|OwnedType`, with each defined on its own, combines a scan with other sets.
- A scan's variable is its own, and no message can print it.

### 3.10 `rule`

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

### 3.11 `case`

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

### 3.12 Name resolution

A name in rule text resolves as follows:

1. A single identifier is a selector, a typeset, an alias, or a C# type keyword (`bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `nint`, `nuint`, `long`, `ulong`, `short`, `ushort`, `object`, `string`, `void`). A C# type keyword stands for its `System` type.
2. A dotted name whose first segment is an alias stands for the alias's name followed by the rest.
3. Any other dotted name is a full name. It resolves like a C# `cref`: the longest prefix that names a type, then a member of that type. A name that names no type or member may name a namespace.
4. In an `attribute=` value, the name may also resolve with `Attribute` appended to its last segment, and only types that derive from `System.Attribute` count. When both `Flag` and `FlagAttribute` are attribute types, `attribute=Flag` is ambiguous, as in C#.
5. In a type argument, a single identifier is a C# type keyword, a typeset, an alias, or a type outside any namespace. Selectors don't apply there.

The example runner checks each name without wildcards against the examples' compilation. A name that doesn't resolve is NOSFY011, unless an `assembly` provides it. In an `attribute=` value, a name must resolve to exactly one attribute type. Globs are not checked by the runner. A name with a parameter list needs an overload the list matches (section 6.4). A non-generic type name that has generic types of the same name gets the warning NOSFY014 (section 6.1).

Edge cases:

- A method name without a parameter list matches every overload, generic ones included. Type arguments narrow it: `M<_>` is the overloads with one type parameter. `M<..>` alone says nothing more than `M`, so it is an error (NOSFY011); `..` beside other type arguments, as in `M<.., int>`, stays.
- Outside a type argument, a type declared in the global namespace, such as `Program`, can be named only through an alias: `alias Entry = Program`. See section 13.

## 4. Rule metadata

```text
rule STYLE001 "Interfaces start with I"
    severity warning
    message "Interface {declaration} should be named {expected}"
    category "Naming"
    because "A leading I tells an interface from a class at the use site."
    help "https://contoso.example/rules/STYLE001"

    require name_prefix="I" name_case=pascal_case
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

An effect is a verb, a subject word and its operand on one line, then its clauses, one per line, indented under the verb. The subject word says what the rule flags: `reference`, `conversion`, `value`, `nameof` or `string_content` for a place in code, the key of a declaration part, or `counterpart` for a type that goes with another declaration.

```text
forbid reference type
    inside method
        where not modifier=static
    where is=System.IO.*
    where not is=System.IO.Path
```

The occurrence is always on the verb's line. Each line under the verb is a clause (section 5.4): a clause word and a symbol test, as in `inside method` or `inside any(Contoso.Base)`, or a `where` line of filters. A `where` indented under a clause filters that clause's subject. A `where` at the clauses' indentation, after them, is unindented, and filters the effect's main subject (section 5.4.4). An effect with no lines under it is one line: `forbid reference System.Console`.

A declaration part is written as its filter's key, a space and the filter's value: `where modifier=static` tests what `forbid modifier static` flags. Name facets keep their `=`, as in `forbid name_suffix="Impl"`, since several share one line. The parts are `attribute`, `modifier`, `access`, the name facets, `file`, `base`, `type` and `return`. A part is tested through its owning declaration, under `on`:

```text
forbid modifier static
    on method
    where not attribute=Xunit.Fact
```

Edge cases:

- A verb with no occurrence on its line is an error.
- `reference` and `value` may leave out their operand when an unindented `where` says which ones to flag, as in `forbid reference` with `where modifier=static`. With neither an operand nor an unindented `where`, the effect is an error, whatever clauses it has: a clause says where, not which. For every one, write `reference any` or `value any`. `nameof` alone is valid, and flags every `nameof`. `string_content` may leave out its glob when an unindented `where` says which lines to flag, as in `forbid string_content` with `where custom=DelimiterRow`; it then tests every line, as `"*"` does.
- A verb followed directly by a name, a selector or a kind, as in `forbid System.Console`, is an error that suggests `forbid reference System.Console`.
- One effect has one occurrence. A second occurrence under the verb is an error that suggests `case` blocks.
- A line of filters under the verb without `where` is an error that suggests `where`.
- Anything after the part on the verb's line, as in `forbid modifier static class`, is an error that points to `on`.
- A clause in the middle of a line, as in `forbid reference System.Console inside method`, is an error. A clause at the verb's indentation, outside the effect, is an error.
- A clause on a line under another clause's line is an error. Only `where` lines go under a clause.
- The occurrence and all clauses hold (AND), except `on` lines, which are alternatives (section 5.4.1).

### 5.2 Verbs

| Verb | Reports |
| --- | --- |
| `forbid` | Each occurrence that matches the occurrence and all clauses |
| `require` | Each declaration that matches `on` and the other clauses and lacks the part. With `counterpart`, each declaration `of` matches without a counterpart |

```text
forbid modifier partial
    on type

require modifier sealed
    on class
    where base=MediatR.IRequestHandler<_, _>
```

Edge cases:

- `require` takes a declaration part, `attribute A`, `modifier K`, `access A`, name facets, `file`, `base`, `type` or `return`, or `counterpart C`. `require reference`, `require conversion`, `require value`, `require nameof` and `require string_content` are errors.
- `require` needs an `on` clause, or with `counterpart` an `of` clause. Without one it is an error.
- `forbid access` is not supported (NOSFY002).
- `require not …` is an error: the occurrence is a part, and `not` is not one.

### 5.3 Occurrences

The word after the verb names what the rule flags. A selector or a bare name never decides the occurrence kind.

| Written | Flags | Verbs |
| --- | --- | --- |
| `reference C` | Each reference to a symbol matching C | `forbid` |
| `conversion C1 to C2` | Each value whose type matches C1, used as a type matching C2 that doesn't match C1 | `forbid` |
| `value C` | Each value whose type matches C, before any conversion | `forbid` |
| `nameof C` | Each `nameof` that names a symbol matching C | `forbid` |
| `string_content "G"` | Each line of a string's contents that the glob G matches | `forbid` |
| `attribute A` | Each attribute A on a declaration, and with `any(A)` each one deriving from A | `forbid`, `require` |
| `modifier K` | Each keyword K a declaration writes. One keyword | `forbid`, `require` |
| `access A` | A declaration's accessibility. One value | `require` |
| `name="N"`, `name_prefix="P"`, `name_suffix="S"`, `name_word="W"`, `name_case=C` | A declaration's name. The facets of one name share the line | `forbid`, `require` |
| `file "glob"` | The document a top-level type is declared in. One glob | `forbid`, `require` |
| `base C` | A declaration's base types, at any depth | `forbid`, `require` |
| `type C` | The type a property, field, parameter, local or event holds | `forbid`, `require` |
| `return C` | The type a method, local function or delegate returns | `forbid`, `require` |
| `counterpart C` | A type with a base matching C, at any depth, that belongs to the declaration C's type variable binds to. `require` asks for at least one | `forbid`, `require` |
| `multiple D` | The declarations D names, in groups, when a group has two or more | `forbid` |

#### 5.3.1 `reference`

```text
forbid reference System.DateTime.Now|System.DateTime.UtcNow
```

Flags each reference to a symbol that matches C. C is a symbol test (section 6.0), so a selector's name is one, and its alternatives are joined with `|`. `or` there is an error that suggests `|`. An unindented `where` filters the referenced symbol further:

```text
forbid reference type
    inside Contoso.Domain.**
    where is=Contoso.Infrastructure.*
    where not modifier=static
```

A reference is a use of a symbol in source, with or without a name:

| Code | References |
| --- | --- |
| A name | The symbol it binds to. `Console.WriteLine` is a reference to `Console` and one to `WriteLine`. `nameof(T)` references `T`. |
| A type keyword, `T?`, a tuple type | The type it names, at the whole type. `int` references `System.Int32` and `nint` `System.IntPtr`. `int?` references `System.Nullable<int>`, and its `int` references `System.Int32`. `(int, string)` references `System.ValueTuple<int, string>`. An array type references its element type, not `System.Array`. |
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

C may be left out when an unindented `where` says which references. These two effects are the same rule:

```text
forbid reference Infrastructure
    inside Contoso.Domain.**

forbid reference
    inside Contoso.Domain.**
    where Infrastructure
```

`reference any` flags every reference. `reference` with no C and no unindented `where` is an error.

Edge cases:

- A type name in C matches that type only, not its subtypes. Write `any(X)` to include them.
- A member name in C matches the member and its overrides, and an interface member's implementations (section 6.1).
- A selector's name in C holds for the symbols its filters hold for: `forbid reference DataAccess`.
- A reference to a member is not a reference to its type. `store.Save()` references `Save`, so `reference Contoso.Store` doesn't flag it.
- One place is reported once per rule, for the first symbol there that matches.
- `dynamic`, reflection, the types of implicitly typed lambda parameters, the `Dispose` behind `using`, and generated code are out of reach. Names in documentation comments are not references.

#### 5.3.2 `conversion`

```text
forbid conversion any(System.Linq.IQueryable) to any(System.Collections.IEnumerable)
    not inside expression
    not via System.Linq.Queryable.*
```

Flags each value whose type matches C1 where the compiler converts it to a type that matches C2 and doesn't match C1. C1 tests the value's type. C2 tests the type it converts to. Above, `db.Orders.ToList()` is flagged: an `IQueryable<Order>` is passed as an `IEnumerable<Order>`. `db.Orders.Where(…)` is not, because the type it converts to still matches C1.

C1 and C2 are each a type test, as in `conversion class|interface to object`. An unindented `where` narrows C1:

```text
forbid conversion any(System.Linq.IQueryable<_>) to any(System.Collections.IEnumerable)
    inside Pages.**
    where not is=any(System.Linq.IOrderedQueryable<_>)
```

A conversion is any implicit or explicit conversion the compiler applies to a value whose type differs from its target type: an argument, an extension method's receiver, an assignment, a return, a cast, an initializer, a collection element. A `foreach` converts its collection to the type that declares the `GetEnumerator` it calls, and a spread in a collection expression, as in `[.. query]`, converts its operand the same way.

Edge cases:

- When the compiler stacks conversions on one value, the outermost counts. Its source is the value's own type.
- A user-defined conversion is also a reference to its operator.
- A conversion has no derived fix, and `substitute` on a conversion is NOSFY002. A `custom` fix works.
- `on` with a conversion is an error.

#### 5.3.3 `attribute A`

```text
forbid attribute any(Mvc.ApiController)
    not inside Controller

require attribute System.Serializable
    on class
    where base=System.Exception
```

`forbid attribute A` flags each attribute A. `require attribute A` reports each declaration that `on` matches and that carries no such attribute. A plain type is exact, as every type name is: `attribute=any(A)` also takes the attributes deriving from A.

An attribute belongs to the declaration whose attribute list holds it: a field declaration's first variable, a property or event for an accessor's attributes, the method for `[return: …]`, the assembly for `[assembly: …]`. A lambda is not a declaration, so a lambda's attributes belong to the declaration around it.

Edge cases:

- The `Attribute` suffix may be left out (section 3.12).
- On the verb's line, `attribute` takes one attribute. `forbid attribute A|B` is an error that suggests a `case` for each.
- Type arguments other than `_` on an attribute type are NOSFY002.
- `[A]`, the form of earlier versions, is an error that suggests `attribute=A`.

#### 5.3.4 `modifier K`

```text
forbid modifier partial
    on type
```

`forbid modifier K` flags each keyword K that a declaration writes. `require modifier K` reports each declaration that `on` matches and that doesn't write K. K is one of `static`, `abstract`, `sealed`, `virtual`, `override`, `async`, `readonly`, `partial` and `const`.

Edge cases:

- The occurrence reads the code as written (section 6.10). A struct is sealed but doesn't write `sealed`, so `forbid modifier sealed` doesn't flag it.
- As an occurrence, `modifier` takes one keyword. `forbid modifier static|const` is an error that suggests a `case` for each, and `require modifier sealed|static` is an error.
- `require modifier const` is an error: adding the keyword can't make a constant.

#### 5.3.5 `access A`

```text
require access internal
    on class
    where not is=nested
```

`require access A` reports each declaration that `on` matches and whose accessibility, as C# works it out, isn't A. A class without a keyword is internal, so the rule above doesn't report it. Its derived fix writes A in place of the accessibility keywords written. A is one of `public`, `internal`, `protected`, `private`, `private_protected` and `protected_internal` (section 6.9).

Edge cases:

- As an occurrence, `access` takes one value. `require access public|internal` is an error.
- `forbid access A` is NOSFY002. Filter `where access=` under `on`, or require the accessibility each declaration must have.

#### 5.3.6 Name facets

```text
require name_prefix="I" name_case=pascal_case
    on interface

forbid name_word="Manager"|"Helper"|"Util"|"Utils"
    on type
```

The facets on the line form one test of the declaration's name (section 6.12). `forbid` flags each name the test accepts. `require` reports each declaration that `on` matches and whose name the test rejects.

Edge cases:

- `require name_word=` is an error: no name follows from it. Require a prefix or suffix.
- Only names the author chooses are tested (section 6.12.4).

#### 5.3.7 `file`

```text
require file "{name}.cs"
    on type
```

Tests the documents a top-level type is declared in. Nested types are skipped, so `on type` holds for top-level types alone here. `{name}` is the type's simple name without generic arity.

- `forbid file "G"` flags each declaration of the type in a document whose name matches G, on the type's name there.
- `require file "F"` holds when any declaration of the type is in a document named F, and otherwise reports the type's first declaration.

Edge cases:

- As an occurrence, `file` takes one glob. `forbid file "A"|"B"` is an error that suggests a `case` for each, and `require file "A"|"B"` is an error.
- In `require`, F can't contain `*` or `?`, since `{expected}` is F with `{name}` filled in.
- An `on` whose declarations can't include a type is an error.
- Documents that Roslyn treats as generated, such as `*.g.cs`, are never reported.

#### 5.3.8 `base C`

```text
require base System.IDisposable
    on class
    where name_suffix="Connection"
```

`require base C` reports each declaration that `on` matches and that has no base class or interface matching C, at any depth. `forbid base C` reports each class, struct or interface that has one. `base C` here has the meaning of the `base=` filter (section 6.5). The `base` on the verb's line is the occurrence. A `base=` filter in a `where` tests the declaration.

```text
rule WEB001 "Controllers derive from ApiController"
    message "{declaration} derives from {base}"

    forbid base Microsoft.AspNetCore.Mvc.ControllerBase
        on class
        where not is=Contoso.ApiController
        where not base=Contoso.ApiController
```

A `forbid base` reports once for each declaration, at the base-list entry that brings C in: C itself, or a base that derives from it or implements it. With no such entry, as for the `IEquatable<T>` a record gets, it reports at the identifier. `{base}` prints C as the declaration has it, and when C comes in through another entry it adds that entry: `Contoso.Web.Orders derives from Microsoft.AspNetCore.Mvc.ControllerBase, through Contoso.Web.Middle`. To allow one subclass of C and what derives from it, exclude both under `on`, as above.

C is a type test, so alternatives join with `|`:

```text
require base Contoso.IHandler<$T>|Contoso.IHandler<$T, _>
    on class
    where base=Contoso.IValidator<$T>
```

Narrowing the required base type goes in the value, through a selector:

```text
selector AbstractException = is=class is=any(System.Exception) modifier=abstract

rule ERR001 "Domain errors derive from an abstract exception"
    require base AbstractException
        on class
        where declared_in=Contoso.Domain.**
```

Edge cases:

- `base C` doesn't say whether C is a class or an interface. Use a selector with `is=class` or `is=interface` where it matters.
- A `base` occurrence has no derived fix.
- A type that the analyzed project can't have leaves the rule nothing to report.
- A type variable in a `forbid base` is NOSFY002.

#### 5.3.9 `value C`

```text
rule LOG001 "Write an entity's ID to the console, not the entity"
    message "{symbol} is an entity; write its ID instead"

    forbid value Entity
        via System.Console.WriteLine
```

Reports each value written in source whose own type, before any conversion, matches C. A value is a local, a parameter, a field, property, event or element read, `this`, a call, an object, array or anonymous object creation, a cast, a literal, `default`, `await`, a conditional, a `??`, a `?.`, a tuple, an interpolated string, and a unary or binary operator. A type name is not a value. Nor is a value the compiler adds, such as an implicit `this` or an implicit conversion, nor a place written to: an assignment's target, an `out` argument and a declaration such as `out var x`. A call that returns `void` is not a value. A `nameof` is not one either (section 5.3.10), but an expression it is part of, such as `nameof(Card) + "V1"`, is.

- Of nested values whose types match C, only the outermost reports, within one expression. A call is around its arguments, so with `Order Find(Order order)`, `Find(order)` reports and `order` inside it doesn't. In `order.Id`, `order` reports, since `order.Id` is an `int`.
- `{symbol}` prints the value's type.
- `via M` holds when the value is an argument of M, past implicit conversions and parentheses. `inside` and `not inside` test where the value is written, as for a conversion. An unindented `where` under the verb narrows C.
- C may be left out when an unindented `where` says which values, as in `forbid value` with `where not is=string`. `value any` flags every value. `value` with no C and no unindented `where` is an error.
- `on` is an error, since a value is not a declaration. `require value` is an error.
- A `value` occurrence has no derived fix.

#### 5.3.10 `nameof C`

```text
rule JSON001 "A JSON discriminator is written as a string"
    message "The discriminator nameof({name}) changes when {name} is renamed"

    forbid nameof
        via constructor
            where declared_in=System.Text.Json.Serialization.JsonDerivedTypeAttribute
```

Reports each `nameof` that names a symbol matching C, at the whole `nameof(…)`. C is a symbol test, as for a reference, and an unindented `where` filters the named symbol further. `forbid nameof` alone flags every `nameof`. The rule above flags `[JsonDerivedType(typeof(Card), nameof(Card))]`.

- The named symbol is the one the whole argument names. `nameof(PaymentKinds.Card)` names `PaymentKinds.Card`, and doesn't name `PaymentKinds`. It can be a namespace, a type, a member, a parameter, a local or a type parameter: `forbid nameof parameter` flags `nameof(order)` where `order` is a parameter.
- A method's name matches when any of its overloads does, since `nameof` picks none.
- `via M` holds when the value is an argument of M. The value is the largest constant expression the `nameof` is part of, so `nameof(Card) + "V1"` and `$"{nameof(Card)}V1"` go where the whole string goes. In `Log(nameof(Card) + text)`, where `text` is a variable, the `nameof` is not an argument.
- A constant set from a `nameof` is not a `nameof` where it is used. With `const string Kind = nameof(Card)`, the rule above doesn't flag `[JsonDerivedType(typeof(Card), Kind)]`.
- `inside` and `not inside` test where the `nameof` is written, `expression` included.
- `{symbol}` prints the named symbol, and `{name}` its simple name.
- A fix with no actions writes the string in place of the `nameof`: `nameof(Card)` becomes `"Card"`. `substitute` replaces the whole `nameof`.
- `nameof(T)` is also a reference to `T`, so `forbid reference T` flags `T` inside it.
- A method named `nameof` is called as any method is, so a call of it is not flagged.
- `on` is an error, since a `nameof` is not a declaration. `require nameof` is an error.

#### 5.3.11 `string_content "G"`

```text
rule MD001 "Write markdown tables with Markdown.Table"
    message "{member} writes the table row '{content}'; build it with Markdown.Table"

    forbid string_content "|*|"
        via Contoso.Markdown.Of
```

Reports each line of a string's contents that the glob G matches. The rule above flags `Markdown.Of($"| {a} | {b} |")`, whose pipes are written in the template, and not `Markdown.Of($"Pick a | b for {a}.")`.

- The text is what a string literal of any form writes: regular, verbatim, raw, UTF-8, and the text parts of an interpolated string. Comments, documentation, `nameof` and `char` literals are not text.
- A string is the largest expression of literals and interpolated strings joined by `+`, in parentheses or not, and its value is read as one. In `"begin " + middle + " end"`, where `middle` is a variable, `"begin "` and `" end"` are strings of their own.
- Escapes are applied: `\n` ends a line, and `{{` is `{`. A raw string's indentation is removed. The value is split into lines at each line break, and each line is tested without the whitespace at its ends. A blank line is never flagged.
- Each hole, as in `{name}`, is one character that `*` and `?` match and no other character of G does. So `"|*|"` matches `| {a} | {b} |`, and a line that starts with a hole matches no G that starts with a character other than `*` or `?`.
- G is a glob (section 2.6): `*` matches any run of characters, `?` one, and case counts. Globs joined by `|`, as in `"http://*"|"https://*"`, are alternatives. G holds no line break, and is not empty.
- A `const string` is text where its literal is written. Where the constant is used, as in `$"{Row}"`, it is a hole.
- `inside` and `not inside` test where the string is written, `expression` included. `via M` holds when the string is an argument of M, past implicit conversions, parentheses and the conversion to an interpolated string handler.
- An unindented `where` holds only `custom=` filters, whose method takes a `StringContent` (section 6.14). Any other filter is an error, since a line has no symbol.
- It reports at the literal, or at the interpolated string's text part, that the line starts in, once for each place and rule: two lines that match in one literal give one diagnostic. A line made only of holes reports at its first hole.
- `{content}` prints the line, each hole as `{…}`. `{symbol}` and `{name}` are errors.
- A `string_content` occurrence has no derived fix, and `substitute` isn't supported for one (NOSFY002). `custom` fixes work.
- `forbid string_content` with neither a glob nor an unindented `where` is an error. With a `where` and no glob, every line is tested, as with `"*"`. `on` is an error, since a string is not a declaration. `require string_content` is an error.

#### 5.3.12 `type C` and `return C`

```text
typeset UniqueKeyType = string|enum

rule KEY001 "A unique key is a string or an enum"
    message "{declaration} is a key of type {type}; use {expected}"

    require type UniqueKeyType
        on property
        where attribute=Contoso.UniqueKey
```

`type C` tests the type a property, field, parameter, local or event holds, as the `type=` filter does (section 6.7). `return C` tests the type a method, local function or delegate returns, as the `return=` filter does. A `forbid` reports a declaration whose type matches C. A `require` reports a declaration `on` matches whose type doesn't.

- It reports once for each declaration, at the type as written: `int?` and `List<int>` are one place each. A `var` local reports at `var`. A field or local declaration of several variables reports once, for the first variable that matches, and so does a deconstruction.
- A lambda's parameter without a type writes none, so it is not reported.
- `{type}` prints the declaration's type. In a `require`, `{expected}` prints C as written.
- The kinds on `on` lines must include one that holds a type, for `type`, or one that returns one, for `return`; otherwise the rule is an error.
- `require type` and `require return` need `on`.
- A `type` or `return` occurrence has no derived fix.

#### 5.3.13 Which declarations can have a part

`forbid` with no `on` flags the part on any declaration that can have it. `require` tests only the declarations that can have it:

| Part | Declarations |
| --- | --- |
| `modifier K` | Where C# allows K and doesn't imply it: not a struct for `sealed`, not a static or abstract class, not a record's positional property, not a member the compiler generates |
| `access A` | Where C# allows an access keyword: not an override, an explicit interface implementation, a static constructor, an operator, a local function, a record's positional property or a member the compiler generates. An interface member can write one, so `require access public` reports interface members that don't. `protected` and its compounds don't go on a member of a struct or static class |
| `attribute A` | Where A's `AttributeUsage` allows it |
| Name facets | Names the author chooses (section 6.12.4) |
| `file` | Top-level types |
| `base` | Classes, structs, records and interfaces, other than static classes |
| `type` | Properties, fields, parameters, locals and events |
| `return` | Methods, local functions and delegates, other than constructors |

An effect whose `on` lines, with the `is=`, `base=` and `parameters=` filters and selectors of its `where` lines, show that no declaration can have the part is an error, as in `require modifier sealed` with `on namespace`. The same holds for `forbid modifier`, for a `file` occurrence, for `base` on enums, delegates or members, and for `type` and `return`.

#### 5.3.14 Where diagnostics are reported

| Occurrence | `forbid` | `require` |
| --- | --- | --- |
| `reference` | The name. For a use without a name, the place section 5.3.1 gives | |
| `conversion` | The converted value. For a cast or `as`, its operand. For an extension method's receiver, the method's name. | |
| `value` | The value | |
| `nameof` | The whole `nameof(…)` | |
| `string_content` | The literal, or the interpolated string's text part, that the line starts in | |
| `attribute A` | The attribute | The declaration's identifier |
| `modifier K` | The keyword | The declaration's identifier |
| `access A` | | The declaration's identifier |
| Name facets | The declaration's identifier | The declaration's identifier |
| `file` | The type's identifier in that document | The identifier at the type's first declaration |
| `type`, `return` | The type as written | The type as written |
| `base` | The base-list entry that brings C in, or the identifier when no entry does | The identifier, at the first declaration of a partial type. With type variables, the base-list entry that bound them, in whichever partial declaration lists it, or the identifier when a base type brought the binding in |
| `counterpart` | The counterpart's base-list entry that brings C in, or its identifier when no entry does | The identifier of the declaration `of` names, at the first declaration of a partial type |
| `multiple` | With `by base=C`, the base-list entry that brings C in, or the identifier when no entry does; otherwise the identifier. The group's other declarations are additional locations | |

#### 5.3.15 `counterpart C`

```text
rule UPS0701 "Give each session output kind a view, or say why it has none"
    message "{$T} has no view"

    require counterpart Sessions.SessionOutputView<$T>
        of $T
            where is=record base=Sessions.AgentSessionOutput
            where not is=Sessions.AgentSessionOutput.V1
            where not attribute=Sessions.NoSessionOutputView
        where is=class not modifier=abstract
```

A counterpart is a type, other than the one it belongs to, with a base class or interface, at any depth, that is a construction of C. C is one type, by its name, that holds one type variable as a whole type argument. Each construction of C among a type's base types binds the variable, and the type is a counterpart of the declaration of the type it binds to. `of $T` names that declaration, and the `where` lines under it filter it (section 5.4.5). An unindented `where` filters the counterpart. C is read exactly: it names the base type, as after `base`, and the occurrence counts the types deriving from it.

`require counterpart` reports each type in the compilation's source that `of` matches and that has no counterpart. `forbid counterpart` reports each counterpart whose declaration `of` matches. The rule above reports `QueryResult` when no class derives from `SessionOutputView<QueryResult>`. To also allow at most one, add a `forbid multiple` rule grouped by the same type (section 5.3.16).

- Counterparts are the types of the compilation's source. A referenced assembly can't use the compilation's types, so it holds no counterpart of a declaration `require` checks. A counterpart in a project that references this one is out of sight, and the declaration is reported.
- A `forbid` checks each counterpart in source, and its declaration may come from a referenced assembly.
- A partial type is one counterpart. A type whose base types bind the variable twice to one type counts once. A type is not its own counterpart.
- An abstract class between C and the counterpart is a counterpart too, unless a `where` leaves it out, as `not modifier=abstract` does above.
- A type that binds the variable to several types, as a handler of two requests, is a counterpart of each.
- `{$T}` prints the declaration `of` names. In a `require`, `{expected}` prints C as written. In a `forbid`, `{declaration}` prints the counterpart and `{base}` the base type, as for `forbid base`.
- Neither verb has a derived fix. A fix's actions act on the reported declaration: under `require`, the declaration `of` names, so `add` can write an opt-out attribute.
- C written as a kind, as alternatives joined by `|`, inside `any()` or another function, or without a type variable, is an error. A second variable, or one inside another type argument, is NOSFY002.
- An effect without `of`, with two `of` lines, with `not of`, or with `on`, `inside` or `via`, is an error. `of` takes the variable C holds, and nothing else.
- A type variable in any `where` line of a counterpart effect is NOSFY002.
- `require counterpart` needs every source type, so it reports at the compilation's end (section 5.8).

#### 5.3.16 `multiple D`

```text
rule UPS0803 "Each session output has one view"
    message "{$T} has {count} views: {declaration} and {others}; keep one"

    forbid multiple class
        where not modifier=abstract
        by base=Sessions.ISessionOutputView<$T>
```

`forbid multiple D` counts the declarations in the compilation's source that D and the unindented `where` lines match. D is a declaration test, as `on` takes: a kind, a selector, or alternatives joined by `|`. The declarations fall into groups, and each declaration of a group of two or more is reported once for each such group.

- Without `by`, the assembly is one group: `forbid multiple class` with `where base=Contoso.IClock` allows one clock.
- `by base=C` groups by the types C's variables bind to among a declaration's base types, at any depth (section 5.4.6). With several variables, the group is the tuple of their types. `_` leaves a position out of the group. A declaration C doesn't hold for joins no group.
- `by P` groups by the constant value of the declaration's property P, and `by P.Q` by the constant that P's object initializer assigns to Q (section 5.4.6).
- A declaration in several groups, as a class implementing `IConverter<A, B>` and `IConverter<A, C>`, is counted in each. It never clashes with itself. A partial type counts once.
- In a rule with cases, each case groups on its own, unlike other effects, where the first case that reports does. A template that shares its key with one template and its type with another is reported by both cases.
- Referenced assemblies and generated code don't count.
- `{declaration}` prints the reported declaration, `{others}` the group's other declarations, sorted and joined by ", ", `{count}` how many the group has, and `{$T}` the type a variable binds to for the group. With `by P`, `{key}` prints the value: an enum member as `Type.Member`, a string in quotes.
- There is no derived fix, and no fix of its own on the effect line.
- `require multiple` is an error that suggests `require counterpart`. `on`, `inside`, `via` and `of` are errors: the operand says which declarations count.
- A bare kind with no `where` line and no `by`, as in `forbid multiple class`, is an error: it reports any second class.
- A type variable in a `where` line is NOSFY002.
- `forbid multiple` needs every source type, so it reports at the compilation's end (section 5.8).

### 5.4 Clauses

Clause words say where the occurrence is. Each clause is a line under the verb. A clause line holds a symbol test (section 6.0): a kind, a name, a selector or a function such as `any(X)`, with `|` between alternatives, and the `where` lines indented under it filter what it names. A `where` line holds filters (section 7).

| Clause | Holds when | Repeated lines | Subject of a `where` under it | Occurrences |
| --- | --- | --- | --- | --- |
| `on D` | The owning declaration matches D | Alternatives (OR) | The owning declaration | Declaration parts. Required in `require` |
| `inside D` | A declaration around the occurrence matches D | Each holds (AND), each for its own declaration | Each declaration around the occurrence, one at a time | All |
| `not inside D` | No declaration around the occurrence matches D | Each holds: none of them is around | Each declaration around the occurrence, one at a time | All |
| `via M`, `not via M` | The value is (or isn't) passed to a member matching M | Each holds | The method, constructor, indexer or delegate | `reference`, `conversion`, `value`, `nameof`, `string_content` |
| `of $T` | The counterpart belongs to the declaration of the type `$T` binds to | One line | That declaration | `counterpart`, which requires it |
| `where F` | The subject passes F | Each holds (AND) | (none: `where` doesn't switch the subject) | All |
| `not where F` | The subject fails F | Each holds: the subject matches none of the lines | (none) | All |

Clause words are the only words that switch the subject from the occurrence to its surroundings. `where` never does: its indentation says which clause it filters. Inside a value, a function such as `base()` or `declared_in()`, or a key such as `return=`, tests a related symbol (section 6).

The clauses hold together (AND), in any order, apart from `on`. Two clauses of one word both hold: `inside Contoso.Api` and `inside method` hold when some declaration around the occurrence is in `Contoso.Api` and some declaration, maybe another, is a method. `not inside A` and `not inside B` hold when neither is around. A clause line and the `where` lines under it describe one declaration that matches all of them.

Edge cases:

- A name on a clause line may carry a parameter list, as it names an overload: `via System.String.Join(.., char, ..)`.
- `any` on a clause line holds for any declaration.
- A filter on a clause line, as in `on property returns bool`, is an error that suggests `where`.
- A selector's name on a clause line holds for the declarations its filters hold for: `inside Controller`, `on Handler`.
- `not` goes before `inside`, `via` and `where`, and negates the whole clause. `not on D` is an error that suggests `not where is=D`, since `on` lines are alternatives.
- `inside not D` is an error that suggests `not inside D`.
- `outside`, a clause word of earlier versions, is not a word of the language, and gets the parser's usual error.
- `of` goes only under `counterpart`, and `on`, `inside` and `via` don't go there (section 5.4.5).

#### 5.4.1 `on`

```text
forbid attribute Annotations.Audit
    on method
    where not attribute=Annotations.Reviewed

require name_case=pascal_case
    on field
    on local
    where modifier=const
```

The owning declaration of the flagged part matches D. Above, `[Audit]` is flagged on methods that don't carry `[Reviewed]`, and a const field or local must be PascalCase. Several `on` lines are alternatives: the owning declaration matches one of them.

Edge cases:

- `on` applies to declaration parts only. With `reference` or `conversion` it is an error: the referenced symbol is tested on the occurrence's line and by the unindented `where` lines, and the surroundings by `inside` or `not inside`.
- `require` needs `on`. `forbid` without `on` tests every declaration that can have the part.
- A `where` under one `on` line filters that alternative alone: `on parameter`, then `on local` with `where not modifier=const` under it.

#### 5.4.2 `inside` and `not inside`

```text
forbid reference System.Console
    inside method
        where not modifier=static

forbid reference System.Guid.NewGuid
    not inside Contoso.Minimal.Consumer.OrderIds
```

The declarations around an occurrence are every declaration it is written in, from the innermost out, and the namespaces that contain them, up to but not including the global namespace. For a declaration part, the owning declaration counts as around it.

A reference belongs to the innermost declaration it is written in or attached to:

- a parameter's type to the parameter;
- a field's or local's type and initializer to that variable (`int a, b;` to `a`);
- a base type or an attribute to the declaration that lists it;
- an accessor's body to its property or event.

A lambda is not a declaration. Its parameters are.

`inside D` holds when at least one declaration around the occurrence matches D. D and the `where` lines under it must hold for that one declaration: `inside method` with `where not modifier=static` under it means "inside a method that doesn't write `static`".

`not inside D` holds when no declaration around the occurrence matches D. With `where` lines under it, D and the lines describe the declaration that must not be around: `not inside class` with `where Controller` holds outside every controller.

```text
forbid attribute Annotations.Audit
    inside class
```

Above, `[Audit]` is flagged on a class, and on any member or nested type inside a class.

Edge cases:

- D may be a namespace name or glob. `inside Contoso.Api` holds in `Contoso.Api.Orders` too, since the namespace `Contoso.Api` contains it.
- The global namespace is not a declaration, so `inside any` holds for anything inside a type or a named namespace.
- `inside not …` is an error that suggests `not inside …`: every occurrence is inside some declaration that fails a test, such as a namespace around it.
- `not inside A|B` holds when no declaration around the occurrence matches A or B, as two `not inside` lines do.
- `inside D` with `not where F` under it holds inside a declaration that matches D and not F.
- In a `where` under `inside` and `not inside`, including in a selector used there, `file="G"` tests the document the occurrence is written in: the document of the part of each declaration around it. A namespace or partial type declared in other documents too doesn't bring them along.
- `inside expression` and `not inside expression` are covered in section 5.6.

#### 5.4.3 `via`

```text
forbid conversion any(System.Linq.IQueryable) to any(System.Collections.IEnumerable)
    not via System.Linq.Queryable.*
```

`via M` holds when the value is an argument of a method, constructor, indexer or delegate that matches M. An extension method's receiver is its first argument, so `db.Orders.ToList()` goes via `System.Linq.Enumerable.ToList`. For a reference, the value is the one the reference reads, as `System.DateTime.Now` is an argument in `Log(System.DateTime.Now)`. For a `nameof`, it is the largest constant expression around it (section 5.3.10). For a line of string content, it is the whole string (section 5.3.11). `not via M` holds when `via M` doesn't.

Edge cases:

- A value that isn't an argument, as in an assignment, a return, a cast, a `foreach` or a spread, goes via nothing: `via M` doesn't hold and `not via M` does.
- An attribute's constructor arguments count. A property an attribute sets, as in `[Derived(Name = "Card")]`, and an element of a `params` array go via nothing.
- `via` and `not via` apply to `reference`, `conversion`, `value`, `nameof` and `string_content` only. With a declaration part they are an error.
- M is a symbol test, as in `via System.String.Join|constructor`, and the `where` lines under it filter the member.

#### 5.4.4 `where`

```text
forbid reference System.Threading.Tasks.Task<_>.Result|System.Threading.Tasks.Task.Wait
    where custom=InAsyncCode

require name_suffix="Async"
    on Awaitable
    not where is=TestMethod|**.Main
```

A `where` line holds filters (section 7), and all of them hold for its subject. A `where` indented under a clause filters that clause's subject. A `where` at the clauses' indentation is unindented, and filters the effect's main subject:

| Effect | An unindented `where` tests |
| --- | --- |
| A declaration part (`attribute`, `modifier`, `access`, name facets, `file`, `base`, `type`, `return`) | The owner: every `on` |
| `forbid reference` | The referenced symbol |
| `forbid conversion` | The value's type |
| `forbid value` | The value's type |
| `forbid nameof` | The named symbol |
| `forbid string_content` | The line, with `custom=` only |

`not where F` holds when the subject fails the line F as a whole (section 7.3).

Edge cases:

- An unindented `where` comes after every clause. A `where` between two clauses at their indentation is an error that asks to indent it under the clause it filters, or move it last.
- For a declaration part, an unindented `where` is allowed only when `on` is the only clause word. With `inside` or `via` beside it, it is an error that asks to indent it under the clause it filters.
- For `reference`, `conversion`, `value`, `nameof` and `string_content`, the main subject has no clause of its own, so an unindented `where` is allowed with any clauses.
- `not where` follows the same placement rules as `where`.
- A `where` line has no lines indented under it. More filters go on the same line or on a second `where` line, which also holds.
- A name alone after `where` is a declared selector's (section 6.15). Any other bare word is an error: a kind suggests `is=`, a keyword such as `static` or `public` suggests `modifier=` or `access=`, and a name that no selector has says so.
- A `custom=` that takes a `Reference` goes only in an unindented `where` of a reference or a `nameof`, and one that takes a `StringContent` only in an unindented `where` of `string_content` (section 6.14).

#### 5.4.5 `of`

```text
forbid counterpart Sessions.SessionOutputView<$T>
    of $T
        where attribute=Sessions.NoSessionOutputView
```

`of $T` is the clause of a counterpart effect. Its operand is the type variable the counterpart's type holds, and it names the declaration of the type the variable binds to: the declaration the counterpart belongs to. The `where` lines under it filter that declaration. A counterpart effect has exactly one `of` line, and no `on`, `inside` or `via`.

Edge cases:

- `of` with anything but the variable, as in `of record`, is an error that suggests `where is=record` under it.
- `not of` is an error that suggests `not where` under it.
- `of` under any other effect, or under a typeset's scan, is an error.

#### 5.4.6 `by`

```text
forbid multiple class
    by base=Contoso.IConverter<$From, _>

forbid multiple class|struct|record
    where base=Api.Domain.Jobs.IJob not modifier=abstract
    by JobType

forbid multiple class|record
    where base=Contoso.ITemplate not modifier=abstract
    by Config.WorkflowKey
```

`by` groups the declarations of a `forbid multiple`. It takes one test on its own line, and an effect has at most one `by`.

- **`by base=C`:** C is one type, by its name, with type variables among its type arguments. The variables are the group, and `by` is the only clause that binds them. `_` leaves a position out. A test without a variable is an error that suggests leaving out `by`.
- **`by P`:** P is a property's name. P is looked up on the declaration, its base types, and the interfaces it implements, explicitly or implicitly, including a default implementation. The value is the compile-time constant P's declaration gives: an expression body, a `get` with an expression body or one `return`, or an initializer, on the declaration or its nearest base. Values compare by their string form, and enum members by value, so two names for one value share a group. A declaration where P has no constant value joins no group.
- **`by P.Q`:** P is found, and its expression read, as for `by P`. When that expression is an object creation, as in `new() { Key = "a" }` or `new Config { Key = "a" }`, and its initializer assigns Q a constant, the group is that constant, compared as for `by P`. Otherwise the declaration joins no group: a creation without an initializer or without `Q =`, a value that isn't constant, or Q set through a constructor argument. A path of three names or more is an error.
- The example runner checks that some type in the examples' references or preludes has a property named P, that a declaration in the rule's examples has one, or that a `provides` line names a member P. It reports NOSFY011 when none does. For `by P.Q`, Q must be a settable property of the type of a P from the references or preludes, or it is NOSFY011 at Q. A P that only the examples or a `provides` line declare leaves Q to the examples.
- `by` with a selector's name, as in `by Handler`, is an error: a selector has no variables.
- `by` under any other effect is an error.

### 5.5 Subjects at a glance

| Position | Subject |
| --- | --- |
| `reference C`, and an unindented `where` | The referenced symbol |
| `nameof C`, and an unindented `where` | The named symbol |
| `string_content "G"`, and an unindented `where` | The line |
| `conversion C1 to C2` | C1, and an unindented `where`: the value's type. C2: the type it converts to |
| `require base C` | Each base type of the declaration |
| `counterpart C`, and an unindented `where` | The counterpart |
| `of $T`, and a `where` under it | The declaration the counterpart belongs to |
| `on D`, a `where` under it, and an unindented `where` of a part | The owning declaration |
| `inside D`, `not inside D`, and a `where` under them | Each declaration around the occurrence |
| `via M`, and a `where` under it | The member the value is passed to |
| A selector's body | The subject where the selector is used |
| A typeset's name | The subject where the name is used, as for the type test it names |
| `is=X` | The subject |
| `base=X`, `base(X)` | Each base type of the subject |
| `any(X)` | The subject, then each base type |
| `declared_in=X`, `declared_in(X)` | Each declaration around the subject symbol |
| `return=X` | The subject's return type |
| `type=X` | The type the subject holds |
| `attribute=X` | Each attribute class on the subject |
| A type argument | That type argument |
| A parameter list entry | That parameter's type |

### 5.6 Expression trees

```text
forbid reference QueryOperator
    not inside expression
```

`expression` is a place an occurrence can be inside: a lambda that the compiler converts to `Expression<TDelegate>`, `LambdaExpression` or another type deriving from `System.Linq.Expressions.Expression`. A query provider translates such a lambda instead of running it. The lambda may enclose the occurrence at any depth, so a delegate lambda nested in an expression lambda is inside the expression too.

Edge cases:

- `expression` is valid only alone on an `inside` or `not inside` line, with a `reference` or `conversion` occurrence. With other alternatives on the line or a `where` under it, anywhere else, or with a declaration part, it is an error.
- A lambda converted to a delegate is not an expression.

### 5.7 Type variables in effects

```text
rule MIN010 "Implement a validator on its request's handler"
    message "{declaration} validates {$T} but doesn't handle it"

    require base Contoso.IHandler<$T>|Contoso.IHandler<$T, _>
        on class
        where base=Contoso.IValidator<$T>
```

A type variable binds in a `base=` filter of a `where` line that tests the declaration of a `require base` effect, under `on` or unindented, where the variable is a whole type argument. The occurrence uses the binding. A typeset's scan binds its variable in `type=`, `return=` and `base=` too (section 3.9.1). A counterpart's type binds its own variable, which its `of` line names (section 5.3.15). A `forbid multiple` binds its variables in its `by` line (section 5.4.6), and a type parameter or a type the compilation can't resolve binds no group there.

- Each construction a `base=` filter matches is a binding. `class Handler : IValidator<Command>` binds `$T` to `Command`, and must then have a base `IHandler<Command>` or `IHandler<Command, _>`.
- A declaration with several bindings is checked once for each, and each binding that fails reports.
- Every `$T` in one effect is the same type. `base=IConverter<$T, $T>` matches `IConverter<int, int>` only.
- A variable may stand beside `..`. In the occurrence, `..` takes the type arguments around the bound type, so `require base Contoso.IHandler<$T, ..>` holds for `IHandler<Command>` and `IHandler<Command, int>`, and replaces the pair `IHandler<$T>|IHandler<$T, _>`. In a `base=` filter, a construction where `..` lets the variable take several places binds once for each: `base=IConverter<.., $T, ..>` binds `$T` to `Command` and to `Result` from `IConverter<Command, Result>`, and each binding is checked. `<$T, .., $T>` holds only where the first and last type arguments are one type.
- `_` matches any type and binds nothing.
- A type parameter binds as itself, so `class Handler<TRequest> : IHandler<TRequest>, IValidator<TRequest>` satisfies MIN010.
- `{$T}` in the message or a fix title prints the bound type.

Edge cases:

- A variable that the occurrence uses and nothing binds is an error. Bind it, or write `_`.
- A variable anywhere else is NOSFY002: in a `forbid` other than `forbid counterpart` and `forbid multiple`, in a `require` of another part, in a `where` line of a counterpart or `multiple` effect, in a selector, in a typeset's list form, under `inside` or `via`, under `not` or `or`, in a filter other than `base=`, and inside another type argument, as in `IHandler<List<$T>>`.
- A `{$U}` placeholder for a variable the effect doesn't bind is an error.

### 5.8 Effects that need every source type

`require counterpart` and `forbid multiple` can't report a declaration until they have seen every type in the compilation's source. They run in one of two modes.

| | Build mode (default) | Live mode |
| --- | --- | --- |
| How it reports | Symbol actions collect; a compilation end action reports | Each declaration's symbol action asks a table built from every source type, and reports at once |
| `dotnet build`, CI, an agent running the build | Reported | Reported |
| IDE, while typing | Not reported | Reported |
| IDE with full solution analysis | Reported | Reported |
| Cost per edit in the IDE | None | One walk over the source types |

- A consumer project opts in with the MSBuild property `NosfyLiveAnalysis` set to `true`, made visible to analyzers with `<CompilerVisibleProperty Include="NosfyLiveAnalysis" />` ([integration](integration.md#live-analysis)). Any other value, or none, is build mode.
- Each case of such a rule has two descriptors with the rule's ID: one tagged `CompilationEnd`, for build mode, and one without the tag, for live mode. Severity, suppression and `.editorconfig` settings apply to both.
- The example runner runs these rules' examples in both modes, and fails an example where the two report differently.

## 6. Conditions

A condition is made of filters, on `where` lines and in selectors (section 7), and of symbol tests, in values and on clause and occurrence lines. This section defines each filter and each form of a symbol test. A filter or test holds or doesn't hold for its subject (section 5.5).

| Key | Holds when the subject | Value | Section |
| --- | --- | --- | --- |
| `is=` | Matches the value | A symbol test | 6.0 |
| `attribute=` | Carries an attribute matching the value | A type test | 6.11 |
| `modifier=` | Writes the keyword | Keywords | 6.10 |
| `access=` | Has the accessibility | Keywords | 6.9 |
| `name_prefix=`, `name_suffix=`, `name_word=`, `name_case=` | Has a name that matches | Strings, keywords | 6.12 |
| `file=` | Is declared in a matching document | Globs | 6.13 |
| `return=` | Is a method, local function or delegate whose return type matches | A type test | 6.7 |
| `type=` | Is a property, field, parameter, local or event whose type matches | A type test | 6.7 |
| `base=` | Has a base class or interface, at any depth, that matches | A type test | 6.5 |
| `declared_in=` | Is declared in a namespace or type that matches | A symbol test | 6.6 |
| `parameters=` | Has a parameter list that matches | A parameter list | 6.4 |
| `custom=` | Passes the C# method | A method name | 6.14 |

### 6.0 Symbol tests

```text
SymbolTest ::= SymbolAlt ( '|' SymbolAlt )*
SymbolAlt  ::= 'any' ( '(' SymbolTest ')' )? | 'base(' SymbolTest ')' | 'not(' SymbolTest ')'
             | 'declared_in(' SymbolTest ')' | '$' Identifier | Kind | NameTest
NameTest   ::= Pattern Parameters?
```

One grammar tests a symbol or a type wherever a value holds one:

| Form | Holds for a symbol that |
| --- | --- |
| `T` | Is T exactly (section 6.1) |
| `Contoso.Api.*` | Matches the glob (section 6.2) |
| `A\|B` | Matches A or B |
| `any(T)` | Is T or derives from it (section 6.5) |
| `base(T)` | Derives from T or implements it, at any depth, and is not T (section 6.5) |
| `not(T)` | Doesn't match T |
| `declared_in(P)` | Is declared in a namespace or type matching P (section 6.6) |
| `any` | Is anything. In a type argument or a parameter list, `_` is written instead, and `any` there is an error that suggests `_` |
| `_` | Is any type, in a type argument or a parameter list. Elsewhere it is an error that suggests `any` |
| `$T` | Binds a type variable, where one may bind (sections 3.9.1 and 5.7) |
| `class`, `method`, `nested`, … | Is of that kind (section 6.8) |
| A selector name | Matches the selector (section 6.15). Only as a whole value or one alternative of it, not inside `<…>` |
| A typeset name | Is a type in the typeset (section 3.9). Anywhere a type test goes, inside `<…>` and parameter lists too |
| `M(A, ..)` | Is a method, constructor or indexer named M with those parameters (section 6.4) |

It is used in `is=` and `declared_in=` values; in `attribute=`, `return=`, `type=` and `base=` values, which test a type; in type arguments and parameter list entries; in a typeset's value; on the line of `forbid reference` and on both sides of a conversion; and on clause lines.

A type test is a symbol test in a position that tests a type. There, a member name or member kind, such as `method`, is an error: `'return=' tests a type, and 'method' is a kind of member`. A typeset names a type test (section 3.9).

Edge cases:

- `not(T)` inside a value negates that alternative: `IHandler<not(string)>`. Before a whole filter, the docs write `not` before the filter: `where not is=class`.
- `base(not(X))`, `any(not(X))` and `declared_in(not(X))` are errors that suggest `not(base(X))`, `not(any(X))` and `not(declared_in(X))`. `base(not(X))` would hold for almost every type, since `object` is a base that isn't X; `declared_in(not(X))` would hold for almost every symbol, since a namespace around it doesn't match. For the same reason, `base=not(X)` and `declared_in=not(X)` are errors that suggest `not base=X` and `not declared_in=X`. `attribute=not(X)` is an error too: it would hold for a symbol that carries any other attribute, so it suggests `not attribute=X`. `return=` tests one type, so `return=not(bool)` is allowed.
- `any(any(X))` is an error that suggests `any(X)`, which takes the same types. `any(A|any(B))` suggests `any(A|B)`.
- `declared_in()` inside a type argument or a parameter list is NOSFY002.
- Tests nest at most 16 levels deep, and a deeper one is NOSFY001 at the first token too deep. `not` before a filter, a function, a type argument and a parameter list each count as one level.
- A space outside brackets is an error (section 2.10).
- `array(T)` is not part of the language.

### 6.1 Symbol names

```text
Contoso.Orders.Order
System.DateTime.Now
```

A name without wildcards holds for the symbol it names, and nothing else, with the exceptions below.

Edge cases:

- A type name doesn't include its subtypes. `System.Exception` doesn't match `InvalidOperationException`. Use `any()` or `base()` (section 6.5).
- A member name holds for the member and its overrides. An interface member's name also holds for its implementations, implicit or explicit, in types that implement the interface. A method of the same name in a type that doesn't implement it doesn't match. This holds in every position.
- A namespace name holds for that namespace, not the namespaces under it. Use a glob, `Contoso.**`, or `declared_in=`.
- A method name without a parameter list holds for every overload.
- A name without type arguments is the type without them: `System.Threading.Tasks.Task` isn't `Task<int>`, and `System.Threading.Tasks.Task<..>` is both. A name that only generic types have, as `System.Collections.Generic.List`, names nothing; the example runner reports it (NOSFY011) and suggests `List<_>` or `List<..>`. The example runner warns about such a name (NOSFY014) unless the rule also names one of the generic types, or takes the name in `any()`, `base()` or `base=` and the generic types derive from it. `base=System.Threading.Tasks.Task` holds for a type deriving from `Task<int>`, since `Task<int>` derives from `Task`. A name in a parameter list gets no warning: a parameter is an exact type. The warning suggests `X<..>`, and `any(X)` too when the generic types derive from X.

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
- A glob in a type argument or a parameter list is NOSFY002.

### 6.3 Type arguments

```text
System.Collections.Generic.List<int>
Contoso.IHandler<any(Contoso.Command), _>
Contoso.IHandler<int|long>
Contoso.IHandler<not(string)>
Contoso.IHandler<System.Collections.Generic.List<_>>
```

A constructed name holds for that construction. Each type argument is a type test of the corresponding type argument: a name holds for that type exactly, `any(X)` for X and its subtypes, `A|B` for either, `not(X)` for any type but X, `_` for any type, and `$T` for any type, binding it.

Edge cases:

- A type argument written as a name matches by identity, not through base types or conversions: `IHandler<object>` doesn't match `IHandler<string>`; `IHandler<any(object)>` does.
- A type parameter is a type argument of its own. `IHandler<Command, _>` doesn't match `IHandler<TRequest, int>`.
- Nullable annotations don't count: `IHandler<string>` matches `IHandler<string?>`.
- A generic method's name takes type arguments the same way: `System.Linq.Enumerable.Cast<int>`, and `Cast<_>` for the overloads with one type parameter.
- Only a name's last segment may have type arguments other than `_`. `Task<_>.Result` names the property on every construction of `Task<T>`; `Task<int>.Result` is NOSFY002.
- A selector or a member kind in a type argument is an error. A typeset stands for its value: `Contoso.IHandler<Entity>`.
- The example runner checks that each type argument names a type.

### 6.4 Parameter lists

```text
System.Console.WriteLine(string)
System.Console.WriteLine()
System.String.Join(.., char, ..)
Newtonsoft.Json.JsonConvert.SerializeObject(.., Newtonsoft.Json.JsonSerializerSettings, ..)
parameters=(.., Contoso.Orders.Order, ..)
parameters=(.., char|string, ..)
parameters=(any(System.IO.Stream))
```

A parameter list holds for a method, constructor, local function, delegate or indexer whose parameters match it in order. Each entry other than `..` is a type test that matches one parameter's type. `..` matches any run of parameters, including none. Without `..`, the list must match every parameter: `WriteLine(string)` is the overload with one `string` parameter, and `WriteLine()` the one with none.

A list follows a name or a glob, as in `System.Console.WriteLine(string)`, and goes with it. The `parameters=` filter tests the subject's list on its own: `where is=method parameters=(.., System.Threading.CancellationToken)`.

Edge cases:

- A type name matches as a type argument does, exactly. `M(System.Array)` doesn't match `M(int[])`; `M(any(System.Array))` does.
- A C# type keyword stands for its `System` type.
- A parameter matches its type as declared or as constructed, so `IEnumerable<_>` matches both `Join(string, IEnumerable<string>)` and `Join<T>(string, IEnumerable<T>)`.
- An extension method's receiver is its first parameter.
- `(.., A, .., B, ..)` means A comes before B. For two types in either order, write two filters: `parameters=(.., A, ..) parameters=(.., B, ..)`.
- `_` is any one parameter. A typeset as an entry stands for its value: `parameters=(.., Entity, ..)`. A member kind or a selector as an entry is an error.
- `(..)` holds for every parameter list, so it is an error.
- `ref`, `out`, `in` and `params` can't be tested (section 13).
- A name with a list must have an overload the list matches, or the list holds for nothing. The example runner checks it against the examples' references (NOSFY011), and the analyzer checks a provided name in its assembly (NOSFY020). So does a name in `is=` with `parameters=` beside it. A parameter whose type is a type parameter, as `T` in `Make<T>(T)`, matches any entry, and one whose type holds a type parameter, as `IEnumerable<T>`, matches an entry that names its generic type. An entry with a scanning typeset matches any one parameter, since only analysis knows its types.

### 6.5 `base=`, `base()` and `any()`

```text
where base=System.Exception
where base=MediatR.IRequestHandler<_, _>
where base=AbstractClass
where is=any(System.Threading.Tasks.Task)
where return=base(System.Exception)
```

`base=X` holds when a base class or interface of the subject, at any depth, matches X. Each base type is tested on its own, so `base=AbstractClass`, with `selector AbstractClass = is=class modifier=abstract`, holds for a type with an abstract base class. Interfaces count when the type, a base type or an interface it extends declares them. A type parameter's base types are its constraints.

In a value, `base(X)` holds for a type with a base matching X, and `any(X)` for X or a type with a base matching X: X or anything that derives from or implements X. `any` alone holds for everything.

```text
selector DataAccess = is=any(Microsoft.EntityFrameworkCore.DbContext)|any(System.Data.IDbConnection)
```

A key tests the subject, and a function tests a symbol or type inside a value: `where base=System.Exception` tests the declaration, and `where return=base(System.Exception)` tests its return type.

Edge cases:

- `base=X` and `base(X)` don't hold for X itself.
- Every class, struct, enum and delegate has `object` as a base class, through `System.ValueType`, `System.Enum` or `System.Delegate` where it has those. So `base=X` holds for structs, enums and delegates that implement X, and `base=class` holds for them too. Add `is=class` where the kind matters.
- An interface has no base class. `base=System.Object` doesn't hold for an interface.
- A `not` inside `base()`, `any()` or a `base=` value is an error (section 6.0).

### 6.6 `declared_in=`

```text
selector Infrastructure = declared_in=Contoso.**.Infrastructure

selector Banned
    is=BannedType|declared_in(BannedType)
```

`declared_in=X` holds when a declaration around the subject symbol, up to its namespaces, matches X. The symbol itself doesn't count. In a value, `declared_in(X)` holds for the same symbols. `declared_in(BannedType)` holds for the members and nested types of a banned type. `declared_in=Contoso.Orders` holds for the types and members of `Contoso.Orders` and of the namespaces inside it, and `declared_in=any(Microsoft.EntityFrameworkCore.DbContext)` for the members of a context type.

Edge cases:

- `declared_in=` tests where a symbol is declared. `inside` tests where an occurrence is written. In a selector, `inside` is an error that suggests `declared_in=`.
- A selector in the value refines the declaration around the symbol, and each declaration around it is tested on its own: `declared_in=OrdersConstructor`, with `selector OrdersConstructor = is=constructor declared_in=Contoso.Orders`.
- The global namespace is not a declaration, so `not declared_in=any` holds for a top-level type.

### 6.7 `return=` and `type=`

```text
return=any(System.Threading.Tasks.Task)|System.Threading.Tasks.ValueTask|System.Threading.Tasks.ValueTask<_>
return=AbstractClass
type=bool
```

`return=X` holds when the subject is a method, local function or delegate whose return type matches X. `type=X` holds when the subject is a property, field, parameter, local or event whose type matches X. X is a type test, so `|` gives alternatives and a selector name gives several filters of the type.

Edge cases:

- Constructors, destructors and types have neither, so neither key holds for them.
- When the filters beside the key leave only kinds the key doesn't test, the key is an error (NOSFY003) that suggests the other: `on property` with `where return=bool` gives `'return=' tests what a method, local function or delegate returns, and these declarations are properties; for the type a property, field, parameter, local or event holds, write 'type=bool'`.
- A subject that can be of both kinds, as `on member`, keeps the key, and it holds only for the kinds it tests. A selector over both writes `return=int or type=int`.
- `type=System.Array` doesn't hold for `int[]`. Write `type=any(System.Array)`.
- `return=System.Threading.Tasks.Task` doesn't hold for `Task<int>`, and the example runner warns (NOSFY014, section 6.1).
- A member kind in the value, as `return=method`, is an error.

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
where access=private
where is=method access=public
```

`access=A` holds for a declaration whose accessibility, as C# works it out, is A, defaults included:

| Value | Accessibility |
| --- | --- |
| `public` | Public, as a member with `public` or an interface or enum member |
| `internal` | Internal, as a top-level type with `internal` or without a keyword |
| `protected` | Protected |
| `private` | Private, as a member or nested type with `private` or without a keyword |
| `private_protected` | `private protected` |
| `protected_internal` | `protected internal` |

Each value is that accessibility alone: `access=internal` doesn't hold for `protected internal`.

Edge cases:

- `|` separates alternatives, and the test holds when one does.
- Parameters, locals, type parameters and namespaces have no accessibility, so no value holds for them.
- An accessor has its property's accessibility unless it writes its own.
- A member the compiler generates in source has the accessibility the compiler gives it: a default constructor of a class is public.
- A symbol from a referenced assembly has the accessibility the compiler records.
- Unlike `modifier=`, `access=` doesn't read the keywords written. To require that accessibility keywords are written, use the IDE0040 analyzer from the .NET SDK.

### 6.10 `modifier=`

```text
selector Unsealed
    is=class
    not modifier=sealed|static|abstract

selector Shared = is=field modifier=static|const
```

`modifier=K` holds for a declaration that writes the keyword K, one of `static`, `abstract`, `sealed`, `virtual`, `override`, `async`, `readonly`, `partial` and `const`. `|` separates alternatives, and the test holds when the declaration writes one of them. A keyword that C# implies doesn't count:

- A const doesn't write `static`. Write `modifier=static|const` for both.
- A struct, enum or delegate doesn't write `sealed`.
- An interface and its members don't write `abstract`, and an interface member with a body doesn't write `virtual`.
- A readonly struct's members, and a property without a setter, don't write `readonly`.

Edge cases:

- A symbol from a referenced assembly has no declaration to read. It writes a keyword when the compiler records it and C# doesn't imply it, by the list above. `async` and `partial` don't survive compilation, so they never hold for one. A member the compiler generates in source writes no keyword, so no `modifier=` value holds for it.
- A bare modifier or access word, as in `where static`, is an error: write `modifier=static`.
- To test two written keywords together, write two `modifier=` filters: `is=field modifier=static modifier=readonly`.

### 6.11 `attribute=`

```text
attribute=Xunit.Fact
is=method attribute=Annotations.Audit
attribute=Xunit.Fact|any(NUnit.Framework.TestAttribute)
```

`attribute=A` holds for a declaration that carries an attribute whose class matches A. A is a type test. A plain type is exact, as every type name is; `attribute=any(A)` also holds for attributes deriving from A. Name resolution follows section 3.12, so the `Attribute` suffix may be left out.

Edge cases:

- On the verb's line, `attribute=A` is the occurrence and flags the attribute itself (section 5.3.3). After `where` and in a selector it tests the declaration that carries it.
- `attribute=A attribute=B` requires both, as two `modifier=` filters do.
- To flag references to symbols that carry an attribute, filter the reference: `selector Audited = attribute=Contoso.Audit`, then `forbid reference` with `where Audited`.
- `[A]`, the form of earlier versions, is an error that suggests `attribute=A`.

### 6.12 Name facets

```text
name_prefix="I" name_case=pascal_case
name_suffix="Async"
name_word="Manager"|"Helper"
```

| Facet | Holds when the name |
| --- | --- |
| `name_prefix="P"` | Starts with P |
| `name_suffix="S"` | Ends with S |
| `name_word="W"` | Contains W as a whole word |
| `name_case=S` | Has style S, once the prefix and suffix it holds come off |

The facets of one name form one test. On the verb's line, they stand side by side. In a selector, and across the `where` lines that test one subject, the facets that aren't after `not` join one test, on whichever line they stand. The `where` lines under one clause test one subject, and so do the unindented ones; under a part with one `on`, the unindented lines join the lines under the `on`. A `not where` line is a test of its own. The prefix and suffix come off before the style is checked, so `name_prefix="I" name_case=pascal_case` accepts `IRepository` and rejects `Item`. Alternatives stay apart: each side of `or` is a name test of its own, so `where name_prefix="I" or name_suffix="Service"` holds for a name with either.

On the verb's line, the facets test the name a declaration writes. After `where` and in a selector, they test the subject's simple name.

Edge cases:

- A name has at most one of each facet. A second `name_prefix=` is an error that suggests `|`.
- `not` before a facet negates that facet alone: `where not name_prefix="Legacy" not name_suffix="Old"` excludes names with either. To exclude names that fail the whole test, write `not where` with the facets, or name the test in a selector and write `where not S`.
- `name_prefix=` and `name_suffix=` compare text as written, ordinally. `name_prefix="I"` alone holds for `Item`. Add a capitalization to compare words: `name_prefix="I" name_case=pascal_case` doesn't hold for `Item`.

#### 6.12.1 Words

A name splits into words at `_` and other characters that aren't letters or digits, around runs of digits, and at case changes:

| Name | Words |
| --- | --- |
| `OrderManagerFactory` | `Order`, `Manager`, `Factory` |
| `MAX_RETRIES` | `MAX`, `RETRIES` |
| `IOStream` | `IO`, `Stream` |
| `Http2Client` | `Http`, `2`, `Client` |

`name_word=` compares whole words, ordinally.

#### 6.12.2 Capitalization styles

The values are those of `.editorconfig` naming styles:

| Value | The rest of the name |
| --- | --- |
| `pascal_case` | Starts with a capital and has no `_`. A two-letter acronym may be all capitals (`IOStream`, `OrderID`); a longer one may not (`HttpClient`, not `HTTPClient`) |
| `camel_case` | As `pascal_case`, but starts with a small letter |
| `all_upper` | Capitals and digits, in words joined by single `_` |
| `all_lower` | Small letters and digits, in words joined by single `_` |
| `first_word_upper` | A capital, then small letters and digits only, as in `Orderline` |

An empty rest satisfies every style, so `name_prefix="T" name_case=pascal_case` accepts `T`. An unknown style is an error that lists the five.

#### 6.12.3 `{expected}` for names

For `require` with name facets, `{expected}` is the name that would pass: the name's words, recased to the style, with the prefix and suffix added when missing.

| Name | Facets | `{expected}` |
| --- | --- | --- |
| `MAX_RETRIES` | `name_case=pascal_case` | `MaxRetries` |
| `count` | `name_prefix="_" name_case=camel_case` | `_count` |
| `ORDER_ID` | `name_case=pascal_case` | `OrderId` |
| `OrderLine` | `name_case=all_lower` | `order_line` |
| `Item` | `name_prefix="I"` | `IItem` |
| `Paid` | `name_prefix="Is"\|"Has" name_case=pascal_case` | `IsPaid` |
| `Has_lines` | `name_prefix="Is"\|"Has" name_case=pascal_case` | `HasLines` |

- A two-letter word in capitals stays so in `pascal_case` and `camel_case` when the name has small letters (`IOStream`), and not otherwise (`ORDER_ID` gives `OrderId`).
- A name holds a prefix when the prefix ends in a character that isn't a letter or digit, or a word of the name starts right after it. `Item` holds no prefix `"I"`. Likewise for a suffix.
- With alternatives, `{expected}` takes the alternative the name holds, or else the first.
- In the title of a fix derived from `forbid name_prefix=` or `forbid name_suffix=`, `{expected}` is the name without the prefix or suffix. In any other effect's message or fix title other than a `require`'s, `{expected}` is an error.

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
- In a `where` under `inside` and `not inside`, `file=` tests the document the occurrence is written in (section 5.4.2).
- On the verb's line, `file` behaves as section 5.3.7 says.

### 6.14 `custom=`

```text
selector Ledger = custom=IsLedger

forbid reference System.Threading.Tasks.Task<_>.Result|System.Threading.Tasks.Task.Wait
    where custom=InAsyncCode
```

`custom=M` calls a static method M on the generated analyzer class. The class is `partial`, so the analyzers project adds methods to it. The method may have any accessibility. Its signature decides what it tests:

| Signature | Tests |
| --- | --- |
| `static bool M(ISymbol symbol)` | A symbol |
| `static Func<ISymbol, bool> M(Compilation compilation)` | A symbol, with setup once per compilation |
| `static bool M(Reference reference)` | An occurrence |
| `static Func<Reference, bool> M(Compilation compilation)` | An occurrence, with setup |
| `static bool M(StringContent content)` | A line of string content |
| `static Func<StringContent, bool> M(Compilation compilation)` | A line of string content, with setup |

`custom=M` picks its subject from M's parameter type. Each position accepts a set of types:

| Position | Accepts |
| --- | --- |
| The line of `forbid reference` or `forbid nameof` and an unindented `where` under it | `ISymbol`, `Reference` |
| The line of `forbid conversion` and an unindented `where` under it | `ISymbol` |
| A `where` under `on`, `inside`, `not inside`, `via`, `not via` | `ISymbol` |
| An unindented `where` of a declaration part | `ISymbol` |
| A selector | `ISymbol` |
| An unindented `where` of `forbid string_content` | `StringContent` |

`Nosfy.Engine.Reference` has `Symbol`, `Syntax`, `SemanticModel`, `Operation`, `Site` (the declaration the reference is written in or attached to) and `CancellationToken`.

`Nosfy.Engine.StringContent` has `Line` (the line without the whitespace at its ends, each hole as `StringContent.Hole`), `Holes` (the line's holes, in order), `Syntax` (the whole string), `Operation`, `Location` (where the rule reports), `SemanticModel` and `CancellationToken`.

Edge cases:

- No method of that name, or no overload with one of the six signatures, is an error.
- `custom=M` resolves to exactly one overload among the types its position accepts. Overloads for both `ISymbol` and `Reference`, where the position accepts both, are an error: `'custom=M' has overloads for ISymbol and Reference, and here it could call either; keep one, or give them different names`.
- A method that takes a `Reference` in a position that accepts only `ISymbol` is an error that says what the position tests, as in `'custom=InAsync' takes a Reference; a selector tests a symbol, so it takes an ISymbol`.
- A `custom=` that takes a `Reference` can't be a side of `or`, since it would stop the analyzer narrowing by name. It may follow `not`.
- A `custom=` filter runs after the other filters beside it, whatever their order, so it sees only subjects they accept. Two `custom=` filters keep their written order.
- In a `forbid reference` effect, a `custom=` that no name narrows is a warning (NOSFY005): the analyzer then binds every name in the code. This covers a `custom=` in an unindented `where`, in a selector the reference uses, and under `inside`. A custom method is narrowed by the names on the reference's line and by the filters ANDed with it: a symbol name, a glob with a name in it, or a selector or `|` made only of such names.

### 6.15 Selectors as conditions

```text
selector TestMethod = is=method attribute=Xunit.Fact

rule STYLE003 "Awaitable methods end with Async"
    require name_suffix="Async"
        on Awaitable
        not where is=TestMethod|**.Main
```

A selector's name alone is a filter, as in `where Awaitable`, and it is a symbol test in a value, as in `is=TestMethod|**.Main`. Either holds when the selector's filters hold for the subject. The filters test the subject of the position where the name is used: in an unindented `where` of a reference, the referenced symbol; under `on`, the owning declaration; under `inside`, each declaration around the occurrence; in `return=`, the subject's type.

Edge cases:

- A selector never changes the occurrence kind.
- A selector's `declared_in=` tests where the subject symbol is declared, in every position.
- `where S` and `where is=S` mean the same. The docs write `where S`, and keep `is=` for a value with other alternatives.
- A name alone as a filter that no selector has is an error. A dotted name or a glob, as in `where System.Exception`, and an alias, suggest `is=`.
- A selector name is a whole value or one alternative of it. It also stands on an occurrence's line, a clause's line and either side of a conversion. Inside `<…>` and in a parameter list it is an error; a typeset names a set of types there (section 3.9).
- A typeset's name alone after `where` is an error that suggests `is=`. A typeset is a value, and a name alone after `where` is a selector's.

## 7. Logic

### 7.1 Filters and AND

A `where` line, and each line of a selector, holds filters. Filters that share a line each hold (AND). Several `where` lines each hold, and so do the lines of a selector. A `where` line and a selector's line of filters have no lines indented under them, apart from the lines of a value that continue it (section 2.10).

```text
require name_prefix="_" name_case=camel_case
    on field
    where access=private not modifier=static|const
```

Above, the declaration is a private field that writes neither `static` nor `const`.

Edge cases:

- A filter is `key=value`, or a declared selector's name alone. Another bare word, as in `where class`, is an error that suggests the key it needs.
- `attribute=A attribute=B` requires both, as two `modifier=` filters do.
- A line indented under a `where` line is an error that asks for a second `where` line. A line indented under a selector's line of filters is an error that asks for a line of its own.

### 7.2 `or`

```text
where name_prefix="Legacy" or name_suffix="Old"
where declared_in=Contoso.Api.** or base=Mvc.ControllerBase
```

`A or B or C` holds when one of the filters holds. `|` joins alternatives of one key's value, and `or` joins different filters.

Edge cases:

- Each side of `or` is one filter. A line with `or` and another filter beside it, as in `where is=method or is=property access=public`, is an error that suggests a selector for each alternative: it would read two ways.
- `or` binds the whole line, so `not where A or B` holds when neither A nor B does, and `where not A or B` holds when A doesn't or B does.
- Alternatives of one key may use either form. `where is=method or is=property` means the same as `where is=method|property`; the docs write `|`.
- On an occurrence's or a clause's line, `or` is an error that suggests `|`: `not inside Contoso.**.Composition|Contoso.**.Infrastructure`.
- A `custom=` that takes a `Reference` can't be a side of `or` (section 6.14).

### 7.3 `not` and `not where`

```text
where not modifier=static
where not attribute=Annotations.Reviewed
where not is=System.Console.Error
not where is=class modifier=abstract
```

`not F` holds when the filter F doesn't. `not` in a line of filters negates the filter after it. `not where` negates the whole line:

| Written | Holds when |
| --- | --- |
| `where not is=class modifier=abstract` | The subject isn't a class, and it is abstract |
| `not where is=class modifier=abstract` | The subject isn't an abstract class |

Edge cases:

- With one filter on the line, the two mean the same: `not where is=nested` and `where not is=nested`. Both are valid. The docs write `where not` for a single filter.
- Several `not where` lines each hold, so each excludes what it matches.
- The two spellings differ only in word order, and both are valid, so no error catches one written for the other. A rule's examples are the check.
- `not` before a clause word negates the whole clause: `not inside`, `not via`, `not where`. `not on` is an error (section 5.4).
- `inside not …` is an error (section 5.4.2).
- `require not …` is an error (section 5.2).
- `not` before a clause word in the middle of a line, or before a filter on a clause line, is an error that says `not` goes before `inside`, `via` or `where`.

### 7.4 Removed forms

Earlier versions had `either` and `except` blocks, `outside`, `returns`, `declared in`, bare tests on lines and `[A]`. Each has a replacement:

| Earlier | Now |
| --- | --- |
| `on either` with a line per alternative | An `on` line per alternative |
| `returns either` with a type per line | `return=` with `\|` between the types |
| `reference either` with a name per line | `forbid reference A\|B`, or `where is=A\|B` |
| An `either` of single tests in a selector | One filter with `\|`, continued over lines where long |
| An `either` of alternatives that each hold several tests | A selector for each alternative, joined with `\|`: `where is=AbstractException\|SealedHandler` |
| `except` with exclusions under it | A `not where` line with `\|` between the exclusions |
| `outside D` | `not inside D` |
| `returns X`, `base X`, `declared in X` | `return=X`, `base=X`, `declared_in=X` |
| `any X` | `any(X)` |
| A bare name or kind as a test | `is=`. A selector's name alone stays a filter |
| `[A]` | `attribute=A`, exact unless `any()` |
| `where custom M` | `where custom=M` |

`[A]` and a bare word after `where` that no selector has get errors that point to the new form. The other forms get the parser's usual errors.

## 8. Messages and placeholders

```text
message "{member} uses {symbol}; write through ILogger instead"
```

A message is a string with placeholders. Each placeholder has one meaning:

| Placeholder | Value | Available for |
| --- | --- | --- |
| `{rule}` | The rule ID | Every rule |
| `{symbol}` | The symbol a `reference` refers to or a `nameof` names, or a `value`'s type | `reference`, `value`, `nameof` |
| `{declaration}` | The owning declaration of a flagged part, the counterpart a `forbid counterpart` flags, the declaration a `require counterpart` reports, or a declaration of a `forbid multiple` group | Declaration parts, `counterpart`, `multiple` |
| `{member}` | The member or type the occurrence is written in. For a declaration part, the owning declaration | Every rule |
| `{attribute}` | The flagged or required attribute's class | `attribute=A` |
| `{modifier}` | The flagged or required keyword | `modifier=K`, `access=A` |
| `{file}` | The document's file name | `file=` |
| `{from}`, `{to}` | A conversion's source and target types | `conversion` |
| `{expected}` | What a `require` asks for: the name or file name that would pass, the keyword, the attribute, or the base type (in C# form when it is one name, as in `IHandler<Command, _>`, and otherwise its alternatives as written, joined by "or"; either way each name without its namespace) | `require`, and the title of a fix derived from `forbid name_prefix=` or `forbid name_suffix=` |
| `{name}` | The simple name of `{declaration}` or `{symbol}` | Every rule but `conversion`, `value` and `string_content` |
| `{content}` | The flagged line, each hole as `{…}` | `string_content` |
| `{base}` | The flagged base type, and the base-list entry when the type comes in through it | `forbid base`, `forbid counterpart` |
| `{others}` | The group's other declarations, sorted and joined by ", " | `forbid multiple` |
| `{count}` | How many declarations the group has | `forbid multiple` |
| `{key}` | The value the group shares: an enum member as `Type.Member`, a string in quotes | `forbid multiple` with `by P` |
| `{$T}` | The type `$T` is bound to; for a counterpart, the declaration it belongs to | Effects that bind `$T` |

`{symbol}`, `{declaration}`, `{member}`, `{attribute}`, `{from}`, `{to}`, `{base}`, `{others}`, `{$T}` and an `{expected}` the engine finds write a symbol in the C# compiler's short form: a type or member with its containing types and no namespace, as in `Checkout.Total(Store)` and `AgentSessionOutput.Table`. A namespace is written in full, an assembly by its name, and a parameter, local or type parameter by its name.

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
| `require attribute A` | Adds `[A]` |
| `forbid attribute A` | Removes the attribute |
| `require modifier K` | Adds K |
| `forbid modifier K` | Removes K |
| `require access A` | Writes A in place of the declaration's access keywords, or adds it where it has none |
| `require` with name facets | Renames to `{expected}`, one code action per alternative |
| `forbid name_prefix=` | Renames to the name without the prefix |
| `forbid name_suffix=` | Renames to the name without the suffix |
| `require file` | Renames the document to `{expected}` |
| `forbid nameof C` | Writes the string in place of the `nameof` |

Any other effect has no derived fix: `forbid reference`, `forbid conversion`, `require base`, `forbid file`, `forbid name_case`, `forbid name_word=` and `counterpart`. A fix with no actions on one of them is an error.

Edge cases:

- An added modifier goes in the usual C# order: access, `static`, `extern`, `new`, `virtual`, `abstract`, `sealed`, `override`, `readonly`, `unsafe`, `required`, `volatile`, `async`, `ref`, `partial`. `require access private_protected` writes `private protected`.
- A removed modifier takes the space after it. The result may not compile, as when `abstract` comes off a member without a body.
- An added attribute goes after the declaration's other attributes, on a line of its own when the declaration starts its line. It is written with its short name when the document's usings reach the type, and in full otherwise, without `Attribute` either way. No using is added.
- A rename whose result isn't an identifier, is a keyword, or still matches a `forbid`, isn't offered.
- The document rename is offered only when the document declares no other top-level type.

### 9.2 Actions

| Action | Effect |
| --- | --- |
| `substitute "{name}Async"` | On a rule that flags declarations by their names, files or base types: renames the owning declaration across the solution. The string is the new name; `{name}` is the current one |
| ``substitute `…` ``, or `substitute` and a C# block | On a `reference` or `nameof` rule: replaces the flagged reference or `nameof` with the C# |
| `add modifier=K` | Adds the modifier keyword K |
| `remove modifier=K` | Removes the modifier keyword K |
| `add access=A` | Writes A in place of the declaration's access keywords |
| `remove access=A` | Removes the access keywords of A |
| ``add `[C#]` ``, or `add` and a C# block | Adds the attributes the template's brackets hold |
| `remove attribute=A` | Removes each attribute A, and with `any(A)` each one deriving from A |
| `custom M` | Calls `static Task<Document> M(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)` |

`substitute` replaces what the rule flags, so what it does depends on the effect.

```text
fix "Use JsonSerializer.Serialize"
    substitute `global::System.Text.Json.JsonSerializer.Serialize($todo("Pass the value to serialize"))`

fix "Add Async to {declaration}"
    substitute "{name}Async"

fix "Make {declaration} a controller"
    add `[global::Microsoft.AspNetCore.Mvc.Route("api/[controller]")]`
    custom AddControllerBase
```

The actions apply in order, as one code action. Each action gets the diagnostic moved past the code the actions before it changed. The fix is offered where every action is.

Edge cases:

- `substitute` on a rule that flags attributes or modifiers is an error. On a `conversion` rule it is NOSFY002; a `custom` fix writes the change.
- A rename by `substitute` is a string. It can't contain `$todo`, `{symbol}` or `{member}`, and the result must be a C# name.
- A replacement by `substitute` replaces the code the reference writes: a call with its arguments, a member access with its receiver, a type name with what qualifies it. On a `nameof` rule it replaces the whole `nameof`. It isn't offered in a using directive or after `?.`.
- K in `add modifier=K` and `remove modifier=K` is one of the keywords of `modifier=`. A in `add access=A` and `remove access=A` is one of the keywords of `access=`, so `add access=private_protected` writes `private protected`. An added access replaces the declaration's own.
- `add static`, `remove public` and the other keyword-only forms of earlier versions are errors that suggest `add modifier=static` and `remove access=public`.
- `add` takes a code template, as `substitute` does. The template holds one pair of attribute brackets with one attribute, or several separated by commas. It takes the template's placeholders and `$todo`. Aliases don't apply inside it. A second pair of brackets is an error, and so are empty brackets. A string after `add` is an error that asks for backticks. `add [C#]`, the form of earlier versions, is an error that asks for backticks.
- `remove attribute=A` takes a type test, as `attribute=` does in a filter. It is offered where the declaration has an attribute written with A's simple name.
- `add modifier=K` and `add access=A` are offered where the declaration lacks the keywords. `remove modifier=K` and `remove access=A` are offered where it has them.

### 9.3 Fix places

```text
fix "Mark {member} as reviewed"
    add `[global::Annotations.Reviewed]` to member

fix "Make the type static"
    add modifier=static to type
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

A template is the C# in `substitute` and `add`, as an inline template or a block. After placeholders are filled in and each `$todo` is written as its comment, a `substitute` template parses as a C# expression, or as a type where the reference is a type name in a type-only position.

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

Examples are C# that a rule must or must not report. They run at every build, and a failing one fails the build (NOSFY010). The error is at the code the check is about: the first marked span the rule missed, or else the first report the example doesn't expect, or for a selector or typeset the first declaration it got wrong. With no such place, as when an unmarked example raises nothing, it is at the example's line.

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
- Each example compiles with the file's preludes and packages, against its target and frameworks, and is checked against this rule (or case) only. Compiler errors fail the example. Diagnostics of other rules are ignored.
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

### 10.3 Selector and typeset examples

````text
selector Handler
    base=MediatR.IRequestHandler<_, _>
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

- A selector's examples come after its filters. A selector written with `=` keeps its filters on that line and its examples under it.
- A span covers a name. A span on a reference checks that the selector matches the symbol it refers to. A span that isn't a name fails the example.
- The checked symbols are those declared in the example's source. Implicit ones, such as default constructors, aren't checked.
- A symbol declared in several places counts as marked when any of its names is marked.

A typeset's examples work the same way, over types only: the types marked are members, and no other type declared in the example is. Members, namespaces and type parameters aren't checked. A marked name that isn't a type's fails the example: `A typeset holds types; mark only type declarations`.

A scan's members may come from referenced assemblies, and a named prelude is one (section 3.7). A span on a reference to a type that a named prelude declares checks that type as a member from a referenced assembly, as `Shop.Data.[|Customer|] c;` does when `prelude assembly="Shop.Data"` declares `Customer` and a context with a `DbSet<Customer>`. Types that preludes declare aren't checked otherwise.

### 10.4 When examples run

After the rule set builds, the example runner checks each file the compiler accepted, in stages, each only when the one before it passed:

1. The packages restore for the file's target.
2. The preludes compile.
3. Every name a selector, typeset or rule uses resolves (NOSFY011), unless an `assembly` provides it. A selector or typeset named like a type or namespace the examples see is NOSFY011 too. A non-generic type name with generic types of the same name is the warning NOSFY014.
4. The examples run (NOSFY010). A rule's examples run once the rule's own names resolve, and a selector's or typeset's once its names resolve.

The runner reports each problem at its place in the `.nosfy` file. A warning doesn't fail the run.

## 11. Grammar

The grammar uses W3C EBNF: `::=` defines, `?` `*` `+` mean optional, zero or more and one or more, `'x'` is a keyword or punctuation, and `|` separates alternatives. `NEWLINE`, `INDENT` and `DEDENT` come from the lexer (section 2.3). This is a readable form of [nosfy.ebnf](../nosfy.ebnf), which the parser is generated from; it agrees with it production by production. The lexical productions are in the table of tokens below it.

```ebnf
/* File structure */
File            ::= ( Header ( NEWLINE FileBody )? | FileBody )?
FileBody        ::= Item ( NEWLINE Item )*
Header          ::= 'namespace' QualifiedName ( 'version' INTEGER )?
                  | 'version' INTEGER
Item            ::= Alias
                  | Selector
                  | Typeset
                  | Prelude
                  | Target
                  | Framework
                  | Package
                  | Assembly
                  | Rule
Alias           ::= 'alias' IDENT '=' QualifiedName
Selector        ::= 'selector' IDENT ( '=' Filters SelectorBlock? | SelectorBlock )
SelectorBlock   ::= INDENT SelectorItem ( NEWLINE SelectorItem )* DEDENT
SelectorItem    ::= FilterLine
                  | Example
Typeset         ::= 'typeset' IDENT '=' SymbolTest TypesetBlock?
TypesetBlock    ::= INDENT TypesetItem ( NEWLINE TypesetItem )* DEDENT
TypesetItem     ::= Example
                  | Clause
Prelude         ::= 'prelude' PreludeAssembly? CODE_BLOCK
PreludeAssembly ::= 'assembly' '=' STRING
Target          ::= 'target' STRING
Framework       ::= 'framework' STRING
Package         ::= 'package' STRING 'version' '=' STRING
Assembly        ::= 'assembly' STRING INDENT Provides ( NEWLINE Provides )* DEDENT
Provides        ::= 'provides' PatternPart ( '.' PatternPart )*

/* Rules */
Rule            ::= 'rule' IDENT STRING
                    INDENT
                    ( Setting NEWLINE )* ( RuleBody | RuleCase ( NEWLINE RuleCase )+ ) DEDENT
RuleBody        ::= Effect ( NEWLINE Example )* ( NEWLINE Fix )*
RuleCase        ::= 'case' INDENT ( 'message' STRING NEWLINE )? RuleBody DEDENT
Setting         ::= 'severity' Severity
                  | 'category' STRING
                  | 'message' STRING
                  | 'because' STRING
                  | 'help' STRING
Severity        ::= 'error' | 'warning' | 'info' | 'hidden'

/* Effects */
Effect          ::= ( 'forbid' | 'require' ) Occurrence EffectBlock?
EffectBlock     ::= INDENT Clause ( NEWLINE Clause )* DEDENT
Occurrence      ::= 'reference' Subjects?
                  | 'conversion' Subjects 'to' Subjects
                  | 'value' Subjects?
                  | 'nameof' Subjects?
                  | 'string_content' Literals?
                  | Part
Part            ::= NameSubject+
                  | 'modifier' Modifiers
                  | 'access' Accesses
                  | 'attribute' SymbolTest
                  | 'file' Literals
                  | 'base' SymbolTest
                  | 'type' SymbolTest
                  | 'return' SymbolTest
Clause          ::= 'not'? ClauseWord Subjects WhereBlock?
                  | Where
ClauseWord      ::= 'on' | 'inside' | 'via'
Subjects        ::= SymbolTest ( 'or' SymbolTest )*
WhereBlock      ::= INDENT Where ( NEWLINE Where )* DEDENT
Where           ::= 'not'? 'where' Filters

/* Filters */
FilterLine      ::= Filters
Filters         ::= FilterChain+
FilterChain     ::= Filter ( 'or' Filter )*
Filter          ::= 'not' Filter
                  | 'is' '=' SymbolTest
                  | 'attribute' '=' SymbolTest
                  | 'return' '=' SymbolTest
                  | 'type' '=' SymbolTest
                  | 'base' '=' SymbolTest
                  | 'declared_in' '=' SymbolTest
                  | 'parameters' '=' Parameters
                  | 'custom' '=' IDENT
                  | 'modifier' '=' Modifiers
                  | 'access' '=' Accesses
                  | 'file' '=' Literals
                  | Facet
                  | NameTest
Modifiers       ::= '|'? ModifierKeyword ( '|' ModifierKeyword )*
ModifierKeyword ::= 'static' | 'abstract' | 'sealed' | 'virtual' | 'override'
                  | 'async' | 'readonly' | 'partial' | 'const'
Accesses        ::= '|'? Access ( '|' Access )*
Access          ::= Accessibility | 'private_protected' | 'protected_internal'
Accessibility   ::= 'public' | 'internal' | 'protected' | 'private'
Modifier        ::= 'modifier' '=' ModifierKeyword
                  | 'access' '=' Access

/* Symbol and type tests */
SymbolTest      ::= '|'? SymbolAlt ( '|' SymbolAlt )*
SymbolAlt       ::= 'any' ( '(' SymbolTest ')' )?
                  | 'base' '(' SymbolTest ')'
                  | 'not' '(' SymbolTest ')'
                  | 'declared_in' '(' SymbolTest ')'
                  | '$' IDENT
                  | 'expression'
                  | SymbolKind
                  | NameTest
NameTest        ::= Pattern Parameters?
SymbolKind      ::= 'namespace'
                  | 'type' | 'class' | 'struct' | 'interface' | 'record' | 'enum' | 'delegate'
                  | 'member' | 'method' | 'constructor' | 'property' | 'field' | 'event'
                  | 'parameter' | 'type_parameter'
                  | 'local_function'
                  | 'local'
                  | 'nested'
Parameters      ::= '(' ( Parameter ( ',' Parameter )* )? ')'
Parameter       ::= '..'
                  | SymbolTest

/* Names */
Facet           ::= 'name' '=' Literals
                  | 'name_prefix' '=' Literals
                  | 'name_suffix' '=' Literals
                  | 'name_word' '=' Literals
                  | 'name_case' '=' Capitalizations
NameSubject     ::= 'name' Literals
                  | 'name_prefix' Literals
                  | 'name_suffix' Literals
                  | 'name_word' Literals
                  | 'name_case' Capitalizations
Capitalizations ::= '|'? Capitalization ( '|' Capitalization )*
Literals        ::= '|'? STRING ( '|' STRING )*
Capitalization  ::= 'pascal_case' | 'camel_case' | 'all_upper' | 'all_lower' | 'first_word_upper'

/* Fixes */
Fix             ::= 'fix' STRING FixBody?
FixBody         ::= INDENT ( FixAction ( NEWLINE FixAction )* ( NEWLINE FixExample )*
                           | FixExample ( NEWLINE FixExample )* ) DEDENT
FixAction       ::= 'substitute' Template
                  | 'add' Template FixPlace?
                  | 'add' Modifier FixPlace?
                  | 'remove' 'attribute' '=' SymbolTest FixPlace?
                  | 'remove' Modifier FixPlace?
                  | 'custom' IDENT
FixPlace        ::= ( 'to' | 'from' ) ( 'member' | 'type' )
Template        ::= STRING
                  | INLINE_CSHARP
                  | CODE_BLOCK

/* Type and member references */
Pattern         ::= PatternPart ( '.' PatternPart )*
PatternPart     ::= NamePart
                  | '*'
                  | '**'
NamePart        ::= IDENT GenericSuffix?
GenericSuffix   ::= '<' ','* '>'
                  | '<' TypeArgument ( ',' TypeArgument )* '>'
TypeArgument    ::= '..'
                  | SymbolTest
QualifiedName   ::= IDENT ( '.' IDENT )*

/* Examples */
Example         ::= 'example' STRING? FileName? CODE_BLOCK
                  | 'nonexample' STRING? FileName? CODE_BLOCK
FixExample      ::= 'example' ( STRING? FileName? CODE_BLOCK | INTEGER )
                    NEWLINE
                    'becomes' FileName? CODE_BLOCK
FileName        ::= 'file' '=' STRING

/* Template text */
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
| Comments | `//` to the end of the line, and `/*` to `*/` |

The rule ID is an `IDENT`; its form is checked after parsing. Inside parentheses, after a `|` that ends a line, and before a line that starts with `|`, the lexer emits no layout tokens when the next line is indented deeper than the line the value starts on.

The grammar accepts some text that later checks reject. Those checks are in section 12, among them: the order of a rule's lines, which clauses go with which occurrence, where an unindented `where` stands, a filter on a clause line, `or` on an occurrence's or a clause's line, `_` and `any` out of place, the keyword-only fix actions of earlier versions, `return=` and `type=` on the wrong kinds, a type test that holds a member kind, a line with `or` and other filters, a `not` inside `base()`, `any()` or `declared_in()`, `inside not` and `not on`, one value in an occurrence's `attribute=`, `modifier=`, `access=` and `file=`, `custom=` positions, spaces in values, a string after `add`, type arguments and type variables where they aren't supported, and placeholder use.

## 12. Diagnostics

Each diagnostic is reported at the text it names. Where a correct form exists, its message shows it. The messages quoted below are the compiler's, with the names from its feature tests.

| ID | Severity | Reported by | Means |
| --- | --- | --- | --- |
| NOSFY001 | Error | Compiler | Syntax error, lexical errors and the order of a rule's lines included |
| NOSFY002 | Error | Compiler | A feature the grammar accepts but the compiler doesn't support yet |
| NOSFY003 | Error | Compiler | Invalid rule definition: a check made after parsing failed |
| NOSFY004 | Error | Compiler | The compiler threw: a bug in Nosfy |
| NOSFY005 | Warning | Compiler | A `custom=` filter in a reference rule that no name narrows |
| NOSFY007 | Warning | Compiler | A selector whose only filter is an `is=` of types, which a typeset names |
| NOSFY010 | Error | Example runner | An example or nonexample failed its check, or its code made the analyzer throw |
| NOSFY011 | Error | Example runner | A name that doesn't resolve in the examples' compilation, a parameter list that no overload of its name matches, or a selector or typeset with the name of a type or namespace there |
| NOSFY012 | Error | Example runner | A package restore that failed without a NuGet error |
| NOSFY013 | Error | Example runner | The analyzer assembly didn't load |
| NOSFY014 | Warning | Example runner | A non-generic type name that has generic types of the same name |
| NOSFY020 | Error | Generated analyzer | A name or glob that an `assembly` provides and its source doesn't declare, or a parameter list that no overload declared there matches |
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
| An unknown `name_case=` value | NOSFY001 | `Expected pascal_case, camel_case, all_upper, all_lower or first_word_upper, found identifier 'snake_case'` |
| An unknown `modifier=` value | NOSFY001 | `Expected 'static', 'abstract', 'sealed', 'virtual', 'override', 'async', 'readonly', 'partial' or 'const', found …` |
| A bare modifier or access word, as in `where static` | NOSFY001 | `A filter is 'key=value', or a selector's name; for a keyword the declaration writes, write 'modifier=static'`; likewise `for an accessibility, write 'access=public'` |
| A space in a value | NOSFY001 | `A value has no spaces; for a type or its subtypes, write 'any(System.Exception)'`; `A value has no spaces outside brackets; write its alternatives with '\|' and nothing between, as in 'public\|internal'` |
| A `\|` at the end of a value's last line | NOSFY001 | `A value that ends its line with '\|' continues on the next line, indented one level deeper than the line it starts on; here its last alternative is missing` |
| A key's `=` at the end of a line, with no lines starting with `\|` under it | NOSFY001 | `'is=' ends its line, so its value is on the lines below, each starting with '\|' and indented deeper than this line, as in '\|System.DateTime.Now'` |
| A line that starts with `\|` and isn't deeper than the line the value starts on | NOSFY001 | `A line that starts with '\|' continues the value on the line above, so it is indented deeper than the line the value starts on` |
| A value's lines that start with `\|` at different indentations | NOSFY001 | `A value's lines that start with '\|' are at one indentation, deeper than the line the value starts on` |
| A line that ends with `\|` and a next line that starts with it | NOSFY001 | `The line above ends with '\|' and this one starts with it; write one '\|' between two alternatives, at the end of a line or at the start of the next` |
| A `\|` before the first alternative on one line, as in `is=\|A` | NOSFY001 | `A '\|' goes between two alternatives; one before the first starts the next line, after a '=' that ends its line` |
| An empty literal | NOSFY003 | `An empty prefix holds for every name; give the text it must have`; `A word has at least one letter or digit; give the word to look for`; `A file glob needs a file name to match, as in "{name}.cs"` |
| A lone `*` or `**` as a name | NOSFY003 | `'*' needs a dotted name, as in 'Contoso.*'; write 'any' to match every symbol` |
| Empty type arguments, as in `Dictionary<,>` | NOSFY003 | `Write 'Dictionary<_, _>' for any type arguments; '_' stands for one` |
| A directory in a file glob | NOSFY003 | `A file glob matches a document's file name, and directories aren't compared; leave out the directories` |
| A placeholder other than `{name}` in a file glob | NOSFY003 | `Unknown placeholder '{type}' in a file glob; use {name}, the type's simple name` |

### 12.2 Filters and logic

| Mistake | ID | Message |
| --- | --- | --- |
| A kind after `where`, as in `where class` | NOSFY001 | `A filter is 'key=value', or a selector's name; for a kind, write 'is=class'` |
| A name after `where` that no selector has | NOSFY003 | `No selector is named 'Handler', and a name alone as a filter is a selector's; declare one, as in 'selector Handler = is=class', or write 'is=' and a symbol's full name, as in 'is=Contoso.Orders.Handler'` |
| A dotted name, glob or alias alone as a filter | NOSFY003 | `A name alone as a filter is a selector's, and 'System.Exception' names a symbol; write 'is=System.Exception'`; for an alias, `… and 'Api' names a type or namespace; write 'is=Api'` |
| A line indented under a `where` line | NOSFY001 | `A 'where' line has no lines under it; for more filters, write them on this line or on a second 'where' line` |
| A line indented under a selector's line of filters | NOSFY001 | `A selector's line of filters has no lines under it; put these filters on this line, or on a line of their own at its indentation` |
| An attribute in brackets, as in `forbid [System.Obsolete]` | NOSFY001 | `For an attribute, write 'attribute=System.Obsolete'` |
| Something other than a filter on a filter line | NOSFY001 | `Expected a filter, such as 'is=class' or 'modifier=static', found identifier 'System'` |
| A test nested more than 16 levels deep | NOSFY001 | `Nested more than 16 deep` |
| A space between `=` and its value | NOSFY003 | `A value has no spaces outside brackets; write 'is=class'` |
| `any` and a name with a space between, as in `return=any System.Exception` | NOSFY003 | `A value has no spaces; for a type or its subtypes, write 'any(System.Exception)'` |
| A line with `or` and other filters, as in `where is=method or is=property access=public` | NOSFY003 | `Each side of 'or' is one filter, and this line has others beside it, so it would read two ways; for alternatives of several filters each, declare a selector for each alternative and join them with '\|', as in 'where is=A\|B'` |
| `base(not(X))`, `any(not(X))`, `declared_in(not(X))` | NOSFY003 | `'base(not(System.Exception))' would hold for almost every symbol, since 'object' is a base that isn't it; write 'not(base(System.Exception))'` |
| `any(any(X))`, `any(A\|any(B))` | NOSFY003 | `'any()' takes derived types already, so an 'any()' inside it says no more; write 'any(System.Exception)'` |
| `base=not(X)`, `declared_in=not(X)` | NOSFY003 | `'declared_in=not(Contoso.**.Orders)' would hold for almost every symbol, since a namespace around it doesn't match; write 'not declared_in=Contoso.**.Orders'` |
| `attribute=not(X)` | NOSFY003 | `'attribute=not(System.ObsoleteAttribute)' holds for a symbol that carries any attribute other than 'System.ObsoleteAttribute'; for a symbol without it, write 'not attribute=System.ObsoleteAttribute'` |
| A member kind in a type test, as `return=method` | NOSFY003 | `'return=' tests a type, and 'method' is a kind of member`; in a parameter list, `A parameter list tests a type, and 'method' is a kind of member` |
| A selector inside `<…>` or a parameter list | NOSFY003 | `A selector is a whole value, so 'Texts' can't stand in a parameter list; write the types, joined with '\|'` |
| A second facet of one kind, as in `name_prefix="I" name_prefix="T"` | NOSFY003 | `A name has one 'name_prefix=', and this is its second; give the alternatives in one, separated by '\|', as in 'name_prefix="A"\|"B"'` |
| `custom` without `=` | NOSFY001 | `Expected '=', found identifier 'InAsync'; write 'custom=' and the value, with nothing between, as in 'custom=InAsyncCode'` |
| An undeclared selector or alias | NOSFY003 | `No selector, typeset or alias is named 'Unknown'; write a symbol's full name, as in 'Contoso.Orders.Unknown', or declare a selector, as in 'selector Unknown = is=class'` |
| An undeclared name where a type test goes: after `type=`, `return=`, `base=` or `attribute=`, or a side of a conversion | NOSFY003 | `No typeset, selector or alias is named 'Unknown'; write a type's full name, as in 'Contoso.Orders.Unknown', or declare a typeset, as in 'typeset Unknown = Contoso.Orders.A\|Contoso.Orders.B'` |
| An undeclared name in a typeset's value | NOSFY003 | `No typeset or alias is named 'Unknown'; write a type's full name, as in 'Contoso.Orders.Unknown', or declare a typeset, as in 'typeset Unknown = Contoso.Orders.A\|Contoso.Orders.B'` |

### 12.3 Effects

| Mistake | ID | Message |
| --- | --- | --- |
| A verb with no occurrence | NOSFY001 | `A 'forbid' needs what it forbids on its line, as in 'forbid reference System.Console'; to forbid every reference in a place, write 'forbid reference any' with 'inside Contoso.Domain' under it` |
| `forbid reference` with no operand and no unindented `where` | NOSFY003 | `'forbid reference' doesn't say which references; name a symbol, as in 'forbid reference System.Console', filter the symbol with an unindented 'where', or write 'any' for every reference` |
| `forbid value` with no operand and no unindented `where` | NOSFY003 | `'forbid value' doesn't say which values; name their type, as in 'forbid value System.DateTime', filter the type with an unindented 'where', or write 'any' for every value` |
| `nameof` after `reference` or `value`, as in `forbid reference nameof(X)` | NOSFY001 | `'nameof' takes the place of 'reference'; write 'forbid nameof', and after it the symbol it names, as in 'forbid nameof Contoso.Order'` |
| Parentheses after `nameof`, as in `forbid nameof(X)` | NOSFY001 | `The symbol a 'nameof' names goes after it without parentheses, as in 'forbid nameof Contoso.Order'` |
| A clause word right after `reference`, `value` or `nameof`, as in `forbid reference inside class` | NOSFY001 | `'inside' starts a clause, so it goes on a line of its own, indented under the verb`; for `where`, `'where' starts a line of its own, indented under the verb to filter the occurrence` |
| Anything else that isn't an operand after `reference`, `value` or `nameof`, as in `forbid reference "Console"` | NOSFY001 | `Expected a kind or a name after 'reference', such as 'class' or 'Contoso.Domain.*', or the end of the line, found string "Console"` |
| A verb followed by a name, as in `forbid System.Console` | NOSFY001 | `Expected what the effect flags: 'reference', 'conversion', 'attribute=', 'modifier=', a name test such as 'name_suffix="Async"', 'file=' or 'base=', found identifier 'System'; to report where a symbol is used, write 'reference' before it, as in 'forbid reference System.Console'` |
| A second occurrence under the verb | NOSFY001 | `An effect has one occurrence, on the verb's line; for several checks under one ID, use 'case' blocks` |
| More after a part on the verb's line, as in `forbid modifier static class` | NOSFY001 | `Expected the end of the line, found 'class'; the part an effect flags stands alone on the verb's line, so test its declaration on a line under it, as in 'on class'` |
| `or` after a part on the verb's line, as in `require name_suffix="Async" or "Task"` | NOSFY001 | `Expected the end of the line, found 'or'; a part's alternatives are joined with '\|', as in 'name_suffix="Async"\|"Task"'`; after `base`, `type` or `return`, the example is `'base System.IDisposable\|System.IAsyncDisposable'`; after `attribute`, `modifier`, `access` or `file`, which take one value there, `'attribute' on the verb's line takes one value; for several, use a 'case' for each` |
| A kind alone on a line under the verb, as in `method` | NOSFY001 | `Expected a clause: …, found 'method'; a kind goes after a clause word, as in 'on method'`; under `reference`, `conversion`, `value` or `nameof`, `as in 'inside method'` || A line under the verb that isn't a clause | NOSFY001 | `Expected a clause: 'on', 'inside', 'not inside', 'via', 'not via' or 'where', found 'method'` |
| A `not` before a filter under the verb | NOSFY001 | `…; 'not' goes before 'inside', 'via' or 'where'; to negate a filter, write it after 'where', as in 'where not modifier=static'` |
| A filter on a clause line, as in `on property returns bool` | NOSFY001 | `Expected the end of the line, found identifier 'returns'; 'on' takes a kind or a name; filters go after 'where', on a line of their own indented under it` |
| `or` between alternatives on an occurrence's or a clause's line, as in `not inside A or B` | NOSFY003 | `On this line, alternatives are joined with '\|', and 'or' joins filters after 'where'; write 'A\|B'` |
| `any` in a type argument or a parameter list, as in `List<any>` | NOSFY003 | `A type argument writes any type as '_'; 'any' alone stands for every symbol, after 'is=' or on an occurrence's or clause's line` |
| `_` outside a type argument or a parameter list, as in `is=_` or `on _` | NOSFY003 | `'_' stands for any type in a type argument or a parameter list; for every symbol, write 'any'` |
| A keyword alone after `add` or `remove`, as in `add static` | NOSFY001 | `…, found 'static'; write 'add modifier=static'`; for an access keyword, `write 'remove access=public'` |
| `return=` where every kind the subject can be holds a value, as in `on property` with `where return=bool` | NOSFY003 | `'return=' tests what a method, local function or delegate returns, and these declarations are properties; for the type a property, field, parameter, local or event holds, write 'type=bool'` |
| `type=` where every kind the subject can be returns a value, as in `on method` with `where type=bool` | NOSFY003 | `'type=' tests the type a property, field, parameter, local or event holds, and these declarations are methods; for what a method returns, write 'return=bool'` |
| An unindented `where` before a clause | NOSFY003 | `An unindented 'where' comes after the clauses; to filter one clause, indent it under that clause` |
| An unindented `where` of a part with `inside` or `via` | NOSFY003 | `This 'where' could filter the 'on' or the 'inside'; indent it under the clause it filters`; with no `on`, `This 'where' could filter the declaration or the 'not inside'; to filter the declaration, write an 'on' line with its kind, as in 'on class', and indent the 'where' under it or keep it last` |
| A clause in the middle of a line, or under another clause's line | NOSFY001 | `'inside' is a clause, so it goes on a line of its own, indented under the verb`; for `where`, `'where' starts a line of its own, indented under the clause it filters, or under the verb to filter the occurrence` |
| A clause outside an effect | NOSFY001 | `'inside' is a clause of an effect, so it goes under 'forbid' or 'require', indented` |
| `outside D` | NOSFY001 | `Expected a clause: 'on', 'inside', 'not inside', 'via', 'not via', 'of' or 'where', found identifier 'outside'` |
| `require reference`, `require conversion`, `require value`, `require nameof` or `require string_content` | NOSFY003 | `A 'require' needs the part each declaration must have, such as 'modifier sealed' or 'base System.IDisposable'; to report references, write 'forbid reference …'`; for `require value`, `to report values, write 'forbid value …'`; for `require nameof`, `to report nameof expressions, write 'forbid nameof …'`; for `require string_content`, `to report lines of strings, write 'forbid string_content "G"'` |
| `forbid string_content` with neither a glob nor an unindented `where` | NOSFY003 | `'forbid string_content' doesn't say which lines; give a glob that a line matches, as in 'forbid string_content "\|*\|"', test each line with an unindented 'where custom=', or write "*" for every line` |
| An empty `string_content` glob, or one with a line break | NOSFY003 | `A 'string_content' glob needs text to match, as in "\|*\|"; an empty line is never flagged`; with a line break, `A 'string_content' glob matches one line, so it holds no line break; for each line, use a 'case'` |
| A filter other than `custom=` in an unindented `where` of `string_content` | NOSFY003 | `A line of string content has no symbol, so its unindented 'where' takes only 'custom=', whose method takes a StringContent` |
| `on` with `string_content` | NOSFY003 | `'on' tests the declaration that owns a part, such as a modifier; a line of string content is tested by its glob, and where the string is written by 'inside', 'not inside' or 'via'` |
| `require` without `on` | NOSFY003 | `A 'require' needs 'on' to say which declarations must have 'modifier=sealed', as in 'require modifier sealed' with 'on class' under it` |
| `on` with `reference`, `conversion` or `nameof` | NOSFY003 | `'on' tests the declaration that owns a part, such as a modifier; a reference's symbol is tested on its line and by the unindented 'where' lines, and where it is written by 'inside' or 'not inside'` |
| `not on D` | NOSFY003 | `'on' lines are alternatives, so 'not' can't go before one; write 'not where is=method'` |
| `inside not D` | NOSFY001 | `'inside not' holds almost everywhere; for "not inside a D", write 'not inside D'` |
| `via` with a declaration part | NOSFY003 | `'via' tests what a value is passed to, so it goes with 'reference' or 'conversion', and this effect flags a modifier` |
| `expression` outside a clause | NOSFY003 | `'expression' is a place an occurrence can be written in, so it goes after a clause word: 'inside expression' or 'not inside expression'` |
| `expression` with other alternatives | NOSFY003 | `'expression' stands alone on an 'inside' line` |
| `inside expression` with a declaration part | NOSFY003 | `A declaration isn't written in an expression lambda, so 'inside expression' goes with 'reference' or 'conversion', and this effect flags an attribute` |
| An effect whose declarations can't have the part | NOSFY003 | `This rule's declarations are namespaces, which can't be 'sealed', so it would never report; 'modifier=sealed' goes on classes, methods, properties and events` |
| `require modifier const` | NOSFY003 | `A const needs a constant value, so adding the keyword can't meet 'require modifier const'; use 'forbid' for the declarations that must not be const` |
| Several values in an occurrence | NOSFY003 | `'attribute' on the verb's line takes one attribute; for several, use a 'case' for each`; `A 'forbid modifier' takes one keyword; for several, use a 'case' for each`; `A 'require access' gives the one accessibility each declaration must have`; `A 'require file' gives the one file name each type must be declared in` |
| `type` or `return` on declarations that hold or return no type | NOSFY003 | `This rule's declarations are classes, and 'type' is what a property, field, parameter, local or event holds, so it would never report; for what a method returns, write 'forbid return'` |
| `forbid base` on declarations that have no base | NOSFY003 | `This rule's declarations are methods, which can't have a base class or interface, so it would never report; 'forbid base' goes on classes, structs and interfaces` |
| A fix derived from `forbid value`, `forbid base`, or `type` or `return` | NOSFY003 | `A 'forbid base' rule has no fix of its own; write the fix's actions on lines under 'fix'` |
| `on` under `forbid value` | NOSFY003 | `'on' tests the declaration that owns a part, such as a modifier; a value's types are tested on its line, and where it is written by 'inside' or 'not inside'` |
| `require name_word=` | NOSFY003 | `A 'require' with 'name_word=' can't say which name would satisfy it; require a 'name_prefix=' or 'name_suffix=', or use 'name_word=' in a 'forbid'` |
| `require file` with `*` or `?` | NOSFY003 | `A 'require file' with a wildcard can't say which file name would satisfy it; give the whole name, as in 'file="{name}.cs"'` |
| A counterpart's type without a type variable, as in `require counterpart Contoso.View<_>` | NOSFY003 | `A counterpart belongs to a declaration through a type variable; write it as the type argument that names the declaration, as in 'Contoso.View<$T>', and add 'of $T' under the verb` |
| A counterpart's type that is a kind, as in `require counterpart class` | NOSFY003 | `'counterpart' takes the type a counterpart derives from or implements, as in 'counterpart Contoso.View<$T>'; for its kind, write 'where is=class' unindented under the verb` |
| A counterpart's type with alternatives, or inside a function such as `any()` | NOSFY003 | `'counterpart' takes one type a counterpart derives from or implements; for several, use a 'case' for each`; for a function, `'counterpart' takes the type a counterpart derives from or implements, by its name, as in 'counterpart Contoso.View<$T>'; it already counts the types derived from it` |
| A counterpart effect without `of` | NOSFY003 | `A counterpart is of a declaration; add 'of $T' under the verb to say which, with 'where' lines under it that filter the declaration` |
| `of` with anything but the variable, as in `of record` | NOSFY003 | `'of' takes the type variable the counterpart's type holds, as in 'of $T'; filter the declaration with 'where' lines under it, as in 'where is=record'` |
| `not of`, or a second `of` | NOSFY003 | `'of' names the declaration a counterpart belongs to, so 'not' can't go before it; to leave declarations out, write 'not where' under it`; for a second, `A counterpart belongs to one declaration, so it has one 'of' line; put its filters in the 'where' lines under it` |
| `on`, `inside` or `via` under `counterpart` | NOSFY003 | `'on' names the declaration that owns a part, such as a modifier; a counterpart's declaration is named with 'of $T', and the counterpart is filtered by an unindented 'where'`; for `inside` and `via`, `'inside' tests where an occurrence is written, and a counterpart is a declaration; filter it with an unindented 'where', and the declaration it belongs to with the 'where' lines under 'of $T'` |
| `of` under another effect | NOSFY003 | `'of' names the declaration a counterpart belongs to, so it goes under 'require counterpart' or 'forbid counterpart'` |
| `of` on the verb's line, as in `require counterpart Contoso.View<$T> of $T` | NOSFY001 | `'of' starts a clause, so it goes on a line of its own, indented under the verb` |
| A type variable that the occurrence uses and nothing binds | NOSFY003 | `Nothing binds '$T'; bind it in a 'base=' filter of the declaration, as in 'on class' with 'where base=IValidator<$T>' under it, or write '_' for any type` |

### 12.4 Selectors, typesets, names and declarations

| Mistake | ID | Message |
| --- | --- | --- |
| A clause word in a selector | NOSFY001 | `'inside' is a clause of an effect, and a selector tests a symbol on its own; to test the declarations around it, write 'declared_in=', as in 'declared_in=Contoso.Domain'` |
| `reference` or `conversion` in a selector | NOSFY001 | `Expected a filter, such as 'is=class' or 'modifier=static', found 'conversion'; …` |
| A selector written with `=` and lines of filters under it | NOSFY001 | `A selector written with '=' has its filters on that line, and only examples under it; to write its filters on lines of their own, leave out the '=' and indent them under the selector's name` |
| A selector that refers to itself | NOSFY003 | `Selector 'Ping' refers to itself: Ping -> Pong -> Ping` |
| A name declared twice as an alias, selector or typeset | NOSFY003 | `A selector named 'Controller' is already defined`; `An alias is already named 'Orders'; a selector needs a name of its own`; `A selector is already named 'Entity'; selectors and typesets share their names, so this typeset needs a name of its own` |
| A selector whose only filter is an `is=` of types | NOSFY007 (warning) | `'DataAccess' only lists types; declare it as 'typeset DataAccess = any(System.Data.IDbConnection)\|any(System.IO.Stream)'` |
| A kind of member, or a member's parameter list, in a typeset | NOSFY003 | `A typeset holds types, and 'method' is a kind of member; for members, declare a selector`; `A parameter list goes after a member's name, and a typeset holds types` |
| A selector in a typeset's value | NOSFY003 | `'Controller' is a selector, which tests filters; a typeset holds type tests only. Write its type test here, or use 'is=Controller' after 'where'` |
| A typeset's name alone after `where` | NOSFY003 | `'Entity' is a typeset, a set of types; write 'where is=Entity'` |
| A typeset after `via` | NOSFY003 | `'via' names a method; 'Entity' is a set of types` |
| A typeset that refers to itself | NOSFY003 | `'Stored' refers to itself through 'Entity'; a typeset can't contain itself` |
| A typeset inside `<…>` or a parameter list whose value can't stand there | NOSFY003 or NOSFY002, as for the value | `Typeset 'Everything' can't stand in a type argument here, since its value can't: a type argument writes any type as '_'; …` |
| A clause line under a typeset | NOSFY003 | `'on' lines belong to a scan, whose value is '$T' alone`; `A typeset's types are on its line, after '=', and only its examples go under it` |
| A type variable among a typeset's alternatives | NOSFY003 | `A scan's value is '$T' alone; combine sets in another typeset, as 'typeset Stored = Entity\|OwnedType'` |
| A scan with no `on` lines | NOSFY003 | `'typeset Entity = $T' scans the declarations its 'on' lines name; add one, as 'on property'` |
| An `on` line of a scan where nothing binds its variable | NOSFY003 | `Nothing binds '$T'; bind it in 'type=', 'return=' or 'base=', as 'where type=Contoso.DbSet<$T>'` |
| A scan's variable as a filter's whole value, as in `is=$T`, `declared_in=$T` or `type=$T` | NOSFY003 | `A scan binds '$T' as a whole type argument in a 'type=', 'return=' or 'base=' that stands on its own on a 'where' line, as in 'where type=Contoso.DbSet<$T>' or 'where base=Contoso.IJob<$T>'` |
| Another clause under a scan | NOSFY003 | `A scan names the declarations it reads with 'on' lines; 'inside' and 'via' test where an occurrence is written, and a scan has no occurrence`; `In a scan, a 'where' filters the 'on' line it is indented under; indent it under one`; `'on' lines are alternatives, so 'not' can't go before one; write 'not where is=property' under the 'on' line`; `A scan's 'on' lines come before its examples` |
| A C# type keyword as an alias | NOSFY003 | `'bool' is a C# type keyword, so it can't be an alias` |
| An alias without `=` | NOSFY001 | `Expected '=', as in 'alias Mvc = Microsoft.AspNetCore.Mvc', found identifier 'System'` |
| A `provides` line with a glob other than `N.**`, or with type arguments | NOSFY003 | `'provides' takes an exact name, or one followed by '.**' for everything under it, as in 'Contoso.Orders.**'` |
| An assembly or `provides` line given twice | NOSFY003 | `The assembly 'contoso.orders' is already described; put its 'provides' lines together`; `'Contoso.Orders.**' is already provided by the assembly 'Contoso.Orders'` |
| A package ID or version that isn't valid, a range, or a floating version | NOSFY003 | `A package's version is one exact version, as in '8.0.0', so every build compiles the examples against the same assemblies; '1.*' floats` |
| A package given twice | NOSFY003 | `The package 'contoso.clocks' is already referenced` |
| A named prelude given twice | NOSFY003 | `A prelude named 'Contoso.Stubs' is already defined` |
| An unknown framework, the target's own, or one given twice | NOSFY003 | `Unknown framework 'Microsoft.EntityFrameworkCore'; use Microsoft.AspNetCore.App. A library that ships on NuGet goes in a 'package' instead`; `'Microsoft.NETCore.App' is the target's own framework, which 'target' brings in by itself; remove this line`; `The framework 'Microsoft.AspNetCore.App' is already referenced` |
| A framework on a target without shared frameworks | NOSFY003 | `'Microsoft.AspNetCore.App' needs a .NET target, one of net8.0, net9.0, net10.0, net11.0; 'netstandard2.0' has no shared frameworks` |
| An unknown target, or a second one | NOSFY003 | `Unknown target 'net7.0'; use one of netstandard2.0, netstandard2.1, net472, net8.0, net9.0, net10.0, net11.0`; `A file has at most one 'target'` |
| A file name that isn't a C# identifier | NOSFY003 | `A rules file's name is its analyzer's class name, so 'class' must be a C# identifier that isn't a keyword; rename the file, as in 'Class.nosfy'` |
| An unknown language version | NOSFY003 | `Unknown language version 2; this compiler understands version 1` |
| `(..)` as a parameter list | NOSFY003 | `'(..)' holds for every parameter list; leave it out, or list a type to look for, as in '(.., string, ..)'` |
| A `custom=` with no method, or no valid signature | NOSFY003 | `'custom=Missing' calls a static method Missing on the partial class Contoso.Custom.Invalid, and it has none; add one such as 'static bool Missing(ISymbol symbol)' or 'static bool Missing(Reference reference)'` |
| A `custom=` with several overloads of one type | NOSFY003 | `'custom=Overloaded' could call more than one overload of Overloaded (…); keep one` |
| A `custom=` with overloads for both types where the position accepts both | NOSFY003 | `'custom=Either' has overloads for ISymbol and Reference, and here it could call either; keep one, or give them different names` |
| A `custom=` that takes a `Reference` where the position accepts only `ISymbol` | NOSFY003 | `'custom=InAsync' takes a Reference; a selector tests a symbol, so it takes an ISymbol`; likewise `under 'inside' it tests each declaration around the occurrence`, `an unindented 'where' of a part tests the declaration that owns it` and `the lines of a 'conversion' test the value's type` |
| A `custom=` that takes a `Reference` as a side of `or` | NOSFY003 | `'custom=InAsync' takes a Reference, so it can't be a side of 'or'; for either, use a 'case' for each` |
| A `custom=` in a `forbid reference` that no name narrows | NOSFY005 | `'custom=IsObsolete' runs on every reference in the project. A custom method is narrowed by the names on the reference's line and by the filters ANDed with it; name a type or member there to reduce calls to it.` |

### 12.5 Messages and fixes

| Mistake | ID | Message |
| --- | --- | --- |
| An unknown placeholder | NOSFY003 | `Unknown placeholder '{nope}' in message; use {rule}, {symbol}, {declaration}, {member}, {attribute}, {modifier}, {file}, {from}, {to}, {expected} or {name}` |
| A placeholder with no value for the rule's occurrence | NOSFY003 | `'{declaration}' prints the declaration that owns a flagged part, such as a modifier, and this message is for a rule that flags references` |
| `{expected}` outside a `require` | NOSFY003 | `The '{expected}' placeholder is what a 'require' asks for, and this message is for a rule that flags references` |
| A `{$U}` the effect doesn't bind | NOSFY003 | `Unknown placeholder '{$U}' in message; this rule's effect binds {$T}` |
| A single `{` in a message or template | NOSFY003 | `A '{' in message starts a placeholder; write '{{' for a brace of its own` |
| A fix with no actions on an effect with no derived fix | NOSFY003 | `A 'forbid reference' rule has no fix of its own; write the fix's actions on lines under 'fix'` |
| `substitute` on an attribute or modifier rule | NOSFY003 | `'substitute' replaces a flagged reference or renames a flagged declaration, and this rule flags attributes` |
| A rename by `substitute` with a `$todo`, or that isn't a C# name | NOSFY003 | `On a rule that flags declarations, 'substitute' gives the new name, as in "{name}Async"; a name has no room for a $todo` |
| An unknown placeholder in a template or note | NOSFY003 | `Unknown placeholder '{receiver}' in a fix template; use {name}, {symbol} or {member}, and '{{' and '}}' for braces of their own` |
| A malformed `$todo` | NOSFY003 | `A $todo starts with its note in quotes, on one line and without '*/', as in $todo("Translate the settings")`; `This template's $todo( has no closing ')'` |
| An empty `substitute` template | NOSFY003 | `A 'substitute' template is a C# expression once its $todo markers are written, and this one is empty` |
| A `global::` name in an interpolation hole | NOSFY003 | `In an interpolation hole, C# reads the first ':' of 'global::' as the start of a format; put the expression in parentheses, as in {{(global::System.DateTime.UtcNow)}}` |
| `add` with brackets and no backticks, as in `add [System.Obsolete]` | NOSFY001 | ``'add' takes the C# it inserts between backticks, as in 'add `[global::System.Obsolete]`'`` |
| `add` with a string | NOSFY003 | ``'add' takes the C# it inserts between backticks, as in 'add `[System.Obsolete]`'`` |
| Two pairs of brackets, or empty brackets, in an `add` template | NOSFY003 | ``'add' takes C# attributes in one pair of brackets, separated by commas, as in 'add `[global::System.Obsolete]`'`` |
| A place on a declaration-part rule | NOSFY003 | ``'to member' says where 'add `[global::System.Obsolete]`' acts around a flagged reference or conversion, and this rule flags declarations that lack something; leave it out to change the flagged declaration`` |
| `remove … to …` | NOSFY003 | `Write 'from type' after 'remove'` |
| A place other than `member` or `type` | NOSFY001 | `Expected 'member' or 'type', found identifier 'symbol'` |
| A `custom` fix with the wrong signature | NOSFY003 | `A fix's 'custom IsConsole' can't call static bool IsConsole(ISymbol symbol); it calls 'static Task<Document> IsConsole(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)'` |

### 12.6 Rules, cases and examples

| Mistake | ID | Message |
| --- | --- | --- |
| A rule's lines out of order | NOSFY001 | `Settings come before the effect` (or `before the cases`); `Examples come after the effect`; `Fixes come after the effect and its examples`; `A rule's examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block`; `A fix's actions come before its examples`; `A selector's filters come before its examples` |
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
| `forbid base` | `'forbid base' is not supported by this version of the rules compiler; to flag where a type is used as a base, write 'forbid reference' with the type, or filter 'where base=' under 'on'` |
| `forbid access` | `'forbid access' is not supported by this version of the rules compiler; filter 'where access=' under 'on', or write 'require access=' with the accessibility each declaration must have` |
| `substitute` on a conversion rule | `'substitute' for a rule that flags conversions is not supported by this version of the rules compiler; write the change in C#, as a 'custom' fix` |
| Type arguments other than `_` before a name's last segment, on an attribute type, or in a glob | `A type argument in a pattern with wildcards is not supported by this version of the rules compiler`, and likewise |
| `declared_in()`, or a glob, in a type argument or a parameter list | `'declared_in()' in a type argument or a parameter list is not supported by this version of the rules compiler`, and likewise |
| A type variable outside a `base=` filter that tests the declaration of a `require base`, and outside a scan's binding filters | `A type variable in a 'forbid' is not supported by this version of the rules compiler`, and likewise for a selector, a typeset of the list form, a `require` of another part, a filter other than a `base=` that tests the declaration, and a variable inside another type argument |
| A counterpart's second type variable, or a variable in a `where` line of a counterpart effect | `A second type variable in a counterpart's type is not supported by this version of the rules compiler`; `A type variable in a counterpart's 'where' is not supported by this version of the rules compiler` |
| A scan's variable under `not`, `not where` or `or`, or in another filter | `A type variable in a scan's filter other than a 'type=', 'return=' or 'base=' that stands on its own is not supported by this version of the rules compiler` |
| A scan of locals, local functions or type parameters | `A scan of 'local' declarations is not supported by this version of the rules compiler; a scan reads types, their members and the parameters of methods, constructors and indexers` |

### 12.8 Example runner and generated analyzer

| Problem | ID | Message |
| --- | --- | --- |
| A failing example | NOSFY010 | The rule's ID and the example's description, then what the check expected and found, as in `EXM001 example "marked in the wrong place": expected EXM001 at 'System' (3,28), but it was reported at 'Console' (3,35)` |
| A member marked in a typeset's example | NOSFY010 | `Entity example "a member marked": A typeset holds types; mark only type declarations, and property Order.Id at 'Id' (1,60) isn't one` |
| A name that doesn't resolve and that no `assembly` provides | NOSFY011 | `'System.Consol' doesn't name a namespace, type or member in the examples' references (netstandard2.0)` |
| A name without type arguments that only generic types have | NOSFY011 | `'System.Collections.Generic.List' names only generic types, as System.Collections.Generic.List<T>, and a name without type arguments is a type without them; write 'System.Collections.Generic.List<_>' for that arity, or 'System.Collections.Generic.List<..>' for every arity` |
| `<..>` alone after a method's name | NOSFY011 | `'System.Linq.Enumerable.Cast<..>' holds for every arity of the method, as 'System.Linq.Enumerable.Cast' alone does; leave out '<..>'` |
| A parameter list that no overload matches | NOSFY011 | `'System.String.Join(System.Guid)' matches no overload of System.String.Join in the examples' references (net8.0); its overloads take (char, params object?[]), (char, params string?[]), … and 4 more` |
| A parameter list after a name that has none, as a type's | NOSFY011 | `'System.Text.StringBuilder(int)' has a parameter list, and System.Text.StringBuilder has none; a list goes with a method or indexer, and a constructor is tested by its kind, as in 'forbid reference constructor' with 'where declared_in=System.Text.StringBuilder parameters=(int)'` |
| An `attribute=` name that isn't one attribute type | NOSFY011 | `'Annotations.Flag' is ambiguous between Contoso.Annotations.Flag and Contoso.Annotations.FlagAttribute; write the full name, with the 'Attribute' suffix for the type that has it` |
| A selector or typeset named like a type or namespace the examples see | NOSFY011 | `Selector 'Handler' has the name of the type Handler in the examples' references (netstandard2.0) or preludes, so 'Handler' would mean two things; give the selector another name` |
| A non-generic type name with generic types of the same name | NOSFY014 (warning) | `'System.Threading.Tasks.Task' is System.Threading.Tasks.Task alone, not System.Threading.Tasks.Task<TResult>; write 'System.Threading.Tasks.Task<..>' for every arity, or 'any(System.Threading.Tasks.Task)' to take the types derived from it as well` |
| A provided name or glob the analyzed assembly doesn't declare | NOSFY020 | Reported by the generated analyzer when it runs on that assembly |

## 13. Unresolved

These questions are open in this version of the language. The rest of the specification describes what the compiler does today.

1. **Types in the global namespace.** A single identifier is a selector, an alias or a C# type keyword, so outside a type argument a type declared in the global namespace, such as `Program`, can be named only through an alias: `alias Entry = Program`. Whether `global::Program` should parse, or the error for an undeclared selector should suggest the alias, is not decided.
2. **`substitute` on conversions.** `substitute` on a conversion rule is NOSFY002. Whether it should replace the converted value, and what its template's placeholders are then, is not decided.
3. **`ref`, `out`, `in` and `params` in parameter lists.** A parameter list entry is a type test, so `M(any(System.IO.Stream))` and `M(char|string)` work. Whether a list can test `ref`, `out`, `in` and `params` is not decided.
4. **`via` on non-values.** For a reference, `via M` tests the value the reference reads. What it tests for a reference that is not an expression with a value, such as a type name or a method group, is not decided.
5. **Word separators.** Whether a word separator other than `_` can be chosen for `all_upper`, `all_lower` and the recasing of `{expected}`, as `.editorconfig`'s `word_separator` allows.
6. **A typeset's name alone after `where`.** `where Entity` for a typeset is an error that suggests `is=`, so a name alone after `where` is always a selector's predicate. Whether to accept it as `is=Entity`, as a selector's name alone already means `is=` of the selector, is not decided.
7. **Attribute properties and `params` under `via`.** `via M` doesn't hold for a value set to an attribute's property, as in `[JsonPolymorphic(TypeDiscriminatorPropertyName = nameof(Kind))]`, or for an element of a `params` array. A rule can flag these only without `via`. Whether `via` should reach them is not decided.
8. **A scan's reach.** A scan reads the compilation and every reference it sees, with no option (section 3.9.1). Whether a key on the `typeset` line, such as `in=source`, should narrow it is not decided.
