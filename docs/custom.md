# Custom code

When a condition or fix can't be written in Nosfy, `custom=` or `custom` calls a C# method in the analyzers project. The method compiles into the analyzer, and examples run against it like any other condition or fix.

````text
rule MIN004 "Await tasks in async code"
    message "{member} blocks on {symbol}; await the task instead"

    forbid reference System.Threading.Tasks.Task<_>.Result|System.Threading.Tasks.Task.Wait
        where custom=InAsyncCode

    fix "Await the task"
        custom AwaitTask
````

```csharp
namespace Contoso
{
    partial class Minimal
    {
        private static bool InAsyncCode(Reference reference) =>
            reference.SemanticModel.GetEnclosingSymbol(reference.Syntax.SpanStart, reference.CancellationToken)
                is IMethodSymbol { IsAsync: true };

        private static async Task<Document> AwaitTask(
            Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
        {
            // ...
        }
    }
}
```

The full example is [samples/Minimal/Rules](../samples/Minimal/Rules/BlockingCalls.cs).

## The class

`custom=Name` in a filter, and `custom Name` in a fix, bind to a static method `Name` on the generated analyzer class. That class is `partial`, so the analyzers project adds to it in a file of its own. Its name is the header's namespace and the file's name: `Minimal.nosfy` with `namespace Contoso` gives `Contoso.Minimal`. See [Header](files.md#header). The method may have any accessibility.

## Custom conditions

The method's signature decides what it tests:

| Signature | Tests |
|---|---|
| `static bool Name(ISymbol symbol)` | A symbol |
| `static Func<ISymbol, bool> Name(Compilation compilation)` | A symbol, with setup |
| `static bool Name(Reference reference)` | A reference |
| `static Func<Reference, bool> Name(Compilation compilation)` | A reference, with setup |

A setup method runs once per compilation, for work such as looking up a type, and returns the test.

`Nosfy.Engine.Reference` describes one [reference](rules.md#what-counts-as-a-reference):

| Member | Value |
|---|---|
| `Symbol` | The referenced symbol, or the one a `nameof` names |
| `Syntax` | The name, or for a use without a name, the node that causes it, such as a `foreach` statement or the C# binary expression around an operator. For a `nameof`, the whole `nameof(…)` |
| `SemanticModel` | The semantic model of the reference's document |
| `Operation` | The innermost operation around `Syntax`: for `task.Result`, the property reference. Null in a declaration's signature |
| `Site` | The declaration the reference is written in or attached to, where `inside` starts. Lambdas are not declarations |
| `CancellationToken` | The analysis's cancellation token |

### StringContent

`Nosfy.Engine.StringContent` describes one line of a string that [`forbid string_content`](rules.md#string-content) tests. A method takes it as `static bool Name(StringContent content)`, or as a setup method that returns a `Func<StringContent, bool>`:

| Member | Value |
|---|---|
| `Line` | The line, escapes applied, without the whitespace at its ends. Each hole is one `StringContent.Hole` character |
| `Holes` | The line's holes, as `InterpolationSyntax`, in order |
| `Syntax` | The whole string: a literal, an interpolated string, or such joined by `+` |
| `Operation` | The string's operation. Null where it has none |
| `Location` | Where the rule reports: the literal, or the text part, that the line starts in |
| `SemanticModel` | The semantic model of the string's document |
| `CancellationToken` | The analysis's cancellation token |

```csharp
// A GFM delimiter row, such as --|:-:, which a glob can't say exactly.
private static bool DelimiterRow(StringContent content) =>
    content.Line.Contains('-') && content.Line.All(c => c is '|' or '-' or ':' or ' ');
```

`custom=Name` is a [filter](conditions.md#filters), and picks its subject from the method's parameter type. Each position accepts a set of types:

| Position | Accepts |
|---|---|
| The line of `forbid reference` or `forbid nameof` and an unindented `where` under it | `ISymbol`, `Reference` |
| An unindented `where` under `forbid string_content` | `StringContent` |
| The line of `forbid conversion` and an unindented `where` under it | `ISymbol` |
| A `where` under `on`, `inside`, `not inside`, `via`, `not via` | `ISymbol` |
| An unindented `where` of a declaration part | `ISymbol` |
| A selector | `ISymbol` |

- A method that takes a `Reference` tests the occurrence itself, so it goes in a `where` of a reference: `where custom=InAsyncCode`.
- A method that takes an `ISymbol` tests the subject of its position: in an unindented `where` of a reference, the referenced symbol; under a clause, the clause's declaration.
- `custom=Name` resolves to exactly one overload among the types its position accepts. Overloads for both `ISymbol` and `Reference`, where the position accepts both, are an error.
- A `custom=` that takes a `Reference` can't be a side of `or`, since the analyzer couldn't narrow it by name. It may follow `not`.
- A `custom=` filter runs after the filters beside it, whatever order they are written in, so it sees only symbols they accept. Two `custom=` filters keep their written order.

Here `IsObsolete` takes an `ISymbol` and tests the referenced symbol, beside its name:

```text
forbid reference System.Console
    inside method
    where custom=IsObsolete
```

These are errors (NOSFY003):

- No method of that name.
- No overload with one of the four signatures.
- More than one overload with one of the signatures its position accepts.
- A method that takes a `Reference` in a position that accepts only `ISymbol`. The message says what the position tests, as in `'custom=InAsync' takes a Reference; a selector tests a symbol, so it takes an ISymbol`.
- A method that takes a `Reference` as a side of `or`.

### Narrowing

The analyzer looks up only the names a rule can match. A `custom=` filter alone can match any name, so the analyzer then binds every name in the code. In a reference occurrence, a `custom=` that no name narrows is a warning (NOSFY005).

A `custom=` is narrowed by the names on the reference's line and by the filters ANDed with it: a symbol name, a pattern with a name in it, or a selector or `|` made only of such names. MIN004 above names `Task<_>.Result` and `Task.Wait`, so it binds only code that uses those names.

## Custom fixes

```csharp
static Task<Document> Name(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
```

The method returns the changed document. Like other [actions](fixes.md#actions), it gets the diagnostic moved past what earlier actions in the fix changed. `custom AddControllerBase` in [samples/Architecture.nosfy](../samples/Architecture.nosfy) follows an ``add `[...]` `` in one fix.

The code fix provider is nested in the analyzer class. Only the code fix touches `Document`, so the compiler loads the analyzer without the Workspaces assembly. See [Where the code fix lives](fixes.md#where-the-code-fix-lives).
