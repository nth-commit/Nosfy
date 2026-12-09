# Nosfy language specification

This document defines the Nosfy rule language: the text of a `.nosfy` file, what each construct means, and the mistakes the compiler must report. A `.nosfy` file is a rule set. The compiler turns it into one Roslyn analyzer class and its code fixes, and the example runner checks the file's examples against that analyzer at build time.

The specification is semi-formal. Each construct has its syntax, its meaning, a short example and its edge cases. Section 11 has the grammar in EBNF. Section 12 lists the diagnostics for misuse. Section 13 lists the questions this version leaves open.

Terms used throughout:

- **Occurrence**: one place in C# source that a rule can report: a reference, a conversion, or a part of a declaration (an attribute, a modifier keyword, a name, a file, a base list).
- **Declaration part**: an occurrence that belongs to a declaration: an attribute, a modifier keyword, the declaration's name, the document it is declared in, or its base list.
- **Owning declaration**: the declaration a declaration part belongs to.
- **Subject**: the thing a condition tests: a symbol, a declaration, a type or the occurrence itself.
- **Test**: one condition that holds or doesn't hold for a subject, such as `static`, `System.Console` or `returns bool`.
- "Is an error" means the compiler reports a diagnostic and generates no analyzer for the file.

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

The file declares the analyzer's namespace, the framework its examples compile against, an alias, a prelude of stub types for the examples, and a selector. The rule forbids references to `DbContext` or any type derived from it, written inside a class whose base types include `ControllerBase`. The example must raise the rule at the marked span and nowhere else.

## 2. Lexical structure

### 2.1 Lines and whitespace

A file is a sequence of lines. Within a line, tokens are separated by spaces. Whitespace between tokens is not significant, except inside a key token (section 2.10), inside a code block (section 2.5), and in the cases section 13 leaves open.

Edge cases:

- A tab character in indentation is an error.
- A blank line, or a line holding only a comment, is ignored by the line tree (section 2.3).

### 2.2 Comments

```text
// A comment runs to the end of the line.
rule MIN001 "Read the time through TimeProvider"  // so does this one
```

`//` starts a comment that runs to the end of the line. A `//` inside a string, an inline C# template or a code block is part of that text.

### 2.3 Indentation and the line tree

The structure of a file is a tree of lines. Each line's indented lines refine it: the lines indented directly under a line are its children. Section 7 says what "refine" means for each kind of parent.

````text
rule ARCH002 "Request handlers must be sealed"      // a top-level line
    severity warning                                // a child of the rule line
    require modifier sealed                         // a child of the rule line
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

The grammar writes the lines under a line as `INDENT Line+ DEDENT`.

Edge cases:

- The first line that counts has indentation 0.
- The width of one level is not fixed. Four spaces is the convention. Sibling lines must have the same indentation.
- A code block spans several lines but is one token of the line that opens it. Its lines do not take part in indentation. The line ends after the closing fence.
- A line has no continuation. Parentheses hold only parameter lists, so they never let a condition span lines.

### 2.4 Identifiers and keywords

An identifier is a letter or `_`, then letters, digits and `_`. Keywords are lowercase. A keyword of several words joins them with `_`, as in `type_parameter`, `local_function` and `pascal_case`. No keyword contains a hyphen.

Four keyword phrases are two words separated by a space: `declared in`, `not via`, `rename to` and `replace with`.

A name segment spelled like a Nosfy keyword is written with a leading `@`, as in C#: `Contoso.@type`.

Edge cases:

- Keywords are case-sensitive. `Class` is an identifier.
- A hyphenated spelling of a keyword, such as `type-parameter` or `pascal-case`, is an error that suggests the underscore spelling.

### 2.5 Strings and C# text

| Form | Holds | Used in |
| --- | --- | --- |
| `"…"` | Text on one line. `\"` writes a quote, `\\` a backslash, `\n` a line break, `\t` a tab. | Titles, messages, metadata, literals, example descriptions, assembly and package names |
| `` `…` `` | An inline C# template on one line, with no escapes. | `replace with` |
| ```` ``` ```` … ```` ``` ```` | A C# block. | Preludes, examples, `becomes`, `replace with` |
| `[…]` after `add` | C# attribute text. | `add` fix actions |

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
- Inside an inline template, a C# block and the brackets after `add`, quotes need no escaping.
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

Angle brackets after a name segment hold one type argument per type parameter, separated by commas. Each type argument is a test on that type argument (section 6.3):

| Written | Matches |
| --- | --- |
| A type name | That type, exactly |
| `any X` | X or a type derived from it |
| `_` | Any type |
| `$T` | Any type, binding `$T` to it (section 2.8) |

Edge cases:

- Empty type arguments, as in `IHandler<>` or `IHandler<,>`, are an error that suggests `IHandler<_>` or `IHandler<_, _>`.
- A name without type arguments matches every arity of the generic name. `List<_>` matches the arity-1 `List` only.

### 2.8 Type variables

`$` followed by an identifier is a type variable: `$T`, `$TRequest`. It matches any type and binds to it. Every `$T` in one effect stands for the same type. Section 5.7 says where a type variable may appear and how it binds.

### 2.9 Parameter lists

```text
System.Console.WriteLine(string)
System.Console.WriteLine()
System.String.Join(.., char, ..)
method(.., Contoso.Orders.Order, ..)
```

Parentheses after a name or a kind hold a parameter list. Parentheses mean nothing else in rule text. Each entry is a test on one parameter's type, or `..` for any run of parameters, including none. Section 6.4 has the matching rules.

### 2.10 Literals, keys and `|`

A test that takes a literal is written as a key token, then its value:

```text
prefix="I"
suffix="Async"
word="Manager"|"Helper"
capitalization=pascal_case
file="{name}.cs"
```

The key tokens are `prefix=`, `suffix=`, `word=`, `capitalization=`, `file=`, `version=` and `assembly=`. A key token is the key and `=` with nothing between them. The conventional form writes no space after `=` and none around `|`. Whether spaces there are accepted is in section 13.

`|` separates alternatives of one literal value: `prefix="Is"|"Has"|"Can"` holds when the name starts with any of the three. `|` joins values only. It never joins tests.

Words that take a condition are followed by it, with no `=`: `reference System.Console`, `on interface`, `returns bool`, `base System.Exception`.

The declarations `alias` and `selector` use a separate `=` token with spaces around it: `alias Mvc = Microsoft.AspNetCore.Mvc`.

Edge cases:

- An empty string literal, as in `prefix=""`, is an error.
- A literal value is a string, except for `capitalization=`, whose values are keywords (section 6.12).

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
| `//` | Comment to the end of the line |
| indentation | The lines under a line refine it (section 7) |
| `"…"` | A string |
| `` `…` `` | An inline C# template |
| ```` ``` ```` | A C# block |
| `.` | Separates name segments |
| `*`, `**` | Glob segments in a name; `*` and `?` in a file glob |
| `<…>` | Type arguments |
| `_` | Any one type argument |
| `$T` | A type variable |
| `(…)` | A parameter list, and nothing else |
| `..` | Any run of parameters |
| `,` | Separates type arguments, and parameters |
| `[…]` | An attribute test. After `add` in a fix, C# attribute text |
| `=` | In a key token, gives the key its value. In `alias` and `selector`, declares a name |
| `\|` | Separates alternatives of one literal |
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

selector EntryPoint = static class

rule MIN003 "Read environment variables at startup"
    forbid reference System.Environment.GetEnvironmentVariable
        outside EntryPoint
```

A file has an optional `namespace` line, then file-level lines and declarations in any order: `target`, `package`, `alias`, `assembly`, `prelude`, `selector` and `rule`.

Edge cases:

- The `namespace` line, when present, is the file's first line.
- Aliases and selectors may be used before the line that declares them.
- File-level lines and declarations start at indentation 0.

### 3.2 `namespace`

```text
namespace Contoso.Rules
```

The generated analyzer's namespace. The analyzer's class is named after the file, without its extension: `Minimal.nosfy` with `namespace Contoso` compiles to the class `Contoso.Minimal`.

