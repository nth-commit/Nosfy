# Nosfy

<p align="center"><img src="assets/logo.png" alt="Nosfy logo" width="128" /></p>

<p align="center"><a href="https://www.nuget.org/packages/Nosfy"><img src="https://img.shields.io/nuget/vpre/Nosfy" alt="NuGet" /></a></p>

Nosfy is a declarative language for writing Roslyn analyzers as rules. A `.nosfy` file holds a rule set: diagnostics, the code they flag, fixes, and examples. The examples double as documentation and tests.

````text
selector Controller = base=Microsoft.AspNetCore.Mvc.ControllerBase

typeset DataAccess = any(Microsoft.EntityFrameworkCore.DbContext)|any(System.Data.IDbConnection)

rule ARCH001 "Controllers must not use data access directly"
    severity error
    message "{member} uses {symbol} directly; inject an application service instead"

    forbid reference DataAccess
        inside Controller

    example ```
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.EntityFrameworkCore;

        public class AppDbContext : DbContext { }

        public class OrdersController : ControllerBase
        {
            public OrdersController([|AppDbContext|] db) { }
        }
        ```
````

## How it works

Rules live in an analyzer project, alongside any other custom Roslyn analyzers you have. Building the analyzer project compiles the rules to Roslyn analyzers and checks their examples. Problems at any stage are reported as diagnostics: syntax and semantic errors in `.nosfy` files, C# errors in example snippets, and failing examples.

Nosfy's compiler is an incremental source generator. It turns each `.nosfy` file into a `DiagnosticAnalyzer` and a `CodeFixProvider`. The IDE also runs the generator while you edit, so errors in a `.nosfy` file show up as you type (if you type 🥹).

```mermaid
sequenceDiagram
    participant T as Target project
    participant A as Analyzer project
    participant D as Diagnostics

    Note over T: Build
    T->>A: Build referenced project
    A->>A: Compile Nosfy to Roslyn analyzers
    A-->>D: Rule errors
    A->>A: Check your Nosfy examples
    A-->>D: Example errors
    A->>T: Roslyn analyzers
    T->>T: Compile your C#35;
    T-->>D: Nosfy rule violations
```

## Concepts

### Selectors

A selector names a set of symbols. Rules use selectors, and selectors use other selectors. A selector's filters follow `=` on one line, or go on lines of their own under it, and each line must hold. Every filter is `key=value`, or another selector's name alone.

| Select by | Example |
|---|---|
| Name | `is=System.Console`, `is=System.DateTime.Now`, `is=MediatR.IRequestHandler<_, _>` |
| Name shortened by `alias Mvc = Microsoft.AspNetCore.Mvc` | `is=Mvc.ControllerBase`, `is=Mvc.**` |
| Glob over full names | `is=Contoso.**.Infrastructure`, `is=**.Main` |
| Kind | `is=class`, `is=interface`, `is=method\|property`, `is=local_function` |
| Keyword as written | `modifier=static`, `modifier=static\|const`, `modifier=async` |
| Accessibility, as C# works it out | `access=public`, `access=private\|protected` |
| Base class or interface, at any depth | `base=Microsoft.AspNetCore.Mvc.ControllerBase`, `base=MediatR.IRequestHandler<_, _>` |
| A type or what derives from it | `is=any(System.Data.IDbConnection)` |
| Return type of a method, type of a property, field, parameter or local | `return=any(System.Threading.Tasks.Task)`, `type=bool` |
| Parameters | `is=System.Console.WriteLine(string)`, `parameters=(.., Newtonsoft.Json.JsonSerializerSettings, ..)` |
| Attribute | `attribute=Xunit.Fact`, `attribute=any(NUnit.Framework.TestAttribute)` |
| Name shape | `name_prefix="I" name_case=pascal_case`, `name_suffix="Async"`, `name_word="Manager"` |
| Document | `file="Legacy*.cs"` |
| Containing declaration | `declared_in=Contoso.**.Infrastructure`, `declared_in=Controller` |
| Another selector | `Controller`, `not Controller`, `is=Controller\|**.Main` |
| C# | `custom=HasManyParameters` |

A type name is that type and nothing else. `any(X)` takes X and the types that derive from it or implement it, and `base(X)` takes those types alone. `|` joins alternatives of one value, and a value has no spaces outside brackets.

Selectors from the samples:

