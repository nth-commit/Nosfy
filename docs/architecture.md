# Architecture

Nosfy compiles `.nosfy` files into Roslyn analyzers. This doc covers what Nosfy is for, how the repository is laid out, how a `.nosfy` file becomes an analyzer, and the decisions behind the design.

## Scope

### What Nosfy describes

Nosfy describes the symbol graph:

- what a declaration is: its kind, modifiers, name, attributes and signature
- what it derives from, implements or returns
- which declarations contain it
- which symbol a reference points at, and which declaration the reference is written in
- which document a declaration is in

Roslyn's symbol model has about fifteen kinds of symbol and changes little between C# versions, so the language can cover all of it. C# syntax has hundreds of node kinds and grows with each version.

Nosfy started as a configurable successor to the BannedSymbols analyzer (`Microsoft.CodeAnalysis.BannedApiAnalyzers`). It can ban, restrict and require, and a library can ship rules for its own correct use.

### What it doesn't describe

- **C# statements, expressions, control flow and data flow.** A rule that needs them uses [`custom`](custom.md), which calls C# in the analyzers project. The rule keeps its examples, its generated analyzer and its fixes.
- **Whole-graph checks**, such as cycles between slices. An analyzer looks at one symbol or reference at a time.
- **Baselines.** Suppressing existing violations is a concern for any analyzer, so it belongs in a separate, generic `DiagnosticSuppressor` package. Nosfy keeps each diagnostic's ID, location and message stable so a baseline can match them.

### The feature bar

A feature joins the language when all three hold:

1. It talks about symbols, references or declaration shape.
2. [nosfy.ebnf](../nosfy.ebnf) can define it without naming a syntax node kind.
3. More than one rule in the samples uses it.

Fixes have a stricter bar, because each fix action is code the compiler generates and has to get right in every case. A fix action joins the language when it undoes an effect in one obvious way, such as removing a forbidden attribute, and more than one rule needs it. Any other change is a `custom` fix in C#. `remove statement` and the `todo` action are in the grammar and stay unbuilt (NOSFY002) until a rule needs them.

Two constructs sit at the edge. `modifier M` tests the keyword as written, so it is the one condition that reads syntax. `remove statement` is the one fix action that needs to know what a statement is.

### Related tools

