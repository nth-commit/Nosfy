# Nosfy design principles

This document is for whoever extends the Nosfy rule language. It states the principles the language follows, the reasoning and prior art behind each, the tests a new feature must pass, and the trade-offs the language accepts on purpose. [spec.md](spec.md) defines the language. This document explains why it has that shape.

When two designs both work, these principles decide between them. When a proposal breaks one, the proposal should say which one and why the break is worth it.

## 1. What the language is for

A Nosfy rule is read far more often than it is written. Its readers are the reviewer of the rule, the developer whose code it flags, and the next author who copies it. Most of them know C# well and Nosfy barely. The language is built so that such a reader guesses a rule's meaning right from its text alone, without a comment beside it.

Three facts follow from that:

- The text must say what is flagged and where. A reader shouldn't need to know a hidden default, the kind of a selector, or the position of a line to work out what a rule reports.
- Spellings come from what the reader already knows: C# source, Roslyn's terms, and `.editorconfig` naming rules.
- Rules carry examples that the build checks. An example is the second statement of what a rule means, and the build fails when the two disagree.

## 2. Principles

### 2.1 The verb line names the occurrence

The word after `forbid` or `require` says what the rule flags: `reference`, `conversion`, or a declaration part (`[A]`, `modifier K`, a name facet, `file=`, `base`).

```text
forbid reference Contoso.Orders.OrderRepository
    inside class

forbid suffix="Repository"
    on class
```

The first rule flags uses of a type. The second flags class names. The two differ in their first word, so a reader sees the difference before reading anything else.

Reasoning: when the kind of occurrence follows from the operand, moving a test into a selector or out of it can change what a rule flags. A name test written inline would flag names, while the same test inside a selector would flag references to the named symbols. Naming the occurrence on the verb line makes a selector a pure abbreviation: replacing it with its body never changes the occurrence.

### 2.2 Clause words are the only subject switch

Every condition tests a subject. The subject changes in two ways only:

- A clause word (`on`, `inside`, `outside`, `via`, `where`) switches from the occurrence to something around it: the owning declaration, the surrounding declarations, the method the value is passed to, or the occurrence itself.
- A test that names a related symbol (`base`, `any`, `returns`, `declared in`, a type argument, a parameter) switches to that symbol for its own operand.

A selector holds symbol conditions only, and can't contain a clause word. So a selector body means the same in every position: it tests the subject of the place where it is used.

Reasoning: the reader should be able to point at the word that changed the subject. A rule where the same line tests the referenced symbol in one place and the surrounding code in another forces the reader to know the grammar's positions. A visible word removes that.

### 2.3 The text is a tree, one test per line

Each line holds one test. The lines under a line refine it. What "refine" means depends only on the parent: under a verb the children are clauses, under `either` they are alternatives, under `except` they are exclusions, and anywhere else they are ANDed in.

```text
require capitalization=camel_case
    on either
        parameter
        local
            not const
```

Three forms share a line because each reads as one item: a C# declaration header (`private static field`), an `or` chain of single tests, and the facets of one name test (`prefix="I" capitalization=pascal_case`).

Reasoning: when several tests share a line, a reader must know how they bind. `class not static` could mean "a class that isn't static", or "a class, and separately not static" in a position where the subjects differ. One test per line removes the question. Indentation also gives grouping without parentheses, so parentheses can keep one meaning (2.10). The language has no rule of the form "continue the clause of the line above": a line's meaning comes from its own text and its parent.

### 2.4 One word, one meaning

Each keyword means one thing in every position. `inside` tests where an occurrence is written. `declared in` tests where a symbol is declared. `case` names only a rule case. `file` names only documents. Placeholders follow the same rule: `{symbol}` is always the referenced symbol and `{declaration}` always the owning declaration.

Reasoning: a word with two meanings forces the reader to know which applies, and the cost appears exactly where text is copied between positions. A second word is cheaper than a meaning that depends on context.

### 2.5 Literals use `=`, conditions follow keywords

A test that compares against a literal is written `key=value`: `prefix="I"`, `capitalization=pascal_case`, `file="{name}.cs"`, `version="8.0.10"`. Alternatives of one literal are joined with `|`: `prefix="Is"|"Has"|"Can"`. A word that takes a condition is followed by the condition, with no `=`: `reference System.Console`, `returns bool`, `on interface`.

