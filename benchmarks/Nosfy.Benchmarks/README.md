# Nosfy.Benchmarks

[BenchmarkDotNet](https://benchmarkdotnet.org) benchmarks for the Nosfy compiler and the analyzers it generates. The inputs are the three sample rule sets: `Minimal`, `Architecture` and `Style`.

| Class | Measures |
|---|---|
| `CompilerBenchmarks` | Each compiler stage on a `.nosfy` file: `Lex`, `Parse` (lex and parse), `Bind`, `Emit`, and `Full`, which runs all four as the generator does |
| `GeneratorBenchmarks` | The incremental generator in a `GeneratorDriver`: the first run, a rerun after an edit to the `.nosfy` file, and a rerun after an edit to the project's C# |
| `AnalyzerBenchmarks` | A corpus's diagnostics with each generated analyzer. Rule set `None` compiles without an analyzer, the baseline |

Run them in Release:

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- --filter '*'
```

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- --filter '*Compiler*' --job short
```

`report` prints what each generated analyzer reports on each corpus, and the time Roslyn measures inside its callbacks, without binding the corpus:

```bash
dotnet run -c Release --project benchmarks/Nosfy.Benchmarks -- report
```

## Corpora

A corpus is one project's sources, in one compilation against the runtime's assemblies and Roslyn, with the preprocessor symbols of its target framework. `Corpus` in [Inputs.cs](Inputs.cs) lists them:

| Corpus | Sources | Lines |
|---|---|---:|
| `Engine` | [src/Nosfy.Engine](../../src/Nosfy.Engine) | 4,070 |
| `Dapper` | `benchmarks/corpora/Dapper/Dapper`, the library of [Dapper](https://github.com/DapperLib/Dapper) 2.1.100, as its net10.0 build compiles it | 10,429 |

Corpora from other repositories are git submodules under `benchmarks/corpora`, pinned to a release. A corpus whose submodule isn't checked out is left out. To check them out:

```bash
git submodule update --init
```

A corpus that needs references or generators it doesn't get compiles with errors, and `report` lists them. Dapper has 4: its `[GeneratedRegex]` methods, which the regex source generator would implement.

To add a corpus, add its submodule under `benchmarks/corpora`, check out a release tag, and add a line to `Corpus.Definitions`.