The root [README](../README.md#compared-with-other-tools) compares Nosfy with ArchUnitNET, NetArchTest, Semgrep and hand-written analyzers.

## Project layout

| Path | Contents |
|---|---|
| [nosfy.ebnf](../nosfy.ebnf) | The syntax. The compiler's parser is generated from it |
| [docs](.) | The language and integration docs |
| [build/Nosfy.props](../build/Nosfy.props), [build/Nosfy.targets](../build/Nosfy.targets) | MSBuild files that make a class library a rule set, from the package or from a checkout |
| [src/Nosfy](../src/Nosfy) | The Nosfy package: the build files, the compiler, which carries the engine's source, and the example runner |
| [src/Nosfy.Compiler](../src/Nosfy.Compiler) | Incremental source generator: lexer, parser, binder, emitter |
| [src/Nosfy.Engine](../src/Nosfy.Engine) | Analyzer base class, symbol matching and code fix support, compiled into each rule set |
| [src/Nosfy.ExampleRunner](../src/Nosfy.ExampleRunner) | Runs a `.nosfy` file's examples against the built analyzer |
| [src/Nosfy.LanguageServer](../src/Nosfy.LanguageServer) | A prototype language server for `.nosfy` files, over stdio, on MiniDsl's generic server |
| [samples/Architecture.nosfy](../samples/Architecture.nosfy), [samples/Style.nosfy](../samples/Style.nosfy) | Rule sets that use most of the language, with [samples/Architecture.cs](../samples/Architecture.cs) for their custom code |
| [samples/Minimal](../samples/Minimal) | A small rule set and a console app that uses it |
| [tests/Nosfy.Compiler.Tests](../tests/Nosfy.Compiler.Tests) | Parser, binder, generator, example runner, error contract and robustness tests, a grammar checker, and a snapshot of the generated parser |
| [tests/Nosfy.Compiler.Tests/Features](../tests/Nosfy.Compiler.Tests/Features) | End-to-end snapshot cases, one folder per feature |
| [tests/Nosfy.LanguageServer.Tests](../tests/Nosfy.LanguageServer.Tests) | The language server's run |
| [tests/PackageConsumers](../tests/PackageConsumers) | Analyzers projects that reference the packed package, each on its own Roslyn. CI builds them after packing |
| [benchmarks/Nosfy.Benchmarks](../benchmarks/Nosfy.Benchmarks) | BenchmarkDotNet benchmarks of the compiler and of the generated analyzers over C# corpora |

## Pipeline

```text
 .nosfy file ──► Lexer ──► Parser ──► Binder ──► Emitter ──► <Namespace>.<File>.g.cs
 (AdditionalFiles)  tokens,     syntax     bound      C# source        │
                    INDENT/     tree       model                       │ compiled with
                    DEDENT                                             ▼ Nosfy.Engine source
                                                          rule set assembly (one DLL)
                                                                       │
                                 Nosfy.ExampleRunner ◄─────────────────┤ after build
                                 compiles each example,                │
                                 checks its diagnostics and fixes      ▼
                                                          projects reference it
                                                          as an analyzer
```

### Compiler

`Nosfy.Compiler` targets `netstandard2.0` and runs inside the C# compiler as an incremental source generator. `NosfyGenerator` compiles each `.nosfy` file in `AdditionalFiles` on its own.

- **Lexer** turns indentation into `INDENT`, `DEDENT` and `NEWLINE` tokens and reads fenced code blocks. It is hand-written, because layout depends on context: parentheses turn it off. Its token kinds, keywords and punctuation are `NosfyLexer`'s, which MiniDsl generates from `nosfy.ebnf`; `NosfyLexer.Lex` runs it.
- **Parser** is `NosfyGrammar`, which MiniDsl generates from `nosfy.ebnf` at build time, for `NosfyLexer`'s tokens. It recovers line by line and returns a typed syntax tree for any text. `NosfyGrammar.cs` holds the language's hooks: the words for what each place expects and what was found, rewordings of specific errors, and which misplaced lines to report. `NosfyGrammar.Docs.cs` holds what each production means, as remarks on its syntax view.
- **Binder** checks the semantics and lowers the tree to `BoundModel`, which holds only what the emitter can generate. It reports lines out of order (NOSFY001), unsupported features (NOSFY002), semantic errors (NOSFY003) and unnarrowed `custom` conditions (NOSFY005). It lowers `restrict X to P` to a `forbid`. It reads the analyzers project's code to check each `custom` method. `NosfyCompiler`, which MiniDsl generates for `NosfyGrammar`'s trees, runs the lexer, the parser and the binding. Its generated binding calls `Process` for the file, each selector and each rule, once, when something first reads it, and a sweep binds the rest: `NosfyCompiler` names those three productions in `BindingUnits`, so the sweep reads only their nodes; each one's problems come back in its result. What the file declares, its namespace, usings, selector names and rule IDs, is `FileFacts`, read from the syntax before anything binds; each node binds in its own `BindSession`, so no node changes what another sees, and each binder returns its problems with its value in a `Bound`.
- **Emitter** writes one analyzer class per file, with a `DiagnosticDescriptor` per rule or case and a field per selector, and passes each rule's effect to the engine as data. When a rule has a fix, it also writes a `CodeFixProvider`, nested in the analyzer class.

The generator writes nothing for a file with errors. See [Errors](errors.md) for the error contract.

### Engine

`Nosfy.Engine` targets `netstandard2.0`. Its source files are resources of the compiler, and the generator adds them to each rule set (`EngineSource`), so the analyzer ships as one DLL with no dependencies beyond Roslyn. Each file gets a header: `// <auto-generated/>`, so the rules project's own analyzers skip it, and `#nullable enable`, since generated code has nullable checking off by default. The `Nosfy.Engine` project builds the same files on their own, for development and the example runner, with nullable warnings as errors.

- `RuleSetAnalyzer` registers only the callbacks its rules need. It resolves the names its rules mention once per compilation. It then makes one pass per document, binding only names whose text, alias or `var` could refer to one of them, and adds operation callbacks only for uses without a name. A name in executable code takes its symbol from its body's operation tree, built once per body; other names, and names the tree doesn't account for, go to the semantic model. A rule whose targets it can't narrow, such as a bare `custom`, binds every name this way.
- `ProvidedName` is a name or glob that an `assembly` item says a project provides. When the analyzer runs on that project, `RuleSetAnalyzer` checks each one at the end of the compilation and reports those its source doesn't declare (NOSFY020).
- `SymbolResolver` resolves names. The example runner uses it too, so the runner's name checks match the analyzer.
- `Reference` is what a `custom` reference condition receives.
- The code fix support applies derived fixes and fix actions, and runs solution-wide renames.
- The analyzer skips generated code.

### Example runner

`Nosfy.ExampleRunner` is a `net10.0` console app. `build/Nosfy.targets` runs it after each build of a rule set, from the package's `tools/runner` or built from a checkout, on every `.nosfy` file, and skips it when no `.nosfy` file or the assembly changed. It compiles the examples against reference assemblies from the Basic.Reference.Assemblies packages, adds the assemblies of the file's `package` items, and loads the built analyzer. It restores packages in its own process with NuGet's libraries (NuGet.Commands), without MSBuild, and remembers the assemblies it found under `obj/nosfy/packages/`. A run that only reads remembered lists doesn't load NuGet. Every file's restore starts before the first file runs, so restores overlap each other and the files before them. See [When examples run](examples.md#when-examples-run).

### Language server

`Nosfy.LanguageServer` is a prototype `net10.0` console app that speaks the Language Server Protocol over stdio. It is MiniDsl's generic server (the `MiniDsl.LanguageServer` package) with Nosfy's compiler: on each change it compiles the whole file with `NosfyCompiler.Compile<BoundRuleSet>(text, options, sweep: true)`, which takes about a millisecond for a sample rule set. It publishes the problems as diagnostics with their NOSFY IDs, gives the file, its selectors and its rules as symbols, and highlights tokens by kind and by the node around them. It completes from what the generated parser expects at the cursor, and offers the file's selectors where a name can stand. A condition that names a selector reads it with the name's span, so a name goes to its selector and a selector finds the names that use it.

The server also checks a file's code as the example runner's first stages do, once typing stops: the packages restore, the preludes compile, the names resolve, and each example's blocks compile. `ExampleRunner.CompileFileAsync` runs those steps without an analyzer, so no example passes or fails its check. Its problems keep their IDs, such as CS0103, NU1102 and NOSFY011, at their places in the file. A file with compile errors gets none, as in a build. One runner serves the server, so each target and set of packages restores once while it runs, a failed restore included.

A client can download the packages for the server, as MiniDsl's playground does in the browser. A client that sets `nugetPackages` in its experimental capabilities answers two requests: `nuget/download` with `{ id, version }` gives `{ data }`, the .nupkg in base64, or null, and `nuget/versions` with `{ id }` gives `{ versions }`. The server's restore then uses a `PackageFeed` and reads no feed in nuget.config. `PackageRestore` takes an `IPackageResolver`, which finds the assemblies, and keeps the lists. By default the resolver is `NuGetRestore`, NuGet's own restore. For a client's packages it is the one the server's host gives (`NosfyHost`): `NuGetRestore` with the feed as its only source when an editor starts the server (`NosfyHost.Editor`, in `Program.Main`). Before each restore the feed walks the packages' dependencies for the target, asks for each package at the lowest version its range allows, and keeps it in a local folder that the restore reads as its only source. The packages go under the temporary folder in `Nosfy/client-packages`: `feed/` for the .nupkg files, `packages/` for what the restore unpacks, and `lists/` for the remembered assemblies, apart from the machine's global packages folder. What the walk misses, the restore reports with NuGet's own errors.

The server runs a file on request, for an editor's Run command: MiniDsl's `minidsl/run`. A run is the build's example run for one file, in memory. `RuleSetBuild` compiles the file with the rules compiler, as the generator does, and compiles the C# it writes with the engine's sources, which it takes from the compiler (`EngineSource`), as a rule-set project's build does. It compiles for net10.0, the runtime's own, against Roslyn's metadata as the assemblies loaded in the process hold it, since an assembly in a browser has no file. It also compiles the rules project's C# files, where the `custom` methods are, and finds those methods in them with `CustomMethods.From`, as the generator does. They are the C# files the client has open on the server, as the playground opens an example's. Otherwise the host finds them. When an editor starts the server, `RulesProject` reads them from disk: the nearest folder, from the file's own up to the repository's root, with a .csproj, whose RootNamespace the run takes too, or else the folder of the file. It loads the assembly, which stays loaded, so a run of unchanged input takes the last build's analyzer. It hands the analyzer to a new `ExampleRunner`, with the restore the checks use. The output gives the passed and failed counts and each failure at its line, and the run fails when the runner finds anything wrong. A file with compile errors doesn't run, nor does a file whose `custom` methods its C# files don't define. A C# error gives its file and line. A rename fix finds references, which asks Roslyn for its persistent storage's configuration, and Roslyn's own reads the process's file name, which a browser doesn't have. So in a browser the workspace a run's fixes run in has services of its own (`FixWorkspaceHost`): Roslyn's, with a configuration that names no storage location. When an editor starts the server, the workspace has Roslyn's own services.

`src/Nosfy.Playground` is the playground: a static site that runs the server in the browser, behind an editor, with the samples as its examples. It is a WebAssembly app built on MiniDsl's `MiniDsl.Playground` package, whose build files write the page and the app's `Main` from the project's settings. Architecture.nosfy's example has Architecture.cs with it, in a tab of its own, which a run compiles with it. `dotnet run --project src/Nosfy.Playground` serves it. `dotnet publish src/Nosfy.Playground -c Release` writes the site, and `.github/workflows/playground.yml` deploys it to GitHub Pages on each push to `main`.

The playground runs the server in .NET on WebAssembly, in a Web Worker. The playground's `PlaygroundLanguage.Create` makes the language with `NosfyHost.Browser`. NuGet's restore can't run there, so that host makes the feed itself the resolver, and the feed picks the assemblies (`PackageFeed.ResolveAsync`): it takes the highest version it got of each ID and the `ref` folder nearest the target, else the `lib` one, and checks no version conflicts. It gives NuGet's NU1101 and NU1102 for a package it can't get, and NU1202, with NuGet's message, for a package with `lib`, `ref` or `build` assets for other frameworks only. The site carries the reference assemblies of netstandard2.0 and net8.0, which the samples use, and of net10.0, which a run compiles against: `Nosfy.Playground.csproj` leaves out the other targets' packages. `ReferenceAssemblies` reads each target's package in a method of its own, so a missing package fails only a file with that target, with an error that names the target. The publish trims only the framework and the packages marked trimmable, which leaves Roslyn whole for a run's compile. It would trim System.Composition.AttributedModel and point its types at System.Private.CoreLib, where a compile finds none, so the project copies it whole: a rule set with fixes needs its `ExportAttribute`. A run in the browser takes seconds, most of it the engine's compile: Style's 18 examples take 9 to 19 seconds, and 1.5 seconds again with no change. Architecture's 25 take about 5 seconds. The compile holds the worker's one thread, so the server answers nothing else meanwhile.

### Parser generator

MiniDsl is a source generator that reads a W3C EBNF grammar from `AdditionalFiles`. It writes a strong LL(k) predictive parser with no backtracking, a typed syntax tree, and line-by-line error recovery. Each choice reads ahead only as far as its options start alike, up to `Lookahead` tokens, so the analysis stays fast whatever the cap. Its generated code uses only the BCL. Nosfy uses it for `nosfy.ebnf`, in three classes: `NosfyLexer`, `NosfyGrammar` and `NosfyCompiler`. MiniDsl writes the types the stages share into the generated classes: spans and problems into `NosfyLexer`, and `Bound` into `NosfyCompiler`. `NosfyLexer.Span` converts to and from Roslyn's `TextSpan` through a partial declaration in `NosfyLexer.cs`. Nosfy.Compiler needs no assembly beside its own, so the package carries only `Nosfy.Compiler.dll` in `analyzers/dotnet/cs`. It lives in a repository of its own, [nth-commit/MiniDsl](https://github.com/nth-commit/MiniDsl), and the build takes it from the `MiniDsl` package. The package carries the generator only as an analyzer, so Nosfy.Compiler.Tests references its assembly from the package's `analyzers` folder for the grammar tests.

## Testing

- **Feature snapshots.** `FeatureTests` runs each case under `tests/Nosfy.Compiler.Tests/Features` through the generator, builds the analyzer and runs the example runner. Verify compares the outcome with the `.verified.txt` file beside the case. Each feature folder has a `Valid.nosfy` that passes, and a case for each way the feature can fail. `Unsupported/` records the NOSFY002 errors.
- **The grammar as the source of truth.** `GrammarChecker` interprets the syntactic productions of `nosfy.ebnf` on its own, without the generated parser. `ParserConformanceTests` runs it and the parser over every `.nosfy` file in the repository: both must accept the same files and reject each invalid file on the same line. The lexer's keywords and punctuation must be the words and symbols the grammar quotes. `LookaheadTests` checks that the lookahead `NosfyGrammar` is generated with, the default, decides every choice, and keeps a list of the choices one token doesn't decide.
- **Robustness.** `RobustnessTests` compiles thousands of broken copies of the samples: truncated, with a line removed, duplicated or re-indented, and with a token removed or replaced. Each must end in diagnostics inside the file, never an exception. A copy that still compiles must produce C# that parses.
- **Samples.** The samples' examples run in the tests. The Minimal consumer's build runs the MSBuild pipeline end to end.
- **Package consumers.** CI packs Nosfy and builds the projects in `tests/PackageConsumers` against the package, with warnings as errors: one on the package's own Roslyn, one on Roslyn 5.0, one on Roslyn 5.0 with central package management, and one with its own Workspaces. Restore fails if the package's dependencies conflict with the project's Roslyn. See A18.
- **Generated code.** Snapshots of the parser generator's output, for a small calculator grammar and for `nosfy.ebnf`.

## Build constraints

- The analyzer, generator and engine target `netstandard2.0` and reference Roslyn 4.14. An analyzer must not reference a newer Roslyn than the compiler that loads it, and 4.14 ships with .NET SDK 9.0.300 and Visual Studio 17.14.
- The example runner and the language server load analyzers in their own process, so they reference the newest Roslyn, `RunnerRoslynVersion` in `Directory.Packages.props`. An analyzers project built against any Roslyn from 4.12 up to it runs its examples. See A16. The compiler tests take the same version, since they compile what the generator writes, which uses union types.
- Nosfy's code compiles with nullable warnings as errors. The engine and the generated analyzers also compile in each analyzers project, with nullable checking on, so a warning there would reach the project's build. The tests that build analyzers fail on any warning in generated code, the engine included.
- The compiler and parser generator use C# preview union types, so building Nosfy needs the .NET 11 SDK that [global.json](../global.json) pins. The generated analyzer and the engine have no unions, so the package works with the .NET 10 SDK. The engine uses no unions or records, since it compiles into each rule set with the rule set's language version.
- A switch over a union that misses a case is an error (CS8509).
- Package versions are managed centrally in `Directory.Packages.props`.

## Decision register

Dates are in 2026. Each entry gives the decision, the reason, and the alternatives that were rejected.

### Scope

| # | Date | Decision | Reason | Rejected |
|---|---|---|---|---|
| S1 | 12-03 | Compile rules to an analyzer | Rules report in the IDE and the build, with per-rule IDs that `.editorconfig`, `#pragma` and suppressions understand. A library can ship rules | A rule library evaluated at run time |
| S2 | 12-04 | Describe the symbol graph only | The symbol model is small and stable. Syntax has hundreds of node kinds | Statement and expression patterns in the language |
| S3 | 12-04 | Leave baselines to a separate `DiagnosticSuppressor` | Baselines apply to any analyzer | A baseline file of symbol IDs, a file of counts, `GlobalSuppressions` |
| S4 | 12-04 | Keep fix actions few and simple, with `custom` fixes as the escape hatch | Each action is generated code that must be right in every case | A fix language |
| S5 | 12-04 | Generate nothing for a file with errors | A half-working analyzer hides mistakes | Generating the rules that compiled |

### Architecture

| # | Date | Decision | Reason | Rejected |
|---|---|---|---|---|
| A1 | 12-03 | A custom language, specified in EBNF | Nested `and`, `or` and `not` read poorly in data formats | YAML, JSON, a fluent C# API |
| A2 | 12-03 | One analyzer class per file, generated by an incremental source generator | Generated descriptors give each rule a real diagnostic ID | |
| A3 | 12-03 | Compile the engine's source into each rule set | The analyzer ships as one DLL | |
| A4 | 12-03 | Use C# preview union types in the compiler | Bound and syntax models are closed sets of cases, and a switch that misses one fails the build | |
| A5 | 12-04 | Nest the code fix provider in the analyzer class, in the same assembly | It can call private `custom` fix methods. The analyzer never touches Workspaces, so the compiler loads it without them | A separate code fix assembly |
| A6 | 12-04 | Plain Roslyn types for `custom` fixes: `Task<Document>(Document, Diagnostic, CancellationToken)` | Nothing new to learn | A Nosfy fix API |
| A7 | 12-04 | Name the analyzer class after the file. The header gives only the namespace | The class name shows in the file tree, and a namespace change doesn't rename the class | A `ruleset X` header, a `RuleSetAnalyzer` suffix, a `.ruleset` extension (taken by Visual Studio) |
| A8 | 12-04 | Make the `namespace` header optional, defaulting to `RootNamespace` | Most rule sets live in a project with a root namespace already | A required header |
| A9 | 12-05 | Resolve a rule set's names once per compilation, and bind only names that could match | Over Dapper, analysis time fell from 229 ms to 11 ms (Minimal), 255 ms to 2 ms (Architecture) and 32 ms to 22 ms (Style), with the same diagnostics | A callback per syntax node |
| A10 | 12-05 | Rename the project to Nosfy, with `.nosfy` files and NOSFY IDs | No NuGet package had the name | |
| A11 | 12-05 | Push a prerelease package from each commit to `main`, versioned `1.0.0-beta.{height}` by Nerdbank.GitVersioning. The commit hash goes in the package's repository metadata | NuGet ignores build metadata, so `1.0.0-beta+<hash>` would give every commit the same version. The git height rises with each commit and is reproducible locally | `1.0.0-beta+<hash>`, the CI run number, MinVer (versions from tags), GitVersion (more configuration) |
| A12 | 12-05 | Publish one package, `Nosfy`, that carries the build files, the compiler under `analyzers/`, the engine's source and the published example runner under `tools/`. It depends on the Roslyn packages. `build/Nosfy.props` tells a checkout from the package by whether the compiler's project exists | One reference sets up an analyzers project, and users don't need the .NET 11 SDK. The parser generator is used only to build Nosfy, so it isn't published | A git submodule only, publishing the parser generator |
| A13 | 12-06 | Take the symbol of a name in executable code from its body's operation tree, and ask the semantic model only about other names and names the tree doesn't account for | `GetSymbolInfo` on each name in a body allocated about 8 KB per name; one operation tree per body costs far less. A rule whose candidates any name can spell (a type others derive from, a type `var` can stand for, `in`) bound every name in the project. Over Dapper, the ban list's analyzer time fell from 325 ms to 134 ms, and a build's allocations from 216 MB to 119 MB. The diagnostics stayed the same, except the 12 in documentation comments, which only the callbacks reached | Roslyn's callbacks for each name, which the engine used when names couldn't narrow the search |
| A14 | 12-06 | Match symbols against a predicate's targets with loops, without lambdas or iterators | A ban list's `either` tests each entry separately, and `in` tests them again at each declaration around a name, so matching ran about 3.5 million times on Newtonsoft.Json. Each call allocated a closure, and usually a delegate. A build there fell from 379 ms to 335 ms and from 471 MB to 224 MB, with the same diagnostics | |
| A15 | 12-07 | Move the parser generator to a repository of its own, MiniDsl, with its language server and playground, and take all three from NuGet packages | Other languages can use the generator, the server and the playground, and Nosfy builds with no other checkout. This replaces A12's choice not to publish the generator | A checkout beside this repository, found by an MSBuild property |
| A16 | 12-08 | An analyzers project may reference any Roslyn from 4.12 up to `RunnerRoslynVersion`. The engine stays within 4.12's API, and CI builds the Minimal rules project against 4.12 and 5.0, examples included. The example runner and the language server reference `RunnerRoslynVersion`, the newest Roslyn, so they load an analyzer built against any version in the range | A project picks its Roslyn by the oldest compiler that loads its analyzer, and some already have analyzers on Roslyn 5. 4.12 shipped with .NET SDK 9.0.100, and the engine uses its partial properties and collection expressions. The runner and the server load the analyzer in a process of their own, which no compiler loads, so they can be newer than any compiler. .NET binds a reference to an older Roslyn to the newer one loaded | Roslyn 4.14 only, which failed restore with NU1608 and crashed the runner for a project on Roslyn 5. A floor of 4.14, the package's own dependency. A floor below 4.12, which needs the engine to find newer APIs by reflection |
| A17 | 12-08 | The generator adds the engine's source to each rule set, from resources of the compiler, as generated code with `#nullable enable`. The package no longer carries the source as files | A project's own analyzers ran on the engine, and Meziantou reported over 100 errors in it on a production codebase. Generated code is skipped by analyzers, and the header marks it so without build machinery. The engine's files stay free of directives, and its project checks them with nullable warnings as errors. Nosfy emits null-safe code, so a consumer can check it fully | `Compile` items marked generated by a global analyzer config, which needed `#nullable enable` in each file; copies in `obj` with the header added; `#nullable enable annotations`, which would hide nullable warnings instead of preventing them |
| A18 | 12-08 | The package depends only on `Microsoft.CodeAnalysis.CSharp`. It carries the Workspaces assemblies at the same version, and Nosfy.targets references them at build time, unless the project gets assemblies of the same names from a package | `Microsoft.CodeAnalysis.CSharp.Workspaces` requires exactly its own version of the other Roslyn packages, so as a dependency it failed restore with NU1608 for a project on a newer Roslyn, unless the project raised both packages together. A reference added after restore holds no package to a version, so the project needs no setting. A code fix built against Workspaces 4.14 loads with any newer Workspaces. The package grows by about 3 MB | The Workspaces dependency, with the docs telling projects to raise both packages. A Workspaces `PackageReference` in Nosfy.targets at the project's own `Microsoft.CodeAnalysis.CSharp` version: NuGet doesn't import a package's targets during restore, so the reference was never restored. An MSBuild SDK, whose targets restore does import, which changes how a project references Nosfy |

### Parser generator

| # | Date | Decision | Reason | Rejected |
|---|---|---|---|---|
| P1 | 12-04 | Write a parser generator | Yoakke stopped at the first error and returned no tree, named internal rules in messages, backtracked, shipped six nightly DLLs, and kept the grammar in attributes, which generators can't chain | Yoakke |
| P2 | 12-04 | Strong LL(k) with no backtracking. A choice the lookahead can't decide is a build error (PG003) | Predictable errors and performance | Falling back to backtracking |
| P3 | 12-04 | Generated code uses only the BCL, with its own `Span` | A runtime parser shouldn't ship Roslyn | Roslyn's `TextSpan` |
| P4 | 12-04 | Tokens are a readonly partial struct | No allocation per token | Token interfaces, static abstract members (not on `netstandard2.0`) |
| P5 | 12-04 | Terminals are named in the attribute. The first production is the start | W3C EBNF has no terminal marker, and inference failed on both grammars | Inferring terminals |
| P6 | 12-04 | Always generate union types | One model for every grammar | An option to turn unions off |
| P7 | 12-04 | The grammar is the single source of the syntax tree's shape | The hand-written tree and builder repeated the grammar | Hand-written syntax classes |
| P8 | 12-04 | Language-specific behaviour goes in C# hooks (`ExpectedLabel`, `FoundLabel`, `Reword`, `ReportMisplaced`). The grammar changes only to describe syntax | Directives in the grammar would change behaviour invisibly | Label comments in the grammar, an any-order grammar, `/*~ any order */` annotations |
| P9 | 12-04 | What each production means goes in `NosfyGrammar.Docs.cs` | Keeps the grammar free of prose | Comments in the grammar |
| P10 | 12-04 | Check the order of a rule's lines in the binder | The grammar stays a description of each line | Ordering in the grammar |
| P11 | 12-04 | Ship the parser generator as its own package | It is useful outside Nosfy | |

### Language

| # | Date | Decision | Reason | Rejected |
|---|---|---|---|---|
| L1 | 12-04 | Every rule is an effect, an occurrence and where it is (`in`, `to`). Occurrence and place use the same conditions | One kind of thing to learn | Separate subject and predicate grammars |
| L2 | 12-04 | A bare symbol after `forbid` means any reference to it | Short | `forbid use of X`, `calls to X` |
| L3 | 12-04 | `restrict X to P`, lowered to a `forbid` | Reads as intended. A use from inside X is allowed | `forbid X except within P` |
| L4 | 12-04 | Remove `at` | On an attached occurrence the other conditions already test the declaration. No rule needed its other meaning | Keeping it |
| L5 | 12-04 | Terse occurrence words: `attribute`, `modifier`, `prefix`, `suffix`, `case`, `word`, `file` | Short | `has attribute`, `name prefix`, `named "…"` |
| L6 | 12-04 | `parameters (…)` and `parameters contains (…)` as conditions | Overloads are picked by parameter types | `X.Y(object)`, `takes`, `arguments` |
| L7 | 12-04 | `selector` | A CSS selector picks things. A filter removes them | `filter`, `define`, `role`, `set`, `kind`, `let X =` |
| L8 | 12-04 | `nonexample` | A counterexample disproves a claim | `counterexample` |
| L9 | 12-04 | Selectors have examples | A selector is tested like a rule | |
| L10 | 12-04 | `*` and `**` in dotted names. `any` matches everything | Globs over full names | `named`, `in namespace "…"`, `declared in`, a bare `*` |
| L11 | 12-04 | Significant indentation | Rules read as outlines | Braces |
| L12 | 12-04 | AND by juxtaposition and lines, `or` inline, `either` and `neither` as indented lists | Lines read as a list of requirements | An `and` keyword |
| L13 | 12-04 | A single identifier is a selector or a C# type keyword. A type outside any namespace needs `is` | Selectors and types can't be confused | Resolving single identifiers as types |
| L14 | 12-04 | Bare modifiers test what a symbol is. `modifier M` tests the keyword as written | Interfaces are abstract and structs sealed whether or not they say so | Only keywords as written |
| L15 | 12-04 | Cases share one ID. Only the message varies by case | Users configure severity and suppression per ID | `rulegroup`, an ID per check, a `{case}` placeholder, required case names, a string-building grammar |
| L16 | 12-04 | Rule IDs have the form `[A-Z][A-Z0-9]*[0-9]`, checked in the binder | A clear error at the ID | A `RuleId` terminal |
| L17 | 12-04 | Fix examples go inside the fix, with `becomes`. `example N` reuses a rule example | The fix and its proof stay together | Labels, IDs, numbering from 0 |
| L18 | 12-04 | Fix actions are single verbs: `substitute`, `add`, `remove`, `custom` | Short and regular | `replace with`, `rename to` |
| L19 | 12-04 | `target "net8.0"` sets the examples' reference assemblies. The analyzer always targets `netstandard2.0` | Examples compile against a real framework | `examples target` |
| L20 | 12-04 | References without a name count: `var`, `new()`, operators, indexers, `foreach`, `await`, deconstruction, collection initializers, queries | A ban shouldn't be avoidable by writing the use without a name | Names only |
| L21 | 12-04 | `file` under `in` and `to` tests the occurrence's own document | Namespaces and partial types span documents | Every document of the declaration |
| L22 | 12-04 | Name tests test only names the author chooses | Overrides and implementations can't be renamed | Testing every name |
| L23 | 12-05 | Braces for every placeholder, in messages and templates. `$todo(...)` stays | One placeholder syntax | `$receiver`, `$arguments` |
| L24 | 12-05 | A TODO marker raises its own rule, with the rule's ID and severity | Work a fix leaves stays visible until done | A separate marker ID |
| L25 | 12-05 | A `custom` condition runs after the others, whatever the written order | Authors don't need to know the order | Written order |
| L26 | 12-05 | `package "Id" "Version"` beside `target`, one exact version, restored in the runner's process with NuGet's libraries and remembered under `obj/` | Real types replace stubs. nuget.config, feeds and credential providers work as in a build. A first restore takes about 0.2 s, against about 1 s for `dotnet msbuild -restore`, which mostly spends its time starting MSBuild | The analyzers project's `PackageReference`s, which restore for `netstandard2.0`; running `dotnet msbuild -restore`; reading nuspecs from the global packages folder; version ranges |
| L27 | 12-07 | `forbid X as Y` flags a value of a type matching X that converts to a type matching Y and not X, using the compiler's conversions. Other conditions test the value's type where it converts. `{symbol}` is the source type and `{target}` the converted-to type | Some APIs are safe on one interface and unsafe through another: an `IQueryable<T>` passed to an `IEnumerable<T>` extension runs its query synchronously. Banning the extensions would also ban them on in-memory sequences. Conversions are part of the semantic model that S2 keeps to, not syntax patterns | A `custom` condition per rule; a receiver-type test on calls only, which misses `foreach`, arguments and returns; a `{source}` placeholder |
| L28 | 12-07 | `expression`: the occurrence is inside a lambda converted to an expression tree, at any depth | Code in an expression tree is translated by a LINQ provider and never runs as written, so rules about run-time behaviour skip it. The test reads the lambda's conversion from the semantic model, within S2. The name follows `System.Linq.Expressions.Expression`; a condition that held for every C# expression would be no use, so the word reads as an expression tree | Testing for `IQueryable` receivers, which misses query clauses and nested subqueries; a `custom` condition; the names `quoted`, which few C# readers know, and `translated` |
| L29 | 12-07 | A rule's cases may flag different kinds of occurrence | One ID can cover one concern checked several ways, as blocking queries are flagged as conversions and as calls. The engine already analyses each kind on its own, and occurrences of different kinds never coincide | All cases of one kind, which existed only so the first matching case could report |
| L30 | 12-07 | `via M`: a conversion's value is an argument of a member matching M, an extension method's receiver included | Queryable's operators take sequences as `IEnumerable<T>`, as `Join` and `Union` take their second, and translate them to SQL, so a conversion's type alone can't tell them from `ToList`. On a production EF Core codebase, these were 14 of EF001's 22 false positives in its domain project | Reusing `in`, which tests the declarations around an occurrence and reads the same on a method; having the effect's other lines test the receiving method, which changes their meaning and leaves assignments and returns with no method to test; `into` and `for`, which read like `to` and like scope |
| L31 | 12-08 | `alias Mvc Microsoft.AspNetCore.Mvc` replaces both forms of `using`. It applies wherever a symbol name is written, patterns and `provides` lines included. On its own it isn't a condition, and it shares its names with selectors. Its target isn't checked, only the full names that start with it | Every name has one full form when the file compiles, so no name is ambiguous and `assembly` covers them all. Keeping only half of C#'s `using` would suggest the other half. Other declarations have no `=` | Importing namespaces, `using X = Y`, `alias X = Y`, `alias Y as X` (`as` flags conversions), an alias as a condition (a one-line selector does that), checking the target, which needed exceptions for what an `assembly` provides |
| L32 | 12-08 | `{symbol}`, `{target}` and `{site}` all write symbols in the compiler's error message format, with namespaces | One format for every placeholder reads consistently, and a full name is never ambiguous: two types of one name in different namespaces stay apart. It is the format the compiler's own diagnostics use | The short format for `{site}`, which it used until now, while the others were full; the short format everywhere; a format of the type's and member's names only, which UPS0203's long `{target}` prompted |
| L33 | 12-09 | Type arguments are types or `_`, by identity. `_` replaces the empty form, `IHandler<,>`, which is now an error that suggests `IHandler<_, _>`. Only a name's last part takes types; `_` goes anywhere | One spelling for "any type", and the same `_` reads in `IHandler<Command, _>`. Matching by identity keeps an argument from meaning "this type or anything deriving from it", which is a name's meaning as a whole. Type arguments on a containing type (`Task<int>.Result`), after `attribute` and in globs wait for a rule that needs them (NOSFY002) | Keeping `<,>` beside `_`; `<,>` only, with no way to fix some arguments and not others; matching arguments through base types or conversions |
| L34 | 12-09 | `require implements X` and `require derives X`: a `require` whose first relation comes before any attribute, modifier, name test or file (superseded by L37: whose `require` line holds the relation) requires it of each class, struct or interface (`derives`: class) that matches, other than a static class. It reports at the identifier, has no derived fix, and its `{target}` is X in C# form when X is one name and as written otherwise | A rule can require a capability, as `IDisposable` on connections, without a `custom` condition, and type variables will build on it. Position decides between a relation and an attached occurrence, so `require implements IDisposable` with `suffix "Connection"` and `require suffix "Exception"` with `derives Exception` both read as written (superseded by L37, where `when` holds the declaration's conditions) | An attribute, modifier, name or file always winning over a relation, which reads `require implements X` with `suffix "S"` backwards; a derived fix that adds X to the base list, which is ambiguous with `or` and `_` |
| L35 | 12-09 | In a `require`, an `or` that holds the first `implements` or `derives` is an error that suggests `implements (A or B)`. This covers `implements A or B`, which parses as `(implements A) or B`, and `implements A or implements B` | No occurrence accepts a top-level `or`: an `or` of attributes, modifiers, names or files is a condition, and names put alternatives inside the operand, as in `suffix ("Async" or "Task")`. `implements` matches at any depth, so `implements A or implements B` means the same as `implements (A or B)`, and accepting it would add a second spelling. The error catches the reading the proposal's examples suggest. Open to revisiting: see Open questions | Accepting `implements A or implements B`, and `derives A or implements B`, as the occurrence. It costs little, since the engine already tests the required relation as one predicate |
| L36 | 12-09 | Type variables are written `$T` in a type argument. In a `require implements` or `require derives`, the top-level `implements` and `derives` conditions in `when` (L37) bind them, once for each construction they match, and the occurrence uses them. Every `$T` in one effect is the same type, compared by symbol identity. `{$T}` prints the bound type in the compiler's error message format, in slots after `{expected}`. Each binding that fails reports at the base-list entry that bound it, across partial declarations, or at the identifier when a base type brought it in. Anywhere else, a variable is NOSFY002 | A rule can tie two relations together, as a validator of `T` needing a handler of `T`, without a `custom` condition. `$` marks a metavariable in Semgrep's patterns, and it can't be confused with a type, a selector or a built-in placeholder. Binding only in positive top-level relations keeps every binding definite; `or`, `not` and nested arguments wait for a rule that needs them | `<var T, _>` and `<let T, _>`, which imply one declaring position, clash with L13's single identifiers or reserve keywords; `rule X<T>` with a bare `T`, which shadows selectors (L13), shares `{T}` with the built-in placeholders, invites `rule X<int>` and needs rules for unused variables; `?T`, with less precedent than Semgrep's `$` |
| L37 | 12-09 | An effect with `in`, `to` or `when` is an `effect` block. Its lines are siblings in a fixed order: `forbid`, `require` or `restrict` with the occurrence, then `in` (or `to` in a `restrict`), then `when`, each at most once. An effect with no clause stays one line. Conditions side by side on one line all hold, and `or` joins them; more lines of conditions are indented one level under their keyword. `when` tests the declaration that carries an attribute, modifier, name, file or relation occurrence, and any other condition beside such an occurrence is an error that points to `when`. A reference or conversion keeps its conditions with the occurrence and has no `when`. Type variables bind in `when`. `in` no longer chains, and inside parentheses and selectors it is unchanged | Under L34, which of a `require`'s conditions was the occurrence depended on their order, so a reader had to know the rule to read `require implements IDisposable` with `suffix "Connection"`. A keyword per line says what each line is, and type variables read as bound in `when` and used by the occurrence. Sibling lines show an effect's parts at one level, and nested lines belong to the keyword above them. Old files fail through errors the language needs anyway: an `in`, `to` or `when` outside an `effect` block is a syntax error, and a bare declaration condition gets the error that points to `when` | L34's positional split; clauses indented under the effect after the occurrence's lines, where a clause's lines and the occurrence's looked alike; an `effect` block for every effect, which costs a line for the common one-line `forbid`; `and` between conditions on one line, a second spelling of conditions side by side; `for` as the keyword, which reads as a loop or a scope; `when` on the effect's line, which gives one clause two places; `when` for references, which would split one symbol's conditions between two places |

### Diagnostics

| # | Date | Decision | Reason | Rejected |
|---|---|---|---|---|
| D1 | 12-04 | Stable IDs: NOSFY001–005 from the compiler, NOSFY010–012 from the runner, NOSFY020 from the generated analyzer. C# errors keep their `CS` IDs at their place in the `.nosfy` file | Errors read like C# errors | |
| D2 | 12-04 | An unsupported feature is always an error (NOSFY002) | Never silently ignored | Ignoring it |
| D3 | 12-04 | The error contract: never throw, always a tree, errors don't block each other, recovery by line, one error per mistake | The compiler should serve a language server later | Stopping at the first error |
| D4 | 12-04 | An exact name that doesn't resolve in the examples is an error (NOSFY011). Globs aren't checked in the examples; D7 checks some in the analyzed code | Catches typos. A glob that matches nothing in the examples may match real code | Checking globs |
| D5 | 12-05 | An example fails when the analyzer throws | An analyzer exception (AD0001) hid bugs | Dropping AD0001 |
| D6 | 12-07 | `assembly "A"` with `provides N.**` says which project declares a name. The examples needn't resolve it, and the analyzer reports it (NOSFY020) when it runs on A and A's source doesn't declare it | The analyzers project can't reference the projects it checks. A stub copies the rule's typo, and a ban on a name that doesn't exist reports nothing | Reporting unresolved names in every project, since a project needn't reference every other; turning NOSFY011 off for a name, which leaves a ban's typo unchecked |
| D7 | 12-08 | A glob that only one `assembly` can match, and each `provides N.**` line, must match something that assembly's source declares (NOSFY020) | A misspelled glob in a ban reports nothing. An assembly that provides everything a glob can match is the one place where no match is a mistake | Checking globs that several projects can match, since no build sees them all; allowing globs for code that doesn't exist yet, which exact names don't allow either |

### Testing

| # | Date | Decision | Reason | Rejected |
|---|---|---|---|---|
| T1 | 12-04 | End-to-end snapshot tests per feature, with Verify | One place shows a feature's behaviour and its errors | Hand-rolled snapshot files |
| T2 | 12-04 | A grammar checker that interprets `nosfy.ebnf` on its own | Catches drift between the grammar and the parser | Trusting the generated parser |
| T3 | 12-04 | Port the grammar checker from Python to C# | One toolchain. `dotnet test` runs it | A Python script |
| T4 | 12-05 | Benchmarks over real code, with Dapper as a submodule | Measures the analyzers on code they didn't come from | |
| T5 | 12-06 | Benchmark a ban list against BannedApiAnalyzers 4.14.0, with the same APIs in `BannedSymbols.txt` and a `.nosfy` file | Nosfy started as its successor. The benchmark measures both on the same job, and `report` lists where their diagnostics differ | |
| T6 | 12-06 | Add Polly.Core 8.9.1 as a corpus | Modern async code, with generics, records, pattern matching and lambdas, which Dapper and the engine have little of | Newtonsoft.Json, whose sources need its `HAVE_*` symbols for each target framework |
| T7 | 12-06 | Add Newtonsoft.Json 13.0.4 as a corpus, compiled with its net8.0 `HAVE_*` symbols | Several times the other corpora's size, with deep class hierarchies and many uses of the banned APIs | |

## Open questions

- Examples that need NuGet packages reference them with `package` (L26). Shared frameworks that ship as framework references rather than packages, such as ASP.NET Core 3.0 and later, still need preludes of stub types.
- Two `.nosfy` files with the same namespace and file name in one project aren't reported.
- Whether Rider's light bulb shows the nested code fix provider, and places the caret where a fix asks, is unverified.
- Whether the parser generator's `TokenKind` should be an enum or a union.
- Whether a `require` should accept an `or` of relations as its occurrence, as in `implements A or implements B` (L35). Its only addition to `implements (A or B)` is mixing relations, as in `derives HandlerBase or implements IHandler`. A rule that needs that would be the reason to build it.
