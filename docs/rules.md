# Rules

```text
rule MIN002 "Write output through a logger"
    severity error
    message "{site} uses {target}; write through ILogger instead"

    forbid System.Console

    example ```
        public class Greeter
        {
            public void Greet() => System.[|Console|].WriteLine("hello");
        }
        ```
```

A rule is an ID, a title, settings, one effect, then its [examples](examples.md)
and [fixes](fixes.md), in that order. A rule with [cases](#cases) has two or
more cases in place of the effect.

- The ID has the form `[A-Z][A-Z0-9]*[0-9]` (`MIN002`, `ARCH10`) and is unique
  within the rule set. It is the diagnostic ID.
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

Every rule is enabled by default. `.editorconfig` changes its severity like any
other analyzer's. See [Integration](integration.md#standard-analyzer-tooling).

### Message placeholders

| Placeholder | Value |
|---|---|
| `{symbol}` | The symbol the diagnostic is about: the referenced symbol for a reference, the converted value's type for a conversion, otherwise the declaration |
| `{target}` | References: the referenced symbol. Conversions: the type the value converts to. Attributes: the attribute type. Modifiers: the keyword. Names: the name. Files: the document's file name. `require implements X` and `require derives X`: X, in C# form when it is one name, as in `Contoso.IHandler<Contoso.Command, _>`, and otherwise as written, as in `Contoso.IHandler<_> or Contoso.IHandler<_, _>` |
| `{site}` | References and conversions: the member containing them. Attributes: the declaration carrying it |
| `{rule}` | The rule's title |
| `{expected}` | For `require` with name tests or `file`: the name or file name that would satisfy the rule. See [Names](names-and-files.md#expected) |
| `{$T}` | For `require implements` and `require derives` with a [type variable](#type-variables) `$T`: the type `$T` is bound to, in full |

`{symbol}`, `{target}` and `{site}` write a symbol in full, as the C# compiler's own error messages do: `Contoso.App.Checkout.Total(Contoso.Infra.Store)`. A parameter, local or type parameter is written by its name alone.

`{$T}` names a variable that the effect binds. Any other placeholder is an error. Fix titles take the same placeholders.

## Effects

```text
forbid  <occurrence> [in <declarations>]
forbid  <types> as <types> [in <declarations>]
require <occurrence> <declarations> [in <declarations>]
restrict <occurrence> to <declarations>
```

| Effect | Reports |
|---|---|
| `forbid` | Each occurrence that matches |
| `require` | Each declaration that matches the other conditions and lacks the occurrence |
| `restrict X to P` | Each occurrence of X that isn't in P |

An effect's [conditions](conditions.md) go on its line, on the lines indented under it, or both. Every line holds (AND).

```text
forbid System.Console

forbid DataAccess
    in Controller

require modifier sealed
    Handler

restrict Infrastructure
    to Contoso.**.Composition
```

### Occurrences

The conditions before the first `in` or `to` describe the occurrence: what the rule reports. `in` or `to` and everything after them describe where it may or may not be (see [`in` and `to`](conditions.md#in-and-to)).

The occurrence is one of these:

| Occurrence | Written | The other conditions test |
|---|---|---|
| A reference | Any condition on a symbol: `System.Console`, `type Infrastructure`, a selector | The referenced symbol |
| A conversion | `X as Y`. See [Conversions](#conversions) | The converted value's type |
| An attribute | `attribute T` | The declaration it is attached to |
| A modifier | `modifier M` | The declaration that writes it |
| A name | `prefix`, `suffix`, `case`, `word` | The declaration that declares it |
| A file | `file "G"` | The top-level type declared in the document |
| A relation | `implements X` or `derives X`, in a `require` only. See [require](#require) | The declaration that must have it |

The first attribute, modifier, name test or file among the occurrence's top-level conditions decides what the occurrence is. Another of these is an error, except that name tests side by side make up one test of the name. In a `require`, an `implements` or `derives` before all of these makes the occurrence that relation instead, and the conditions after it, these included, test the declaration. An `attribute`, `modifier`, name test or `file` under `not`, `or`, `either` or `neither`, or outside the occurrence, is a test of a declaration. It doesn't make an occurrence. See [Conditions](conditions.md#declarations).

An attribute is attached to the declaration whose attribute list holds it: a field declaration's first variable, a property or event for an accessor's attributes, the method for `[return: ...]`, the assembly for `[assembly: ...]`. A lambda is not a declaration, so a lambda's attributes belong to the declaration around it.

### forbid

Reports each occurrence that matches. A `to` in a `forbid` is an error.

```text
forbid attribute Audit
    method
    not attribute Reviewed
```

### require

Reports each declaration that matches the effect's other conditions and lacks the occurrence: an attribute, a modifier, a name shape, a file name, or an interface or base class.

```text
require suffix "Async"
    Awaitable
    neither
        TestMethod
        **.Main

require implements (Contoso.IHandler<_> or Contoso.IHandler<_, _>)
    class implements Contoso.IValidator<_>
```

- The occurrence must be an attribute, modifier, name, file or relation. A `require` of a reference is an error.
- `require implements X` reports a declaration that implements no interface matching X, directly, through a base class or through another interface. `require derives X` reports a class with no base class matching X, however far up. X is a condition of its own, as the operand of `implements` and `derives` is anywhere, so selectors, `_` and closed type arguments work.
- The first `implements` or `derives` is the occurrence, and any after it test the declaration. Above, the class must implement a handler because it implements a validator.
- `or` joins whole conditions, so `require implements A or B` reads as `(implements A) or B`. In a `require`, an `or` that holds the first `implements` or `derives` is an error. Write `implements (A or B)` to require either.
- It needs at least one condition besides the occurrence, such as a kind, a selector or `in`, to name the declarations it checks.
- A `to` in a `require` is an error.
- It tests only declarations that can carry the occurrence:

  | Occurrence | Tested declarations |
  |---|---|
  | Modifier | Where C# allows the keyword and doesn't imply it: not a struct for `sealed`, not a static or abstract class, not an override for an access keyword, not a member the compiler generates |
  | Attribute | Where the attribute's `AttributeUsage` allows it |
  | Name | A name the author chooses. See [Names](names-and-files.md#which-names-are-tested) |
  | File | A top-level type |
  | `implements` | A class, struct, record or interface, other than a static class |
  | `derives` | A class or record class, other than a static class |

- `require modifier const` is an error, since adding the keyword can't make a const. `require word` is an error, since no name follows from it; require a prefix or suffix instead.
- When kind keywords, `derives`, `implements`, `parameters` and selectors show that none of the declarations can write the modifier, the rule is an error, as in `require modifier sealed` with `namespace`. The same holds for `forbid modifier`, for a `file` occurrence on declarations that include no type, for `require implements` on declarations that include no class, struct or interface, and for `require derives` on declarations that include no class.
- A relation has no derived fix. `custom` fixes work.
- A required type that the project can't have, as one from a library it doesn't reference, leaves the rule nothing to report, as an attribute type does.

#### Type variables

A type variable, as in `$T`, stands for a type argument that the declaration's other relations decide.

```text
rule MIN010 "Implement a validator on its request's handler"
    message "{site} validates {$T} but doesn't handle it"
    require implements (Contoso.IHandler<$T> or Contoso.IHandler<$T, _>)
        class implements Contoso.IValidator<$T>
```

- `$T` binds in the `require`'s `implements` and `derives` conditions after the occurrence, as in `class implements Contoso.IValidator<$T>`. Each construction they match is a binding: `class Handler : IValidator<Command>` binds `$T` to `Command`.
- The occurrence uses the binding. The class must implement `IHandler<Command>` or `IHandler<Command, _>`.
- A declaration with several bindings is checked once for each, and each binding that fails reports. `class Neither : IValidator<Command>, IValidator<OtherCommand>` reports twice.
- Every `$T` in one effect is the same type. `implements IConverter<$T, $T>` matches `IConverter<int, int>` only. A case's variables are its own.
- `_` stays any type, and binds nothing.
- `implements` binds through a base class or another interface, as it matches. A type parameter binds as itself, so `class Handler<TRequest> : IHandler<TRequest>, IValidator<TRequest>` satisfies MIN010.
- A variable binds only where it is a whole type argument of a top-level `implements` or `derives` condition. A variable inside `or`, `either`, `not` or `neither`, in another condition, in a selector, under `in` or `to`, in a `forbid` or `restrict`, or inside another type argument, as in `IHandler<List<$T>>`, is not supported yet (NOSFY002).
- A variable that the occurrence uses and no condition binds is an error. Bind it, or write `_` for any type.
- `{$T}` in the message or a fix title prints the bound type.

### restrict

`restrict X to P` means `forbid X` where the occurrence is not `in P`.

```text
restrict Infrastructure
    to Contoso.**.Composition
```

- A `restrict` needs a `to`, after its occurrence and at the top level of its conditions. No other effect may have one, and an `in` can't come before it.
- A reference is also allowed when its site, or a declaration containing it, matches X's own conditions. So infrastructure may use infrastructure. Attributes, modifiers, names and files get no such allowance, since the declaration carrying them always matches.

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
- A member's reference is not a reference to its type. `store.Save()` is a reference to `Save`, so `forbid type Store` doesn't report it.
- Out of reach: `dynamic`, which binds at run time; reflection; the types of implicitly typed lambda parameters; the `Dispose` behind `using`; and generated code, which the analyzer skips.
- Names in documentation comments, as in `<see cref="Store"/>`, are not references.

## Conversions

```text
forbid System.Linq.IQueryable as System.Collections.IEnumerable
    not expression
    not via System.Linq.Queryable.*
```

`X as Y` flags a value whose type matches X where it converts to a type that matches Y and doesn't match X. The example above flags an `IQueryable<T>` passed where an `IEnumerable<T>` is expected, as in `db.Orders.ToList()`. A query that stays a query, as in `db.Orders.Where(…)`, converts to a type that still matches X, so it isn't flagged. Neither is a conversion to the non-generic `IQueryable`, since that type matches X itself.

- X and Y test a type on their own, as the operands of `in` and `implements` do. X may join conditions with `or`, and Y is a single condition: `class Query or interface IQuery as not object`.
- The effect's other conditions test the value's type where the conversion occurs, so `in`, `expression` and `custom` conditions apply to the place of the conversion.
- `via M` holds when the value is an argument of a method, constructor, indexer or delegate that matches M, tested on its own. An extension method's receiver is its first argument, so `db.Orders.ToList()` goes via `System.Linq.Enumerable.ToList`. A conversion that isn't an argument, as in an assignment, a return, a cast or a `foreach`, goes via nothing: `via M` doesn't hold for it and `not via M` does. Above, `not via System.Linq.Queryable.*` leaves alone the sequences that `Join`, `Union` and the other Queryable operators take as `IEnumerable<T>` and translate to SQL.
- `via` belongs to an effect with `as`. In any other effect, in a selector and in the operand of another condition, it is an error.
- A conversion is any implicit or explicit conversion the compiler applies to a value whose type differs from its target type: an argument, an extension method's receiver, an assignment, a return, a cast, an initializer, a collection element. A `foreach` converts its collection to the type that declares the `GetEnumerator` it calls.
- When the compiler stacks conversions on one value, the outermost one counts: its source is the value's own type.
- A user-defined conversion is also a [reference](#what-counts-as-a-reference) to its operator.
- `as` belongs to `forbid` and `restrict`. In `require`, in a selector, inside parentheses, `not`, `either`, `neither` or the operand of another condition, it is an error. So is a second `as`, or `as` with an attribute, modifier, name test or `file`.
- `restrict X as Y to P` reports a conversion outside P. It has no allowance for code that matches X's own conditions.
- A conversion has no derived fix, and `substitute` isn't supported for one yet. `todo` and `custom` fixes work.

## Where diagnostics are reported

| Occurrence | Location |
|---|---|
| Reference | The name. For a use without a name, the place the table above gives |
| Conversion | The converted value. For a cast or `as`, its operand, as in `(IEnumerable<Order>)[|db.Orders|]`. For an extension method's receiver, the method's name, as in `db.Orders.[|ToList|]()` |
| Attribute | The attribute (`forbid`), the declaration's identifier (`require`) |
| Modifier | The keyword (`forbid`), the declaration's identifier (`require`) |
| Name, file | The declaration's identifier |
| Relation | The declaration's identifier, at its first declaration for a partial type. With [type variables](#type-variables), the base-list entry that bound them, in whichever partial declaration lists it, or the identifier when a base type brought the binding in |

## Cases

Several checks can share one ID. Each `case` holds its own effect, examples and fixes.

```text
rule ARCH005 "Serialize with System.Text.Json"
    severity warning
    message "{target} is being replaced by System.Text.Json"

    case
        forbid Newtonsoft.Json.JsonConvert.SerializeObject
            parameters (object)

        example ...
        fix ...

    case
        message "{target} is being replaced by System.Text.Json; its settings need translating to JsonSerializerOptions"

        forbid Newtonsoft.Json.JsonConvert.SerializeObject
            parameters contains (Newtonsoft.Json.JsonSerializerSettings)

        example ...
        fix ...
```

The full rule is in [samples/Architecture.nosfy](../samples/Architecture.nosfy).

- The descriptor settings (ID, title, severity, category, `because`, `help`) belong to the rule. A case may set only `message`, once, before its effect. It replaces the rule's message as a whole. No placeholder names the case.
- A rule has one effect or two or more cases, never both. In a rule with cases, effects, fixes and examples go inside a case.
- A rule's cases may flag different kinds of occurrence: references, conversions, attributes, modifiers, names, files, or declarations that lack something. A `require` of an attribute, a modifier or a relation is a declaration that lacks something, so of such cases the first that matches reports.
- An occurrence that several cases match is reported once, by the first matching case. Cases of different kinds flag different occurrences, so each kind reports on its own. Where two kinds meet at one place, the rule reports there once for each: `[Obsolete]` is an attribute and a reference to `ObsoleteAttribute`.
- A case's examples are checked against that case's diagnostics only, so a case's nonexample may hold an occurrence another case reports.
- The code fix offers only the reporting case's fixes.
- Each case has a descriptor of its own, with the rule's ID and settings and the case's message, or the rule's when the case has none. It carries the custom tag `RulesCase:n`, where `n` is the case's number from 1.
