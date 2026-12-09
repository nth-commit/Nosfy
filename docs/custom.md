# Custom code

When a condition or fix can't be written in Nosfy, `custom` calls a C# method in the analyzers project. The method compiles into the analyzer, and examples run against it like any other condition or fix.

````text
rule MIN004 "Await tasks in async code"
    message "{member} blocks on {symbol}; await the task instead"

    forbid reference System.Threading.Tasks.Task<_>.Result or System.Threading.Tasks.Task.Wait
        where custom InAsyncCode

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

`custom Name` binds to a static method `Name` on the generated analyzer class. That class is `partial`, so the analyzers project adds to it in a file of its own. Its name is the header's namespace and the file's name: `Minimal.nosfy` with `namespace Contoso` gives `Contoso.Minimal`. See [Header](files.md#header). The method may have any accessibility.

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
| `Symbol` | The referenced symbol |
| `Syntax` | The name, or for a use without a name, the node that causes it, such as a `foreach` statement or the C# binary expression around an operator |
| `SemanticModel` | The semantic model of the reference's document |
| `Operation` | The innermost operation around `Syntax`: for `task.Result`, the property reference. Null in a declaration's signature |
| `Site` | The declaration the reference is written in or attached to, where `inside` starts. Lambdas are not declarations |
| `CancellationToken` | The analysis's cancellation token |

- A method that takes a `Reference` tests the occurrence itself, so it goes under `where`, as in `where custom InAsyncCode`. `where` belongs to a reference occurrence. Everywhere else a `custom` tests a symbol: under `reference`, in a selector, under `on`, `inside` and `outside`, and after `base`, `any`, `declared in` and `returns`.
- A method that takes an `ISymbol` under `reference` tests the referenced symbol. To join it to the reference's name, put `reference` alone under the verb, with the name and the `custom` on lines under it.
- A `custom` condition runs after the conditions beside it, whatever order they are written in, so it sees only symbols they accept. Two `custom` conditions keep their written order.

Here `IsObsolete` takes an `ISymbol` and tests the referenced symbol, beside its name:

```text
forbid
    reference System.Console
        custom IsObsolete
    inside method
```

These are errors (NOSFY003):

- No method of that name.
- No overload with one of the four signatures.
- More than one overload with one of the four signatures.
- A method that takes a `Reference` anywhere but under `where`.
- A method that takes an `ISymbol` under `where`.

### Narrowing

The analyzer looks up only the names a rule can match. A `custom` condition alone can match any name, so the analyzer then binds every name in the code. In a reference occurrence, a `custom` that no name narrows is a warning (NOSFY005).

A name narrows a `custom` when it is joined to it by AND: a symbol name, a pattern with a name in it, or a selector or `or` made only of such names. MIN004 above names `Task<_>.Result` and `Task.Wait`, so it binds only code that uses those names. A `custom` under `where` is narrowed by the reference's names.

## Custom fixes

```csharp
static Task<Document> Name(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
```

The method returns the changed document. Like other [actions](fixes.md#actions), it gets the diagnostic moved past what earlier actions in the fix changed. `custom AddControllerBase` in [samples/Architecture.nosfy](../samples/Architecture.nosfy) follows an `add [...]` in one fix.

The code fix provider is nested in the analyzer class. Only the code fix touches `Document`, so the compiler loads the analyzer without the Workspaces assembly. See [Where the code fix lives](fixes.md#where-the-code-fix-lives).
