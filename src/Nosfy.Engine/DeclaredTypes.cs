using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>The kinds whose type `type C` tests.</summary>
        private const SymbolKinds Holding = SymbolKinds.Property | SymbolKinds.Fields | SymbolKinds.Event | SymbolKinds.Parameter | SymbolKinds.Locals;

        /// <summary>The kinds whose return type `return C` tests.</summary>
        private const SymbolKinds Returning = SymbolKinds.Method | SymbolKinds.LocalFunction | SymbolKinds.Delegate;

        /// <summary>Analyzes each declaration whose syntax can declare a kind one of the cases tests.</summary>
        private static void RegisterDeclaredTypes(CompilationStartAnalysisContext context, DeclaredTypeRule[] rules)
        {
            var kinds = rules.SelectMany(r => r.Cases).Aggregate(SymbolKinds.None, (all, c) => all | (c.Kinds & (c.Returns ? Returning : Holding)));
            var syntaxKinds = Names.DeclaringKinds.Where(k => (Names.KindsDeclaredBy(k) & kinds) != 0).ToArray();
            if (syntaxKinds.Length > 0)
            {
                var compilation = context.Compilation;
                context.RegisterSyntaxNodeAction(c => AnalyzeDeclaredTypes(c, compilation, rules), syntaxKinds);
            }
        }

        /// <summary>
        /// Reports the type a declaration writes, once at the whole type syntax: for a field or
        /// local of several variables, and for a deconstruction, the first of them reports for all.
        /// </summary>
        private static void AnalyzeDeclaredTypes(SyntaxNodeAnalysisContext context, Compilation compilation, DeclaredTypeRule[] rules)
        {
            if (SharesType(context.Node))
            {
                return;
            }

            var symbols = Names.Declared(context.Node, context.SemanticModel, context.CancellationToken)
                .Where(d => Names.IsChosen(d.Symbol, d.Identifier, compilation))
                .Select(d => d.Symbol)
                .Concat(OthersSharingType(context.Node, context.SemanticModel, context.CancellationToken))
                .ToList();
            if (symbols.Count == 0)
            {
                return;
            }

            var place = Place.Of(context.Node.SyntaxTree);
            foreach (var rule in rules)
            {
                foreach (var @case in rule.Cases)
                {
                    if (TypeSyntaxOf(context.Node, @case.Returns) is not { } written)
                    {
                        continue;
                    }

                    // The first case that matches reports. The declaration's `in` starts at the declaration itself.
                    var symbol = symbols.FirstOrDefault(s => (SymbolKindsOf.Symbol(s) & (@case.Returns ? Returning : Holding)) != 0
                        && @case.Declaration(s, s, null, place)
                        && @case.Holds(s, s, null, place) != @case.Require);
                    if (symbol == null)
                    {
                        continue;
                    }

                    var type = (@case.Returns ? SymbolPredicate.Returned(symbol) : SymbolPredicate.Held(symbol)).FirstOrDefault();
                    var shown = type?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) ?? written.ToString();
                    context.ReportDiagnostic(DiagnosticArguments.Create(@case.Descriptor, written.GetLocation(), @case.Number, DescribeDeclaration(symbol), shown, DescribeSite(symbol), @case.Require ? @case.Target : "", symbol.Name));
                    break;
                }
            }
        }

        /// <summary>
        /// The type syntax a declaration writes: the type it holds, or with <paramref name="returns"/>
        /// the type it returns. Null where it writes none, as a lambda's parameter without a type.
        /// </summary>
        private static TypeSyntax? TypeSyntaxOf(SyntaxNode node, bool returns) => returns
            ? node switch
            {
                MethodDeclarationSyntax method => method.ReturnType,
                LocalFunctionStatementSyntax function => function.ReturnType,
                DelegateDeclarationSyntax @delegate => @delegate.ReturnType,
                _ => null,
            }
            : node switch
            {
                PropertyDeclarationSyntax property => property.Type,
                EventDeclarationSyntax @event => @event.Type,
                VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } => declaration.Type,
                ParameterSyntax parameter => parameter.Type,
                ForEachStatementSyntax forEach => forEach.Type,
                CatchDeclarationSyntax @catch => @catch.Type,
                SingleVariableDesignationSyntax designation => DesignationOwner(designation) switch
                {
                    DeclarationExpressionSyntax expression => expression.Type,
                    DeclarationPatternSyntax pattern => pattern.Type,
                    _ => null,
                },
                _ => null,
            };

        /// <summary>The expression or pattern a designation's type belongs to, through the parentheses of a deconstruction.</summary>
        private static SyntaxNode? DesignationOwner(SyntaxNode designation)
        {
            var node = designation.Parent;
            while (node is ParenthesizedVariableDesignationSyntax)
            {
                node = node.Parent;
            }

            return node;
        }

        /// <summary>Whether another variable before this one writes the same type syntax, and so reports for it.</summary>
        private static bool SharesType(SyntaxNode node) => node switch
        {
            VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } declarator => declaration.Variables[0] != declarator,
            SingleVariableDesignationSyntax designation when DesignationOwner(designation) is DeclarationExpressionSyntax owner =>
                owner.Designation.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>().First() != designation,
            _ => false,
        };

        /// <summary>The variables after the first that share its type syntax, which the first reports for.</summary>
        private static IEnumerable<ISymbol> OthersSharingType(SyntaxNode node, SemanticModel model, System.Threading.CancellationToken cancellationToken)
        {
            IEnumerable<SyntaxNode> others = node switch
            {
                VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } => declaration.Variables.Skip(1),
                SingleVariableDesignationSyntax designation when DesignationOwner(designation) is DeclarationExpressionSyntax owner =>
                    owner.Designation.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>().Skip(1),
                _ => Enumerable.Empty<SyntaxNode>(),
            };

            return others.Select(other => model.GetDeclaredSymbol(other, cancellationToken)).OfType<ISymbol>();
        }

        private sealed class DeclaredTypeRule
        {
            public DeclaredTypeRule(RuleDefinition rule, DeclaredTypeCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public DeclaredTypeCase[] Cases { get; }
        }

        /// <summary>`forbid` or `require` with `type C` or `return C`.</summary>
        private sealed class DeclaredTypeCase
        {
            public DeclaredTypeCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, SymbolTest holds, bool returns, bool require, string target, SymbolKinds kinds)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                Holds = holds;
                Returns = returns;
                Require = require;
                Target = target;
                Kinds = kinds;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Declaration { get; }

            /// <summary>Whether the declaration's type matches C.</summary>
            public SymbolTest Holds { get; }

            public bool Returns { get; }

            public bool Require { get; }

            public string Target { get; }

            /// <summary>The kinds of declaration <see cref="Declaration"/> can match.</summary>
            public SymbolKinds Kinds { get; }
        }
    }
}
