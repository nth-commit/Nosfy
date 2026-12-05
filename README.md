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
| [samples/Architecture.rules](samples/Architecture.rules), [samples/Style.rules](samples/Style.rules) | Aspirational rule sets that use the whole language; they drive the roadmap |
| [samples/Minimal](samples/Minimal) | A rule set the compiler supports today, and a console app that consumes it |
| [src/Rules.Compiler](src/Rules.Compiler) | Source generator: lexer, parser, binder, emitter |
| [src/Rules.Engine](src/Rules.Engine) | Runtime base class and symbol matching, compiled into each rule set |
| [src/Rules.ExampleRunner](src/Rules.ExampleRunner) | Runs a rules file's examples against the built analyzer |
| [src/Rules.ParserGenerator](src/Rules.ParserGenerator) | Source generator that writes a recovering LL(2) parser from an EBNF grammar; the tests use it on `grammar/rules.ebnf` |
| [build/Rules.targets](build/Rules.targets) | MSBuild import that turns a class library into a rule set |
| [tests/Rules.Compiler.Tests](tests/Rules.Compiler.Tests) | Parser, generator, error and robustness tests, plus a grammar checker that keeps the parser and every `.rules` file in line with the EBNF |
| [tests/Rules.Compiler.Tests/Features](tests/Rules.Compiler.Tests/Features) | End-to-end snapshot cases, one folder per DSL feature; a case's `.cs` file is its rules project's code |
| [benchmarks/Rules.Benchmarks](benchmarks/Rules.Benchmarks) | BenchmarkDotNet benchmarks: the compiler's stages, the incremental generator, and the generated analyzers over C# corpora |

## Architecture

