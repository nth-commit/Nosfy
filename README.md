# AnalyzerPrototype

A prototype language for writing Roslyn analyzers as rules. Each `.rules` file
describes a rule set: diagnostics, the code they flag, fixes, and examples that
double as tests. A source generator compiles the file into a
`DiagnosticAnalyzer`. The examples run on every build of the rule set.

````text
rule MIN002 "Write output through a logger"
    severity error
    message "{site} uses {target}; write through ILogger instead"

    forbid System.Console

    example ```
        using System;

        public class Greeter
        {
            public void Greet() => [|Console|].WriteLine("hello");
        }
        ```
````

## Layout

| Path | Contents |
|---|---|
| [grammar/rules.ebnf](grammar/rules.ebnf) | Language specification: syntax, layout rules and static semantics |
| [samples/architecture.rules](samples/architecture.rules), [samples/style.rules](samples/style.rules) | Aspirational rule sets that use the whole language; they drive the roadmap |
| [samples/Minimal](samples/Minimal) | A rule set the compiler supports today, and a console app that consumes it |
| [src/Rules.Compiler](src/Rules.Compiler) | Source generator: lexer, parser, binder, emitter |
| [src/Rules.Engine](src/Rules.Engine) | Runtime base class and symbol matching, compiled into each rule set |
| [src/Rules.ExampleRunner](src/Rules.ExampleRunner) | Runs a rules file's examples against the built analyzer |
| [build/Rules.targets](build/Rules.targets) | MSBuild import that turns a class library into a rule set |
| [tests/Rules.Compiler.Tests](tests/Rules.Compiler.Tests) | Parser, generator, error and robustness tests, plus a checker that keeps the samples in line with the EBNF |
| [tests/Rules.Compiler.Tests/Features](tests/Rules.Compiler.Tests/Features) | End-to-end snapshot cases, one folder per DSL feature |

## Architecture

```text
 .rules file ──► Lexer ──► Parser ──► Binder ──► Emitter ──► <RuleSet>RuleSetAnalyzer.g.cs
   (AdditionalFiles)   tokens,      syntax     bound      C# source        │
                       INDENT/      tree       model                       │ compiled with
                       DEDENT                                              ▼ Rules.Engine
                                                               rule set assembly (one DLL)
                                                                           │
                                     Rules.ExampleRunner ◄─────────────────┤ after build
                                     compiles each example,                │
                                     checks the [| |] spans                ▼
                                                               consumers reference it
                                                               as an analyzer
```

**Compiler** (`netstandard2.0`, runs inside the C# compiler as an incremental
generator). `RulesGenerator` picks up every `.rules` file in `AdditionalFiles`.

- `Lexer` turns indentation into `INDENT`/`DEDENT`/`NEWLINE` tokens and reads
  fenced code blocks.
- `Parser` is hand-written recursive descent over the full grammar. It
  recovers line by line, so a file reports every syntax error at once, one
  per broken line (RULES001).
- `Binder` checks the semantics and lowers the syntax tree to `BoundModel`,
  which holds only what the emitter can generate. Anything the grammar
  allows but the compiler can't generate yet is reported as RULES002 at that
  construct. Semantic errors are RULES003.
- `Emitter` writes one sealed analyzer class with a `DiagnosticDescriptor` per
  rule and a field per filter, and passes the rules' effects to the engine as
  data. Rules and filters share each filter's field.

Errors in a rules file are reported at their place in that file, so they show
up in the IDE and the build like C# errors. The generator emits nothing for a
file with errors.

**Engine** (`netstandard2.0`). `Rules.targets` compiles its source into the rule
set assembly, so the analyzer ships as one DLL. `RuleSetAnalyzer` registers
only the Roslyn callbacks its rules need. `SymbolPredicate` and
`SymbolResolver` resolve the names a rule mentions once per compilation, then
test each symbol against them. `SymbolKeywords` defines the symbol kinds and
modifiers. For `in`, the analyzer finds the declaration each reference is
written in, and tests it and the declarations around it.

**Example runner** (`net10.0`). After the rule set builds, `Rules.targets` runs
it over every `.rules` file in the project. It checks each file in three
stages, and each stage runs only when the one before it passed:

1. The preludes compile against the reference assemblies of the
   `examples target` (from the Basic.Reference.Assemblies packages).
2. Every `using`, and every name a filter or rule mentions, resolves in that
   compilation (RULES011). The runner resolves names with the engine's own
   `SymbolResolver`, so it matches what the analyzer will do.
