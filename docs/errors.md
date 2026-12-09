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
| Type arguments other than `_` before a name's last part (`Task<int>.Result`), on an attribute type in brackets, and in patterns with wildcards | [Type arguments](conditions.md#type-arguments) |
| Type variables (`$T`) outside a `base` test at the top of a `require base`'s `on`: in a `forbid`, in a `require` of another part, in a selector, in `inside` or `outside`, inside `or`, `either`, `not` or `except`, under another line, in a test other than `base`, and inside another type argument (`IHandler<List<$T>>`) | [Type variables](rules.md#type-variables) |
| `forbid base` | [require](rules.md#require) |
| `replace with` in a rule that flags conversions | [Conversions](rules.md#conversions) |

Each NOSFY002 message says what to write instead where there is a way, as in `'forbid base' is not supported by this version of the rules compiler; to flag where a type is used as a base, write 'forbid reference' with the type, or test 'base' under 'on'`.

## How the compiler treats mistakes

The parser and binder are built to run on every edit in an editor, so each point below holds for any text, including a file halfway through being typed.

- **Never fails.** Any text produces a result and diagnostics. The compiler throws no exception, and every diagnostic's span lies inside the file.
- **Always a tree.** The parser returns a syntax tree for every file. A missing or broken part is kept as a missing token (empty, at the place it was expected) or an error node, so the parts around it still have a tree.
- **Errors don't block each other.** Lexical errors don't stop parsing, and syntax errors don't stop binding. The binder skips error nodes and missing tokens without reporting them again. Only generating the analyzer needs a file without errors.
- **Recovery by line.** A line that doesn't parse costs that line and the lines indented under it. The rule, selector, case or list holding it keeps its other lines. A broken header line (`rule`, `selector`, `prelude`) costs its whole item only when the item can't be named.
- **One error per mistake.** A line reports at most one syntax error, and a line with a syntax error reports no NOSFY003. A character the lexer can't read is reported by the lexer alone, and the parser treats its line as already reported.
- **Positions.** A missing token is reported as a zero-length span just after the token before it, where an editor puts the caret. An unexpected token is reported on that token.
- **Messages** say what was expected and what was found: `Expected a test, such as a name, a kind or a modifier, found the end of the line`. Where the line is a common mistake, the message adds what to write, as in `Expected the end of the line, found 'not'; each test goes on a line of its own, so put it on the line under, indented, where it refines the line above, as in 'type' over 'not nested'`.

### Order

The grammar accepts a rule's or selector's lines in any order, so that a misplaced line still parses. The binder then reports the order as a syntax error (NOSFY001), on the misplaced line:

- `Settings come before the effect` (or `before the cases`)
- `Examples come after the effect`
- `Fixes come after the effect and its examples`
- `A rule's examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block` (`A case's` in a case)
- `A fix's actions come before its examples`
- `A selector's tests come before its examples`

After a line that didn't parse, the lines below it in the same rule or case get no order errors, since the broken line may have been meant as any of them.

An effect's lines have an order of their own: the occurrence first, then the clauses. An occurrence after a clause is `The occurrence comes first under 'forbid', before the clauses`. When the occurrence is on the verb's line, a second one under it is `The occurrence is on the 'forbid' line, so the lines under it are clauses: 'on', 'inside', 'outside', 'via' or 'where'; to give the occurrence lines of its own, put 'forbid' alone on its line and the occurrence under it`. A clause word in the middle of a line is reported as `'inside' is a clause, so it goes on a line of its own, indented under the verb`.

### Removed forms

The compiler reports a form the language no longer has with the form that replaced it, in the error at that place:

| Written | Reported as |
|---|---|
| `effect` block | `… found identifier 'effect'; there is no 'effect' block: write 'forbid' or 'require', then the occurrence and its clauses, as in 'forbid reference System.Console' with 'inside method' under it` |
| `forbid System.Console` | `… found identifier 'System'; to report where a symbol is used, write 'reference' before it, as in 'forbid reference System.Console'` |
| `restrict X` | `… 'restrict X to P' is gone: write 'forbid reference X' with 'outside P' under it` |
| `when D` | `… 'when' is now 'on', which tests the declaration that owns the part, as in 'require modifier sealed' with 'on class' under it` |
| `in D` as a clause | `… write 'inside X' for where an occurrence is written, or 'declared in X' for the declarations around a symbol` |
| `to P` as a clause | `… 'to' only follows a conversion's types, as in 'conversion A to B'; for where an occurrence may be, write 'outside P'` |
| `derives X`, `implements X` | `'derives' is not a test; write 'base X', which holds when a base class or interface, at any depth, matches X` |
| `is X` | `'is' is not a test; write 'any X' for X and the types deriving from or implementing it, or 'base X' for those types alone` |
| `neither`, `typeparam`, `localfunction` alone on a line | `'neither' is not a test; 'neither' is now 'except'`, `… write 'type_parameter'`, `… write 'local_function'` |
| `attribute A` | `… write an attribute in brackets, as in '[System.Obsolete]'` |
| `prefix "I"`, `file "G"` | `Expected '=', found string "I"; write 'prefix=' and the value, with nothing between, as in 'prefix="Async"'` |
| `case pascal` in a name test | `… write 'capitalization=pascal_case', or another style` |
| `parameters (…)` | `… write the parameter list after the name or kind, as in 'WriteLine(string)', or 'method(.., Order, ..)' for a parameter anywhere` |
| `{site}` in a message | `'{site}' is now '{member}', the member or type the occurrence is written in` |
| `{target}` in a message | `'{target}' is gone from messages; write what the target is: {symbol} for a reference's symbol, {attribute}, {modifier} or {file} for a part, {to} for a conversion's type, or {expected} for what a 'require' asks for` |
| `substitute "…"` | `` … write 'rename to "…"' for a declaration's name, or 'replace with `…`' for a reference's code `` |
| `todo "…"` | `… write '$todo("note")' inside a template` |
| `remove statement` | `… 'remove statement' is gone; write the change with 'replace with', or as a 'custom' fix` |
| `forbid A as B` | `… write a conversion as 'conversion X to Y'` |
| `assembly X` as a test | `… the 'assembly' test is gone; test the namespace instead, as in 'Contoso.Orders.**'` |
| `add [A] on site` | `… write 'to member' or 'to type'` (`'from member' or 'from type'` after `remove`) |
| `add [A] [B]` | `Write the attributes in one pair of brackets, separated by commas, as in 'add [System.Obsolete, System.Serializable]'` |

### `using`

`using` was removed from the language, and [`alias`](files.md#aliases) shortens names in its place. The compiler reports each `using` line with the alias to write, as in `There is no 'using'; write names in full, or shorten them with 'alias', as in 'alias Mvc = Microsoft.AspNetCore.Mvc'`.

## Example runner output

The runner prints its problems in MSBuild's error format, so the IDE's error list shows them at their place in the `.nosfy` file:

```text
<path>(<line>,<column>): error <ID>: <message>
```

A failed example's message starts with the rule's ID and the example's description, and says what the check expected and what it found.

See [When examples run](examples.md#when-examples-run).