Reasoning: the two kinds of operand behave differently. A literal is compared as text and can have alternatives. A condition can be a selector, a glob or a block of lines. Giving them different shapes means a reader knows which one a key takes from the text. `|` binds inside one value, so `prefix="Is"|"Has"` needs no parentheses, while `or` stays a join between tests.

### 2.6 Exact by default

A type name means that type, everywhere: on a `reference` line, in `returns`, in a parameter list, in a type argument. Wider matches are spelled: `base X` for a strict base type, `any X` for X or a type derived from it, a glob for a set of names.

```text
forbid reference System.Exception
forbid reference any System.Exception
```

The first flags uses of `Exception` itself. The second also flags uses of `InvalidOperationException`.

Reasoning: a name that includes subtypes in some positions and not others makes one spelling mean two things. Exact is the reading a C# developer expects of a fully qualified name. A rule that needs more says so with one word, and its examples catch a missing `any` at build time.

### 2.7 No hidden behaviour

What the text says is what the rule does. There are no implicit allowances, no defaults that depend on a selector's content, and no references by position.

- An allowance is written. A layering rule that lets infrastructure use infrastructure says `outside Contoso.**.Composition or Infrastructure`.
- An example is reused by its description, never by its index.
- An unknown placeholder fails the build instead of printing as text.
- `where custom M` shows by its position that M tests the occurrence, and the compiler checks M's signature against that position.

Reasoning: a hidden rule is one the reader has to have been told. It also fails silently when the code it relied on changes: a positional reference points at another example after a reorder, and a typo in a placeholder ships in a message.

### 2.8 Prefer an existing spelling

When C#, Roslyn or `.editorconfig` already has a spelling for a concept, the language uses it, with the same meaning. Section 3 lists the sources.

Reasoning: a borrowed spelling arrives with its meaning already learned. A new spelling has to be learned, and a borrowed spelling with a changed meaning has to be unlearned. The second is worse than the first, so a borrowing must keep the source's meaning or be avoided.

### 2.9 Lowercase keywords, underscores, never hyphens

Keywords and keyword values are lowercase. A keyword of several words joins them with `_`: `type_parameter`, `local_function`, `pascal_case`, `first_word_upper`. No keyword contains a hyphen.

Reasoning: `.editorconfig` naming rules already spell the same kinds and capitalizations this way, so C# developers have seen them. Underscored words select with one double-click in every editor, and they can't be misread as subtraction.

### 2.10 Few symbols, each with one meaning

Each symbol has one job. Parentheses only ever hold a parameter list. Indentation groups. `|` joins literal alternatives. `=` gives a name its value: a key its literal, or a declared alias or selector its body. Brackets hold an attribute.

Reasoning: when parentheses both group conditions and hold parameters, `Name(A, B)` and `(A or B)` look alike and mean different things. Each symbol added to the language costs that symbol's other uses some clarity, so a new symbol has to have no other meaning in rule text.

### 2.11 The compiler catches misreadings it can detect

When a likely misreading has a recognizable shape, the compiler rejects it and names the correct form. `inside not X` holds almost everywhere, so it is an error that suggests `outside X`. `inside` or `outside` in a selector suggests `declared in`. `forbid System.Console` suggests `forbid reference System.Console`. A hyphenated keyword suggests the underscored one.

Reasoning: the grammar is kept small (2.10), so some text parses that no author means. A targeted error costs nothing at runtime and teaches the right form at the moment of the mistake.

### 2.12 Examples are part of the rule

Every rule, case, fix and selector can carry examples that the build runs. They are written in C#, with the expected diagnostic spans marked.

Reasoning: an example is the cheapest check that the text means what its author thinks. It also lets the language choose strict defaults (2.6): a rule that relied on a wider match fails its own example.

## 3. Prior art

