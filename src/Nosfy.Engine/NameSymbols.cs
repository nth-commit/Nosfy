using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Nosfy.Engine
{
    /// <summary>
    /// The symbols that names in one document refer to. For a name in executable code, such as a
    /// method body or a field initializer, the symbol comes from the body's operation tree, which
    /// is built once for the whole body. Asking the semantic model about each name in a body costs
    /// several times more. Any other name, and any name the operation tree doesn't account for,
    /// goes to the semantic model, so each answer is the one GetSymbolInfo gives.
    /// </summary>
    internal sealed class NameSymbols
    {
        /// <summary>Marks a name that two operations give different symbols: the semantic model decides.</summary>
        private static readonly object Conflict = new object();

        private readonly SemanticModel _model;
        private readonly CancellationToken _cancellationToken;
        private readonly HashSet<SyntaxNode> _indexed = new HashSet<SyntaxNode>();

        /// <summary>For each name an operation accounts for, its symbol, or <see cref="Conflict"/>.</summary>
        private readonly Dictionary<SyntaxNode, object> _symbols = new Dictionary<SyntaxNode, object>();

        /// <summary>For each `var` that declares a local, the local's type.</summary>
        private readonly Dictionary<SyntaxNode, ITypeSymbol> _varTypes = new Dictionary<SyntaxNode, ITypeSymbol>();

        public NameSymbols(SemanticModel model, CancellationToken cancellationToken)
        {
            _model = model;
            _cancellationToken = cancellationToken;
        }

        public SemanticModel Model => _model;

        /// <summary>
        /// What <paramref name="node"/> refers to: a name, a predefined type, an object creation's
        /// constructor, or an attribute's constructor.
        /// </summary>
        public ISymbol? SymbolOf(SyntaxNode node)
        {
            if (BodyOf(node) is { } body)
            {
                Index(body);
                if (_symbols.TryGetValue(node, out var known) && known is ISymbol symbol)
                {
                    return symbol;
                }
            }

            return _model.GetSymbolInfo(node, _cancellationToken).Symbol;
        }

        /// <summary>The type the compiler infers for a `var` that declares one local.</summary>
        public ITypeSymbol? TypeOfVar(IdentifierNameSyntax var)
        {
            if (BodyOf(var) is { } body)
            {
                Index(body);
                if (_varTypes.TryGetValue(var, out var type))
                {
                    return type;
                }
            }

            return _model.GetTypeInfo(var, _cancellationToken).Type;
        }

        /// <summary>
        /// The executable code <paramref name="node"/> is in, as the outermost node that has an
        /// operation tree of its own; null for a name in a declaration, such as a parameter's type.
        /// </summary>
        private static SyntaxNode? BodyOf(SyntaxNode node)
        {
            SyntaxNode? body = null;
            for (var current = node.Parent; current != null; current = current.Parent)
            {
                if (IsBody(current))
                {
                    body = current;
                }
            }

            return body;
        }

        private static bool IsBody(SyntaxNode node) => node switch
        {
            BlockSyntax or ArrowExpressionClauseSyntax => node.Parent is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax
                || (node is ArrowExpressionClauseSyntax && node.Parent is BasePropertyDeclarationSyntax),
            EqualsValueClauseSyntax => node.Parent is VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax }
                or PropertyDeclarationSyntax or ParameterSyntax or EnumMemberDeclarationSyntax,
            ConstructorInitializerSyntax or GlobalStatementSyntax => true,
            _ => false,
        };

        private void Index(SyntaxNode body)
        {
            if (!_indexed.Add(body))
            {
                return;
            }

            var root = _model.GetOperation(body is GlobalStatementSyntax global ? global.Statement : body, _cancellationToken);
            if (root == null)
            {
                return;
            }

            var pending = new Stack<IOperation>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var operation = pending.Pop();
                switch (operation)
                {
                    // The semantic model answers for names in these: a query's range variables
                    // aren't the lambda parameters its operations show, nameof names member
                    // groups, and code with errors may bind differently.
                    case ITranslatedQueryOperation or INameOfOperation or IInvalidOperation:
                        continue;
                }

                Visit(operation);
                foreach (var child in operation.ChildOperations)
                {
                    pending.Push(child);
                }
            }
        }

        private void Visit(IOperation operation)
        {
            switch (operation)
            {
                case IInvocationOperation { IsImplicit: false, Syntax: InvocationExpressionSyntax syntax } invocation:
                    VisitInvocation(invocation, syntax);
                    break;
                case IMemberReferenceOperation { IsImplicit: false } reference when reference is not IPropertyReferenceOperation { Property.IsIndexer: true }:
                    if (reference is IMethodReferenceOperation { Method.IsExtensionMethod: true })
                    {
                        // A method group on a receiver is reduced, as GetSymbolInfo gives it.
                        break;
                    }

                    if (reference.Type?.TypeKind == TypeKind.Error)
                    {
                        // GetSymbolInfo may find no symbol for a member whose type has errors.
                        break;
                    }

                    if (NameOf(reference.Syntax) is { } memberName)
                    {
                        Map(memberName, reference.Member);
                    }

                    if (reference.Instance == null)
                    {
                        MapQualifier(reference.Syntax, reference.Member.ContainingType);
                    }

                    break;
                case ILocalReferenceOperation { IsDeclaration: false, Syntax: IdentifierNameSyntax name } local:
                    Map(name, local.Local);
                    break;
                case IParameterReferenceOperation { Syntax: IdentifierNameSyntax name } parameter:
                    Map(name, parameter.Parameter);
                    break;
                case IObjectCreationOperation { Constructor: { } constructor, Syntax: ObjectCreationExpressionSyntax syntax } creation:
                    Map(syntax, constructor);
                    MapType(syntax.Type, creation.Type);
                    MapNamedArguments(creation.Arguments);
                    break;
                case IVariableDeclarationOperation { Syntax: VariableDeclarationSyntax syntax } declaration when declaration.Declarators.Length > 0:
                    MapDeclaredType(syntax.Type, declaration.Declarators[0].Symbol.Type);
                    break;
                case IForEachLoopOperation { Syntax: ForEachStatementSyntax syntax, LoopControlVariable: IVariableDeclaratorOperation variable }:
                    MapDeclaredType(syntax.Type, variable.Symbol.Type);
                    break;
                case IDeclarationExpressionOperation { Syntax: DeclarationExpressionSyntax syntax, Expression: ILocalReferenceOperation local }:
                    if (!(syntax.Type is IdentifierNameSyntax { IsVar: true }))
                    {
                        MapType(syntax.Type, local.Local.Type);
                    }

                    break;
                case IConversionOperation { IsImplicit: false } conversion:
                    switch (conversion.Syntax)
                    {
                        case CastExpressionSyntax cast:
                            MapType(cast.Type, conversion.Type);
                            break;
                        case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression) && binary.Right is TypeSyntax type:
                            MapType(type, conversion.Type);
                            break;
                    }

                    break;
                case IIsTypeOperation { Syntax: BinaryExpressionSyntax { Right: TypeSyntax type } } isType:
                    MapType(type, isType.TypeOperand);
                    break;
                case ITypeOfOperation { Syntax: TypeOfExpressionSyntax syntax } typeOf:
                    MapType(syntax.Type, typeOf.TypeOperand);
                    break;
                case IDefaultValueOperation { Syntax: DefaultExpressionSyntax syntax } defaultValue:
                    MapType(syntax.Type, defaultValue.Type);
                    break;
                case ISizeOfOperation { Syntax: SizeOfExpressionSyntax syntax } sizeOf:
                    MapType(syntax.Type, sizeOf.TypeOperand);
                    break;
                case IArrayCreationOperation { Syntax: ArrayCreationExpressionSyntax syntax } array:
                    MapType(syntax.Type, array.Type);
                    break;
                case IDeclarationPatternOperation { Syntax: DeclarationPatternSyntax syntax } pattern:
                    MapType(syntax.Type, pattern.MatchedType);
                    break;
                case ITypePatternOperation { Syntax: TypePatternSyntax syntax } pattern:
                    MapType(syntax.Type, pattern.MatchedType);
                    break;
                case IRecursivePatternOperation { Syntax: RecursivePatternSyntax { Type: { } type } } pattern:
                    MapType(type, pattern.MatchedType);
                    break;
                case ICatchClauseOperation { Syntax: CatchClauseSyntax { Declaration: { } declaration } } clause:
                    MapType(declaration.Type, clause.ExceptionType);
                    break;
                case IAnonymousFunctionOperation function:
                    switch (function.Syntax)
                    {
                        case ParenthesizedLambdaExpressionSyntax lambda:
                            MapType(lambda.ReturnType, function.Symbol.ReturnType);
                            MapParameters(lambda.ParameterList, function.Symbol);
                            break;
                        case AnonymousMethodExpressionSyntax method:
                            MapParameters(method.ParameterList, function.Symbol);
                            break;
                    }

                    break;
                case ILocalFunctionOperation { Syntax: LocalFunctionStatementSyntax syntax } function:
                    MapType(syntax.ReturnType, function.Symbol.ReturnType);
                    MapParameters(syntax.ParameterList, function.Symbol);
                    break;
            }
        }

        private void VisitInvocation(IInvocationOperation invocation, InvocationExpressionSyntax syntax)
        {
            var method = invocation.TargetMethod;
            if (method.MethodKind == MethodKind.DelegateInvoke)
            {
                // `handler()`: the name is the delegate's, which its own operation gives.
                return;
            }

            var name = NameOf(syntax.Expression);
            var reduced = method.IsExtensionMethod && invocation.Instance == null
                && invocation.Arguments.Length > 0 && !(invocation.Arguments[0].Syntax is ArgumentSyntax);
            if (reduced)
            {
                // `items.ToList()` calls Enumerable.ToList, which GetSymbolInfo gives reduced to its receiver.
                var receiver = invocation.Arguments[0].Value;
                while (receiver is IConversionOperation { IsImplicit: true } conversion)
                {
                    receiver = conversion.Operand;
                }

                if (receiver.Type is { } receiverType && method.ReduceExtensionMethod(receiverType) is { } reducedMethod && name != null)
                {
                    Map(name, reducedMethod);
                }
            }
            else
            {
                if (name != null)
                {
                    Map(name, method);
                }

                if (invocation.Instance == null)
                {
                    MapQualifier(syntax.Expression, method.ContainingType);
                }

                MapNamedArguments(invocation.Arguments);
            }

            if (name is GenericNameSyntax generic && generic.TypeArgumentList.Arguments.Count == method.TypeArguments.Length)
            {
                for (var i = 0; i < method.TypeArguments.Length; i++)
                {
                    MapType(generic.TypeArgumentList.Arguments[i], method.TypeArguments[i]);
                }
            }
        }

        private void MapNamedArguments(System.Collections.Immutable.ImmutableArray<IArgumentOperation> arguments)
        {
            foreach (var argument in arguments)
            {
                // An argument the compiler supplies, as for [CallerArgumentExpression], can have the
                // enclosing argument as its syntax, as in (callback: Guard.NotNull(callback), state).
                if (argument.ArgumentKind == ArgumentKind.Explicit && argument.Syntax is ArgumentSyntax { NameColon: { } nameColon } && argument.Parameter != null)
                {
                    Map(nameColon.Name, argument.Parameter);
                }
            }
        }

        private void MapParameters(ParameterListSyntax? list, IMethodSymbol method)
        {
            if (list == null || list.Parameters.Count != method.Parameters.Length)
            {
                return;
            }

            for (var i = 0; i < method.Parameters.Length; i++)
            {
                if (list.Parameters[i].Type is { } type)
                {
                    MapType(type, method.Parameters[i].Type);
                }
            }
        }

        private void MapDeclaredType(TypeSyntax syntax, ITypeSymbol type)
        {
            if (syntax is IdentifierNameSyntax { IsVar: true })
            {
                if (type.TypeKind != TypeKind.Error)
                {
                    _varTypes[syntax] = type;
                }
            }
            else
            {
                MapType(syntax, type);
            }
        }

        /// <summary>`Type.Member`: the type before the dot, when the member is static and the code names its own type.</summary>
        private void MapQualifier(SyntaxNode syntax, INamedTypeSymbol? containingType)
        {
            if (syntax is MemberAccessExpressionSyntax access && containingType != null)
            {
                MapTypeExpression(access.Expression, containingType);
            }
        }

        /// <summary>A type written as an expression: `System.Console` before `.WriteLine` is a member access.</summary>
        private void MapTypeExpression(ExpressionSyntax syntax, ITypeSymbol type)
        {
            switch (syntax)
            {
                case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                    MapType(access.Name, type);
                    if (type.ContainingType != null)
                    {
                        MapTypeExpression(access.Expression, type.ContainingType);
                    }
                    else if (type.ContainingNamespace != null)
                    {
                        MapNamespaceExpression(access.Expression, type.ContainingNamespace);
                    }

                    break;
                case TypeSyntax typeSyntax:
                    MapType(typeSyntax, type);
                    break;
            }
        }

        private void MapNamespaceExpression(ExpressionSyntax syntax, INamespaceSymbol ns)
        {
            ns = _model.Compilation.GetCompilationNamespace(ns) ?? ns;
            switch (syntax)
            {
                case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression)
                    && !ns.IsGlobalNamespace && access.Name is IdentifierNameSyntax name && ns.Name == name.Identifier.ValueText:
                    Map(name, ns);
                    if (ns.ContainingNamespace != null)
                    {
                        MapNamespaceExpression(access.Expression, ns.ContainingNamespace);
                    }

                    break;
                case NameSyntax nameSyntax:
                    MapNamespace(nameSyntax, ns);
                    break;
            }
        }

        /// <summary>
        /// Walks a type as written beside the type it stands for. A part whose name differs from
        /// the symbol's, as an alias or a base type's static member reached through a derived
        /// type, is left to the semantic model.
        /// </summary>
        private void MapType(TypeSyntax? syntax, ITypeSymbol? type)
        {
            if (syntax == null || type == null || type.TypeKind == TypeKind.Error)
            {
                return;
            }

            switch (syntax)
            {
                case IdentifierNameSyntax identifier:
                    if (!identifier.IsVar && type.Name == identifier.Identifier.ValueText && type is not INamedTypeSymbol { Arity: > 0 })
                    {
                        Map(identifier, AsWritten(type));
                    }

                    break;
                case GenericNameSyntax generic:
                    if (type is INamedTypeSymbol { IsUnboundGenericType: false } named
                        && named.Name == generic.Identifier.ValueText
                        && named.Arity == generic.TypeArgumentList.Arguments.Count)
                    {
                        Map(generic, AsWritten(named));
                        for (var i = 0; i < named.Arity; i++)
                        {
                            MapType(generic.TypeArgumentList.Arguments[i], named.TypeArguments[i]);
                        }
                    }

                    break;
                case QualifiedNameSyntax qualified:
                    MapType(qualified.Right, type);
                    if (type.ContainingType != null)
                    {
                        MapType(qualified.Left, type.ContainingType);
                    }
                    else if (type.ContainingNamespace != null)
                    {
                        MapNamespace(qualified.Left, type.ContainingNamespace);
                    }

                    break;
                case AliasQualifiedNameSyntax alias:
                    MapType(alias.Name, type);
                    break;
                case PredefinedTypeSyntax predefined:
                    if (SpecialTypeOf(predefined.Keyword.Kind()) is { } special && type.SpecialType == special)
                    {
                        Map(predefined, AsWritten(type));
                    }

                    break;
                case NullableTypeSyntax nullable:
                    MapType(nullable.ElementType, type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapped ? wrapped.TypeArguments[0] : type);
                    break;
                case ArrayTypeSyntax arrayType:
                    var element = type;
                    foreach (var rank in arrayType.RankSpecifiers)
                    {
                        if (!(element is IArrayTypeSymbol array) || array.Rank != rank.Rank)
                        {
                            return;
                        }

                        element = array.ElementType;
                    }

                    MapType(arrayType.ElementType, element);
                    break;
                case PointerTypeSyntax pointerType:
                    if (type is IPointerTypeSymbol pointer)
                    {
                        MapType(pointerType.ElementType, pointer.PointedAtType);
                    }

                    break;
                case TupleTypeSyntax tupleType:
                    if (type is INamedTypeSymbol { IsTupleType: true } tuple && tuple.TupleElements.Length == tupleType.Elements.Count)
                    {
                        for (var i = 0; i < tupleType.Elements.Count; i++)
                        {
                            MapType(tupleType.Elements[i].Type, tuple.TupleElements[i].Type);
                        }
                    }

                    break;
                case RefTypeSyntax refType:
                    MapType(refType.Type, type);
                    break;
                case ScopedTypeSyntax scopedType:
                    MapType(scopedType.Type, type);
                    break;
            }
        }

        /// <summary>
        /// The type as GetSymbolInfo gives a name: without a `?` of its own, even under `T?`, while
        /// its type arguments keep theirs. The message shows the difference.
        /// </summary>
        private static ITypeSymbol AsWritten(ITypeSymbol type) =>
            type.NullableAnnotation == NullableAnnotation.Annotated ? type.WithNullableAnnotation(NullableAnnotation.NotAnnotated) : type;

        private void MapNamespace(NameSyntax syntax, INamespaceSymbol ns)
        {
            // A type's namespace is its assembly's; a name binds to the compilation's, which merges them.
            ns = _model.Compilation.GetCompilationNamespace(ns) ?? ns;
            switch (syntax)
            {
                case IdentifierNameSyntax identifier when !ns.IsGlobalNamespace && ns.Name == identifier.Identifier.ValueText:
                    Map(identifier, ns);
                    break;
                case QualifiedNameSyntax qualified when !ns.IsGlobalNamespace && ns.Name == qualified.Right.Identifier.ValueText:
                    Map(qualified.Right, ns);
                    if (ns.ContainingNamespace != null)
                    {
                        MapNamespace(qualified.Left, ns.ContainingNamespace);
                    }

                    break;
                case AliasQualifiedNameSyntax alias:
                    MapNamespace(alias.Name, ns);
                    break;
            }
        }

        private void Map(SyntaxNode node, ISymbol symbol)
        {
            if (_symbols.TryGetValue(node, out var known))
            {
                if (known is ISymbol existing && !SymbolEqualityComparer.Default.Equals(existing, symbol))
                {
                    _symbols[node] = Conflict;
                }

                return;
            }

            _symbols[node] = symbol;
        }

        /// <summary>The name a member reference or call spells: `B` in `a.B`, `a?.B` or `B`.</summary>
        private static SimpleNameSyntax? NameOf(SyntaxNode syntax) => syntax switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax name => name,
            _ => null,
        };

        private static SpecialType? SpecialTypeOf(SyntaxKind keyword) => keyword switch
        {
            SyntaxKind.BoolKeyword => SpecialType.System_Boolean,
            SyntaxKind.ByteKeyword => SpecialType.System_Byte,
            SyntaxKind.SByteKeyword => SpecialType.System_SByte,
            SyntaxKind.ShortKeyword => SpecialType.System_Int16,
            SyntaxKind.UShortKeyword => SpecialType.System_UInt16,
            SyntaxKind.IntKeyword => SpecialType.System_Int32,
            SyntaxKind.UIntKeyword => SpecialType.System_UInt32,
            SyntaxKind.LongKeyword => SpecialType.System_Int64,
            SyntaxKind.ULongKeyword => SpecialType.System_UInt64,
            SyntaxKind.FloatKeyword => SpecialType.System_Single,
            SyntaxKind.DoubleKeyword => SpecialType.System_Double,
            SyntaxKind.DecimalKeyword => SpecialType.System_Decimal,
            SyntaxKind.CharKeyword => SpecialType.System_Char,
            SyntaxKind.StringKeyword => SpecialType.System_String,
            SyntaxKind.ObjectKeyword => SpecialType.System_Object,
            _ => null,
        };
    }
}
