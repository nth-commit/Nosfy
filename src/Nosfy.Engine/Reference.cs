using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nosfy.Engine
{
    /// <summary>
    /// A reference that a `custom` condition tests: a use of <see cref="Symbol"/> in source, with
    /// or without a name (docs/rules.md, What counts as a reference). A method in the rules
    /// project takes it as `static bool Name(Reference reference)`.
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
        private ISymbol? _site;
        private bool _siteFound;

        public ReferenceContext(SyntaxNode syntax, SemanticModel semanticModel, CancellationToken cancellationToken)
        {
            Syntax = syntax;
            SemanticModel = semanticModel;
            CancellationToken = cancellationToken;
        }

        public SyntaxNode Syntax { get; }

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