| Choice | Source | Why |
| --- | --- | --- |
| `capitalization=pascal_case`, `camel_case`, `all_upper`, `all_lower`, `first_word_upper` | `.editorconfig` naming styles, `dotnet_naming_style.<name>.capitalization = pascal_case` | The same key and values, for the same C# names. A team that has an `.editorconfig` already knows them. |
| `prefix=`, `suffix=` | `.editorconfig` `required_prefix` and `required_suffix` | The same concept, shortened since the context is a name test. |
| `type_parameter`, `local_function`, `local`, `parameter`, `namespace` | `.editorconfig` `applicable_kinds` | The kind names C# tooling already uses, spelled with `_`. |
| `[Xunit.Fact]`, `public static class`, `private protected field` | C# source | A C# declaration header reads as the declaration it matches. Accessibility words combine as in C#. |
| `WriteLine(string)`, `Join(.., char, ..)` | C# XML-doc `cref` signatures, and C# list patterns for `..` | A member is named as a `cref` names it. `..` reads as "any run", as in `[.., x, ..]`. |
| `base X` | C#'s base list and `base` keyword; the C# specification calls base classes and base interfaces "base types" | One word for both, as the C# specification uses one term. |
| `any X` | C# `x is X` and `Type.IsAssignableTo`, both true for X and its subtypes | The inclusive match a C# developer already reasons with. |
| `alias Mvc = Microsoft.AspNetCore.Mvc` | C# `using Mvc = Microsoft.AspNetCore.Mvc;` | The same shape, without the C# keyword that would suggest importing a namespace. |
| `selector S = …` on one line, or a block | C# expression-bodied members | One line when the body fits, a block when it doesn't. |
| `reference`, `conversion` | Roslyn's terms, and the `Reference` type a `custom` method takes | The words Roslyn documentation and APIs use for the same things. |
| Indented lines refine the line above | YAML block nesting, Python's block-opening line | Indentation as structure is familiar, and it needs no closing token. |
| `key=value` facets on one item, `\|` between alternatives | HTML attributes on one element; TypeScript literal unions (`"a" \| "b"`) | Several attributes of one thing on one line, and alternatives of one value joined tightly. |
| `where` | LINQ and SQL | A filter on the item itself. |
| `except` | SQL `EXCEPT`, and English after a positive line | "These, except those." |
| `{name}`, `{{`, `}}` | C# interpolated and composite format strings | Placeholders and brace escapes as C# writes them. |
| `[\| \|]` spans in examples | Roslyn's analyzer test markup | The markup Roslyn analyzer tests already use. |

## 4. Tests a new feature must pass

A new keyword, test, clause or symbol should pass each of these. A proposal that fails one names it and says why.

1. **One word means one thing.** The new word has one meaning in every position it can appear. If it already exists, the new use has the meaning of the existing one. Check: list every position the word may appear, and write its meaning for each. If two meanings come out, pick a second word.
2. **The verb line names the occurrence.** The feature doesn't let a selector, an operand or a default decide what is flagged. Check: replace each selector in a rule that uses the feature with its body. The occurrence must stay the same.
3. **Clause words are the only subject switch.** If the feature changes what a condition tests, it is a clause word, or a test that names a related symbol for its own operand only. Check: for each line of a rule using it, say which subject the line tests. Each change of subject must sit on a visible word.
4. **Literals use `=`.** A test against literal text, a fixed set of values or a version is `key=value`, with `|` for alternatives. A test against a condition is a keyword followed by the condition.
5. **No hidden behaviour.** The feature adds no allowance, default or exception that the rule text doesn't show. Check: write a rule with the feature, cover the text that isn't on screen, and ask whether a reader would predict its output.
6. **Exact by default.** A name in the feature means that symbol exactly. A wider match uses `any`, `base` or a glob.
7. **One test per line.** The feature's test fits on one line on its own, or it takes a block under its line. It doesn't need to share a line with another test, unless it is part of a C# header, an `or` chain, or the facets of one name test.
8. **Underscores, not hyphens.** Any multi-word keyword or value is lowercase and joined with `_`.
9. **Prefer an existing C# spelling.** If C#, Roslyn or `.editorconfig` has a spelling for the concept, the feature uses it with its meaning. If the feature borrows a spelling, it doesn't change the meaning.
10. **No new meaning for a symbol.** The feature uses no symbol in a second role. Parentheses stay parameter lists.
11. **Misreadings are diagnosed.** For each likely misreading of the feature, the compiler gives an error that names the correct form. Check: write the three most likely wrong versions and make sure each is rejected or means what a reader would expect.
12. **Examples can show it.** A rule using the feature can carry an example whose spans show what it flags. If the feature's effect can't be shown in an example, it can't be checked at build time.
13. **The spec says it fully.** The feature gets syntax, meaning, an example and edge cases in [spec.md](spec.md), its grammar production, and its diagnostics. Anything left open goes in the spec's Unresolved section.

