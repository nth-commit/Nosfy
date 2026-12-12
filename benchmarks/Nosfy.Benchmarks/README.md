# Nosfy.Benchmarks

[BenchmarkDotNet](https://benchmarkdotnet.org) benchmarks for the Nosfy compiler and the analyzers it generates. The inputs are the three sample rule sets, `Minimal`, `Architecture` and `Style`, and a ban list that `BannedApiBenchmarks` compares with [BannedApiAnalyzers](https://github.com/dotnet/roslyn/tree/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.BannedApiAnalyzers).

| Class | Measures |
|---|---|
| `CompilerBenchmarks` | Each compiler stage on a `.nosfy` file: `Lex`, `Parse` (lex and parse), `Bind`, `Emit`, and `Full`, which runs all four as the generator does |
| `GeneratorBenchmarks` | The incremental generator in a `GeneratorDriver`: the first run, a rerun after an edit to the `.nosfy` file, and a rerun after an edit to the project's C# |
| `AnalyzerBenchmarks` | A corpus's diagnostics with each generated analyzer. Rule set `None` compiles without an analyzer, the baseline |
| `BannedApiBenchmarks` | A corpus's diagnostics with one ban list, from the analyzer generated from [Banned/Banned.nosfy](Banned/Banned.nosfy) and from BannedApiAnalyzers reading [Banned/BannedSymbols.txt](Banned/BannedSymbols.txt). Analyzer `None` is the baseline |

Run them in Release:

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- --filter '*'
```

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- --filter '*Compiler*' --job short
```

`report` prints what each generated analyzer reports on each corpus, and the time Roslyn measures inside its callbacks, without binding the corpus. It then runs the two ban analyzers and lists the diagnostics only one of them reports:

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- report
```

## Corpora

A corpus is one project's sources, in one compilation against the runtime's assemblies and Roslyn, with the preprocessor symbols of its target framework. `Corpus` in [Inputs.cs](Inputs.cs) lists them:

| Corpus | Sources | Lines |
|---|---|---:|
| `Engine` | [src/Nosfy.Engine](../../src/Nosfy.Engine) | 5,958 |
| `Dapper` | `benchmarks/corpora/Dapper/Dapper`, the library of [Dapper](https://github.com/DapperLib/Dapper) 2.1.100, as its net10.0 build compiles it | 10,429 |
| `Polly` | `benchmarks/corpora/Polly/src/Polly.Core`, the core library of [Polly](https://github.com/App-vNext/Polly) 8.9.1, as its net10.0 build compiles it | 9,933 |
| `Newtonsoft.Json` | `benchmarks/corpora/Newtonsoft.Json/Src/Newtonsoft.Json`, the library of [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) 13.0.4, as its net8.0 build compiles it, with its `HAVE_*` symbols | 68,920 |

Corpora from other repositories are git submodules under `benchmarks/corpora`, pinned to a release. A corpus whose submodule isn't checked out is left out. To check them out:

```bash
git submodule update --init
```

A corpus whose project has global usings, from implicit usings or `Using` items, gets them in one more file. A corpus that needs references or generators it doesn't get compiles with errors, and `report` lists them. Dapper has 4: its `[GeneratedRegex]` methods, which the regex source generator would implement. Polly and Newtonsoft.Json have none.

To add a corpus, add its submodule under `benchmarks/corpora`, check out a release tag, and add a line to `Corpus.Definitions` with the project's preprocessor symbols and global usings.

## Compared with BannedApiAnalyzers

Nosfy started as a successor to `Microsoft.CodeAnalysis.BannedApiAnalyzers`. [Banned/BannedSymbols.txt](Banned/BannedSymbols.txt) bans 10 types, 5 properties and 7 methods for version 4.14.0, which uses the same Roslyn as Nosfy. [Banned/Banned.nosfy](Banned/Banned.nosfy) bans the same APIs in one rule, `BAN001`. The benchmarks load the package's C# analyzers from its `analyzers/dotnet/cs` folder, as the compiler does, and pass the ban list as an `AdditionalFiles` item.

The two tools read a ban differently:

| | BannedApiAnalyzers | Nosfy |
|---|---|---|
| Method entry | One overload, named by its documentation comment ID | Every overload |
| Type entry | The type, and each use of its members | The type alone. `Banned.nosfy` adds `declared_in(BannedType)` to ban the members |
| Type written in a declaration (a field, parameter, local or return type), a cast or a type pattern | Not reported | Reported |
| Banned type as a type argument of a called member's type, as in `Action<StringBuilder, T>.Invoke` | Reported | Not reported |
| Name in a documentation comment, as in `<see cref="Console"/>` | Reported | Not reported |
| Location | The whole operation, as `items.ToList()` | The name, as `ToList` |

`report` matches two diagnostics when their spans overlap. On `Engine` and `Polly` every diagnostic matches. On `Dapper` the 50 unmatched Nosfy diagnostics are banned types in declarations. Of the 13 unmatched BannedApiAnalyzers diagnostics, 12 are names in documentation comments and one is a call through an `Action<StringBuilder, T>`. On `Newtonsoft.Json` the 41 unmatched Nosfy diagnostics are banned types in declarations, 3 casts and a type pattern, and the 33 unmatched BannedApiAnalyzers diagnostics are names in documentation comments.

Results on an Apple M5 Pro with .NET 10.0.12, from `report`. They were measured before the syntax redesign, when a type entry also matched the types deriving from it or implementing it, so Nosfy's counts may differ when `report` runs again. Analyzer time is the time Roslyn measures inside the analyzer's callbacks, run without concurrency. Each run of `report` takes the fastest of 5 runs. That time varied by up to 40% from one run of `report` to the next, so the table gives the fastest of three runs of `report`:

| Corpus | Analyzer | Analyzer time (ms) | Diagnostics | Unmatched |
|---|---|---:|---:|---:|
| `Engine` | Nosfy | 78.1 | 108 | 0 |
| `Engine` | BannedApiAnalyzers | 9.2 | 93 | 0 |
| `Dapper` | Nosfy | 104.2 | 530 | 50 |
| `Dapper` | BannedApiAnalyzers | 11.9 | 475 | 13 |
| `Polly` | Nosfy | 63.1 | 61 | 0 |
| `Polly` | BannedApiAnalyzers | 9.7 | 41 | 0 |
| `Newtonsoft.Json` | Nosfy | 225.2 | 801 | 41 |
| `Newtonsoft.Json` | BannedApiAnalyzers | 67.1 | 640 | 33 |

From `BannedApiBenchmarks`, which binds the corpus and runs analyzers concurrently, as a build does:

| Corpus | Analyzer | Mean | Allocated |
|---|---|---:|---:|
| `Engine` | None | 34.0 ms | 32.7 MB |
| `Engine` | BannedApiAnalyzers | 75.5 ms | 49.6 MB |
| `Engine` | Nosfy | 86.4 ms | 53.5 MB |
| `Dapper` | None | 53.6 ms | 29.5 MB |
| `Dapper` | BannedApiAnalyzers | 113.8 ms | 55.2 MB |
| `Dapper` | Nosfy | 134.6 ms | 62.8 MB |
| `Polly` | None | 29.3 ms | 27.3 MB |
| `Polly` | BannedApiAnalyzers | 50.8 ms | 37.3 MB |
| `Polly` | Nosfy | 59.8 ms | 43.0 MB |
| `Newtonsoft.Json` | None | 118.4 ms | 128.2 MB |
| `Newtonsoft.Json` | BannedApiAnalyzers | 271.1 ms | 200.3 MB |
| `Newtonsoft.Json` | Nosfy | 334.9 ms | 224.0 MB |

The two tables measure different things. Analyzer time counts the operation trees Nosfy asks for inside its callbacks. It leaves out the operation trees Roslyn builds before it calls BannedApiAnalyzers. The wall-clock benchmark is the fair comparison. Over the compiler alone, BannedApiAnalyzers adds 41 ms on `Engine`, 60 ms on `Dapper`, 22 ms on `Polly` and 153 ms on `Newtonsoft.Json`. Nosfy adds 52 ms, 81 ms, 30 ms and 216 ms. On `Newtonsoft.Json` Nosfy also allocates 96 MB more than the compiler, and BannedApiAnalyzers 72 MB. Before Nosfy stopped allocating closures to match references, it added 259 ms and 343 MB there.

Nosfy binds a simple name only when the name's spelling can refer to a banned API. Two kinds of entry match names of any spelling:

- A struct or a class that isn't static. `var` and inferred type arguments can stand for it without naming it.
- A `declared_in()` value, which `Banned.nosfy` uses to ban the members of the banned types.

Before the syntax redesign a type entry also matched the types deriving from it or implementing it, which can have any name, so a class that isn't sealed, or an interface, matched names of any spelling too. `any X` keeps that meaning.

Nosfy takes the symbols of the names in a member body from the body's operation tree, which it builds once per body. It used to ask the semantic model about each name, which allocates about 8 KB a call. On `Dapper` that took 325 ms of analyzer time, 166 ms of wall-clock time and 216 MB. The `Engine` corpus is Nosfy's engine, so its numbers from before the change aren't comparable.

To run the comparison:

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- --filter '*BannedApi*'
```

BenchmarkDotNet looks for `Nosfy.Benchmarks.csproj` under the repository root and stops if it finds more than one, as it does when git worktrees sit inside the checkout. `--inProcess` runs the benchmarks in the host process and skips the search.