Edge cases:

- Without a `namespace` line, the analyzer takes the analyzers project's root namespace. A file with neither is an error.
- The file name must be a C# identifier that isn't a C# keyword.
- The line may end in `version 1`. See section 13.

### 3.3 `target`

```text
target "net8.0"
```

The framework whose reference assemblies the preludes and examples compile against. It doesn't change the analyzer.

Edge cases:

- One of `netstandard2.0` (the default), `netstandard2.1`, `net472`, `net8.0`, `net9.0` and `net10.0`. Any other value is an error.
- At most one `target` line per file.

### 3.4 `package`

```text
package "Microsoft.EntityFrameworkCore" version="8.0.10"
```

A NuGet package that the preludes and examples compile against. It doesn't change the analyzer.

Edge cases:

- The version is one exact version. A range or a floating version is an error.
- Each package ID appears once per file, compared without case.
- A package that doesn't restore is reported at its line under NuGet's own ID, and the file's examples don't run.

### 3.5 `alias`

```text
alias Mvc = Microsoft.AspNetCore.Mvc
```

A short name for a namespace or type. It is always one line. An alias stands where a name goes: on its own, as the first segment of a longer name or glob, and in type arguments.

```text
alias Gen = System.Collections.Generic

forbid reference Gen.List<Gen.HashSet<_>>
```

Edge cases:

- The right side is a full name. Other aliases don't apply to it.
- An alias applies to rule text: conditions, fix action names such as `remove [X]`, and `provides` lines. It doesn't apply to C# text in examples, preludes, templates or the brackets after `add`.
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

- The string is the assembly name, compared without case. Aliases don't apply to it. Each assembly appears once.
- `provides N` covers the name N. `provides N.**` covers N and every name under it. Any other glob is an error.
- When several assemblies cover a name, the longest covering name decides, whatever the order of the lines. The same `provides` line twice is an error.
- In the analyzed assembly, each exact provided name used in a rule, and each `provides N` line, must be declared in its source. Each glob that only that assembly can match, and each `provides N.**` line, must match at least one declared namespace, type or member. A miss is reported by the generated analyzer as NOSFY020.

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

- Assembly names are unique within the file.
- A named prelude sees the named preludes declared before it. It doesn't see the unnamed ones. Unnamed preludes see every named prelude.
- A C# error in a prelude is reported at its place in the `.nosfy` file under its own `CS` ID.

### 3.8 `selector`

```text
selector EntryPoint = static class

selector Handler
    base MediatR.IRequestHandler<_, _>
    not abstract
```

A selector is a named symbol condition. The one-line form, `selector S = …`, holds a body that fits on one line: one test, an `or` chain, or a C# declaration header. The block form, `selector S` with indented lines, holds lines that all hold (AND). Either form may be followed by examples (section 10.3), indented under the selector line.

A selector is used by its name wherever a test goes (section 6.15). It tests the subject of the position where it is used.

Edge cases:

- A selector holds symbol conditions only. A clause word (`on`, `inside`, `outside`, `via`, `where`) or an occurrence word (`reference`, `conversion`) in a selector is an error. `inside` and `outside` in a selector suggest `declared in`.
- A selector that refers to itself, directly or through other selectors, is an error at the use that closes the loop.
- A use of an undeclared selector is an error.
- A selector name can't start a longer name. With `selector Controller = …`, `Controller.Foo` is an error.
- A selector or alias whose name is also a type in the global namespace, or the first segment of a namespace the examples reference, is reported.
- A `$T` in a selector: see section 13.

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
- The title is the diagnostic descriptor's title.
- A rule with cases has no effect, examples or fixes of its own outside the cases.
- A line out of order is reported on that line: metadata after the effect, an example after a fix, and so on.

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

A `case` is a block with its own metadata, one effect, examples and fixes. Several cases share one rule ID.

For each occurrence, the first case in file order whose effect matches it and whose occurrence kind is that occurrence's kind reports it, as in a C# `switch`. Cases of different occurrence kinds flag different occurrences, so each kind reports on its own. Where two kinds meet at one place, the rule reports once for each: `[Obsolete]` is both an attribute and a reference to `ObsoleteAttribute`.

Edge cases:

- A case may set `message`, which replaces the rule's message for that case. Which other metadata a case may set is in section 13.
- A case's examples are checked against that case's diagnostics only. A case's nonexample may hold an occurrence another case reports.
- A case's fixes apply to that case's diagnostics only.
- A case's type variables are its own.
- A rule with only one case is an error that suggests writing the effect directly under the rule.

### 3.11 Name resolution

A name in rule text resolves as follows:

1. A single identifier is a selector, an alias, or a C# type keyword (`bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `nint`, `nuint`, `long`, `ulong`, `short`, `ushort`, `object`, `string`, `void`). A C# type keyword stands for its `System` type.
2. A dotted name whose first segment is an alias stands for the alias's name followed by the rest.
3. Any other dotted name is a full name. It resolves like a C# `cref`: the longest prefix that names a type, then a member of that type. A name that names no type or member may name a namespace.
4. Inside `[…]`, the name may also resolve with `Attribute` appended to its last segment, and only types that derive from `System.Attribute` count.

The example runner checks each name without wildcards against the examples' compilation. A name that doesn't resolve is NOSFY011, unless an `assembly` provides it. Globs are not checked by the runner.

Edge cases:

- A method name without a parameter list matches every overload.
- How to name a type declared in the global namespace is in section 13.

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

- Each line appears at most once per rule, before the effect or the first case.
- Every rule is enabled by default. `.editorconfig` changes its severity as for any analyzer.

## 5. Effects

### 5.1 Shape

An effect is a verb, an occurrence, and clauses, one per line.

```text
forbid reference System.Console
    inside method
        not static
```

The occurrence may sit on the verb's line, as above. It then takes no indented lines of its own, and each line under the verb is a clause.

When the occurrence needs lines of its own, the verb stands alone and the occurrence is its first child, with its refining lines under it. The clauses follow as siblings of the occurrence:

```text
forbid
    reference System.Console.Write or System.Console.WriteLine
        not System.Console.Error
    inside method
```

An effect with no clauses is one line: `forbid reference System.Console`.

Edge cases:

- A verb with no occurrence is an error. For every reference, write `reference any`.
- A verb followed directly by a name, a selector or a kind, as in `forbid System.Console`, is an error that suggests `forbid reference System.Console`.
- Clauses combine with AND.
- In the verb-alone form, a line under the verb other than the first that isn't a clause is an error.

### 5.2 Verbs

| Verb | Reports |
| --- | --- |
| `forbid` | Each occurrence that matches the occurrence and all clauses |
| `require` | Each declaration that matches `on` and the other clauses and lacks the part |

```text
forbid modifier partial
    on type

require modifier sealed
    on class
        base MediatR.IRequestHandler<_, _>
```

Edge cases:

- `require` takes only a declaration part: `[A]`, `modifier K`, name facets, `file=` or `base`. `require reference` and `require conversion` are errors.
- `require` needs an `on` clause. Without one it is an error.
- `forbid base` is an error. `base` as an occurrence belongs to `require`.

### 5.3 Occurrences

The word after the verb names what the rule flags. A selector or a bare name never decides the occurrence kind.

| Written | Flags | Verbs |
| --- | --- | --- |
| `reference C` | Each reference to a symbol matching C | `forbid` |
| `conversion C1 to C2` | Each value whose type matches C1, used as a type matching C2 that doesn't match C1 | `forbid` |
| `[A]` | Each attribute A, or one deriving from A, on a declaration | `forbid`, `require` |
| `modifier K` | Each keyword K as a declaration spells it | `forbid`, `require` |
| `prefix=`, `suffix=`, `word=`, `capitalization=` | A declaration's name | `forbid`, `require` |
| `file="glob"` | The document a top-level type is declared in | `forbid`, `require` |
| `base C` | A declaration's base types | `require` |

#### 5.3.1 `reference`

```text
forbid reference System.DateTime.Now or System.DateTime.UtcNow
```