```text
 .rules file ──► Lexer ──► Parser ──► Binder ──► Emitter ──► <Namespace>.<File>.g.cs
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
The header gives the analyzer's namespace and the file name gives its class, so
`Minimal.rules` with `namespace Contoso` compiles to `Contoso.Minimal` in
`Contoso.Minimal.g.cs`. The header is optional. A file without one takes the
project's `RootNamespace`, which `build/Rules.targets` passes to the generator
and the example runner.

- `Lexer` turns indentation into `INDENT`/`DEDENT`/`NEWLINE` tokens and reads
  fenced code blocks. Its token kinds, keywords and punctuation are the ones
  `RulesGrammar` generates from the grammar.
- `Parser` runs `RulesGrammar`, the parser that `Rules.ParserGenerator`
  generates from [grammar/rules.ebnf](grammar/rules.ebnf) at build time. It
  recovers line by line, so a file reports every syntax error at once, one
  per broken line (RULES001). The syntax tree is the typed views the
  generator writes, from the file down to the lines of conditions. A line
  the parser stopped in keeps what it read, with an Error node where it
  stopped. `RulesGrammar.cs` words the errors: what each place in the grammar
  expects (`ExpectedLabel`), the token found (`FoundLabel`), and the errors
  the grammar's words say less about (`Reword`), as for a lone wildcard, a
  broken line in a rule or fix, and `using` after an item.
- `Binder` checks the semantics and lowers the syntax tree to `BoundModel`,
  which holds only what the emitter can generate. It reads lines in the order
  they stand and reports a line out of the grammar's order as a syntax error
  (RULES001): a rule's, case's or fix's line, a selector's condition after
  its examples, and a header after the first line. It also reports a rule or
  case without an effect, a rule with one case, a selector without
  conditions, and `at` on an effect. The parser keeps a rule's, case's or
  fix's line out of order as a Misplaced node without reporting it
  (`ReportMisplaced` in `RulesGrammar.cs`). Anything the grammar allows but
  the compiler can't generate yet is reported as RULES002 at that construct.
  Semantic errors are RULES003. RULES005 warns of a `custom` in a `forbid` of
  references with nothing beside it that names a type or member.
- `Emitter` writes one sealed analyzer class with a `DiagnosticDescriptor` per
  rule and a field per selector, and passes the rules' effects to the engine as
  data. Rules and selectors share each selector's field. When a rule has a
  fix, it also writes a `CodeFixProvider`, nested in the analyzer class.

Errors in a rules file are reported at their place in that file, so they show
up in the IDE and the build like C# errors. The generator emits nothing for a
file with errors.

**Engine** (`netstandard2.0`). `Rules.targets` compiles its source into the rule
set assembly, so the analyzer ships as one DLL. `RuleSetAnalyzer` registers
only the Roslyn callbacks its rules need. `SymbolPredicate` and
`SymbolResolver` resolve the names a rule mentions once per compilation, then
test each symbol against them. `SymbolKeywords` defines the symbol kinds and
modifiers. The analyzer reports each reference where it is written: each
name, and each use that C# makes without one, such as the type `var` infers, a
user-defined operator, an indexer, or the enumerator behind `foreach`. The
grammar's Occurrences notes list them. For `in`, the analyzer finds the
declaration each reference is written in, and tests it and the declarations
around it. A rule that flags an
attribute reports each matching attribute in source, and tests the
declaration it is attached to. The binder lowers `restrict X to P` to a
`forbid`, so the engine has no separate effect for it.

**Example runner** (`net10.0`). After the rule set builds, `Rules.targets` runs
it over every `.rules` file in the project. It checks each file in three
stages, and each stage runs only when the one before it passed:

1. The preludes compile against the reference assemblies of the file's
   `target` (from the Basic.Reference.Assemblies packages).
2. Every `using`, and every name a selector or rule mentions, resolves in that
   compilation (RULES011). The runner resolves names with the engine's own
   `SymbolResolver`, so it matches what the analyzer will do.
3. Each `example` raises its rule at exactly the `[| |]` spans. Each
   `nonexample` doesn't raise it at all (RULES010). An example inside a
   `fix` raises the rule as an example does. The fix, applied to each
   diagnostic in turn, gives the example's `becomes` block, which doesn't
   raise the rule. A selector's examples check which declarations it
   matches: exactly the marked ones. The runner
   gets the selector from the built analyzer, so it tests the generated code.

Problems print in MSBuild's error format at their exact place in the rules
file. That includes C# errors in preludes, examples and fix templates, which
keep their own `CS` IDs. Set `RunRuleExamples=false` to skip the runner.

**Custom conditions**: `custom Name` calls a static method in the rules
project. The generated analyzer class is `partial`, so the method goes in a
`partial class` of the same name, such as `Contoso.Minimal` in
[samples/Minimal/Rules/BlockingCalls.cs](samples/Minimal/Rules/BlockingCalls.cs).
The generator reads the project's code to check each `custom` and to choose
how to call it. Give a `forbid` of references the names of what it
forbids beside its `custom`, as in `forbid System.Threading.Tasks.Task<>.Result`
with `custom InAsyncCode` on the next line, in either order. The analyzer
then binds only names that can refer to those members, and calls the method
after the other conditions hold. A `custom` with no name beside it makes the
analyzer bind every name in the code, and warns (RULES005). A fix's `custom Name` calls
`static Task<Document> Name(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)`
in the same class, and returns the changed document.

**Consuming a rule set**: reference the rule set project with
`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`. Each rule is a
normal diagnostic ID, so `.editorconfig` can change its severity.

## Scope

The language describes the symbol graph:

- what a declaration is: its kind, modifiers, name, attributes and signature
- what it derives from, implements or returns
- which declarations contain it
- which symbol a reference points at, and which declaration the reference
  is written in

Roslyn's symbol model has about fifteen kinds of symbol and changes little
between C# versions, so the language can cover all of it. The language does
not describe statements, expressions, control flow or data flow. Rules that
need those use `custom`, which calls C# in the rules project. A rule that uses
`custom` still has its examples, its generated analyzer and its fixes.

A feature belongs in the language when all three hold:

1. It talks about symbols, references or declaration shape.
2. [grammar/rules.ebnf](grammar/rules.ebnf) can define it without naming a
   syntax node kind.
3. More than one rule in the samples uses it.

Fixes have a stricter bar, because each fix action is code the compiler
generates and has to get right in every case. A fix action joins the
language when it undoes an effect in one obvious way, such as removing a
forbidden attribute, and more than one rule needs it. Any other change is a
`custom` fix in C#, which the examples inside it check like any other
fix. Each fix action is one verb: `add`, `remove` and `substitute`, plus
`todo` and `custom`. `remove statement`, `todo` and `fix manual` are in the
grammar, and each stays unbuilt until a case is made for it.

The samples have two constructs at the edge. `modifier X` tests the keyword as
written; it is the one condition that reads syntax, and a bare modifier may
replace it. `remove statement` is the one fix action that needs to know what a
statement is.

## Compared with other tools

| | This library | ArchUnit / ArchUnitNET | NetArchTest | Semgrep |
|---|---|---|---|---|
| Languages | C# | Java; ArchUnitNET for .NET | .NET | Many, including C# |
| Reads | Source, through a Roslyn compilation | Compiled bytecode or assemblies | Compiled assemblies | Source, as a generic syntax tree |
| Rules | A DSL file, compiled into an analyzer | Fluent code in a unit test | Fluent code in a unit test | YAML with code patterns |
| Runs | In the compiler: live in the IDE and on every build | With the tests | With the tests | CLI, CI or editor extension |
| Reports | IDE squiggles and build errors at the exact reference | A failing test | A failing test | Findings |
| Fixes | Code fixes in the light bulb (step 6) | None | None | `fix:` templates |
| Rule tests | Examples in the rule, run on every build | Unit tests | Unit tests | Annotated test files |
| Level | Symbols and references | Types, members, dependencies, layers | Types and dependencies | Expressions, statements, taint |

**ArchUnit and NetArchTest** express the same kind of rule: layering,
inheritance, naming and dependencies. They read compiled code, which loses
source detail. Inlined constants, `nameof`, `partial` and file names are gone,
and a dependency is known per method. A violation fails a test and names a
type. This library reports the violation as the code is typed, at the
reference, and can offer a fix. ArchUnit also checks the whole graph (cycles
between slices, layer declarations) and can freeze existing violations as a
baseline. An analyzer looks at one symbol or reference at a time, so this
library has neither.

**Semgrep** matches code shapes, such as `$X.Result` inside an async method.
That level is outside this library's scope and belongs to `custom`. Semgrep's
model is shared across languages, so it resolves less of C# than Roslyn does:
overloads, overrides, `using` aliases, and inheritance through referenced
assemblies. It runs outside the compiler, so it produces no build errors,
`#pragma` suppressions or `.editorconfig` severities. It covers many languages
and has a large shared rule registry.

