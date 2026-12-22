# Conditions

Conditions describe symbols and declarations. A clause line names which declarations, a `where` line says what they must satisfy, a selector names a set of filters, and a typeset names a set of types.

```text
typeset DataAccess = any(Microsoft.EntityFrameworkCore.DbContext)|any(System.Data.IDbConnection)

rule ARCH001 "Controllers must not use data access directly"
    forbid reference DataAccess
        inside Controller
```

## Filters

A filter is `key=value`, or a declared [selector](#selectors)'s name alone, as in `where Controller`. Filters go after `where`, in a selector's body, and after `=` in a selector written on one line. Filters that share a line each hold:

| Key | Holds when the subject | Value |
|---|---|---|
| `is=` | Matches the value | A [symbol test](#symbol-tests) |
| `attribute=` | Carries an attribute matching the value | A type test. See [Attributes](#attributes) |
| `modifier=` | Writes the keyword | Keywords. See [Modifiers and accessibility](#modifiers-and-accessibility) |
| `access=` | Has the accessibility | Keywords. See [Modifiers and accessibility](#modifiers-and-accessibility) |
| `name_prefix=`, `name_suffix=`, `name_word=`, `name_case=` | Has a name that matches | Strings, keywords. See [Names](names-and-files.md) |
| `file=` | Is declared in a document whose name matches | Globs. See [Files](names-and-files.md#files) |
| `return=` | Is a method, local function or delegate whose return type matches | A type test. See [`return=` and `type=`](#return-and-type) |
| `type=` | Is a property, field, parameter, local or event whose type matches | A type test. See [`return=` and `type=`](#return-and-type) |
| `base=` | Has a base class or interface, at any depth, that matches | A type test. See [Base types and `any()`](#base-types-and-any) |
| `declared_in=` | Is declared in a namespace or type that matches | A symbol test. See [`declared_in=`](#declared_in) |
| `parameters=` | Has a parameter list that matches | A parameter list. See [Parameter lists](#parameter-lists) |
| `custom=` | Passes the C# method | A method name. See [Custom code](custom.md) |

```text
where is=method access=public modifier=async
where is=Contoso.Infrastructure.*
where is=any(System.Exception)
where Controller
where attribute=Xunit.Fact|any(NUnit.Framework.TestAttribute)
where type=bool
where return=any(System.Threading.Tasks.Task)
where parameters=(.., System.Threading.CancellationToken)
where declared_in=Contoso.**.Infrastructure|Contoso.Legacy.*
where custom=InAsyncCode
```

- A key tests the subject. A function tests a symbol or type inside a value: `where base=System.Exception` tests the declaration, and `where return=base(System.Exception)` tests its return type.
- `not` before a filter negates that filter: `where not is=nested`, `where access=private not modifier=static|const`.
- Two filters with one key each hold: `attribute=A attribute=B` requires both, as two `modifier=` filters do.
- The facets of a name on a line, on the lines of a selector, or on the `where` lines that test one subject, are one test of the name, since the prefix comes off before the capitalization is checked: `name_prefix="I" name_case=pascal_case`. So `where name_prefix="I"` and `where name_case=pascal_case` on two lines under `on class` reject `Item`, as on one line. The `where` lines under one clause test one subject, and so do the unindented ones. A `not where` line stands alone. A `not` before a facet negates that facet alone, so `where not name_prefix="Legacy" not name_suffix="Old"` excludes names with either.
- A name alone is a declared selector's: `where Controller` means `where is=Controller`. A [typeset](#typesets)'s name alone is an error that suggests `is=`: `where is=Entity`. Any other bare word is an error that suggests the key it needs: `where class` suggests `is=class`, `where static` suggests `modifier=static`, and `where System.Exception` suggests `is=System.Exception`. A name that no selector has is an error that says so.
- A `custom=` filter runs after the filters beside it, whatever order they are written in, so it sees only symbols they accept. Two `custom=` filters keep their written order.

### Lines

| Written | Holds when |
|---|---|
| Filters on one line | Each holds |
| Several `where` lines, or several lines of a selector | Each holds (AND) |
| `A or B` | One of them holds |
| `where not F` | `F` doesn't hold |
| `not where F G` | The line as a whole doesn't hold: the subject fails `F` or fails `G` |

A `where` line, and a selector's line of filters, have no lines indented under them: more filters go on the same line or on a line of their own, which also holds. A line indented under one is an error that says so.

`not` in a line of filters negates the filter after it. `not where` negates the whole line:

| Written | Holds when |
|---|---|
| `where not is=class modifier=abstract` | The subject isn't a class, and it is abstract |
| `not where is=class modifier=abstract` | The subject isn't an abstract class |

With one filter on the line, the two mean the same: `not where is=nested` and `where not is=nested`. The docs write `where not` for a single filter. Several `not where` lines each hold, so each excludes what it matches:

```text
require name_suffix="Async"
    on Awaitable
    not where is=TestMethod|**.Main
```

### `or` between filters

`or` joins filters on a line: `where declared_in=Contoso.Api.** or base=Mvc.ControllerBase`. `|` joins alternatives of one key's value, and `or` joins different filters.

- Each side of `or` is one filter. A line with `or` and another filter beside it, as in `where is=method or is=property access=public`, is an error that suggests a selector for each alternative: it would read two ways.
- `or` binds the whole line, so `not where A or B` holds when neither A nor B does, and `where not A or B` holds when A doesn't or B does.
- Alternatives of one key may use either form. `where is=method or is=property` means the same as `where is=method|property`; the docs write `|`.
- A `custom=` that takes a `Reference` can't be a side of `or`. See [Custom code](custom.md).

### Values

A `key=` value has no spaces outside brackets. `return=any System.Threading.Tasks.Task` is an error that suggests `any(System.Threading.Tasks.Task)`, and so are spaces around `=` and `|`. Inside `<…>` and `(…)`, spaces are allowed, so `IHandler<$T, _>` and `parameters=(.., char, ..)` keep their usual spelling.

A long value goes on lines of its own. After a key's `=` at the end of a line, each line of the value starts with `|`, indented deeper than the line the key is on. A line may hold several alternatives:

```text
selector QueryOperator = is=
    |Queryable.First
    |Queryable.FirstOrDefault
    |Queryable.Min|Queryable.Max
```

In a selector written with `=`, as above, the lines after the value are its examples. A value may also continue after a line that ends with `|`, as in `is=Queryable.First|` with `Queryable.Single` on the next line. These are the only line breaks inside a value:

- The lines of a value are at one indentation, deeper than the line it starts on.
- One `|` goes between two alternatives: a line that ends with `|` followed by a line that starts with `|` is an error.
- A key's `=` at the end of a line with no `|` lines under it is an error, and so is a `|` before the first alternative on one line, as in `is=|A`.

- A continuation line at any other indentation is an error.
- A `|` at the end of the last line of a rule or selector is an error: the value is missing an alternative.

## Symbol tests

One grammar tests a symbol or a type wherever a value holds one: `is=`, `attribute=`, `return=`, `type=`, `base=` and `declared_in=` values, type arguments, parameter list entries, a typeset's value, the subjects of `forbid reference` and `forbid nameof`, both sides of a conversion, and clause lines.

| Form | Holds for a symbol that |
|---|---|
| `Contoso.Orders.Order` | Is that symbol. See [Symbol names](#symbol-names) |
| `Contoso.**.Infrastructure` | Is a namespace, type or member whose full name matches. See [Patterns](#patterns) |
| `A\|B` | Matches A or B |
| `any(T)` | Is T or derives from it. See [Base types and `any()`](#base-types-and-any) |
| `base(T)` | Derives from T or implements it, at any depth, and is not T |
| `not(T)` | Doesn't match T |
| `declared_in(P)` | Is declared in a namespace or type matching P |
| `any` | Is anything. In a type argument or a parameter list, write `_` |
| `_` | Is any type, in a type argument or a parameter list. Elsewhere, write `any` |
| `$T` | Is any type, bound to `$T`, where a type variable may bind. See [Type variables](rules.md#type-variables) |
| `class`, `method`, `nested`, … | Is of that kind. See [Kinds](#kinds) |
| `Handler` | Matches the selector of that name. See [Selectors](#selectors). Alone, it is also a filter: `where Handler` |
| `Entity` | Is a type in the typeset of that name. See [Typesets](#typesets) |
| `Mvc` | Is the namespace or type the [alias](files.md#aliases) stands for |
| `int`, `string`, … | Is that C# type |
| `WriteLine(string)` | Is a method, constructor or indexer with those parameter types. See [Parameter lists](#parameter-lists) |

A type test is a symbol test in a position that tests a type: `attribute=`, `return=`, `type=`, `base=`, type arguments, parameter list entries, a typeset's value and the sides of a conversion. There, a member name or member kind, such as `method`, is an error.

- A selector name is a whole value or one alternative of it: `is=Controller|Handler`. On its own, write it without `is=`: `where Controller`. It also stands alone on an occurrence's or a clause's line: `forbid reference DataAccess`, `inside Controller`. Inside `<…>` and in a parameter list it is an error; a typeset goes there.
- A typeset name goes wherever a type test goes, inside `<…>` and parameter lists too: `Contoso.IHandler<Entity>`, `parameters=(.., Entity, ..)`, `forbid reference DataAccess`, `inside Entity`. After `where`, write it after `is=`: `where is=Entity`.
- `not(T)` inside a value negates that alternative: `IHandler<not(string)>`. Before a whole filter, the docs write `not` before the filter: `where not is=class`.
- `base(not(T))`, `any(not(T))` and `declared_in(not(T))` are errors. `base(not(X))` would hold for almost every type, since `object` is a base that isn't X, and `declared_in(not(X))` for almost every symbol, since a namespace around it doesn't match. Write `not(base(X))`, `not(any(X))` or `not(declared_in(X))`. For the same reason, `base=not(X)` and `declared_in=not(X)` are errors that suggest `not base=X` and `not declared_in=X`. `attribute=not(X)` is an error too: it would hold for a symbol that carries any other attribute, so it suggests `not attribute=X`. `return=` tests one type, so `return=not(bool)` is allowed.
- `any(any(T))` is an error that suggests `any(T)`, which takes the same types. The same goes for an `any()` among alternatives: for `any(A|any(B))`, write `any(A|B)`.
- `declared_in()` inside a type argument or a parameter list is not supported yet (NOSFY002).
- Tests nest at most 16 levels deep. `not` before a filter, a function, a type argument and a parameter list each count as one level. A deeper test is a syntax error (NOSFY001).

### Symbol names

A dotted name without wildcards names a symbol, resolved like a C# `cref`: the longest prefix that names a type, then a member of that type. `System.DateTime.Now` is a property. A name that is no type or member may name a namespace.

- A type matches itself only. `any(T)` adds the types that derive from it or implement it: `any(System.IO.Stream)`.
- A member matches itself and its overrides. An interface member also matches its implementations, implicit or explicit, so `System.IDisposable.Dispose` matches `Connection.Dispose` in a class that implements `IDisposable`. A method that happens to share the name, in a class that doesn't implement the interface, doesn't match.
- A namespace matches itself, not the namespaces inside it. `Contoso.Orders.**` covers those, and so does `declared_in=Contoso.Orders` for the symbols in them.
- A method name matches every overload, generic ones included: `System.Linq.Enumerable.Cast` covers `Cast<T>`. A method name stands for its group of overloads, while a type name stands for one type, so only a type name without type arguments leaves the generic ones out. Narrow a method with a parameter list, `System.Console.WriteLine(string)`, or type arguments: `Cast<_>` is the overloads with one, and `Cast<int>` that construction.
- A name without type arguments is the type without them: `System.Threading.Tasks.Task` isn't `Task<int>`, and NOSFY014 warns about it. `System.Threading.Tasks.Task<..>` covers every arity, and `any(System.Threading.Tasks.Task)` covers them too, as `Task<T>` derives from `Task`, with the types derived from either. A name that only generic types have, as `System.Collections.Generic.List`, names nothing, and the example runner asks for `List<_>` or `List<..>` (NOSFY011). A generic name's type arguments are type tests. See [Type arguments](#type-arguments).
- A single identifier is a selector, a typeset, an alias or a C# type keyword (`bool`, `byte`, `sbyte`, `char`, `decimal`, `double`, `float`, `int`, `uint`, `nint`, `nuint`, `long`, `ulong`, `short`, `ushort`, `object`, `string`, `void`). A type outside any namespace needs an alias: `alias Entry = Program`, then `Entry`.

### Type arguments

A generic name writes a type argument for each of its type parameters. Each one is a type test:

| Type argument | Matches |
|---|---|
| `Contoso.Command` | That type, by identity |
| `any(Contoso.Command)` | That type, or one that derives from it or implements it |
| `int\|long` | Either type |
| `not(string)` | Any type but `string` |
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

- A type argument written as a name matches by identity. It doesn't match a type that derives from it or a conversion, so `IHandler<object>` doesn't match `IHandler<string>`; `IHandler<any(object)>` does. Nullable annotations don't count: `IHandler<string>` matches `IHandler<string?>`.
- The name as a whole matches as any name does: a class has `base=IHandler<Command, _>` when it, a base class or an interface it extends implements a matching construction.
- A type parameter is a type argument of its own, so `IHandler<Command, _>` doesn't match `IHandler<TRequest, int>`.
- A C# type keyword stands for its `System` type, as in `List<int>`. A type argument can have type arguments of its own.
- A single identifier in a type argument is a C# type keyword, a typeset, an alias or a type outside any namespace. Selectors don't apply there. A typeset stands for its value: `IHandler<Entity>` is `IHandler<Contoso.Order|Contoso.Line>` for `typeset Entity = Contoso.Order|Contoso.Line`.
- A generic method's name takes its type arguments the same way: `System.Linq.Enumerable.Cast<int>` matches a call of `Cast<int>`, and `Cast<_>` the overloads with one type parameter. `Cast` alone is every overload, so `Cast<..>` is an error (NOSFY011) that asks to leave out `<..>`. `..` beside other type arguments stays: `Cast<.., int>`.
- Only a name's last part may have type arguments other than `_`: `Task<_>.Result` names the property on every construction, and `Task<int>.Result` is not supported yet (NOSFY002). Nor are type arguments other than `_` on an attribute type or in a pattern with wildcards.
- `..` matches any run of type arguments, as it matches parameters in a parameter list, so `X<..>` matches X with no type arguments too. It works on a name's last part only, and not on an attribute type or in a pattern with wildcards (NOSFY002). A type variable may stand beside it: `require base Contoso.IHandler<$T, ..>` is `IHandler<$T>`, `IHandler<$T, _>` and every longer arity.
- The empty form, as in `IHandler<,>`, is an error that suggests `IHandler<_, _>`.
- A type variable, as in `$T`, is a whole type argument. It binds in a `base=` filter in a `where` of the `on` of a `require base`, and the occurrence uses it. See [Type variables](rules.md#type-variables). Anywhere else it is not supported yet (NOSFY002).
- The [example runner](examples.md#when-examples-run) checks that each type argument names a type.

### Name resolution

Names without wildcards (a dotted name, a name in a type argument or a parameter list, and an `attribute=` value) resolve like this:

- A name whose first part is an [alias](files.md#aliases) stands for the alias's namespace or type, followed by the rest of the name. An alias on its own stands for the whole name.
- Any other name is a full name.
- In an `attribute=` value, the name may also resolve with `Attribute` appended to its last part, and only types deriving from `System.Attribute` count. As in C#, `attribute=Flag` is ambiguous when both `Flag` and `FlagAttribute` are attribute types.
- C# keyword aliases (`void`, `bool`, `int`, `string`, `object`, …) resolve to their `System` types.

The [example runner](examples.md#when-examples-run) checks every name against the examples' compilation, in full when it starts with an alias. A name must resolve to a namespace, type or member. In an `attribute=` value, it must resolve to exactly one attribute type. A name that doesn't resolve is NOSFY011, unless an [`assembly`](files.md#assemblies) provides it. With two attribute types, the generated analyzer matches both, since the code it analyzes may differ from the examples.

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

A parameter list follows a name, as in `System.Console.WriteLine(string)`, or is the value of `parameters=`, as in `where is=method parameters=(.., Contoso.Order, ..)`. It holds for a method, constructor, local function or indexer whose parameter types are exactly those listed, in order. `..` stands for any run of parameters, including none.

| Written | Holds for |
|---|---|
| `WriteLine(string)` | `WriteLine` with one `string` parameter |
| `WriteLine()` | `WriteLine` with no parameters |
| `Join(.., char, ..)` | `Join` with a `char` parameter anywhere |
| `parameters=(Contoso.Order, ..)` | A member whose first parameter is an `Order` |
| `parameters=(.., char\|string, ..)` | A member with a `char` or `string` parameter anywhere |
| `parameters=(any(System.IO.Stream))` | A member with one parameter, a `Stream` or a type deriving from it |

- Each entry is a type test or `..`. A C# type keyword stands for its `System` type. `_` is any one parameter.
- A kind of member, such as `method`, is an error in an entry. A selector is an error too. A typeset stands for its value: `parameters=(.., Entity, ..)`.
- A parameter matches its type as used or as declared, so `IEnumerable<_>` matches both `Join(string, IEnumerable<string>)` and `Join<T>(string, IEnumerable<T>)`.
- A listed type matches as a [type argument](#type-arguments) does: `IEnumerable<_>` matches each construction, and `IEnumerable<string>` only that one.
- An extension method's receiver is its first parameter, whether it is called as an extension or as a static method.
- `(.., A, .., B, ..)` needs `A` before `B`. For two types in either order, write two filters: `parameters=(.., A, ..) parameters=(.., B, ..)`.
- `(..)` holds for every parameter list, so it is an error.
- `ref`, `out`, `in` and `params` can't be tested yet.

### Kinds

| Keyword | Holds for |
|---|---|
| `namespace` | A namespace |
| `type` | Every named type, nested ones included |
| `class` | A class, record classes included |
| `struct` | A struct, record structs included. Not enums, and not `System.Void`, so `return=struct` means a value |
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

`access=A` holds for a declaration whose accessibility, as C# works it out, is `A`, defaults included. The values are `public`, `internal`, `protected`, `private`, `private_protected` and `protected_internal`. A member or nested type without a keyword is `private`, a top-level type without one is `internal`, and an interface or enum member is `public`. Each value is that accessibility alone: `access=internal` doesn't hold for `protected internal`. Parameters, locals and namespaces have no accessibility, so no `access=` value holds for them.

`modifier=` reads the keywords written and `access=` the accessibility C# works out, because rules mean different things by them. A modifier is almost always written when it applies, while accessibility is often left to its default, and a rule about private members means what C# makes private. To require that accessibility keywords are written, use the IDE0040 analyzer that ships with the .NET SDK.

Both take alternatives with `|`: `modifier=static|const`, `access=public|protected`. Either holds when one of the alternatives does.

### Attributes

`attribute=A` holds for a declaration that carries an attribute of type `A`. A plain type is exact, as every type name is: `attribute=Contoso.Audit` doesn't hold for an attribute deriving from `Audit`. `attribute=any(Contoso.Audit)` does. The `Attribute` suffix may be left out, as in C#.

```text
selector TestMethod = is=method attribute=Xunit.Fact|any(NUnit.Framework.TestAttribute)
```

### Base types and `any()`

- `base=T` holds for a type with a base class or interface, at any depth, that matches `T`. A type isn't its own base.
- Each base type is tested on its own, so `base=AbstractClass`, with `selector AbstractClass = is=class modifier=abstract`, holds for a type with an abstract base class, and `base=declared_in(Contoso.Zoo)` for one with a base type declared there.
- Interfaces count when the type, a base type or an interface it extends declares them. A type parameter has its constraints as bases.
- Every class, struct, enum and delegate has `object` as a base class, through `System.ValueType`, `System.Enum` or `System.Delegate` where it has those, so `base=class` holds for structs, enums and delegates too. Add `is=class` where the kind matters.
- `any(T)` holds for `T` itself, or where `base(T)` holds: `any(System.IO.Stream)` is `Stream` and every type deriving from it. `base(T)` in a value holds for the types deriving from T, without T.
- In a `require`, `base=T` on the verb's line is what each declaration must have. See [require](rules.md#require).

### `declared_in=`

`declared_in=P` holds for a symbol with a declaration around it, up to its namespaces, that matches `P`. The symbol itself doesn't count.

```text
selector OrdersConstructor = is=constructor declared_in=Contoso.Orders

selector OrderParameters
    is=parameter
    declared_in=OrdersConstructor
```

- A selector in the value refines the declaration around the symbol: each declaration around it is tested on its own, so `OrderParameters` holds for a parameter of a constructor in `Contoso.Orders`.
- `declared_in=Contoso.Orders` holds for the types and members of `Contoso.Orders` and of the namespaces inside it.
- `declared_in=any(Microsoft.EntityFrameworkCore.DbContext)` holds for the members of a context type.
- `where not declared_in=any`, with `is=type`, holds for a top-level type.
- `declared_in=` tests a symbol. To test where an occurrence is written, use the [`inside` clause](#clauses).

### `return=` and `type=`

`return=T` holds for a method, local function or delegate whose return type matches `T`. `type=T` holds for a property, field, parameter, local or event whose type matches `T`. A type name is exact, so `type=any(System.Collections.IEnumerable)` is needed for strings, arrays and lists. Constructors, destructors and types have neither. A selector name as the value tests the type with the selector's filters: `return=AbstractClass`.

When the subject can only be of kinds the key doesn't test, the key is an error that suggests the other one: `on property` with `where return=bool` asks for `type=bool`. A subject that can be of both, as `on member`, keeps the key, and it holds only for the kinds it tests. A selector over both writes the two keys with `or`: `return=int or type=int`.

## Declarations

`attribute=`, `modifier=`, `access=`, name facets, `file=`, `base=`, `type=` and `return=` describe a declaration. On the line of `forbid` or `require` they are the [occurrence](rules.md#occurrences), written as the key, a space and the value, as `forbid attribute Contoso.Audit`: what the rule flags, alone on that line. After `where` and in a selector, they test a declaration:

```text
forbid attribute Contoso.Audit
    on method
    where not attribute=Contoso.Reviewed
```

To flag references to symbols that carry an attribute, test the attribute in a `where` under the reference, or name it in a selector:

```text
selector Audited = attribute=Contoso.Audit

rule AUD001 "Audited code is called through its facade"
    forbid reference Audited
        not inside Contoso.Facade
```

## Clauses

Clauses go on lines of their own under the verb, at the occurrence's indentation, and say where the occurrence is. A clause line names which declarations: a symbol test, such as a kind, a name, a selector or `any(X)`. A `where` line under it filters them. See [Effects](rules.md#effects).

| Clause | Line holds | Repeated lines | Subject of a `where` under it |
|---|---|---|---|
| `on K` | A symbol test | Alternatives (OR) | The declaration that owns the part |
| `inside D` | A symbol test | Each holds (AND), each for its own declaration | Each declaration around the occurrence |
| `not inside D` | A symbol test | Each holds: none of them is around | Each declaration around the occurrence |
| `via M`, `not via M` | A name | Each holds | The member the value is passed to |
| `of $T` | The counterpart's type variable | One line | The declaration the counterpart belongs to |
| `where F` | Filters | Each holds (AND) | (none: `where` doesn't switch the subject) |
| `not where F` | Filters | Each holds: the subject matches none of the lines | (none) |

| Clause | Holds when |
|---|---|
| `on D` | The declaration that owns the flagged part matches `D`. Only for an attribute, modifier, name, file or base type occurrence. A `require` needs it. Without it, a `forbid` flags the part on any declaration that can have it |
| `inside D` | A declaration around the occurrence matches `D`, at any depth |
| `not inside D` | No declaration around the occurrence matches `D` |
| `via M` | The value is an argument of a method, constructor, indexer or delegate matching `M`. Only for a reference, a conversion, a value, a `nameof` or a line of string content |
| `not via M` | It isn't |
| `of $T` | Always: it names the declaration of the type a [counterpart](rules.md#counterparts)'s `$T` binds to, which the `where` lines under it filter. Only under `counterpart`, which needs it |

```text
require modifier sealed
    on class
        where not modifier=abstract
    inside Contoso.Orders

forbid reference System.Console
    inside method
        where not modifier=static
    not inside **.Main
```

- A clause line holds a symbol test: kinds, names, selectors and functions such as `any(X)`, with `|` between alternatives: `on field|local`, `not inside Contoso.**.Composition|Contoso.**.Infrastructure`, `inside Controller`. `or` there is an error that suggests `|`, since `or` joins filters after `where`. `any` holds for any declaration. A name may carry a parameter list, as it names an overload: `via System.String.Join(.., char, ..)`.
- A filter on a clause line, as in `on property returns bool`, is an error that suggests `where`. A selector's name is allowed on a clause line, as in `inside Controller`, and holds where its filters do.
- `not` goes before `inside`, `via` and `where`, and negates the whole clause. `not on` is an error that suggests `not where …`, since `on` lines are alternatives.
- `inside not X` is an error that suggests `not inside X`. `not inside method` holds where no method is around, while `inside not method` would hold almost everywhere, since a namespace around the occurrence is not a method.

### `where`

A `where` indented under a clause filters that clause's subject. A `where` at the clause's indentation is unindented, and filters the effect's main subject:

| Effect | An unindented `where` tests |
|---|---|
| A declaration part (`attribute=`, `modifier=`, `access=`, name facets, `file=`, `base=`) | The owner: every `on` |
| `forbid reference` | The referenced symbol |
| `forbid conversion` | The value's type |
| `forbid nameof` | The named symbol |
| `forbid string_content` | The line, through `custom=` only |

- An unindented `where` comes after every clause. A `where` between two clauses at their indentation is an error that asks to indent it under the clause it filters, or move it last.
- For a declaration part, an unindented `where` is allowed only when `on` is the only clause word. With `inside` or `via` beside it, it is an error that asks to indent it under the clause it filters.
- For `reference`, `conversion`, `value`, `nameof` and `string_content`, the main subject has no clause of its own, so an unindented `where` is allowed with any clauses.
- `not where` follows the same placement rules as `where`.

```text
require name_case=pascal_case
    on field
    on local
    where modifier=const

forbid reference DataAccess
    inside Controller
```

### `inside` and `not inside`

`inside D` holds when the occurrence is inside, or attached to, a declaration that matches `D`: any of the declarations around it, namespaces included. A reference belongs to the innermost declaration it is written in or attached to:

- a parameter's type to the parameter
- a field's or local's type and initializer to that variable (`int a, b;` to the first)
- a base type or attribute to the declaration that lists it
- an accessor's body to its property or event

For an attribute, modifier, name or file occurrence, the declaration that owns the part counts as around it. Lambdas are not declarations; their parameters are. The global namespace is not a declaration, so `inside any` holds for anything inside a type or a named namespace.

`not inside D` holds where `inside D` doesn't. Two `not inside` lines each hold, so neither declaration may be around: a rule that allows infrastructure to use infrastructure writes `not inside Contoso.**.Composition`, then `not inside Contoso.**.Infrastructure`.

A `where` under `inside` filters each declaration around the occurrence. `inside class` with `where Controller` under it holds inside a class that is a controller. `inside D` with `not where F` under it holds inside a declaration that matches D and not F.

A selector tests a symbol on its own, so a clause in a selector is an error. To test the declarations around a symbol, write [`declared_in=`](#declared_in).

### Expression trees

`inside expression` holds for an occurrence inside a lambda that the compiler converts to an expression tree: `Expression<TDelegate>`, `LambdaExpression` or another type deriving from `System.Linq.Expressions.Expression`. The lambda may enclose the occurrence at any depth, through other lambdas and query clauses. Code in an expression tree doesn't run as written: a LINQ provider such as Entity Framework Core translates it. `not inside expression` holds everywhere else.

```text
forbid reference QueryOperator
    not inside expression
```

With `not inside expression`, the rule flags `db.Orders.Count()` and skips the `Count` in `db.Orders.Select(o => db.Lines.Count(l => l.OrderId == o.Id))`, which runs in the database. See [samples/EfCore.nosfy](../samples/EfCore.nosfy).

- `expression` tests where a reference or conversion occurs, so it follows `inside` or `not inside`, on its own on that line. Anywhere else, and in an effect whose occurrence is an attribute, modifier, name or file, it is an error.
- A lambda converted to a delegate is not an expression tree: `orders.Where(o => o.Lines.Any())` over a `List<Order>` runs as written. Inside a lambda that is an expression tree, it is part of that tree, so `inside expression` holds for what it contains.

## Selectors

A selector names a set of filters. Its filters follow `=` on one line, or its lines of filters are indented under it and all hold (AND). A selector's body holds the same lines as a `where`, without the word.

````text
selector EntryPoint = is=class modifier=static

selector Handler
    base=MediatR.IRequestHandler<_, _>
    not modifier=abstract

    example ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```
````

- A selector written with `=` has one line of filters, and only examples under it. For more lines, leave out the `=`.
- A selector is used by its name alone as a filter, as in `where Handler` or `where not Handler`, or as a value or alternative of `is=` or of a key that takes a type test, as in `is=TestMethod|**.Main`, `return=AbstractClass` or `base=AbstractClass`. It also stands on a clause or occurrence line: `inside Controller`, `forbid reference QueryOperator`. Inside `<…>` or a parameter list it is an error; name the types with a [typeset](#typesets) there.
- Selectors may be declared in any order. Names are unique, and aliases and typesets share them. A selector can't have the name of a type or namespace the examples see, since the name would mean two things (NOSFY011). A selector that refers to itself, directly or through other selectors, is an error at the reference that closes the loop. A reference to an undefined selector is an error.
- A selector tests the symbol in the position where it is used. In a reference, that is the referenced symbol, and the selector's `declared_in=` tests the declarations around that symbol, not around the reference.
- A clause in a selector is an error: a selector tests a symbol on its own. To test the declarations around it, write `declared_in=`.
- A selector's examples come after its filters. See [Selector examples](examples.md#selector-examples).
- The generated analyzer has a field per selector, shared by every rule that uses it.
- A selector whose only filter is an `is=` of types, as `selector DataAccess = is=any(System.Data.IDbConnection)`, is the warning NOSFY007, which suggests a typeset. A value counts as types when each alternative is `any(…)`, `base(…)`, a name with type arguments, a C# type keyword or a typeset. A kind, such as `is=class`, or a dotted name, which may name a namespace or a member, keeps the selector.

## Typesets

A typeset is a named type test. Its value, after `=`, is a type test: names, globs, `any()`, `base()`, `not()`, `declared_in()`, kinds of type, C# type keywords, other typesets, and `|` between alternatives. It continues over lines that start with `|`. It holds for a type that is a member, and means nothing else. Where a selector is filters, a typeset is a value.

````text
typeset DataAccess = any(Microsoft.EntityFrameworkCore.DbContext)|any(System.Data.IDbConnection)

typeset AwaitableType =
    |any(System.Threading.Tasks.Task)
    |System.Threading.Tasks.ValueTask
    |System.Threading.Tasks.ValueTask<_>

selector Awaitable = is=method return=AwaitableType

rule ARCH001 "Controllers must not use data access directly"
    forbid reference DataAccess
        inside Controller
````

| Position | Example |
|---|---|
| `is=` | `where is=Entity`, `where is=Entity\|Contoso.Money` |
| `attribute=`, `type=`, `return=`, `base=` | `where attribute=Audited`, `where type=Entity`, `where return=AwaitableType` |
| `declared_in=` | `where declared_in=Entity` |
| Type arguments | `forbid reference Contoso.IHandler<Entity>` |
| Parameter lists | `where parameters=(.., Entity, ..)` |
| Occurrence lines | `forbid reference DataAccess`, `forbid conversion Entity to object` |
| Clause lines | `inside DataAccess`, `not inside Entity`, `on Entity` |
| Another typeset | `typeset Stored = Entity\|Contoso.Orders.Note` |
| A selector's `is=` | `selector EntityClass = is=Entity modifier=sealed` |

- A typeset's name alone after `where` is an error that suggests `is=`: a name alone after `where` stays a selector's.
- Inside `<…>` and in a parameter list, a typeset stands for its value, as if written there. A value that can't stand there, as one with `declared_in()`, is an error at the typeset's name. A scan stands there by its name.
- A kind of member, as `method`, a member's parameter list, or a selector's name in a typeset's value is an error. For members, declare a selector.
- After `via`, which names a method, a typeset is an error.
- A typeset that refers to itself, directly or through others, is an error at the use that closes the loop.
- Selectors, typesets and aliases share one set of names. A typeset can't have the name of a type or namespace the examples see (NOSFY011).
- A typeset's examples mark the types that are members. See [Typeset examples](examples.md#typeset-examples).

### Scans

A typeset whose value is a type variable alone is a scan: it holds for each type the variable binds to in the declarations its `on` lines name.

````text
// An entity is the T of a DbSet<T> property on a DbContext, in this project or one it references.
typeset Entity = $T
    on property
        where type=Microsoft.EntityFrameworkCore.DbSet<$T>
        where declared_in=any(Microsoft.EntityFrameworkCore.DbContext)

// Job requests: the T of each IJob<T> a class implements.
typeset JobRequest = $T
    on class
        where base=Contoso.Jobs.IJob<$T>

rule LOG001 "Keep entities out of the console"
    forbid value Entity
        via System.Console.WriteLine
````

- The `on` lines, with `where` lines under each, are as under an effect's `on`. They are alternatives: the set is the union of what each binds.
- The variable binds in a `type=`, `return=` or `base=` filter that stands on its own on a `where` line, where it is a whole type argument. Each construction the filter matches binds it once. Every `on` line needs one.
- The set holds each bound type's definition, so `DbSet<Order>` adds `Order`. A type parameter binds nothing: a `DbSet<TEntity>` on a generic context adds no entity.
- The scan reads the compilation and each referenced assembly, as far as the compilation sees it: public and protected declarations, and internal ones when the assembly gives the compilation access. It reads types, their members, and the parameters of methods, constructors and indexers.
- It skips a referenced assembly that doesn't reach, through its references, the assembly of a type that the filters must find, as EF Core above. That changes the cost, never the set.
- The set is built the first time a rule asks, once per compilation. What it finds in a referenced assembly is kept with the assembly, so the IDE's next compilation reuses it, unless the lines use `custom=` or another scan.
- The variable under `not`, `not where` or `or`, in another filter, or inside another type argument, is NOSFY002. So is `on local`, `on local_function` and `on type_parameter`. `inside`, `via`, `not on` and an unindented `where` under a scan are errors.
- A scan's name goes where a typeset's goes, `<…>` and parameter lists included. To combine a scan with other types, declare another typeset: `typeset Stored = Entity|OwnedType`.
- A scan's examples mark its members. A mark on a reference to a type a named prelude declares checks it as a member from a referenced assembly. See [Typeset examples](examples.md#typeset-examples).