Flags each reference to a symbol that matches C. The conditions in C, and the lines under the occurrence line, test the referenced symbol.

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

Edge cases:

- A type name in C matches that type only, not its subtypes. Write `any X` to include them.
- A member name in C matches the member, its overrides and its implementations.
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

A conversion is any implicit or explicit conversion the compiler applies to a value whose type differs from its target type: an argument, an extension method's receiver, an assignment, a return, a cast, an initializer, a collection element. A `foreach` converts its collection to the type that declares the `GetEnumerator` it calls.

Edge cases:

- When the compiler stacks conversions on one value, the outermost counts. Its source is the value's own type.
- A user-defined conversion is also a reference to its operator.
- A conversion has no derived fix.
- What lines under a `conversion` occurrence line refine is in section 13.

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

- The `Attribute` suffix may be left out. When both `Flag` and `FlagAttribute` are attribute types, `[Flag]` is ambiguous, as in C#.
- The brackets hold one name or glob.

#### 5.3.4 `modifier K`

```text
forbid modifier partial
    on type
```

`forbid modifier K` flags each keyword K that a declaration spells. `require modifier K` reports each declaration that `on` matches and that doesn't spell K. K is any C# modifier keyword.

Edge cases:

- The occurrence reads the spelled keyword. A struct is sealed but doesn't spell `sealed`, so `forbid modifier sealed` doesn't flag it.
- `require modifier const` is an error: adding the keyword can't make a constant.

#### 5.3.5 Name facets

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

#### 5.3.6 `file=`

```text
require file="{name}.cs"
    on type
        not nested
```

Tests the documents a top-level type is declared in. `{name}` is the type's simple name without generic arity.

- `forbid file="G"` flags each declaration of the type in a document whose name matches G, on the type's name there.
- `require file="F"` holds when any declaration of the type is in a document named F, and otherwise reports the type's first declaration.

Edge cases:

- In `require`, F can't contain `*` or `?`, since `{expected}` is F with `{name}` filled in.
- An `on` whose declarations can't include a type is an error.
- Documents that Roslyn treats as generated, such as `*.g.cs`, are never reported.

#### 5.3.7 `base C`

```text
require base System.IDisposable
    on class
        suffix="Connection"
```

Reports each declaration that `on` matches and that has no base class or interface matching C, at any depth. `base` here has the meaning of the `base` test (section 6.5).

Several alternatives join with `or`, each with its own `base`:

```text
require base Contoso.IHandler<$T> or base Contoso.IHandler<$T, _>
    on class
        base Contoso.IValidator<$T>
```

Edge cases:

- `base` doesn't say whether C is a class or an interface. Add `class` or `interface` where it matters.
- A `base` occurrence has no derived fix.

#### 5.3.8 Which declarations can have a part

`forbid` with no `on` flags the part on any declaration that can have it. `require` tests only the declarations that can have it:

| Part | Declarations |
| --- | --- |
| `modifier K` | Where C# allows K and doesn't imply it: not a struct for `sealed`, not a static or abstract class, not an override for an access keyword, not a member the compiler generates |
| `[A]` | Where A's `AttributeUsage` allows it |
| Name facets | Names the author chooses (section 6.12.4) |
| `file=` | Top-level types |
| `base` | Classes, structs, records and interfaces, other than static classes |

An `on` whose kind tests, `base` tests and selectors show that no declaration can have the part is an error, as in `require modifier sealed` with `on namespace`.

#### 5.3.9 Where diagnostics are reported

| Occurrence | `forbid` | `require` |
| --- | --- | --- |
| `reference` | The name. For a use without a name, the place section 5.3.1 gives | |
| `conversion` | The converted value. For a cast, its operand. For an extension method's receiver, the method's name. | |
| `[A]` | The attribute | The declaration's identifier |
| `modifier K` | The keyword | The declaration's identifier |
| Name facets | The declaration's identifier | The declaration's identifier |
| `file=` | The type's identifier in that document | The identifier at the type's first declaration |
| `base` | | The base-list entry that bound a type variable, or else the identifier at the first declaration |

### 5.4 Clauses

Five clause words say where the occurrence is. Each clause is a line under the verb (or a sibling of the occurrence line). Its operand is a condition, written after the word, under it, or both.

