# Names and files

## Name tests

```text
rule NAM001 "Interfaces start with I"
    require name_prefix="I" name_case=pascal_case
        on interface

rule NAM002 "Boolean properties read as questions"
    require name_prefix="Is"|"Has"|"Can" name_case=pascal_case
        on property
        where type=bool

rule NAM003 "No vague type names"
    forbid name_word="Manager"|"Helper"|"Util"|"Utils"
        on type
```

A name test is made of facets:

| Facet | Holds when the name |
|---|---|
| `name_prefix="P"` | Starts with `P` |
| `name_suffix="S"` | Ends with `S` |
| `name_case=C` | Has the capitalization `C`, once the prefix and suffix are removed. See [Capitalization](#capitalization) |
| `name_word="W"` | Has `W` as one of its words |

Each facet takes one value or alternatives separated by `|`: `name_prefix="Is"|"Has"`, `name_case=pascal_case|camel_case`. Docs and samples write a facet's key, its `=` and its value with nothing between them. An empty string is an error.

- The facets on one line join into one test of the name, so the prefix and suffix come off before the capitalization is checked. `name_prefix="I" name_case=pascal_case` accepts `IRepository` and rejects `Item`. In a selector, and across the `where` lines that test one subject, the facets of all the lines join, and a facet after `not` stands alone: `where not name_prefix="Legacy" not name_suffix="Old"` excludes names with either. Alternatives stay apart: `where name_prefix="I" or name_suffix="Service"` holds for a name with either.
- A name has at most one `name_prefix=`, `name_suffix=`, `name_case=` and `name_word=`. A second is an error that suggests putting the alternatives in one facet.
- A `require` with `name_word=` is an error, since no name can be derived from it. Use `name_word=` in a `forbid`, or require a `name_prefix=` or `name_suffix=`.
- As an [occurrence](rules.md#occurrences), name tests test the name a declaration writes, and `on` says which declarations. After `where` and in a selector, they test a symbol's simple name.

### Words

A name splits into words at underscores and other characters that are not letters or digits, around runs of digits, and at case changes:

| Name | Words |
|---|---|
| `OrderManagerFactory` | `Order`, `Manager`, `Factory` |
| `MAX_RETRIES` | `MAX`, `RETRIES` |
| `IOStream` | `IO`, `Stream` |
| `Http2Client` | `Http`, `2`, `Client` |

`name_word=` compares words ordinally.

`name_prefix=` and `name_suffix=` compare the text as written, so `forbid name_prefix="I"` holds for `Item`. Add a capitalization to compare words: `forbid name_prefix="I" name_case=pascal_case` holds for `IOrder` and not for `Item`.

### Capitalization

Each style is checked on the name with its prefix and suffix removed:

| Style | Rule | Example |
|---|---|---|
| `pascal_case` | Starts with a capital. No underscores. Two-letter acronyms may be all capitals (`IOStream`, `OrderID`). Longer ones may not, so `HTTPClient` fails and `HttpClient` passes | `OrderLine` |
| `camel_case` | As `pascal_case`, but starts with a small letter | `orderLine` |
| `all_upper` | Capitals and digits, in parts joined by single `_` | `ORDER_LINE` |
| `all_lower` | Small letters and digits, in parts joined by single `_` | `order_line` |
| `first_word_upper` | A capital, then small letters and digits only | `Orderline` |

An empty remainder satisfies every style, so `name_prefix="T" name_case=pascal_case` accepts `T`.

### {expected}

For `require` with name tests, `{expected}` is the name that would satisfy the rule: the name's words, recapitalized, with the prefix and suffix added when missing.

| Name | Test | {expected} |
|---|---|---|
| `MAX_RETRIES` | `name_case=pascal_case` | `MaxRetries` |
| `count` | `name_prefix="_" name_case=camel_case` | `_count` |
| `ORDER_ID` | `name_case=pascal_case` | `OrderId` |
| `OrderLine` | `name_case=all_lower` | `order_line` |
| `Item` | `name_prefix="I"` | `IItem` |
| `Has_lines` | `name_prefix="Is"\|"Has" name_case=pascal_case` | `HasLines` |
| `Paid` | `name_prefix="Is"\|"Has" name_case=pascal_case` | `IsPaid` |

- A two-letter word in capitals stays so in `pascal_case` and `camel_case` when the name has small letters (`IOStream`), and not otherwise (`ORDER_ID` gives `OrderId`).
- A name holds a prefix of its own when the prefix ends in a character that isn't a letter or digit, or a word of the name starts right after it. `Item` holds no prefix `"I"`, so it gives `IItem`. Likewise for a suffix.
- With alternatives, `{expected}` takes the alternative the name holds, or else the first. A derived fix offers one code action per alternative.
- `{expected}` in any other effect's message or fix title is an error, except in the title of a fix derived from `forbid name_prefix=` or `forbid name_suffix=`, where it is the name without the prefix or suffix. A `forbid name_case` or `forbid name_word=` has no derived fix.

### Which names are tested

Name tests, in `require` and `forbid`, test names the author chooses: namespaces (each part of a dotted name), types, enum members, methods, properties, fields, events, parameters (lambdas' included), type parameters, local functions and locals (`out var`, patterns, `foreach` and `catch` included).

They skip:

- an override's name, an interface member implementation's (explicit or not), and the parameters and type parameters of those
- constructors, destructors, operators, conversions and indexers
- extern members
- the implementation of a partial method or property
- a positional record's parameters, which name its properties
- discards
- a namespace that a referenced assembly also declares
- what the compiler or a generator produces

A declaration written in several places, such as a partial type, is tested once, at its first.

## Files

```text
rule FIL001 "Top-level types live in a file named after them"
    require file "{name}.cs"
        on type

selector Legacy
    is=type
    file="Legacy*.cs"
```

`file="G"` matches a document's file name, without its directories.

- `*` stands for any run of characters and `?` for one.
- `{name}` is the symbol's simple name without generic arity. Any other placeholder is an error.
- A `/` or `\` in `G` is an error.
- Names compare ordinally, case included, so `Ledger` in `ledger.cs` doesn't match `"{name}.cs"`.
- As a test, `file=` takes alternatives separated by `|`: `file="*.g.cs"|"*.Designer.cs"`. As an occurrence, it takes one glob.

What `file=` tests depends on where it is:

- **As an occurrence**, it tests the documents a top-level type is declared in. Nested types are skipped, so `on type` needs no `where not is=nested`. `forbid file "G"` reports each declaration of the type in a matching document, on the type's name there. `require file "F"` holds when any declaration of the type (partial types have several) is in a matching document, and reports the type's first declaration otherwise. `F` can't have wildcards, since `{expected}` is `F` with `{name}` filled in. A `require file` needs `on`. When kinds and selectors show that a rule's declarations include no type, a `file=` occurrence is an error.
- **In a `where` under `inside` and `not inside`**, including inside a selector used there, it tests the document the occurrence is written in: the document of the part of each declaration around it. A namespace or partial type declared in other documents too doesn't bring them along. So `forbid reference System.Console`, with `not inside any` and `where file="*Tests.cs"` under it, reports a use in `Order.cs` even when `OrderTests.cs` declares the same namespace.
- **Anywhere else**, it tests whether a declaration of the symbol is in a matching document. `forbid reference type` with `where Legacy`, and the `Legacy` selector above, reports uses of the types declared there. A symbol from a referenced assembly has no document, so it never matches.

The analyzer skips generated code, which includes documents that Roslyn treats as generated by their names, such as `*.g.cs` and `*.Designer.cs`. A `file=` occurrence there never reports.

The fix derived from `require file` renames the document. It is offered only when the document declares no other top-level type, since renaming it would move them too. `forbid file` has no derived fix.
