# Integration

An analyzers project is a `netstandard2.0` class library that references the Nosfy package. Each `.nosfy` file in it is a rule set, and compiles to one analyzer in the library's assembly. Projects use the library as an analyzer, by project reference or as a NuGet package.

Each commit to `main` publishes a prerelease of the package, versioned `1.0.0-beta.<n>`.

## Requirements

| To | Needs |
|---|---|
| Build an analyzers project from the package | The .NET 10 SDK or later. An SDK from 9.0.300 works when the .NET 10 runtime is installed, since the example runner runs on it |
| Build an analyzers project from a checkout | The .NET 11 SDK. Nosfy's compiler uses C# preview union types |
| Use a built analyzers project | A C# compiler that ships Roslyn 4.14 or later: .NET SDK 9.0.300 or later, or Visual Studio 17.14 or later |

## An analyzers project

```xml
<!-- MyApp.Analyzers/MyApp.Analyzers.csproj -->
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Nosfy" Version="1.0.0-beta.*" PrivateAssets="all" />
  </ItemGroup>

</Project>
```

Put `.nosfy` files anywhere in the project. The package:

- adds every `**/*.nosfy` file as an `AdditionalFiles` item;
- runs the Nosfy compiler as a source generator, which writes one analyzer class per file;
- adds Nosfy's engine source to the library, through the same generator, so the analyzer is one assembly with no dependencies beyond Roslyn. The source is generated code, so the project's own analyzers and code style rules skip it. It is null-safe, and compiles with nullable checking on whatever the project's `Nullable` setting;
- brings in `Microsoft.CodeAnalysis.CSharp` 4.14.0, private to the library, and references the Workspaces assemblies it carries, at the same version;
- runs the [examples](examples.md) after each build.

### A newer Roslyn

The analyzers project may reference a newer Roslyn than 4.14, up to the compiler that loads the analyzer. Reference `Microsoft.CodeAnalysis.CSharp` at that version:

```xml
<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.3.0" PrivateAssets="all" />
```

The code fix compiles against the Workspaces assemblies that the package carries, at 4.14.0. The package references them at build time and doesn't depend on `Microsoft.CodeAnalysis.CSharp.Workspaces`, which requires exactly its own version of the other Roslyn packages. So restore doesn't hold `Microsoft.CodeAnalysis.CSharp` at 4.14.0 or warn NU1608. A code fix built against Workspaces 4.14 loads with any newer Workspaces.

To use newer Workspaces APIs in a [`custom`](custom.md) fix, reference `Microsoft.CodeAnalysis.CSharp.Workspaces` too, at the same version as `Microsoft.CodeAnalysis.CSharp`. The project then compiles against its own Workspaces, and the package's assemblies stay out.

The example runner loads the analyzer with Roslyn 5.12.0, so it runs an analyzer built against that version or an older one. An analyzer built against a newer one fails with NOSFY013, which names both versions. The engine compiles against Roslyn 4.12 or later, so an analyzers project can use any Roslyn from 4.12 to 5.12.

The package is about 33 MB. Most of it is the reference assemblies that the example runner compiles examples against. The Workspaces assemblies are about 3 MB of it, and NuGet's libraries, which restore [`package`](files.md#packages) items, about 2 MB.

### From a checkout

To build Nosfy from source with the analyzers project, add this repository to yours, for example as a git submodule, and import its targets in place of the package reference:

```xml
<Import Project="../nosfy/build/Nosfy.targets" />
```

The import builds the compiler and the example runner from source, so it needs the .NET 11 SDK. It references the Roslyn packages itself, at `NosfyRoslynVersion`. With central package management (`ManagePackageVersionsCentrally`), it references them without versions: add `PackageVersion` entries for `Microsoft.CodeAnalysis.CSharp` and `Microsoft.CodeAnalysis.CSharp.Workspaces` to `Directory.Packages.props`, at 4.14.0 or another version no newer than the oldest compiler that loads the analyzer. A `NosfyRoslynVersion` the project sets overrides those entries.

### Properties

| Property | Default | Meaning |
|---|---|---|
| `RunRuleExamples` | `true` | Set to `false` to skip the example runner |
| `NosfyRoslynVersion` | `4.14.0` | From a checkout, the Roslyn packages' version. With central package management, it applies only when set. An analyzer must not reference a newer Roslyn than the compiler that loads it |
| `RootNamespace` | The project's | The analyzer's namespace for a `.nosfy` file without a `namespace` header |
| `LangVersion` | `latest` | Set only when the project doesn't set it. The engine needs a newer C# than `netstandard2.0`'s default, 7.3 |

