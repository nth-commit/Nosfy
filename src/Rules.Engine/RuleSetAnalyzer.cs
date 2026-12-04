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
        private readonly ImmutableArray<SymbolPredicate> _filters;

        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules)
            : this(rules, ImmutableArray<SymbolPredicate>.Empty)
        {
        }

        /// <param name="filters">The rule set's filters, made with <see cref="SymbolPredicate.Filter"/>.</param>
        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules, ImmutableArray<SymbolPredicate> filters)
        {
            _rules = rules;
            _filters = filters;
            SupportedDiagnostics = rules.Select(r => r.Descriptor).ToImmutableArray();
        }

        public sealed override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }

        /// <summary>
        /// The filter named <paramref name="name"/>, bound to <paramref name="compilation"/>, as a
        /// test of a symbol on its own; null when the rule set has no such filter. The example
        /// runner checks filter examples with it.
        /// </summary>
        public Func<ISymbol, bool>? GetFilter(string name, Compilation compilation) =>
            _filters.OfType<SymbolPredicate.FilterPredicate>().FirstOrDefault(f => f.Name == name)?.Bind(compilation);

        public sealed override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            // One binding for every rule, so each filter resolves its names once.
            var binding = new SymbolPredicate.Binding(context.Compilation);
            var useRules = new List<UseRule>();
            foreach (var rule in _rules)
            {
                if (rule.Effect is ForbidUse forbidUse)
                {
                    useRules.Add(new UseRule(rule, forbidUse.Target.Bind(binding), forbidUse.Target.UsesScope));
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
        private static void AnalyzeName(SyntaxNodeAnalysisContext context, UseRule[] rules)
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
            ISymbol? scope = null;
            var scopeFound = false;
            foreach (var (rule, target, usesScope) in rules)
            {
                if (usesScope && !scopeFound)
                {
                    scope = DeclarationAround(context.SemanticModel, name, context.CancellationToken);
                    scopeFound = true;
                }

                if (!target(symbol, scope))
                {
                    continue;
                }

                site ??= DescribeSite(context.SemanticModel.GetEnclosingSymbol(name.SpanStart, context.CancellationToken));
                var display = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                context.ReportDiagnostic(Diagnostic.Create(
                    rule.Descriptor, name.GetLocation(), display, display, site, rule.Title));
            }
        }

        /// <summary>
        /// The innermost declaration that <paramref name="node"/> is written in, or attached to:
        /// a parameter's type belongs to the parameter, a field's type to the field, a base type
        /// to the type that lists it. Lambdas are not declarations, so a reference in a lambda
        /// belongs to the member around it.
        /// </summary>
        public static ISymbol? DeclarationAround(SemanticModel model, SyntaxNode node, System.Threading.CancellationToken cancellationToken)
        {
            for (var current = node.Parent; current != null; current = current.Parent)
            {
                var declared = current switch
                {
                    // `int a, b;`: the type belongs to the first variable.
                    VariableDeclarationSyntax { Variables.Count: > 0 } declaration => model.GetDeclaredSymbol(declaration.Variables[0], cancellationToken),
                    AccessorDeclarationSyntax => null,
                    MemberDeclarationSyntax or VariableDeclaratorSyntax or ParameterSyntax or TypeParameterSyntax
                        or LocalFunctionStatementSyntax or CatchDeclarationSyntax => model.GetDeclaredSymbol(current, cancellationToken),
                    _ => null,
                };

                if (declared != null)
                {
                    return declared;
                }
            }

            // Top-level statements, for one: the synthesized entry point.
            return model.GetEnclosingSymbol(node.SpanStart, cancellationToken);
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
    
        /// <summary>A `forbid` rule bound to a compilation. A plain class, since netstandard2.0 lacks what records need.</summary>
        private sealed class UseRule
        {
            public UseRule(RuleDefinition rule, SymbolTest target, bool usesScope)
            {
                Rule = rule;
                Target = target;
                UsesScope = usesScope;
            }

            public RuleDefinition Rule { get; }

            public SymbolTest Target { get; }

            public bool UsesScope { get; }

            public void Deconstruct(out RuleDefinition rule, out SymbolTest target, out bool usesScope)
            {
                rule = Rule;
                target = Target;
                usesScope = UsesScope;
            }
        }
    }
}
