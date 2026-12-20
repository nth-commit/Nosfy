using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Nosfy.Engine
{
    /// <summary>
    /// A reference that a `custom` condition tests: a use of <see cref="Symbol"/> in source, with
    /// or without a name (docs/rules.md, What counts as a reference), or a `nameof` that names
    /// <see cref="Symbol"/>. A method in the rules project takes it as `static bool Name(Reference reference)`.
    /// </summary>
    public sealed class Reference
    {
        private readonly ReferenceContext _context;

        internal Reference(ISymbol symbol, ReferenceContext context)
        {
            Symbol = symbol;
            _context = context;
        }

        /// <summary>The referenced symbol.</summary>
        public ISymbol Symbol { get; }

        /// <summary>
        /// The syntax that uses the symbol: the name for a name, otherwise the node that causes the
        /// use, such as the `foreach` statement or the binary expression of an operator.
        /// </summary>
        public SyntaxNode Syntax => _context.Syntax;

        public SemanticModel SemanticModel => _context.SemanticModel;

        /// <summary>
        /// The innermost operation around <see cref="Syntax"/>: for `task.Result`, the property
        /// reference. Null where the syntax is in no operation, as in a declaration's type.
        /// </summary>
        public IOperation? Operation => _context.Operation;

        /// <summary>
        /// The declaration the reference is written in or attached to, where `in` starts: a method,
        /// a local, a parameter, a field. Lambdas are not declarations.
        /// </summary>
        public ISymbol? Site => _context.Site;

        public CancellationToken CancellationToken => _context.CancellationToken;
    }

    /// <summary>
    /// Where a reference is, shared by every symbol tested at that place. What it costs to find
    /// is found on first use.
    /// </summary>
    internal sealed class ReferenceContext
    {
        private IOperation? _operation;
        private bool _operationFound;
        private bool _inExpressionTree;
        private bool _inExpressionTreeFound;
        private ISymbol? _site;
        private bool _siteFound;

        public ReferenceContext(SyntaxNode syntax, SemanticModel semanticModel, CancellationToken cancellationToken)
        {
            Syntax = syntax;
            SemanticModel = semanticModel;
            CancellationToken = cancellationToken;
        }

        /// <summary>A place whose operation is known: a conversion, at the expression converted.</summary>
        public ReferenceContext(SyntaxNode syntax, IOperation operation, SemanticModel semanticModel, CancellationToken cancellationToken)
            : this(syntax, semanticModel, cancellationToken)
        {
            _operation = operation;
            _operationFound = true;
        }

        public SyntaxNode Syntax { get; }

        /// <summary>The line of string content under test, for `forbid string_content`; null at a reference or conversion.</summary>
        public StringContent? Content { get; set; }

        public SemanticModel SemanticModel { get; }

        public CancellationToken CancellationToken { get; }

        public IOperation? Operation
        {
            get
            {
                if (!_operationFound)
                {
                    // A declaration's signature is in no operation; its body's operation is not around it.
                    for (var node = Syntax; node != null && _operation == null && !IsSignature(node); node = node.Parent)
                    {
                        _operation = SemanticModel.GetOperation(node, CancellationToken);
                    }

                    _operationFound = true;
                }

                return _operation;
            }
        }

        /// <summary>
        /// Whether the place is inside a lambda that C# converts to an expression tree, or inside a
        /// lambda nested in one: a query clause's too. A provider such as Entity Framework
        /// translates such code, and never runs it. A declaration's signature is in no lambda.
        /// </summary>
        public bool InExpressionTree
        {
            get
            {
                if (!_inExpressionTreeFound)
                {
                    for (var operation = Operation; operation != null && !_inExpressionTree; operation = operation.Parent)
                    {
                        _inExpressionTree = operation is IAnonymousFunctionOperation { Parent: IConversionOperation { Type: { } type } } && IsExpressionTree(type);
                    }

                    _inExpressionTreeFound = true;
                }

                return _inExpressionTree;
            }
        }

        /// <summary>
        /// The method, constructor, indexer or delegate invoke method the value of a conversion or
        /// reference is an argument of, as written in source, past the implicit conversions and
        /// parentheses around it; an extension method's receiver is its first argument. For a
        /// `nameof`, the value is the largest constant around it, as in `nameof(X) + "V1"`. An
        /// interpolated string passed to a handler parameter is that argument's value. Null for
        /// a value that isn't an argument.
        /// </summary>
        public ISymbol? Via
        {
            get
            {
                var value = Operation is INameOfOperation nameOf && nameOf.Syntax == Syntax ? LargestConstant(nameOf) : Operation;
                while (value?.Parent is IConversionOperation { IsImplicit: true } or IParenthesizedOperation or IInterpolatedStringHandlerCreationOperation)
                {
                    value = value.Parent;
                }

                return value?.Parent is IArgumentOperation { Parameter.ContainingSymbol: { } receiver } ? receiver : null;
            }
        }

        /// <summary>The largest constant expression that <paramref name="constant"/> is part of. An interpolated string's hole has no value of its own.</summary>
        private static IOperation LargestConstant(IOperation constant)
        {
            for (var outer = constant.Parent; outer is { ConstantValue.HasValue: true } or IInterpolationOperation; outer = outer.Parent)
            {
                if (outer.ConstantValue.HasValue)
                {
                    constant = outer;
                }
            }

            return constant;
        }

        /// <summary>System.Linq.Expressions.Expression, or a type deriving from it, as Expression&lt;TDelegate&gt;.</summary>
        private static bool IsExpressionTree(ITypeSymbol type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (current is { Name: "Expression", ContainingNamespace: { Name: "Expressions", ContainingNamespace: { Name: "Linq", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } } })
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsSignature(SyntaxNode node) =>
            node is MemberDeclarationSyntax or ParameterSyntax or BaseListSyntax or TypeParameterConstraintClauseSyntax;

        public ISymbol? Site
        {
            get
            {
                if (!_siteFound)
                {
                    _site = RuleSetAnalyzer.DeclarationAround(SemanticModel, Syntax, CancellationToken);
                    _siteFound = true;
                }

                return _site;
            }
        }
    }
}
