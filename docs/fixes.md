# Fixes

A `fix` becomes a code fix in the IDE's light bulb. A rule can have several, after its examples. Each holds the actions it applies and examples of what it writes.

````text
rule ARCH003 "[ApiController] belongs on controllers only"
    effect
        restrict attribute ApiController
        to Controller

    example ```
        using Microsoft.AspNetCore.Mvc;

        [[|ApiController|]]
        public class OrderService { }
        ```

    fix "Remove [ApiController]"
        example 1
        becomes ```
            using Microsoft.AspNetCore.Mvc;

            public class OrderService { }
            ```

    fix "Make {symbol} a controller"
        add attribute "global::Microsoft.AspNetCore.Mvc.Route(\"api/[controller]\")"
        custom AddControllerBase

        example 1
        becomes ```
            using Microsoft.AspNetCore.Mvc;

            [ApiController]
            [Route("api/[controller]")]
            public class OrderService : ControllerBase { }
            ```
````

- The string is the code action's title. It takes the [message placeholders](rules.md#message-placeholders).
- A fix's actions come before its examples. A fix with no actions is [derived](#derived-fixes) from the effect.
- A fix's examples show what it writes. See [Fix examples](examples.md#fix-examples).
- In a rule with cases, a fix belongs to its case, and applies to that case's diagnostics only.

## Derived fixes

A fix without actions is derived from the effect (`restrict` counts as `forbid`):

| Effect | Fix |
|---|---|
| `require attribute A` | Add `[A]` |
| `forbid attribute A` | Remove the attribute |
| `require modifier M` | Add `M` |
| `forbid modifier M` | Remove `M` |
| `require` with name tests | Rename to `{expected}`. One code action per alternative when a set has several |
| `forbid prefix P` | Rename without the prefix |
| `forbid suffix S` | Rename without the suffix |
| `require file F` | Rename the document to `{expected}` |

Other effects have no derived fix and need actions.

- `require modifier M` adds `M` in the usual order of C# modifiers: access, `static`, `extern`, `new`, `virtual`, `abstract`, `sealed`, `override`, `readonly`, `unsafe`, `required`, `volatile`, `async`, `ref`, `partial`. An access keyword replaces the declaration's own: `internal` becomes `public`.
- `forbid modifier M` removes the keyword and the space after it. The result may not compile, as when `abstract` comes off a member without a body.
- `require attribute A` adds `[A]` after the declaration's other attributes, on a line of its own when the declaration starts its line. It writes the short name when the document's usings reach the type, and the full name otherwise, without `Attribute` either way. It adds no using.
- `forbid prefix P` and `forbid suffix S` rename to the name without the prefix and suffix it holds. `{expected}` in the fix's title is that name. When the result still matches, or isn't an identifier, the fix isn't offered.
- A rename whose new name isn't an identifier, or is a keyword, isn't offered.
- The document rename is offered only when the document declares no other top-level type.

## Actions

| Action | Does |
|---|---|
| `substitute T` | Replaces the flagged reference with the template, or renames the flagged declaration |
| `add attribute T` | Adds the attributes the template writes |
| `remove attribute A` | Removes each `A`, or attribute derived from it |
| `add M` | Adds the modifier keyword `M` |
| `remove M` | Removes the modifier keyword `M` |
| `custom Name` | Calls a C# method in the analyzers project. See [Custom fixes](custom.md#custom-fixes) |
| `remove statement` | Removes the statement holding the reference. Not supported yet (NOSFY002) |
| `todo "note"` | Writes a TODO comment above the target. Not supported yet (NOSFY002) |

A fix's actions apply in order, as one code action. Each action gets the diagnostic moved past the code the actions before it changed. The fix is offered where every action is.

### substitute

On a rule that flags references, `substitute` replaces the code the reference writes: a call with its arguments, a member access with its receiver, and a type name with what qualifies it. It isn't offered in a using directive or after `?.`.

```text
fix "Use JsonSerializer.Serialize"
    substitute "global::System.Text.Json.JsonSerializer.Serialize($todo(\"Pass the value to serialize\"))"
```

After placeholders are filled in and each `$todo` is written as its comment, the template parses as a C# expression, or as a type when the reference is a type name where only a type can go.

