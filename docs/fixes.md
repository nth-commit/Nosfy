# Fixes

A `fix` becomes a code fix in the IDE's light bulb. A rule can have several, after its examples. Each holds the actions it applies and examples of what it writes.

````text
alias Mvc = Microsoft.AspNetCore.Mvc

rule ARCH003 "[ApiController] belongs on controllers only"
    forbid attribute any(Mvc.ApiController)
        not inside Controller

    example "on a plain class" ```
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

    fix "Make {declaration} a controller"
        add `[global::Microsoft.AspNetCore.Mvc.Route("api/[controller]")]`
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

A fix without actions is derived from the effect:

| Effect | Fix |
|---|---|
| `require attribute A` | Add `[A]` |
| `forbid attribute A` | Remove the attribute |
| `require modifier K` | Add `K` |
| `require access A` | Write `A` in place of the declaration's access keywords, or add it where it has none |
| `forbid modifier K` | Remove `K` |
| `require` with name tests | Rename to `{expected}`. One code action per alternative when a facet has several |
| `forbid name_prefix="P"` | Rename without the prefix |
| `forbid name_suffix="S"` | Rename without the suffix |
| `require file "F"` | Rename the document to `{expected}` |
| `forbid nameof X` | Write the string in place of the `nameof`: `nameof(Card)` becomes `"Card"` |

Other effects have no derived fix and need actions: `forbid reference`, `forbid conversion`, `require base`, `forbid file`, and `forbid name_case` or `forbid name_word`.

- `require modifier K` adds `K` in the usual order of C# modifiers: access, `static`, `extern`, `new`, `virtual`, `abstract`, `sealed`, `override`, `readonly`, `unsafe`, `required`, `volatile`, `async`, `ref`, `partial`. `require access A` replaces the declaration's access keywords, so `internal` becomes `public`; `private_protected` writes `private protected`.
- `forbid modifier K` removes the keyword and the space after it. The result may not compile, as when `abstract` comes off a member without a body.
- `require attribute A` adds `[A]` after the declaration's other attributes, on a line of its own when the declaration starts its line. It writes the short name when the document's usings reach the type, and the full name otherwise, without `Attribute` either way. It adds no using.
- `forbid name_prefix="P"` and `forbid name_suffix="S"` rename to the name without the prefix and suffix it holds. `{expected}` in the fix's title is that name. When the result still matches, or isn't an identifier, the fix isn't offered.
- A rename whose new name isn't an identifier, or is a keyword, isn't offered.
- The document rename is offered only when the document declares no other top-level type.

## Actions

| Action | Does |
|---|---|
| `substitute "N"` | On a rule that flags declarations, renames the declaration across the solution |
| ``substitute `C#` `` | On a rule that flags references, replaces the reference with the template |
| ``add `[A]` `` | Adds the attributes the brackets hold |
| `remove attribute=A` | Removes each `A`, and with `any(A)` each attribute derived from it |
| `add modifier=K` | Adds the modifier keyword `K` |
| `remove modifier=K` | Removes the modifier keyword `K` |
| `add access=A` | Writes `A` in place of the declaration's access keywords |
| `remove access=A` | Removes the access keywords of `A` |
| `custom Name` | Calls a C# method in the analyzers project. See [Custom fixes](custom.md#custom-fixes) |

A fix's actions apply in order, as one code action. Each action gets the diagnostic moved past the code the actions before it changed. The fix is offered where every action is.

### substitute

`substitute` replaces what the rule flags, so what it does depends on the effect. A rule that flags references or `nameof` replaces code. A rule that flags declarations by their names, files or base types renames.

On a rule that flags references, `substitute` replaces the code the reference writes: a call with its arguments, a member access with its receiver, and a type name with what qualifies it. On a rule that flags `nameof`, it replaces the whole `nameof`. It isn't offered in a using directive or after `?.`. The template is C# between backticks, or a code block on the lines under it:

````text
fix "Use JsonSerializer.Serialize"
    substitute `global::System.Text.Json.JsonSerializer.Serialize($todo("Pass the value to serialize"))`

fix "Use Trace"
    substitute ```
        global::System.Diagnostics.Trace.TraceInformation($todo("Pass the message"))
        ```