Nosfy suppresses RS1038, since the code fix shares the analyzer's assembly. It adds it to `NoWarn` just before compiling, so a project that sets `NoWarn` without `$(NoWarn)` keeps it. RS2008 (analyzer release tracking) doesn't report on the generated rules, so Nosfy leaves it alone: it reports only on an analyzer written by hand in the project. See [Where the code fix lives](fixes.md#where-the-code-fix-lives).

## In an app

Reference the analyzers project from each project it checks, as an analyzer:

```xml
<ItemGroup>
  <ProjectReference Include="../MyApp.Analyzers/MyApp.Analyzers.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
</ItemGroup>
```

To apply it to every project in a repository, put the reference in `Directory.Build.props`, with a condition that leaves out the analyzers project itself.

[samples/Minimal](../samples/Minimal) has an analyzers project and an app that uses it.

### Live analysis

`require counterpart` and `forbid multiple` need every type in the project, so by default they report at the end of a compilation: in `dotnet build`, in CI, and in an IDE with full solution analysis, but not while typing. To report them while typing, set `NosfyLiveAnalysis` in the projects the analyzer checks and make it visible to analyzers. Each edit then costs one walk over the project's types.

```xml
<!-- Directory.Build.props -->
<PropertyGroup>
  <NosfyLiveAnalysis Condition="'$(BuildingInsideVisualStudio)' == 'true' or '$(DesignTimeBuild)' == 'true'">true</NosfyLiveAnalysis>
</PropertyGroup>
<ItemGroup>
  <CompilerVisibleProperty Include="NosfyLiveAnalysis" />
</ItemGroup>
```

The condition limits live mode to the IDE, since an analyzer has no reliable signal of its own that it runs there. See [Effects that need every source type](spec.md#58-effects-that-need-every-source-type).

## In a library, as a NuGet package

Pack the analyzers project's assembly into `analyzers/dotnet/cs`, with no dependencies:

```xml
<!-- MyLibrary.Analyzers/MyLibrary.Analyzers.csproj -->
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <Version>1.0.0</Version>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <SuppressDependenciesWhenPacking>true</SuppressDependenciesWhenPacking>
    <DevelopmentDependency>true</DevelopmentDependency>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Nosfy" Version="1.0.0-beta.*" PrivateAssets="all" />
    <None Include="$(OutputPath)$(AssemblyName).dll"
          Pack="true"
          PackagePath="analyzers/dotnet/cs"
          Visible="false" />
  </ItemGroup>

</Project>
```

```bash
dotnet pack MyLibrary.Analyzers
```

Consumers reference the package like any analyzer package:

```xml
<PackageReference Include="MyLibrary.Analyzers" Version="1.0.0" PrivateAssets="all" />
```

`DevelopmentDependency` and `PrivateAssets="all"` keep the analyzers out of the consumer's own package dependencies. A library's users can add the package to get rules for using the library correctly. A library can also pack the analyzers' assembly into its own package, under `analyzers/dotnet/cs`, so its users get the rules with the library.

## Standard analyzer tooling

A Nosfy rule is an ordinary Roslyn diagnostic. Everything that works on analyzers works on it.

| To | Use |
|---|---|
| Change a rule's severity | `.editorconfig`: `dotnet_diagnostic.MIN001.severity = error` |
| Change a rule set's severity | `.editorconfig`: `dotnet_analyzer_diagnostic.category-Contoso.Minimal.severity = warning`. The category is the [rule's `category`](rules.md#settings), by default the analyzer's full class name |
| Turn a rule off | `.editorconfig`: `dotnet_diagnostic.MIN001.severity = none` |
| Fail the build on warnings | `<WarningsAsErrors>MIN001</WarningsAsErrors>` or `TreatWarningsAsErrors` |
| Suppress one occurrence | `#pragma warning disable MIN001`, or `[SuppressMessage("Contoso.Minimal", "MIN001")]` |
| Suppress existing occurrences in bulk | A `DiagnosticSuppressor`. Nosfy keeps a rule's ID, location and message stable, so a baseline can match them |
| Fix code | The IDE's light bulb shows each rule's [fixes](fixes.md). Fix-all applies a fix across a document, project or solution, except for renames |
| See a rule's description | `because` and `help` fill the descriptor's description and help link. See [Settings](rules.md#settings) |

### Alongside hand-written analyzers

An analyzers project built with Nosfy is an ordinary analyzer project. Hand-written `DiagnosticAnalyzer`, `CodeFixProvider` and `DiagnosticSuppressor` classes in it compile into the same assembly, and consumers get them through the same reference. Write the rules that fit Nosfy in `.nosfy` files and the rest in C#.

A `.nosfy` rule can also call C# for one condition or fix. See [Custom code](custom.md).
