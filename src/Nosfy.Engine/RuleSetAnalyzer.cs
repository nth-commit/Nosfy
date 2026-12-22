using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Nosfy.Engine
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
    public abstract partial class RuleSetAnalyzer : DiagnosticAnalyzer
    {
        private readonly ImmutableArray<RuleDefinition> _rules;
        private readonly ImmutableArray<SymbolPredicate> _selectors;

        /// <summary>For each rule's ID, the descriptor its TODO markers report with.</summary>
        private readonly ImmutableDictionary<string, DiagnosticDescriptor> _markers;

        private readonly ImmutableArray<ProvidedName> _provided;

        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules)
            : this(rules, ImmutableArray<SymbolPredicate>.Empty)
        {
        }

        /// <param name="selectors">The rule set's selectors, made with <see cref="SymbolPredicate.Selector"/>.</param>
        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules, ImmutableArray<SymbolPredicate> selectors)
            : this(rules, selectors, ImmutableArray<ProvidedName>.Empty)
        {
        }

        /// <param name="provided">The names to check when the analyzer runs on the assembly that provides them.</param>
        protected RuleSetAnalyzer(ImmutableArray<RuleDefinition> rules, ImmutableArray<SymbolPredicate> selectors, ImmutableArray<ProvidedName> provided)
        {
            _provided = provided;
            _rules = rules;
            _selectors = selectors;
            _markers = rules.ToImmutableDictionary(r => r.Cases[0].Descriptor.Id, MarkerDescriptor);
            SupportedDiagnostics = rules.SelectMany(r => r.Cases).SelectMany(c => c.LiveDescriptor is { } live ? new[] { c.Descriptor, live } : new[] { c.Descriptor }).Concat(_markers.Values)
                .Concat(provided.IsEmpty ? Enumerable.Empty<DiagnosticDescriptor>() : new[] { ProvidedName.Undeclared })
                .ToImmutableArray();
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
            _selectors.OfType<SymbolPredicate.SelectorPredicate>().FirstOrDefault(f => f.Name == name)?.Bind(compilation, _selectors);

        public sealed override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationStartAction(OnCompilationStart);
            if (!_provided.IsEmpty)
            {
                context.RegisterCompilationAction(CheckProvidedNames);
            }
        }

        /// <summary>
        /// Reports each name a rule uses that this assembly should declare and doesn't. In any other
        /// assembly the names may be missing, since a project needn't reference every other.
        /// </summary>
        private void CheckProvidedNames(CompilationAnalysisContext context)
        {
            foreach (var name in _provided)
            {
                if (name.IsMissingFrom(context.Compilation))
                {
                    context.ReportDiagnostic(name.Missing());
                }
            }
        }

        private void OnCompilationStart(CompilationStartAnalysisContext context)
        {
            if (!_markers.IsEmpty)
            {
                context.RegisterSyntaxTreeAction(AnalyzeMarkers);
            }

            // One binding for every rule, so each selector resolves its names once.
            var binding = new SymbolPredicate.Binding(context.Compilation, _selectors);
            var useRules = new List<UseRule>();
            var conversionRules = new List<ConversionRule>();
            var attributeRules = new List<AttributeRule>();
            var modifierRules = new List<ModifierRule>();
            var requireRules = new List<RequireRule>();
            var nameRules = new List<NameRule>();
            var fileRules = new List<FileRule>();
            var typeRules = new List<DeclaredTypeRule>();
            var valueRules = new List<ValueRule>();
            var nameofRules = new List<UseRule>();
            var stringContentRules = new List<StringContentRule>();
            var baseRules = new List<BaseRule>();
            var counterpartRules = new List<CounterpartRule>();
            var multipleRules = new List<MultipleRule>();
            SemanticModels? models = null;

            // Effects that need every source type report at the compilation's end, unless the
            // project opts in to live mode, which reports them while typing.
            var live = context.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.NosfyLiveAnalysis", out var liveValue)
                && string.Equals(liveValue?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            foreach (var rule in _rules)
            {
                // A rule's cases go to the analysis of their kind. Of one kind, the first that matches reports.
                var useCases = new List<UseCase>();
                var conversionCases = new List<ConversionCase>();
                var attributeCases = new List<AttributeCase>();
                var modifierCases = new List<ModifierCase>();
                var requireCases = new List<RequireCase>();
                var nameCases = new List<NameRuleCase>();
                var fileCases = new List<FileRuleCase>();
                var typeCases = new List<DeclaredTypeCase>();
                var valueCases = new List<ValueCase>();
                var nameofCases = new List<UseCase>();
                var stringContentCases = new List<StringContentCase>();
                var baseCases = new List<BaseCase>();
                var counterpartCases = new List<CounterpartCase>();
                var multipleCases = new List<MultipleCase>();
                for (var i = 0; i < rule.Cases.Length; i++)
                {
                    var @case = rule.Cases[i];

                    // A declaration test that nothing in this compilation can pass, as one naming a
                    // library the project doesn't reference, leaves the case nothing to report.
                    if (DeclarationOf(@case.Effect) is { } declaration && declaration.CandidatesIn(binding).IsNone)
                    {
                        continue;
                    }

                    switch (@case.Effect)
                    {
                        case ForbidUse forbidUse:
                            var candidates = forbidUse.Target.CandidatesIn(binding);
                            if (!candidates.IsNone)
                            {
                                useCases.Add(new UseCase(i + 1, @case.Descriptor, forbidUse.Target.Bind(binding), forbidUse.Target.UsesScope, forbidUse.Target.UsesReference, candidates));
                            }

                            break;
                        case ForbidConversion forbidConversion:
                            // A source type the compilation can't have, as one from a library the
                            // project doesn't reference, is never converted.
                            if (!forbidConversion.Source.CandidatesIn(binding).IsNone)
                            {
                                conversionCases.Add(new ConversionCase(
                                    i + 1,
                                    @case.Descriptor,
                                    forbidConversion.Source.Bind(binding),
                                    forbidConversion.Target.Bind(binding),
                                    forbidConversion.Occurrence.Bind(binding),
                                    forbidConversion.Occurrence.UsesScope,
                                    forbidConversion.Occurrence.UsesReference));
                            }

                            break;
                        case ForbidAttribute forbidAttribute:
                            var types = SymbolResolver.ResolveAttribute(context.Compilation, forbidAttribute.Attribute);
                            if (!types.IsEmpty)
                            {
                                attributeCases.Add(new AttributeCase(i + 1, @case.Descriptor, types, SymbolResolver.IsDerivedAttribute(forbidAttribute.Attribute), forbidAttribute.Declaration.Bind(binding)));
                            }

                            break;
                        case ForbidModifier forbidModifier:
                            modifierCases.Add(new ModifierCase(i + 1, @case.Descriptor, forbidModifier.Keyword, forbidModifier.Declaration.Bind(binding)));
                            break;
                        case RequireModifier requireModifier:
                            requireCases.Add(new RequireCase(i + 1, @case.Descriptor, requireModifier.Declaration.Bind(binding), requireModifier.Keyword, ImmutableArray<INamedTypeSymbol>.Empty));
                            break;
                        case RequireAttribute requireAttribute:
                            var required = SymbolResolver.ResolveAttribute(context.Compilation, requireAttribute.Attribute);
                            if (!required.IsEmpty)
                            {
                                requireCases.Add(new RequireCase(i + 1, @case.Descriptor, requireAttribute.Declaration.Bind(binding), null, required, SymbolResolver.IsDerivedAttribute(requireAttribute.Attribute)));
                            }

                            break;

                        // A required type the compilation can't have, as one from a library the
                        // project doesn't reference, leaves nothing that could satisfy the case.
                        case RequireBase requireBase when !requireBase.Type.CandidatesIn(binding).IsNone:
                            if (requireBase.Variables.IsEmpty)
                            {
                                requireCases.Add(new RequireCase(i + 1, @case.Descriptor, requireBase.Declaration.Bind(binding), SymbolPredicate.Base(requireBase.Type).Bind(binding), Shown.Written(requireBase.Target, binding.Compilation)));
                            }
                            else if (RequireCase.Bindings(binding, requireBase.Bindings) is { } bindings)
                            {
                                requireCases.Add(new RequireCase(i + 1, @case.Descriptor, requireBase.Declaration.Bind(binding), SymbolPredicate.Base(requireBase.Type).BindVariables(binding), Shown.Written(requireBase.Target, binding.Compilation), requireBase.Variables, bindings));
                            }

                            break;
                        case ForbidName forbidName:
                            nameCases.Add(new NameRuleCase(i + 1, @case.Descriptor, forbidName.Declaration.Bind(binding), forbidName.Name, require: false, forbidName.Declaration.CandidatesIn(binding).Kinds));
                            break;
                        case RequireName requireName:
                            nameCases.Add(new NameRuleCase(i + 1, @case.Descriptor, requireName.Declaration.Bind(binding), requireName.Name, require: true, requireName.Declaration.CandidatesIn(binding).Kinds));
                            break;
                        case ForbidFile forbidFile:
                            fileCases.Add(new FileRuleCase(i + 1, @case.Descriptor, forbidFile.Declaration.Bind(binding), forbidFile.File, require: false));
                            break;
                        case RequireFile requireFile:
                            fileCases.Add(new FileRuleCase(i + 1, @case.Descriptor, requireFile.Declaration.Bind(binding), requireFile.File, require: true));
                            break;

                        // A type the compilation can't have is no counterpart's base.
                        case Counterpart counterpart when !counterpart.Type.CandidatesIn(binding).IsNone:
                            if (CounterpartCase.Create(i + 1, live && @case.LiveDescriptor is { } liveCounterpart ? liveCounterpart : @case.Descriptor, counterpart, binding) is { } counterpartCase)
                            {
                                counterpartCases.Add(counterpartCase);
                            }

                            break;

                        // A type the compilation can't have is no declaration's key.
                        case ForbidMultiple multiple when multiple.KeyType == null || !multiple.KeyType.CandidatesIn(binding).IsNone:
                            if (MultipleCase.Create(i + 1, live && @case.LiveDescriptor is { } liveMultiple ? liveMultiple : @case.Descriptor, multiple, binding, models ??= new SemanticModels(binding.Compilation)) is { } multipleCase)
                            {
                                multipleCases.Add(multipleCase);
                            }

                            break;

                        // A type the compilation can't have is no declaration's base.
                        case ForbidBase forbidBase when !forbidBase.Type.CandidatesIn(binding).IsNone:
                            baseCases.Add(new BaseCase(i + 1, @case.Descriptor, forbidBase.Declaration.Bind(binding), forbidBase.Type.Bind(binding)));
                            break;

                        // A symbol the compilation can't have is in no nameof.
                        case ForbidNameof forbidNameof:
                            var named = forbidNameof.Target.CandidatesIn(binding);
                            if (!named.IsNone)
                            {
                                nameofCases.Add(new UseCase(i + 1, @case.Descriptor, forbidNameof.Target.Bind(binding), forbidNameof.Target.UsesScope, forbidNameof.Target.UsesReference, named));
                            }

                            break;

                        case ForbidStringContent forbidStringContent:
                            stringContentCases.Add(new StringContentCase(i + 1, @case.Descriptor, forbidStringContent.Globs, forbidStringContent.Occurrence.Bind(binding), forbidStringContent.Occurrence.UsesScope, forbidStringContent.Occurrence.UsesReference));
                            break;

                        // A type the compilation can't have has no values.
                        case ForbidValue forbidValue when !forbidValue.Type.CandidatesIn(binding).IsNone:
                            valueCases.Add(new ValueCase(i + 1, @case.Descriptor, forbidValue.Type.Bind(binding), forbidValue.Occurrence.Bind(binding), forbidValue.Occurrence.UsesScope, forbidValue.Occurrence.UsesReference));
                            break;

                        // A forbidden type the compilation can't have is never written; a required one still reports.
                        case DeclaredType declaredType when declaredType.Require || !declaredType.Type.CandidatesIn(binding).IsNone:
                            var held = declaredType.Returns ? SymbolPredicate.Returns(declaredType.Type) : SymbolPredicate.ValueType(declaredType.Type);
                            typeCases.Add(new DeclaredTypeCase(i + 1, @case.Descriptor, declaredType.Declaration.Bind(binding), held.Bind(binding), declaredType.Returns, declaredType.Require, Shown.Written(declaredType.Target, binding.Compilation), declaredType.Declaration.CandidatesIn(binding).Kinds));
                            break;
                    }
                }

                if (counterpartCases.Count > 0)
                {
                    counterpartRules.Add(new CounterpartRule(rule, counterpartCases.ToArray()));
                }

                if (multipleCases.Count > 0)
                {
                    multipleRules.Add(new MultipleRule(rule, multipleCases.ToArray()));
                }

                if (baseCases.Count > 0)
                {
                    baseRules.Add(new BaseRule(rule, baseCases.ToArray()));
                }

                if (nameofCases.Count > 0)
                {
                    nameofRules.Add(new UseRule(rule, nameofCases.ToArray()));
                }

                if (stringContentCases.Count > 0)
                {
                    stringContentRules.Add(new StringContentRule(rule, stringContentCases.ToArray()));
                }

                if (valueCases.Count > 0)
                {
                    valueRules.Add(new ValueRule(rule, valueCases.ToArray()));
                }

                if (typeCases.Count > 0)
                {
                    typeRules.Add(new DeclaredTypeRule(rule, typeCases.ToArray()));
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

                if (conversionCases.Count > 0)
                {
                    conversionRules.Add(new ConversionRule(rule, conversionCases.ToArray()));
                }

                if (attributeCases.Count > 0)
                {
                    attributeRules.Add(new AttributeRule(rule, attributeCases.ToArray()));
                }
            }

            if (useRules.Count > 0)
            {
                var bound = useRules.ToArray();
                var scan = new UseScan(bound, context.Compilation);
                context.RegisterSemanticModelAction(scan.AnalyzeTree);

                // Operations cost a tree for every body, so only the kinds that can call a candidate.
                if (scan.OperationKinds.Length > 0)
                {
                    context.RegisterOperationAction(
                        c => AnalyzeOperation(c.ReportDiagnostic, c.Operation, bound, c.CancellationToken),
                        scan.OperationKinds);
                }
            }

            if (conversionRules.Count > 0)
            {
                var bound = conversionRules.ToArray();
                context.RegisterOperationAction(c => AnalyzeConversion(c, bound), OperationKind.Conversion, OperationKind.Loop, OperationKind.Spread);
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
                var kinds = bound.SelectMany(r => r.Cases).Aggregate(SymbolKinds.None, (all, c) => all | c.Kinds);
                var syntaxKinds = Names.DeclaringKinds.Where(k => (Names.KindsDeclaredBy(k) & kinds) != 0).ToArray();
                if (syntaxKinds.Length > 0)
                {
                    context.RegisterSyntaxNodeAction(c => AnalyzeNames(c, compilation, bound), syntaxKinds);
                }
            }

            if (typeRules.Count > 0)
            {
                RegisterDeclaredTypes(context, typeRules.ToArray());
            }

            if (baseRules.Count > 0)
            {
                var bound = baseRules.ToArray();
                context.RegisterSymbolAction(c => AnalyzeBases(c, bound), SymbolKind.NamedType);
            }

            if (counterpartRules.Count > 0)
            {
                RegisterCounterparts(context, counterpartRules.ToArray(), live);
            }

            if (multipleRules.Count > 0)
            {
                RegisterMultiples(context, multipleRules.ToArray(), live);
            }

            if (nameofRules.Count > 0)
            {
                var bound = nameofRules.ToArray();
                context.RegisterSyntaxNodeAction(c => AnalyzeNameof(c, bound), SyntaxKind.InvocationExpression);
            }

            if (stringContentRules.Count > 0)
            {
                var bound = stringContentRules.ToArray();
                context.RegisterSyntaxNodeAction(c => AnalyzeStringContent(c, bound), StringKinds);
            }

            if (valueRules.Count > 0)
            {
                var bound = valueRules.ToArray();
                context.RegisterOperationAction(c => AnalyzeValue(c, bound), ValueKinds);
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

        /// <summary>The test of the declaration a case checks; null for `forbid` of references.</summary>
        private static SymbolPredicate? DeclarationOf(RuleEffect effect) => effect switch
        {
            ForbidAttribute forbidAttribute => forbidAttribute.Declaration,
            ForbidModifier forbidModifier => forbidModifier.Declaration,
            RequireModifier requireModifier => requireModifier.Declaration,
            RequireAttribute requireAttribute => requireAttribute.Declaration,
            RequireBase requireBase => requireBase.Declaration,
            ForbidName forbidName => forbidName.Declaration,
            RequireName requireName => requireName.Declaration,
            ForbidFile forbidFile => forbidFile.Declaration,
            RequireFile requireFile => requireFile.Declaration,
            DeclaredType declaredType => declaredType.Declaration,
            ForbidBase forbidBase => forbidBase.Declaration,
            ForbidMultiple multiple => multiple.Declaration,
            Counterpart { Require: false } counterpart => counterpart.Declaration,
            Counterpart counterpart => counterpart.Owner,
            _ => null,
        };

        /// <summary>
        /// Reports each comment of the form `TODO(RuleId): note` that names one of the rule set's
        /// rules, on the whole comment. Deleting the comment clears it.
        /// </summary>
        private void AnalyzeMarkers(SyntaxTreeAnalysisContext context)
        {
            if (!Markers.MayBeIn(context.Tree.GetText(context.CancellationToken)))
            {
                return;
            }

            foreach (var (comment, ruleId, note) in Markers.In(context.Tree.GetRoot(context.CancellationToken)))
            {
                if (_markers.TryGetValue(ruleId, out var descriptor))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        descriptor,
                        Location.Create(context.Tree, comment.Span),
                        DiagnosticArguments.MarkerProperties,
                        note));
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

            string? display = null;
            string? site = null;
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
                            display ??= Shown.Name(symbol);
                            site ??= DescribeSite(symbol);
                            context.ReportDiagnostic(DiagnosticArguments.Create(match.Descriptor, token.GetLocation(), match.Number, display, match.Keyword, site, name: DiagnosticArguments.NameOf(symbol)));
                        }
                    }
                }
            }

            foreach (var rule in requireRules)
            {
                // The first case that matches reports. One with type variables matches when a
                // binding of them leaves the declaration without its occurrence, and reports each such binding.
                var place = Place.Of(symbol.Locations.FirstOrDefault()?.SourceTree);
                RequireCase? match = null;
                List<RequireCase.Failure>? failures = null;
                foreach (var @case in rule.Cases)
                {
                    if (@case.HasVariables
                        ? @case.CanRelate(symbol) && @case.Declaration(symbol, symbol, null, place) && (failures = @case.Failures((INamedTypeSymbol)symbol)).Count > 0
                        : @case.IsMissing(symbol) && @case.Declaration(symbol, symbol, null, place))
                    {
                        match = @case;
                        break;
                    }
                }

                if (match == null || symbol.Locations.IsEmpty)
                {
                    continue;
                }

                var target = match.Keyword ?? match.Target ?? Shown.Name(match.Types[0]);
                display ??= Shown.Name(symbol);
                site ??= DescribeSite(symbol);
                if (match.HasVariables)
                {
                    foreach (var failure in failures!)
                    {
                        context.ReportDiagnostic(DiagnosticArguments.Create(
                            match.Descriptor,
                            BaseListLocation(symbol, failure.Through, context.Compilation, context.CancellationToken) ?? symbol.Locations[0],
                            match.Number,
                            display,
                            target,
                            site,
                            name: DiagnosticArguments.NameOf(symbol),
                            variables: failure.Values.Display()));
                    }

                    continue;
                }

                context.ReportDiagnostic(DiagnosticArguments.Create(match.Descriptor, symbol.Locations[0], match.Number, display, target, site, name: DiagnosticArguments.NameOf(symbol)));
            }
        }

        /// <summary>
        /// The base-list entry of a declaration of <paramref name="symbol"/>, across its partial
        /// declarations, that names <paramref name="type"/>; null when none does, as when a base
        /// type brings it in.
        /// </summary>
        private static Location? BaseListLocation(ISymbol symbol, ITypeSymbol type, Compilation compilation, CancellationToken cancellationToken)
        {
            foreach (var reference in symbol.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(cancellationToken) is not BaseTypeDeclarationSyntax { BaseList: { } list } declaration)
                {
                    continue;
                }

                // Only a binding that fails reaches here, so a model of its own costs little.
#pragma warning disable RS1030
                var model = compilation.GetSemanticModel(declaration.SyntaxTree);
#pragma warning restore RS1030
                foreach (var entry in list.Types)
                {
                    if (SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(entry.Type, cancellationToken).Type, type))
                    {
                        return entry.GetLocation();
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Name tests: each name a declaration writes, where the code's author chooses it. A
        /// `forbid` reports a name that passes its tests; a `require` reports one that doesn't,
        /// with the name that would. The diagnostic goes on the name.
        /// </summary>
        private static void AnalyzeNames(SyntaxNodeAnalysisContext context, Compilation compilation, NameRule[] rules)
        {
            // A name's tests read only its text, and the kinds a declaration can declare show in its
            // syntax, so a name no case can report needs no symbol.
            var kinds = Names.KindsDeclaredBy(context.Node);
            if (!Names.Identifiers(context.Node).Any(identifier => MayReport(rules, kinds, identifier.ValueText)))
            {
                return;
            }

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
                    context.ReportDiagnostic(DiagnosticArguments.Create(match.Descriptor, identifier.GetLocation(), match.Number, display, name, site, expected, name));
                }
            }
        }

        private static bool MayReport(NameRule[] rules, SymbolKinds kinds, string name)
        {
            foreach (var rule in rules)
            {
                foreach (var @case in rule.Cases)
                {
                    if ((@case.Kinds & kinds) != 0 && @case.Name.Matches(name) != @case.Require)
                    {
                        return true;
                    }
                }
            }

            return false;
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

            string? display = null;
            string? site = null;
            var place = Place.Of(type.Locations[0].SourceTree);
            foreach (var rule in rules)
            {
                foreach (var @case in rule.Cases)
                {
                    // The file test reads only names, so it goes first.
                    if (@case.Require)
                    {
                        if (@case.File.AnyDeclarationMatches(type) || !@case.Declaration(type, type, null, place))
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
                        if (matching.Count == 0 || !@case.Declaration(type, type, null, place))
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

                void Report(FileRuleCase @case, Location location, string file, string expected)
                {
                    display ??= DescribeDeclaration(type);
                    site ??= DescribeSite(type);
                    context.ReportDiagnostic(DiagnosticArguments.Create(@case.Descriptor, location, @case.Number, display, file, site, expected, DiagnosticArguments.NameOf(type)));
                }
            }
        }

        /// <summary>A declaration for a message: a parameter, local or type parameter by its name alone.</summary>
        private static string DescribeDeclaration(ISymbol symbol) => symbol switch
        {
            IParameterSymbol or ILocalSymbol or ITypeParameterSymbol or IRangeVariableSymbol => symbol.Name,
            _ => Shown.Name(symbol),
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

        /// <summary>The targets an attribute's AttributeUsage allows, its own or inherited; with none, it goes anywhere.</summary>
        private static AttributeTargets UsageOf(INamedTypeSymbol attribute)
        {
            for (var type = attribute; type != null; type = type.BaseType)
            {
                var usage = type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.AttributeUsageAttribute");
                if (usage is { ConstructorArguments.Length: > 0 } && usage.ConstructorArguments[0].Value is int targets)
                {
                    return (AttributeTargets)targets;
                }
            }

            return AttributeTargets.All;
        }

        /// <summary>What an attribute on the symbol applies to; none for a symbol no attribute goes on.</summary>
        private static AttributeTargets TargetOf(ISymbol symbol) => symbol switch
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
            _ => 0,
        };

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
                var match = rule.Cases.FirstOrDefault(c => c.Types.Any(t => SymbolResolver.IsAttributeOf(type, t, c.Derived)) && c.Declaration(declaration, declaration, null, Place.Of(attribute.SyntaxTree)));
                if (match == null)
                {
                    continue;
                }

                // An assembly's display string carries its version and key; its name is enough.
                var display = declaration is IAssemblySymbol assembly
                    ? assembly.Name
                    : Shown.Name(declaration);
                var target = Shown.Name(type);
                var site = declaration is IAssemblySymbol ? display : DescribeSite(declaration);
                context.ReportDiagnostic(DiagnosticArguments.Create(match.Descriptor, attribute.GetLocation(), match.Number, display, target, site, name: declaration is IAssemblySymbol ? display : DiagnosticArguments.NameOf(declaration)));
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
        private static void AnalyzeName(Action<Diagnostic> report, NameSymbols symbols, SimpleNameSyntax name, UseRule[] rules, CancellationToken cancellationToken)
        {
            var model = symbols.Model;
            if (name is IdentifierNameSyntax { IsVar: true } var)
            {
                AnalyzeVar(report, symbols, var, rules, cancellationToken);
                return;
            }

            var symbol = symbols.SymbolOf(name);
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
                ObjectCreationExpressionSyntax creation when creation.Type == outermost => symbols.SymbolOf(creation),
                AttributeSyntax attribute when attribute.Name == outermost => symbols.SymbolOf(attribute),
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
                var inferred = method.TypeArguments.SelectMany(Components).ToList();
                if (MayReport(model, name, inferred, rules, cancellationToken))
                {
                    candidates.AddRange(Unnamed(symbols.SymbolOf, inferred, invocation?.ArgumentList));
                }
            }

            Report(report, model, name, name.GetLocation(), candidates, rules, cancellationToken);
        }

        /// <summary>
        /// The C# keywords that name a type, with the metadata name of the type each names. `nint`
        /// and `nuint` are contextual, so source writes them as identifiers.
        /// </summary>
        private static readonly ImmutableDictionary<string, string> KeywordTypes = new Dictionary<string, string>
        {
            ["bool"] = "Boolean", ["byte"] = "Byte", ["sbyte"] = "SByte", ["char"] = "Char",
            ["decimal"] = "Decimal", ["double"] = "Double", ["float"] = "Single",
            ["int"] = "Int32", ["uint"] = "UInt32", ["long"] = "Int64", ["ulong"] = "UInt64",
            ["short"] = "Int16", ["ushort"] = "UInt16", ["object"] = "Object", ["string"] = "String",
            ["nint"] = "IntPtr", ["nuint"] = "UIntPtr",
        }.ToImmutableDictionary();

        /// <summary>
        /// A type written without a simple name: a keyword such as `int`, which names its type;
        /// `T?` for a value type, which names `Nullable&lt;T&gt;`; and a tuple type such as
        /// `(int, string)`, which names a `ValueTuple`. The diagnostic goes on the whole syntax, as
        /// it goes on the whole of `Nullable&lt;int&gt;`. `string?` names `string` alone, which
        /// its keyword reports.
        /// </summary>
        private static void AnalyzeTypeSyntax(Action<Diagnostic> report, NameSymbols symbols, TypeSyntax type, UseRule[] rules, CancellationToken cancellationToken)
        {
            var model = symbols.Model;
            var symbol = symbols.SymbolOf(type) ?? model.GetTypeInfo(type, cancellationToken).Type;
            if (symbol is not ITypeSymbol named || named.TypeKind == TypeKind.Error)
            {
                return;
            }

            if (type is NullableTypeSyntax && named.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
            {
                return;
            }

            Report(report, model, type, type.GetLocation(), new ISymbol[] { named }, rules, cancellationToken);
        }

        /// <summary>
        /// `var` stands for the type the compiler infers for it. A type that the initializer
        /// names is reported there, so `var` reports only the types the code doesn't name.
        /// </summary>
        private static void AnalyzeVar(Action<Diagnostic> report, NameSymbols symbols, IdentifierNameSyntax var, UseRule[] rules, CancellationToken cancellationToken)
        {
            var model = symbols.Model;
            IEnumerable<ITypeSymbol> types;
            SyntaxNode? source;
            switch (var.Parent)
            {
                case VariableDeclarationSyntax declaration when declaration.Type == var:
                    types = new[] { symbols.TypeOfVar(var)! };
                    source = declaration.Variables.FirstOrDefault()?.Initializer?.Value;
                    break;
                case ForEachStatementSyntax forEach when forEach.Type == var:
                    types = new[] { symbols.TypeOfVar(var)! };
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

            var inferred = types.SelectMany(Components).ToList();
            if (!MayReport(model, var, inferred, rules, cancellationToken))
            {
                return;
            }

            var candidates = Unnamed(symbols.SymbolOf, inferred, source).ToList();
            Report(report, model, var, var.GetLocation(), candidates, rules, cancellationToken);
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
        private static void AnalyzeImplicitSyntax(Action<Diagnostic> report, SemanticModel model, SyntaxNode node, UseRule[] rules, CancellationToken cancellationToken)
        {
            var candidates = new List<ISymbol?>();
            SyntaxToken at;
            switch (node)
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

            Report(report, model, node, at.GetLocation(), candidates.OfType<ISymbol>().ToList(), rules, cancellationToken);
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
        private static void AnalyzeOperation(Action<Diagnostic> report, IOperation operation, UseRule[] rules, CancellationToken cancellationToken)
        {
            var model = operation.SemanticModel;
            if (model == null)
            {
                return;
            }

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
                case IConversionOperation { OperatorMethod: { } method } conversion:
                    candidates = new[] { method };
                    location = ConvertedValue(conversion).GetLocation();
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
                    var elements = Components(array.ElementType).ToList();
                    candidates = MayReport(model, syntax, elements, rules, cancellationToken)
                        ? Unnamed(node => model.GetSymbolInfo(node, cancellationToken).Symbol, elements, implicitArray.Initializer)
                        : Enumerable.Empty<ISymbol>();
                    location = implicitArray.NewKeyword.GetLocation();
                    break;
                default:
                    return;
            }

            Report(report, model, syntax, location, candidates.OfType<ISymbol>().ToList(), rules, cancellationToken);
        }

        /// <summary>
        /// Reports an expression used as another type: a conversion, implicit or written, or the
        /// collection of a `foreach` or of a spread in a collection expression, used as the type
        /// whose GetEnumerator the loop or the spread calls. The type
        /// converted from is the expression's own: of conversions nested at one place, only the
        /// outermost is a use.
        /// </summary>
        private static void AnalyzeConversion(OperationAnalysisContext context, ConversionRule[] rules)
        {
            var operation = context.Operation;
            var model = operation.SemanticModel;
            if (model == null)
            {
                return;
            }

            IOperation converted;
            ITypeSymbol? target;
            Location location;
            switch (operation)
            {
                case IConversionOperation conversion:
                    if ((conversion.Parent is IForEachLoopOperation owner && owner.Collection == conversion)
                        || (conversion.Parent is IConversionOperation outer && outer.Syntax == conversion.Syntax))
                    {
                        return;
                    }

                    converted = conversion.Operand;
                    while (converted is IConversionOperation inner && inner.Syntax == conversion.Syntax)
                    {
                        converted = inner.Operand;
                    }

                    target = conversion.Type;
                    location = ConversionLocation(conversion);
                    break;
                case IForEachLoopOperation { Syntax: CommonForEachStatementSyntax statement } loop:
                    converted = loop.Collection;
                    while (converted is IConversionOperation { IsImplicit: true } implicitConversion)
                    {
                        converted = implicitConversion.Operand;
                    }

                    target = model.GetForEachStatementInfo(statement).GetEnumeratorMethod?.ContainingType;
                    location = converted.Syntax.GetLocation();
                    break;
                case ISpreadOperation { Operand: { Type: { } spreadType } operand, Syntax: SpreadElementSyntax spread }:
                    converted = operand;
                    while (converted is IConversionOperation { IsImplicit: true } implicitConversion)
                    {
                        converted = implicitConversion.Operand;
                    }

                    target = SpreadEnumerable(model, spread.Expression, spreadType);
                    location = converted.Syntax.GetLocation();
                    break;
                default:
                    return;
            }

            var source = converted.Type;
            if (source == null || target == null || SymbolEqualityComparer.Default.Equals(source, target))
            {
                return;
            }

            var cancellationToken = context.CancellationToken;
            var at = converted.Syntax;
            string? site = null;
            ISymbol? scope = null;
            var scopeFound = false;
            ReferenceContext? reference = null;
            var place = Place.Of(at.SyntaxTree);
            foreach (var rule in rules)
            {
                // The first case that matches reports, with that case's message.
                foreach (var @case in rule.Cases)
                {
                    // The conversion leaves the source: a target that still matches it is no use as another type.
                    if (!@case.Target(target, target.ContainingSymbol, null, null) || @case.Source(target, target.ContainingSymbol, null, null))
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
                        reference ??= new ReferenceContext(at, operation switch
                        {
                            IForEachLoopOperation forEach => forEach.Collection,
                            ISpreadOperation spread => spread.Operand,
                            _ => operation,
                        }, model, cancellationToken);
                    }

                    if (!@case.Occurrence(source, scope, reference, place))
                    {
                        continue;
                    }

                    site ??= DescribeSite(model.GetEnclosingSymbol(at.SpanStart, cancellationToken));
                    var from = Shown.Name(source);
                    var to = Shown.Name(target);
                    context.ReportDiagnostic(DiagnosticArguments.Create(@case.Descriptor, location, @case.Number, from, to, site));
                    break;
                }
            }
        }

        /// <summary>
        /// The type whose GetEnumerator a spread calls, which is the one a `foreach` over the same
        /// expression calls. Roslyn doesn't give it for a spread, so a `foreach` is bound in its
        /// place. Where no statement can be bound, as in a field's initializer, it is the type of
        /// an accessible GetEnumerator without parameters, or else the sequence interface the
        /// type implements.
        /// </summary>
        private static ITypeSymbol? SpreadEnumerable(SemanticModel model, ExpressionSyntax collection, ITypeSymbol type)
        {
            var loop = SyntaxFactory.ForEachStatement(SyntaxFactory.IdentifierName("var"), SyntaxFactory.Identifier("_"), collection.WithoutTrivia(), SyntaxFactory.Block());
            if (model.TryGetSpeculativeSemanticModel(collection.SpanStart, loop, out var speculative))
            {
                return speculative.GetForEachStatementInfo(loop).GetEnumeratorMethod?.ContainingType;
            }

            var methods = model.LookupSymbols(collection.SpanStart, type, "GetEnumerator")
                .OfType<IMethodSymbol>()
                .Where(method => !method.IsStatic && method.Parameters.IsEmpty)
                .ToList();
            if (methods.Count == 1)
            {
                return methods[0].ContainingType;
            }

            var interfaces = type is INamedTypeSymbol { TypeKind: TypeKind.Interface } self ? type.AllInterfaces.Add(self) : type.AllInterfaces;
            var sequences = interfaces.Where(candidate => candidate.ConstructedFrom.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T).ToList();
            if (sequences.Count == 1)
            {
                return sequences[0];
            }

            return interfaces.FirstOrDefault(candidate => candidate.SpecialType == SpecialType.System_Collections_IEnumerable);
        }

        /// <summary>
        /// Where a conversion is reported: at the expression converted, except that an extension
        /// method's receiver, as in `query.ToList()`, reports at the method's name. A cast reports
        /// at its operand: `(Money)[|amount|]`.
        /// </summary>
        private static Location ConversionLocation(IConversionOperation conversion)
        {
            if (conversion.Parent is IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation { TargetMethod.IsExtensionMethod: true, Syntax: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } } })
            {
                var receiver = access.Expression;
                while (receiver is ParenthesizedExpressionSyntax parenthesized)
                {
                    receiver = parenthesized.Expression;
                }

                if (receiver == conversion.Syntax || access.Expression == conversion.Syntax)
                {
                    return access.Name.GetLocation();
                }
            }

            return ConvertedValue(conversion).GetLocation();
        }

        /// <summary>
        /// The value a conversion converts: the operand of a cast or an `as`, otherwise the
        /// expression itself, since an implicit conversion has its operand's syntax.
        /// </summary>
        private static SyntaxNode ConvertedValue(IConversionOperation conversion) => conversion.Syntax switch
        {
            CastExpressionSyntax cast => Unparenthesized(cast.Expression),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AsExpression) => Unparenthesized(binary.Left),
            var syntax => syntax,
        };

        private static ExpressionSyntax Unparenthesized(ExpressionSyntax expression)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            return expression;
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
        private static IEnumerable<ITypeSymbol> Unnamed(Func<SyntaxNode, ISymbol?> symbolOf, IEnumerable<ITypeSymbol> types, SyntaxNode? source)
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
                    && symbolOf(node) is { } symbol)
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
            System.Threading.CancellationToken cancellationToken) =>
            Match(report, model, at, location, candidates, rules, cancellationToken);

        /// <summary>
        /// Whether a rule matches one of <paramref name="candidates"/> at <paramref name="at"/>, as
        /// <see cref="Report"/> would find it. Finding the types a `var` or a generic call infers
        /// that its code doesn't name binds every name in that code, so it waits for a match.
        /// </summary>
        private static bool MayReport(SemanticModel model, SyntaxNode at, IReadOnlyList<ISymbol> candidates, UseRule[] rules, System.Threading.CancellationToken cancellationToken) =>
            Match(null, model, at, at.GetLocation(), candidates, rules, cancellationToken);

        /// <summary><see cref="Report"/>, or with no <paramref name="report"/>, whether it would report.</summary>
        private static bool Match(
            Action<Diagnostic>? report,
            SemanticModel model,
            SyntaxNode at,
            Location location,
            IReadOnlyList<ISymbol> candidates,
            UseRule[] rules,
            System.Threading.CancellationToken cancellationToken)
        {
            if (candidates.Count == 0)
            {
                return false;
            }

            var matched = false;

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

                    if (report == null)
                    {
                        return true;
                    }

                    site ??= DescribeSite(model.GetEnclosingSymbol(at.SpanStart, cancellationToken));
                    var display = Shown.Name(match);
                    report(DiagnosticArguments.Create(@case.Descriptor, location, @case.Number, display, display, site, name: DiagnosticArguments.NameOf(match)));
                    matched = true;
                    break;
                }
            }

            return matched;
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

            return symbol != null ? Shown.Name(symbol) : "<unknown>";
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
            /// <param name="derived">Whether an attribute deriving from one of <paramref name="types"/> counts too.</param>
            public AttributeCase(int number, DiagnosticDescriptor descriptor, ImmutableArray<INamedTypeSymbol> types, bool derived, SymbolTest declaration)
            {
                Number = number;
                Descriptor = descriptor;
                Types = types;
                Derived = derived;
                Declaration = declaration;
            }

            /// <summary>Whether an attribute deriving from one of <see cref="Types"/> counts too.</summary>
            public bool Derived { get; }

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
            public NameRuleCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, NameShape name, bool require, SymbolKinds kinds)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                Name = name;
                Require = require;
                Kinds = kinds;
            }

            /// <summary>The kinds of declaration <see cref="Declaration"/> can match.</summary>
            public SymbolKinds Kinds { get; }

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

        /// <summary>
        /// `require modifier M`, with <see cref="Keyword"/>, `require attribute T`, with
        /// <see cref="Types"/>, or `require base X`, with <see cref="Relation"/>.
        /// </summary>
        private sealed class RequireCase
        {
            /// <param name="relation">Whether a type has a base class or interface that matches X.</param>
            /// <param name="target">What {expected} prints.</param>
            public RequireCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, SymbolTest relation, string target)
                : this(number, descriptor, declaration, null, ImmutableArray<INamedTypeSymbol>.Empty)
            {
                Relation = relation;
                Target = target;
            }

            /// <summary>`require base X`, where X uses type variables that <paramref name="bindings"/> bind.</summary>
            /// <param name="relation">Whether a type has a base class or interface that matches X, with the variables bound.</param>
            /// <param name="variables">The variables, in the order of the message's slots.</param>
            public RequireCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, VariableTest relation, string target, ImmutableArray<string> variables, Binding[] bindings)
                : this(number, descriptor, declaration, null, ImmutableArray<INamedTypeSymbol>.Empty)
            {
                VariableRelation = relation;
                Target = target;
                _variables = variables.ToArray();
                _bindings = bindings;
            }

            private readonly string[] _variables = new string[0];

            private readonly Binding[] _bindings = new Binding[0];

            /// <summary>Whether the case has type variables, so is checked once for each match of its bindings.</summary>
            public bool HasVariables => VariableRelation != null;

            public VariableTest? VariableRelation { get; }

            /// <summary>A condition that binds type variables, resolved: each construction of one of <see cref="Targets"/> binds them.</summary>
            public sealed class Binding
            {
                public Binding(ImmutableArray<INamedTypeSymbol> targets, TypeArguments arguments)
                {
                    Targets = targets;
                    Arguments = arguments;
                }

                public ImmutableArray<INamedTypeSymbol> Targets { get; }

                public TypeArguments Arguments { get; }
            }

            /// <summary>A binding of the variables that leaves the declaration without its occurrence.</summary>
            public sealed class Failure
            {
                public Failure(TypeValues values, ITypeSymbol through)
                {
                    Values = values;
                    Through = through;
                }

                public TypeValues Values { get; }

                /// <summary>The construction the first binding condition matched, whose base-list entry the diagnostic goes on.</summary>
                public ITypeSymbol Through { get; }
            }

            /// <summary>The bindings resolved against <paramref name="binding"/>'s compilation; null when one can't match, so nothing binds.</summary>
            public static Binding[]? Bindings(SymbolPredicate.Binding binding, ImmutableArray<TypeBinding> bindings)
            {
                var resolved = new Binding[bindings.Length];
                for (var i = 0; i < bindings.Length; i++)
                {
                    var targets = binding.Resolve(bindings[i].Reference).OfType<INamedTypeSymbol>().ToImmutableArray();
                    TypeArguments.Split(bindings[i].Reference, out var references);
                    if (targets.IsEmpty || !TypeArguments.TryResolve(binding, references, out var arguments) || arguments == null)
                    {
                        return null;
                    }

                    resolved[i] = new Binding(targets, arguments);
                }

                return resolved;
            }

            /// <summary>Whether the symbol could have a base class or interface of its choosing.</summary>
            public bool CanRelate(ISymbol symbol) =>
                symbol is INamedTypeSymbol { IsStatic: false, TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface };

            /// <summary>
            /// Each binding of the variables that the type matches and that leaves it without its
            /// occurrence. The bindings come from the constructions of each binding condition's
            /// type, each with the bindings of the conditions before it; a variable bound twice
            /// must be bound to one type.
            /// </summary>
            public List<Failure> Failures(INamedTypeSymbol type)
            {
                var found = new List<(TypeValues Values, ITypeSymbol? Through)> { (new TypeValues(_variables), null) };
                foreach (var binding in _bindings)
                {
                    var next = new List<(TypeValues Values, ITypeSymbol? Through)>();
                    foreach (var construction in SymbolPredicate.BasesOf(type))
                    {
                        if (construction is not INamedTypeSymbol named || !IsOneOf(named.OriginalDefinition, binding.Targets))
                        {
                            continue;
                        }

                        foreach (var (values, through) in found)
                        {
                            foreach (var bound in binding.Arguments.Bindings(named.TypeArguments, values))
                            {
                                if (!Contains(next, bound))
                                {
                                    next.Add((bound, through ?? named));
                                }
                            }
                        }
                    }

                    found = next;
                }

                var failures = new List<Failure>();
                foreach (var (values, through) in found)
                {
                    if (through != null && !VariableRelation!(type, values))
                    {
                        failures.Add(new Failure(values, through));
                    }
                }

                return failures;
            }

            private static bool IsOneOf(INamedTypeSymbol definition, ImmutableArray<INamedTypeSymbol> targets)
            {
                foreach (var target in targets)
                {
                    if (SymbolEqualityComparer.Default.Equals(definition, target))
                    {
                        return true;
                    }
                }

                return false;
            }

            private static bool Contains(List<(TypeValues Values, ITypeSymbol? Through)> found, TypeValues values)
            {
                foreach (var (other, _) in found)
                {
                    if (other.SameAs(values))
                    {
                        return true;
                    }
                }

                return false;
            }

            /// <param name="derived">Whether an attribute deriving from one of <paramref name="types"/> counts too.</param>
            public RequireCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, string? keyword, ImmutableArray<INamedTypeSymbol> types, bool derived = false)
            {
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                Keyword = keyword;
                Types = types;
                _derived = derived;
                _usages = types.Select(UsageOf).ToArray();
            }

            /// <summary>For each of <see cref="Types"/>, the targets its AttributeUsage allows.</summary>
            private readonly AttributeTargets[] _usages;

            /// <summary>Whether an attribute deriving from one of <see cref="Types"/> counts too.</summary>
            private readonly bool _derived;

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Declaration { get; }

            public string? Keyword { get; }

            public ImmutableArray<INamedTypeSymbol> Types { get; }

            public SymbolTest? Relation { get; }

            public string? Target { get; }

            /// <summary>Whether the symbol could carry the occurrence and doesn't.</summary>
            public bool IsMissing(ISymbol symbol)
            {
                // A static class can neither implement an interface nor derive from a class.
                if (Relation != null)
                {
                    return CanRelate(symbol) && !Relation(symbol, symbol.ContainingSymbol, null, null);
                }

                if (Keyword != null)
                {
                    return Modifiers.CanSpell(symbol, Keyword) && !Modifiers.Has(symbol, Keyword);
                }

                var target = TargetOf(symbol);
                return _usages.Any(usage => (usage & target) != 0)
                    && !symbol.GetAttributes().Any(a => a.AttributeClass is { } attribute && Types.Any(t => SymbolResolver.IsAttributeOf(attribute, t, _derived)));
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

        /// <summary>A rule's `forbid X as Y` cases, bound to a compilation.</summary>
        private sealed class ConversionRule
        {
            public ConversionRule(RuleDefinition rule, ConversionCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public ConversionCase[] Cases { get; }
        }

        private sealed class ConversionCase
        {
            public ConversionCase(int number, DiagnosticDescriptor descriptor, SymbolTest source, SymbolTest target, SymbolTest occurrence, bool usesScope, bool usesReference)
            {
                Number = number;
                Descriptor = descriptor;
                Source = source;
                Target = target;
                Occurrence = occurrence;
                UsesScope = usesScope;
                UsesReference = usesReference;
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            /// <summary>X: tests a type on its own.</summary>
            public SymbolTest Source { get; }

            /// <summary>Y: tests a type on its own.</summary>
            public SymbolTest Target { get; }

            /// <summary>Tests the type converted from where the conversion is.</summary>
            public SymbolTest Occurrence { get; }

            public bool UsesScope { get; }

            public bool UsesReference { get; }
        }

        private sealed class UseCase
        {
            public UseCase(int number, DiagnosticDescriptor descriptor, SymbolTest target, bool usesScope, bool usesReference, Candidates candidates)
            {
                Number = number;
                Descriptor = descriptor;
                Target = target;
                UsesScope = usesScope;
                UsesReference = usesReference;
                Candidates = candidates;
            }

            /// <summary>The case's number in its rule, from 1.</summary>
            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            public SymbolTest Target { get; }

            public bool UsesScope { get; }

            public bool UsesReference { get; }

            /// <summary>What <see cref="Target"/> can match, as far as names tell.</summary>
            public Candidates Candidates { get; }
        }

        /// <summary>
        /// Finds the references `forbid` tests, in one pass over each document. A name is bound
        /// only when its spelling can refer to a candidate, so a document that names none is never
        /// bound for these rules. A name in executable code takes its symbol from its body's
        /// operation tree (<see cref="NameSymbols"/>), so a rule whose candidates any name can
        /// spell, such as a type others derive from, costs about one operation tree per body.
        /// References without a name of their own (operators, indexers, conversions, the members
        /// behind `foreach`, `await`, queries and collection initializers) are bound only when a
        /// candidate has a name C# gives such a member. Names in documentation comments are not
        /// references.
        /// </summary>
        private sealed class UseScan
        {
            private static readonly string[] ForEachMembers =
                { "GetEnumerator", "GetAsyncEnumerator", "MoveNext", "MoveNextAsync", "Current", "Dispose", "DisposeAsync", "Deconstruct", "op_Implicit", "op_Explicit" };

            private static readonly string[] AwaitMembers = { "GetAwaiter", "IsCompleted", "GetResult" };

            private static readonly string[] DeconstructionMembers = { "Deconstruct", "op_Implicit", "op_Explicit" };

            /// <summary>
            /// What an implicit invocation can call: a constructor through `base(…)` or `this(…)`,
            /// a collection initializer's Add, an interpolated string handler's appends, and the
            /// methods behind query clauses.
            /// </summary>
            private static readonly string[] InvokedMembers =
            {
                Candidates.Constructor, "Add", "AppendLiteral", "AppendFormatted",
                "Select", "SelectMany", "Where", "Join", "GroupJoin", "GroupBy",
                "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Cast",
            };

            private static readonly string[] ConversionMembers = { "op_Implicit", "op_Explicit" };

            private static readonly string[] IndexerMembers = { Candidates.Indexer };

            /// <summary>`store[^1]` and `store[1..]`: an indexer, Length or Count to count from the end, Slice or Substring for a range.</summary>
            private static readonly string[] ImplicitIndexerMembers = { Candidates.Indexer, "Length", "Count", "Slice", "Substring" };

            private static readonly string[] DeconstructMembers = { "Deconstruct" };

            private static readonly string[] ConstructorMembers = { Candidates.Constructor };

            private readonly UseRule[] _rules;
            private readonly Candidates _candidates;
            private readonly Lazy<HashSet<string>> _globalAliases;
            private readonly bool _forEach;
            private readonly bool _await;
            private readonly bool _deconstruction;
            private readonly bool _collectionExpressions;
            private readonly bool _implicitCreations;
            private readonly bool _implicitArrays;

            public UseScan(UseRule[] rules, Compilation compilation)
            {
                _rules = rules;
                _candidates = Candidates.Union(rules.SelectMany(r => r.Cases).Select(c => c.Candidates));
                _globalAliases = new Lazy<HashSet<string>>(() => GlobalAliases(compilation), LazyThreadSafetyMode.ExecutionAndPublication);

                var candidates = _candidates;
                _forEach = candidates.MayMatchMember(ForEachMembers);
                _await = candidates.MayMatchMember(AwaitMembers);
                _deconstruction = candidates.MayMatchMember(DeconstructionMembers);

                // A collection expression calls a constructor, or a builder method of any name.
                _collectionExpressions = candidates.Builders || candidates.MayMatchMember(ConstructorMembers);
                _implicitCreations = candidates.InferredTypes || candidates.MayMatchMember(ConstructorMembers);
                _implicitArrays = candidates.InferredTypes;

                var kinds = new List<OperationKind>();
                if (candidates.MayMatchMember(InvokedMembers))
                {
                    kinds.Add(OperationKind.Invocation);
                }

                if (candidates.MayMatchOperator)
                {
                    kinds.AddRange(new[] { OperationKind.BinaryOperator, OperationKind.UnaryOperator, OperationKind.CompoundAssignment, OperationKind.Increment, OperationKind.Decrement });
                }

                if (candidates.MayMatchMember(ConversionMembers))
                {
                    kinds.Add(OperationKind.Conversion);
                }

                if (candidates.MayMatchMember(IndexerMembers))
                {
                    kinds.Add(OperationKind.PropertyReference);
                }

                if (candidates.MayMatchMember(ImplicitIndexerMembers))
                {
                    kinds.Add(OperationKind.ImplicitIndexerReference);
                }

                if (candidates.MayMatchMember(DeconstructMembers))
                {
                    kinds.Add(OperationKind.RecursivePattern);
                }

                OperationKinds = kinds.ToArray();
            }

            /// <summary>The operations to analyze as Roslyn finds them.</summary>
            public OperationKind[] OperationKinds { get; }

            public void AnalyzeTree(SemanticModelAnalysisContext context)
            {
                var model = context.SemanticModel;
                var cancellationToken = context.CancellationToken;
                var report = new Action<Diagnostic>(context.ReportDiagnostic);
                var symbols = new NameSymbols(model, cancellationToken);
                HashSet<string>? aliases = null;
                foreach (var node in model.SyntaxTree.GetRoot(cancellationToken).DescendantNodes(n => !IsGeneratedDeclaration(n)))
                {
                    switch (node)
                    {
                        case UsingDirectiveSyntax { Alias: { } alias }:
                            // An alias comes before the code in its scope, so it's known by the time a name uses it.
                            (aliases ??= new HashSet<string>()).Add(alias.Name.Identifier.ValueText);
                            break;
                        case SimpleNameSyntax name:
                            if (!IsNamespaceName(name) && MayBind(name, aliases))
                            {
                                AnalyzeName(report, symbols, name, _rules, cancellationToken);
                            }

                            break;
                        case PredefinedTypeSyntax keyword when KeywordTypes.TryGetValue(keyword.Keyword.ValueText, out var keywordType) && _candidates.MayBeSpelled(keywordType):
                        case NullableTypeSyntax when _candidates.MayBeSpelled("Nullable"):
                        case TupleTypeSyntax when _candidates.MayBeSpelled("ValueTuple"):
                            AnalyzeTypeSyntax(report, symbols, (TypeSyntax)node, _rules, cancellationToken);
                            break;
                        case CommonForEachStatementSyntax when _forEach:
                        case AwaitExpressionSyntax when _await:
                        case AssignmentExpressionSyntax { Left: TupleExpressionSyntax or DeclarationExpressionSyntax } when _deconstruction && node.IsKind(SyntaxKind.SimpleAssignmentExpression):
                            AnalyzeImplicitSyntax(report, model, node, _rules, cancellationToken);
                            break;
                        case CollectionExpressionSyntax when _collectionExpressions:
                        case ImplicitObjectCreationExpressionSyntax when _implicitCreations:
                        case ImplicitArrayCreationExpressionSyntax when _implicitArrays:
                            if (OperationOf(model, node, cancellationToken) is { } operation)
                            {
                                AnalyzeOperation(report, operation, _rules, cancellationToken);
                            }

                            break;
                    }
                }
            }

            /// <summary>
            /// Whether a simple name can bind to a candidate: its spelling names one, or an alias
            /// does, or it can stand for a type the code doesn't name, as `var` and a generic
            /// method whose type arguments are inferred do. A name where only a type can go, such
            /// as a parameter's type, names its type.
            /// </summary>
            private bool MayBind(SimpleNameSyntax name, HashSet<string>? aliases)
            {
                var text = name.Identifier.ValueText;
                return _candidates.MayBeSpelled(text)
                    || (KeywordTypes.TryGetValue(text, out var keywordType) && _candidates.MayBeSpelled(keywordType))
                    || (_candidates.InferredTypes && name is IdentifierNameSyntax identifier && (identifier.IsVar || !SyntaxFacts.IsInNamespaceOrTypeContext(identifier)))
                    || (aliases != null && aliases.Contains(text))
                    || _globalAliases.Value.Contains(text);
            }

            /// <summary>
            /// Whether a name is part of a namespace declaration's name or of `using N;`, so it
            /// names a namespace, which no rule reports.
            /// </summary>
            private static bool IsNamespaceName(SimpleNameSyntax name)
            {
                SyntaxNode outermost = name;
                while (outermost.Parent is QualifiedNameSyntax or AliasQualifiedNameSyntax)
                {
                    outermost = outermost.Parent;
                }

                return outermost.Parent switch
                {
                    BaseNamespaceDeclarationSyntax declaration => declaration.Name == outermost,
                    UsingDirectiveSyntax directive => directive.Alias == null && !directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) && directive.NamespaceOrType == outermost,
                    _ => false,
                };
            }

            /// <summary>The operation for <paramref name="node"/>, inside the implicit conversion to its target type if there is one.</summary>
            private static IOperation? OperationOf(SemanticModel model, SyntaxNode node, CancellationToken cancellationToken)
            {
                var operation = model.GetOperation(node, cancellationToken);
                while (operation is IConversionOperation { IsImplicit: true } conversion && conversion.Operand.Syntax == node)
                {
                    operation = conversion.Operand;
                }

                return operation;
            }

            /// <summary>The names of the compilation's `global using` aliases, which every document sees.</summary>
            private static HashSet<string> GlobalAliases(Compilation compilation)
            {
                var names = new HashSet<string>();
                foreach (var tree in compilation.SyntaxTrees)
                {
                    if (tree.GetRoot() is CompilationUnitSyntax unit)
                    {
                        foreach (var directive in unit.Usings)
                        {
                            if (directive.Alias != null && directive.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                            {
                                names.Add(directive.Alias.Name.Identifier.ValueText);
                            }
                        }
                    }
                }

                return names;
            }

            /// <summary>
            /// A declaration marked [GeneratedCode], which the analyzer leaves alone as it does
            /// generated documents.
            /// </summary>
            /// <remarks>Called for every node with children, so it allocates nothing.</remarks>
            private static bool IsGeneratedDeclaration(SyntaxNode node)
            {
                if (!(node is MemberDeclarationSyntax member))
                {
                    return false;
                }

                foreach (var list in member.AttributeLists)
                {
                    foreach (var attribute in list.Attributes)
                    {
                        if (RightmostName(attribute.Name) is "GeneratedCode" or "GeneratedCodeAttribute")
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            private static string RightmostName(NameSyntax name) => name switch
            {
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => "",
            };
        }
    }
}