**Hand-written Roslyn analyzers** can express anything. This library generates
their descriptors, callback registration, symbol matching and fix plumbing,
and adds examples that run on every build.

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
symbols each selector matched in its examples, and the example counts. Every feature folder has a `Valid.rules` that passes, plus a
case for each way the feature can fail. `Unsupported/` records the RULES002
errors for features that aren't built yet.

When an outcome changes, Verify writes `X.received.txt` and opens a diff tool
to accept it. To accept every change at once:

```bash
UPDATE_SNAPSHOTS=1 dotnet test
```

The tests also hold the parser to the grammar. `GrammarChecker` interprets the
syntactic productions of [grammar/rules.ebnf](grammar/rules.ebnf) directly.
`ParserConformanceTests` runs it and `Parser` over every `.rules` file in the
repository. Both must accept the same files, and reject each invalid file on
the same line. The lexer's keywords and punctuation must be exactly the words
and symbols the grammar quotes. `LookaheadTests` checks that the `Lookahead`
that `RulesGrammar` sets decides every choice in the grammar. A snapshot lists
the choices that need a second token. `RobustnessTests` compiles thousands of
broken copies of the samples: truncated, with a line removed, duplicated or
re-indented, and with a token removed or replaced. Each copy must end in
diagnostics that point into the file, never in an exception. A copy that still
compiles must produce C# that parses.

