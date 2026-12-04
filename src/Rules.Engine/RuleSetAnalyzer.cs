using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Rules.Engine
{
    /// <summary>
    /// Base class of every generated rule-set analyzer. The generated subclass passes
    /// its rules to the constructor; this class registers only the Roslyn callbacks
    /// those rules need.
    /// </summary>
    /// <remarks>
    /// Message format arguments, as the rules compiler numbers them:
    /// {0} symbol, {1} target, {2} site, {3} rule title.
    /// </remarks>
    public abstract class RuleSetAnalyzer : DiagnosticAnalyzer
    {
        private readonly ImmutableArray<RuleDefinition> _rules;

        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules)
        {
            _rules = rules;
            SupportedDiagnostics = rules.Select(r => r.Descriptor).ToImmutableArray();
        }

        public sealed override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }

        public sealed override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            var useRules = new List<(RuleDefinition Rule, Func<ISymbol, bool> Target)>();
            foreach (var rule in _rules)
            {
                if (rule.Effect is ForbidUse forbidUse)
                {
                    useRules.Add((rule, forbidUse.Target.Bind(context.Compilation)));
                }
            }

            if (useRules.Count > 0)
            {
                var bound = useRules.ToArray();
                context.RegisterSyntaxNodeAction(
                    c => AnalyzeName(c, bound),
                    SyntaxKind.IdentifierName,
                    SyntaxKind.GenericName);
            }
        }

        /// <summary>
        /// `forbid Target`: every simple name in source that binds to a matching symbol. The
        /// diagnostic goes on the name, so `System.DateTime.Now` reports at `Now`.
        /// </summary>
        private static void AnalyzeName(
            SyntaxNodeAnalysisContext context,
            (RuleDefinition Rule, Func<ISymbol, bool> Target)[] rules)
        {
            var name = (SimpleNameSyntax)context.Node;
            if (name is IdentifierNameSyntax { IsVar: true })
            {
                // `var` names the inferred type; the code doesn't spell it out.
                return;
            }

            var symbol = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol;
            if (symbol == null || symbol.Kind == SymbolKind.Namespace)
            {
                return;
            }

            string? site = null;
            foreach (var (rule, target) in rules)
            {
                if (!target(symbol))
                {
                    continue;
                }

                site ??= DescribeSite(context.SemanticModel.GetEnclosingSymbol(name.SpanStart, context.CancellationToken));
                var display = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                context.ReportDiagnostic(Diagnostic.Create(
                    rule.Descriptor, name.GetLocation(), display, display, site, rule.Title));
            }
        }

        private static string DescribeSite(ISymbol? symbol)
        {
            while (symbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction })
            {
                symbol = symbol.ContainingSymbol;
            }

            if (symbol is IMethodSymbol { AssociatedSymbol: { } associated })
            {
                symbol = associated;
            }

            return symbol?.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat) ?? "<unknown>";
        }
    }
}