## 5. Worked examples

Each decision below was made by applying the principles to concrete alternatives.

### 5.1 `reference`, not `use`

The occurrence word for references had to exist (2.1): `forbid System.Console` without it would look like `forbid prefix="I"` while flagging a different kind of thing. The candidates were `use`, `use of`, `reference` and `references`.

- `reference` is a noun, like `conversion`, the other occurrence word that names something in code. `use` is mainly read as a verb, so `forbid use System.Console` reads as two verbs.
- Roslyn calls these references, and a `custom` method in `where` already takes a `Reference` (2.8). The occurrence word and the C# type then name the same thing.
- `use` invites the question of whether a declaration "uses" its base type or an attribute "uses" its class. `reference` has the Roslyn meaning, which section 5.3.1 of the spec lists.

The cost is one more word on the most common rule (section 6).

### 5.2 `base` and `any`

Exact names by default (2.6) needed two spellings for wider matches: "has a base type matching X" and "is X or has a base type matching X".

- One word covers base classes and base interfaces at any depth, since C# lists both in one base list and its specification calls both base types (2.8). Separate words for classes and interfaces would make every rule choose, though most rules don't care. Where it matters, `class` or `interface` goes on its own line.
- `base X` is strict: X itself doesn't match. This keeps `require base X` meaningful, since a type can't be its own base.
- `any X` is inclusive, as C# `x is X` is. It reads naturally both as an occurrence operand (`reference any System.Exception`) and inside type arguments (`IHandler<any Command>`).
- Both are one word before the type. So neither looks like a different kind of construct, and `base X` and `any X` sit together as a pair.

`any` alone already meant "anything" (`reference any`), and `any X` extends that reading: anything that is an X. This is also why `any` couldn't be used for `either` (5.3).

### 5.3 `except`

A block of exclusions needed a word. The candidates were `neither`, `none of`, `not either` and `except`.

- `except` reads after a positive line as plain English: "on awaitable methods, except test methods and `Main`".
- SQL's `EXCEPT` has the same meaning: the rows of one set minus another's.
- `neither` normally pairs with `nor` and suggests exactly two alternatives.
- An inline form, `except(TestMethod, **.Main)`, would give parentheses a second meaning (2.10), so `except` has only the block form.

`either` stays for alternatives. `any` would have read well for it, but `any` now means "X or a subtype" (5.2), and one word can't take both meanings (2.4). `one of` suggests exactly one, as JSON Schema's `oneOf` does.

### 5.4 No sigil on selectors and aliases

A sigil such as `@Controller` would mark every use of a declared name, as `$T` marks type variables. It was left out.

- C# names in rule text are almost always dotted (`System.Console`, `Contoso.**.Infrastructure`), so a bare `Controller` already stands out as a declared name.
- A sigil costs a character on most rule lines, and `@` already means "escape a keyword" in C# and Nosfy identifiers (2.10).
- The risk a sigil removes, a declared name that clashes with a C# name, is caught instead: the compiler reports a selector or alias whose name is also a type in the global namespace, or the first segment of a namespace the examples reference (2.11).

`$T` keeps its sigil because a type variable behaves differently from every other name: it binds. That difference needs to be visible at each use.

### 5.5 `capitalization=`

The capitalization test needed a key and values. The key `case` was rejected because `case` already starts a rule case (2.4). Other candidates were `casing pascal`, `style pascal` and `capitalization=pascal_case`.

- `.editorconfig` naming styles use exactly `capitalization = pascal_case`, with the values `pascal_case`, `camel_case`, `all_upper`, `all_lower` and `first_word_upper` (2.8). Many C# teams already have these lines in their `.editorconfig`.
- The value is a literal from a fixed set, so it uses `key=value` (2.5) and alternatives join with `|`.
- The values are snake_case, which also matches the language's own keyword style (2.9).

`prefix=` and `suffix=` follow `.editorconfig`'s `required_prefix` and `required_suffix` in the same way.

### 5.6 `declared in` and `inside`

The question "is this symbol declared inside X?" and the question "is this occurrence written inside X?" are different. A selector naming "members of a banned type" and a clause naming "code inside a test method" both seemed to want `in`.