`Rules.ParserGenerator` is a source generator of its own, packaged apart from
the compiler: `dotnet pack src/Rules.ParserGenerator`. It writes a predictive
parser, a typed syntax tree, and line-by-line error recovery from any W3C EBNF
grammar. `[GeneratedLexer]` writes only the token types, for a hand-written
parser. A comment such as `/*: "a condition" */` in the grammar names what a
syntax error expects. Its [README](src/Rules.ParserGenerator/README.md)
describes the attributes, the grammar notation, the typed tree, recovery and
its build errors. `ParserGeneratorTests` runs it
on small grammars of their own.

```bash
dotnet build samples/Minimal/Consumer
```

The consumer breaks every Minimal rule on purpose, so its build shows MIN001,
MIN002 and MIN003.

```bash
dotnet run -c Release --project benchmarks/Rules.Benchmarks -- --filter '*'
```

runs the benchmarks. [benchmarks/Rules.Benchmarks/README.md](benchmarks/Rules.Benchmarks/README.md)
lists them.

## Roadmap

The compiler supports the subset that `samples/Minimal/Rules/Minimal.rules`
uses:

- the optional `namespace` header, which defaults to the project's
  `RootNamespace`, with the file name as the analyzer's class name
- `rule`, `severity`, `message`, `category`, `because`, `help`
- `using` imports and aliases, `prelude` (named and unnamed), and
  `target`
- `selector`, with its examples
- `forbid` and `restrict … to`, with symbol names (`System.Console`,
  `is DateTime` under `using System`, `Contoso.Orders` for a namespace) and
  wildcard patterns (`Contoso.**.Infrastructure`), combined with `or`, `and`,
  `not`, `either` and `neither`
- `attribute`, as an occurrence (`forbid attribute Audit`) and as a test of a
  declaration
- `require`, which reports declarations that lack an attribute, a modifier,
  a name shape or a file name
- `modifier`, as an occurrence (`forbid modifier partial`) and as a test of
  the keywords a declaration writes
- name tests (`prefix`, `suffix`, `case`, `word`), as an occurrence
  (`require prefix "I" case pascal`) and as a test of a symbol's name, and
  the `{expected}` placeholder
- `file`, as an occurrence (`require file "{name}.cs"`) and as a test of
  the documents a symbol is declared in
- symbol kinds (`class`, `local function`, ...), bare modifiers (`static`,
  `protected internal`, ...), `nested` and `any`
- `derives`, `implements` and `returns`
- `in`, on an effect and in a selector
- references without a name in source: `var`, constructors, operators,
  indexers, `foreach`, `await`, deconstruction, collection initializers and
  query clauses
- `custom`, calling a static method in the rules project, on a symbol or on
  a reference
- `fix`: fixes derived from the effect, `substitute` templates with `$todo`
  markers, `add attribute`, and `custom` fixes in C#, one or several actions
  to a fix, each fix with examples inside it that end in a `becomes` block. A derived fix adds or
  removes an attribute or modifier, renames across the solution to
  `{expected}` or without a forbidden prefix or suffix, or renames the
  document
- `case`, for several checks under one ID, and `parameters (…)` and
  `parameters contains (…)` for picking overloads
- `example` and `nonexample`

The goal is to compile [samples/Architecture.rules](samples/Architecture.rules)
and [samples/Style.rules](samples/Style.rules) and pass all their examples.
`SampleExampleTests` already checks that every code block in those samples
compiles. `SampleRuleTests` cuts the supported selectors and rules out of the
samples and checks that they pass their examples. It leaves out the fixes the
compiler doesn't support yet, with the examples inside them. Each step below
lands a slice of the language and turns on rules in the samples.

1. **File-level declarations** (done)
   - `prelude`, `using` and `target`, with prelude C# errors and
     unresolved names reported in the rules file.

