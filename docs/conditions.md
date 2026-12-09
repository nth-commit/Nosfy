# Conditions

Conditions describe symbols and declarations. An effect's occurrence and clauses, and selectors, are made of them. A condition is a line of tests, refined by the lines indented under it.

```text
selector DataAccess
    either
        any Microsoft.EntityFrameworkCore.DbContext
        any System.Data.IDbConnection

rule ARCH001 "Controllers must not use data access directly"
    forbid reference DataAccess
        inside Controller
```

## Lines

| Form | Meaning |
|---|---|
| One test on a line | The test holds |
| Lines indented under a line | Each holds as well (AND). They refine the line above |
| `A or B or C` | One of them holds. Only between single tests, on one line: `System.Console or System.Diagnostics.Debug` |
| `not A` | `A` doesn't hold. `not` takes the one test after it: `not nested`, `type not nested` |
| `either`, and lines indented under it | At least one of the lines holds |
| `except`, and lines indented under it | None of the lines holds |

A line under an `either` or `except` line is one alternative. Lines indented under an alternative refine it (AND).

```text
require suffix="Async"
    on Awaitable
        except
            TestMethod
            **.Main
```

A keyword that takes a test may take `either` or `except`, and with it the lines under its line: `returns either`, `on either`, `not either`, `base except`. `either` and `except` can't be one side of `or`.

