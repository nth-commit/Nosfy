# Nosfy on MiniDsl 1.0.0-beta.12.gc8c436f611: port report

Branch `claude/minidsl-beta12-port` in the Nosfy worktree `nosfy-rule-generation-issues-9de5c6` (AnalyzerPrototype). Not pushed.

The port was done on beta.12.gc8c436f611, then moved to `1.0.0-beta.13.brackets.g` (beta.12 plus the `Brackets` option). Nosfy needed no code change for the move, and every result below holds on both. See [Brackets](#brackets-beta13bracketsg) for the new option.

## Starting point

The brief assumed Nosfy still used its own `Nosfy.ParserGenerator`. It doesn't: commit fc468c8 ("Port Nosfy to MiniDsl") already moved it to MiniDsl `1.0.0-beta.4` from nuget.org, as one class (`NosfyGrammar`) with `[GeneratedCompiler("nosfy.ebnf", Terminals, Binds, Context, Input, Sections)]` and a hand-written `Lex`. This port is therefore beta.4 → beta.12: the three-class split, `MiniDsl.Runtime`, and `BindingUnits`.

## Result

- Every project in `Nosfy.slnx` builds against MiniDsl, MiniDsl.Runtime and MiniDsl.LanguageServer from `~/.nuget/minidsl-local`, on beta.12 and on beta.13.brackets.g, including the Minimal sample, which loads Nosfy.Compiler as an analyzer, and the benchmarks.
- Nosfy.Compiler.Tests: 583 of 583 pass. The one change needed was new generated-code snapshots (three files now: `NosfyLexer.Tokens`, `NosfyGrammar.Parser`, `NosfyCompiler.Compiler`).
- Nosfy.LanguageServer.Tests: 10 of 10 pass. A scratch run of `NosfyLanguage.Create(...).Analyze` gave binding units, problems and a selector reference read through the `BindingUnit` union.
- `dotnet pack src/Nosfy` puts `MiniDsl.Runtime.dll` beside `Nosfy.Compiler.dll` in `analyzers/dotnet/cs`, and the four package consumers (Default, Plain, Central, OwnWorkspaces) build with the examples run.
- Nosfy.Playground still takes `MiniDsl.Playground` 1.0.0-beta.4 from nuget.org, since the local feed has no playground. It builds with LanguageServer beta.12, and the beta.4 playground uses none of the renamed members (`Sections`, `SectionsOf`). It was not run in a browser.

## Layout of the port

- `NosfyLexer` (`[GeneratedLexer("nosfy.ebnf", Terminals = …)]`) declares `Lex`, which runs Nosfy's hand-written `Lexer` and copies its errors into `Problems`.
- `NosfyGrammar` (`[GeneratedParser(typeof(NosfyLexer))]`) keeps all the parser hooks unchanged: `FoundLabel`, `ExpectedLabel`, `Reword`, `ReportMisplaced` and the partial views.
- `NosfyCompiler` (`[GeneratedCompiler(typeof(NosfyGrammar), Binds, Context, Input, BindingUnits = { "File", "Selector", "Rule" })]`) holds `Prepare` and `Process`. `Binding/Binder.cs` was deleted.

## What ported cleanly

- The parser hooks: none of `FoundLabel`, `ExpectedLabel`, `Reword`, `ReportMisplaced`, `Expectation`, `Kind`, `Position`, `Node`, `Leaf`, `Diagnostic` or the typed views changed for Nosfy. About 2,000 uses of `NosfyGrammar.*` compiled unchanged.
- Parse results: all 583 compiler tests pass, including the parser conformance tests over every `.nosfy` file and the error-wording tests. No observable change in what the parser accepts or reports.
- `BindingUnit` as a union: `Process` became an exhaustive switch over `FileSyntax`, `SelectorSyntax` and `RuleSyntax`. The `_ => Bound<BoundItem>.Absent` fallback was removed.
- `Prepare(root, input)` and `Binding.Context` worked unchanged.
- The language server: one line changed, `GeneratedLanguage.Create(typeof(NosfyGrammar), …)` → `typeof(NosfyCompiler)`.
- The hand-written-`Lex` hook: declaring `public static partial IReadOnlyList<Token> Lex(string, Problems)` in the lexer class is enough for the generator to skip writing it.

## Gaps and bugs, with suggested MiniDsl changes

### 1. `Span` moved to MiniDsl.Runtime and no longer converts to Roslyn's `TextSpan`

- Hit: 127 compile errors in Nosfy.Compiler, 15 in Nosfy.ExampleRunner and 2 in the tests. In beta.4, `Span` was a nested `partial struct`, and `NosfyGrammar.cs` added implicit conversions to and from `Microsoft.CodeAnalysis.Text.TextSpan`. `MiniDsl.Span` is a closed type in another assembly. C# extension members can't declare conversion operators, so Nosfy can't restore the implicit conversions.
- Workaround: `Language/Spans.cs` with `ToTextSpan()` and `ToSpan()` extension methods, `TextSpan` overloads of the four `BoundProblems` helpers, and about 50 call sites with an explicit conversion.
- Suggestion: tell porters about this in the README's migration notes. Alternatively, give `MiniDsl.Span` a constructor from and a deconstruction to `(int Start, int Length)`, so a host type converts in one expression. MiniDsl.Runtime can't depend on Roslyn, so the conversion can't be built in.

### 2. Generated code now needs `MiniDsl.Runtime.dll` at run time, and a Roslyn-generator host has to ship it

- Hit: Nosfy.Compiler is itself a source generator. With beta.12 the Minimal sample's build failed with `NOSFY004 … Could not load file or assembly 'MiniDsl.Runtime'`. Nosfy.ExampleRunner failed to compile with `CS0012` until Nosfy.Compiler referenced `MiniDsl.Runtime` itself, since `MiniDsl` is `PrivateAssets="all"`.
- Workaround: Nosfy.Compiler references `MiniDsl.Runtime` (with `GeneratePathProperty`) and adds its DLL to `TargetPathWithTargetPlatformMoniker` through `GetTargetPathDependsOn`. A project that references the compiler as an analyzer then loads the runtime beside it, and `dotnet pack src/Nosfy` carries it in `analyzers/dotnet/cs`.
- Suggestions:
  - The package README still says "The generated code needs only the base class library", and its Use section still shows the beta.4 single-class API (`Calc.Parse(tokens)`, "The lexer is yours"). Update both.
  - Add a README section on using MiniDsl inside an analyzer or generator, with the MSBuild snippet above.
  - Or offer an option to emit the runtime types as internal source into the project (as the generator already does for `IUnion`/`UnionAttribute`). That would keep an analyzer to one DLL, as beta.4 allowed.

### 3. When the generator can't write `Lex`, the reason sits in a doc comment and the build error is CS8795

- Hit: probing `nosfy.ebnf` with no `Lex` in the class gave `error CS8795: Partial method 'NosfyAsIs.Lex(string, Problems)' must have an implementation part`, pointing into the generated file. The reason is only in a `<remarks>`, and it names one cause: "the terminal Identifier's production refers to UnicodeLetter, which the grammar doesn't define". Newline, CodeLine and FenceIndent are also undefined, and they show up one at a time as each is fixed.
- Suggestion: report a PG diagnostic, an info or a warning, on the `[GeneratedLexer]` attribute, listing every reason. Then the C# error isn't the first thing a user sees.

### 4. A greedy regex for a terminal such as CodeBlock spans to the last fence in the file

- Hit: with `UnicodeLetter`, `Newline`, `CodeLine` and `FenceIndent` defined, the generated pattern for `CodeBlock ::= '```' ( 'csharp' | 'cs' )? Newline CodeLine* FenceIndent '```'` is `` ```(?:csharp|cs)?\n(?:[^\n]*\n)*[ ]*``` ``. `(?:[^\n]*\n)*` is greedy, so the first code block in `samples/Architecture.nosfy` runs to the file's last fence. That gave 10,973 characters against Nosfy's 1,072. 68 of the 120 repository files differ here. The grammar's intent is the first line that holds only a fence.
- Suggestion: support W3C EBNF's `A - B` (exception) in lexical productions, so a grammar can say `CodeLine ::= [^#xA]* #xA - ( [ ]* '```' [^#xA]* #xA )`. Or translate `X* Y` to a lazy `X*?` when Y follows. MiniDsl's EBNF reader has no `-` today.

### 5. Nosfy's grammar writes one backslash as `'\\'`; MiniDsl reads two, as W3C does

- Hit: `String ::= '"' ( [^"\\#xA] | Escape )* '"'` with `Escape ::= '\\' ( '"' | '\\' | 'n' | 't' )`. W3C EBNF literals have no escapes, so MiniDsl's regex wants two backslashes before `"`. Any string with an escape (`"$todo(\"Finish\"…"`, `"a\\b\"c"`) lexes as an Error token. MiniDsl is right here; this is a bug in Nosfy's grammar (it should be `'\'`).
- Suggestion: warn (PG) on a quoted literal that holds `\\` or `\"`, since most authors mean a C-style escape.

### 6. Layout tokens sit on the line break; Nosfy's sit at the next line's first token

- Hit: with values normalized, the generated Lex puts NEWLINE as the `"\n"` text at the line break (length 1), and INDENT and DEDENT as empty tokens at the break. Nosfy's are empty tokens at the start of the next line's first token. The order and kinds match on every layout case I tried: blank and whitespace-only lines, two dedents at once, dedents at the end of the file, CRLF, trailing spaces and tab indentation. But a parser error that finds "the end of the line" gets a different span, so Nosfy's span-checking tests would change if it switched lexers.
- Suggestion: none needed. Document the convention, or let the lexer attribute choose it.

### 7. Layout errors: spans and per-line deduplication differ from Nosfy's

- "The first line must not be indented": the generated Lex reports it at the line start over the indentation (offset 0). Nosfy reports it at the first token (offset 2).
- "This line's indentation matches no enclosing line": the generated Lex reports it at the line start (24). Nosfy reports it at the line's first token (26).
- A line indented with a space then a tab gets two errors from the generated Lex ("Indent with spaces, not tabs" and the misalignment). Nosfy reports one error per line and keeps the tab error.
- Nosfy also puts an Error token after a misaligned or tabbed line's NEWLINE, so the parser skips the line instead of reporting it again. I didn't check whether the generated Lex does the same through the parser.
- Suggestion: report at the line's first token, and keep one lexical error per line, as the compile does across stages.

### 8. No wording hook for unreadable text

- Hit: the generated Lex says `Can't read '~~'`. Nosfy says `Unexpected characters '~~'` (or `Unexpected character` for one). Nosfy also rewrites a C# `using … = …;` or `alias X = Y` line into a specific error from inside its lexer.
- Suggestion: a lexer hook such as `static partial string? UnreadableLabel(string text, int start)`, alongside `FoundLabel`, or route the message through the parser class's labels.

### 9. `Binding.Evaluating` and `Evaluated` give `Node`s, while `Read` and `IsEvaluating` take a `BindingUnit`

- Hit: Nosfy's selector loop check and its ordered selector list read `binding.Evaluating` and `binding.Evaluated` (nodes), and then call `Read`/`IsEvaluating`. They have to rebuild the view, `new NosfyGrammar.SelectorSyntax(node)`, at 6 sites. Nosfy's `FileFacts` also keys selectors by `Node`. The generated `Binding.Unit(Node)` that would convert is private.
- Suggestion: make `Evaluating` and `Evaluated` lists of `BindingUnit`, or make `Unit(Node)` public, perhaps as `BindingUnit.From(Node)`.

### 10. `GeneratedLanguage.Create(Type, …)` takes any type

- Hit: the old call `Create(typeof(NosfyGrammar), …)` still compiled after the split, and would throw `ArgumentException` at server start.
- Suggestion: have the generated compiler class expose something typed (a static `Language` descriptor, or a generic `Create<TCompiler>()` constrained through a generated marker interface). Then a wrong type fails the build.

## Where the generated Lex would have done the job with an option

From comparing token streams over all 120 `.nosfy` files in the repository and 17 targeted cases. A probe project in the scratchpad, `lexprobe`, ran the generated Lex on `nosfy.ebnf` with the four undefined helpers given simple definitions:

| Nosfy lexer feature | Generated Lex today | Option that would cover it |
|---|---|---|
| Indentation to INDENT/DEDENT/NEWLINE, tabs, first line, misaligned lines | Same token order on every layout case tried; error spans and dedup differ (7) | Report at the first token, one error per line |
| Parentheses turn layout off | Covered in beta.13.brackets.g by `Brackets = new[] { "()" }`: same tokens as Nosfy's depth code on every case tried | — |
| `//` and `/* */` comments | Error tokens; with values normalized, 77 of 120 files first differ at a `//` | Comment skipping (planned), from the grammar's `Comment` production |
| String decoding (`\"`, `\\`, `\n`, `\t`) | Token text keeps the quotes and escapes | A per-terminal value hook, e.g. `static partial string StringValue(string raw)` |
| Unterminated string, unterminated code block, bad escape | Error token at the opening quote or fence; no "Unterminated string" error, and the rest of the line lexes as other tokens | A hook for a terminal that doesn't match, or an "unterminated" rule for delimited terminals |
| Code block fencing, first closing fence | Greedy: spans to the file's last fence (4) | EBNF `-`, or lazy repetition |
| Code block content dedented by the closing fence's indentation | Raw text, fences included | The value hook above |
| Code block language (`csharp`, `cs`, anything else is an error) | ```` ```python ```` is an Error token | The value hook, if it can report |
| `@` dropped from an identifier | Kept in the text | The value hook |
| Keyword vs identifier | Same | — |
| UnicodeLetter, Newline, CodeLine, FenceIndent | Undefined in `nosfy.ebnf`; the generator stops at the first | Hand-written terminals (planned); or Nosfy defines them |
| Wording of unreadable characters, and the `using …=` / `alias X =` errors | "Can't read 'x'" | A wording hook (8) |

With the value hooks simulated in the probe, 28 of 120 files gave the same tokens (layout spans aside). With comments blanked as well, 43 of 120 did on beta.12 and 44 on beta.13.brackets.g, where `Brackets` fixed `Features/Layout/Valid.nosfy`. In the other 77, the first difference was a code block running to the last fence (68 files, gap 4), an escaped or unterminated string (gap 5), a ```` ```python ```` or unterminated code block, the parenthesized layout case, a misaligned-line error span (gap 7), or Nosfy's `alias`/`using` wording (gap 8).

## Brackets (beta.13.brackets.g)

`Brackets = new[] { "()" }` would have replaced Nosfy's depth code: the `depth` counter in `Lexer.Layout`, the `depth == 0` test before a line break counts, and the `(`/`)` updates after each token. It doesn't take effect yet because Nosfy writes its own `Lex`, so Nosfy's lexer still has the depth code, and `NosfyLexer` leaves the option out.

Checked with the probe lexer (generated `Lex` with `Brackets = new[] { "()" }`) against Nosfy's `Lexer`, comparing kinds, texts, spans of non-layout tokens and the lexical errors:

- A condition in parentheses over two lines, with the second line deeper: same.
- The closing parenthesis on a less-indented line of its own: same.
- Nested parentheses across three lines at uneven indentation: same.
- A stray `)` with none open, followed by a normal line: same. Neither lexer counts it or reports anything.
- An unclosed `(`: same. The rest of the file stays inside it, so the next rule's lines make no layout tokens in either lexer.
- A tab in the indentation inside parentheses: same. Neither reports it.
- `Features/Layout/Valid.nosfy`, the repository's case with a parenthesized condition across lines: same, where beta.12 gave an INDENT.

Nosfy has no other pairs. The grammar quotes `(` `)` and `<` `>` as punctuation, but Nosfy's layout only follows parentheses: a generic suffix such as `List<int,` with `string>` on the next line breaks the line in both lexers. `{` `}` appear only in the template text inside strings and code blocks, which the lexer never splits into tokens. Adding `"<>"` would change the language, and `<` and `>` have no other meaning in the grammar today, so it would be safe if Nosfy wants it.

PG017 reported `"{}"` (not punctuation in nosfy.ebnf) and `"(("` (not two different characters), with clear words. With `Brackets = new[] { "()" }` on `NosfyLexer`, PG018 warned: "Brackets does nothing, since the generator doesn't write Lex: NosfyLexer writes it". The option is left out of the commit to keep the build free of that warning.

Moving to the brackets build needed no Nosfy code change. The generated code changed only in `GeneratorVersion`, so the `NosfyLexer.Tokens` snapshot was accepted again. All 583 compiler tests and 10 language server tests pass.

Two small points about the brackets build:

- `GeneratorVersion` reads `1.0.0.0-beta.13.brackets`. The package version is `1.0.0-beta.13.brackets.g`, and beta.12 wrote `1.0.0-beta.12+c8c436f611`. The version stamp seems to come from a different source in this local build.
- The packages carry a fixed version for uncommitted work. If they are rebuilt under the same version, restore takes the copy already in `~/.nuget/packages` and gives no warning. Clear `~/.nuget/packages/minidsl*/1.0.0-beta.13.brackets.g` after each rebuild, or give each build its own version.

## Effort

- About 2 hours of agent time, most of it reading and the lexer comparison. The port itself was about 40 minutes.
- Diff without the snapshots: 39 files, +380 −296. About half is mechanical span conversions (gap 1).
- Changes by kind:
  - 3 new files: `NosfyLexer.cs`, `NosfyCompiler.cs`, `Spans.cs`. `Binder.cs` was removed.
  - `NosfyGrammar.Bound`/`Problem`/`Stage` → MiniDsl's, and `NosfyGrammar.Compile`/`Binding` → `NosfyCompiler`, across 20 files, by script.
  - 6 `BindingUnit` wraps (gap 9).
  - The analyzer dependency MSBuild target (gap 2).
  - The nuget feed and central versions (`MiniDslVersion`), the snapshot test's inputs, and `LookaheadTests` reading `GeneratedParserAttribute`.
  - `docs/architecture.md`.
- CI on this branch would fail restore: the local feed is `%HOME%/.nuget/minidsl-local`.

## No runtime (beta.14.noruntime.g)

Nosfy moved to `1.0.0-beta.14.noruntime.g`. The solution builds with no errors. All 583 compiler tests and 10 language server tests pass.

What worked:

- Gap 1: `Span` is a partial struct in `NosfyLexer` again. The two `TextSpan` conversions sit in `NosfyLexer.cs`, and `Spans.cs` and its `.ToTextSpan()` calls are gone. `Lexer.cs`, `BoundProblems.cs` and the sample tests are back to their code from before the port.
- Gap 2: no runtime package. `Directory.Packages.props` lost the `MiniDsl.Runtime` line. `Nosfy.Compiler.csproj` and `Nosfy.csproj` lost the reference and the analyzer-output target, so both match main. The Minimal sample's compile passes only `Nosfy.Compiler.dll` as an analyzer. The packed Nosfy carries only `analyzers/dotnet/cs/Nosfy.Compiler.dll`, and all four package-consumer projects build.
- Gap 3: PG019 lists every reason the generator can't write `Lex`. In the probe it named all four undefined helpers in one message. CS8795 still follows it.
- Gap 4: the EBNF exception lets a code line exclude a closing fence (`CodeLine ::= [^#xA]* #xA - ( [ ]* '```' [^#xA]* #xA )`). In the probe no file differs by a greedy code block now; 68 did before.
- Gap 5: PG020 reports a literal with `\\`. It found `nosfy.ebnf`'s two-backslash escape, which is now `'\'`.
- Gap 7: misaligned-indent and first-line-indent errors now sit at the line's first token, as Nosfy's do.
- Gap 8: the `WordUnreadable` hook gives Nosfy's "Unexpected character(s)" wording.
- Gap 9: `Binding.Evaluating` and `Evaluated` give `BindingUnit`s. `SelectorBinder` reads `unit.Node` and passes the unit to `Read` with no wrap.
- The language server probe runs on beta.14 with no MiniDsl assembly but `MiniDsl.LanguageServer.dll`.

What broke, and what Nosfy changed:

- `Bound<T>` lives in `NosfyCompiler`, and a `global using` alias can't name an open generic (CS0307). `GlobalUsings.cs` uses `global using static Nosfy.Compiler.Language.NosfyCompiler;` for `Bound` and `Bound<T>`, beside aliases for `Span`, `Problem`, `Stage`, `Token` and `TokenKind`.
- The generator adds two hint names, `MiniDslAttributes.g.cs` and `Microsoft.CodeAnalysis.EmbeddedAttribute.cs`. The snapshot test filters them out. Its compilation now takes `NosfyLexer.cs` and `NosfyCompiler.cs` as sources and references only `TextSpan`'s assembly.
- `NosfyGrammar.Keywords`, `Punctuation` and `IsKeyword` moved to `NosfyLexer`.
- Diff without the snapshots: 30 files, +90 −147. About 30 minutes, most of it the probe.

New gaps:

- PG020 sits on the `[GeneratedLexer]` attribute (`NosfyLexer.cs(14,33)`). The grammar line with the literal would let an editor go to it.
- The tab error moved with gap 7. Nosfy reports "Indent with spaces, not tabs" over the indentation, from the line's start, while it reports the misaligned and first-line errors at the first token. The generated lexer now puts all three at the first token, so the tab cases that matched on beta.13 differ (for example 11 in Nosfy, 12 generated). A per-error choice, or the tab error at its tab, would match both.
- `WordUnreadable` can change the message but not the span. Nosfy reports a bad `using` or `alias` line at its keyword, with a message about the line. The hook gets the text, so it could find the keyword with its own scan, but it can't move the error there.

Generated `Lex` probe on beta.14, with `Brackets = new[] { "()" }`, the `-` code line and the `WordUnreadable` hook:

| | beta.12 | beta.13 | beta.14 |
|---|---|---|---|
| Repository `.nosfy` files that lex the same | | | 35 of 120 |
| Same, with comments blanked in both | 43 | 44 | 113 of 120 |
| Targeted cases | | | 21 of 24 |

The remaining differences are comments (81 files first differ at `//`), the `using`/`alias` span, a code block's language tag, an unterminated code block or string, a bad escape, and the tab spans. Comments, value decoding and unterminated delimiters were gaps before this build and still are. With comments as trivia, the tab error at the line start, and a span-moving hook, the generated `Lex` would match every repository file but the code-block and string edge cases.