3. Each `example` raises its rule at exactly the `[| |]` spans. Each
   `counterexample` doesn't raise it at all (RULES010). A filter's examples
   check which declarations it matches: exactly the marked ones. The runner
   gets the filter from the built analyzer, so it tests the generated code.

Problems print in MSBuild's error format at their exact place in the rules
file. That includes C# errors in preludes and examples, which keep their own
`CS` IDs. Set `RunRuleExamples=false` to skip the runner.

**Consuming a rule set**: reference the rule set project with
`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`. Each rule is a
normal diagnostic ID, so `.editorconfig` can change its severity.

## Building

The code uses C# preview features (union types), so it needs the .NET SDK
pinned in [global.json](global.json).

```bash
dotnet test
```

`FeatureTests` runs each case under
[tests/Rules.Compiler.Tests/Features](tests/Rules.Compiler.Tests/Features)
through the generator, builds the analyzer, and runs the example runner.
[Verify](https://github.com/VerifyTests/Verify) compares the outcome with the
`.verified.txt` file beside the case. A snapshot shows each diagnostic under
the line it points at, what the analyzer reported in rule examples, which
symbols each filter matched in its examples, and the example counts. Every feature folder has a `valid.rules` that passes, plus a
case for each way the feature can fail. `unsupported/` records the RULES002
errors for features that aren't built yet.

When an outcome changes, Verify writes `X.received.txt` and opens a diff tool
to accept it. To accept every change at once:

```bash
UPDATE_SNAPSHOTS=1 dotnet test
```

```bash
dotnet build samples/Minimal/Consumer
```

The consumer breaks every Minimal rule on purpose, so its build shows MIN001,
MIN002 and MIN003.

## Roadmap

The compiler supports the subset that `samples/Minimal/Rules/minimal.rules`
uses:

- `ruleset`, `rule`, `severity`, `message`, `category`, `because`, `help`
- `using` imports and aliases, `prelude` (named and unnamed), and
  `examples target`
- `filter`, with its examples
- `forbid` with symbol names (`System.Console`, `is DateTime` under
  `using System`, `Contoso.Orders` for a namespace), combined with `or`,
  `and`, `not`, `either` and `neither`
- symbol kinds (`class`, `local function`, ...), bare modifiers (`static`,
  `protected internal`, ...), `nested` and `any`
- `derives`, `implements` and `returns`
- `in`, on an effect and in a filter
- `example` and `counterexample`

The goal is to compile [samples/architecture.rules](samples/architecture.rules)
and [samples/style.rules](samples/style.rules) and pass all their examples.
`SampleExampleTests` already checks that every code block in those samples
compiles. `SampleRuleTests` cuts the supported filters and rules out of the
samples and checks that they pass their examples. Each step below lands a slice of the language and turns on rules
in the samples.

1. **File-level declarations** (done)
   - `prelude`, `using` and `examples target`, with prelude C# errors and
     unresolved names reported in the rules file.

2. **Filters and `in`** → ARCH001 (done)
   - Filters, shared by the generated code, with their examples checked by
     the runner.
   - `derives`, `implements` and `returns`, including open generics such as
     `IRequestHandler<,>`.
   - Symbol kinds, bare modifiers, `nested` and `any`.
   - `in`, on an effect and in a filter.

3. **`restrict … to`, wildcard patterns and attributes** → ARCH004, then
   detection for ARCH003
   - Add `type` and `*`/`**` namespace patterns (`Contoso.**.Infrastructure`).
   - Add `restrict X to P`, including the rule that a usage is allowed when
     the code using it also matches X.
   - Add `attribute` as something a rule can flag.

4. **`case` and `parameters`** → detection for ARCH005
   - Several checks under one ID. The first matching case reports, with that
     case's message.
   - Add `parameters (…)` and `parameters contains (…)` for picking overloads.

5. **Fixes** → ARCH002, ARCH003 and ARCH005 fixes, and the fixes in
   `style.rules`
   - Generate a `CodeFixProvider` next to the analyzer.
   - Fixes derived from the effect (`fix "Seal {symbol}"` adds `sealed`).
   - `strip`, `add attribute`, `custom`, and named fixes when a rule has
     more than one.
   - `replace with` templates with holes (`$arg0`) and `$todo` markers.
   - Run `example fix … becomes` blocks in the runner.

6. **`require`** → ARCH002, and STYLE001–STYLE010
   - Report declarations that lack something: a modifier, an attribute, a
     name shape, a file name.
   - Add `at`, name tests (`prefix`, `suffix`, `case`, `word`), `file`, and
     the `{expected}` placeholder.