```text
selector Handler
    base=MediatR.IRequestHandler<_, _>
    not modifier=abstract

selector Awaitable
    is=method
    return=any(System.Threading.Tasks.Task)|System.Threading.Tasks.ValueTask|System.Threading.Tasks.ValueTask<_>

selector TestMethod = is=method attribute=Xunit.Fact

selector EntryPoint = is=class modifier=static

selector Legacy = file="Legacy*.cs"
```

### Typesets

A typeset names a set of types: its value is a type test, as after `type=`. A selector is filters that test a symbol; a typeset is a value, so it also goes inside type arguments and parameter lists, where a selector can't.

```text
typeset DataAccess = any(Microsoft.EntityFrameworkCore.DbContext)|any(System.Data.IDbConnection)

typeset Entity = Contoso.Orders.Order|Contoso.Orders.Line

rule ORD001 "Handlers of entities go through the domain"
    forbid reference Contoso.IHandler<Entity>
        not inside Contoso.Domain.**
```

After `where`, a typeset goes after a key: `where is=Entity`, `where type=Entity`. A selector whose only filter is `is=` of types gets a warning that suggests the typeset.

A typeset can also scan declarations for its types. This one holds for the `T` of each `DbSet<T>` property on a `DbContext`, in the project or one it references:

```text
typeset Entity = $T
    on property
        where type=Microsoft.EntityFrameworkCore.DbSet<$T>
        where declared_in=any(Microsoft.EntityFrameworkCore.DbContext)
```

#### Logical operations

| Operation | Meaning | Example |
|---|---|---|
| and | The default. Filters on a line, the lines of a selector and several `where` lines all hold. There is no `and` keyword | <pre>is=class modifier=static</pre> |
| `not` | Negates the one filter after it | <pre>where not is=nested</pre> |
| `not where` | Negates the whole line | <pre>not where is=TestMethod\|\*\*.Main</pre> |
| `or` | One of the filters holds. Only between single filters | <pre>where name_prefix="Legacy" or name_suffix="Old"</pre> |
| `\|` | One of the alternatives of a value holds | <pre>is=any(Microsoft.EntityFrameworkCore.DbContext)\|any(System.Data.IDbConnection)</pre> |
| Repeated `on` | Each `on` line is an alternative | <pre>on field<br>on local</pre> |

#### Custom conditions

`custom=` calls a static method in the analyzers project, for checks below the symbol level. This rule flags blocking calls inside async code. The method takes a `Reference`, so it tests the reference itself:

```text
rule MIN004 "Await tasks in async code"
    forbid reference System.Threading.Tasks.Task<_>.Result|System.Threading.Tasks.Task.Wait
        where custom=InAsyncCode
```

```csharp
partial class Minimal
{
    private static bool InAsyncCode(Reference reference) =>
        reference.SemanticModel.GetEnclosingSymbol(reference.Syntax.SpanStart, reference.CancellationToken)
            is IMethodSymbol { IsAsync: true };
}
```

See [Conditions](docs/conditions.md), [Names and files](docs/names-and-files.md) and [Custom code](docs/custom.md).

### Effects

A rule has one effect: a verb, what it flags (the occurrence), and clauses, one per line.

| Effect | Reports |
|---|---|
| `forbid reference X` | Each reference to a symbol matching X |
| `forbid conversion A to B` | Each value of a type matching A used as a type matching B |
| `forbid nameof X` | Each `nameof` that names a symbol matching X |
| `forbid string_content "G"` | Each line of a string's contents that the glob G matches |
| `forbid` a part: `attribute=A`, `modifier=K`, a name test, `file="…"` | Each declaration part that matches |
| `require` a part, with `on D` | Each declaration matching D that lacks the part |

Clauses say where the occurrence is. A clause line names a symbol test, such as a kind, a name, a selector or `any(X)`, and a `where` line filters: indented under a clause, it filters that clause's declaration, and after the clauses, the effect's main subject.

| Clause | Holds when |
|---|---|
| `on D` | The declaration that owns the flagged part matches D. Parts only; a `require` needs it. `on` lines are alternatives |
| `inside D` | A declaration around the occurrence matches D, at any depth |
| `not inside D` | No declaration around the occurrence matches D |
| `via M`, `not via M` | The value is, or isn't, passed to M. References and conversions |
| `where F`, `not where F` | The subject passes the filters F, or fails them |

