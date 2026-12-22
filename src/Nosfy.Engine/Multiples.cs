using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Nosfy.Engine
{
    public abstract partial class RuleSetAnalyzer
    {
        /// <summary>The symbol kinds a `forbid multiple` can count, with the kinds of declaration each stands for.</summary>
        private static readonly (SymbolKind Kind, SymbolKinds Kinds)[] MultipleKinds =
        {
            (SymbolKind.NamedType, SymbolKinds.NamedTypes | SymbolKinds.Other),
            (SymbolKind.Method, SymbolKinds.Method | SymbolKinds.Constructor),
            (SymbolKind.Property, SymbolKinds.Property),
            (SymbolKind.Field, SymbolKinds.Fields),
            (SymbolKind.Event, SymbolKinds.Event),
        };

        /// <summary>
        /// Registers the `forbid multiple` rules. In build mode, the symbol actions put each
        /// declaration in its groups and a compilation end action reports each group of two or
        /// more. In live mode, each declaration asks a table built the first time one does, and
        /// reports at once.
        /// </summary>
        private static void RegisterMultiples(CompilationStartAnalysisContext context, MultipleRule[] rules, bool live)
        {
            // Only the kinds some case's operand can match: UPS0104's `class|struct|record` never
            // visits a member.
            var kinds = rules.SelectMany(rule => rule.Cases).Aggregate(SymbolKinds.None, (all, c) => all | c.Kinds);
            var symbolKinds = MultipleKinds.Where(k => (k.Kinds & kinds) != 0).Select(k => k.Kind).ToArray();
            if (symbolKinds.Length > 0)
            {
                context.RegisterSymbolAction(c => AnalyzeMultiple(c, rules, live), symbolKinds);
            }

            if (!live)
            {
                context.RegisterCompilationEndAction(c => ReportMultiples(c, rules));
            }
        }

        /// <summary>
        /// Each case groups on its own: a declaration joins the groups of every case whose
        /// declaration test holds and that gives it a key, so one rule can flag a shared key in one
        /// case and a shared type in another.
        /// </summary>
        private static void AnalyzeMultiple(SymbolAnalysisContext context, MultipleRule[] rules, bool live)
        {
            var symbol = context.Symbol;
            if (!IsWrittenDeclaration(symbol) || symbol.Locations.IsEmpty || !symbol.Locations[0].IsInSource)
            {
                return;
            }

            var kind = SymbolKindsOf.Symbol(symbol);
            var place = Place.Of(symbol.Locations[0].SourceTree);
            foreach (var rule in rules)
            {
                foreach (var @case in rule.Cases)
                {
                    if ((@case.Kinds & kind) == 0)
                    {
                        continue;
                    }

                    var keys = @case.KeysOf(symbol, place, context.Compilation, context.CancellationToken);
                    if (keys.Count == 0)
                    {
                        continue;
                    }

                    if (live)
                    {
                        var table = @case.LiveTable(context.Compilation, context.CancellationToken);
                        foreach (var key in keys)
                        {
                            if (table.Group(key.Id) is { Count: > 1 } group)
                            {
                                Report(context.ReportDiagnostic, @case, symbol, key, group);
                            }
                        }
                    }
                    else
                    {
                        @case.Table.Add(symbol, keys);
                    }
                }
            }
        }

        /// <summary>Build mode: reports each declaration of each group of two or more.</summary>
        private static void ReportMultiples(CompilationAnalysisContext context, MultipleRule[] rules)
        {
            foreach (var @case in rules.SelectMany(rule => rule.Cases))
            {
                foreach (var group in @case.Table.Groups.Where(g => g.Count > 1))
                {
                    foreach (var member in group)
                    {
                        Report(context.ReportDiagnostic, @case, member.Key, member.Value, group);
                    }
                }
            }
        }

        private static void Report(Action<Diagnostic> report, MultipleCase @case, ISymbol symbol, MultipleKey key, IReadOnlyDictionary<ISymbol, MultipleKey> group)
        {
            var others = group.Where(member => !SymbolEqualityComparer.Default.Equals(member.Key, symbol))
                .OrderBy(member => Display(member.Key), StringComparer.Ordinal)
                .ToList();
            report(DiagnosticArguments.Create(
                @case.Descriptor,
                key.Location,
                @case.Number,
                Display(symbol),
                string.Join(", ", others.Select(member => Display(member.Key))),
                DescribeSite(symbol),
                group.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                DiagnosticArguments.NameOf(symbol),
                key.Shown,
                others.Select(member => member.Value.Location)));
        }

        /// <summary>A declaration's place in one group: the group's ID, what its placeholders print, and where to report it.</summary>
        private sealed class MultipleKey
        {
            public MultipleKey(string id, string[] shown, Location location)
            {
                Id = id;
                Shown = shown;
                Location = location;
            }

            public string Id { get; }

            public string[] Shown { get; }

            public Location Location { get; }
        }

        /// <summary>
        /// One semantic model per syntax tree for every `forbid multiple` case of a compilation, so
        /// cases that read the same property, as `by Config.WorkflowKey` and `by Config.Type`, bind
        /// its expression once.
        /// </summary>
        private sealed class SemanticModels
        {
            private readonly Compilation _compilation;
            private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new ConcurrentDictionary<SyntaxTree, SemanticModel>();

            public SemanticModels(Compilation compilation) => _compilation = compilation;

            public SemanticModel For(SyntaxTree tree) => _models.GetOrAdd(tree, t => _compilation.GetSemanticModel(t));
        }

        private sealed class MultipleRule
        {
            public MultipleRule(RuleDefinition rule, MultipleCase[] cases)
            {
                Rule = rule;
                Cases = cases;
            }

            public RuleDefinition Rule { get; }

            public MultipleCase[] Cases { get; }
        }

        /// <summary>A `forbid multiple` case bound to a compilation.</summary>
        private sealed class MultipleCase
        {
            private readonly string[] _variables;
            private readonly ImmutableArray<INamedTypeSymbol> _targets;
            private readonly TypeArguments? _arguments;
            private readonly bool _byBase;
            private readonly string? _property;
            private readonly string? _member;
            private MultipleTable? _live;

            private readonly SemanticModels _models;

            private MultipleCase(int number, DiagnosticDescriptor descriptor, SymbolTest declaration, SymbolKinds kinds, ForbidMultiple effect, ImmutableArray<INamedTypeSymbol> targets, TypeArguments? arguments, SemanticModels models)
            {
                Kinds = kinds;
                _models = models;
                Number = number;
                Descriptor = descriptor;
                Declaration = declaration;
                _variables = effect.Variables.ToArray();
                _targets = targets;
                _arguments = arguments;
                _byBase = effect.KeyReference != null;
                // `by P.Q`: P, and Q in the object P's declaration builds.
                var dot = effect.Property?.IndexOf('.') ?? -1;
                _property = dot < 0 ? effect.Property : effect.Property!.Substring(0, dot);
                _member = dot < 0 ? null : effect.Property!.Substring(dot + 1);
            }

            public int Number { get; }

            public DiagnosticDescriptor Descriptor { get; }

            /// <summary>The kinds of declaration the operand and filters can match; a key needs a type.</summary>
            public SymbolKinds Kinds { get; }

            /// <summary>The operand and the unindented `where` lines.</summary>
            public SymbolTest Declaration { get; }

            /// <summary>Build mode: the table the symbol actions fill.</summary>
            public MultipleTable Table { get; } = new MultipleTable();

            /// <returns>Null when C names no type the compilation has, so no declaration has a key.</returns>
            public static MultipleCase? Create(int number, DiagnosticDescriptor descriptor, ForbidMultiple effect, SymbolPredicate.Binding binding, SemanticModels models)
            {
                var targets = ImmutableArray<INamedTypeSymbol>.Empty;
                TypeArguments? arguments = null;
                if (effect.KeyReference != null)
                {
                    var definition = TypeArguments.Split(effect.KeyReference, out var references);
                    targets = binding.Resolve(definition).OfType<INamedTypeSymbol>().ToImmutableArray();
                    if (targets.IsEmpty || !TypeArguments.TryResolve(binding, references, out arguments) || arguments == null)
                    {
                        return null;
                    }
                }

                var kinds = effect.Declaration.CandidatesIn(binding).Kinds;
                if (effect.KeyReference != null || effect.Property != null)
                {
                    kinds &= SymbolKinds.NamedTypes | SymbolKinds.Other;
                }

                return new MultipleCase(number, descriptor, effect.Declaration.Bind(binding), kinds, effect, targets, arguments, models);
            }

            /// <summary>Live mode: a table of every declaration of the compilation's source, built the first time a declaration asks.</summary>
            public MultipleTable LiveTable(Compilation compilation, CancellationToken cancellationToken)
            {
                if (_live is { } built)
                {
                    return built;
                }

                var table = new MultipleTable();
                foreach (var type in SourceTypes(compilation.Assembly))
                {
                    foreach (var symbol in new ISymbol[] { type }.Concat(type.GetMembers().Where(m => m is not INamedTypeSymbol && IsWrittenDeclaration(m) && !m.Locations.IsEmpty && m.Locations[0].IsInSource)))
                    {
                        if ((Kinds & SymbolKindsOf.Symbol(symbol)) != 0)
                        {
                            table.Add(symbol, KeysOf(symbol, Place.Of(symbol.Locations[0].SourceTree), compilation, cancellationToken));
                        }
                    }
                }

                return Interlocked.CompareExchange(ref _live, table, null) ?? table;
            }

            /// <summary>The groups a declaration joins; none when the declaration test fails or the key has no value on it.</summary>
            public List<MultipleKey> KeysOf(ISymbol symbol, Place? place, Compilation compilation, CancellationToken cancellationToken)
            {
                var keys = new List<MultipleKey>();
                if (!Declaration(symbol, symbol, null, place))
                {
                    return keys;
                }

                if (_byBase)
                {
                    if (symbol is INamedTypeSymbol type)
                    {
                        BaseKeys(type, compilation, cancellationToken, keys);
                    }
                }
                else if (_property != null)
                {
                    if (symbol is INamedTypeSymbol type && PropertyKey(type, compilation, cancellationToken) is { } key)
                    {
                        keys.Add(key);
                    }
                }
                else
                {
                    keys.Add(new MultipleKey("", Array.Empty<string>(), symbol.Locations[0]));
                }

                return keys;
            }

            /// <summary>One key for each binding of C's variables among the type's base types, at the base-list entry that brings it in.</summary>
            private void BaseKeys(INamedTypeSymbol type, Compilation compilation, CancellationToken cancellationToken, List<MultipleKey> keys)
            {
                foreach (var construction in SymbolPredicate.BasesOf(type))
                {
                    if (construction is not INamedTypeSymbol named || !_targets.Any(t => SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, t)))
                    {
                        continue;
                    }

                    foreach (var values in _arguments!.Bindings(named.TypeArguments, new TypeValues(_variables)))
                    {
                        var types = _variables.Select(values.Get).ToArray();
                        if (types.Any(t => t == null || !Bindable(t)))
                        {
                            continue;
                        }

                        var id = string.Join("|", types.Select(t => t!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                        if (keys.Any(k => k.Id == id))
                        {
                            continue;
                        }

                        var (location, _) = EntryBringing(type, named, compilation, cancellationToken);
                        keys.Add(new MultipleKey(id, types.Select(t => Display(t!)).ToArray(), location ?? type.Locations[0]));
                    }
                }
            }

            /// <summary>
            /// The key of P's constant value on the type, from P's declaration on it or the nearest
            /// base declaration, at the type's identifier; null when P has no constant value there.
            /// </summary>
            private MultipleKey? PropertyKey(INamedTypeSymbol type, Compilation compilation, CancellationToken cancellationToken)
            {
                for (var property = FindProperty(type, _property!); property != null; property = property.OverriddenProperty)
                {
                    if (ConstantOf(property, _member, _models, cancellationToken) is { } value)
                    {
                        return new MultipleKey(value.Id, new[] { value.Shown }, type.Locations[0]);
                    }
                }

                return null;
            }

            /// <summary>
            /// P on the type: a property it declares or inherits, else the implementation of an
            /// interface's P, explicit or implicit, or the interface's default implementation.
            /// </summary>
            private static IPropertySymbol? FindProperty(INamedTypeSymbol type, string name)
            {
                for (var current = type; current != null; current = current.BaseType)
                {
                    if (current.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault(p => !p.IsIndexer) is { } found)
                    {
                        return found;
                    }
                }

                foreach (var face in type.AllInterfaces)
                {
                    foreach (var member in face.GetMembers(name).OfType<IPropertySymbol>().Where(p => !p.IsIndexer))
                    {
                        if (type.FindImplementationForInterfaceMember(member) is IPropertySymbol implementation)
                        {
                            return implementation;
                        }

                        if (!member.IsAbstract)
                        {
                            return member;
                        }
                    }
                }

                return null;
            }

            /// <summary>
            /// The compile-time constant a property's declaration gives: an expression body, a `get`
            /// with an expression body or one `return`, or an initializer. With <paramref name="member"/>,
            /// that expression is an object creation, and the constant is the one its initializer
            /// assigns to the member. Values compare by their string form, and an enum's by its
            /// value; {key} prints an enum member by its name and a string in quotes.
            /// </summary>
            private static (string Id, string Shown)? ConstantOf(IPropertySymbol property, string? member, SemanticModels models, CancellationToken cancellationToken)
            {
                foreach (var reference in property.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax(cancellationToken) is not PropertyDeclarationSyntax declaration)
                    {
                        continue;
                    }

                    var getter = declaration.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
                    var expression = declaration.ExpressionBody?.Expression
                        ?? getter?.ExpressionBody?.Expression
                        ?? (getter?.Body?.Statements is { Count: 1 } statements && statements[0] is ReturnStatementSyntax { Expression: { } returned } ? returned : null)
                        ?? declaration.Initializer?.Value;
                    if (expression == null)
                    {
                        continue;
                    }

                    if (member != null)
                    {
                        expression = Assigned(expression, member);
                        if (expression == null)
                        {
                            return null;
                        }
                    }

                    var model = models.For(expression.SyntaxTree);
                    var constant = model.GetConstantValue(expression, cancellationToken);
                    if (!constant.HasValue || constant.Value is not { } value)
                    {
                        return null;
                    }

                    var id = value.GetType().Name + ":" + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
                    var shown = value is string text ? "\"" + text + "\""
                        : model.GetSymbolInfo(expression, cancellationToken).Symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } enumMember ? Display(enumMember)
                        : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                    return (id, shown);
                }

                return null;
            }
        }

        /// <summary>
        /// The value an object creation's initializer assigns to <paramref name="member"/>, as in
        /// `new() { Key = "a" }`; null for any other expression, or when the initializer doesn't
        /// assign it.
        /// </summary>
        private static ExpressionSyntax? Assigned(ExpressionSyntax expression, string member)
        {
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            if (expression is not BaseObjectCreationExpressionSyntax { Initializer: { } initializer } || !initializer.IsKind(SyntaxKind.ObjectInitializerExpression))
            {
                return null;
            }

            foreach (var item in initializer.Expressions)
            {
                if (item is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: var name } } assignment && name == member)
                {
                    return assignment.Right;
                }
            }

            return null;
        }

        /// <summary>The groups of one `forbid multiple` case: by key, each declaration with its place in the group.</summary>
        private sealed class MultipleTable
        {
            private readonly ConcurrentDictionary<string, ConcurrentDictionary<ISymbol, MultipleKey>> _groups =
                new ConcurrentDictionary<string, ConcurrentDictionary<ISymbol, MultipleKey>>(StringComparer.Ordinal);

            public IEnumerable<IReadOnlyDictionary<ISymbol, MultipleKey>> Groups => _groups.Values;

            public void Add(ISymbol symbol, List<MultipleKey> keys)
            {
                foreach (var key in keys)
                {
                    _groups.GetOrAdd(key.Id, _ => new ConcurrentDictionary<ISymbol, MultipleKey>(SymbolEqualityComparer.Default)).TryAdd(symbol, key);
                }
            }

            public IReadOnlyDictionary<ISymbol, MultipleKey>? Group(string id) => _groups.TryGetValue(id, out var group) ? group : null;
        }
    }
}
