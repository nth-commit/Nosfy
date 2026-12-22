# Examples

Examples are C# that a rule must or must not report. They run as tests every time the rule set builds, and a failing example fails the build.

````text
rule MIN001 "Read the time through TimeProvider"
    forbid reference System.DateTime.Now|System.DateTime.UtcNow

    example ```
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

## Rule examples

```text
example ["description"] [file="path"] <code block>
nonexample ["description"] [file="path"] <code block>
```

| Kind | Passes when |
|---|---|
| `example` with `[| |]` spans | The rule reports exactly the marked spans |
| `example` without spans | The rule reports at least once |
| `nonexample` | The rule reports nothing |

- Removing every span from an example changes what it checks: it then passes when the rule reports anywhere in its code. To see an example fail, as when checking that a rule catches a mistake, change its code or move a span.
- The description is shown when the example fails. A [fix example](#fix-examples) can refer to an example by it.
- `file="path"` is the example document's path, relative to the project. It defaults to `Example.cs`. Rules that test [files](names-and-files.md#files) need it.
- Examples come after the effect and before the fixes.
- Each example compiles with the file's [preludes](files.md#preludes), against the reference assemblies of its [target](files.md#target), and is checked against this rule only. Diagnostics from other rules and from the compiler are ignored, except compiler errors, which fail the example.
- An example also fails when the analyzer throws on its code.
- In a rule with cases, a case's examples are checked against that case's diagnostics only.

## Fix examples

An example inside a [fix](fixes.md) shows what the fix writes:

````text
fix "Seal {declaration}"
    example ```
        public class [|GetOrderHandler|] : MediatR.IRequestHandler<int, string> { }
        ```
    becomes ```
        public sealed class GetOrderHandler : MediatR.IRequestHandler<int, string> { }
        ```
````

```text
example ["description"] [file="path"] <code block>
becomes [file="path"] <code block>