Applying 2.4, they got different words. `inside` is a clause: it tests where the occurrence is written. `declared in` is a test: it tests a symbol's containers, and selectors are where it is mostly used. `declared in` is two words because it is rare and must look nothing like `inside`. `within` was the one-word alternative.

`inside` in a selector is an error that suggests `declared in` (2.11).

### 5.7 `[A]` for attributes

Brackets are how C# readers recognize an attribute, and `[Xunit.Fact] method` reads as the declaration it matches (2.8). The brackets sit near the `[| |]` markers of examples, but the two never appear in the same context: one is rule text, the other example C#. The keyword `attribute A` was the fallback.

In a fix, `add [global::System.Obsolete("Use V2")]` holds C#, so its quotes need no escaping, and `remove [System.Obsolete]` holds a Nosfy name. Both read as the attribute they act on.

### 5.8 Written allowances

A verb of the form "restrict X to P" was considered for layering rules, carrying an implied allowance that code matching X may use X. It was dropped in favour of `forbid reference X` with `outside P`, with the allowance written when wanted:

```text
forbid reference Infrastructure
    outside Contoso.**.Composition or Infrastructure
```

The implied allowance was usually what authors wanted, but a reader couldn't see it (2.7), and it had exceptions of its own for attributes. Writing it costs a few words and shows the whole rule.

### 5.9 `rename to` and `replace with`

A single fix action that renamed a declaration on one kind of rule and replaced code on another was split in two. A rename touches other documents and is left out of fix-all, so the difference matters to the author and the reader (2.4). `rename to` takes the new name as a string. `replace with` takes C# in backticks or a block, which also removes the need to escape quotes inside the C#.

### 5.10 Examples by description

A fix example that reused a rule example by its index pointed at another example after a reorder, without any error. Reuse is by description: `example "an unsealed handler"`. A description that names no example, or several, is an error (2.7).

### 5.11 Cases instead of per-alternative locations

One effect could have held several reference-and-location pairs joined with `or`. Each such pair is a `case` instead. A case has a single occurrence line and its own clauses, so 2.3 holds, and each case can have its own message.

## 6. Trade-offs accepted on purpose

- **Longer verb lines.** `forbid reference System.Console` is one word longer than a form that infers the occurrence. The word buys 2.1. A default to references when the word is missing would make `forbid Repository` and `forbid prefix="I"` look alike again.
- **Taller rules where conditions stack.** One test per line turns `class not static` into two lines. Clauses sit directly under the verb with no wrapper block, so most rules stay short, and the C# header form keeps `private field` and `[Xunit.Fact] method` on one line.
- **`any` where subtypes are wanted.** Rules that rely on subtypes need `any`. Examples catch a missing one at build time, so the cost appears once, when the rule is written.
- **`base` doesn't say class or interface.** A rule that cares adds `class` or `interface` on its own line.
- **No sigil.** A declared name can clash with a C# name. The compiler reports the clash.
- **`declared in` is two words.** It is rare, and its length keeps it apart from `inside`.
- **Brackets near example markup.** `[A]` in rule text sits beside `[| |]` in example C#. The contexts never overlap.
- **Ordered parameter lists.** `Name(.., A, .., B, ..)` means A before B. Two lines express "both, in any order".
- **No per-alternative locations.** Different locations for different references in one rule take separate cases.
- **Significant indentation.** Tabs are errors and a misaligned line is an error. In return, the language needs no braces or `end` lines, and parentheses keep one meaning.
- **A minimal grammar with checks after parsing.** The grammar accepts some text that no author means, such as `inside not X`. Specific errors catch those instead of a larger grammar.
- **Spelled-out wildcards.** A lone `*` is an error. `any` says "everything" in words.

## 7. Extending the language

A procedure for adding a feature:

1. Write two or three real rules that need it, with examples, before choosing any syntax.
2. Look for an existing spelling in C#, Roslyn or `.editorconfig`. If one exists, use it with its meaning.
3. Decide the feature's subject. If it changes the subject, decide whether it is a clause word or a test that names a related symbol.
4. Run the tests in section 4. Record each failure and its reason in the proposal.
5. Write the misreadings a C# developer is likely to make, and decide the error for each.
6. Add the feature to [spec.md](spec.md): syntax, meaning, example, edge cases, grammar production and diagnostics. Put open questions in its Unresolved section.
7. Add feature tests whose examples show the feature's matches and non-matches.