A line holds one test, an `or` chain of single tests, or tests that take no operand. See [Tests that share a line](#tests-that-share-a-line).

- Tests that take no operand share a line, and each holds: a kind, `[A]`, `modifier=`, `access=`, `file=` and the facets of one name. `type not nested`, `class not modifier=abstract access=public`, `[Xunit.Fact] method`.
- An `or` chain joins single tests: `System.DateTime.Now or System.DateTime.UtcNow`. A side of `or` can't be tests that share a line, since `method or property not modifier=static` would read two ways; write `either` with one alternative on each line.

A test that takes an operand (`base`, `any`, `returns`, `declared in`), a name or pattern, `custom`, and a selector name each go on a line of their own. Parentheses hold a [parameter list](#parameter-lists), and a name's facets after `not`: `not (prefix="I" capitalization=pascal_case)`. They group nothing else.

A `custom` test runs after the tests beside it, whatever order they are written in, so it sees only symbols they accept. Two `custom` tests keep their written order.

## Tests

| Test | Holds for |
|---|---|
| `Contoso.Orders.Order` | That symbol. See [Symbol names](#symbol-names) |
| `Contoso.**.Infrastructure` | A namespace, type or member whose full name matches. See [Patterns](#patterns) |
| `Handler` | The selector of that name. See [Selectors](#selectors) |
| `Mvc` | The namespace or type the [alias](files.md#aliases) stands for |
| `int`, `string`, … | That C# type |
| `WriteLine(string)`, `method(.., Order, ..)` | A method, constructor or indexer with those parameter types. See [Parameter lists](#parameter-lists) |
| `class`, `method`, … | A symbol of that kind. See [Kinds](#kinds) |
| `modifier=static` | A declaration that writes the keyword `static`. See [Modifiers and accessibility](#modifiers-and-accessibility) |
| `access=public` | A declaration that writes the keyword `public`. See [Modifiers and accessibility](#modifiers-and-accessibility) |
| `[Xunit.Fact] method access=public`, `type not nested` | Each test on the line holds. See [Tests that share a line](#tests-that-share-a-line) |
| `[T]` | A declaration with an attribute of type `T`, or of a type deriving from it |
| `base T` | A type with a base class or interface, at any depth, that matches `T`. See [Base types and `any`](#base-types-and-any) |
| `any T` | A symbol that matches `T`, or for which `base T` holds |
| `any` | Anything |
| `declared in P` | A symbol with a declaration around it that matches `P`. See [`declared in`](#declared-in) |
| `returns T` | A method whose return type, or a property, field, parameter or local whose type, matches `T` |
| `prefix=`, `suffix=`, `word=`, `capitalization=` | A name of that shape. See [Names](names-and-files.md) |
| `file="G"` | A symbol declared in a document whose name matches. See [Files](names-and-files.md#files) |
| `custom Name` | A C# method in the analyzers project returns true. See [Custom code](custom.md) |

The operand of `base`, `any`, `declared in` and `returns` is the rest of the line, as a [clause](#clauses)'s is: `base Microsoft.AspNetCore.Mvc.ControllerBase`, `returns either …`, `base class modifier=abstract`. So `base A or B` is `base (A or B)`, a type with either base, and `base A or base B` is an error that asks for one `base`. The innermost keyword takes the line: `not base A or B` is `not (base (A or B))`. To join a `base` test with another test by `or`, put the `base` test last: `B or base A`.

A `not` in the operand of `base`, `any` or `declared in` is an error, as `inside not` is. `base not X` would hold for almost every type, since `object` is a base that isn't X, and `declared in not X` for almost every symbol, since a namespace around it doesn't match. Write `not base X`, `not any X` or `not declared in X`. `returns` tests one type, so `returns not bool` is allowed.

### Symbol names

A dotted name without wildcards names a symbol, resolved like a C# `cref`: the longest prefix that names a type, then a member of that type. `System.DateTime.Now` is a property. A name that is no type or member may name a namespace.

- A type matches itself only. `any T` adds the types that derive from it or implement it: `any System.IO.Stream`.
- A member matches itself and its overrides. An interface member also matches its implementations, implicit or explicit, so `System.IDisposable.Dispose` matches `Connection.Dispose` in a class that implements `IDisposable`. A method that happens to share the name, in a class that doesn't implement the interface, doesn't match.
- A namespace matches itself, not the namespaces inside it. `Contoso.Orders.**` covers those, and so does `declared in Contoso.Orders` for the symbols in them.
- A method name matches every overload, generic ones included: `System.Linq.Enumerable.Cast` covers `Cast<T>`. A method name stands for its group of overloads, while a type name stands for one type, so only a type name without type arguments leaves the generic ones out. Narrow a method with a parameter list, `System.Console.WriteLine(string)`, or type arguments: `Cast<_>` is the overloads with one, and `Cast<int>` that construction.
- A name without type arguments is the type without them: `System.Threading.Tasks.Task` isn't `Task<int>`, and NOSFY014 warns about it. `System.Threading.Tasks.Task<..>` covers every arity, and `any System.Threading.Tasks.Task` covers them too, as `Task<T>` derives from `Task`, with the types derived from either. A name that only generic types have, as `System.Collections.Generic.List`, names nothing, and the example runner asks for `List<_>` or `List<..>` (NOSFY011). A generic name's type arguments are tests of one type each. See [Type arguments](#type-arguments).
- A single identifier is a selector, an alias or a C# type keyword (`bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `nint`, `nuint`, `long`, `ulong`, `short`, `ushort`, `object`, `string`, `void`). A type outside any namespace needs an alias: `alias Entry = Program`, then `Entry`.

### Type arguments

A generic name writes a type argument for each of its type parameters. Each one is a test of one type:

| Type argument | Matches |
|---|---|
| `Contoso.Command` | That type, by identity |
| `any Contoso.Command` | That type, or one that derives from it or implements it |
| `_` | Any type |
| `..` | Any run of type arguments, none included, as in a [parameter list](#parameter-lists) |
| `$T` | Any type, bound to `$T`. See [Type variables](rules.md#type-variables) |

| Name | Matches |
|---|---|
| `MediatR.IRequestHandler<_, _>` | Every construction of the definition |
| `Contoso.IHandler<Contoso.Command, _>` | Constructions whose first argument is `Command` |
| `System.Collections.Generic.List<int>` | `List<int>` only |
| `Contoso.IHandler<System.Collections.Generic.List<_>>` | `IHandler<List<T>>` for any `T` |
| `System.Action<..>` | `Action` and every `Action<…>` |
| `System.Func<.., bool>` | Every `Func` whose last type argument is `bool` |
| `System.Action<_, ..>` | Every `Action<…>` with one type argument or more |

- A type argument written as a name matches by identity. It doesn't match a type that derives from it or a conversion, so `IHandler<object>` doesn't match `IHandler<string>`; `IHandler<any object>` does. Nullable annotations don't count: `IHandler<string>` matches `IHandler<string?>`.
- The name as a whole matches as any name does: a class has `base IHandler<Command, _>` when it, a base class or an interface it extends implements a matching construction.
- A type parameter is a type argument of its own, so `IHandler<Command, _>` doesn't match `IHandler<TRequest, int>`.
- A C# type keyword stands for its `System` type, as in `List<int>`. A type argument can have type arguments of its own.
- A single identifier in a type argument is a C# type keyword, an alias or a type outside any namespace. Selectors don't apply there.
- A generic method's name takes its type arguments the same way: `System.Linq.Enumerable.Cast<int>` matches a call of `Cast<int>`, and `Cast<_>` the overloads with one type parameter. `Cast<..>` is every overload, as `Cast` is.
- Only a name's last part may have type arguments other than `_`: `Task<_>.Result` names the property on every construction, and `Task<int>.Result` is not supported yet (NOSFY002). Nor are type arguments other than `_` on an attribute type or in a pattern with wildcards.
- `..` matches any run of type arguments, as it matches parameters in a parameter list, so `X<..>` matches X with no type arguments too. It works on a name's last part only, and not beside a type variable, on an attribute type or in a pattern with wildcards (NOSFY002).
- The empty form, as in `IHandler<,>`, is an error that suggests `IHandler<_, _>`.
- A type variable, as in `$T`, works in a `require base`, where the `base` lines under `on` bind it and the occurrence uses it. See [Type variables](rules.md#type-variables). Anywhere else it is not supported yet (NOSFY002).
- The [example runner](examples.md#when-examples-run) checks that each type argument names a type.

### Name resolution

Names without wildcards (a dotted name, a name in a type argument or a parameter list, and the type in brackets, as in `[T]`) resolve like this:

- A name whose first part is an [alias](files.md#aliases) stands for the alias's namespace or type, followed by the rest of the name. An alias on its own stands for the whole name.
- Any other name is a full name.
- In brackets, the name may also resolve with `Attribute` appended to its last part, and only types deriving from `System.Attribute` count. As in C#, `[Flag]` is ambiguous when both `Flag` and `FlagAttribute` are attribute types.
- C# keyword aliases (`void`, `bool`, `int`, `string`, `object`, …) resolve to their `System` types.

The [example runner](examples.md#when-examples-run) checks every name against the examples' compilation, in full when it starts with an alias. A name must resolve to a namespace, type or member. In brackets, it must resolve to exactly one attribute type. A name that doesn't resolve is NOSFY011, unless an [`assembly`](files.md#assemblies) provides it. With two attribute types, the generated analyzer matches both, since the code it analyzes may differ from the examples.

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

- A glob matches full names. Its first part may be an [alias](files.md#aliases): with `alias Mvc = Microsoft.AspNetCore.Mvc`, `Mvc.**` is `Microsoft.AspNetCore.Mvc.**`.
- A type doesn't match through its base types.
- Only namespaces, types and members have a full name. Parameters, locals, type parameters, local functions, lambdas and accessors never match.
- A constructor is named after its type (`**.Order.Order`). An explicit interface implementation is named after the member it implements.
- A part with a generic suffix (`IHandler<_, _>`) matches that arity only. A part without one matches the name at any arity.
- A lone `*` or `**` is an error that suggests `any`.
- The example runner doesn't check globs, since a glob that matches nothing in the examples may match the analyzed code. A glob under a name that an [`assembly`](files.md#assemblies) provides is checked when that assembly builds.

### Parameter lists

A parameter list follows a name or a declaration header: `System.Console.WriteLine(string)`, `method(.., Contoso.Order, ..)`. It holds for a method, constructor, local function or indexer whose parameter types are exactly those listed, in order. `..` stands for any run of parameters, including none.

| Written | Holds for |
|---|---|
| `WriteLine(string)` | `WriteLine` with one `string` parameter |
| `WriteLine()` | `WriteLine` with no parameters |
| `Join(.., char, ..)` | `Join` with a `char` parameter anywhere |
| `method(Contoso.Order, ..)` | A method whose first parameter is an `Order` |

- Each entry is a type name or `..`. A C# type keyword stands for its `System` type.
- A parameter matches its type as used or as declared, so `IEnumerable<_>` matches both `Join(string, IEnumerable<string>)` and `Join<T>(string, IEnumerable<T>)`.
- A listed type matches as a [type argument](#type-arguments) does: `IEnumerable<_>` matches each construction, and `IEnumerable<string>` only that one. `_` on its own is an error: a parameter list names each type.
- An extension method's receiver is its first parameter, whether it is called as an extension or as a static method.
- `(.., A, .., B, ..)` needs `A` before `B`. For two types in either order, write two lines: `method(.., A, ..)`, then `method(.., B, ..)` under it.
- `(..)` holds for every parameter list, so it is an error.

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
| `type_parameter` | A generic type parameter |
| `local` | A local variable or local constant: `foreach`, `catch` and pattern variables included |
| `local_function` | A local function |
| `nested` | A type declared inside another type |

### Modifiers and accessibility

`modifier=K` holds for a declaration that writes the keyword `K`. The keywords are `static`, `abstract`, `sealed`, `virtual`, `override`, `async`, `readonly`, `partial` and `const`. A keyword that C# implies doesn't count:

- A const doesn't write `static`. Write `modifier=static|const` for both.
- A struct, enum or delegate doesn't write `sealed`.
- An interface and its members don't write `abstract`, and an interface member with a body doesn't write `virtual`.
- A readonly struct's members, and a property without a setter, don't write `readonly`.

A symbol from a referenced assembly has no declaration to read. It writes a keyword when the compiler records it and C# doesn't imply it, by the list above. `async` and `partial` don't survive compilation, so they never hold for one. A member the compiler generates in source writes no keyword, so no `modifier=` value holds for it.

`access=A` holds for a declaration that writes the accessibility keywords `A`. The values are `public`, `internal`, `protected`, `private`, `private_protected`, `protected_internal` and `none`. Each matches those keywords alone: `access=internal` doesn't hold for `protected internal`. `access=none` holds for a declaration that writes no accessibility keyword, whatever C# makes of it: a member without one, which is private, a top-level type without one, which is internal, an interface member, and every parameter, local and namespace. For what C# makes private, write `access=private|none`.

A symbol from a referenced assembly writes the accessibility the compiler records, except where C# implies it: an interface or enum member's `public`, and an accessor's when it is its property's. A member the compiler generates in source, such as a default constructor or a record's `Equals`, writes nothing: no `access=` value holds for it, not even `access=none`.

Both tests check the code as it is written, so a rule says what a reader sees on the declaration. See [What Nosfy describes](architecture.md#what-nosfy-describes).

Both take alternatives with `|`: `modifier=static|const`, `access=internal|private`. Either holds when one of the alternatives does.

### Tests that share a line

A kind, an attribute, `modifier=`, `access=`, `file=` and the facets of one name may share a line, in any order, and each holds:

```text
[Xunit.Fact] method access=public
field access=private modifier=static modifier=readonly
class not modifier=abstract access=public
type not nested
interface prefix="I" capitalization=pascal_case file="I*.cs"
```

`not` takes the one test after it: `not class access=public` holds for a public symbol that isn't a class. A name's facets are one test, since the capitalization is checked after the prefix comes off, so they stand side by side. A `not` before several of them takes them in parentheses: `type not (prefix="I" capitalization=pascal_case)`. Without the parentheses it is an error, since it would read as negating the first facet alone. `not prefix="I"`, with one facet, needs none. `not (prefix="I" suffix="Impl")` excludes names with both. To exclude names with either, put each `not` on a line of its own, since a line holds one name test. Docs and samples write attributes first, then the kind, then `key=` tests, as in `[Xunit.Fact] method access=public`.

A parameter list may follow the last test, and goes with it: `access=public method(.., System.Threading.CancellationToken)`. Anything else, such as a name, goes on a line of its own under it.

### Base types and `any`

- `base T` holds for a type with a base class or interface, at any depth, that matches `T`. A type isn't its own base.
- Each base type is tested on its own, so `base abstract class` holds for a type with an abstract base class, and `base declared in Contoso.Zoo` for one with a base type declared there.
- Interfaces count when the type, a base type or an interface it extends declares them. A type parameter has its constraints as bases.
- Every class, struct, enum and delegate has `object` as a base class, through `System.ValueType`, `System.Enum` or `System.Delegate` where it has those, so `base class` holds for structs, enums and delegates too. Add `class` on its own line where the kind matters.
- `any T` holds for `T` itself, or where `base T` holds: `any System.IO.Stream` is `Stream` and every type deriving from it. `any` alone holds for anything.
- In a `require`, `base T` can be what each declaration must have. See [require](rules.md#require).

### `declared in`

`declared in P` holds for a symbol with a declaration around it, up to its namespaces, that matches `P`. The symbol itself doesn't count.

```text
selector OrderParameters
    parameter
    declared in constructor
        declared in Contoso.Orders
```

- `declared in Contoso.Orders` holds for the types and members of `Contoso.Orders` and of the namespaces inside it.
- `not declared in any`, under `type`, holds for a top-level type.
- `declared in` tests a symbol. To test where an occurrence is written, use the [`inside` clause](#clauses).

### `returns`

`returns T` holds for a method whose return type, or a property, field, parameter or local whose type, matches `T`. A type name is exact, so `returns any System.Collections.IEnumerable` is needed for strings, arrays and lists. Constructors, destructors, events and types have no type to test.

## Declarations

`[T]`, `modifier=K`, `access=A`, name facets, `file=` and `base T` describe a declaration. On the line of `forbid` or `require` they are the [occurrence](rules.md#occurrences): what the rule flags, alone on that line. Anywhere else, such as on an `on` line, under `not` or in a selector, they test a declaration:

```text
forbid [Contoso.Audit]
    on method
        not [Contoso.Reviewed]
```

To flag references to symbols that carry an attribute, test the attribute in the reference, or name it in a selector:

```text
selector Audited = [Contoso.Audit]

rule AUD001 "Audited code is called through its facade"
    forbid reference Audited
        outside Contoso.Facade
```

## Clauses

Clauses go on lines of their own under the verb, at the occurrence's indentation, and say where the occurrence is. Each takes the tests on its line and the lines indented under it. See [Effects](rules.md#effects).

| Clause | Holds when |
|---|---|
| `on D` | The declaration that owns the flagged part matches `D`. Only for an attribute, modifier, name, file or base type occurrence. A `require` needs it. Without it, a `forbid` flags the part on any declaration that can have it |
| `inside P` | A declaration around the occurrence matches `P`, at any depth |
| `outside P` | No declaration around the occurrence matches `P` |
| `via M` | The value is an argument of a method, constructor, indexer or delegate matching `M`. Only for a reference or conversion |
| `not via M` | It isn't |
| `where custom M` | A C# method that takes the occurrence returns true. Only for a reference. See [Custom code](custom.md) |

```text
require modifier=sealed
    on class
        not modifier=abstract
    inside Contoso.Orders

forbid reference System.Console
    inside method
        not modifier=static
    outside **.Main
```

`not` goes before `via` only. `not inside P` is an error that suggests `outside P`, and `not outside P` one that suggests `inside P`. `inside not P` would hold inside any declaration that doesn't match `P`, such as a namespace around the occurrence, so it is an error that suggests `outside P`. Likewise, `outside not P` would need every declaration around the occurrence to match `P`, so it is an error that suggests `inside P`.

### `inside` and `outside`

`inside P` holds when the occurrence is inside, or attached to, a declaration that matches `P`: any of the declarations around it, namespaces included. A reference belongs to the innermost declaration it is written in or attached to:

- a parameter's type to the parameter
- a field's or local's type and initializer to that variable (`int a, b;` to the first)
- a base type or attribute to the declaration that lists it
- an accessor's body to its property or event

For an attribute, modifier, name or file occurrence, the declaration that owns the part counts as around it. Lambdas are not declarations; their parameters are. The global namespace is not a declaration, so `inside any` holds for anything inside a type or a named namespace.

`outside P` holds where `inside P` doesn't. For two places, join them with `or`: `outside Contoso.**.Composition or Infrastructure`. A rule that allowed infrastructure to use infrastructure names it there.

A selector tests a symbol on its own, so a clause in a selector is an error. To test the declarations around a symbol, write [`declared in`](#declared-in).

### Expression trees

`inside expression` holds for an occurrence inside a lambda that the compiler converts to an expression tree: `Expression<TDelegate>`, `LambdaExpression` or another type deriving from `System.Linq.Expressions.Expression`. The lambda may enclose the occurrence at any depth, through other lambdas and query clauses. Code in an expression tree doesn't run as written: a LINQ provider such as Entity Framework Core translates it. `outside expression` holds everywhere else.

```text
forbid reference QueryOperator
    outside expression
```

With `outside expression`, the rule flags `db.Orders.Count()` and skips the `Count` in `db.Orders.Select(o => db.Lines.Count(l => l.OrderId == o.Id))`, which runs in the database. See [samples/EfCore.nosfy](../samples/EfCore.nosfy).

- `expression` tests where a reference or conversion occurs, so it follows `inside` or `outside`, on its own on that line. Anywhere else, and in an effect whose occurrence is an attribute, modifier, name or file, it is an error.
- A lambda converted to a delegate is not an expression tree: `orders.Where(o => o.Lines.Any())` over a `List<Order>` runs as written. Inside a lambda that is an expression tree, it is part of that tree, so `inside expression` holds for what it contains.

## Selectors

A selector names a test. Its test follows `=` on one line, or its lines are indented under it and all hold (AND).

````text
selector EntryPoint = class modifier=static

selector Handler
    base MediatR.IRequestHandler<_, _>
    not modifier=abstract

    example ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

- A selector written with `=` has one line of tests, and only examples under it. For more lines, leave out the `=`.
- A selector is used by its name, wherever a test goes: in an occurrence, a clause or another selector.
- Selectors may be declared in any order. Names are unique, and aliases share them. A selector can't have the name of a type or namespace the examples see, since the name would mean two things (NOSFY011). A selector that refers to itself, directly or through other selectors, is an error at the reference that closes the loop. A reference to an undefined selector is an error.
- A selector tests the symbol in the position where it is used. In a reference, that is the referenced symbol, and the selector's `declared in` tests the declarations around that symbol, not around the reference.
- A clause in a selector is an error: a selector tests a symbol on its own. To test the declarations around it, write `declared in`.
- A selector's examples come after its tests. See [Selector examples](examples.md#selector-examples).
- The generated analyzer has a field per selector, shared by every rule that uses it.