example N
becomes [file="path"] <code block>
```

- The first block is checked as an `example` is.
- The fix is applied to every diagnostic of the rule (in a case, of the case) in the first block, one at a time. The result must equal the `becomes` block, and the `becomes` block must produce no diagnostic of the rule.
- `example N` takes as its first block, with its path, the Nth `example` of the rule (in a case, of the case). It counts from 1 and skips nonexamples. That example is checked once, as an example. When it fails, the fix's example isn't run.
- `becomes file="path"` is the document's path once the fix has run. It defaults to the first block's path. The fixed document's path must equal it, so a fix that renames the document needs it.
- When the fix has one code action per alternative, the example applies the first.
- Only an example inside a fix has a `becomes` block. A fix has no nonexamples.
- Two fixes that resolve the same code differently each repeat its first block, or each refer to it with `example N`.

A `becomes` block may have the compile errors that code left to a person causes, at the rule's [TODO markers](fixes.md#todo-markers): errors in the code after a marker, and a call's complaints about its arguments when a marker is among them (no argument for a required parameter, no overload or constructor that takes that many, a wrong argument type, type arguments it can't infer). Any other error, such as a misspelled name in the template, fails the example. The markers in a `becomes` block don't count as raising the rule. An example may mark a marker with `[| |]` to show that it raises the rule.

## Selector examples

A [selector](conditions.md#selectors)'s examples check which declarations it matches. They come after the selector's filters and compile like rule examples. A selector written with `=` keeps its filters on that line and its examples indented under it.

| Kind | Passes when |
|---|---|
| `example` with `[| |]` spans | Of the declared symbols, the selector matches exactly the marked ones. A span on a reference checks that the selector matches the symbol it refers to |
| `example` without spans | The selector matches at least one declared symbol |
| `nonexample` | The selector matches no declared symbol |

- Each span covers a name. The selector must match the symbol that name declares or references.
- The checked symbols are those declared in the example's source: namespaces (each part of a dotted name declares one), types, members, enum members, parameters, type parameters, locals and local functions. Implicit ones, such as default constructors or a positional record's properties, aren't checked.
- A symbol declared in several places, such as a partial type, counts as marked when any of its names is marked.
- Unmarked references are not checked.
- The runner takes the selector from the built analyzer, so it tests the generated code.

## Typeset examples

A [typeset](conditions.md#typesets)'s examples work as a selector's, over types only: the types marked with `[| |]` are members, and no other type declared in the example is.

````text
typeset Entity = Contoso.Orders.Order|Contoso.Orders.Line

    example ```
        namespace Contoso.Orders { public class Invoice { } }

        public class Uses { Contoso.Orders.[|Order|] o; Contoso.Orders.[|Line|] l; }
        ```
````

- Only type declarations count. Members, namespaces, parameters and type parameters aren't checked, so a typeset never "also matches" one.
- A span on a reference checks the type it refers to, as for a selector.
- A marked name that isn't a type's fails the example: `A typeset holds types; mark only type declarations`.
- A [scan](conditions.md#scans)'s members may come from referenced assemblies, and a named prelude (`prelude assembly="Shop.Data"`) is one. A span on a reference to a type it declares, as `Shop.Data.[|Customer|] c;`, checks that type as a member from a referenced assembly. Types that preludes declare aren't checked otherwise.

## When examples run

After a rule set builds, `build/Nosfy.targets` runs `Nosfy.ExampleRunner` over every `.nosfy` file in the project. Each file is checked in stages, and each stage runs only when the one before it passed:

1. The [packages](files.md#packages) restore for the file's `target`. A package that doesn't is reported at its line under NuGet's own `NU` ID.
2. The preludes compile against the reference assemblies of the file's `target` and [frameworks](files.md#frameworks), and the packages' assemblies. Their C# errors are reported at their place in the `.nosfy` file, under their own `CS` IDs.
3. Every name a selector, typeset or rule mentions resolves in that compilation. A name that doesn't is NOSFY011, unless an [`assembly`](files.md#assemblies) provides it. The runner resolves names with the engine's own resolver, so it matches what the analyzer does.
4. The examples run. A rule's examples run only once the rule's own names resolve. An example that uses provided names nothing declares, or whose compilation lacks a provided type its rules test, compiles a second time, with [stubs](#stubs-for-provided-names) for them. A selector's or typeset's examples, and those of every selector, typeset and rule that uses it, run only once its names resolve. A failing example is NOSFY010, at the code its check is about: a missed mark, an unexpected report or a declaration matched wrongly, or at the example's line when there is none.

The runner prints problems in MSBuild's error format, at their exact place in the `.nosfy` file. That includes C# errors in preludes, examples and fix templates, which keep their own `CS` IDs. The runner runs only on files the compiler accepted.

The language server runs one file's examples the same way on request, from an editor's Run command, without a build: it builds the file's analyzer in memory. See [Language server](architecture.md#language-server).

Set `RunRuleExamples=false` to skip the runner. The runner reruns only when a `.nosfy` file or the rule set's assembly changes. It restores a file's packages only when their target or list changed since the last restore.

## Stubs for provided names

An example may use a name that an [`assembly`](files.md#assemblies) provides and that neither the preludes nor the example declare. The runner writes a stub for it, compiles the stubs as an assembly of that name, and compiles the example again with it. A name that no `assembly` provides stays a C# error.

The runner finds every stub in one walk over the example's first compilation, so an example compiles at most twice. C# reports nothing about a member of a type it couldn't find, so the walk tracks which expressions have a stub's type:

- A name in a type's place is a class. It is an interface after the first entry of a base list, in a struct's or interface's base list, or first in a class's when it reads as `IName`. A name in `[ ]` is an attribute class, with a constructor for its arguments and a property for each named one. `new X(…)` adds a constructor.
- `x.M(…)` on a stub adds a method, with a parameter for each argument's type, and `x.P` a property. A member reached through the type's name is static. A call with no receiver, in a class whose base class is a stub, adds a method to the base. An `override` adds a virtual method to override.
- A member's type comes from where its value goes: a declared local, an assignment, a `return` (T of an async method's `Task<T>`), a condition, or the parameter a call takes there. When the call's overloads take different types there, the stub takes one overload's, so the call binds to it: first those that take as many arguments as the call passes, then one whose parameter's name ends the argument's, as `options` ends `ExternalHttpOptions`, then the first declared. A type another use of the member shows replaces it. When the code uses a member after it, as `.Total`, the type is the one stub that has that member, or the one provided type the rules name it under, as `Contoso.Orders.Order.Total`. A call whose value is dropped returns `void`.
- A member whose type nothing shows is `dynamic`, which ends a chain of member accesses: members after it compile with no symbol. A target without `Microsoft.CSharp`, as `netstandard2.0`, gets `object`, and a member after it is a C# error.
- A dotted name whose first part already names a namespace is under that namespace, as C# binds it: inside `namespace Contoso.Orders.Reports`, `Contoso.Audit.Log` is the root's `Contoso.Audit.Log`. A first part that names nothing is looked up as C# would once it exists: in each enclosing namespace, then at the root, then under each using.
- A dotted name in code, as `Contoso.Orders.Repo.Shared.Delete()`, is a type up to the longest part that is already a stub, or that the rules name, or name a member of that the code uses after it. Otherwise it is a type up to its last part before the member. A dotted name used as a value, as `Contoso.Orders.Clock.Now` passed to a call, ends in a member, since a type is no value.
- A dotted name that nothing provides, as `Contoso.Shipping.Crate` beside `provides Contoso.Shipping.Parcel`, gets the longest namespace before its last part that provided names are in. C# then reports `Crate` missing from `Contoso.Shipping`, where it would report `Contoso` missing.

The provided types the rules test by their names, the attributes they name and the types a `base=` names, get stubs in every example whose compilation lacks them, whether or not its code names them. A case whose type the compilation lacks reports nothing, as in a project without the library, so without the stub an example of `require attribute Contoso.Audit.Audited` that leaves the attribute out would expect a report that never comes. A generic type gets the fewest type parameters its name allows: one for `require base Contoso.IHandler<$T, ..>`.

A fix runs where the provided names of both its blocks have stubs, so a template may name what only the `becomes` block uses.

A stub is a guess. A rule that depends on a type's exact shape, as `is=struct`, `base` or a property's type, needs a prelude, whose declarations come first. An assembly that a named prelude declares gets no stubs. A name in an example that no rule mentions is not checked in the real project.
