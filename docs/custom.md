# Custom code

When a condition or fix can't be written in Nosfy, `custom` calls a C# method in the analyzers project. The method compiles into the analyzer, and examples run against it like any other condition or fix.

````text
rule MIN004 "Await tasks in async code"
    message "{site} blocks on {target}; await the task instead"

    forbid System.Threading.Tasks.Task<_>.Result or System.Threading.Tasks.Task.Wait
        custom InAsyncCode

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
| `Site` | The declaration the reference is written in or attached to, where `in` starts. Lambdas are not declarations |
| `CancellationToken` | The analysis's cancellation token |

- A method that takes a `Reference` is valid only among a reference occurrence's conditions. Selectors and the operands of `in`, `to`, `derives`, `implements` and `returns` test a symbol on its own. An attribute occurrence's conditions test the declaration carrying it.
- A `custom` condition runs after the conditions beside it, whatever order they are written in, so it sees only symbols they accept. Two `custom` conditions keep their written order.

These are errors (NOSFY003):

- No method of that name.
- No overload with one of the four signatures.
- More than one overload with one of the four signatures.
- A method that takes a `Reference` where only a symbol is tested.

### Narrowing

The analyzer looks up only the names a rule can match. A `custom` condition alone can match any name, so the analyzer then binds every name in the code. In a reference occurrence, a `custom` that no name narrows is a warning (NOSFY005).

A name narrows a `custom` when it is joined to it by AND: a symbol name, a pattern with a name in it, or a selector or `or` made only of such names. MIN004 above names `Task<_>.Result` and `Task.Wait`, so it binds only code that uses those names.

## Custom fixes

```csharp
static Task<Document> Name(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
```

The method returns the changed document. Like other [actions](fixes.md#actions), it gets the diagnostic moved past what earlier actions in the fix changed. `custom AddControllerBase` in [samples/Architecture.nosfy](../samples/Architecture.nosfy) follows an `add attribute` in one fix.

The code fix provider is nested in the analyzer class. Only the code fix touches `Document`, so the compiler loads the analyzer without the Workspaces assembly. See [Where the code fix lives](fixes.md#where-the-code-fix-lives).