On a rule that flags declarations by what they lack or by their names, `substitute` renames the declaration across the solution. The template is the new name, with `{name}` the current one, and can't have a `$todo`:

```text
fix "Add Async to {symbol}"
    substitute "{name}Async"
```

On `forbid attribute` and `forbid modifier`, which flag an attribute or keyword, `substitute` is an error.

### add attribute

```text
add attribute "global::System.Serializable"
add attribute "global::System.Diagnostics.DebuggerNonUserCode, global::System.Diagnostics.DebuggerStepThrough"
add attribute "global::System.Diagnostics.DebuggerNonUserCode" on site type
```

The template writes what goes inside one pair of attribute brackets: one attribute, or several separated by commas. It may write that pair of brackets around all of it; any other square bracket outside parentheses is an error. The fix puts the attributes in brackets of their own, after the declaration's other attributes, on a line of its own when the declaration starts its line.

### remove attribute, add, remove

- `remove attribute A` removes each `A`, or attribute derived from it, on the declaration, and the brackets left empty. It is offered where the declaration has an attribute written with `A`'s simple name.
- `add M` adds `M` in the usual order of C# modifiers. An access keyword replaces the declaration's own. It is offered where the declaration lacks `M`.
- `remove M` removes `M` and the space after it, where the declaration has it.

### Targets

`add attribute`, `remove attribute`, `add M` and `remove M` change the flagged declaration. For a rule that flags references, they change a declaration around the reference, chosen with `on`:

| Target | Declaration |
|---|---|
| `on site` (the default) | The member containing the reference |
| `on site type` | The type containing the reference |
| `on symbol` | The referenced symbol. Not supported yet for rules that flag references (NOSFY002) |

## Templates

A template is a string or a code block of C#, with placeholders in braces, as in messages:

| Text | Means |
|---|---|
| `{name}` | The flagged symbol's simple name |
| `{{`, `}}` | A literal brace |
| `$todo("note")` | A comment that marks a span left for a person |
| `$todo("note", code)` | The same, in front of `code` |

- Any other `$` is C#, so `$"..."` needs no escape.
- An unknown placeholder, or a brace on its own, is an error.
- Parentheses nest, so a `$todo`'s code may contain calls.
- Inside a string template, write a note's quotes as `\"`.
- Write type names in full (`global::System.Text.Json...`). The fix adds a using directive and writes the short form.
- In an interpolation hole, C# reads the first `:` as the start of a format, so a `global::` name there goes in parentheses: `$"{{(global::System.DateTime.UtcNow)}}"`. Without them it is an error.
- A C# syntax error in a template is reported under its own `CS` ID, at its place in the template.

## TODO markers

`$todo("note")` writes the comment `/* TODO(<RuleId>): note */`, and `$todo("note", code)` writes it in front of `code`. The note may use `{name}`, `{target}` and `{site}`, and `{{` and `}}` for braces.

- IDE task lists (Visual Studio, Rider) pick these comments up.
- A comment of the form `TODO(<RuleId>): note` that names one of the rule set's rules raises that rule on the whole comment, with the message `Left to finish: note`. It doesn't matter whether a fix or a person wrote it, or whether it is a line or block comment. It takes the rule's ID and severity, so the rule isn't satisfied while work its fix left remains. Deleting the marker clears it, so fix-all turns a migration into a worklist. No fix is offered on a marker. In a rule with cases, markers use the rule's ID.
- A code action that writes markers shows the warning `Leaves N TODO markers to finish` in its preview, and puts the caret on the code after the first.

## Fix-all and renames

- Fix-all applies a fix to every diagnostic it covers, through Roslyn's batch fixer. It covers a fix when it covers every action.
- A rename by `substitute`, the renames derived from name tests, and the document rename use solution-wide rename. Fix-all leaves these out.
- Two fixes in one body are told apart by their order. A fix with one code action per alternative gives the first the equivalence key `<RuleId>.<case>.<fix>`, and the others that key with `/2`, `/3` and so on.
- Each diagnostic carries its case's number and the placeholders' values in its properties, so the code fix offers the reporting case's fixes and fills in their titles.

## Where the code fix lives

The generated `CodeFixProvider` is nested in the analyzer class, in the rule set's assembly. The analyzer never touches it, so the compiler loads the analyzer without the Workspaces assembly.
