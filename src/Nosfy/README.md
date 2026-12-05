# Nosfy

Nosfy is a declarative language for writing Roslyn analyzers as rules. A `.nosfy` file holds a rule set: diagnostics, the code they flag, fixes, and examples. A source generator compiles each file into a `DiagnosticAnalyzer` and `CodeFixProvider`. The examples run on every build, and double as documentation and tests.

```text
rule MIN001 "Read the time through TimeProvider"
    forbid System.DateTime.Now or System.DateTime.UtcNow

    example ```
        public class Clock
        {
            public System.DateTime Read() => System.DateTime.[|Now|];
        }
        ```
```

## Use

Create a `netstandard2.0` class library for your analyzers, reference this package, and add `.nosfy` files to it:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Nosfy" Version="1.0.0-beta.*" PrivateAssets="all" />
  </ItemGroup>

</Project>
```

Reference the library as an analyzer from each project it checks:

```xml
<ProjectReference Include="../MyApp.Analyzers/MyApp.Analyzers.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

Building the analyzers project needs the .NET 10 SDK or later, which runs the examples.

See the [README](https://github.com/nth-commit/Nosfy#readme) and the [docs](https://github.com/nth-commit/Nosfy/tree/main/docs) for the language.

Nosfy is licensed under the [GNU General Public License v3.0](https://github.com/nth-commit/Nosfy/blob/main/LICENSE).