2. **Selectors and `in`** → ARCH001 (done)
   - Selectors, shared by the generated code, with their examples checked by
     the runner.
   - `derives`, `implements` and `returns`, including open generics such as
     `IRequestHandler<,>`.
   - Symbol kinds, bare modifiers, `nested` and `any`.
   - `in`, on an effect and in a selector.

3. **`restrict … to`, wildcard patterns and attributes** → ARCH004, and
   detection for ARCH003 (done)
   - `*` and `**` patterns over fully qualified names
     (`Contoso.**.Infrastructure`, `**.Main`).
   - `restrict X to P`, including the rule that a usage is allowed when the
     code using it also matches X.
   - `attribute` as something a rule can flag, and as a test of a
     declaration.
   - References without a name in source: the types that `var`, `new()`,
     `new[]` and generic method calls infer, constructors, user-defined
     operators and conversions, indexers, `foreach`, `await`, deconstruction,
     collection initializers and query clauses.

4. **`custom` conditions** → the boundary described under Scope (done)
   - `custom Name` calls a static method on the generated analyzer's class,
     which is `partial` so the rules project can add to it. Four
     signatures: `static bool Name(ISymbol symbol)`,
     `static bool Name(Reference reference)`, and a
     `static Func<…, bool> Name(Compilation compilation)` for either, for
     setup that runs once per compilation, such as looking up a type.
   - A `Reference` has the referenced symbol, its syntax, operation, semantic
     model and site, for rules below the symbol level, such as `Task.Result`
     inside an async method (MIN004 in the Minimal sample).
   - The rules compiler checks each `custom` against the rules project's code
     and reports a missing method, a signature it can't call, and a
     `Reference` where only a symbol is tested.
   - Custom methods compile into the analyzer, so examples run against them
     like any other condition.

5. **`case` and `parameters`** → detection for ARCH005 (done)
   - Several checks under one ID. The first matching case reports, with that
     case's message. Each case has a descriptor of its own with the rule's ID.
     A tag on the descriptor names the case.
   - A rule's cases all flag references or all flag attributes.
   - A case's examples are checked against that case's diagnostics only.
   - `parameters (…)` matches overloads by their parameter types, exactly and
     in order. `parameters contains (…)` needs each type among the
     parameters. Both hold for methods and indexers. A parameter matches its
     type as used or as declared. A generic type definition such as
     `IEnumerable<>` matches each construction. An extension method's
     receiver counts as its first parameter.

6. **Fixes** → ARCH003's "Remove [ApiController]" fix, and MIN004's fix in
   the Minimal sample (done)
   - A `CodeFixProvider` nested in each analyzer class, in the rule set's
     assembly. The analyzer never touches it, so the compiler loads the
     analyzer without the Workspaces assembly. Fix-all uses Roslyn's batch
     fixer.
   - The fix derived from `forbid attribute A`, and `restrict attribute A`,
     removes the attribute.
   - `custom Name` fix actions call a static method on the analyzer's partial
     class: `static Task<Document> Name(Document document, Diagnostic
     diagnostic, CancellationToken cancellationToken)`.
   - A fix holds its own examples, each with a `becomes` block. A case's
     fixes apply to that case's diagnostics only. Titles take the message
     placeholders.
   - The runner applies a fix to its examples' first-block diagnostics, one
     at a time, and compares the result with the `becomes` block. Then it
     checks that the `becomes` block doesn't raise the rule.
   - A fix's example may refer to one of the rule's or case's examples by
     its place, as in `example 2`, in place of repeating its code. The count
     takes `example`s only, from 1. The referenced example is checked once;
     when it fails, the fix's example isn't run.
   - Not built yet, each waiting for a case that it belongs in the language:
     `remove statement`, `todo` and `fix manual`. Step 7 built
     the fixes derived from `require` and one code action per alternative.
     Step 8 built `substitute` with `$todo` and `{name}`, renames by
     `substitute`, `add attribute`, `remove attribute`, the modifier actions,
     and fixes with several actions.

