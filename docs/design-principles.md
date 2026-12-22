# Nosfy design principles

This document is for whoever extends the Nosfy rule language. It states the principles the language follows, the reasoning and prior art behind each, the tests a new feature must pass, and the trade-offs the language accepts on purpose. [spec.md](spec.md) defines the language. This document explains why it has that shape. The [decision register](architecture.md#decision-register) records when each decision was made and what it replaced.

When two designs both work, these principles decide between them. When a proposal breaks one, the proposal should say which one and why the break is worth it.

## 1. What the language is for

A Nosfy rule is read far more often than it is written. Its readers are the reviewer of the rule, the developer whose code it flags, and the next author who copies it. Most of them know C# well and Nosfy barely. The language is built so that such a reader guesses a rule's meaning right from its text alone, without a comment beside it.

Four facts follow from that:

- The text must say what is flagged and where. A reader shouldn't need to know a hidden default, the kind of a selector, or the position of a line to work out what a rule reports.
- Spellings come from what the reader already knows: C# source, Roslyn's terms, and `.editorconfig` naming rules.
- A test of how code is written matches the code as the reader sees it on the page.
- Rules carry examples that the build checks. An example is the second statement of what a rule means, and the build fails when the two disagree.

## 2. Principles

### 2.1 The verb line names the occurrence

The verb line holds `forbid` or `require` and the occurrence, and nothing else: `reference`, `conversion`, `value`, `nameof`, `string_content "G"`, or a declaration part, written as its key and value with a space (`attribute A`, `modifier K`, `access A`, a name facet, `file "G"`, `base C`, `type C`, `return C`). An effect has one occurrence, always on that line. The operand of `reference` and `value` may be left out when an unindented `where` says which ones to flag. The word still names the kind of occurrence. `nameof` needs no operand, since a ban on every `nameof` is a rule someone writes on purpose.

```text
forbid reference Contoso.Orders.OrderRepository
    inside class

forbid name_suffix="Repository"
    on class
```

The first rule flags uses of a type. The second flags class names. The two differ in their first word after the verb, so a reader sees the difference before reading anything else.

Reasoning: when the kind of occurrence follows from the operand, moving a test into a selector or out of it can change what a rule flags. A name test written inline would flag names, while the same test inside a selector would flag references to the named symbols. Naming the occurrence on the verb line makes a selector a pure abbreviation: replacing it with its body never changes the occurrence. A single place for the occurrence also means the lines under the verb have one reading (2.3). An earlier form allowed the verb alone on its line with the occurrence under it, and then the same indentation meant two things depending on where the occurrence was written.

### 2.2 Clause words are the only subject switch

Every condition tests a subject. The subject changes in these ways only:

- A clause word (`on`, `inside`, `not inside`, `via`, `not via`) switches from the occurrence to something around it: the owning declaration, the surrounding declarations, or the method the value is passed to.
- A key that names a related symbol (`return=`, `type=`, `base=`, `declared_in=`, `attribute=`) tests that symbol with its value, and so does a function inside a value (`base()`, `any()`, `declared_in()`), a type argument or a parameter list entry. The subject of the filter beside it stays the same.
- A `custom=` in the one position that accepts two types, an unindented `where` of a reference, switches by its signature: an `ISymbol` tests the referenced symbol and a `Reference` the occurrence itself.

`where` never switches the subject. Its indentation says which clause it filters: indented under a clause, it filters that clause's subject; unindented, it filters the effect's main subject, the owning declaration, the referenced symbol or the value's type. A selector holds filters only, and can't contain a clause word. So a selector means the same in every position: it tests the subject of the place where it is used.

```text
forbid reference System.Threading.Tasks.Task<_>.Result
    inside method
        where modifier=async
```

Reasoning: the reader should be able to point at the word that changed the subject. A rule where the same line tests the referenced symbol in one place and the surrounding code in another forces the reader to know the grammar's positions. A visible word removes that. A clause line names which declaration, and `where` says what it must satisfy, so each line has one job.

Indentation still decides which clause a `where` filters, so one level of indentation can decide a filter's subject. The language narrows that risk in two ways. An unindented `where` comes after every clause, so a `where` between two clauses, most likely a filter indented one level short, is an error. And for a declaration part, an unindented `where` is allowed only when `on` is the only clause word, so a `where` that could filter an `on` or an `inside` is an error that asks to indent it. The remaining slip, a filter meant for the main subject and indented under a clause, still compiles; its examples are the check.

### 2.3 The text is a tree, and a line reads one way

The lines under a line refine it. What "refine" means depends only on the parent: under a verb the children are clauses, and under a clause they are `where` lines that filter it. A `where` line and a selector's line of filters have nothing under them: two `where` lines already say that both hold.

Every filter is `key=value`, or a declared selector's name alone, so every filter reads the same way on a line:

- Filters that share a line each hold. `where access=private not modifier=static|const`.
- `not` takes the filter after it. `not where` negates the whole line.
- `|` joins alternatives of one key's value: `is=method|property`. `or` joins filters: `where name_prefix="Legacy" or name_suffix="Old"`. A line with `or` holds nothing else, since `where is=method or is=property access=public` would read two ways.
- A value has no spaces outside brackets, so where a value ends is plain. A long value continues on lines that start with `|`, indented deeper, and a key's `=` may end its line to start the value on the next.
- `on` lines are alternatives. Every other repeated line, a clause or a filter, holds as well.

```text
require name_case=camel_case
    on parameter
    on local
        where not modifier=const
```

Reasoning: when filters share a line, a reader must know how they bind. A `key=value` filter can't bind to its neighbour, so each one on the line holds and `not` has an obvious target. The earlier shapes, a bare word, a bracketed name, a keyword with an operand and `key=value`, each had their own rules for sharing a line and for `not`, and `class base A not B` could put `not B` on the class or on its base. One shape leaves no such question. The language has no rule of the form "continue the clause of the line above": a line's meaning comes from its own text and its parent.

### 2.4 One word, one meaning

Each keyword means one thing in every position. `inside` tests where an occurrence is written. `declared_in=` tests where a symbol is declared. `case` names only a rule case. `file` names only documents. Placeholders follow the same rule: `{symbol}` is always the referenced symbol and `{declaration}` always the owning declaration.

A fix verb names a kind of change, and the effect says what it changes. `substitute` replaces what the rule flags: on a reference it replaces the code, and on a declaration's name it renames the declaration. `add` and `remove` add or remove a keyword or attribute. The meaning of the verb doesn't change between positions; its object does, and the effect line shows the object.

Reasoning: a word with two meanings forces the reader to know which applies, and the cost appears exactly where text is copied between positions. A second word is cheaper than a meaning that depends on context. A fix verb is read beside its rule's effect, so one verb per kind of change is enough.

### 2.5 Every filter is `key=value`

A filter is written `key=value`, or as a declared selector's name alone: `name_prefix="I"`, `name_case=pascal_case`, `modifier=static`, `access=internal`, `file="{name}.cs"`, `is=class`, `return=bool`, `type=bool`, `base=System.Exception`, `attribute=Xunit.Fact`, `custom=IsLedger`, `Controller`. Alternatives of one value are joined with `|`: `name_prefix="Is"|"Has"|"Can"`, `is=method|property`. A value that tests a symbol or a type has one grammar everywhere: in `is=`, `return=`, `base=`, `attribute=` and `declared_in=`, in type arguments, in parameter lists and on clause lines.

Reasoning: one shape for every filter means a reader never has to know which shape a test takes, or how each shape shares a line. A selector's name is the one exception: it names a set of filters, so it is read as one, and `where Infrastructure` reads as plainly as the filters it stands for. A name that no selector has stays an error, so a symbol's name still needs `is=`. A key says what is tested and the value says what it must be. `|` binds inside one value, so `name_prefix="Is"|"Has"` needs no parentheses, while `or` stays a join between filters. Bare keywords for modifiers (`static class`) looked like C# but read as C#'s meaning, which the language doesn't use (2.7), and bare kinds and names on lines needed rules of their own for sharing a line.

### 2.6 Exact by default

A type name means that type, everywhere: on a `reference` line, in `return=`, in `attribute=`, in a parameter list, in a type argument. Wider matches are spelled: `base(X)` or `base=X` for a strict base type, `any(X)` for X or a type derived from it, a glob for a set of names. A member name matches that member, its overrides and, for an interface member, its implementations, since a call through any of them reaches the same contract. A method name matches every overload, generic ones included: a method name stands for a group of overloads, and `Enumerable.Cast` exists only as a generic method, so leaving them out would make a ban list write `<..>` on every generic method. A type name stands for one type, so `Task` and `Task<T>` stay apart.

```text
forbid reference System.Exception
forbid reference any(System.Exception)
```

The first flags uses of `Exception` itself. The second also flags uses of `InvalidOperationException`.

A name without type arguments is the type without them, so `return=System.Threading.Tasks.Task` misses `Task<int>`. Every arity is spelled `Task<..>`, with `..` meaning any run of type arguments, as in a parameter list. Missing it is the most likely slip under this principle, so the example runner warns about it (NOSFY014) and suggests `Task<..>`. A name that only generic types have, as `System.Collections.Generic.List`, names no type, and the runner asks for `List<_>` or `List<..>`.

Reasoning: a name that includes subtypes in some positions and not others makes one spelling mean two things. Exact is the reading a C# developer expects of a fully qualified name. A rule that needs more says so with one word, and its examples catch a missing `any()` at build time when they cover it; the warning covers the case where they don't.

### 2.7 Code as written

`modifier=K` matches the keywords a declaration writes, not what C# implies. `modifier=static` doesn't hold for a const, though C# makes a const static. A symbol from a referenced assembly has no text, so it writes what the compiler records, less what C# implies. A member the compiler generates in source, such as a default constructor, has no text either, and no code a reader could check, so no `modifier=` value holds for it.

Reasoning: the reader of a rule checks it against the code in front of them, and the code shows modifiers, which are almost always written when they apply. Written keywords also make fixes exact: `require modifier sealed` reports a class that leaves the keyword out, and its derived fix writes `sealed`, which is the one change that satisfies the rule.

Accessibility is the exception. `access=A` is the accessibility C# works out, defaults included, so `access=private` holds for a field without a keyword (5.14).

### 2.8 No hidden behaviour

What the text says is what the rule does. There are no implicit allowances and no defaults that depend on a selector's content.

- An allowance is written. A layering rule that lets infrastructure use infrastructure says `not inside Contoso.**.Composition|Contoso.**.Infrastructure`.
- An unknown placeholder fails the build instead of printing as text.
- `custom=M` tests what M's parameter type says, and the compiler checks that the position accepts that type. Where a position accepts both types, overloads for both are an error.
- A fix example refers to a rule's example by its number, `example 1`, counted among the examples without nonexamples. Its `becomes` block is checked, so a reference that points at another example after a reorder fails the build.

Reasoning: a hidden rule is one the reader has to have been told. It also fails silently when the code it relied on changes. A positional reference is kept for fix examples because it is short and the build checks what it points at.

### 2.9 Prefer an existing spelling

When C#, Roslyn or `.editorconfig` already has a spelling for a concept, the language uses it, with the same meaning. Section 3 lists the sources.

Reasoning: a borrowed spelling arrives with its meaning already learned. A new spelling has to be learned, and a borrowed spelling with a changed meaning has to be unlearned. The second is worse than the first, so a borrowing must keep the source's meaning or be avoided. Where the language departs from a source on purpose, the departure is listed in section 6.

### 2.10 Lowercase keywords, underscores, never hyphens

Keywords and keyword values are lowercase. A keyword of several words joins them with `_`: `type_parameter`, `local_function`, `pascal_case`, `private_protected`. No keyword contains a hyphen.

Reasoning: `.editorconfig` naming rules already spell the same kinds and capitalizations this way, so C# developers have seen them. Underscored words select with one double-click in every editor, and they can't be misread as subtraction.

### 2.11 Few symbols, each with one meaning

Each symbol has one job. Parentheses hold a parameter list, or the argument of a function in a value: `any(…)`, `base(…)`, `not(…)`, `declared_in(…)`. Indentation groups. `|` joins alternatives of one value, at the end of a line or at the start of the next. `=` gives a key its value, or a declared alias, selector or typeset its body. Backticks and code blocks hold C#.

Reasoning: when parentheses group arbitrary conditions as well as holding parameters, `Name(A, B)` and `(A or B)` look alike and mean different things. A function's parentheses follow its keyword with nothing between, and a parameter list follows a name, so the two can't be confused. Each symbol added to the language costs that symbol's other uses some clarity, so a new symbol, or a new role for one, has to be unambiguous where it appears.

### 2.12 The compiler catches misreadings it can detect

When a likely misreading has a recognizable shape, the compiler rejects it and names the correct form.

- `inside not X` holds almost everywhere, so it is an error that suggests `not inside X`.
- `inside` in a selector suggests `declared_in=`.
- `forbid System.Console` suggests `forbid reference System.Console`.
- `forbid reference` with nothing that says which references is an error, so a forgotten name can't turn into a ban on every reference. `any` says every one on purpose.
- An unindented `where` before a clause asks for it to be indented under the clause it filters.
- `base(not(X))` holds for almost every type, so it suggests `not(base(X))`.
- A bare word after `where` that no selector has suggests the key it needs, and `[A]` suggests `attribute=A`.
- A plain type name with generic namesakes gets NOSFY014, and a selector named like a type or namespace gets NOSFY011.
- A typeset's name alone after `where` suggests `is=`, and a selector whose only filter is an `is=` of types gets NOSFY007, which suggests a typeset.

Reasoning: the grammar is kept small (2.11), so some text parses that no author means. A targeted error costs nothing at runtime and teaches the right form at the moment of the mistake. The language has few users, so removed forms get the parser's usual error, without a pointer to their replacement. `[A]` and a bare word after `where` are the exceptions, since they are the likeliest to be typed from habit.

### 2.13 Examples are part of the rule

Every rule, case, fix and selector can carry examples that the build runs. They are written in C#, with the expected diagnostic spans marked.

Reasoning: an example is the cheapest check that the text means what its author thinks. It also lets the language choose strict defaults (2.6, 2.7): a rule that relied on a wider match fails its own example.

## 3. Prior art

| Choice | Source | Why |
| --- | --- | --- |
| `name_case=pascal_case`, `camel_case`, `all_upper`, `all_lower`, `first_word_upper` | `.editorconfig` naming styles, `dotnet_naming_style.<name>.capitalization = pascal_case` | The same key and values, for the same C# names. A team that has an `.editorconfig` already knows them. |
| `name_prefix=`, `name_suffix=` | `.editorconfig` `required_prefix` and `required_suffix` | The same concept, shortened since the context is a name test. |
| `type_parameter`, `local_function`, `local`, `parameter`, `namespace` | `.editorconfig` `applicable_kinds` | The kind names C# tooling already uses, spelled with `_`. |
| `modifier=static`, `access=private_protected` | `.editorconfig` `required_modifiers` and `applicable_accessibilities` | A key with a value from a fixed set, and the same value names. `access=` is the computed accessibility, as in `.editorconfig`. |
| `attribute=`, `return=`, `type=`, `base=` | `.editorconfig`'s `key = value`, and the filter keys of the rest of the language | One shape for every filter (2.5). |
| `WriteLine(string)`, `Join(.., char, ..)`, `Func<.., bool>` | C# XML-doc `cref` signatures, and C# list patterns for `..` | A member is named as a `cref` names it. `..` reads as "any run", as in `[.., x, ..]`, among parameters and type arguments alike. |
| `base=X`, `base(X)` | C#'s base list and `base` keyword; the C# specification calls base classes and base interfaces "base types" | One word for both, as the C# specification uses one term. |
| `any(X)` | C# `x is X` and `Type.IsAssignableTo`, both true for X and its subtypes | The inclusive match a C# developer already reasons with. |
| `alias Mvc = Microsoft.AspNetCore.Mvc` | C# `using Mvc = Microsoft.AspNetCore.Mvc;` | The same shape, without the C# keyword that would suggest importing a namespace. |
| `selector S = …` on one line, or a block | C# expression-bodied members | One line when the body fits, a block when it doesn't. |
| `reference`, `conversion` | Roslyn's terms, and the `Reference` type a `custom` method takes | The words Roslyn documentation and APIs use for the same things. |
| Indented lines refine the line above | YAML block nesting, Python's block-opening line | Indentation as structure is familiar, and it needs no closing token. |
| `key=value` facets on one item, `\|` between alternatives | HTML attributes on one element; TypeScript literal unions (`"a" \| "b"`) | Several attributes of one thing on one line, and alternatives of one value joined tightly. |
| `where` | LINQ and SQL | A filter on the item a clause names. |
| `{name}`, `{{`, `}}` | C# interpolated and composite format strings | Placeholders and brace escapes as C# writes them, in messages and in C# templates alike. |
| `[\| \|]` spans in examples | Roslyn's analyzer test markup | The markup Roslyn analyzer tests already use. |

## 4. Tests a new feature must pass

A new keyword, test, clause or symbol should pass each of these. A proposal that fails one names it and says why.

1. **One word means one thing.** The new word has one meaning in every position it can appear. If it already exists, the new use has the meaning of the existing one. Check: list every position the word may appear, and write its meaning for each. If two meanings come out, pick a second word.
2. **The verb line names the occurrence.** The feature doesn't let a selector, an operand or a default decide what is flagged, and doesn't add a second occurrence to an effect. Check: replace each selector in a rule that uses the feature with its body. The occurrence must stay the same.
3. **Clause words are the only subject switch.** If the feature changes what a condition tests, it is a clause word, or a key or function that names a related symbol for its own value only. Check: for each line of a rule using it, say which subject the line tests. Each change of subject must sit on a visible word.
4. **Every filter is `key=value`.** A filter is `key=value`, with `|` for alternatives, or a declared selector's name alone. A value that tests a symbol or a type uses the one symbol-test grammar.
5. **Code as written.** A test of how a declaration is written matches the text, not what C# implies, unless the code usually leaves the value to its default, as accessibility (5.14). Check: find a declaration where C# implies the feature's value without writing it, and make sure the test doesn't hold for it, or that the feature tests something no keyword spells, or that rules mean the implied value.
6. **No hidden behaviour.** The feature adds no allowance, default or exception that the rule text doesn't show. Check: write a rule with the feature, cover the text that isn't on screen, and ask whether a reader would predict its output.
7. **Exact by default.** A name in the feature means that symbol exactly. A wider match uses `any()`, `base()` or a glob.
8. **A line reads one way.** The feature's filter shares a line with other filters, and `not` before it takes it alone. Check: write it beside `not`, `or` and another filter, and say what each line means. Only one reading may come out.
9. **Underscores, not hyphens.** Any multi-word keyword or value is lowercase and joined with `_`.
10. **Prefer an existing C# spelling.** If C#, Roslyn or `.editorconfig` has a spelling for the concept, the feature uses it with its meaning. If the feature borrows a spelling, it doesn't change the meaning, or section 6 records the change.
11. **No new meaning for a symbol.** The feature uses no symbol in a second role, unless the role can't be confused with the first where it appears. Parentheses stay parameter lists and the arguments of value functions.
12. **Misreadings are diagnosed.** For each likely misreading of the feature, the compiler gives an error that names the correct form. Check: write the three most likely wrong versions and make sure each is rejected or means what a reader would expect.
13. **Examples can show it.** A rule using the feature can carry an example whose spans show what it flags. If the feature's effect can't be shown in an example, it can't be checked at build time.
14. **The spec says it fully.** The feature gets syntax, meaning, an example and edge cases in [spec.md](spec.md), its grammar production, and its diagnostics. Anything left open goes in the spec's Unresolved section, and the decision goes in the [decision register](architecture.md#decision-register).

## 5. Worked examples

Each decision below was made by applying the principles to concrete alternatives.

### 5.1 `reference`, not `use`

The occurrence word for references had to exist (2.1): `forbid System.Console` without it would look like `forbid name_prefix="I"` while flagging a different kind of thing. The candidates were `use`, `use of`, `reference` and `references`.

- `reference` is a noun, like `conversion`, the other occurrence word that names something in code. `use` is mainly read as a verb, so `forbid use System.Console` reads as two verbs.
- Roslyn calls these references, and a `custom` method in `where` already takes a `Reference` (2.9). The occurrence word and the C# type then name the same thing.
- `use` invites the question of whether a declaration "uses" its base type or an attribute "uses" its class. `reference` has the Roslyn meaning, which the spec lists.

The cost is one more word on the most common rule (section 6).

### 5.2 `base` and `any`

Exact names by default (2.6) needed two spellings for wider matches: "has a base type matching X" and "is X or has a base type matching X".

- One word covers base classes and base interfaces at any depth, since C# lists both in one base list and its specification calls both base types (2.9). Separate words for classes and interfaces would make every rule choose, though most rules don't care. Where it matters, `class` or `interface` goes beside it. `base X` also holds for a struct, enum or delegate that implements X.
- `base X` is strict: X itself doesn't match. This keeps `require base X` meaningful, since a type can't be its own base.
- `any X` is inclusive, as C# `x is X` is. It reads naturally both as an occurrence operand (`reference any System.Exception`) and inside type arguments (`IHandler<any Command>`).
- Both are one word before the type. So neither looks like a different kind of construct, and `base X` and `any X` sit together as a pair.
- Both take the rest of the line, so `base A or B` is a type with either base, as `outside A or B` is code outside either (2.3).

`any` alone already meant "anything" (`reference any`), and `any X` extends that reading: anything that is an X. This is also why `any` couldn't be used for `either` (5.3).

Since L45, both are written as functions in a value, `base(X)` and `any(X)`, and `base=X` is the filter (5.16).

### 5.3 `except`

A block of exclusions needed a word. The candidates were `neither`, `none of`, `not either` and `except`.

- `except` reads after a positive line as plain English: "on awaitable methods, except test methods and `Main`".
- SQL's `EXCEPT` has the same meaning: the rows of one set minus another's.
- `neither` normally pairs with `nor` and suggests exactly two alternatives.
- An inline form, `except(TestMethod, **.Main)`, would give parentheses a role that can be confused with a parameter list (2.11), so `except` has only the block form.

`either` stays for alternatives. `any` would have read well for it, but `any` now means "X or a subtype" (5.2), and one word can't take both meanings (2.4). `one of` suggests exactly one, as JSON Schema's `oneOf` does.

L45 removed `except` and `either` (5.16).

### 5.4 No sigil on selectors and aliases

A sigil such as `@Controller` would mark every use of a declared name, as `$T` marks type variables. It was left out.

- C# names in rule text are almost always dotted (`System.Console`, `Contoso.**.Infrastructure`), so a bare `Controller` already stands out as a declared name.
- A sigil costs a character on most rule lines, and `@` already means "escape a keyword" in C# and Nosfy identifiers (2.11).
- The risk a sigil removes, a declared name that clashes with a C# name, is caught instead: a selector whose name is also a type or namespace the examples can see is NOSFY011 (2.12).

`$T` keeps its sigil because a type variable behaves differently from every other name: it binds. That difference needs to be visible at each use.

### 5.5 `name_case=`

The capitalization test needed a key and values. The key `case` was rejected because `case` already starts a rule case (2.4). Other candidates were `casing pascal`, `style pascal` and `name_case=pascal_case`.

- `.editorconfig` naming styles use exactly `capitalization = pascal_case`, with the values `pascal_case`, `camel_case`, `all_upper`, `all_lower` and `first_word_upper` (2.9). Many C# teams already have these lines in their `.editorconfig`.
- The value is a literal from a fixed set, so it uses `key=value` (2.5) and alternatives join with `|`.
- The values are snake_case, which also matches the language's own keyword style (2.10).

`name_prefix=` and `name_suffix=` follow `.editorconfig`'s `required_prefix` and `required_suffix` in the same way.

### 5.6 `declared in` and `inside`

The question "is this symbol declared inside X?" and the question "is this occurrence written inside X?" are different. A selector naming "members of a banned type" and a clause naming "code inside a test method" both seemed to want `in`.

Applying 2.4, they got different words. `inside` is a clause: it tests where the occurrence is written. `declared in` is a test: it tests a symbol's containers, and selectors are where it is mostly used. `declared in` is two words because it is rare and must look nothing like `inside`. `within` was the one-word alternative.

`inside` in a selector is an error that suggests `declared in` (2.12).

Since L45 the test is the key `declared_in=`, and the function `declared_in()` in a value (5.16).

### 5.7 `[A]` for attributes

Brackets are how C# readers recognize an attribute, and `[Xunit.Fact] method` reads as the declaration it matches (2.9). The brackets sit near the `[| |]` markers of examples, but the two never appear in the same context: one is rule text, the other example C#. The keyword `attribute A` was the fallback.

In a fix, `add [global::System.Obsolete("Use V2")]` holds C#, so its quotes need no escaping, and `remove [System.Obsolete]` holds a Nosfy name. Both read as the attribute they act on.

L45 replaced `[A]` with `attribute=A`, exact unless `any()`, and the fix actions with ``add `[…]` `` and `remove attribute=A` (5.16).

### 5.8 Written allowances

A verb of the form "restrict X to P" was considered for layering rules, carrying an implied allowance that code matching X may use X. It was dropped in favour of `forbid reference X` with `not inside P`, with the allowance written when wanted:

```text
forbid reference Infrastructure
    not inside Contoso.**.Composition|Contoso.**.Infrastructure
```

The implied allowance was usually what authors wanted, but a reader couldn't see it (2.8), and it had exceptions of its own for attributes. Writing it costs a few words and shows the whole rule.

### 5.9 One `substitute`

A single fix verb that renames a declaration on a rule about names and replaces code on a rule about references was split into `rename to` and `replace with`, then merged back. A fix sits under its rule's effect, and the effect says what is flagged, so the reader already knows which of the two `substitute` does (2.4). The split doubled the verbs to learn for no extra information. `substitute` takes a string for a new name and C# in backticks or a block for replacement code, so the two operands still look different. A rename touches other documents and is left out of fix-all; the spec states that for `substitute` on a declaration.

### 5.10 Examples by number

A fix example reuses a rule's example as `example 1` and adds the code it `becomes`. Reuse by description, `example "an unsealed handler"`, was considered, so that a reorder couldn't move the reference. Numbers were kept: an index is easier to update than a second copy of a description string, and a reference that points at the wrong example after a reorder fails its `becomes` check, so the build catches it (2.8).

### 5.11 Cases instead of per-alternative locations

One effect could have held several reference-and-location pairs joined with `or`. Each such pair is a `case` instead. A case has a single occurrence line and its own clauses, so 2.1 holds, and each case can have its own message.

### 5.12 The occurrence on the verb's line

The redesign first allowed two shapes: the occurrence on the verb's line with clauses under it, or the verb alone with the occurrence as its first child and the occurrence's own tests under that. In the second shape the lines under the verb were the occurrence and clauses, and in the first they were clauses only, so indentation meant two things.

The verb-alone shape was dropped. The lines under the verb are now tests that narrow the occurrence, then clauses, and a clause starts with its word, so the two kinds of line can't be confused (2.1, 2.2). Narrowing tests come first so that a test after a clause, which is likely a refinement indented one level short, is an error. A part has nothing to narrow, so the lines under it are clauses only. Several occurrences under one ID are `case`s (5.11).

### 5.13 Tests that share a line

Before, one test went on each line, with exceptions for a C# declaration header (`private static field`), an `or` chain and the facets of one name. `type not nested` took two lines, and a header borrowed C#'s meaning for its modifiers.

Now any test without an operand may share a line, with `not` before any of them: `type not nested`, `inside method not modifier=static`. Such tests can't bind to one another, so every one on the line holds and `not` takes the one after it (2.3). Tests with an operand stay on their own lines, since there a trailing `not` could attach to the operand or to the line. Alternatives considered:

- Names beside other tests (`method **.Main`): it would remove one more line, but a name is an operand-like test and would bring back the binding question.
- An explicit `and`: explicit, but longer than the shape it replaces, and the tests it would join can't bind any other way.
- `or` sides of several tests: `method or property not modifier=static` would read two ways, so a side is a single test and `either` takes alternatives of several tests.

A name's facets are one test, since the capitalization is checked after the prefix comes off. A `not` before several of them takes them in parentheses, because `type not name_prefix="I" name_case=pascal_case` looked like `class not modifier=abstract access=public` and meant something else. The alternatives were an `except` block, which needs a line of its own, and a `name(…)` group, which would give the parentheses a keyword. The bare group after `not` is the smallest form that shows the grouping (2.11).

L45 replaced this design: every filter is `key=value` and shares a line, and `not where` negates a line of facets (5.16).

### 5.14 `modifier=` as written, `access=` computed

Bare modifier words read as C# and were first given C#'s meaning: `static` held for a const. They became `modifier=K` (2.5), and `modifier=K` was defined as the keyword written (2.7), because a reader compares a rule with the keywords on the page and a derived fix has to add exactly what is missing. The alternatives were:

- `modifier=` semantic as well, with a `written=` facet for the text. It is closer to what some rules mean, but a fix derived from `require modifier static` would add `static` to a const, which doesn't compile.
- Renaming `modifier=` to `keyword=` to show the difference. It names the difference but keeps it.

`access=A` first kept the computed meaning, since a default accessibility has no keyword to read. Then `access=private` held for a field with no keyword while `modifier=static` didn't hold for a const, two tests of the same shape following opposite rules, so `access=` was made to test the keywords written too, with `access=none` for none (L41).

That was reverted (L44). Accessibility is often left to its default, so the written and computed values differ for many declarations, and a rule about private or public members almost always means what C# makes them. A real rule written as `outside nested access=private` compiled, passed every example, and stopped exempting a nested class without a keyword. A warning on `access=private` without `none` would have patched the trap and warned on the rules that do mean the keyword. Requiring written accessibility keywords is a style rule that IDE0040 already covers. The cost is that two tests of the same shape follow different rules, recorded in section 6.

### 5.15 Arity and NOSFY014

`returns System.Threading.Tasks.Task` matched `Task` alone, and a rule titled "awaitable methods" missed `Task<int>` while its examples passed. Two fixes were considered:

- A name without type arguments matches every arity, as globs do, with a form such as `Task<>` for arity 0. It makes plain names and globs agree, but it widens a fully qualified name, against 2.6.
- Keep exactness and warn. The example runner, which sees the compilation, reports NOSFY014 when a plain name is a non-generic type with generic namesakes, unless the rule also names one of them, takes the name with `any()` or `base()` and they derive from it, or names it in a parameter list, where types are exact.

The warning was chosen. Its first suggestion, `any Task`, works only where the generic types derive from the plain one, and `Action or Action<_>` covered one of the 16 `Action` types. So `..`, which a parameter list already uses for any run of entries, became a type argument too: `Action<..>` is every `Action`, none included, and `Func<.., bool>` every predicate. With it, a name without type arguments could keep one meaning everywhere, the type without them, so a name that only generic types have, as `List`, became an error that suggests `List<_>` or `List<..>`. The design had said such a name matched every arity. That was never built, and it would have given `List` and `Task` different rules.

### 5.16 `where` filters and one symbol-test grammar

A clause line held both the choice of declaration and its filters, and lines under it refined it. A kind and a keyword test, as `property` and `returns bool`, needed two levels. Two `on` lines were ANDed and tested one declaration, while two `inside` lines might each match a different one. A line under the verb without a clause word tested the occurrence, so its subject depended on its position. And a test came in four shapes, each with its own rules for sharing a line and for `not`.

L45 split the two jobs. A clause line names which declarations: a kind or a name, with `on` lines as alternatives. `where` holds every filter, and every filter is `key=value`: `is=`, `attribute=`, `return=`, `base=`, `declared_in=`, `parameters=` and `custom=` joined the existing keys. One grammar tests a symbol or a type in every value, with `|`, `any()`, `base()`, `not()` and `declared_in()`. `outside` became `not inside`, and `not` before a clause word negates the whole clause.

- `either` and `except` were removed. Alternatives are `on` lines, `|` and `or`; alternatives of several filters each are selectors joined by `|`. Exclusions are `not where` lines.
- `[A]` matched derived attributes, against 2.6. `attribute=A` is exact, and `attribute=any(A)` takes derived ones.
- A selector on a clause line or after `reference` is an error that suggests `where is=`. Allowing it is additive and can follow.
- `where not F` and `not where F` mean the same for one filter and differ for several. Both are valid, so no error catches the swap, and examples are the check.

Three amendments followed review (L56 to L58). A selector's name alone is a filter again, as in `where Infrastructure`, since `is=` before one name read as noise. A `where` line has no lines under it, since a second `where` line already holds as well. And a long value goes on lines that start with `|`, after a key's `=` that ends its line, so `selector QueryOperator = is=` lists its operators one per line.

The alternatives were to keep the clause line as a line of tests and add only keys, which left two shapes of test, and to make `where` a block under each clause line, which added a level of indentation to every filter.

### 5.17 Typesets beside selectors

A named list of types was a selector with one `is=` filter, as `selector DataAccess = is=any(…)|any(…)`. A selector is filters, a predicate over the subject where it is used. That made two problems. A selector can't go inside `<…>` or a parameter list, where the engine reads a type test from a string, so `IHandler<DataAccess>` had to list the types again. And a usage-defined set, such as the EF Core entities a `DbSet<T>` names, would have needed a selector whose body tests other declarations, against 2.2.

L65 added `typeset`: a named type test, a value. Its name goes wherever a type test goes, inside `<…>` and parameter lists too. Each idea has one home: a selector whose only filter is an `is=` of types is a warning (NOSFY007) that suggests the typeset, and a typeset's name alone after `where` is an error that suggests `is=`, so a name alone after `where` is always a selector's predicate (2.5).

The alternatives were to let selectors stand in type arguments, which gives a predicate over the subject a second reading as a set, and to accept `where Entity` for a typeset as a selector's name is accepted, which is shorter and hides which of the two it is. The second is open (spec section 13). The scan form (L70), as `typeset Entity = $T` with `on` lines under it, is a typeset found by scanning declarations. In it, `on` switches to the scanned declarations as it does under an effect (2.2), and the use site doesn't switch: `is=Entity` tests the subject. The scan indexes declarations once per compilation, and its pruning of referenced assemblies changes the cost, never the set (2.8).

### 5.18 Counterparts as a `require`

"Each session output kind has one view" and "each request has one handler" were first drafted as scans: a typeset of the kinds that have a view, and a `require` that each kind is in it. The rule then reads backwards, from the views to the kinds, and a scan can't say "at most one". L86 made `counterpart C` an occurrence, so the rule states its requirement of the declaration. L90 made `require` ask for at least one, and left "at most one" to `forbid multiple` (5.19).

C is read exactly, as after `base` (2.1): the occurrence word fixes what its operand tests, so no `any()` goes around it. The type variable in C is declared once, on the verb's line, and `of $T` switches to the declaration it binds to (2.2). An unindented `where` keeps one subject, the counterpart, and `on` keeps its meaning of a part's owner. A variable in a `where` line, which would let a filter declare a name another line uses, is NOSFY002 until a rule needs it.

The alternatives were `require counterpart` with `from` and `to` arms, which read as a relation with two subjects on one level; `base(X)` in the occurrence, which reads as "what X is based on"; and `any(C)`, a wrapper every counterpart rule would carry.

### 5.19 Duplicates as `forbid multiple`

"Exactly one" is two outcomes, none and many, and each wants its own message and fix. L90 split it: `require counterpart` reports none, and `forbid multiple` reports many. `forbid multiple` counts declarations, so its operand is a declaration test, as `on` takes, and `base` stays a filter (2.1): `forbid multiple base X` would have given `base` a second meaning under one word. `by` groups the declarations and is the one clause that binds type variables: the key is the variables in its test, and `_` leaves a position out. `by P` groups by a property's constant value, which replaces a bespoke unique-key analyzer for keys that types declare.

Both effects need every source type, so by default they report at the compilation's end (2.8). A rule costs nothing while typing, and a build reports everything. A project opts in to live mode for the IDE.

The alternatives were `forbid multiple counterpart C`, which needs an owning declaration that duplicates don't have; `by $T of base=…`, which repeats the variable and gives `of` a second meaning; a bare `$` with only `{key}`; and separate `none` and `many` messages on one `require counterpart`.

## 6. Trade-offs accepted on purpose

- **Longer verb lines.** `forbid reference System.Console` is one word longer than a form that infers the occurrence. The word buys 2.1. A default to references when the word is missing would make `forbid Repository` and `forbid name_prefix="I"` look alike again.
- **A clause and its filters take two lines.** `on property` and `where type=bool` are two lines, since a clause line names a declaration and `where` filters it. Filters share a line, so `where access=private not modifier=static|const` is one.
- **Indentation can still pick a subject.** A filter meant for the main subject and indented under a clause tests the clause's declaration instead, and compiles. Ordering catches the opposite slip (2.2); examples catch this one.
- **`where not` and `not where`.** The two differ in word order and mean different things for a line of several filters. Both are valid, so examples are the check.
- **`any()` where subtypes are wanted.** Rules that rely on subtypes need `any()`. Examples catch a missing one at build time, and NOSFY014 catches the generic case.
- **`modifier=` and `access=` follow different rules.** `modifier=static` doesn't hold for a const, while `access=private` holds for a field without a keyword. Modifiers are written when they apply and accessibility often isn't, so each test means what rules usually mean by it (5.14).
- **`base=` doesn't say class or interface.** A rule that cares adds `is=class` or `is=interface` beside it.
- **No sigil.** A declared name can clash with a C# name. The example runner reports a clash with a type or namespace it can see.
- **`declared_in=` is a key.** It is rare, and its spelling keeps it apart from `inside`.
- **Two languages in fixes.** ``add `[...]` `` holds C# and needs `global::`, while `remove attribute=` and the effect hold Nosfy names. `add access=internal` writes the C# keyword `internal`.
- **Examples by number.** `example 1` moves with a reorder. The `becomes` check catches it.
- **Ordered parameter lists.** `Name(.., A, .., B, ..)` means A before B. Two `parameters=` filters express "both, in any order".
- **No per-alternative locations.** Different locations for different references in one rule take separate cases.
- **Significant indentation.** Tabs are errors and a misaligned line is an error. In return, the language needs no braces or `end` lines, and parentheses keep a narrow role.
- **A minimal grammar with checks after parsing.** The grammar accepts some text that no author means, such as `inside not X` or an unindented `where` before a clause. Specific errors catch those instead of a larger grammar.
- **"Exactly one" takes two rules.** `require counterpart` asks for at least one, and `forbid multiple` for at most one. Each outcome has its own message. An opt-out attribute filtered under `of` covers a declaration that needs none.
- **Cross-type rules report at the end by default.** `require counterpart` and `forbid multiple` don't show while typing unless a project opts in to live mode (L90).
- **Spelled-out wildcards.** A lone `*` is an error. `any` says "everything" in words.

## 7. Extending the language

A procedure for adding a feature:

1. Write two or three real rules that need it, with examples, before choosing any syntax.
2. Look for an existing spelling in C#, Roslyn or `.editorconfig`. If one exists, use it with its meaning.
3. Decide the feature's subject. If it changes the subject, decide whether it is a clause word or a key that names a related symbol.
4. Write it as a `key=value` filter, or as a form of the symbol-test grammar (2.5).
5. Run the tests in section 4. Record each failure and its reason in the proposal.
6. Write the misreadings a C# developer is likely to make, and decide the error for each.
7. Add the feature to [spec.md](spec.md): syntax, meaning, example, edge cases, grammar production and diagnostics. Put open questions in its Unresolved section, and the decision in the [decision register](architecture.md#decision-register).
8. Add feature tests whose examples show the feature's matches and non-matches.
