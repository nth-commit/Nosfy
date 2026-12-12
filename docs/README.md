# Nosfy docs

| Doc | Covers |
|---|---|
| [Files and layout](files.md) | The header, aliases, target, packages, assemblies, preludes, indentation, lexical elements and the grammar notation |
| [Rules](rules.md) | Rule IDs, settings, message placeholders, effects, occurrences, `forbid`, `require`, type variables, references, conversions, diagnostic locations and cases |
| [Conditions](conditions.md) | Filters and `where` lines, values, symbol tests (`any()`, `base()`, `not()`, `declared_in()`), symbol names, type arguments, name resolution, patterns, parameter lists, kinds, modifiers, attributes, `base=`, `declared_in=`, `return=`, clauses (`on`, `inside`, `not inside`, `via`, `where`) and selectors |
| [Names and files](names-and-files.md) | Name facets (`prefix=`, `suffix=`, `word=`, `capitalization=`), `{expected}`, and `file=` |
| [Fixes](fixes.md) | Derived fixes, fix actions, templates, TODO markers and fix-all |
| [Examples](examples.md) | Rule, fix and selector examples, and when they run |
| [Custom code](custom.md) | `custom=` filters and `custom` fixes written in C# |
| [Errors](errors.md) | Diagnostic IDs and how the compiler treats mistakes |
| [Integration](integration.md) | Analyzers projects, use in an app or library, packaging, and standard analyzer tooling |
| [Architecture](architecture.md) | Scope, project layout, the build pipeline and the decision register |
| [Specification](spec.md) | The whole language in one document: lexical structure, declarations, effects, conditions, logic, messages, fixes, examples, grammar and required diagnostics |
| [Design principles](design-principles.md) | Why the language has its shape: principles, prior art, tests for new features, worked examples and accepted trade-offs |

Proposals are in [proposals](proposals): [`where` filters and type values](proposals/where-and-type-values.md), now implemented.

The syntax is in [nosfy.ebnf](../nosfy.ebnf). The rule sets in [samples](../samples) use most features, and their examples run in the tests. The examples of [EfCore.nosfy](../samples/EfCore.nosfy) need a NuGet restore of Entity Framework Core, so the tests only parse that file.