| Clause | Holds when | Subject of the operand | Occurrences |
| --- | --- | --- | --- |
| `on D` | The owning declaration matches D | The owning declaration | Declaration parts |
| `inside D` | A declaration around the occurrence matches D | Each declaration around the occurrence, one at a time | All |
| `outside D` | No declaration around the occurrence matches D | Each declaration around the occurrence, one at a time | All |
| `via M`, `not via M` | The value is (or isn't) passed to a member matching M | The method, constructor, indexer or delegate | `reference`, `conversion` |
| `where C` | The occurrence passes C | The occurrence | `reference` (for `conversion`, see section 13) |

Clause words are the only words that switch the subject from the occurrence to its surroundings. Inside a clause's operand, the subject stays the one the table gives, except where a test such as `base`, `returns` or `declared in` switches to a related symbol (section 6).

#### 5.4.1 `on`

```text
forbid [Annotations.Audit]
    on method
        not [Annotations.Reviewed]
```

The owning declaration of the flagged part matches D. Above, `[Audit]` is flagged on methods that don't carry `[Reviewed]`.

Edge cases:

- `on` applies to declaration parts only. With `reference` or `conversion` it is an error: conditions on the referenced symbol go under the `reference` line, and the surroundings go under `inside` or `outside`.
- `require` needs `on`. `forbid` without `on` tests every declaration that can have the part.
- `on either` and `on except` take a block of alternatives or exclusions (section 7).

#### 5.4.2 `inside` and `outside`

```text
forbid reference System.Console
    inside method
        not static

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

`inside D` holds when at least one declaration around the occurrence matches D. All of D's lines must hold for that one declaration: `inside method` with `not static` under it means "inside a method that is not static".

`outside D` holds when no declaration around the occurrence matches D.

```text
forbid [Annotations.Audit]
    inside class
```

Above, `[Audit]` is flagged on a class, and on any member or nested type inside a class.

Edge cases:

- D may be a namespace name or glob. `inside Contoso.Api` holds in `Contoso.Api.Orders` too, since the namespace `Contoso.Api` contains it.
- `inside not …` is an error that suggests `outside …`. Every occurrence is inside some declaration that fails a test, so the form would hold almost everywhere.
- `outside A or B` holds when no declaration around the occurrence matches A or B.
- `inside expression` and `outside expression` are covered in section 5.6.
- `inside file=…` and `outside file=…` are in section 13.

#### 5.4.3 `via`

```text
forbid conversion any System.Linq.IQueryable to any System.Collections.IEnumerable
    not via System.Linq.Queryable.*
```

`via M` holds when the value is an argument of a method, constructor, indexer or delegate that matches M. An extension method's receiver is its first argument, so `db.Orders.ToList()` goes via `System.Linq.Enumerable.ToList`. `not via M` holds when `via M` doesn't.

Edge cases:

- A value that isn't an argument, as in an assignment, a return, a cast or a `foreach`, goes via nothing: `via M` doesn't hold and `not via M` does.
- `via` and `not via` apply to `reference` and `conversion` only. With a declaration part they are an error.
- What "the value" is for a reference that isn't a value is in section 13.

#### 5.4.4 `where`

```text
forbid reference System.Threading.Tasks.Task<_>.Result or System.Threading.Tasks.Task.Wait
    where custom InAsyncCode
```

A test on the occurrence itself. Its only test is `custom M`, where M takes a `Reference` (section 6.14).

Edge cases:

- `where` with a declaration part is an error.
- `where` with a `conversion` is in section 13.

### 5.5 Subjects at a glance

| Position | Subject |
| --- | --- |
| `reference C`, and the lines under the occurrence line | The referenced symbol |
| `conversion C1 to C2` | C1: the value's type. C2: the type it converts to |
| `on D` | The owning declaration |
| `inside D`, `outside D` | Each declaration around the occurrence |
| `via M` | The member the value is passed to |
| `where C` | The occurrence |
| A selector's body | The subject where the selector is used |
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

- `expression` is valid only as the operand of `inside` or `outside`, with a `reference` or `conversion` occurrence. Anywhere else it is an error.
- A lambda converted to a delegate is not an expression.

### 5.7 Type variables in effects

```text
rule MIN010 "Implement a validator on its request's handler"
    message "{declaration} validates {$T} but doesn't handle it"

    require base Contoso.IHandler<$T> or base Contoso.IHandler<$T, _>
        on class
            base Contoso.IValidator<$T>
```

A type variable binds in a `base` test under the `on` of a `require base` effect, where it is a whole type argument. The occurrence uses the binding.

- Each construction a `base` test matches is a binding. `class Handler : IValidator<Command>` binds `$T` to `Command`, and must then have a base `IHandler<Command>` or `IHandler<Command, _>`.
- A declaration with several bindings is checked once for each, and each binding that fails reports.
- Every `$T` in one effect is the same type. `base IConverter<$T, $T>` matches `IConverter<int, int>` only.
- `_` matches any type and binds nothing.
- A type parameter binds as itself, so `class Handler<TRequest> : IHandler<TRequest>, IValidator<TRequest>` satisfies MIN010.
- `{$T}` in the message or a fix title prints the bound type.

Edge cases:

- A variable that the occurrence uses and nothing binds is an error. Bind it, or write `_`.
- Type variables anywhere else are in section 13.

## 6. Conditions

A condition is made of tests, one per line (section 7). This section defines each test. A test holds or doesn't hold for its subject (section 5.5).

### 6.1 Symbol names

```text
Contoso.Orders.Order
System.DateTime.Now
```

A name without wildcards holds for the symbol it names, and nothing else.

Edge cases:

- A type name doesn't include its subtypes. `System.Exception` doesn't match `InvalidOperationException`. Use `any` or `base` (section 6.5).
- A namespace name holds for that namespace, not the namespaces under it. Use a glob, `Contoso.**`, or `declared in`.
- A method name without a parameter list holds for every overload.
- A generic name without type arguments holds at every arity.
- Under `reference`, a member name also holds for the member's overrides and implementations (section 5.3.1).

### 6.2 Globs

```text
Contoso.**.Infrastructure
**.Main
```

A glob holds for a symbol whose full name matches it (section 2.6).

Edge cases:

- Only namespaces, types and members have a full name. Parameters, locals, type parameters, local functions, lambdas and accessors never match a glob.
- A constructor's name is its type's name: `**.Order.Order`. An explicit interface implementation is named after the member it implements.
- A segment with type arguments, as in `IHandler<_, _>`, matches that arity only.
- A type doesn't match a glob through its base types.

### 6.3 Type arguments

```text
System.Collections.Generic.List<int>
Contoso.IHandler<any Contoso.Command, _>
Contoso.IHandler<System.Collections.Generic.List<_>>
```

A constructed name holds for that construction. Each type argument is a test on the corresponding type argument: a name holds for that type exactly, `any X` for X and its subtypes, `_` for any type, and `$T` for any type, binding it.

Edge cases:

- A type parameter is a type argument of its own. `IHandler<Command, _>` doesn't match `IHandler<TRequest, int>`.
- Nullable annotations don't count: `IHandler<string>` matches `IHandler<string?>`.
- A generic method's name takes type arguments the same way: `System.Linq.Enumerable.Cast<int>`.
- `Task<_>.Result` names the property on every construction of `Task<T>`.
- Whether a type argument may be an `or` chain or a C# header is in section 13.

### 6.4 Parameter lists

```text
System.Console.WriteLine(string)
System.Console.WriteLine()
System.String.Join(.., char, ..)
Newtonsoft.Json.JsonConvert.SerializeObject(.., Newtonsoft.Json.JsonSerializerSettings, ..)
method(.., Contoso.Orders.Order, ..)
```

A parameter list holds for a method, constructor, delegate or indexer whose parameters match it in order. Each entry other than `..` matches one parameter's type. `..` matches any run of parameters, including none. Without `..`, the list must match every parameter: `WriteLine(string)` is the overload with one `string` parameter, and `WriteLine()` the one with none.

Edge cases:

- A type name matches exactly, as a type argument does. `M(System.Array)` doesn't match `M(int[])`. Use `M(any System.Array)`.
- A C# type keyword stands for its `System` type.
- A parameter matches its type as declared or as constructed, so `IEnumerable<_>` matches both `Join(string, IEnumerable<string>)` and `Join<T>(string, IEnumerable<T>)`.
- An extension method's receiver is its first parameter.
- `(.., A, .., B, ..)` means A comes before B. For two types in either order, write two lines: `Name(.., A, ..)` and `Name(.., B, ..)`.
- A list may follow a name, a glob or a kind.
- `ref`, `out`, `in` and `params` in a list are in section 13.

### 6.5 `base` and `any`

```text
base System.Exception
base MediatR.IRequestHandler<_, _>
base abstract class
any System.Threading.Tasks.Task
any
```

`base X` holds when a base class or interface of the subject, at any depth, matches X. Each base type is tested on its own, so `base abstract class` holds for a class with an abstract base class. A type parameter's base types are its constraints.

`any X` holds when the subject matches X, or `base X` holds. It is X or anything that derives from or implements X. `any` alone holds for everything.

```text
selector DataAccess
    either
        any Microsoft.EntityFrameworkCore.DbContext
        any System.Data.IDbConnection
```

Edge cases:

- `base X` doesn't hold for X itself.
- An interface has no base class. `base System.Object` doesn't hold for an interface.
- `base X or Y` holds when `base X` holds or when Y holds. For either base, write `base X or base Y`.
- Lines under a `base` or `any` line are in section 13.

### 6.6 `declared in`

```text
selector Infrastructure = declared in Contoso.**.Infrastructure

selector Banned
    either
        BannedType
        declared in BannedType
```

`declared in X` holds when a declaration around the subject symbol, up to its namespaces, matches X. The symbol itself doesn't count. `declared in BannedType` holds for the members and nested types of a banned type.

Edge cases:

- `declared in` tests where a symbol is declared. `inside` tests where an occurrence is written. Inside a selector, `inside` is an error that suggests `declared in`.
- Lines under a `declared in` line are in section 13.

### 6.7 `returns`

```text
returns bool

returns either
    any System.Threading.Tasks.Task
    System.Threading.Tasks.ValueTask
    System.Threading.Tasks.ValueTask<_>
```

`returns X` holds when the type of the subject matches X: a method's return type, or the type of a property, field, parameter or local. `returns either` and `returns except` take a block, whose lines test the returned type. Lines under a `returns X` line are in section 13.

Edge cases:

- Constructors, destructors, events and types have no type to test, so `returns` doesn't hold for them.
- `returns System.Array` doesn't hold for `int[]`. Write `returns any System.Array`.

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

### 6.9 Accessibility

| Keyword | Holds for declared accessibility |
| --- | --- |
| `public` | `public` |
| `internal` | `internal`, `protected internal` |
| `protected` | `protected`, `protected internal`, `private protected` |
| `private` | `private`, `private protected` |

Each keyword tests one part of the declared accessibility, whether or not the declaration spells it: a member with no access keyword in a class is `private`. In a C# header (section 7.6) the keywords combine with AND, as in C#: `private protected` holds for exactly that accessibility, and `protected internal` for exactly that one.

### 6.10 Semantic modifiers and `modifier K`

A bare modifier word tests what the symbol is, whether or not its declaration spells the keyword:

| Keyword | Holds for |
| --- | --- |
| `static` | Static classes, members, constructors and local functions, and constants. Never a namespace |
| `const` | Constants and constant locals |
| `readonly` | Readonly fields, readonly structs and their members, readonly members of other structs, and properties without a setter (an init-only property has one) |
| `abstract` | What can't be instantiated or called directly: abstract classes and members, and interfaces |
| `sealed` | What can't be derived from or overridden: sealed classes, structs, enums, delegates and sealed overrides |
| `virtual` | Members declared virtual, and interface members with a body |
| `override` | Members that override an inherited member |
| `async` | Async methods, local functions and lambdas |
| `partial` | Types, methods and properties declared partial |

`modifier K` tests whether the declaration spells the keyword K. It is the one test that reads syntax.

```text
selector Unsealed
    class
    not sealed

selector SpellsSealed = modifier sealed
```

Edge cases:

- A struct is `sealed` but doesn't spell it: `sealed` holds and `modifier sealed` doesn't.
- `not abstract` excludes interfaces.
- A constant is `static`, so `not static` excludes constants.
- To test two spelled keywords, write two `modifier` tests on separate lines.

### 6.11 Attributes

```text
[Xunit.Fact]
[Annotations.Audit] method
```

`[A]` holds for a declaration that carries attribute A, or one deriving from A. Name resolution follows section 3.11, so the `Attribute` suffix may be left out.

Edge cases:

- As the occurrence of an effect, `[A]` flags the attribute itself (section 5.3.3). As a condition, it tests the declaration that carries it.
- In a C# header, attributes come first: `[Xunit.Fact] public method`.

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

The facets on one line form one test of the name. The prefix and suffix come off before the style is checked, so `prefix="I" capitalization=pascal_case` accepts `IRepository` and rejects `Item`.

As an occurrence, the facets test the name a declaration writes. As a condition, they test the subject's simple name.

Edge cases:

- A line has at most one of each facet. A second `prefix=` on the line is an error that suggests `|`.
- Whether facets on separate lines under one parent join into one name test is in section 13. Write the facets of one test on one line.
- `prefix=` and `suffix=` compare text as written, ordinally. `prefix="I"` alone holds for `Item`.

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
| `first_word_upper` | The `.editorconfig` style of that name. Its exact definition here is in section 13 |

An empty rest satisfies every style, so `prefix="T" capitalization=pascal_case` accepts `T`.

#### 6.12.3 `{expected}` for names

For `require` with name facets, `{expected}` is the name that would pass: the name's words, recased to the style, with the prefix and suffix added when missing.

| Name | Facets | `{expected}` |
| --- | --- | --- |
| `MAX_RETRIES` | `capitalization=pascal_case` | `MaxRetries` |
| `count` | `prefix="_" capitalization=camel_case` | `_count` |
| `Item` | `prefix="I"` | `IItem` |
| `Paid` | `prefix="Is"\|"Has" capitalization=pascal_case` | `IsPaid` |
| `Has_lines` | `prefix="Is"\|"Has" capitalization=pascal_case` | `HasLines` |

- A two-letter word in capitals stays so in `pascal_case` and `camel_case` when the name has small letters (`IOStream`), and not otherwise (`ORDER_ID` gives `OrderId`).
- A name holds a prefix when the prefix ends in a character that isn't a letter or digit, or a word of the name starts right after it. `Item` holds no prefix `"I"`. Likewise for a suffix.
- With alternatives, `{expected}` takes the alternative the name holds, or else the first.

#### 6.12.4 Which names are tested

As an occurrence, name facets test names the author chooses: namespaces (each segment of a dotted name), types, enum members, methods, properties, fields, events, parameters (lambdas' included), type parameters, local functions and locals. They skip:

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
file="{name}.cs"
```

As a condition, `file="G"` holds for a symbol with a declaration in a document whose file name, without directories, matches G.

Edge cases:

- `*` matches any run of characters and `?` one character (section 2.6).
- `{name}` is the symbol's simple name without generic arity. Any other placeholder is an error.
- A `/` or `\` in G is an error.
- Names compare ordinally, case included.
- A symbol from a referenced assembly has no document, so it never matches.
- As an occurrence, `file=` behaves as section 5.3.6 says.

### 6.14 `custom`

```text
selector Ledger = custom IsLedger
```

`custom M` calls a static method M on the generated analyzer class. The class is `partial`, so the analyzers project adds methods to it. The method's signature decides what it tests:

| Signature | Tests | Valid in |
| --- | --- | --- |
| `static bool M(ISymbol symbol)` | A symbol | Any condition |
| `static Func<ISymbol, bool> M(Compilation compilation)` | A symbol, with setup once per compilation | Any condition |
| `static bool M(Reference reference)` | An occurrence | `where` |
| `static Func<Reference, bool> M(Compilation compilation)` | An occurrence, with setup | `where` |

`Nosfy.Engine.Reference` has `Symbol`, `Syntax`, `SemanticModel`, `Operation`, `Site` (the declaration the reference is written in or attached to) and `CancellationToken`.

Edge cases:

- No method of that name, no overload with a valid signature, or several, are errors.
- A method that takes a `Reference` outside `where`, or one that takes a symbol inside `where`, is an error.
- A `custom` test runs after the other tests on its subject, whatever their order, so it sees only subjects they accept. Two `custom` tests keep their written order.
- In a `reference` effect, a `where custom` that no name narrows is a warning (NOSFY005): the analyzer then binds every name in the code. A name narrows it when the occurrence names a symbol, a glob with a name in it, or a selector or `or` chain made only of such names.

### 6.15 Selectors as conditions

```text
selector TestMethod = [Xunit.Fact] method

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

## 7. Logic

### 7.1 Lines and AND

Each line holds one test, or one of the forms in section 7.6 that share a line. The lines under a line refine it. What "refine" means depends only on the parent line:

| Parent | Children |
| --- | --- |
| A verb on its own | The occurrence, then clauses |
| A verb with its occurrence | Clauses |
| `either` | Alternatives: one holds |
| `except` | Exclusions: none holds |
| Any other line | Further tests ANDed with the parent, on the parent's subject |

```text
on property
    returns bool
```

Above, the declaration is a property and its type is `bool`.

Edge cases:

- Under a clause or occurrence line, the children test the clause's or occurrence's subject.
- Under `returns X`, `base X`, `any X`, `declared in X` and `not X`: see section 13.

### 7.2 `or`

```text
reference System.DateTime.Now or System.DateTime.UtcNow
on const field or const local
```

`A or B or C` holds when one of the tests holds. `or` joins single tests on one line. Each operand is one test or a C# header.

Edge cases:

- `or` can't span lines. For alternatives of several lines, use `either`.
- `not` can't be an operand of `or`. `A or not B` and `not A or B` are errors that suggest `either`, or a `not` line of its own.
- `base X or Y` holds when `base X` holds or when Y holds, since `base` takes one test. The same holds for `any`, `declared in` and `returns`.

### 7.3 `not`

```text
not static
not [Annotations.Reviewed]
not System.Console.Error
```

`not A` holds when A doesn't. `not` takes one test, on its own line.

Edge cases:

- `not` after `inside` is an error that suggests `outside` (section 5.4.2).
- `not via M` is a clause (section 5.4.3), not a negated test.
- For several excluded tests, use `except`.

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
    local
        not const
```

Above, the declaration is a parameter, or a local that isn't constant.

### 7.5 `except`

```text
on Awaitable
    except
        TestMethod
        **.Main
```

`except` holds when none of the lines under it holds. A line under an exclusion refines that exclusion (AND), so the exclusion applies only when both hold.

Edge cases:

- `except` has only the block form.
- Whether `inside except` is an error, as `inside not` is, is in section 13.

### 7.6 Keywords that take a block

A keyword that takes a condition, followed by `either` or `except` at the end of its line, takes the block below as that condition:

```text
returns either
    bool
    System.Nullable<bool>

on except
    nested
```

This works after `reference`, `on`, `inside`, `outside`, `via`, `not via`, `where`, `returns`, `base`, `any` and `declared in`. Whether `inside except` is allowed is in section 13.

### 7.7 What may share a line

Each line holds one test, except for three forms that each read as one item:

- **A C# declaration header**: attributes, accessibility, semantic modifiers and a kind, in C# order, with an optional parameter list: `[Xunit.Fact] method`, `private field`, `public static class`, `const local`, `method(.., Contoso.Orders.Order, ..)`. Its parts all hold (AND).
- **An `or` chain** of single tests: `System.DateTime.Now or System.DateTime.UtcNow`.
- **The facets of one name test**: `prefix="I" capitalization=pascal_case`.

A keyword and its operand also share a line: `returns bool`, `base abstract class`, `declared in Contoso.**`, `not static`, `on interface`.

Anything else is an error. `type not nested` is written as `type`, with `not nested` under it.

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
| `{member}` | The member or type the occurrence is written in | `reference`, `conversion` (declaration parts: section 13) |
| `{attribute}` | The flagged attribute's class | `forbid [A]` |
| `{modifier}` | The flagged keyword | `forbid modifier K` |
| `{file}` | The flagged document's file name | `forbid file=` |
| `{from}`, `{to}` | A conversion's source and target types | `conversion` |
| `{expected}` | What a `require` asks for: the name or file name that would pass, the keyword, the attribute, or the base type as written | `require` |
| `{name}` | The simple name of `{declaration}` or `{symbol}` | Where either is available |
| `{$T}` | The type `$T` is bound to | Effects that bind `$T` |

`{symbol}`, `{declaration}`, `{member}`, `{from}`, `{to}` and `{$T}` write a symbol in full, as the C# compiler's messages do: `Contoso.App.Checkout.Total(Contoso.Infra.Store)`. A parameter, local or type parameter is written by its name.

Edge cases:

- An unknown placeholder is an error.
- A placeholder used where the table gives it no value is an error. `{symbol}` in a `require` rule's message is one.
- Fix titles take the same placeholders as messages.
- `{member}` for declaration parts is in section 13.

## 9. Fixes

````text
fix "Seal {declaration}"
    example "an unsealed handler"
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
| `require modifier K` | Adds K |
| `forbid modifier K` | Removes K |
| `require` with name facets | Renames to `{expected}`, one code action per alternative |
| `forbid prefix=` | Renames to the name without the prefix |
| `forbid suffix=` | Renames to the name without the suffix |
| `require file=` | Renames the document to `{expected}` |

Any other effect has no derived fix, and a fix with no actions on it is an error.

Edge cases:

- An added modifier goes in the usual C# order: access, `static`, `extern`, `new`, `virtual`, `abstract`, `sealed`, `override`, `readonly`, `unsafe`, `required`, `volatile`, `async`, `ref`, `partial`. An added access keyword replaces the declaration's own.
- A removed modifier takes the space after it. The result may not compile, as when `abstract` comes off a member without a body.
- An added attribute goes after the declaration's other attributes, with its short name when the document's usings reach the type.
- A rename whose result isn't an identifier, is a keyword, or still matches a `forbid`, isn't offered.
- The document rename is offered only when the document declares no other top-level type.

### 9.2 Actions

| Action | Effect |
| --- | --- |
| `rename to "{name}Async"` | Renames the owning declaration across the solution. The string is the new name; `{name}` is the current one. |
| ``replace with `…` ``, or `replace with` and a C# block | Replaces the flagged reference or conversion with the C# |
| `add K` | Adds the modifier keyword K |
| `remove K` | Removes the modifier keyword K |
| `add [C#]` | Adds the attributes the brackets hold, as C# |
| `remove [A]` | Removes each attribute A, or one deriving from A |
| `custom M` | Calls `static Task<Document> M(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)` |

```text
fix "Use JsonSerializer.Serialize"
    replace with `global::System.Text.Json.JsonSerializer.Serialize($todo("Pass the value to serialize"))`

fix "Make {declaration} a controller"
    add [global::Microsoft.AspNetCore.Mvc.Route("api/[controller]")]
    custom AddControllerBase
```

The actions apply in order, as one code action. Each action sees the document as the actions before it left it. The fix is offered where every action is.

Edge cases:

- `rename to` applies to declaration parts only. `replace with` applies to `reference` and `conversion` only. Either one elsewhere is an error.
- A `rename to` string can't contain `$todo`.
- `replace with` replaces the code the reference writes: a call with its arguments, a member access with its receiver, a type name with what qualifies it. It isn't offered in a using directive or after `?.`.
- `add [C#]` holds what goes inside one pair of attribute brackets: one attribute, or several separated by commas. Aliases don't apply inside it.
- `add K` is offered where the declaration lacks K. `remove K` and `remove [A]` are offered where it has them.

### 9.3 Fix targets

```text
fix "Mark {member} as reviewed"
    add [global::Annotations.Reviewed] to member

fix "Make the type static"
    add static to type
```

For a declaration part, `add` and `remove` act on the owning declaration. For a `reference` rule, they act on a declaration around the reference:

| Suffix | Declaration |
| --- | --- |
| `to member`, `from member` (the default) | The member around the reference |
| `to type`, `from type` | The type around the reference |

Edge cases:

- `add` takes `to`, and `remove` takes `from`. The other pairing is an error.
- A target on a declaration-part rule is an error.

### 9.4 Templates and TODO markers

A template is the C# in `replace with`, as an inline template or a block. After placeholders are filled in and each `$todo` is written as its comment, it parses as a C# expression, or as a type where the reference is a type name in a type-only position.

| Text | Means |
| --- | --- |
| `{name}` | The flagged symbol's simple name |
| `{{`, `}}` | A literal brace |
| `$todo("note")` | A TODO comment marking a span left for a person |
| `$todo("note", code)` | The same, in front of `code` |

`$todo("note")` writes `/* TODO(<RuleId>): note */`. A comment of the form `TODO(<RuleId>): note` that names a rule of the file raises that rule on the comment, with the message `Left to finish: note`, so work a fix leaves stays visible until a person deletes the marker.

Edge cases:

- Any other `$` is C#, so `$"…"` needs no escape.
- Write type names in full, as `global::System.Text.Json.JsonSerializer`. The fix adds a using directive and writes the short form.
- In an interpolation hole, a `global::` name goes in parentheses, since C# reads the first `:` as a format: `$"{{(global::System.DateTime.UtcNow)}}"`.
- A C# syntax error in a template is reported under its own `CS` ID, at its place in the template.
- The placeholders a template and a `$todo` note accept, beyond `{name}`, are in section 13.

### 9.5 Fix-all and renames

- Fix-all applies a fix to every diagnostic it covers. It covers a fix when it covers every action.
- `rename to`, renames derived from name facets, and document renames use solution-wide rename. Fix-all leaves these out.
- A fix with one code action per alternative gives the first the equivalence key `<RuleId>.<case>.<fix>`, and the others that key with `/2`, `/3` and so on.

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
| `nonexample` | The rule reports nothing |

The description is optional. `file="path"` is the document's path, relative to the project, and defaults to `Example.cs`. Rules that test `file=` need it.

Edge cases:

- Each example compiles with the file's preludes and packages, against its target, and is checked against this rule (or case) only. Compiler errors fail the example. Diagnostics of other rules are ignored.
- An example also fails when the analyzer throws on its code.
- An `example` with no spans is in section 13.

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

Inside a fix, `example` and its block are followed by `becomes` and a block. The first block is checked as an example. The fix is applied to each diagnostic in it, one at a time, and the result must equal the `becomes` block, which must raise no diagnostic of the rule.

`example "description"` with no block reuses the rule's example with that description, from the same case, or from the rule when it has no cases.

```text
fix "Seal {declaration}"
    example "an unsealed handler"
    becomes ```
        public sealed class GetOrderHandler : MediatR.IRequestHandler<int, string> { }
        ```
```

Edge cases:

- A reuse whose description names no example in scope, or more than one, is an error.
- `becomes file="path"` is the path after the fix. It defaults to the first block's path. A fix that renames the document needs it.
- When the fix has one code action per alternative, the example applies the first.
- A fix has no nonexamples.
- A `becomes` block may have the compile errors that code left at TODO markers causes. Any other compile error fails it.

### 10.3 Selector examples

````text
selector Handler
    base MediatR.IRequestHandler<_, _>
    not abstract

    example "a concrete handler" ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

| Form | Passes when |
| --- | --- |
| `example` with `[\| \|]` spans | Of the symbols the example declares, the selector matches exactly the marked ones |
| `nonexample` | The selector matches no symbol the example declares |

Edge cases:

- A span covers a name. A span on a reference checks that the selector matches the symbol it refers to.
- The checked symbols are those declared in the example's source. Implicit ones, such as default constructors, aren't checked.
- A symbol declared in several places counts as marked when any of its names is marked.

### 10.4 When examples run

After the rule set builds, the example runner checks each file in stages, each only when the one before it passed:

1. The packages restore for the file's target.
2. The preludes compile.
3. Every name a selector or rule uses resolves (NOSFY011), unless an `assembly` provides it.
4. The examples run (NOSFY010).

The runner reports each problem at its place in the `.nosfy` file.

## 11. Grammar

The grammar uses W3C EBNF: `::=` defines, `?` `*` `+` mean optional, zero or more and one or more, `'x'` is a keyword or punctuation, and `|` separates alternatives. `NEWLINE`, `INDENT` and `DEDENT` come from the lexer (section 2.3). A `Block` is the lines under a line.

```ebnf
File            ::= NamespaceLine? FileItem* EOF
NamespaceLine   ::= 'namespace' DottedName ('version' INTEGER)? NEWLINE
FileItem        ::= TargetLine | PackageLine | Alias | Assembly | Prelude | Selector | Rule

TargetLine      ::= 'target' STRING NEWLINE
PackageLine     ::= 'package' STRING 'version=' STRING NEWLINE
Alias           ::= 'alias' IDENT '=' DottedName NEWLINE
Assembly        ::= 'assembly' STRING NEWLINE INDENT ProvidesLine+ DEDENT
ProvidesLine    ::= 'provides' DottedName ('.' '**')? NEWLINE
Prelude         ::= 'prelude' ('assembly=' STRING)? CODE_BLOCK NEWLINE

Selector        ::= 'selector' IDENT '=' Item NEWLINE (INDENT Example+ DEDENT)?
                  | 'selector' IDENT NEWLINE INDENT Line+ Example* DEDENT

Rule            ::= 'rule' RULE_ID STRING NEWLINE INDENT Meta* (Body | Case Case+) DEDENT
Case            ::= 'case' NEWLINE INDENT Meta* Body DEDENT
Body            ::= Effect Example* Fix*
Meta            ::= ( 'severity' ('error' | 'warning' | 'info' | 'hidden')
                    | 'message' STRING | 'category' STRING
                    | 'because' STRING | 'help' STRING ) NEWLINE

/* Effects */
Effect          ::= Verb Occurrence NEWLINE (INDENT Clause+ DEDENT)?
                  | Verb NEWLINE INDENT OccurrenceLine Clause* DEDENT
Verb            ::= 'forbid' | 'require'
Occurrence      ::= 'reference' Item
                  | 'conversion' Item 'to' Item
                  | Part
OccurrenceLine  ::= Occurrence NEWLINE Block?
                  | 'reference' Combinator NEWLINE Block
Part            ::= Attribute
                  | 'modifier' CS_MODIFIER
                  | Facet+
                  | 'file=' Literals
                  | 'base' Test ('or' 'base' Test)*
Clause          ::= ClauseWord Operand
ClauseWord      ::= 'on' | 'inside' | 'outside' | 'via' | 'not' 'via' | 'where'
Operand         ::= Item NEWLINE Block?
                  | Combinator NEWLINE Block

/* Conditions */
Block           ::= INDENT Line+ DEDENT
Line            ::= LineContent NEWLINE Block?
                  | Combinator NEWLINE Block
                  | Taker Combinator NEWLINE Block
LineContent     ::= Item | 'not' Test
Combinator      ::= 'either' | 'except'
Taker           ::= 'base' | 'any' | 'declared' 'in' | 'returns'
Item            ::= Test ('or' Test)*
Test            ::= Header
                  | NamePattern Params?
                  | Taker Test
                  | 'any'
                  | 'modifier' CS_MODIFIER
                  | Facet+
                  | 'file=' Literals
                  | 'custom' IDENT
                  | 'expression'
Header          ::= Attribute* (Accessibility | SemanticModifier)* Kind? Params?   /* at least one part */
Attribute       ::= '[' NamePattern ']'
Accessibility   ::= 'public' | 'internal' | 'protected' | 'private'
SemanticModifier::= 'static' | 'const' | 'readonly' | 'abstract' | 'sealed'
                  | 'virtual' | 'override' | 'async' | 'partial'
Kind            ::= 'namespace' | 'type' | 'class' | 'struct' | 'interface' | 'record'
                  | 'enum' | 'delegate' | 'member' | 'method' | 'constructor'
                  | 'property' | 'field' | 'event' | 'parameter' | 'type_parameter'
                  | 'local' | 'local_function' | 'nested'
Facet           ::= ('prefix=' | 'suffix=' | 'word=') Literals
                  | 'capitalization=' Style ('|' Style)*
Style           ::= 'pascal_case' | 'camel_case' | 'all_upper' | 'all_lower' | 'first_word_upper'
Literals        ::= STRING ('|' STRING)*

/* Names */
DottedName      ::= IDENT ('.' IDENT)*
NamePattern     ::= Segment ('.' Segment)*        /* a single IDENT is a selector, alias or C# type keyword */
Segment         ::= IDENT TypeArgs? | '*' | '**'
TypeArgs        ::= '<' TypeArg (',' TypeArg)* '>'
TypeArg         ::= '_' | TYPE_VARIABLE | Test
Params          ::= '(' (Param (',' Param)*)? ')'
Param           ::= '..' | Test

/* Fixes and examples */
Fix             ::= 'fix' STRING NEWLINE (INDENT Action* FixExample* DEDENT)?
Action          ::= ( 'rename' 'to' STRING
                    | 'replace' 'with' (INLINE_CSHARP | CODE_BLOCK)
                    | 'add' (CS_MODIFIER | CSHARP_ATTRIBUTES) ('to' Target)?
                    | 'remove' (CS_MODIFIER | Attribute) ('from' Target)?
                    | 'custom' IDENT ) NEWLINE
Target          ::= 'member' | 'type'
Example         ::= ('example' | 'nonexample') STRING? ('file=' STRING)? CODE_BLOCK NEWLINE
FixExample      ::= ( 'example' STRING? ('file=' STRING)? CODE_BLOCK
                    | 'example' STRING ) NEWLINE
                    'becomes' ('file=' STRING)? CODE_BLOCK NEWLINE
```

Tokens:

| Token | Form |
| --- | --- |
| `IDENT` | A letter or `_`, then letters, digits and `_`. `@` before a keyword makes it an identifier |
| `RULE_ID` | `[A-Z][A-Z0-9]*[0-9]` |
| `STRING` | `"…"` on one line, with `\"`, `\\`, `\n`, `\t` |
| `INTEGER` | Digits |
| `TYPE_VARIABLE` | `$` then an identifier |
| `INLINE_CSHARP` | `` ` `` C# text on one line `` ` `` |
| `CODE_BLOCK` | Three backticks, optional `csharp` or `cs`, the lines up to a line holding only three backticks |
| `CSHARP_ATTRIBUTES` | After `add`, `[` C# text `]`, with nested brackets, strings and parentheses balanced |
| `CS_MODIFIER` | A C# modifier keyword |
| Key tokens | `prefix=`, `suffix=`, `word=`, `capitalization=`, `file=`, `version=`, `assembly=`, with no space before `=`. Spaces after `=` are in section 13 |

The grammar accepts some text that later checks reject. Those checks are in section 12, among them: which clauses go with which occurrence, the order of a rule's lines, `inside not`, keywords in selectors, and placeholder use.

## 12. Diagnostics

Syntax errors are reported as NOSFY001. Errors found after parsing are reported as NOSFY003. Each diagnostic below is reported at the text it names and, where a correct form exists, its message shows it.

### 12.1 Layout and lexical

| Mistake | Diagnostic |
| --- | --- |
| A tab in indentation | Error: indent with spaces |
| A line shallower than the line before it that matches no open indentation | Error: the indentation matches no enclosing line |
| An unterminated string or code block | Error |
| A hyphenated keyword, as in `type-parameter` | Error that suggests `type_parameter` |
| An empty literal, as in `prefix=""` | Error |
| An unknown `capitalization=` value | Error that lists the five values |
| A lone `*` or `**` as a name | Error that suggests `any` |
| Empty type arguments, as in `IHandler<,>` | Error that suggests `IHandler<_, _>` |
| A partial wildcard segment, as in `Contoso.Order*` | Error |
| A `/` or `\` in a file glob | Error |

### 12.2 Lines and logic

| Mistake | Diagnostic |
| --- | --- |
| Two tests on a line that is not a header, an `or` chain or one name test, as in `type not nested` | Error: one test per line; put `not nested` on a line under `type` |
| `not` inside an `or` chain, as in `A or not B` | Error that suggests `either` or a `not` line of its own |
| `inside not X` | Error that suggests `outside X` |
| `either` or `except` with no lines under it | Error |
| A second facet of one kind on a line, as in `prefix="A" prefix="B"` | Error that suggests `prefix="A"\|"B"` |

### 12.3 Effects

| Mistake | Diagnostic |
| --- | --- |
| A verb with no occurrence | Error that suggests `reference any` |
| A verb followed by a name, selector or kind, as in `forbid System.Console` | Error that suggests `forbid reference System.Console` |
| `require reference` or `require conversion` | Error: `require` takes an attribute, modifier, name, file or base |
| `forbid base X` | Error: `base` as an occurrence belongs to `require` |
| `require` without `on` | Error |
| `on` with `reference` or `conversion` | Error that suggests a line under the occurrence, or `inside` |
| `via`, `not via` or `where` with a declaration part | Error |
| `where` with a test other than `custom` | Error |
| `expression` outside `inside` or `outside`, or with a declaration part | Error |
| A line under a verb that is not a clause, other than the occurrence in the verb-alone form | Error |
| An `on` whose declarations can't have the part, as in `require modifier sealed` with `on namespace` | Error |
| `require modifier const` | Error |
| `require word=` | Error that suggests `prefix=` or `suffix=` |
| `require file=` with `*` or `?` | Error |
| A type variable that the occurrence uses and nothing binds | Error that suggests binding it or writing `_` |

### 12.4 Selectors and names

| Mistake | Diagnostic |
| --- | --- |
| A clause word (`on`, `inside`, `outside`, `via`, `where`) in a selector | Error. `inside` and `outside` suggest `declared in` |
| `reference` or `conversion` in a selector or a condition | Error |
| A selector that refers to itself | Error at the use that closes the loop |
| An undeclared selector or alias | Error |
| A name declared twice as an alias or selector | Error |
| A selector name used as the start of a longer name, as in `Controller.Foo` | Error |
| A selector or alias whose name is also a type in the global namespace, or the first segment of a namespace the examples reference | Reported by the compiler |
| A name that doesn't resolve in the examples and that no `assembly` provides | NOSFY011 |

### 12.5 Messages, fixes and examples

| Mistake | Diagnostic |
| --- | --- |
| An unknown placeholder | Error |
| A placeholder with no value for the rule's occurrence | Error |
| A single `{` or `}` in a message or template | Error that suggests `{{` or `}}` |
| A fix with no actions on an effect with no derived fix | Error |
| `rename to` on a `reference` or `conversion` rule | Error that suggests `replace with` |
| `replace with` on a declaration-part rule | Error that suggests `rename to` |
| `to member`, `to type`, `from member` or `from type` on a declaration-part rule | Error |
| `add … from …` or `remove … to …` | Error |
| `example "description"` that names no example in scope, or several | Error |
| A rule's lines out of order | Error on the misplaced line |
| A `custom` with no method, no valid signature, or several | Error |
| A `custom` taking a `Reference` outside `where`, or a symbol inside `where` | Error |
| A `where custom` in a `reference` effect that no name narrows | Warning NOSFY005 |
| A failing example | NOSFY010, from the example runner |

## 13. Unresolved

These questions are open in this version of the language. The rest of the specification does not answer them.

1. **`version` on the namespace line.** `namespace Contoso version 1` is accepted. What it does, and whether it stays, is not decided.
2. **Type variables outside `require base`.** Whether `$T` may appear in `forbid`, in a selector, in clauses other than `on`, inside `or`, `either`, `except` or `not`, in a test other than `base`, or nested inside another type argument.
3. **Lines under subject-switching tests.** Whether lines under `returns X`, `base X`, `any X` and `declared in X` test the related symbol (the returned type, the base type, the container) or the original subject is not decided. A block after `returns either` or `returns except` tests the returned type. Nor is the meaning of lines under a `not X` line decided: either the child is part of what `not` negates, or `not X` and the child both hold.
4. **Lines under a `conversion` or declaration-part occurrence.** In the verb-alone form, lines under a `reference` line test the referenced symbol. Whether lines under a `conversion` line refine C1, C2 or neither, and whether lines under `[A]`, `modifier K`, name facets, `file=` or `base` are allowed and what they test, is not decided.
5. **`or` between declaration parts.** `require base A or base B` is defined. Whether other parts join the same way, as in `require [A] or [B]` or `forbid modifier public or modifier internal`, is not.
6. **Case metadata.** A case may set `message`. Whether it may set `severity`, `category`, `because` or `help`, which belong to the rule's descriptor, is not decided.
7. **Overrides outside `reference`.** Under `reference`, a member name matches its overrides and implementations. Whether it does so in `via`, in selectors used elsewhere, and in other positions.
8. **Types in the global namespace.** A single identifier is a selector, an alias or a C# type keyword. How a rule names a type declared in the global namespace, such as `Program`, is not decided.
9. **Examples without spans.** What an `example` with no `[| |]` spans checks: that the rule reports somewhere, or that it is an error.
10. **Example descriptions.** Whether descriptions must be unique within a rule or case when no fix reuses them, and whether a reused example may be one with a `file=`.
11. **`inside file=` and `outside file=`.** Whether a document counts as a place around an occurrence, so that `outside file="*Tests.cs"` tests the document the occurrence is written in.
12. **`via` on non-values.** What "the value" is for a reference that is not an expression with a value, such as a type name or a method group.
13. **`where` with `conversion`.** Whether `where custom M` applies to conversions, and what M takes.
14. **Capitalization details.** The exact definition of `first_word_upper`, and whether a word separator other than `_` can be chosen, as `.editorconfig`'s `word_separator` allows.
15. **Spaces in literals.** Whether a space is accepted after the `=` of a key, as in `prefix= "I"`, and around `|`, as in `"Is" | "Has"`.
16. **Block comments.** Whether `/* … */` remains a comment form beside `//`.
17. **Backticks in inline templates.** How an inline template writes a backtick, other than by switching to a C# block.
18. **Template placeholders.** Which placeholders a `replace with` template and a `$todo` note accept besides `{name}`, and whether `{expected}` has a value in the title of a fix derived from `forbid prefix=` or `forbid suffix=`.
19. **`require file=` with alternatives.** Whether `require file="A"|"B"` is allowed, and what `{expected}` is then.
20. **Type argument forms.** Whether a type argument may be an `or` chain or a C# header, as in `List<int or long>` or `IHandler<sealed class>`.
21. **Parameter modifiers.** Whether a parameter list can test `ref`, `out`, `in` and `params`.
22. **Clause order and repetition.** Whether clauses have a fixed order, and whether one clause word may appear twice in an effect.
23. **`{member}` for declaration parts.** Whether `{member}` has a value for a declaration part, and what it is.
24. **`inside except`.** `inside except` followed by X and Y holds inside any declaration that is neither X nor Y, which is almost everywhere, as with `inside not`. Whether it is an error that suggests `outside either` is not decided.
25. **Facets on separate lines.** Whether name facets on separate lines under one parent, as `prefix="I"` with `capitalization=pascal_case` on the next line, join into one name test (so the prefix comes off before the style is checked) or stay two tests.
26. **Where `declared in` may appear.** This specification lets `declared in` stand wherever a test goes. Whether it is limited to selectors is not decided.