```text
rule MIN001 "Read the time through TimeProvider"
    forbid reference System.DateTime.Now|System.DateTime.UtcNow

rule ARCH002 "Request handlers must be sealed"
    require modifier sealed
        on Handler

rule ARCH004 "Infrastructure is used only by infrastructure and composition code"
    forbid reference Infrastructure
        not inside Contoso.**.Composition|Infrastructure

rule EF001 "Don't enumerate a query synchronously"
    forbid conversion any(System.Linq.IQueryable) to any(System.Collections.IEnumerable)
        not inside expression
        not via System.Linq.Queryable.*

rule STYLE003 "Awaitable methods end with Async"
    require name_suffix="Async"
        on Awaitable
        not where is=TestMethod|**.Main
```

An occurrence is a reference to a symbol, a conversion, a value, a `nameof`, a line of a string, or a part of a declaration: an attribute, a modifier, a name, a base type, the type a declaration holds or returns, or a file name. A reference counts with or without a name in source: `var`, `new()`, user-defined operators, indexers, `foreach`, `await`, deconstruction and query clauses count as uses of the symbols behind them. A conversion, `conversion A to B`, is a value of a type matching A used where a type matching B is expected, as when `ToList()` takes an `IQueryable<T>` as an `IEnumerable<T>`. `not inside expression` and `not via` narrow it: `not inside expression` skips code that a LINQ provider translates, and `not via System.Linq.Queryable.*` skips values passed to Queryable's own operators.

A rule sets its severity, message, category, description and help link. Each rule has its own diagnostic ID. Several checks can share one ID as cases, each with its own message and fixes.

See [Rules](docs/rules.md).

### Name resolution

Rules refer to types and members by their full names. The analyzers project doesn't reference the projects it checks, or the libraries they use, so a `.nosfy` file says where its names come from:

| Source | Declared with | Use it for |
|---|---|---|
| The framework | `target "net8.0"` | .NET's own types. The default is `netstandard2.0` |
| A shared framework | `framework "Microsoft.AspNetCore.App"` | ASP.NET Core's types, which ship with .NET and are in no NuGet package. It needs a .NET target, such as `net8.0` |
| A NuGet package | `package "Microsoft.EntityFrameworkCore" version="8.0.0"` | A library's real types. The analyzers project's build restores the package with NuGet's own libraries (`NuGet.Commands`) and your `nuget.config`, and later builds reuse the result |
| A stub | `prelude`, with C# that declares the type | A type whose exact shape a rule depends on, as its base types or members, or a library you don't want to restore |
| An assembly the analyzers check | `assembly "Contoso.Orders"`, with `provides` lines | Types declared in an assembly you want to check, most likely one of your own projects. Examples that use them get stubs written for them |

````text
alias Orders = Contoso.Orders

target "net8.0"
package "Microsoft.EntityFrameworkCore" version="8.0.0"

assembly "Contoso.Orders"
    provides Orders.**

prelude ```
    namespace Contoso.Messaging { public interface IBus { } }
    ```

rule DATA001 "Only the order store uses the database"
    forbid reference any(Microsoft.EntityFrameworkCore.DbContext)
        not inside Orders.OrderStore

rule BUS001 "Only the outbox uses the bus"
    forbid reference any(Contoso.Messaging.IBus)
        not inside Orders.Outbox
````

These lines only affect how names are checked and how examples compile. They add no dependency to the analyzer, which looks names up in whichever project it runs on. A name that project can't see matches nothing there.

An `alias` is shorthand and brings nothing in. `Orders.Outbox` is checked as `Contoso.Orders.Outbox`.

#### When names are checked

| When | What is checked | Error |
|---|---|---|
| The analyzers project builds | Each package restores | NuGet's own `NU` ID |
| | The preludes compile | C#'s own `CS` ID |
| | Each name is in the target, a framework, a package or a prelude, unless an `assembly` provides it | NOSFY011 |
| A project named by an `assembly` builds with the analyzers | Each name it provides is declared in its source, and each glob under those names matches something there | NOSFY020 |

`provides` is a promise that the project declares the name. The analyzers project's build accepts the promise, and the project's own build checks it. Renaming `OrderStore` without updating the rule fails the build of `Contoso.Orders`:

