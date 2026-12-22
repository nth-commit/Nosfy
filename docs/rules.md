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
| `{symbol}` | References: the referenced symbol. `nameof`: the symbol it names. Values: the value's type |
| `{declaration}` | Attributes, modifiers, names, files and base types: the declaration that owns the flagged part, which `on` tests. Counterparts: the flagged counterpart (`forbid`), or the declaration without one (`require`) |
| `{member}` | The member or type the occurrence is written in. For a part, the declaration that owns it |
| `{attribute}` | `attribute=` effects: the flagged attribute's class |
| `{modifier}` | `modifier=K` and `access=A` effects: the keyword |
| `{file}` | `file=` effects: the document's file name |
| `{from}`, `{to}` | Conversions: the value's type, and the type it converts to |
| `{expected}` | What a `require` asks for: the name or file name that would pass (see [Names](names-and-files.md#expected)), the keyword, the attribute, or the base type, in C# form when it is one name, as in `IHandler<Command, _>`, and otherwise its alternatives as written, joined by "or", as in `IHandler<_> or IHandler<_, _>`. Names are written without their namespace |
| `{name}` | The simple name of `{declaration}` or `{symbol}`. Not for conversions, values or lines of string content |
| `{content}` | `string_content`: the flagged line, each hole as `{…}` |
| `{base}` | `forbid base` and `forbid counterpart`: the flagged base type, and the base-list entry when the type comes in through it |
| `{others}` | [`forbid multiple`](#multiples): the group's other declarations, sorted and joined by ", " |
| `{count}` | `forbid multiple`: how many declarations the group has |
| `{key}` | `forbid multiple` with `by P`: the value the group shares, an enum member as `Type.Member` or a string in quotes |
| `{$T}` | For `require base` with a [type variable](#type-variables) `$T`: the type `$T` is bound to. For a [counterpart](#counterparts): the declaration it belongs to. For `forbid multiple`: the type it binds to for the group |

Placeholders write a symbol without its namespace, with its containing types, as in `Checkout.Total(Store)` and `AgentSessionOutput.Table`. A namespace is written in full, and a parameter, local or type parameter by its name alone.

A placeholder the rule's effect has nothing for is an error, as `{symbol}` in a rule that flags modifiers. `{$T}` names a variable that the effect binds. Fix titles take the same placeholders.

## Effects

```text
forbid <occurrence>
    <clause>
    ...
    where <filters of the main subject>

require <part>
    on <declaration>
    <clause>
    ...
```

| Verb | Reports |
|---|---|
| `forbid` | Each occurrence that matches |
| `require` | Each declaration that `on` matches and that lacks the part. With `counterpart`, each declaration `of` matches without a counterpart |

An effect is a verb and an occurrence on one line, then its clauses, one per line, indented under the verb. A clause line names which declarations, with `on`, `inside`, `not inside`, `via` or `not via` and a symbol test: a kind, a name, a selector or a function such as `any(X)`. A `where` line holds filters. Indented under a clause, it filters that clause's subject. At the clauses' indentation, after them, it filters the effect's main subject: the declaration that owns a part, the referenced symbol, or a conversion's value type. An effect with no clauses is one line. One effect has one occurrence; for several checks under one ID, use [`case`](#cases).

```text
forbid reference System.Console

forbid reference DataAccess
    inside Controller

require modifier sealed
    on Handler

require name_suffix="Async"
    on Awaitable
    not where TestMethod

forbid reference Infrastructure
    not inside Contoso.**.Composition|Infrastructure

forbid reference type
    inside Contoso.Domain.**
    where is=Contoso.Infrastructure.*
    where not modifier=static
```

Each clause takes a kind, a name, a selector or a [typeset](conditions.md#typesets) after its word, and `|` joins alternatives on its line. A `where` takes [filters](conditions.md#filters). `on` lines are alternatives (OR): `on field` and `on local` check both. Every other clause holds (AND), and so do two clauses of one word: `inside Contoso.Api` and `inside method` hold when some declaration around the occurrence is in `Contoso.Api` and some declaration, maybe another, is a method. `not inside A` and `not inside B` hold when neither is around. A `where` indented under a clause describes the same declaration as the clause's line.

| Clause | Holds when |
|---|---|
| `on D` | The declaration that owns the flagged part matches D. For parts only, and required in a `require` |
| `inside D` | A declaration around the occurrence matches D, at any depth. For a part, the declaration that owns it counts |
| `not inside D` | No declaration around the occurrence matches D |
| `via M`, `not via M` | The value is, or isn't, passed to M. For references and conversions. See [Conversions](#conversions) |
| `where F`, `not where F` | The subject passes the filters, or fails them |
| `inside expression`, `not inside expression` | The occurrence is, or isn't, in a lambda converted to an expression tree. For references and conversions |
| `of $T` | The counterpart belongs to the declaration of the type `$T` binds to. For [counterparts](#counterparts) only, and required there |

See [Clauses](conditions.md#clauses) for what each one tests, and [`where`](conditions.md#where) for where a `where` may stand:

- An unindented `where` comes after every clause. Between two clauses, it is an error that asks to indent it under the clause it filters, or move it last.
- For a part, an unindented `where` is allowed only when `on` is the only clause word, since with `inside` or `via` beside it, it could filter either.
- `not` goes before `inside`, `via` and `where`. `not on D` is an error that suggests `not where is=D`, and `inside not D` one that suggests `not inside D`.
- A filter on a clause line, as in `on property returns bool`, is an error that suggests `where`. So is a line of filters without `where` under the verb.

### Occurrences

The occurrence describes what the rule reports. It is one of these:

| Occurrence | Written | Verbs |
|---|---|---|
| A reference | `reference` and a [symbol test](conditions.md#symbol-tests) of the referenced symbol: `reference System.Console`, `reference System.DateTime.Now\|System.DateTime.UtcNow`, `reference type`. `reference any` is every reference. `reference` alone takes its test from an unindented `where` | `forbid` |
| A conversion | `conversion X to Y`. See [Conversions](#conversions) | `forbid` |
| A `nameof` | `nameof`, or `nameof` and a symbol test of the symbol it names. See [nameof](#nameof) | `forbid` |
| A line of a string | `string_content "G"`, a glob over one line of a string's contents. See [String content](#string-content) | `forbid` |
| An attribute | `attribute=A`, one type test, as in `attribute=System.Obsolete` | `forbid`, `require` |
| A modifier | `modifier=K`, one keyword | `forbid`, `require` |
| An accessibility | `access=A`, one value | `require` |
| A name | `name_prefix=`, `name_suffix=`, `name_word=`, `name_case=`, side by side on one line. See [Names](names-and-files.md) | `forbid`, `require` |
| A file | `file="G"`, one glob. See [Files](names-and-files.md#files) | `forbid`, `require` |
| A base type | `base=X`, or `base=X\|Y`. See [require](#require) | `require` |
| A counterpart | `counterpart X<$T>`, a type deriving from or implementing `X<$T>`. See [Counterparts](#counterparts) | `forbid`, `require` |

A reference's symbol test goes after `reference`, and an unindented `where` filters the referenced symbol further: `forbid reference type` with `where Handler`. A reference matches its symbol by name: a type name is that type alone, and a member name is that member, its overrides and, for an interface member, its implementations. `any(X)` includes the types that derive from or implement X. A selector's or typeset's name and a function such as `any(X)` or `declared_in(N)` also go after `reference`: `forbid reference DataAccess`, `forbid reference any(System.Exception)`. A conversion's tests test the two types, and an unindented `where` filters the value's type.

An attribute, modifier, name, file or base type is a part of a declaration, and `on` tests the declaration that owns it. An `attribute=`, `modifier=`, `access=`, name test or `file=` after `where`, or in a selector, is a filter of a declaration. See [Conditions](conditions.md#declarations).

```text
forbid attribute System.ObsoleteAttribute
    on method
    inside Contoso.Api.**
```

- An `attribute=` occurrence is exact: `forbid attribute Contoso.Audit` doesn't flag an attribute deriving from `Audit`. `forbid attribute any(Contoso.Audit)` does.
- An `attribute=` occurrence takes one attribute. `forbid attribute A|B` is an error that suggests a `case` for each.

An attribute is attached to the declaration whose attribute list holds it: a field declaration's first variable, a property or event for an accessor's attributes, the method for `[return: ...]`, the assembly for `[assembly: ...]`. A lambda is not a declaration, so a lambda's attributes belong to the declaration around it.

### forbid

Reports each occurrence that matches. `on` is optional: without it, a part is flagged on any declaration that can have it.

```text
forbid attribute Contoso.Audit
    on method
    where not attribute=Contoso.Reviewed
```

A `forbid` needs an occurrence. `reference` and `value` may stand alone on the verb's line when an unindented `where` says which ones to flag:

```text
forbid reference
    inside Contoso.Domain.**
    where Infrastructure
```

Without that `where`, `forbid reference` is an error, since nothing says which references. To forbid every reference in some declarations, write `forbid reference any` with `inside` under it.

There is no `restrict`. To allow an occurrence only in some places, forbid it everywhere else: `forbid reference` with `not inside Contoso.**.Composition` and `where Infrastructure`. `not inside` makes no allowance for code that matches the occurrence's own tests, so where infrastructure may use infrastructure, write it: a second line, `not inside any` with `where Infrastructure` under it.

### require

Reports each declaration that `on` and the other clauses match and that lacks the part: an attribute, a modifier, a name shape, a file name, or a base class or interface.

```text
require name_suffix="Async"
    on Awaitable
    not where is=TestMethod|**.Main

require base Contoso.IHandler<_>|Contoso.IHandler<_, _>
    on class
    where base=Contoso.IValidator<_>
```

- The occurrence must be a part. A `require` of a reference or a conversion is an error.
- `require base X` reports a declaration with no base class or interface matching X, however far up: directly, through a base class or through another interface. X is a type test, so selectors, `_`, `any()` and closed type arguments work. `base=X|Y` requires either. To narrow the required base type, put a selector in the value: `require base AbstractException`, with `selector AbstractException = is=class is=any(System.Exception) modifier=abstract`.
- The `base` on the `require` line is the occurrence, and a `base=` filter in a `where` tests the declaration. Above, the class must implement a handler because it implements a validator.
- It needs `on` to name the declarations it checks, as in `on class`.
- It tests only declarations that can carry the part:

  | Part | Tested declarations |
  |---|---|
  | Modifier | Where C# allows the keyword and doesn't imply it: not a struct for `sealed`, not a static or abstract class, not a record's positional property, not a member the compiler generates |
  | Accessibility | Where C# allows an access keyword: not an override, an explicit interface implementation, a static constructor, an operator, a local function, a record's positional property or a member the compiler generates. An interface member can write one, so `require access public` reports interface members that don't. `protected` and its compounds don't go on a member of a struct or static class |
  | Attribute | Where the attribute's `AttributeUsage` allows it |
  | Name | A name the author chooses. See [Names](names-and-files.md#which-names-are-tested) |
  | File | A top-level type |
  | Base | A class, struct, record or interface, other than a static class |
  | Type | A property, field, parameter, local or event |
  | Return | A method, local function or delegate |

- `require modifier const` is an error, since adding the keyword can't make a const. `forbid access` is not supported (NOSFY002): test `access=` in a `where`, or `require` the accessibility each declaration must have. `require access A` reports a declaration whose accessibility isn't `A`, and its fix writes `A` in place of the accessibility keywords written. A class without a keyword is internal, so `require access internal` doesn't report it. `require name_word` is an error, since no name follows from it; require a `name_prefix=` or `name_suffix=` instead. `require file` with a wildcard is an error for the same reason.
- When the kinds and names on `on` lines, with the `is=`, `base=` and `parameters=` filters and selectors in its `where` lines, show that none of the declarations can write the modifier, the rule is an error, as in `require modifier sealed` with `on namespace`. The same holds for `forbid modifier`, for a `file` occurrence on declarations that include no type, for `base` on declarations that include no class, struct or interface, and for `type` or `return` on declarations that hold or return no type.
- A `base`, `type` or `return` part has no derived fix. `custom` fixes work.
- `forbid base X` reports a class, struct or interface with a base matching X at any depth, once, at the base-list entry that brings X in. `{base}` names X, and the entry when X comes in through it: `Orders derives from ControllerBase, through Middle`. To allow one subclass of X and what derives from it, write `where not is=Sub` and `where not base=Sub` under `on`.
- `type C` and `return C` test the type a declaration holds or returns, at the type as written, once per declaration: `int?` is one place, and `var` reports at `var`. `{type}` prints the type. See [spec §5.3.12](spec.md#5312-type-c-and-return-c).
- A required type that the project can't have, as one from a library it doesn't reference, leaves the rule nothing to report, as an attribute type does.

#### Type variables

A type variable, as in `$T`, stands for a type argument that the declaration's other base types decide.

```text
rule MIN010 "Implement a validator on its request's handler"
    message "{declaration} validates {$T} but doesn't handle it"

    require base Contoso.IHandler<$T>|Contoso.IHandler<$T, _>
        on class
        where base=Contoso.IValidator<$T>
```

- `$T` binds in the `base=` filters of the `where` lines that test the declaration: under `on`, or unindented, as in `where base=Contoso.IValidator<$T>` above. Each construction they match is a binding: `class Handler : IValidator<Command>` binds `$T` to `Command`.
- The occurrence uses the binding. The class must implement `IHandler<Command>` or `IHandler<Command, _>`.
- A declaration with several bindings is checked once for each, and each binding that fails reports. `class Neither : IValidator<Command>, IValidator<OtherCommand>` reports twice.
- Every `$T` in one effect is the same type. `base=IConverter<$T, $T>` matches `IConverter<int, int>` only. A case's variables are its own.
- `_` stays any type, and binds nothing.
- `base=` binds through a base class or another interface, as it matches. A type parameter binds as itself, so `class Handler<TRequest> : IHandler<TRequest>, IValidator<TRequest>` satisfies MIN010.
- A variable binds only where it is a whole type argument of a `base=` filter that tests the declaration. A variable in another filter, under `not` or `or`, in a selector, under `inside` or `via`, in a `forbid`, in a `require` of another part, or inside another type argument, as in `IHandler<List<$T>>`, is not supported yet (NOSFY002).
- A variable that the occurrence uses and no `base=` filter binds is an error. Bind it, or write `_` for any type.
- `{$T}` in the message or a fix title prints the bound type.

## What counts as a reference

A reference is a use of a symbol in source, with or without a name:

| Code | References |
|---|---|
| A name | The symbol it binds to. `Console.WriteLine` is a reference to `Console` and one to `WriteLine`. `nameof(T)` is a reference to `T` |
| A type keyword, `T?`, a tuple type | The type it names, at the whole type: `int` is a reference to `System.Int32`, `nint` to `System.IntPtr`, `int?` to `System.Nullable<int>` (and `int` to `System.Int32`), and `(int, string)` to `System.ValueTuple<int, string>`. An array type such as `int[]` references its element type, not `System.Array` |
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
forbid conversion any(System.Linq.IQueryable) to any(System.Collections.IEnumerable)
    not inside expression
    not via System.Linq.Queryable.*
```

`conversion X to Y` flags a value whose type matches X where it converts to a type that matches Y and doesn't match X. The example above flags an `IQueryable<T>` passed where an `IEnumerable<T>` is expected, as in `db.Orders.ToList()`. A query that stays a query, as in `db.Orders.Where(…)`, converts to a type that still matches X, so it isn't flagged. Neither is a conversion to the non-generic `IQueryable`, since that type matches X itself.

- X and Y are type tests: `conversion class|interface to not(object)`. A type name is that type alone, so `any()` includes the types that derive from or implement it.
- An unindented `where` filters the value's type, as X does. The other clauses test the place of the conversion: `inside`, `not inside`, `inside expression` and `not inside expression` apply where it occurs.
- `via M` holds when the value is an argument of a method, constructor, indexer or delegate that matches M, tested on its own. An extension method's receiver is its first argument, so `db.Orders.ToList()` goes via `System.Linq.Enumerable.ToList`. A conversion that isn't an argument, as in an assignment, a return, a cast, a `foreach` or a spread, goes via nothing: `via M` doesn't hold for it and `not via M` does. Above, `not via System.Linq.Queryable.*` leaves alone the sequences that `Join`, `Union` and the other Queryable operators take as `IEnumerable<T>` and translate to SQL.
- `via` belongs to a reference, a conversion, a value, a `nameof` or a line of string content. On a part it is an error. For a reference, `via M` holds when the value the reference reads is an argument of M, as `System.DateTime.Now` is in `Log(System.DateTime.Now)`.
- A conversion is any implicit or explicit conversion the compiler applies to a value whose type differs from its target type: an argument, an extension method's receiver, an assignment, a return, a cast, an initializer, a collection element. A `foreach` converts its collection to the type that declares the `GetEnumerator` it calls, and a spread in a collection expression, as in `[.. query]`, converts its operand the same way.
- When the compiler stacks conversions on one value, the outermost one counts: its source is the value's own type.
- A user-defined conversion is also a [reference](#what-counts-as-a-reference) to its operator.
- `conversion` belongs to `forbid`. In a `require` it is an error. `on` on a conversion is an error.
- A conversion has no derived fix, and `substitute` isn't supported for one yet (NOSFY002). `custom` fixes work.

## nameof

```text
forbid nameof
    via constructor
        where declared_in=System.Text.Json.Serialization.JsonDerivedTypeAttribute
```

`forbid nameof` flags each `nameof`, and `forbid nameof X` each one that names a symbol matching X. X is a [symbol test](conditions.md#symbol-tests), as for a reference, and an unindented `where` filters the named symbol. The example above flags `[JsonDerivedType(typeof(Card), nameof(Card))]`, where renaming `Card` would change the JSON. See [samples/Json.nosfy](../samples/Json.nosfy).

- The whole argument names the symbol: `nameof(PaymentKinds.Card)` names `PaymentKinds.Card`, and doesn't name `PaymentKinds`. A method's name matches when any of its overloads does.
- `inside` and `not inside` test where the `nameof` is written. `via M` holds when the `nameof`, or a larger constant it is part of, is an argument of M: `nameof(Card) + "V1"` counts.
- `via` doesn't reach a property an attribute sets, as in `[JsonPolymorphic(TypeDiscriminatorPropertyName = nameof(Kind))]`, or an element of a `params` array.
- A constant set from a `nameof` is not flagged where it is used, as `Kind` is after `const string Kind = nameof(Card)`.
- A fix with no actions writes the string in place of the `nameof`.
- `nameof(T)` is also a [reference](#what-counts-as-a-reference) to `T`. It is not a value, so `forbid value string` skips it.
- `nameof` belongs to `forbid`. In a `require` it is an error. `on` is an error too.

## String content

```text
rule MD001 "Write markdown tables with Markdown.Table"
    message "{member} writes the table row '{content}'; build it with Markdown.Table"

    forbid string_content "|*|"
        via Contoso.Markdown.Of
```

`forbid string_content "G"` flags each line of a string's contents that the glob G matches. The rule above flags `Markdown.Of($"| {a} | {b} |")`, where the pipes are written in the template, and leaves `Markdown.Of($"Pick a | b for {a}.")` alone.

- Every form of string literal counts: regular, verbatim, raw, UTF-8, and the text parts of an interpolated string. Comments, `nameof` and `char` literals don't.
- Literals and interpolated strings joined by `+` are one string. Escapes are applied, so `\n` ends a line and `{{` is `{`. Each line is tested without the whitespace at its ends, and a blank line is never flagged.
- A hole, as in `{name}`, is one character that only `*` and `?` match. `"|*|"` matches `| {a} | {b} |`.
- G is a glob: `*` matches any run of characters and `?` one. Alternatives go with `|`, as in `"http://*"|"https://*"`. Case counts.
- A constant is text where its literal is written. Where it is used, as in `$"{Row}"`, it is a hole.
- `inside` and `not inside` test where the string is written. `via M` holds when the string is an argument of M, through the conversion to an interpolated string handler too.
- An unindented `where` takes only `custom=`, with a method that takes a [`StringContent`](custom.md#stringcontent). A glob can't say "only pipes, dashes and colons", so a GFM delimiter row without outer pipes, such as `--|:-:`, needs one. With a `where`, the glob may be left out: `forbid string_content` with `where custom=DelimiterRow` tests every line.
- The rule reports at the literal, or at the text part of an interpolated string, that the line starts in. Two lines that match in one literal give one diagnostic.
- `string_content` belongs to `forbid`. `require` and `on` are errors. It has no derived fix.

## Counterparts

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

A counterpart is a type that goes with another declaration: a view for each kind, a handler for each request. `counterpart X<$T>` names a type with a base class or interface, at any depth, that is a construction of `X<$T>`, and it belongs to the declaration of the type `$T` binds to there. `of $T` names that declaration, and the `where` lines under it filter it. An unindented `where` filters the counterpart. The rule above reports each session output kind, except `V1` and those that opt out, with no view. To allow at most one view too, add a [`forbid multiple`](#multiples) rule.

| Verb | Reports |
|---|---|
| `require counterpart` | Each declaration `of` matches without a counterpart, at its identifier |
| `forbid counterpart` | Each counterpart of a declaration `of` matches, at the base-list entry that brings `X<$T>` in |

```text
rule UPS0702 "Don't view a session output kind that says it has no view"
    message "{declaration} views {$T}, which is marked [NoSessionOutputView]"

    forbid counterpart Sessions.SessionOutputView<$T>
        of $T
            where attribute=Sessions.NoSessionOutputView
```

- `X<$T>` is one type, by its name, read exactly: the occurrence counts the types deriving from it, so no `any()` goes around it. `$T` is a whole type argument, and `_` stands for the others, as in `counterpart MediatR.IRequestHandler<$T, _>`.
- `$T` is declared on the verb's line only. No `where` line may use it (NOSFY002).
- Counterparts are the types of the compilation's source: a referenced project can't use the compilation's types. One in a project that references this one is out of sight, so the declaration is reported. For the use case above, a `private protected` constructor on `SessionOutputView<TKind>` keeps views in the kinds' project.
- An abstract class between `X<$T>` and the view counts as a counterpart unless a `where` leaves it out, as `not modifier=abstract` does. A partial type is one counterpart. A handler of two requests is a counterpart of each.
- `{$T}` prints the declaration the counterpart belongs to. `{declaration}` and `{base}` print the counterpart and its base type, for `forbid`.
- Neither verb has a derived fix. A fix's actions act on the reported declaration, so a `require` can offer its opt-out attribute with `add`.
- `require counterpart` needs every source type, so by default it reports at the end of a compilation: in a build, and in an IDE with full solution analysis, but not while typing. [Live analysis](integration.md#live-analysis) reports it while typing.
- See [spec section 5.3.15](spec.md#5315-counterpart-c).

## Multiples

```text
rule UPS0803 "Each session output has one view"
    message "{$T} has {count} views: {declaration} and {others}; keep one"

    forbid multiple class
        where not modifier=abstract
        by base=Sessions.ISessionOutputView<$T>
```

`forbid multiple D` counts the declarations D and the unindented `where` lines match, in groups, and reports each declaration of a group of two or more. D is a declaration test: a kind, a selector, or alternatives such as `class|method`.

| Grouping | Groups |
|---|---|
| No `by` | The assembly is one group: `forbid multiple class` with `where base=Contoso.IClock` allows one clock |
| `by base=C` | The types C's variables bind to among a declaration's base types. `by base=IConverter<$From, $To>` allows one converter per pair, and `by base=IConverter<$From, _>` one per source type |
| `by P` | The constant value of the declaration's property P, as in `by JobType` |
| `by P.Q` | The constant that P's object initializer assigns to Q, as in `by Config.WorkflowKey` for `Config => new() { WorkflowKey = "orders" }` |

- `{declaration}` prints the reported declaration, `{others}` the rest of its group, `{count}` the group's size, `{$T}` the type a variable binds to, and `{key}` the value of `by P`.
- With `by base=C`, the diagnostic is at the base-list entry that brings C in. Otherwise it is at the identifier. The group's other declarations are additional locations.
- A declaration in two groups is counted in each, and never clashes with itself. A partial type counts once.
- Each [case](#cases) groups on its own, so one rule can have a case `by Config.Key` and a case `by Config.Type`, and a declaration can be reported by both. Referenced assemblies and generated code don't count.
- `by P` finds P on the declaration, its base types or an interface it implements, a default implementation included. The value is the constant from an expression body, a `get` with an expression body or one `return`, or an initializer. Enum members compare by value. A declaration where P has no constant value joins no group. `by P.Q` reads `Q = …` in the initializer of the object P's expression creates, and a declaration without a constant there joins no group.
- `by` binds the type variables. No `where` line may use one (NOSFY002). `by` takes one test, and an effect has one `by`.
- `forbid multiple class` alone is an error, since it reports any second class. `require multiple` is an error: use `require counterpart` for at least one.
- There's no derived fix. Like `require counterpart`, it reports at the end of a compilation unless [live analysis](integration.md#live-analysis) is on.
- See [spec section 5.3.16](spec.md#5316-multiple-d).

## Where diagnostics are reported

| Occurrence | Location |
|---|---|
| Reference | The name. For a use without a name, the place the table above gives |
| Conversion | The converted value. For a cast or `as`, its operand, as in `(IEnumerable<Order>)[|db.Orders|]`. For an extension method's receiver, the method's name, as in `db.Orders.[|ToList|]()` |
| `nameof` | The whole `nameof(…)` |
| Line of string content | The literal, or the interpolated string's text part, that the line starts in |
| Attribute | The attribute (`forbid`), the declaration's identifier (`require`) |
| Modifier | The keyword (`forbid`), the declaration's identifier (`require`) |
| Name, file | The declaration's identifier |
| Counterpart | The counterpart's base-list entry (`forbid`), the identifier of the declaration `of` names (`require`), with each counterpart as an additional location |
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