````

After placeholders are filled in and each `$todo` is written as its comment, the template parses as a C# expression, or as a type when the reference is a type name where only a type can go.

On a rule that flags declarations by their names, files or base types, `substitute` renames the declaration across the solution. The template is the new name, with `{name}` the current one, and can't have a `$todo`, `{symbol}` or `{member}`:

```text
fix "Add Async to {declaration}"
    substitute "{name}Async"
```

On a rule that flags attributes or modifiers, `substitute` is an error. On a rule that flags conversions it is not supported yet (NOSFY002); write the change in C#, as a `custom` fix.

### add

```text
add `[global::System.Serializable]`
add `[global::System.Diagnostics.DebuggerNonUserCode, global::System.Diagnostics.DebuggerStepThrough]`
add `[global::System.Diagnostics.DebuggerNonUserCode]` to type
```

`add` takes a code template, as `substitute` does: C# between backticks, or a code block on the lines under it. The template holds one pair of attribute brackets with one attribute, or several separated by commas, as C# writes them. It takes the template's placeholders and `$todo`. A second pair of brackets is an error; put every attribute in one pair. A string after `add` is an error that asks for backticks. The fix puts the attributes in brackets of their own, after the declaration's other attributes, on a line of its own when the declaration starts its line.

### remove attribute=A, add modifier=K, add access=A

- `remove attribute=A` removes each `A` on the declaration, and the brackets left empty. `remove attribute=any(A)` also removes the attributes deriving from `A`. As in C#, the name may leave out the `Attribute` suffix. It is offered where the declaration has an attribute written with `A`'s simple name.
- `add modifier=K` adds `K` in the usual order of C# modifiers. It is offered where the declaration lacks `K`.
- `add access=A` replaces the declaration's access keywords with `A`, as `add access=private_protected` writes `private protected`. It is offered where the declaration's access differs.
- `remove modifier=K` and `remove access=A` remove the keywords and the space after each, where the declaration has them.
- The values are written as in a filter, so a fix action reads like the test it undoes. `add static`, the form of earlier versions, is an error that suggests `add modifier=static`.

### Where add and remove act

``add `[A]` ``, `remove attribute=A`, `add modifier=` and `remove modifier=`, with `access=` as well, change the flagged declaration. For a rule that flags references, conversions or `nameof`, they change a declaration around the occurrence, named after the action:

| After `add` | After `remove` | Declaration |
|---|---|---|
| `to member` (the default) | `from member` (the default) | The member containing the occurrence |
| `to type` | `from type` | The type containing the occurrence |

On a rule that flags a part of a declaration, a place is an error: leave it out to change the flagged declaration. `remove … to type` is an error that suggests `from type`.

## Templates

A template is C# between backticks or in a code block, as in `substitute` and `add`. Placeholders go in braces, as in messages:

| Text | Means |
|---|---|
| `{name}` | The flagged symbol's simple name |
| `{symbol}` | The referenced symbol, as a message prints it |
| `{member}` | The member the occurrence is written in, as a message prints it |
| `{{`, `}}` | A literal brace |
| `$todo("note")` | A comment that marks a span left for a person |
| `$todo("note", code)` | The same, in front of `code` |

- Any other `$` is C#, so `$"..."` needs no escape.
- An unknown placeholder, or a brace on its own, is an error.
- Parentheses nest, so a `$todo`'s code may contain calls.
- Inline code ends at the next backtick, so a template with a backtick goes in a code block.
- A new name in quotes writes a quote as `\"`.
- Write type names in full (`global::System.Text.Json...`). The fix adds a using directive and writes the short form.
- In an interpolation hole, C# reads the first `:` as the start of a format, so a `global::` name there goes in parentheses: `$"{{(global::System.DateTime.UtcNow)}}"`. Without them it is an error.
- A C# syntax error in a template is reported under its own `CS` ID, at its place in the template.

## TODO markers

`$todo("note")` writes the comment `/* TODO(<RuleId>): note */`, and `$todo("note", code)` writes it in front of `code`. The note may use `{name}`, `{symbol}` and `{member}`, and `{{` and `}}` for braces.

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
