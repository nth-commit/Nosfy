# Rules

```text
rule MIN002 "Write output through a logger"
    severity error
    message "{member} uses {symbol}; write through ILogger instead"

    forbid reference System.Console

    example ```
        public class Greeter
        {
            public void Greet() => System.[|Console|].WriteLine("hello");
        }
        ```
```

A rule is an ID, a title, settings, one effect, then its [examples](examples.md) and [fixes](fixes.md), in that order. A rule with [cases](#cases) has two or more cases in place of the effect.

- The ID has the form `[A-Z][A-Z0-9]*[0-9]` (`MIN002`, `ARCH10`) and is unique within the rule set. It is the diagnostic ID.
- The title is the descriptor's title.

## Settings

Settings come before the effect, each at most once.

| Setting | Meaning | Default |
|---|---|---|
| `severity error \| warning \| info \| hidden` | Default severity | `warning` |
| `message "..."` | Message format, with placeholders | The title |
| `category "..."` | Descriptor category | The analyzer's full class name, as `Contoso.Minimal` |
| `because "..."` | Long description (`DiagnosticDescriptor.Description`) | None |
| `help "..."` | Help link URI | None |

Every rule is enabled by default. `.editorconfig` changes its severity like any other analyzer's. See [Integration](integration.md#standard-analyzer-tooling).

### Message placeholders

| Placeholder | Value |
|---|---|
| `{rule}` | The rule's ID |
| `{symbol}` | References: the referenced symbol |
| `{declaration}` | Attributes, modifiers, names, files and base types: the declaration that owns the flagged part, which `on` tests |
| `{member}` | The member or type the occurrence is written in. For a part, the declaration that owns it |
| `{attribute}` | `[A]` effects: the flagged attribute's class |
| `{modifier}` | `modifier=K` and `access=A` effects: the keyword |
| `{file}` | `file=` effects: the document's file name |
| `{from}`, `{to}` | Conversions: the value's type, and the type it converts to |
| `{expected}` | What a `require` asks for: the name or file name that would pass (see [Names](names-and-files.md#expected)), the keyword, the attribute, or the base type, in C# form when it is one name, as in `Contoso.IHandler<Contoso.Command, _>`, and otherwise as written, as in `Contoso.IHandler<_> or Contoso.IHandler<_, _>` |
| `{name}` | The simple name of `{declaration}` or `{symbol}`. Not for conversions |
| `{$T}` | For `require base` with a [type variable](#type-variables) `$T`: the type `$T` is bound to, in full |

`{symbol}`, `{declaration}`, `{member}`, `{from}` and `{to}` write a symbol in full, as the C# compiler's own error messages do: `Contoso.App.Checkout.Total(Contoso.Infra.Store)`. A parameter, local or type parameter is written by its name alone.

A placeholder the rule's effect has nothing for is an error, as `{symbol}` in a rule that flags modifiers. `{$T}` names a variable that the effect binds. Fix titles take the same placeholders.

## Effects

```text
forbid <occurrence>
    <tests that narrow the occurrence>
    <clause>
    ...

require <part>
    on <declaration>
    <clause>
    ...
```

| Verb | Reports |
|---|---|
| `forbid` | Each occurrence that matches |
| `require` | Each declaration that `on` matches and that lacks the part |

An effect is a verb and an occurrence on one line, then the lines indented under the verb: first the tests that narrow the occurrence, then the clauses, in any order. A line that starts with `on`, `inside`, `outside`, `via`, `not via` or `where` is a clause. Any other line is a test that narrows the occurrence: the referenced symbol, a conversion's value type, or the base type of `require base`. A part of a declaration, such as a modifier, has nothing to narrow, so the lines under it are clauses only. An effect with no clauses is one line. One effect has one occurrence; for several checks under one ID, use [`case`](#cases). A test after a clause is an error, since it is likely a refinement of that clause one level short: indent it under the clause's line to test what the clause tests.

```text
forbid reference System.Console

forbid reference DataAccess
    inside Controller

require modifier=sealed
    on Handler

require suffix="Async"
    on Awaitable
        not TestMethod

forbid reference Infrastructure
    outside Contoso.**.Composition

forbid reference type
    Contoso.Infrastructure.*
    not modifier=static
    inside Contoso.Domain.**
```

Each clause takes [tests](conditions.md) after its word. Lines indented under a test hold as well (AND), and `or` joins single tests on one line. The clauses all hold (AND), in any order, and so do two clauses of one word: `inside Contoso.Api` and `inside method` hold when some declaration around the occurrence is in `Contoso.Api` and some declaration, maybe another, is a method. `outside A` and `outside B` hold when neither is around, as `outside A or B` does. The tests indented under a clause's line describe one declaration that matches all of them.

| Clause | Holds when |
|---|---|
| `on D` | The declaration that owns the flagged part matches D. For parts only, and required in a `require` |
| `inside D` | A declaration around the occurrence matches D, at any depth. For a part, the declaration that owns it counts |
| `outside D` | No declaration around the occurrence matches D |
| `via M`, `not via M` | The value is, or isn't, passed to M. For references and conversions. See [Conversions](#conversions) |
| `where custom M` | A [`custom`](custom.md) method that takes a `Reference` returns true. For references only |
| `inside expression`, `outside expression` | The occurrence is, or isn't, in a lambda converted to an expression tree. For references and conversions |

See [Clauses](conditions.md#clauses) for what each one tests. `not` goes before `via` only: `not inside D` is an error that suggests `outside D`, `inside not D` one that suggests `outside D`, and `outside not D` one that suggests `inside D`.

### Occurrences

The occurrence describes what the rule reports. It is one of these:

| Occurrence | Written | Verbs |
|---|---|---|
| A reference | `reference` and tests on the referenced symbol: `reference System.Console`, `reference type Infrastructure`, a selector. `reference any` is every reference | `forbid` |
| A conversion | `conversion X to Y`. See [Conversions](#conversions) | `forbid` |
| An attribute | `[A]`, as in `[System.Obsolete]` | `forbid`, `require` |
| A modifier | `modifier=K`, one keyword | `forbid`, `require` |
| An accessibility | `access=A`, one value | `require` |
| A name | `prefix=`, `suffix=`, `word=`, `capitalization=`, side by side on one line. See [Names](names-and-files.md) | `forbid`, `require` |
| A file | `file="G"`, one glob. See [Files](names-and-files.md#files) | `forbid`, `require` |
| A base type | `base X`, or `base X or Y`. See [require](#require) | `require` |

A reference's tests go after `reference` and on the test lines under the verb, and all test the referenced symbol. A reference matches its symbol by name: a type name is that type alone, and a member name is that member, its overrides and, for an interface member, its implementations. `any X` includes the types that derive from or implement X. A conversion's tests test the two types, and the test lines under the verb refine the value's type.

An attribute, modifier, name, file or base type is a part of a declaration, and `on` tests the declaration that owns it. A part takes no lines under it, except `base`. An attribute, `modifier=`, `access=`, name test or `file=` under `on`, `inside` or `outside`, or in a selector, is a test of a declaration. See [Conditions](conditions.md#declarations).

```text
forbid [System.ObsoleteAttribute]
    on method
    inside Contoso.Api.**
```

An attribute is attached to the declaration whose attribute list holds it: a field declaration's first variable, a property or event for an accessor's attributes, the method for `[return: ...]`, the assembly for `[assembly: ...]`. A lambda is not a declaration, so a lambda's attributes belong to the declaration around it.

### forbid

Reports each occurrence that matches. `on` is optional: without it, a part is flagged on any declaration that can have it.

```text
forbid [Contoso.Audit]
    on method
        not [Contoso.Reviewed]
```

A `forbid` needs an occurrence. To forbid every reference in some declarations, write `forbid reference any` with `inside` under it.

There is no `restrict`. To allow an occurrence only in some places, forbid it outside them: `forbid reference Infrastructure` with `outside Contoso.**.Composition`. `outside` makes no allowance for code that matches the occurrence's own tests, so where infrastructure may use infrastructure, write it: `outside Contoso.**.Composition or Infrastructure`.

### require

Reports each declaration that `on` and the other clauses match and that lacks the part: an attribute, a modifier, a name shape, a file name, or a base class or interface.

```text
require suffix="Async"
    on Awaitable
        except
            TestMethod
            **.Main

require base Contoso.IHandler<_> or Contoso.IHandler<_, _>
    on class
        base Contoso.IValidator<_>
```

- The occurrence must be a part. A `require` of a reference or a conversion is an error.
- `require base X` reports a declaration with no base class or interface matching X, however far up: directly, through a base class or through another interface. X is a test of its own, as the operand of `base` is anywhere, so selectors, `_` and closed type arguments work. `base X or Y` requires either.
- The `base` on the `require` line is the occurrence, and a `base` under `on` tests the declaration. Above, the class must implement a handler because it implements a validator.
- It needs `on` to name the declarations it checks, as in `on class`.
- It tests only declarations that can carry the part:

  | Part | Tested declarations |
  |---|---|
  | Modifier | Where C# allows the keyword and doesn't imply it: not a struct for `sealed`, not a static or abstract class, not a record's positional property, not a member the compiler generates |
  | Accessibility | Where C# allows an access keyword: not an override, an explicit interface implementation, a static constructor, an operator, a local function, a record's positional property or a member the compiler generates. An interface member can write one, so `require access=public` reports interface members that don't. `protected` and its compounds don't go on a member of a struct or static class |
  | Attribute | Where the attribute's `AttributeUsage` allows it |
  | Name | A name the author chooses. See [Names](names-and-files.md#which-names-are-tested) |
  | File | A top-level type |
  | `base` | A class, struct, record or interface, other than a static class |

- `require modifier=const` is an error, since adding the keyword can't make a const. `forbid access=` is not supported (NOSFY002): test `access=` under `on`, or `require` the accessibility each declaration must have. `require access=A` reports a declaration whose accessibility isn't `A`, and its fix writes `A` in place of the accessibility keywords written. A class without a keyword is internal, so `require access=internal` doesn't report it. `require word=` is an error, since no name follows from it; require a `prefix=` or `suffix=` instead. `require file=` with a wildcard is an error for the same reason.
- When kinds, `base` tests, parameter lists and selectors under `on` show that none of the declarations can write the modifier, the rule is an error, as in `require modifier=sealed` with `on namespace`. The same holds for `forbid modifier=`, for a `file=` occurrence on declarations that include no type, and for `require base` on declarations that include no class, struct or interface.
- A `base` part has no derived fix. `custom` fixes work.
- `forbid base` is not supported yet (NOSFY002). To flag where a type is used as a base, write `forbid reference` with the type, or test `base` under `on`.
- A required type that the project can't have, as one from a library it doesn't reference, leaves the rule nothing to report, as an attribute type does.

#### Type variables

A type variable, as in `$T`, stands for a type argument that the declaration's other base types decide.

```text
rule MIN010 "Implement a validator on its request's handler"
    message "{declaration} validates {$T} but doesn't handle it"

    require base Contoso.IHandler<$T> or Contoso.IHandler<$T, _>
        on class
            base Contoso.IValidator<$T>
```

- `$T` binds in the `base` tests of the `on` clause, on its line or the lines under it, as in `base Contoso.IValidator<$T>` above. Each construction they match is a binding: `class Handler : IValidator<Command>` binds `$T` to `Command`.
- The occurrence uses the binding. The class must implement `IHandler<Command>` or `IHandler<Command, _>`.
- A declaration with several bindings is checked once for each, and each binding that fails reports. `class Neither : IValidator<Command>, IValidator<OtherCommand>` reports twice.
- Every `$T` in one effect is the same type. `base IConverter<$T, $T>` matches `IConverter<int, int>` only. A case's variables are its own.
- `_` stays any type, and binds nothing.
- `base` binds through a base class or another interface, as it matches. A type parameter binds as itself, so `class Handler<TRequest> : IHandler<TRequest>, IValidator<TRequest>` satisfies MIN010.
- A variable binds only where it is a whole type argument of a `base` test at the top of `on`. A variable inside `or`, `either`, `not` or `except`, under another line, in a test other than `base`, in a selector, in `inside` or `outside`, in a `forbid`, in a `require` of another part, or inside another type argument, as in `IHandler<List<$T>>`, is not supported yet (NOSFY002).
- A variable that the occurrence uses and no `base` under `on` binds is an error. Bind it, or write `_` for any type.
- `{$T}` in the message or a fix title prints the bound type.

## What counts as a reference

A reference is a use of a symbol in source, with or without a name:

| Code | References |
|---|---|
| A name | The symbol it binds to. `Console.WriteLine` is a reference to `Console` and one to `WriteLine`. `nameof(T)` is a reference to `T` |
| `new T(…)` | The type and its constructor, at `T`. Likewise an attribute name, as in `[Audit]` |
| `new()`, `base(…)`, `[a, b]` | The constructor. `new()` also references the type it infers |
| `var` | The type it infers and that type's type arguments, except those the initializer names |
| `new[] { … }` | The element type it infers, with the same exception |
| `M(x)` | A generic method's type arguments that the call infers, at `M`, with the same exception |
| Operators and conversions | A user-defined operator or conversion, at the operator or the converted value. A built-in operator references nothing |
| `x[i]` | The indexer, at the brackets. `x[^i]` also references the `Length` or `Count` it counts back from |
| `foreach` | `GetEnumerator`, `MoveNext`, `Current`, `Dispose` and a user-defined element conversion, at `foreach` |
| `await` | `GetAwaiter`, `IsCompleted` and `GetResult`, at `await` |
| `(a, b) = x` | `Deconstruct`, at `=`. Also in `foreach (var (a, b) in xs)` and in a positional pattern, `x is (1, 2)` |
| `new C { a, b }` | Each collection initializer element's `Add` |
| Query clauses | The method each clause calls (`Where`, `Select`, …), at the clause's keyword |

- One place is reported once per rule, naming the first symbol there that matches.
- A member's reference is not a reference to its type. `store.Save()` is a reference to `Save`, so `forbid reference Store` doesn't report it.
- Out of reach: `dynamic`, which binds at run time; reflection; the types of implicitly typed lambda parameters; the `Dispose` behind `using`; and generated code, which the analyzer skips.
- Names in documentation comments, as in `<see cref="Store"/>`, are not references.

## Conversions

```text
forbid conversion any System.Linq.IQueryable to any System.Collections.IEnumerable
    outside expression
    not via System.Linq.Queryable.*
```

`conversion X to Y` flags a value whose type matches X where it converts to a type that matches Y and doesn't match X. The example above flags an `IQueryable<T>` passed where an `IEnumerable<T>` is expected, as in `db.Orders.ToList()`. A query that stays a query, as in `db.Orders.Where(…)`, converts to a type that still matches X, so it isn't flagged. Neither is a conversion to the non-generic `IQueryable`, since that type matches X itself.

- X and Y test a type on their own, as the operand of `base` does. Each may join tests with `or`: `conversion class or interface to not object`. A type name is that type alone, so `any` includes the types that derive from or implement it.
- Lines under the verb that aren't clauses refine X. The clauses test the place of the conversion: `inside`, `outside`, `inside expression` and `outside expression` apply where it occurs.
- `via M` holds when the value is an argument of a method, constructor, indexer or delegate that matches M, tested on its own. An extension method's receiver is its first argument, so `db.Orders.ToList()` goes via `System.Linq.Enumerable.ToList`. A conversion that isn't an argument, as in an assignment, a return, a cast or a `foreach`, goes via nothing: `via M` doesn't hold for it and `not via M` does. Above, `not via System.Linq.Queryable.*` leaves alone the sequences that `Join`, `Union` and the other Queryable operators take as `IEnumerable<T>` and translate to SQL.
- `via` belongs to a reference or a conversion. On a part it is an error. For a reference, `via M` holds when the value the reference reads is an argument of M, as `System.DateTime.Now` is in `Log(System.DateTime.Now)`.
- A conversion is any implicit or explicit conversion the compiler applies to a value whose type differs from its target type: an argument, an extension method's receiver, an assignment, a return, a cast, an initializer, a collection element. A `foreach` converts its collection to the type that declares the `GetEnumerator` it calls.
- When the compiler stacks conversions on one value, the outermost one counts: its source is the value's own type.
- A user-defined conversion is also a [reference](#what-counts-as-a-reference) to its operator.
- `conversion` belongs to `forbid`. In a `require` it is an error. `on` and `where` on a conversion are errors.
- A conversion has no derived fix, and `substitute` isn't supported for one yet (NOSFY002). `custom` fixes work.

## Where diagnostics are reported

| Occurrence | Location |
|---|---|
| Reference | The name. For a use without a name, the place the table above gives |
| Conversion | The converted value. For a cast or `as`, its operand, as in `(IEnumerable<Order>)[|db.Orders|]`. For an extension method's receiver, the method's name, as in `db.Orders.[|ToList|]()` |
| Attribute | The attribute (`forbid`), the declaration's identifier (`require`) |
| Modifier | The keyword (`forbid`), the declaration's identifier (`require`) |
| Name, file | The declaration's identifier |
| Base type | The declaration's identifier, at its first declaration for a partial type. With [type variables](#type-variables), the base-list entry that bound them, in whichever partial declaration lists it, or the identifier when a base type brought the binding in |

## Cases

Several checks can share one ID. Each `case` holds its own effect, examples and fixes.

```text
rule ARCH005 "Serialize with System.Text.Json"
    severity warning
    message "{symbol} is being replaced by System.Text.Json"

    case
        forbid reference Newtonsoft.Json.JsonConvert.SerializeObject(object)

        example ...
        fix ...

    case
        message "{symbol} is being replaced by System.Text.Json; its settings need translating to JsonSerializerOptions"

        forbid reference Newtonsoft.Json.JsonConvert.SerializeObject(.., Newtonsoft.Json.JsonSerializerSettings, ..)

        example ...
        fix ...
```

The full rule is in [samples/Architecture.nosfy](../samples/Architecture.nosfy).

- The descriptor settings (ID, title, severity, category, `because`, `help`) belong to the rule. A case may set only `message`, once, before its effect. It replaces the rule's message as a whole. No placeholder names the case.
- A rule has one effect or two or more cases, never both. In a rule with cases, effects, fixes and examples go inside a case.
- A rule's cases may flag different kinds of occurrence: references, conversions, attributes, modifiers, names, files, or declarations that lack something. A `require` of an attribute, a modifier or a base type is a declaration that lacks something, so of such cases the first that matches reports.
- An occurrence that several cases match is reported once, by the first matching case. Cases of different kinds flag different occurrences, so each kind reports on its own. Where two kinds meet at one place, the rule reports there once for each: `[Obsolete]` is an attribute and a reference to `ObsoleteAttribute`.
- A case's examples are checked against that case's diagnostics only, so a case's nonexample may hold an occurrence another case reports.
- The code fix offers only the reporting case's fixes.
- Each case has a descriptor of its own, with the rule's ID and settings and the case's message, or the rule's when the case has none. It carries the custom tag `RulesCase:n`, where `n` is the case's number from 1.
