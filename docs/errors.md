# Errors

The compiler reports problems in a `.nosfy` file as build diagnostics, at their place in the file. After the rule set builds, the example runner reports failed examples and names that don't resolve.

## Diagnostic IDs

| ID | Severity | Reported by | Means |
|---|---|---|---|
| NOSFY001 | Error | Compiler | Syntax error, lexical errors included |
| NOSFY002 | Error | Compiler | A feature the grammar accepts but the compiler doesn't support yet |
| NOSFY003 | Error | Compiler | Invalid rule definition: a check made after parsing failed |
| NOSFY004 | Error | Compiler | The compiler threw. This is a bug in Nosfy |
| NOSFY005 | Warning | Compiler | A `custom=` filter in a reference rule that no name narrows. A custom method is narrowed by the names on the reference's line and by the filters ANDed with it. See [Narrowing](custom.md#narrowing) |
| NOSFY007 | Warning | Compiler | A selector whose only filter is an `is=` of types, as `selector DataAccess = is=any(System.Data.IDbConnection)`. A [typeset](conditions.md#typesets) names a set of types; the message shows the one to declare |
| NOSFY010 | Error | Example runner | An example or nonexample failed its check, or its code made the analyzer throw |
| NOSFY011 | Error | Example runner | A name that doesn't resolve in the examples' compilation, such as a name without type arguments that only generic types have, a parameter list that no overload of its name matches, or a selector or typeset with the name of a type or namespace there |
| NOSFY012 | Error | Example runner | A [`package`](files.md#packages) restore that failed without a NuGet error, for example because `dotnet` couldn't start |
| NOSFY014 | Warning | Example runner | A type name without type arguments that has generic types of the same name, as `System.Threading.Tasks.Task` has `Task<T>`. It doesn't warn when the rule also names one of them, when the name is in `any()`, `base()` or `base=` and they derive from it, or in a parameter list, which holds exact types |
| NOSFY013 | Error | Example runner | The analyzer assembly didn't load, most often because it references a newer Roslyn than the runner's. See [A newer Roslyn](integration.md#a-newer-roslyn) |
| NOSFY020 | Error | The generated analyzer | A name that an [`assembly`](files.md#assemblies) item says the analyzed project provides, and that its source doesn't declare. Also a glob or `provides N.**` line that matches nothing its source declares, and a parameter list that no overload declared there matches |
| `NU....` | Error | Example runner | A [`package`](files.md#packages) that doesn't restore, under NuGet's own ID |
| `CS....` | Error | Both | A C# error in a fix template (compiler), or in a prelude, example or `becomes` block (runner), under its own ID |

The IDs are stable. The compiler generates no analyzer for a file with errors. Other `.nosfy` files in the project still compile.

These features are NOSFY002 today:

| Feature | Docs |
|---|---|
| Type arguments other than `_` before a name's last part (`Task<int>.Result`), on an attribute type, and in patterns with wildcards | [Type arguments](conditions.md#type-arguments) |
| `declared_in()`, and a pattern with wildcards, in a type argument or a parameter list | [Symbol tests](conditions.md#symbol-tests) |
| Type variables (`$T`) outside a `base=` filter that tests the declaration of a `require base=`, and outside the `type=`, `return=` and `base=` filters of a typeset's scan: in a `forbid`, in a `require` of another part, in a selector or a typeset's list form, in another filter, under `not` or `or`, and inside another type argument (`IHandler<List<$T>>`) | [Type variables](rules.md#type-variables) |
| `forbid base=` | [require](rules.md#require) |
| `forbid access=` | [require](rules.md#require) |
| `substitute` in a rule that flags conversions | [Conversions](rules.md#conversions) |
| A scan of locals, local functions or type parameters, as `on local` under `typeset Entity = $T` | [Scans](conditions.md#scans) |

Each NOSFY002 message says what to write instead where there is a way, as in `'forbid base=' is not supported by this version of the rules compiler; to flag where a type is used as a base, write 'forbid reference' with the type, or filter 'where base=' under 'on'`.

## How the compiler treats mistakes

The parser and binder are built to run on every edit in an editor, so each point below holds for any text, including a file halfway through being typed.

- **Never fails.** Any text produces a result and diagnostics. The compiler throws no exception, and every diagnostic's span lies inside the file.
- **Always a tree.** The parser returns a syntax tree for every file. A missing or broken part is kept as a missing token (empty, at the place it was expected) or an error node, so the parts around it still have a tree.
- **Errors don't block each other.** Lexical errors don't stop parsing, and syntax errors don't stop binding. The binder skips error nodes and missing tokens without reporting them again. Only generating the analyzer needs a file without errors.
- **Recovery by line.** A line that doesn't parse costs that line and the lines indented under it. The rule, selector, case or list holding it keeps its other lines. A broken header line (`rule`, `selector`, `typeset`, `prelude`) costs its whole item only when the item can't be named.
- **One error per mistake.** A line reports at most one syntax error, and a line with a syntax error reports no NOSFY003. A character the lexer can't read is reported by the lexer alone, and the parser treats its line as already reported.
- **Positions.** A missing token is reported as a zero-length span just after the token before it, where an editor puts the caret. An unexpected token is reported on that token.
- **Messages** say what was expected and what was found: `Expected a filter, such as 'is=class' or 'modifier=static', found ','`. Where the line is a common mistake, the message adds what to write, as in `Expected the end of the line, found identifier 'returns'; 'on' takes a kind or a name; filters go after 'where', on a line of their own indented under it`.

### Order

The grammar accepts a rule's or selector's lines in any order, so that a misplaced line still parses. The binder then reports the order as a syntax error (NOSFY001), on the misplaced line:

- `Settings come before the effect` (or `before the cases`)
- `Examples come after the effect`
- `Fixes come after the effect and its examples`
- `A rule's examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block` (`A case's` in a case)
- `A fix's actions come before its examples`
- `A selector's filters come before its examples`

After a line that didn't parse, the lines below it in the same rule or case get no order errors, since the broken line may have been meant as any of them.

An effect's occurrence goes on the verb's line. A verb alone on its line is `A 'forbid' needs what it forbids on its line, as in 'forbid reference System.Console'`, and a second occurrence under the verb is `An effect has one occurrence, on the verb's line; for several checks under one ID, use 'case' blocks`. A clause word in the middle of a line is reported as `'inside' is a clause, so it goes on a line of its own, indented under the verb`.

### Old forms

Two old forms get messages that point to the new form, since they are the likeliest slips:

- An attribute in brackets, as in `forbid [Xunit.Fact]`: `For an attribute, write 'attribute=Xunit.Fact'`.
- A bare word after `where` that isn't a selector's name, as in `where class`: `A filter is 'key=value', or a selector's name; for a kind, write 'is=class'`. A name that no selector has, as in `where Handler`, gets `No selector is named 'Handler', …`.

Other old forms, such as `outside`, `either`, `except`, `returns` and `declared in`, get the parser's usual errors.

### `using`

`using` was removed from the language, and [`alias`](files.md#aliases) shortens names in its place. The compiler reports each `using` line with the alias to write, as in `There is no 'using'; write names in full, or shorten them with 'alias', as in 'alias Mvc = Microsoft.AspNetCore.Mvc'`.

## Example runner output

The runner prints its problems in MSBuild's error format, so the IDE's error list shows them at their place in the `.nosfy` file:

```text
<path>(<line>,<column>): error <ID>: <message>
```

A failed example's message starts with the rule's ID and the example's description, and says what the check expected and what it found.

See [When examples run](examples.md#when-examples-run).
