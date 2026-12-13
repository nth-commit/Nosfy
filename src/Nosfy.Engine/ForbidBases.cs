using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>
        /// Reports a declaration with a base class or interface, at any depth, that a case
        /// forbids: once, at the base-list entry that brings it in, or at the name when no entry
        /// does, as for the base a record or an enum gets. {base} names the forbidden type, and
        /// the entry when the type comes in through it.
        /// </summary>
        private static void AnalyzeBases(SymbolAnalysisContext context, BaseRule[] rules)
        {
            var symbol = (INamedTypeSymbol)context.Symbol;
            if (!IsWrittenDeclaration(symbol) || symbol.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface) || symbol.Locations.IsEmpty)
            {
                return;
            }

            var place = Place.Of(symbol.Locations[0].SourceTree);
            foreach (var rule in rules)
            {
                // The first case that matches reports. The declaration's `in` starts at the declaration itself.
                foreach (var @case in rule.Cases)
                {
                    var forbidden = SymbolPredicate.BasesOf(symbol).FirstOrDefault(b => @case.Type(b, b.ContainingSymbol, null, null));
                    if (forbidden == null || !@case.Declaration(symbol, symbol, null, place))
                    {
                        continue;
                    }

                    var (location, entry) = EntryBringing(symbol, forbidden, context.Compilation, context.CancellationToken);
                    var shown = forbidden.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                    if (entry != null && !SymbolEqualityComparer.Default.Equals(entry, forbidden))
                    {
                        shown += ", through " + entry.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                    }

                    context.ReportDiagnostic(DiagnosticArguments.Create(@case.Descriptor, location ?? symbol.Locations[0], @case.Number, symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), shown, DescribeSite(symbol), name: DiagnosticArguments.NameOf(symbol)));
                    break;
                }
            }
        }

        /// <summary>
        /// The first base-list entry, across the partial declarations, that is <paramref name="type"/>
        /// or has it among its own bases, and the type the entry names; nulls when none does.
        /// </summary>
        private static (Location? Location, ITypeSymbol? Entry) EntryBringing(INamedTypeSymbol symbol, ITypeSymbol type, Compilation compilation, System.Threading.CancellationToken cancellationToken)
        {
            foreach (var reference in symbol.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(cancellationToken) is not BaseTypeDeclarationSyntax { BaseList: { } list } declaration)
                {
                    continue;
                }

                // Only a declaration that reports reaches here, so a model of its own costs little.
#pragma warning disable RS1030
                var model = compilation.GetSemanticModel(declaration.SyntaxTree);
#pragma warning restore RS1030
                foreach (var entry in list.Types)
                {
                    if (model.GetTypeInfo(entry.Type, cancellationToken).Type is { } named
                        && (SymbolEqualityComparer.Default.Equals(named, type) || SymbolPredicate.BasesOf(named).Contains(type, SymbolEqualityComparer.Default)))
                    {
                        return (entry.GetLocation(), named);
                    }
                }
            }

            return (null, null);
        }

        private sealed class BaseRule
        {
            public BaseRule(RuleDefinition rule, BaseCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public BaseCase[] Cases { get; }
        }

        /// <summary>`forbid base X`.</summary>
        private sealed class BaseCase
        {
            public BaseCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, SymbolTest type)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                Type = type;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Declaration { get; }

            /// <summary>X: tests a base type on its own.</summary>
            public SymbolTest Type { get; }
        }
    }
}
