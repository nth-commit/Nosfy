using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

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
        private readonly ImmutableArray<SymbolPredicate> _selectors;

        /// <summary>For each rule's ID, the descriptor its TODO markers report with.</summary>
        private readonly ImmutableDictionary<string, DiagnosticDescriptor> _markers;

        /// <summary>A TODO marker comment, as a fix writes it or a person copies it: `TODO(RuleId): note`.</summary>
        private static readonly System.Text.RegularExpressions.Regex Marker = new System.Text.RegularExpressions.Regex(
            @"^(?://|/\*)\s*TODO\((?<id>[A-Z][A-Z0-9]*[0-9])\):\s*(?<note>.*?)\s*(?:\*/)?$",
            System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules)
            : this(rules, ImmutableArray<SymbolPredicate>.Empty)
        {
        }

        /// <param name="selectors">The rule set's selectors, made with <see cref="SymbolPredicate.Selector"/>.</param>
        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules, ImmutableArray<SymbolPredicate> selectors)
        {
            _rules = rules;
            _selectors = selectors;
            _markers = rules.ToImmutableDictionary(r => r.Cases[0].Descriptor.Id, MarkerDescriptor);
            SupportedDiagnostics = rules.SelectMany(r => r.Cases).Select(c => c.Descriptor).Concat(_markers.Values).ToImmutableArray();
        }

        /// <summary>
        /// A rule's markers report under the rule's own ID and severity: the rule isn't satisfied
        /// while work its fix left remains.
        /// </summary>
        private static DiagnosticDescriptor MarkerDescriptor(RuleDefinition rule)
        {
            var descriptor = rule.Cases[0].Descriptor;
            return new DiagnosticDescriptor(
                descriptor.Id,
                rule.Title,
                "Left to finish: {0}",
                descriptor.Category,
                descriptor.DefaultSeverity,
                descriptor.IsEnabledByDefault,
                helpLinkUri: descriptor.HelpLinkUri);
        }

        public sealed override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }

        /// <summary>
        /// The selector named <paramref name="name"/>, bound to <paramref name="compilation"/>, as a
        /// test of a symbol on its own; null when the rule set has no such selector. The example
        /// runner checks selector examples with it.
        /// </summary>
        public Func<ISymbol, bool>? GetSelector(string name, Compilation compilation) =>
            _selectors.OfType<SymbolPredicate.SelectorPredicate>().FirstOrDefault(f => f.Name == name)?.Bind(compilation);

        public sealed override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
        }

        private void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            if (!_markers.IsEmpty)
            {
                context.RegisterSyntaxTreeAction(AnalyzeMarkers);
            }

            // One binding for every rule, so each selector resolves its names once.
            var binding = new SymbolPredicate.Binding(context.Compilation);
            var useRules = new List<UseRule>();
            var attributeRules = new List<AttributeRule>();
            var modifierRules = new List<ModifierRule>();
            var requireRules = new List<RequireRule>();
            var nameRules = new List<NameRule>();
            var fileRules = new List<FileRule>();
            foreach (var rule in _rules)
            {
                // A rule's cases are all of one kind; the rules compiler sees to that.
                var useCases = new List<UseCase>();
                var attributeCases = new List<AttributeCase>();
                var modifierCases = new List<ModifierCase>();
                var requireCases = new List<RequireCase>();
                var nameCases = new List<NameRuleCase>();
                var fileCases = new List<FileRuleCase>();
                for (var i = 0; i < rule.Cases.Length; i++)
                {
                    var @case = rule.Cases[i];
                    switch (@case.Effect)
                    {
                        case ForbidUse forbidUse:
                            useCases.Add(new UseCase(i + 1, @case.Descriptor, forbidUse.Target.Bind(binding), forbidUse.Target.UsesScope, forbidUse.Target.UsesReference));
                            break;
                        case ForbidAttribute forbidAttribute:
                            var types = SymbolResolver.ResolveAttribute(context.Compilation, forbidAttribute.Attribute, forbidAttribute.Imports);
                            if (!types.IsEmpty)
                            {
                                attributeCases.Add(new AttributeCase(i + 1, @case.Descriptor, types, forbidAttribute.Declaration.Bind(binding)));
                            }

                            break;
                        case ForbidModifier forbidModifier:
                            modifierCases.Add(new ModifierCase(i + 1, @case.Descriptor, forbidModifier.Keyword, forbidModifier.Declaration.Bind(binding)));
                            break;
                        case RequireModifier requireModifier:
                            requireCases.Add(new RequireCase(i + 1, @case.Descriptor, requireModifier.Declaration.Bind(binding), requireModifier.Keyword, ImmutableArray<INamedTypeSymbol>.Empty));
                            break;
                        case RequireAttribute requireAttribute:
                            var required = SymbolResolver.ResolveAttribute(context.Compilation, requireAttribute.Attribute, requireAttribute.Imports);
                            if (!required.IsEmpty)
                            {
                                requireCases.Add(new RequireCase(i + 1, @case.Descriptor, requireAttribute.Declaration.Bind(binding), null, required));
                            }

                            break;
                        case ForbidName forbidName:
                            nameCases.Add(new NameRuleCase(i + 1, @case.Descriptor, forbidName.Declaration.Bind(binding), forbidName.Name, require: false));
                            break;
                        case RequireName requireName:
                            nameCases.Add(new NameRuleCase(i + 1, @case.Descriptor, requireName.Declaration.Bind(binding), requireName.Name, require: true));
                            break;
                        case ForbidFile forbidFile:
                            fileCases.Add(new FileRuleCase(i + 1, @case.Descriptor, forbidFile.Declaration.Bind(binding), forbidFile.File, require: false));
                            break;
                        case RequireFile requireFile:
                            fileCases.Add(new FileRuleCase(i + 1, @case.Descriptor, requireFile.Declaration.Bind(binding), requireFile.File, require: true));
                            break;
                    }
                }

                if (fileCases.Count > 0)
                {
                    fileRules.Add(new FileRule(rule, fileCases.ToArray()));
                }

                if (nameCases.Count > 0)
                {
                    nameRules.Add(new NameRule(rule, nameCases.ToArray()));
                }

                if (modifierCases.Count > 0)
                {
                    modifierRules.Add(new ModifierRule(rule, modifierCases.ToArray()));
                }

                if (requireCases.Count > 0)
                {
                    requireRules.Add(new RequireRule(rule, requireCases.ToArray()));
                }

                if (useCases.Count > 0)
                {
                    useRules.Add(new UseRule(rule, useCases.ToArray()));
                }

                if (attributeCases.Count > 0)
                {
                    attributeRules.Add(new AttributeRule(rule, attributeCases.ToArray()));
                }
            }

            if (useRules.Count > 0)
            {
                var bound = useRules.ToArray();
                context.RegisterSyntaxNodeAction(
                    c => AnalyzeName(c, bound),
                    SyntaxKind.IdentifierName,
                    SyntaxKind.GenericName);
                context.RegisterSyntaxNodeAction(
                    c => AnalyzeImplicitSyntax(c, bound),
                    SyntaxKind.ForEachStatement,
                    SyntaxKind.ForEachVariableStatement,
                    SyntaxKind.AwaitExpression,
                    SyntaxKind.SimpleAssignmentExpression);
                context.RegisterOperationAction(
                    c => AnalyzeImplicitOperation(c, bound),
                    OperationKind.Invocation,
                    OperationKind.BinaryOperator,
                    OperationKind.UnaryOperator,
                    OperationKind.CompoundAssignment,
                    OperationKind.Increment,
                    OperationKind.Decrement,
                    OperationKind.Conversion,
                    OperationKind.PropertyReference,
                    OperationKind.ImplicitIndexerReference,
                    OperationKind.RecursivePattern,
                    OperationKind.CollectionExpression,
                    OperationKind.ObjectCreation,
                    OperationKind.ArrayCreation);
            }

            if (attributeRules.Count > 0)
            {
                var bound = attributeRules.ToArray();
                context.RegisterSyntaxNodeAction(c => AnalyzeAttribute(c, bound), SyntaxKind.Attribute);
            }

            if (fileRules.Count > 0)
            {
                var bound = fileRules.ToArray();
                context.RegisterSymbolAction(c => AnalyzeFiles(c, bound), SymbolKind.NamedType);
            }

            if (nameRules.Count > 0)
            {
                var bound = nameRules.ToArray();
                var compilation = context.Compilation;
                context.RegisterSyntaxNodeAction(c => AnalyzeNames(c, compilation, bound), Names.DeclaringKinds);
            }

            if (modifierRules.Count > 0 || requireRules.Count > 0)
            {
                var modifiers = modifierRules.ToArray();
                var requires = requireRules.ToArray();
                context.RegisterSymbolAction(
                    c => AnalyzeDeclaration(c, modifiers, requires),
                    SymbolKind.NamedType,
                    SymbolKind.Method,
                    SymbolKind.Property,
                    SymbolKind.Field,
                    SymbolKind.Event);
            }
        }

        /// <summary>
        /// Reports each comment of the form `TODO(RuleId): note` that names one of the rule set's
        /// rules, on the whole comment. Deleting the comment clears it.
        /// </summary>
        private void AnalyzeMarkers(SyntaxTreeAnalysisContext context)
        {
            var root = context.Tree.GetRoot(context.CancellationToken);
            foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
            {
                if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
                {
                    continue;
                }

                var match = Marker.Match(trivia.ToString());
                if (match.Success && _markers.TryGetValue(match.Groups["id"].Value, out var descriptor))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        descriptor,
                        Location.Create(context.Tree, trivia.Span),
                        DiagnosticArguments.MarkerProperties,
                        match.Groups["note"].Value));
                }
            }
        }

        /// <summary>
        /// `forbid modifier M` reports each keyword as written, on a declaration that matches.
        /// `require` reports a declaration that matches, could carry the occurrence, and lacks it;
        /// the diagnostic goes on the declaration's name.
        /// </summary>
        private static void AnalyzeDeclaration(SymbolAnalysisContext context, ModifierRule[] modifierRules, RequireRule[] requireRules)
        {
            var symbol = context.Symbol;
            if (!IsWrittenDeclaration(symbol))
            {
                return;
            }

            var display = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            var site = DescribeSite(symbol);
            foreach (var rule in modifierRules)
            {
                foreach (var list in Modifiers.Lists(symbol, context.CancellationToken))
                {
                    foreach (var token in list)
                    {
                        // The first case that matches reports. The declaration's `in` starts at the declaration itself.
                        var match = rule.Cases.FirstOrDefault(c => token.IsKind(c.Kind) && c.Declaration(symbol, symbol, null, Place.Of(token.SyntaxTree)));
                        if (match != null)
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                match.Descriptor,
                                token.GetLocation(),
                                DiagnosticArguments.Properties(match.Number, display, match.Keyword, site, rule.Rule.Title),
                                display,
                                match.Keyword,
                                site,
                                rule.Rule.Title));
                        }
                    }
                }
            }

            foreach (var rule in requireRules)
            {
                var match = rule.Cases.FirstOrDefault(c => c.IsMissing(symbol) && c.Declaration(symbol, symbol, null, Place.Of(symbol.Locations.FirstOrDefault()?.SourceTree)));
                if (match == null || symbol.Locations.IsEmpty)
                {
                    continue;
                }

                var target = match.Keyword ?? match.Types[0].ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                context.ReportDiagnostic(Diagnostic.Create(
                    match.Descriptor,
                    symbol.Locations[0],
                    DiagnosticArguments.Properties(match.Number, display, target, site, rule.Rule.Title),
                    display,
                    target,
                    site,
                    rule.Rule.Title));
            }
        }

        /// <summary>
        /// Name tests: each name a declaration writes, where the code's author chooses it. A
        /// `forbid` reports a name that passes its tests; a `require` reports one that doesn't,
        /// with the name that would. The diagnostic goes on the name.
        /// </summary>
        private static void AnalyzeNames(SyntaxNodeAnalysisContext context, Compilation compilation, NameRule[] rules)
        {
            foreach (var (symbol, identifier) in Names.Declared(context.Node, context.SemanticModel, context.CancellationToken))
            {
                if (!Names.IsChosen(symbol, identifier, compilation))
                {
                    continue;
                }

                var name = identifier.ValueText;
                string? display = null;
                string? site = null;
                foreach (var rule in rules)
                {
                    // The first case that matches reports. The declaration's `in` starts at the declaration itself.
                    var match = rule.Cases.FirstOrDefault(c => c.Name.Matches(name) != c.Require && c.Declaration(symbol, symbol, null, Place.Of(identifier.SyntaxTree)));
                    if (match == null)
                    {
                        continue;
                    }

                    display ??= DescribeDeclaration(symbol);
                    site ??= DescribeSite(symbol);
                    var expected = match.Require ? match.Name.Expected(name) : "";
                    context.ReportDiagnostic(Diagnostic.Create(
                        match.Descriptor,
                        identifier.GetLocation(),
                        DiagnosticArguments.Properties(match.Number, display, name, site, rule.Rule.Title, expected),
                        display,
                        name,
                        site,
                        rule.Rule.Title,
                        expected));
                }
            }
        }

        /// <summary>
        /// `file`: the documents a top-level type is declared in. A `forbid` reports each
        /// declaration in a document whose name matches; a `require` reports the type when none
        /// of its declarations is, with the file name that would match. The diagnostic goes on
        /// the type's name.
        /// </summary>
        private static void AnalyzeFiles(SymbolAnalysisContext context, FileRule[] rules)
        {
            var type = context.Symbol;
            if (type.ContainingType != null || type.IsImplicitlyDeclared || type.Locations.IsEmpty)
            {
                return;
            }

            var display = DescribeDeclaration(type);
            var site = DescribeSite(type);
            foreach (var rule in rules)
            {
                foreach (var @case in rule.Cases)
                {
                    if (!@case.Declaration(type, type, null, Place.Of(type.Locations[0].SourceTree)))
                    {
                        continue;
                    }

                    if (@case.Require)
                    {
                        if (@case.File.AnyDeclarationMatches(type))
                        {
                            continue;
                        }

                        var expected = @case.File.Expected(type.Name);
                        var file = FileGlob.FileName(type.Locations[0].SourceTree!) ?? "";
                        Report(@case, type.Locations[0], file, expected);
                    }
                    else
                    {
                        var matching = type.Locations
                            .Where(l => l.SourceTree != null && FileGlob.FileName(l.SourceTree) is { } file && @case.File.Matches(file, type.Name))
                            .ToList();
                        if (matching.Count == 0)
                        {
                            continue;
                        }

                        foreach (var location in matching)
                        {
                            Report(@case, location, FileGlob.FileName(location.SourceTree!)!, "");
                        }
                    }

                    // The first case that matches reports.
                    break;
                }

                void Report(FileRuleCase @case, Location location, string file, string expected) =>
                    context.ReportDiagnostic(Diagnostic.Create(
                        @case.Descriptor,
                        location,
                        DiagnosticArguments.Properties(@case.Number, display, file, site, rule.Rule.Title, expected),
                        display,
                        file,
                        site,
                        rule.Rule.Title,
                        expected));
            }
        }

        /// <summary>A declaration for a message: a parameter, local or type parameter by its name alone.</summary>
        private static string DescribeDeclaration(ISymbol symbol) => symbol switch
        {
            IParameterSymbol or ILocalSymbol or ITypeParameterSymbol or IRangeVariableSymbol => symbol.Name,
            _ => symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat),
        };

        /// <summary>
        /// A declaration the code writes, once: not an accessor, a generated member, or a field or
        /// event after the first in its declaration, which shares the first one's modifiers and
        /// attributes.
        /// </summary>
        private static bool IsWrittenDeclaration(ISymbol symbol)
        {
            if (symbol.IsImplicitlyDeclared || symbol.DeclaringSyntaxReferences.IsEmpty)
            {
                return false;
            }

            if (symbol is IMethodSymbol method && method.MethodKind is not (MethodKind.Ordinary or MethodKind.Constructor or MethodKind.StaticConstructor
                or MethodKind.Destructor or MethodKind.UserDefinedOperator or MethodKind.Conversion or MethodKind.ExplicitInterfaceImplementation))
            {
                return false;
            }

            return !(symbol.DeclaringSyntaxReferences[0].GetSyntax() is VariableDeclaratorSyntax variable
                && variable.Parent is VariableDeclarationSyntax declaration
                && declaration.Variables[0] != variable);
        }

        /// <summary>Whether an attribute's AttributeUsage allows it on the symbol; with none, it goes anywhere.</summary>
        private static bool AllowsOn(INamedTypeSymbol attribute, ISymbol symbol)
        {
            var target = symbol switch
            {
                INamedTypeSymbol { TypeKind: TypeKind.Class } => AttributeTargets.Class,
                INamedTypeSymbol { TypeKind: TypeKind.Struct } => AttributeTargets.Struct,
                INamedTypeSymbol { TypeKind: TypeKind.Enum } => AttributeTargets.Enum,
                INamedTypeSymbol { TypeKind: TypeKind.Interface } => AttributeTargets.Interface,
                INamedTypeSymbol { TypeKind: TypeKind.Delegate } => AttributeTargets.Delegate,
                IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => AttributeTargets.Constructor,
                IMethodSymbol => AttributeTargets.Method,
                IPropertySymbol => AttributeTargets.Property,
                IFieldSymbol => AttributeTargets.Field,
                IEventSymbol => AttributeTargets.Event,
                IParameterSymbol => AttributeTargets.Parameter,
                ITypeParameterSymbol => AttributeTargets.GenericParameter,
                _ => (AttributeTargets)0,
            };

            for (var type = attribute; type != null; type = type.BaseType)
            {
                var usage = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute");
                if (usage is { ConstructorArguments.Length: > 0 } && usage.ConstructorArguments[0].Value is int targets)
                {
                    return ((AttributeTargets)targets & target) != 0;
                }
            }

            return target != 0;
        }

        /// <summary>
        /// `forbid attribute T`: every attribute in source whose class matches, on a declaration that
        /// matches the rule's other conditions. The diagnostic goes on the attribute.
        /// </summary>
        private static void AnalyzeAttribute(SyntaxNodeAnalysisContext context, AttributeRule[] rules)
        {
            var attribute = (AttributeSyntax)context.Node;
            if (!(context.SemanticModel.GetTypeInfo(attribute, context.CancellationToken).Type is INamedTypeSymbol { TypeKind: not TypeKind.Error } type))
            {
                return;
            }

            var declaration = AttachedTo(context.SemanticModel, attribute, context.CancellationToken);
            if (declaration == null)
            {
                return;
            }

            foreach (var rule in rules)
            {
                // The first case that matches reports. The declaration's `in` starts at the declaration itself.
                var match = rule.Cases.FirstOrDefault(c => c.Types.Any(t => SymbolPredicate.IsOrInherits(type, t)) && c.Declaration(declaration, declaration, null, Place.Of(attribute.SyntaxTree)));
                if (match == null)
                {
                    continue;
                }

                // An assembly's display string carries its version and key; its name is enough.
                var display = declaration is IAssemblySymbol assembly
                    ? assembly.Name
                    : declaration.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                var target = type.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                var site = declaration is IAssemblySymbol ? display : DescribeSite(declaration);
                context.ReportDiagnostic(Diagnostic.Create(
                    match.Descriptor,
                    attribute.GetLocation(),
                    DiagnosticArguments.Properties(match.Number, display, target, site, rule.Rule.Title),
                    display,
                    target,
                    site,
                    rule.Rule.Title));
            }
        }

        /// <summary>
        /// The declaration an attribute is attached to: a field declaration's first variable, an
        /// accessor's property or event, the assembly for `[assembly: …]`. A lambda is not a
        /// declaration, so its attributes belong to the declaration around it.
        /// </summary>
        private static ISymbol? AttachedTo(SemanticModel model, AttributeSyntax attribute, System.Threading.CancellationToken cancellationToken)
        {
            var owner = attribute.Parent?.Parent;
            switch (owner)
            {
                case null:
                    return null;
                case CompilationUnitSyntax:
                    return model.Compilation.Assembly;
                case BaseFieldDeclarationSyntax { Declaration.Variables.Count: > 0 } field:
                    return model.GetDeclaredSymbol(field.Declaration.Variables[0], cancellationToken);
                case AccessorDeclarationSyntax accessor:
                    var method = model.GetDeclaredSymbol(accessor, cancellationToken);
                    return method?.AssociatedSymbol ?? method;
                case AnonymousFunctionExpressionSyntax lambda:
                    return DeclarationAround(model, lambda, cancellationToken);
                default:
                    return model.GetDeclaredSymbol(owner, cancellationToken) ?? DeclarationAround(model, owner, cancellationToken);
            }
        }

        /// <summary>
        /// `forbid Target`: every simple name in source that binds to a matching symbol. The
        /// diagnostic goes on the name, so `System.DateTime.Now` reports at `Now`. A name also
        /// stands for what it uses without naming: the constructor behind `new T()` or an
        /// attribute name, and the type arguments a generic method call infers. `var` stands for
        /// its inferred type.
        /// </summary>
        private static void AnalyzeName(SyntaxNodeAnalysisContext context, UseRule[] rules)
        {
            var model = context.SemanticModel;
            var cancellationToken = context.CancellationToken;
            var name = (SimpleNameSyntax)context.Node;
            if (name is IdentifierNameSyntax { IsVar: true } var)
            {
                AnalyzeVar(context, var, rules);
                return;
            }

            var symbol = model.GetSymbolInfo(name, cancellationToken).Symbol;
            if (symbol == null || symbol.Kind == SymbolKind.Namespace)
            {
                return;
            }

            var candidates = new List<ISymbol> { symbol };
            if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
            {
                // An attribute name binds to the attribute's constructor; it also names the class.
                candidates.Add(constructor.ContainingType);
            }

            var outermost = OutermostName(name);
            var created = outermost.Parent switch
            {
                ObjectCreationExpressionSyntax creation when creation.Type == outermost => model.GetSymbolInfo(creation, cancellationToken).Symbol,
                AttributeSyntax attribute when attribute.Name == outermost => model.GetSymbolInfo(attribute, cancellationToken).Symbol,
                _ => null,
            };
            if (created != null && !candidates.Contains(created, SymbolEqualityComparer.Default))
            {
                candidates.Add(created);
            }

            if (symbol is IMethodSymbol { IsGenericMethod: true } method && name is IdentifierNameSyntax)
            {
                // `Use(store)`: the call infers `Use<Store>` without naming Store.
                var invocation = outermost.Parent is MemberAccessExpressionSyntax access && access.Name == outermost
                    ? access.Parent as InvocationExpressionSyntax
                    : outermost.Parent as InvocationExpressionSyntax;
                candidates.AddRange(Unnamed(model, method.TypeArguments.SelectMany(Components), invocation?.ArgumentList, cancellationToken));
            }

            Report(context.ReportDiagnostic, model, name, name.GetLocation(), candidates, rules, cancellationToken);
        }

        /// <summary>
        /// `var` stands for the type the compiler infers for it. A type that the initializer
        /// names is reported there, so `var` reports only the types the code doesn't name.
        /// </summary>
        private static void AnalyzeVar(SyntaxNodeAnalysisContext context, IdentifierNameSyntax var, UseRule[] rules)
        {
            var model = context.SemanticModel;
            var cancellationToken = context.CancellationToken;
            IEnumerable<ITypeSymbol> types;
            SyntaxNode? source;
            switch (var.Parent)
            {
                case VariableDeclarationSyntax declaration when declaration.Type == var:
                    types = new[] { model.GetTypeInfo(var, cancellationToken).Type! };
                    source = declaration.Variables.FirstOrDefault()?.Initializer?.Value;
                    break;
                case ForEachStatementSyntax forEach when forEach.Type == var:
                    types = new[] { model.GetTypeInfo(var, cancellationToken).Type! };
                    source = forEach.Expression;
                    break;
                case DeclarationExpressionSyntax declaration when declaration.Type == var:
                    // `var (a, b) = …`: the types of the variables the deconstruction declares.
                    types = Designated(model, declaration.Designation, cancellationToken);
                    source = declaration.Parent switch
                    {
                        ForEachVariableStatementSyntax forEach => forEach.Expression,
                        AssignmentExpressionSyntax assignment when assignment.Left == declaration => assignment.Right,
                        _ => null,
                    };
                    break;
                default:
                    return;
            }

            var candidates = Unnamed(model, types.SelectMany(Components), source, cancellationToken).ToList();
            Report(context.ReportDiagnostic, model, var, var.GetLocation(), candidates, rules, cancellationToken);
        }

        private static IEnumerable<ITypeSymbol> Designated(SemanticModel model, VariableDesignationSyntax designation, System.Threading.CancellationToken cancellationToken)
        {
            switch (designation)
            {
                case SingleVariableDesignationSyntax single:
                    if (model.GetDeclaredSymbol(single, cancellationToken) is ILocalSymbol local)
                    {
                        yield return local.Type;
                    }

                    break;
                case ParenthesizedVariableDesignationSyntax parenthesized:
                    foreach (var variable in parenthesized.Variables)
                    {
                        foreach (var type in Designated(model, variable, cancellationToken))
                        {
                            yield return type;
                        }
                    }

                    break;
            }
        }

        /// <summary>
        /// Members that C# calls for a statement or expression with no name in source: the
        /// enumerator pattern behind `foreach`, the awaiter pattern behind `await`, and
        /// `Deconstruct` behind a deconstruction.
        /// </summary>
        private static void AnalyzeImplicitSyntax(SyntaxNodeAnalysisContext context, UseRule[] rules)
        {
            var model = context.SemanticModel;
            var cancellationToken = context.CancellationToken;
            var candidates = new List<ISymbol?>();
            SyntaxToken at;
            switch (context.Node)
            {
                case CommonForEachStatementSyntax forEach:
                    var info = model.GetForEachStatementInfo(forEach);
                    candidates.Add(info.GetEnumeratorMethod);
                    candidates.Add(info.MoveNextMethod);
                    candidates.Add(info.CurrentProperty);
                    candidates.Add(info.DisposeMethod);
                    candidates.Add(UserDefined(info.ElementConversion));
                    if (forEach is ForEachVariableStatementSyntax variable)
                    {
                        candidates.AddRange(Deconstructed(model.GetDeconstructionInfo(variable)));
                    }

                    at = forEach.ForEachKeyword;
                    break;
                case AwaitExpressionSyntax await:
                    var awaitInfo = model.GetAwaitExpressionInfo(await);
                    candidates.Add(awaitInfo.GetAwaiterMethod);
                    candidates.Add(awaitInfo.IsCompletedProperty);
                    candidates.Add(awaitInfo.GetResultMethod);
                    at = await.AwaitKeyword;
                    break;
                case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } assignment:
                    candidates.AddRange(Deconstructed(model.GetDeconstructionInfo(assignment)));
                    at = assignment.OperatorToken;
                    break;
                default:
                    return;
            }

            Report(context.ReportDiagnostic, model, context.Node, at.GetLocation(), candidates.OfType<ISymbol>().ToList(), rules, cancellationToken);
        }

        private static IEnumerable<ISymbol?> Deconstructed(DeconstructionInfo info)
        {
            yield return info.Method;
            if (info.Conversion is { } conversion)
            {
                yield return UserDefined(conversion);
            }

            foreach (var nested in info.Nested)
            {
                foreach (var symbol in Deconstructed(nested))
                {
                    yield return symbol;
                }
            }
        }

        private static IMethodSymbol? UserDefined(Conversion conversion) =>
            conversion.IsUserDefined ? conversion.MethodSymbol : null;

        /// <summary>
        /// Members that an operation calls with no name in source: user-defined operators and
        /// conversions, indexers, the methods behind query clauses and collection initializers,
        /// `Deconstruct` behind a positional pattern, the constructor behind `new()`, `base(…)`
        /// and a collection expression, and the types `new()` and `new[]` infer.
        /// </summary>
        private static void AnalyzeImplicitOperation(OperationAnalysisContext context, UseRule[] rules)
        {
            var operation = context.Operation;
            var model = operation.SemanticModel;
            if (model == null)
            {
                return;
            }

            var cancellationToken = context.CancellationToken;
            var syntax = operation.Syntax;
            IEnumerable<ISymbol?> candidates;
            Location location;
            switch (operation)
            {
                case IInvocationOperation { Syntax: ConstructorInitializerSyntax initializer } invocation:
                    candidates = new[] { invocation.TargetMethod };
                    location = initializer.ThisOrBaseKeyword.GetLocation();
                    break;
                case IInvocationOperation { IsImplicit: true } invocation
                    when invocation.TargetMethod.MethodKind != MethodKind.Constructor:
                    // A query clause, or an element of a collection initializer. An implicit
                    // constructor call is a base type's, which the type's base list names.
                    candidates = new[] { invocation.TargetMethod };
                    location = syntax is QueryClauseSyntax or SelectOrGroupClauseSyntax or OrderingSyntax or QueryContinuationSyntax
                        ? syntax.GetFirstToken().GetLocation()
                        : syntax.GetLocation();
                    break;
                case IBinaryOperation { OperatorMethod: { } method, Syntax: BinaryExpressionSyntax binary }:
                    candidates = new[] { method };
                    location = binary.OperatorToken.GetLocation();
                    break;
                case IUnaryOperation { OperatorMethod: { } method }:
                    candidates = new[] { method };
                    location = OperatorToken(syntax)?.GetLocation() ?? syntax.GetLocation();
                    break;
                case ICompoundAssignmentOperation { OperatorMethod: { } method, Syntax: AssignmentExpressionSyntax assignment }:
                    candidates = new[] { method };
                    location = assignment.OperatorToken.GetLocation();
                    break;
                case IIncrementOrDecrementOperation { OperatorMethod: { } method }:
                    candidates = new[] { method };
                    location = OperatorToken(syntax)?.GetLocation() ?? syntax.GetLocation();
                    break;
                case IConversionOperation { OperatorMethod: { } method }:
                    candidates = new[] { method };
                    location = syntax.GetLocation();
                    break;
                case IPropertyReferenceOperation { Property.IsIndexer: true } indexer when Brackets(syntax) is { } brackets:
                    candidates = new[] { indexer.Property };
                    location = brackets.GetLocation();
                    break;
                case IImplicitIndexerReferenceOperation indexer when Brackets(syntax) is { } brackets:
                    // `store[^1]`: the int indexer, and Length or Count to count from the end.
                    candidates = new[] { indexer.IndexerSymbol, indexer.LengthSymbol };
                    location = brackets.GetLocation();
                    break;
                case IRecursivePatternOperation { DeconstructSymbol: { } deconstruct, Syntax: RecursivePatternSyntax { PositionalPatternClause: { } positional } }:
                    candidates = new[] { deconstruct };
                    location = positional.GetLocation();
                    break;
                case ICollectionExpressionOperation { ConstructMethod: { } construct }:
                    candidates = new[] { construct };
                    location = syntax.GetLocation();
                    break;
                case IObjectCreationOperation creation when syntax is ImplicitObjectCreationExpressionSyntax implicitCreation:
                    candidates = new ISymbol?[] { creation.Constructor }.Concat(Components(creation.Type));
                    location = implicitCreation.NewKeyword.GetLocation();
                    break;
                case IArrayCreationOperation { Type: IArrayTypeSymbol array } when syntax is ImplicitArrayCreationExpressionSyntax implicitArray:
                    candidates = Unnamed(model, Components(array.ElementType), implicitArray.Initializer, cancellationToken);
                    location = implicitArray.NewKeyword.GetLocation();
                    break;
                default:
                    return;
            }

            Report(context.ReportDiagnostic, model, syntax, location, candidates.OfType<ISymbol>().ToList(), rules, cancellationToken);
        }

        private static SyntaxToken? OperatorToken(SyntaxNode syntax) => syntax switch
        {
            PrefixUnaryExpressionSyntax prefix => prefix.OperatorToken,
            PostfixUnaryExpressionSyntax postfix => postfix.OperatorToken,
            _ => null,
        };

        /// <summary>The brackets of an element access, as in `store[0]`, `store?[0]` or `{ [0] = x }`.</summary>
        private static SyntaxNode? Brackets(SyntaxNode syntax) => syntax switch
        {
            ElementAccessExpressionSyntax access => access.ArgumentList,
            ElementBindingExpressionSyntax binding => binding.ArgumentList,
            ImplicitElementAccessSyntax implicitAccess => implicitAccess.ArgumentList,
            _ => null,
        };

        /// <summary>
        /// A name with the qualifiers that come before it: `B` in `A.B` gives `A.B`, so a
        /// creation's or attribute's type is found from its last name.
        /// </summary>
        private static SyntaxNode OutermostName(SimpleNameSyntax name)
        {
            SyntaxNode current = name;
            while (current.Parent is QualifiedNameSyntax qualified && qualified.Right == current
                || current.Parent is AliasQualifiedNameSyntax alias && alias.Name == current)
            {
                current = current.Parent;
            }

            return current;
        }

        /// <summary>
        /// The types a type is made of: itself, its type arguments, an array's element type. A
        /// type parameter, `dynamic` and an anonymous type have no symbol a rule could name.
        /// </summary>
        private static IEnumerable<ITypeSymbol> Components(ITypeSymbol? type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    foreach (var component in Components(array.ElementType))
                    {
                        yield return component;
                    }

                    break;
                case IPointerTypeSymbol pointer:
                    foreach (var component in Components(pointer.PointedAtType))
                    {
                        yield return component;
                    }

                    break;
                case INamedTypeSymbol named when named.TypeKind != TypeKind.Error && !named.IsAnonymousType:
                    yield return named;
                    foreach (var argument in named.TypeArguments)
                    {
                        foreach (var component in Components(argument))
                        {
                            yield return component;
                        }
                    }

                    break;
            }
        }

        /// <summary>
        /// The <paramref name="types"/> that <paramref name="source"/> doesn't name. A name in
        /// source is reported where it's written, so an inferred type is reported only when no
        /// name in the expression it came from stands for it.
        /// </summary>
        private static IEnumerable<ITypeSymbol> Unnamed(SemanticModel model, IEnumerable<ITypeSymbol> types, SyntaxNode? source, System.Threading.CancellationToken cancellationToken)
        {
            var list = types.ToList();
            if (list.Count == 0 || source == null)
            {
                return list;
            }

            var named = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            foreach (var node in source.DescendantNodesAndSelf())
            {
                if (node is SimpleNameSyntax or PredefinedTypeSyntax
                    && model.GetSymbolInfo(node, cancellationToken).Symbol is { } symbol)
                {
                    named.Add(symbol.OriginalDefinition);
                    if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor)
                    {
                        named.Add(constructor.ContainingType.OriginalDefinition);
                    }
                }
            }

            return list.Where(t => !named.Contains(t.OriginalDefinition));
        }

        /// <summary>
        /// Reports a reference at <paramref name="location"/> once for each rule that matches one
        /// of <paramref name="candidates"/>, the symbols the code at <paramref name="at"/> uses.
        /// The first matching candidate is the one the message names.
        /// </summary>
        private static void Report(
            Action<Diagnostic> report,
            SemanticModel model,
            SyntaxNode at,
            Location location,
            IReadOnlyList<ISymbol> candidates,
            UseRule[] rules,
            System.Threading.CancellationToken cancellationToken)
        {
            if (candidates.Count == 0)
            {
                return;
            }

            string? site = null;
            ISymbol? scope = null;
            var scopeFound = false;
            ReferenceContext? reference = null;
            var place = Place.Of(at.SyntaxTree);
            foreach (var rule in rules)
            {
                // The first case with a matching candidate reports, with that case's message.
                foreach (var @case in rule.Cases)
                {
                    if (@case.UsesScope && !scopeFound)
                    {
                        scope = DeclarationAround(model, at, cancellationToken);
                        scopeFound = true;
                    }

                    if (@case.UsesReference)
                    {
                        reference ??= new ReferenceContext(at, model, cancellationToken);
                    }

                    var match = candidates.FirstOrDefault(c => @case.Target(c, scope, reference, place));
                    if (match == null)
                    {
                        continue;
                    }

                    site ??= DescribeSite(model.GetEnclosingSymbol(at.SpanStart, cancellationToken));
                    var display = match.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                    report(Diagnostic.Create(
                        @case.Descriptor,
                        location,
                        DiagnosticArguments.Properties(@case.Number, display, display, site, rule.Rule.Title),
                        display,
                        display,
                        site,
                        rule.Rule.Title));
                    break;
                }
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

        /// <summary>A rule's `forbid attribute` cases, bound to a compilation.</summary>
        private sealed class AttributeRule
        {
            public AttributeRule(RuleDefinition rule, AttributeCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public AttributeCase[] Cases { get; }
        }

        private sealed class AttributeCase
        {
            public AttributeCase(int number, DiagnosticDescriptor descriptor, ImmutableArray<INamedTypeSymbol> types, SymbolTest declaration)
            {
                Number = number;
                Descriptor = descriptor;
                Types = types;
                Declaration = declaration;
            }

            /// <summary>The case's number in its rule, from 1.</summary>
            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public ImmutableArray<INamedTypeSymbol> Types { get; }

            public SymbolTest Declaration { get; }
        }

        /// <summary>A rule's `forbid modifier` cases, bound to a compilation.</summary>
        private sealed class ModifierRule
        {
            public ModifierRule(RuleDefinition rule, ModifierCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public ModifierCase[] Cases { get; }
        }

        private sealed class ModifierCase
        {
            public ModifierCase(int number, DiagnosticDescriptor descriptor, string keyword, SymbolTest declaration)
            {
                Number = number;
                Descriptor = descriptor;
                Keyword = keyword;
                Kind = Modifiers.KindOf(keyword);
                Declaration = declaration;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public string Keyword { get; }

            public SyntaxKind Kind { get; }

            public SymbolTest Declaration { get; }
        }

        /// <summary>A rule's `file` cases, bound to a compilation.</summary>
        private sealed class FileRule
        {
            public FileRule(RuleDefinition rule, FileRuleCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public FileRuleCase[] Cases { get; }
        }

        /// <summary>`forbid file` or `require file`.</summary>
        private sealed class FileRuleCase
        {
            public FileRuleCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, FileGlob file, bool require)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                File = file;
                Require = require;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Declaration { get; }

            public FileGlob File { get; }

            /// <summary>Whether the case reports types in no matching document; otherwise it reports declarations in one.</summary>
            public bool Require { get; }
        }

        /// <summary>A rule's name test cases, bound to a compilation.</summary>
        private sealed class NameRule
        {
            public NameRule(RuleDefinition rule, NameRuleCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public NameRuleCase[] Cases { get; }
        }

        /// <summary>`forbid` or `require` with name tests.</summary>
        private sealed class NameRuleCase
        {
            public NameRuleCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, NameShape name, bool require)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                Name = name;
                Require = require;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Declaration { get; }

            public NameShape Name { get; }

            /// <summary>Whether the case reports names that fail <see cref="Name"/>; otherwise it reports those that pass.</summary>
            public bool Require { get; }
        }

        /// <summary>A rule's `require` cases, bound to a compilation.</summary>
        private sealed class RequireRule
        {
            public RequireRule(RuleDefinition rule, RequireCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public RequireCase[] Cases { get; }
        }

        /// <summary>`require modifier M`, with <see cref="Keyword"/>, or `require attribute T`, with <see cref="Types"/>.</summary>
        private sealed class RequireCase
        {
            public RequireCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, string? keyword, ImmutableArray<INamedTypeSymbol> types)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                Keyword = keyword;
                Types = types;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Declaration { get; }

            public string? Keyword { get; }

            public ImmutableArray<INamedTypeSymbol> Types { get; }

            /// <summary>Whether the symbol could carry the occurrence and doesn't.</summary>
            public bool IsMissing(ISymbol symbol)
            {
                if (Keyword != null)
                {
                    return Modifiers.CanSpell(symbol, Keyword) && !Modifiers.Spells(symbol, Keyword);
                }

                return Types.Any(t => AllowsOn(t, symbol))
                    && !symbol.GetAttributes().Any(a => a.AttributeClass is { } attribute && Types.Any(t => SymbolPredicate.IsOrInherits(attribute, t)));
            }
        }

        /// <summary>A rule's `forbid` cases, bound to a compilation. Plain classes, since netstandard2.0 lacks what records need.</summary>
        private sealed class UseRule
        {
            public UseRule(RuleDefinition rule, UseCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public UseCase[] Cases { get; }
        }

        private sealed class UseCase
        {
            public UseCase(int number, DiagnosticDescriptor descriptor, SymbolTest target, bool usesScope, bool usesReference)
            {
                Number = number;
                Descriptor = descriptor;
                Target = target;
                UsesScope = usesScope;
                UsesReference = usesReference;
            }

            /// <summary>The case's number in its rule, from 1.</summary>
            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Target { get; }

            public bool UsesScope { get; }

            public bool UsesReference { get; }
        }
    }
}