7. **`require`** → ARCH002, and STYLE001–STYLE010 with their fixes (done)
   - Report declarations that lack something: a modifier, an attribute, a
     name shape, a file name. `forbid` takes the same occurrences.
   - Add name tests (`prefix`, `suffix`, `case`, `word`), `file`, and the
     `{expected}` placeholder.
   - Drop `at`. On an attribute, modifier, name or file, the effect's other
     conditions already test the declaration it is on, so `at` added nothing
     there. Its other meaning, a reference attached to a declaration but not
     inside it, had no rule that needed it.
   - A `require` names its declarations with at least one condition besides
     the occurrence, such as a kind, a selector or `in`.
   - The analyzer tests only declarations that can carry the occurrence: a
     modifier where C# allows it and doesn't imply it, an attribute where
     its `AttributeUsage` allows it, a name the code chooses (not a
     constructor, operator, explicit implementation or override), and a file
     for top-level types.
   - The compiler reports a rule whose declarations can't carry its
     occurrence, as in `require modifier sealed` on namespaces, when it can
     tell their kinds from kind keywords, `derives`, `implements` and
     selectors.
   - Fixes derived from `require` and from `forbid` of these occurrences:
     add a modifier in the usual order (an access keyword replaces the
     declaration's own), remove a modifier, add an attribute in brackets of
     its own, rename to `{expected}`, rename without a forbidden prefix or
     suffix, and rename the document.
   - A rename uses solution-wide rename. A test with several alternatives,
     as in `prefix ("Is" or "Has")`, gives one code action per alternative,
     and an example applies the first. Fix-all leaves renames out.
   - The document rename is offered only when the document declares no
     other top-level type. Its example says the new path with `becomes in`,
     and the runner checks the fixed document's path against it.

8. **Fix actions** → ARCH005's fixes, and ARCH003's "Make {symbol} a
   controller" (done)
   - Both samples now compile in full and pass all their examples.
   - `substitute T`, which was `replace with T`. It replaces the
     flagged reference: a call with its arguments, a member access with its
     receiver, a type name with what qualifies it. Names written in full get
     a using directive and their short form.
   - Templates use braces for placeholders, as messages do: `{name}`, the
     flagged symbol's simple name, and `{{` and `}}` for braces of their own.
     A `$todo`'s note may also name `{target}` and `{site}`. `$` is C# unless
     it starts `$todo(`.
   - On a rule that flags declarations by what they lack or by their names,
     `substitute "{name}Async"` renames the declaration across the solution.
     It replaces `rename to`. Fix-all leaves renames out.
   - `$todo("note")` writes a `/* TODO(<RuleId>): note */` comment, and
     `$todo("note", code)` writes one before the code. A `becomes` block may
     have the compile errors that unwritten code causes: errors in a
     marker's code, and a call's complaints about its arguments when a
     marker is among them. A misspelled name in a template still fails.
   - ARCH005's fixes write a `$todo` where the arguments go.
   - A `TODO(<RuleId>): note` comment raises its rule, with the message
     "Left to finish: note", until someone deletes it. It has the rule's ID
     and severity, and no fix is offered on it. A `becomes` block's markers
     don't count as raising the rule. A code action that leaves markers
     warns "Leaves N TODO markers to finish" in its preview and puts the
     caret on the code after the first.
   - `add attribute "T"` adds the attributes the template writes, one or
     several separated by commas, in brackets of their own: on the flagged declaration, or for a rule that flags
     references, on the member around the reference (`on site`) or its type
     (`on site type`). The template may write those brackets itself, around
     all of it.
   - `remove attribute A`, `add M` and `remove M` change the flagged
     declaration, or the member or type around a flagged reference, as `add
     attribute` does. An access keyword replaces the declaration's own.
   - A fix's actions apply in order, as one code action. ARCH003's fix adds
     `[Route]` and then calls `custom AddControllerBase`, C# in
     samples/Architecture.cs.
