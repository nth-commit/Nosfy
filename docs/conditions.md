# Conditions

Conditions describe symbols and declarations. Effects and selectors are made of them.

```text
selector DataAccess
    either
        Microsoft.EntityFrameworkCore.DbContext
        System.Data.IDbConnection

rule ARCH001 "Controllers must not use data access directly"
    effect
        forbid DataAccess
        in Controller
```

## Combining conditions

Tightest first:

| Form | Meaning |
|---|---|
| `not C` | `C` doesn't hold. Applies to the one condition after it: `not static` |
| `A B`, or `A` and `B` on lines of their own | Both hold (AND) |
| `A or B` | Either holds. Within a line: `System.Console or System.Diagnostics.Debug` |
| `( … )` | Grouping. A parenthesized condition may span lines |

Lists, one condition per line, indented under the keyword:

| Form | Meaning |
|---|---|
| `either` | At least one line holds |
| `neither` | No line holds |

```text
effect
    require suffix "Async"
    when
        Awaitable
        neither
            TestMethod
            **.Main
```

In an effect, `in`, `to` and `when` each start a line of their own in an `effect` block. Each takes the rest of its line and the lines indented under it. See [Effects](rules.md#effects). Inside parentheses and in a selector, `in` takes everything after it: the rest of its line, and the lines after it in the same body.

A `custom` condition runs after the conditions beside it, whatever order they are written in, so it sees only symbols they accept. Two `custom` conditions keep their written order.

## Symbols

| Condition | Holds for |
|---|---|
| `Contoso.Orders.Order` | That symbol. See [Symbol names](#symbol-names) |
| `Contoso.**.Infrastructure` | A namespace, type or member whose full name matches. See [Patterns](#patterns) |
| `is Program` | That symbol, for a type outside any namespace, or an alias on its own |
| `Handler` | The selector of that name |
| `int`, `string`, … | That C# type |
| `class`, `method`, … | A symbol of that kind. See [Kinds](#kinds) |
| `static`, `public`, … | A symbol that is static, public, …. See [Modifiers](#modifiers) |
| `derives T` | A class or record whose base class, at any depth, matches `T` |
| `implements T` | A type that implements an interface matching `T`, at any depth |
| `returns T` | A method whose return type, or a property, field, parameter or local whose type, matches `T` |
| `parameters (A, B)` | A method or indexer whose parameter types are exactly `A, B`, in order |
| `parameters contains (A)` | A method or indexer with a parameter of type `A` |
| `nested` | A type declared inside another type |
| `attribute T` | A declaration with an attribute of type `T`, or of a type deriving from it |
| `modifier M` | A declaration that writes the keyword `M` |
| `prefix`, `suffix`, `case`, `word` | A name of that shape. See [Names](names-and-files.md) |
| `file "G"` | A symbol declared in a document whose name matches. See [Files](names-and-files.md#files) |
| `custom Name` | A C# method in the analyzers project returns true. See [Custom code](custom.md) |
| `expression` | An occurrence inside an expression tree. See [Expression trees](#expression-trees) |
| `via M` | A conversion whose value is passed to a member matching `M`. See [Conversions](rules.md#conversions) |
| `any` | Anything |
| `in P` | A symbol inside, or attached to, a declaration matching `P`. See [`in` and `to`](#in-and-to) |
| `assembly Contoso.*` | A symbol declared in an assembly whose name matches. Not supported yet (NOSFY002) |

The operand of `derives`, `implements` and `returns` is a condition on its own: `derives Microsoft.AspNetCore.Mvc.ControllerBase`, `returns either …`, `implements MediatR.IRequestHandler<_, _>`. So are both sides of a [conversion](rules.md#conversions), `X as Y`, and the operand of `via`.

`implements` and `derives` take one condition, and `or` joins whole conditions, so `implements A or B` reads as `(implements A) or B`. Write `implements (A or B)` for a type that implements either. In a `require`, the first `implements` or `derives` can be what each declaration must have. See [require](rules.md#require).

### Symbol names

A dotted name without wildcards names a symbol, resolved like a C# `cref`: the longest prefix that names a type, then a member of that type. `System.DateTime.Now` is a property. A name that is no type or member may name a namespace.

- A type matches itself and the types that derive from it or implement it.
- A member matches itself and its overrides.
- A namespace matches itself, not the namespaces inside it. `in Contoso.Orders` covers those.
- A method name matches every overload. Narrow it with `parameters`: `System.Console.WriteLine parameters (string)`.
- A generic name's type arguments are types, `_` for any type, or type variables. See [Type arguments](#type-arguments).
- A single identifier is always a selector or a C# type keyword (`bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `nint`, `nuint`, `long`, `ulong`, `short`, `ushort`, `object`, `string`, `void`). A type outside any namespace needs `is`: `is Program`.
- A parenthesized condition right after a name, as in `System.Console.WriteLine(string)`, is an error that suggests `parameters (string)`.

### Type arguments

A generic name writes a type argument for each of its type parameters: a type, `_` for any type, or a type variable such as `$T`.

| Name | Matches |
|---|---|
| `MediatR.IRequestHandler<_, _>` | Every construction of the definition |
| `Contoso.IHandler<Contoso.Command, _>` | Constructions whose first argument is `Command` |
| `System.Collections.Generic.List<int>` | `List<int>` only |
| `Contoso.IHandler<System.Collections.Generic.List<_>>` | `IHandler<List<T>>` for any `T` |

- A type argument matches by identity. It doesn't match a type that derives from it or a conversion, so `IHandler<object>` doesn't match `IHandler<string>`. Nullable annotations don't count: `IHandler<string>` matches `IHandler<string?>`.
- The name as a whole matches as before: a class matches `implements IHandler<Command, _>` when it, a base class or an interface it extends implements a matching construction.
- A type parameter is a type argument of its own, so `IHandler<Command, _>` doesn't match `IHandler<TRequest, int>`.
- A C# type keyword stands for its `System` type, as in `List<int>`. A type argument can have type arguments of its own.
- A generic method's name takes its type arguments the same way: `System.Linq.Enumerable.Cast<int>` matches a call of `Cast<int>`.
- Only a name's last part may have type arguments other than `_`: `Task<_>.Result` names the property on every construction, and `Task<int>.Result` is not supported yet (NOSFY002). Nor are type arguments other than `_` after `attribute` or in a pattern with wildcards.
- The empty form, as in `IHandler<,>`, is an error that suggests `IHandler<_, _>`.
- A type variable, as in `$T`, works in a `require implements` or `require derives`, where the `implements` and `derives` conditions in `when` bind it and the occurrence uses it. See [Type variables](rules.md#type-variables). Anywhere else it is not supported yet (NOSFY002).
- The [example runner](examples.md#when-examples-run) checks that each type argument names a type.

### Name resolution

Names without wildcards (a dotted name, the operand of `is`, and the type after `attribute`) resolve like this:

- A name whose first part is an [alias](files.md#aliases) stands for the alias's namespace or type, followed by the rest of the name.
- Any other name is a full name.
- After `attribute`, the name may also resolve with `Attribute` appended to its last part, and only types deriving from `System.Attribute` count. As in C#, `attribute Flag` is ambiguous when both `Flag` and `FlagAttribute` are attribute types.
- C# keyword aliases (`void`, `bool`, `int`, `string`, `object`, …) resolve to their `System` types.

The [example runner](examples.md#when-examples-run) checks every name against the examples' compilation, in full when it starts with an alias. A name must resolve to a namespace, type or member. After `attribute`, it must resolve to exactly one attribute type. A name that doesn't resolve is NOSFY011, unless an [`assembly`](files.md#assemblies) provides it. With two attribute types, the generated analyzer matches both, since the code it analyzes may differ from the examples.

### Patterns

A dotted name with `*` or `**` parts is a glob over fully qualified names:

| Part | Matches |
|---|---|
| `*` | Exactly one dotted segment |
| `**` | Zero or more segments |

```text
**.Main
Contoso.**.Infrastructure
Contoso.**            Contoso and every namespace below it
```

- A glob matches full names. Its first part may be an [alias](files.md#aliases): with `alias Mvc Microsoft.AspNetCore.Mvc`, `Mvc.**` is `Microsoft.AspNetCore.Mvc.**`.
- A type doesn't match through its base types.
- Only namespaces, types and members have a full name. Parameters, locals, type parameters, local functions, lambdas and accessors never match.
- A constructor is named after its type (`**.Order.Order`). An explicit interface implementation is named after the member it implements.
- A part with a generic suffix (`IHandler<_, _>`) matches that arity only. A part without one matches the name at any arity.
- A lone `*` or `**` is an error that suggests `any`.
- The example runner doesn't check globs, since a glob that matches nothing in the examples may match the analyzed code. A glob under a name that an [`assembly`](files.md#assemblies) provides is checked when that assembly builds.

### Kinds

| Keyword | Holds for |
|---|---|
| `namespace` | A namespace |
| `type` | Every named type, nested ones included |
| `class` | A class, record classes included |
| `struct` | A struct, record structs included. Not enums, and not `System.Void`, so `returns struct` means a value |
| `interface`, `enum`, `delegate` | That kind of type |
| `record` | Record classes and record structs |
| `member` | A method, constructor, property, field or event |
| `method` | What a type declares as a method: operators, conversions, destructors and explicit interface implementations too. Not constructors, accessors, local functions or lambdas |
| `constructor` | Instance and static constructors |
| `property` | A property, indexers included |
| `field` | A field, consts and enum members included |
| `event` | An event |
| `parameter` | A parameter |
| `typeparam` | A generic type parameter, named after the XML doc tag |
| `local` | A local variable or local constant: `foreach`, `catch` and pattern variables included |
| `local_function` | A local function |

### Modifiers

A bare modifier tests what the symbol is, not which keywords its declaration writes:

| Keyword | Holds for |
|---|---|
| `abstract` | Can't be instantiated or called directly: abstract classes and members, and interfaces |
| `sealed` | Can't be derived from or overridden: sealed classes, structs, enums, delegates, and sealed overrides |
| `virtual` | Declared virtual. An interface member with a body is virtual too |
| `static` | Static classes, members, constructors and local functions, and consts. Never a namespace |
| `readonly` | Readonly fields, readonly structs and their members, readonly members of other structs, and properties without a setter (an init-only property has one) |
| `async` | Async methods, local functions and lambdas |
| `partial` | Types, methods and properties declared partial |
| `const` | Consts and constant locals |

So `not abstract` excludes interfaces.

Each accessibility keyword tests one part of the declared accessibility:

| Keyword | Holds for |
|---|---|
| `public` | `public` |
| `internal` | `internal`, `protected internal` |
| `protected` | `protected`, `protected internal`, `private protected` |
| `private` | `private`, `private protected` |

Combinations follow from AND, as in C#: `protected internal` and `private protected` match exactly those accessibilities.

`modifier M` tests the keyword as written: a struct is sealed, but doesn't write `sealed`. To test two keywords as written, repeat `modifier`: `modifier protected modifier internal`. `modifier` is the one condition that reads syntax.

### Relations

- `derives T`: only classes and records have a base class, so a kind test beside it adds nothing. Write `derives X`, not `class derives X`.
- `implements T`: an interface that the type, a base type or an interface it extends declares. A type parameter has its constraints' interfaces.
- `returns T`: constructors, destructors, events and types have no type to test.

### Parameters

`parameters (A, B)` holds for a method or indexer whose parameter types are exactly `A, B`, in order. `parameters contains (A)` needs each listed type among the parameters; a type listed twice must appear twice.

- A parameter matches its type as used or as declared, so `IEnumerable<_>` matches both `Join(string, IEnumerable<string>)` and `Join<T>(string, IEnumerable<T>)`.
- A listed type matches as a [type argument](#type-arguments) does: `IEnumerable<_>` matches each construction, and `IEnumerable<string>` only that one.
- An extension method's receiver is its first parameter, whether it is called as an extension or as a static method.
- `parameters contains ()` is an error.

## Declarations

`attribute T`, `modifier M`, name tests and `file` describe a declaration. On the line of `forbid`, `require` or `restrict` and the lines under it, outside `not`, `or`, `either` and `neither`, they make the occurrence an attribute, modifier, name or file (see [Occurrences](rules.md#occurrences)). Anywhere else, such as in `when`, under `not` or in a selector, they test a declaration:

```text
effect
    forbid attribute Audit
    when
        method
        not attribute Reviewed
```

To flag references to symbols that carry an attribute, name it in a selector:

```text
selector Audited
    attribute Audit

rule AUD001 "..."
    forbid Audited
```

## `in` and `to`

An effect's `in` or `to` takes the rest of its line and the lines indented under it. Those conditions test declarations, each on its own.

`in P`: the occurrence is inside, or attached to, a declaration that matches `P`: any of its containing declarations, namespaces included. A reference belongs to the innermost declaration it is written in or attached to:

- a parameter's type to the parameter
- a field's or local's type and initializer to that variable (`int a, b;` to the first)
- a base type or attribute to the declaration that lists it
- an accessor's body to its property or event

Lambdas are not declarations; their parameters are. The global namespace is not a declaration, so `in any` holds for anything inside a type or a named namespace.

`to P` belongs to `restrict`: the occurrence is allowed `in P`. See [restrict](rules.md#restrict).

Inside a selector, and inside the operand of `derives`, `implements`, `returns`, `as` and `via`, conditions test a symbol: `in P` means one of the symbol's containing declarations matches `P`. `to` is an error there.

## `when`

`when` is the last line of an `effect` block. Its conditions test the declaration that carries an attribute, modifier, name or file occurrence, or the declaration that a `require` asks for a relation:

```text
effect
    require modifier sealed
    in Contoso.Orders
    when
        class
        not abstract
```

A reference or conversion has no `when`: its conditions test the referenced symbol or the converted value's type, so they go with the occurrence, on the line of `forbid` or `restrict` or the lines under it. See [Occurrences](rules.md#occurrences).

## Expression trees

`expression` holds for an occurrence inside a lambda that the compiler converts to an expression tree: `Expression<TDelegate>`, `LambdaExpression` or another type deriving from `System.Linq.Expressions.Expression`. The lambda may enclose the occurrence at any depth, through other lambdas and query clauses. Code in an expression tree doesn't run as written: a LINQ provider such as Entity Framework Core translates it.

```text
forbid QueryOperator
    not expression
```

With `not expression`, the rule flags `db.Orders.Count()` and skips the `Count` in `db.Orders.Select(o => db.Lines.Count(l => l.OrderId == o.Id))`, which runs in the database. See [samples/EfCore.nosfy](../samples/EfCore.nosfy).

- `expression` tests where a reference or conversion occurs. In a selector, inside the operand of another condition, and in an effect whose occurrence is an attribute, modifier, name or file, it is an error.
- A lambda converted to a delegate is not an expression tree: `orders.Where(o => o.Lines.Any())` over a `List<Order>` runs as written. Inside a lambda that is an expression tree, it is part of that tree, so `expression` holds for what it contains.

## Selectors

A selector names a condition. Its lines all hold (AND).

````text
selector Handler
    implements MediatR.IRequestHandler<_, _>
    not abstract

    example ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

- A selector is used by its name, in an effect or another selector.
- Selectors may be declared in any order. Names are unique. A selector that refers to itself, directly or through other selectors, is an error at the reference that closes the loop. A reference to an undefined selector is an error.
- A selector tests the symbol in the position where it is used. In an effect, that is the referenced symbol, and the selector's `in` tests the declarations around that symbol, not around the reference.
- A selector's examples come after its conditions. See [Selector examples](examples.md#selector-examples).
- The generated analyzer has a field per selector, shared by every rule that uses it.
