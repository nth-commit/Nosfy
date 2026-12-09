# Names and files

## Name tests

```text
effect
    require prefix "I" case pascal
    when interface

effect
    require prefix ("Is" or "Has" or "Can") case pascal
    when
        property
        returns bool

effect
    forbid word ("Manager" or "Helper" or "Util" or "Utils")
    when type
```

| Test | Holds when the name |
|---|---|
| `prefix "P"` | Starts with `P` |
| `suffix "S"` | Ends with `S` |
| `case pascal \| camel \| upper_snake \| lower_snake` | Has that case, once the prefix and suffix are removed |
| `word "W"` | Has `W` as one of its words |

`prefix`, `suffix` and `word` take one string or a set: `("Is" or "Has")`. An empty string is an error.

- Name tests side by side (on one line, or on the lines of one list) join into one test of the name, so the prefix and suffix come off before the case is checked. `prefix "I" case pascal` accepts `IRepository` and rejects `Item`.
- A name has at most one `prefix`, `suffix`, `case` and `word`. A second is an error.
- As an [occurrence](rules.md#occurrences), name tests test the name a declaration writes. Anywhere else, such as in a selector or under `not`, they test a symbol's simple name.

### Words

A name splits into words at underscores and other characters that are not letters or digits, around runs of digits, and at case changes:

| Name | Words |
|---|---|
| `OrderManagerFactory` | `Order`, `Manager`, `Factory` |
| `MAX_RETRIES` | `MAX`, `RETRIES` |
| `IOStream` | `IO`, `Stream` |
| `Http2Client` | `Http`, `2`, `Client` |

`word` compares words ordinally.

`prefix` and `suffix` compare the text as written, so `forbid prefix "I"` holds for `Item`. Add a case to compare words: `forbid prefix "I" case pascal` holds for `IOrder` and not for `Item`.

### Cases

Each case is checked on the name with its prefix and suffix removed:

| Case | Rule |
|---|---|
| `pascal` | Starts with a capital. No underscores. Two-letter acronyms may be all capitals (`IOStream`, `OrderID`); longer ones may not (`HttpClient`, not `HTTPClient`) |
| `camel` | As `pascal`, but starts with a small letter |
| `upper_snake` | Capitals and digits, in parts joined by single `_` |
| `lower_snake` | Small letters and digits, in parts joined by single `_` |

An empty remainder satisfies every case, so `prefix "T" case pascal` accepts `T`.

### {expected}

For `require` with name tests, `{expected}` is the name that would satisfy the rule: the name's words, recased, with the prefix and suffix added when missing.

| Name | Test | {expected} |
|---|---|---|
| `MAX_RETRIES` | `case pascal` | `MaxRetries` |
| `count` | `prefix "_" case camel` | `_count` |
| `ORDER_ID` | `case pascal` | `OrderId` |
| `Item` | `prefix "I"` | `IItem` |
| `Has_lines` | `prefix ("Is" or "Has") case pascal` | `HasLines` |
| `Paid` | `prefix ("Is" or "Has") case pascal` | `IsPaid` |

- A two-letter word in capitals stays so in pascal and camel case when the name has small letters (`IOStream`), and not otherwise (`ORDER_ID` gives `OrderId`).
- A name holds a prefix of its own when the prefix ends in a character that isn't a letter or digit, or a word of the name starts right after it. `Item` holds no prefix `"I"`, so it gives `IItem`. Likewise for a suffix.
- With a set, `{expected}` takes the alternative the name holds, or else the first. A derived fix offers one code action per alternative.
- `{expected}` in any other effect's message or fix title is an error, except in the title of a fix derived from `forbid prefix` or `forbid suffix`, where it is the name without the prefix or suffix.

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
effect
    require file "{name}.cs"
    when
        type
        not nested

selector Legacy
    file "Legacy*.cs"
```

`file "G"` matches a document's file name, without its directories.

- `*` stands for any run of characters and `?` for one.
- `{name}` is the symbol's simple name without generic arity. Any other placeholder is an error.
- A `/` or `\` in `G` is an error.
- Names compare ordinally, case included, so `Ledger` in `ledger.cs` doesn't match `"{name}.cs"`.

What `file` tests depends on where it is:

- **As an occurrence**, it tests the documents a top-level type is declared in. `forbid file "G"` reports each declaration of the type in a matching document, on the type's name there. `require file "F"` holds when any declaration of the type (partial types have several) is in a matching document, and reports the type's first declaration otherwise. `F` can't have wildcards, since `{expected}` is `F` with `{name}` filled in. When kind keywords and selectors show that a rule's declarations include no type, a `file` occurrence is an error.
- **In `in` and `to`**, including inside a selector used there, it tests the document the occurrence is written in: the document of the part of each declaration around it. A namespace or partial type declared in other documents too doesn't bring them along, so `restrict System.Console` with `to file "*Tests.cs"` reports a use in `Order.cs` even when `OrderTests.cs` declares the same namespace.
- **Anywhere else**, it tests whether a declaration of the symbol is in a matching document. `forbid Legacy`, with the `Legacy` selector above, reports uses of the types declared there. A symbol from a referenced assembly has no document, so it never matches.

The analyzer skips generated code, which includes documents that Roslyn treats as generated by their names, such as `*.g.cs` and `*.Designer.cs`. A `file` occurrence there never reports.

The fix derived from `require file` renames the document. It is offered only when the document declares no other top-level type, since renaming it would move them too. `forbid file` has no derived fix.
