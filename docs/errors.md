# Errors

The compiler reports problems in a `.nosfy` file as build diagnostics, at their place in the file. After the rule set builds, the example runner reports failed examples and names that don't resolve.

## Diagnostic IDs

| ID | Severity | Reported by | Means |
|---|---|---|---|
| NOSFY001 | Error | Compiler | Syntax error, lexical errors included |
| NOSFY002 | Error | Compiler | A feature the grammar accepts but the compiler doesn't support yet |
| NOSFY003 | Error | Compiler | Invalid rule definition: a check made after parsing failed |
| NOSFY004 | Error | Compiler | The compiler threw. This is a bug in Nosfy |
| NOSFY005 | Warning | Compiler | A `custom` condition that no name narrows. See [Narrowing](custom.md#narrowing) |
| NOSFY010 | Error | Example runner | An example or nonexample failed its check, or its code made the analyzer throw |
| NOSFY011 | Error | Example runner | A name that doesn't resolve in the examples' compilation |
| NOSFY012 | Error | Example runner | A [`package`](files.md#packages) restore that failed without a NuGet error, for example because `dotnet` couldn't start |
| NOSFY013 | Error | Example runner | The analyzer assembly didn't load, most often because it references a newer Roslyn than the runner's. See [A newer Roslyn](integration.md#a-newer-roslyn) |
| NOSFY020 | Error | The generated analyzer | A name that an [`assembly`](files.md#assemblies) item says the analyzed project provides, and that its source doesn't declare. Also a glob or `provides N.**` line that matches nothing its source declares |
| `NU....` | Error | Example runner | A [`package`](files.md#packages) that doesn't restore, under NuGet's own ID |
| `CS....` | Error | Both | A C# error in a fix template (compiler), or in a prelude, example or `becomes` block (runner), under its own ID |

The IDs are stable. The compiler generates no analyzer for a file with errors. Other `.nosfy` files in the project still compile.

These features are NOSFY002 today:

| Feature | Docs |
|---|---|
| `assembly` condition | [Symbols](conditions.md#symbols) |
| Type arguments other than `_` before a name's last part (`Task<int>.Result`), after `attribute`, and in patterns with wildcards | [Type arguments](conditions.md#type-arguments) |
| Type variables (`$T`) outside a `require implements` or `require derives`, in a selector, in `in` or `to`, inside `or`, `either`, `not` or `neither`, in a condition other than `implements` or `derives`, and inside another type argument (`IHandler<List<$T>>`) | [Type variables](rules.md#type-variables) |
| `remove statement` fix action | [Actions](fixes.md#actions) |
| `todo` fix action | [Actions](fixes.md#actions) |
| `on symbol` for a rule that flags references | [Targets](fixes.md#targets) |

## How the compiler treats mistakes

The parser and binder are built to run on every edit in an editor, so each point below holds for any text, including a file halfway through being typed.

- **Never fails.** Any text produces a result and diagnostics. The compiler throws no exception, and every diagnostic's span lies inside the file.
- **Always a tree.** The parser returns a syntax tree for every file. A missing or broken part is kept as a missing token (empty, at the place it was expected) or an error node, so the parts around it still have a tree.
- **Errors don't block each other.** Lexical errors don't stop parsing, and syntax errors don't stop binding. The binder skips error nodes and missing tokens without reporting them again. Only generating the analyzer needs a file without errors.
- **Recovery by line.** A line that doesn't parse costs that line and the lines indented under it. The rule, selector, case or list holding it keeps its other lines. A broken header line (`rule`, `selector`, `prelude`) costs its whole item only when the item can't be named.
- **One error per mistake.** A line reports at most one syntax error, and a line with a syntax error reports no NOSFY003. A character the lexer can't read is reported by the lexer alone, and the parser treats its line as already reported.
- **Positions.** A missing token is reported as a zero-length span just after the token before it, where an editor puts the caret. An unexpected token is reported on that token.
- **Messages** say what was expected and what was found: `Expected a condition, found the end of the line`.

### Order

The grammar accepts a rule's or selector's lines in any order, so that a misplaced line still parses. The binder then reports the order as a syntax error (NOSFY001), on the misplaced line:

- `Settings come before the effect` (or `before the cases`)
- `Examples come after the effect`
- `Fixes come after the effect and its examples`
- `A rule's examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block` (`A case's` in a case)
- `A fix's actions come before its examples`
- `A selector's conditions come before its examples`
- `An 'alias' must come before other items`

An `effect` block's lines have an order of their own: `forbid`, `require` or `restrict`, then `in` or `to`, then `when`, each at most once. A line out of order, or a second one, is a syntax error on its keyword: `'in' comes before 'when'`, `An effect has one 'when'; put all of its conditions on its line or the lines under it`. A clause keyword in the middle of a line, or outside an `effect` block, is reported as `'in' goes on a line of its own in an 'effect' block, after the 'forbid', 'require' or 'restrict'`.

### `using`

`using` was removed from the language, and [`alias`](files.md#aliases) shortens names in its place. The compiler reports each `using` line with the alias to write, as in `There is no 'using'; write names in full, or shorten them with 'alias', as in 'alias Mvc Microsoft.AspNetCore.Mvc'`. An `=` in an `alias` is an error that shows the line without it.

### `at`

`at` was removed from the language. On an attribute, modifier, name or file occurrence, the effect's other conditions already test the declaration it is on. The compiler reports each `at`, with `Leave out 'at': an effect's conditions on an attribute, modifier, name or file already test the declaration it's on`, and reads the line as if it weren't there.

## Example runner output

The runner prints its problems in MSBuild's error format, so the IDE's error list shows them at their place in the `.nosfy` file:

```text
<path>(<line>,<column>): error <ID>: <message>
```

A failed example's message starts with the rule's ID and the example's label, and says what the check expected and what it found.

See [When examples run](examples.md#when-examples-run).
