# Package consumers

Analyzers projects that reference the packed Nosfy package, as a user's project does. Each builds the Minimal sample's rules, examples included, with warnings as errors. CI builds them after packing; restore fails on NU1608 if the package's Roslyn conflicts with the project's.

| Project | Roslyn |
|---|---|
| Default | None of its own: the package's `Microsoft.CodeAnalysis.CSharp` dependency |
| Plain | `Microsoft.CodeAnalysis.CSharp` 5.0.0 |
| Central | `Microsoft.CodeAnalysis.CSharp` 5.0.0, with central package management |
| OwnWorkspaces | `Microsoft.CodeAnalysis.CSharp` and `Microsoft.CodeAnalysis.CSharp.Workspaces` 5.0.0, so the package's Workspaces assemblies stay out |

To build them locally:

```bash
dotnet pack src/Nosfy -c Release -o artifacts/packages
```

```bash
dotnet build tests/PackageConsumers/Plain -p:NosfyVersion=<version of the packed Nosfy>
```

Restore keeps the package in `artifacts/consumer-packages`. Delete that folder after packing again at the same version.
