using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>The operations that are values written in source: reads, calls, creations, casts, literals and the expressions that combine them.</summary>
        private static readonly OperationKind[] ValueKinds =
        {
            OperationKind.LocalReference,
            OperationKind.ParameterReference,
            OperationKind.FieldReference,
            OperationKind.PropertyReference,
            OperationKind.EventReference,
            OperationKind.ArrayElementReference,
            OperationKind.InstanceReference,
            OperationKind.Invocation,
            OperationKind.ObjectCreation,
            OperationKind.AnonymousObjectCreation,
            OperationKind.ArrayCreation,
            OperationKind.Conversion,
            OperationKind.Literal,
            OperationKind.DefaultValue,
            OperationKind.Await,
            OperationKind.Conditional,
            OperationKind.Coalesce,
            OperationKind.ConditionalAccess,
            OperationKind.Tuple,
            OperationKind.InterpolatedString,
            OperationKind.Binary,
            OperationKind.Unary,
            OperationKind.Invalid,
        };

        /// <summary>
        /// Reports a value whose own type matches a case, where its clauses hold, unless a value
        /// around it, in the same expression, matches the case too: the outermost one reports.
        /// </summary>
        private static void AnalyzeValue(OperationAnalysisContext context, ValueRule[] rules)
        {
            var operation = context.Operation;
            var model = operation.SemanticModel;
            if (model == null || !IsValue(operation) || operation.Type is not { } type)
            {
                return;
            }

            var cancellationToken = context.CancellationToken;
            var at = operation.Syntax;
            var place = Place.Of(at.SyntaxTree);
            ISymbol? scope = null;
            var scopeFound = false;
            ReferenceContext? reference = null;
            foreach (var rule in rules)
            {
                // The first case that matches reports, with that case's message.
                foreach (var @case in rule.Cases)
                {
                    if (!@case.Type(type, type.ContainingSymbol, null, null) || Around(operation).Any(outer => outer.Type is { } outerType && @case.Type(outerType, outerType.ContainingSymbol, null, null)))
                    {
                        continue;
                    }

                    if (@case.UsesScope && !scopeFound)
                    {
                        scope = DeclarationAround(model, at, cancellationToken);
                        scopeFound = true;
                    }

                    if (@case.UsesReference)
                    {
                        reference ??= new ReferenceContext(at, operation, model, cancellationToken);
                    }

                    if (!@case.Occurrence(type, scope, reference, place))
                    {
                        continue;
                    }

                    var site = DescribeSite(model.GetEnclosingSymbol(at.SpanStart, cancellationToken));
                    context.ReportDiagnostic(DiagnosticArguments.Create(@case.Descriptor, at.GetLocation(), @case.Number, type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), "", site));
                    break;
                }
            }
        }

        /// <summary>
        /// Whether an operation is a value written in source: not one the compiler adds, as an
        /// implicit conversion or `this`; not a place written to, as an assignment's target or an
        /// `out` argument; and not a declaration, as `out var x`.
        /// </summary>
        private static bool IsValue(IOperation operation)
        {
            if (operation.IsImplicit || operation.Type is null or { SpecialType: SpecialType.System_Void })
            {
                return false;
            }

            if (operation is ILocalReferenceOperation { IsDeclaration: true })
            {
                return false;
            }

            var parent = operation.Parent;
            return parent switch
            {
                ISimpleAssignmentOperation assignment when assignment.Target == operation => false,
                IDeconstructionAssignmentOperation deconstruction when deconstruction.Target == operation => false,
                ITupleOperation { Parent: IDeconstructionAssignmentOperation outer } tuple when outer.Target == tuple => false,
                IArgumentOperation { Parameter.RefKind: RefKind.Out } => false,
                _ => true,
            };
        }

        /// <summary>The values around an operation, in the same expression: those it is part of, out to the statement.</summary>
        private static System.Collections.Generic.IEnumerable<IOperation> Around(IOperation operation)
        {
            for (var outer = operation.Parent; outer != null; outer = outer.Parent)
            {
                if (outer is IArgumentOperation or IConversionOperation { IsImplicit: true })
                {
                    continue;
                }

                if (!IsValue(outer))
                {
                    // An argument's call is a value around it; a statement or a declaration ends the expression.
                    if (outer is IExpressionStatementOperation or IBlockOperation or IVariableInitializerOperation or IVariableDeclaratorOperation or IReturnOperation or IMethodBodyBaseOperation)
                    {
                        yield break;
                    }

                    continue;
                }

                yield return outer;
            }
        }

        private sealed class ValueRule
        {
            public ValueRule(RuleDefinition rule, ValueCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public ValueCase[] Cases { get; }
        }

        /// <summary>`forbid value C`.</summary>
        private sealed class ValueCase
        {
            public ValueCase(int number, DiagnosticDescriptor descriptor, SymbolTest type, SymbolTest occurrence, bool usesScope, bool usesReference)
            {
                Number = number;
                Descriptor = descriptor;
                Type = type;
                Occurrence = occurrence;
                UsesScope = usesScope;
                UsesReference = usesReference;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            /// <summary>C: tests a type on its own.</summary>
            public SymbolTest Type { get; }

            /// <summary>Tests the value's type where the value is.</summary>
            public SymbolTest Occurrence { get; }

            public bool UsesScope { get; }

            public bool UsesReference { get; }
        }
    }
}