```text
error NOSFY020: 'Contoso.Orders.OrderStore' in Data.nosfy(15,20) isn't declared in Contoso.Orders
```

Some mistakes aren't caught:

- A stub is only as accurate as you write it. If the stub and the rule share a typo, the name passes. Prefer a package or an `assembly` where you can.
- A glob is checked only when one `assembly` provides everything it can match, as with `Orders.Legacy.**`. `Contoso.**.Infrastructure` may match in any project, so it isn't checked.
- A promise is never checked if no project has the assembly's name, or if the project doesn't reference the analyzers.

An example may use names that only an `assembly` provides: the runner writes stubs for them from the example's code and the rules' names. A stub's shape is a guess, so write a prelude where the shape matters to the rule. The analyzer still checks the rule's name in the real project. See [Stubs for provided names](docs/examples.md#stubs-for-provided-names).

See [Files and layout](docs/files.md#packages) and [Conditions](docs/conditions.md#name-resolution).

### Testing rules

Rules and selectors carry their own tests, which double as documentation. To check that a rule fires, you don't break your own code and wait for the squiggle. You write a C# snippet inside the rule, and Nosfy checks the snippet against the rule when it compiles the `.nosfy` file to a Roslyn analyzer.

There are three kinds of test: an `example` without spans, an `example` with spans, and a `nonexample`. Each may have a description, which is shown when it fails and which a fix example can name.

#### The rule or selector triggers anywhere in the snippet

An `example` without spans passes when the rule reports at least once, anywhere in the snippet:

````text
rule MIN001 "Read the time through TimeProvider"
    forbid reference System.DateTime.Now|System.DateTime.UtcNow

    example ```
        public class Clock
        {
            public System.DateTime Read() => System.DateTime.Now;
        }
        ```
````

#### The rule or selector triggers in a specific location in the snippet

In an `example` with spans, `[| |]` marks each span the rule must report. The rule must report exactly the marked spans, no more and no fewer:

````text
rule MIN001 "Read the time through TimeProvider"
    forbid reference System.DateTime.Now|System.DateTime.UtcNow

    example "Now and UtcNow" ```
        public class Clock
        {
            public System.DateTime Local() => System.DateTime.[|Now|];
            public System.DateTime Utc() => System.DateTime.[|UtcNow|];
        }
        ```
````

Spans take more effort to write. In return, the test fails when the rule reports on the wrong code or reports the same code twice.

#### The rule or selector does not trigger

A `nonexample` checks that the rule is constrained enough. Use one for code that resembles a violation but is allowed. The test fails if the rule reports anything in it:

````text
rule MIN001 "Read the time through TimeProvider"
    forbid reference System.DateTime.Now|System.DateTime.UtcNow

    nonexample "TimeProvider is the replacement" ```
        public class Clock
        {
            public System.DateTimeOffset Read(System.TimeProvider time) => time.GetUtcNow();
        }
        ```
````

#### Testing selectors

Selectors can have tests in the same way rules have tests:

````text
selector Handler
    base=MediatR.IRequestHandler<_, _>
    not modifier=abstract

    example ```
        public sealed class [|GetOrder|] : MediatR.IRequestHandler<int, string> { }
        ```

    nonexample "Abstract handlers are bases" ```
        public abstract class HandlerBase : MediatR.IRequestHandler<int, string> { }
        ```
````

#### When the tests run

The tests run every time the analyzers project builds, against the analyzer the build produced. A failing test fails the build with an error in the `.nosfy` file, at the line of the code the test is about, so it shows in the IDE's error list:

```text
Minimal.nosfy(38,62): error NOSFY010: MIN001 nonexample "TimeProvider is the replacement": expected no MIN001, but it was reported: (3,54) MIN001 System.DateTime.UtcNow reads the system clock; inject a TimeProvider instead
```

Snippets compile against the reference assemblies of the file's `target`, with the NuGet packages it names (`package "Microsoft.EntityFrameworkCore" version="8.0.0"`) and stub types from its preludes. C# errors in them are reported at their place in the `.nosfy` file under their own `CS` IDs. The names in rules are checked too. See [Name resolution](#name-resolution).

Fixes have their own tests, which show the code a fix writes. See [Fixes](#fixes) and [Examples](docs/examples.md).

### Fixes

A `fix` is a code fix in the IDE's light bulb. A fix without actions is derived from the effect: `require modifier sealed` adds `sealed`, and `require name_suffix="Async"` renames across the solution.

A fix holds its own examples. Each starts from code the rule reports, given inline or as `example N` for the rule's Nth example, and has a `becomes` block with the code the fix must produce:

````text
rule ARCH002 "Request handlers must be sealed"
    require modifier sealed
        on Handler

    example "an unsealed handler" ```
        public class [|GetOrderHandler|] : MediatR.IRequestHandler<int, string> { }
        ```

    fix "Seal {declaration}"
        example 1
        becomes ```
            public sealed class GetOrderHandler : MediatR.IRequestHandler<int, string> { }
            ```
````

On every build, the example runner applies the fix to each diagnostic in the example, compares the result with the `becomes` block, and checks that the `becomes` block no longer raises the rule. A mismatch fails the build like a failing example.

Fixes with actions use `substitute` (a declaration's new name, or C# for a reference), `add` and `remove` (attributes and modifiers), and `custom` (a C# method). Actions apply in order, as one code action. `add` takes C# between backticks, so its quotes need no escaping:

```text
fix "Make {declaration} a controller"
    add `[global::Microsoft.AspNetCore.Mvc.Route("api/[controller]")]`
    custom AddControllerBase
```

A template can leave work to a person with `$todo`. The fix writes a `TODO(<RuleId>)` comment, which raises the rule until someone deletes it:

```text
fix "Use JsonSerializer.Serialize"
    substitute `global::System.Text.Json.JsonSerializer.Serialize($todo("Pass the value to serialize"))`
```

Fixes support fix-all. See [Fixes](docs/fixes.md).

## Usage

### In an app

Add a project for the app's analyzers, `MyApp.Analyzers`. It is a `netstandard2.0` class library that references the Nosfy package:

```xml
<!-- MyApp.Analyzers/MyApp.Analyzers.csproj -->
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Nosfy" Version="1.0.0-beta.*" PrivateAssets="all" />
  </ItemGroup>

</Project>
```

Add `.nosfy` files to it. `MyApp.Analyzers/Architecture.nosfy` compiles to the analyzer class `MyApp.Analyzers.Architecture`. Building the project compiles the rules and runs their examples. It needs the .NET 10 SDK or later.

Reference it as an analyzer from each project it checks:

```xml
<!-- MyApp/MyApp.csproj -->
<ProjectReference Include="../MyApp.Analyzers/MyApp.Analyzers.csproj"
                  OutputItemType="Analyzer"
                  ReferenceOutputAssembly="false" />
```

[samples/Minimal](samples/Minimal) has an analyzers project and a console app that uses it.

### In a library

Add `MyLibrary.Analyzers` as above, and pack it as an analyzer package:

```xml
<!-- MyLibrary.Analyzers/MyLibrary.Analyzers.csproj -->
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <SuppressDependenciesWhenPacking>true</SuppressDependenciesWhenPacking>
    <DevelopmentDependency>true</DevelopmentDependency>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Nosfy" Version="1.0.0-beta.*" PrivateAssets="all" />
    <None Include="$(OutputPath)$(AssemblyName).dll" Pack="true" PackagePath="analyzers/dotnet/cs" Visible="false" />
  </ItemGroup>

</Project>
```

Projects reference the package like any analyzer package:

```xml
<PackageReference Include="MyLibrary.Analyzers" Version="1.0.0" PrivateAssets="all" />
```

The package is one DLL with no dependencies. Consumers need a compiler with Roslyn 4.14 or later (.NET SDK 9.0.300, Visual Studio 17.14). The library's users can add the package to get rules for using the library correctly.

See [Integration](docs/integration.md) for the MSBuild properties and for using Nosfy from a checkout of this repository.

### With other analyzers

An analyzers project built with Nosfy is an ordinary analyzer project. Hand-written `DiagnosticAnalyzer`, `CodeFixProvider` and `DiagnosticSuppressor` classes in it ship in the same DLL, through the same reference. Write the rules that fit Nosfy in `.nosfy` files and the rest in C#.

Nosfy rules use the standard tooling:

```ini
# .editorconfig
[*.cs]
dotnet_diagnostic.ARCH001.severity = warning
```

```csharp
#pragma warning disable ARCH001
```

`WarningsAsErrors`, `[SuppressMessage]`, the light bulb and fix-all work as they do for any analyzer. A `DiagnosticSuppressor` can hold a baseline of existing violations. Nosfy keeps each diagnostic's ID, location and message stable so a baseline can match them.

## Compared with other tools

| | Nosfy | ArchUnitNET, NetArchTest | Semgrep | Hand-written analyzers |
|---|---|---|---|---|
| Reads | Source, through a Roslyn compilation | Compiled assemblies | Source, as a generic syntax tree | Source, through Roslyn |
| Rules | A DSL file compiled into an analyzer | Fluent C# in a unit test | YAML with code patterns | C# |
| Runs | In the compiler: in the IDE and on every build | With the tests | CLI, CI or editor extension | In the compiler |
| Reports | At the reference, as a diagnostic | A failing test | Findings | At any location |
| Fixes | Code fixes | None | `fix:` templates | Code fixes |
| Rule tests | Examples in the rule, run on every build | Unit tests | Annotated test files | Unit tests |
| Level | Symbols and references | Types and dependencies | Expressions and statements | Anything |

- ArchUnitNET and NetArchTest express layering, inheritance, naming and dependency rules. They read compiled code, which loses `nameof`, inlined constants, `partial` and file names. A violation fails a test and names a type. ArchUnitNET also checks the whole graph and can freeze existing violations.
- Semgrep matches code shapes, such as `$X.Result` inside an async method, which Nosfy leaves to `custom`. Its model is shared across languages, so it resolves less of C# than Roslyn does: overloads, overrides, aliases and inheritance through referenced assemblies. It produces no build errors, `#pragma` suppressions or `.editorconfig` severities.
- Nosfy generates a hand-written analyzer's descriptors, callback registration, symbol matching and code fix plumbing, and adds examples that run on every build.

## Docs

| Doc | Covers |
|---|---|
| [Files and layout](docs/files.md) | Header, aliases, target, packages, assemblies, preludes, indentation |
| [Rules](docs/rules.md) | Settings, placeholders, effects, occurrences, cases |
| [Conditions](docs/conditions.md) | Symbol names, patterns, kinds, modifiers, clauses, selectors |
| [Names and files](docs/names-and-files.md) | `name_prefix=`, `name_suffix=`, `name_case=`, `name_word=`, `file=` |
| [Fixes](docs/fixes.md) | Derived fixes, actions, templates, TODO markers |
| [Examples](docs/examples.md) | Rule, fix and selector examples |
| [Custom code](docs/custom.md) | `custom` conditions and fixes in C# |
| [Errors](docs/errors.md) | Diagnostic IDs and error handling |
| [Integration](docs/integration.md) | Projects, packaging, standard tooling |
| [Architecture](docs/architecture.md) | Scope, layout, pipeline, decision register |

The syntax is in [nosfy.ebnf](nosfy.ebnf). [samples/Architecture.nosfy](samples/Architecture.nosfy) and [samples/Style.nosfy](samples/Style.nosfy) use most of the language. [samples/EfCore.nosfy](samples/EfCore.nosfy) bans blocking Entity Framework Core queries with `conversion`, `not inside expression`, `not via` and a `package`, keeps entities out of the console with `value` and a typeset that scans for them, and requires `[MaxLength]` on an entity's strings. [samples/Json.nosfy](samples/Json.nosfy) keeps `nameof` out of JSON discriminators.

## Building

Building Nosfy needs the .NET 11 SDK pinned in [global.json](global.json), since the compiler uses C# preview union types. The package's compiler is built, so using the package doesn't need it.

The compiler's parser comes from [MiniDsl](https://github.com/nth-commit/MiniDsl), a parser generator in a repository of its own. The build takes it, and the language server and playground that MiniDsl hosts, from its NuGet packages; [Directory.Packages.props](Directory.Packages.props) pins their version.

```bash
dotnet test
```

Snapshot tests use [Verify](https://github.com/VerifyTests/Verify). To accept every changed snapshot:

```bash
UPDATE_SNAPSHOTS=1 dotnet test
```

The Minimal consumer breaks each Minimal rule on purpose, so its build shows MIN001 to MIN005:

```bash
dotnet build samples/Minimal/Consumer
```

Benchmarks are in [benchmarks/Nosfy.Benchmarks](benchmarks/Nosfy.Benchmarks/README.md).

## License

Nosfy is licensed under the [MIT License](LICENSE).
