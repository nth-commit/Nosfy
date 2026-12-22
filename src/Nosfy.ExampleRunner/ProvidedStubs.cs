using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Nosfy.Compiler.Binding;
using Nosfy.Engine;

namespace Nosfy.ExampleRunner
{
    /// <summary>
    /// Stubs for the names an example uses that an `assembly` provides and nothing in the
    /// example's compilation declares. One walk over the example's first compilation finds them
    /// all: C# reports nothing about a member of a type it couldn't find, so the walk tracks
    /// which expressions have a stub's type itself, and gives a member whose type nothing shows
    /// the type `dynamic`, which ends a chain of member accesses. Each assembly's stubs compile
    /// as an assembly of its name, which the example then references.
    /// </summary>
    /// <remarks>
    /// A stub's shape comes from the example's code and from the names the rules mention. A
    /// prelude declares a shape exactly; a stub is a guess, and only fills the gaps.
    /// </remarks>
    internal sealed class ProvidedStubs
    {
        // The block being walked: one example's, or each of a fix's two blocks in turn.
        private CSharpCompilation _compilation;
        private SyntaxTree _tree;
        private SemanticModel _model;
        private readonly ImmutableArray<BoundAssembly> _assemblies;
        private readonly ImmutableHashSet<string> _excluded;
        private readonly ImmutableArray<BoundProvidedName> _hints;
        private readonly bool _dynamic;
        private readonly bool _defaultInterfaceMembers;
        private readonly Dictionary<string, StubType> _types = new Dictionary<string, StubType>(StringComparer.Ordinal);
        private readonly HashSet<string> _namespaces = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<SyntaxNode, StubType> _typeAt = new Dictionary<SyntaxNode, StubType>();
        private readonly Dictionary<SyntaxNode, StubMember?> _members = new Dictionary<SyntaxNode, StubMember?>();
        private readonly HashSet<SyntaxNode> _visiting = new HashSet<SyntaxNode>();

        private ProvidedStubs(CSharpCompilation compilation, SyntaxTree tree, ImmutableArray<BoundAssembly> assemblies, IEnumerable<string> excluded, ImmutableArray<BoundProvidedName> hints)
        {
            _compilation = compilation;
            _tree = tree;
            _model = compilation.GetSemanticModel(tree);
            _assemblies = assemblies;
            _excluded = excluded.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
            _hints = hints;
            _dynamic = compilation.GetTypeByMetadataName("Microsoft.CSharp.RuntimeBinder.Binder") != null;
            _defaultInterfaceMembers = compilation.SupportsRuntimeCapability(RuntimeCapability.DefaultImplementationsOfInterfaces);
        }

        /// <summary>
        /// The stub assemblies for the provided names <paramref name="tree"/> uses and
        /// <paramref name="compilation"/> doesn't declare; empty when there are none, or when the
        /// stubs don't compile.
        /// </summary>
        /// <param name="excluded">Assemblies the examples declare in a named prelude, which get no stubs.</param>
        /// <param name="hints">The provided names the rules mention, which tell a member's owner and a type from a namespace.</param>
        public static ImmutableArray<MetadataReference> For(
            CSharpCompilation compilation,
            SyntaxTree tree,
            ImmutableArray<BoundAssembly> assemblies,
            IEnumerable<string> excluded,
            ImmutableArray<BoundProvidedName> hints) =>
            For(compilation, tree, assemblies, excluded, hints, out _);

        /// <param name="sources">Each stub assembly's name and source, for tests and for showing what was guessed.</param>
        public static ImmutableArray<MetadataReference> For(
            CSharpCompilation compilation,
            SyntaxTree tree,
            ImmutableArray<BoundAssembly> assemblies,
            IEnumerable<string> excluded,
            ImmutableArray<BoundProvidedName> hints,
            out ImmutableArray<(string Assembly, string Source)> sources) =>
            For(new[] { (compilation, tree) }, assemblies, excluded, hints, ImmutableArray<RuleType>.Empty, out sources);

        /// <param name="ruleTypes">The provided types the rules test, which get stubs when the compilation lacks them, whether or not the code names them.</param>
        public static ImmutableArray<MetadataReference> For(
            CSharpCompilation compilation,
            SyntaxTree tree,
            ImmutableArray<BoundAssembly> assemblies,
            IEnumerable<string> excluded,
            ImmutableArray<BoundProvidedName> hints,
            ImmutableArray<RuleType> ruleTypes,
            out ImmutableArray<(string Assembly, string Source)> sources) =>
            For(new[] { (compilation, tree) }, assemblies, excluded, hints, ruleTypes, out sources);

        /// <summary>
        /// The provided types a rule set's rules and selectors test by their exact names: the
        /// attributes they name and the types a `base=` names. A case whose type the compilation
        /// lacks reports nothing, as in a project without the library, so an example needs the
        /// stub even when its code doesn't name the type.
        /// </summary>
        public static ImmutableArray<RuleType> RuleTypes(BoundRuleSet ruleSet)
        {
            if (ruleSet.Assemblies.IsEmpty)
            {
                return ImmutableArray<RuleType>.Empty;
            }

            var conditions = ruleSet.Selectors.Select(selector => selector.Condition)
                .Concat(ruleSet.Rules.SelectMany(rule => rule.Cases).Select(@case => BoundNames.Condition(@case.Effect)))
                .ToList();
            var attributes = conditions.SelectMany(BoundNames.In)
                .Where(name => name.Kind == BoundNameKind.Attribute && BoundAssembly.ProvidingAttribute(ruleSet.Assemblies, name.Reference) != null)
                .Select(name => new RuleType(name.Reference, IsAttribute: true));
            var bases = conditions.SelectMany(BoundNames.BaseSymbols)
                .Where(symbol => BoundAssembly.Providing(ruleSet.Assemblies, BoundNames.Definition(symbol.Reference)) != null)
                .Select(symbol => new RuleType(symbol.Reference, IsAttribute: false));
            return attributes.Concat(bases).Distinct().ToImmutableArray();
        }

        /// <summary>
        /// One set of stubs for several blocks, each in its own compilation, as a fix's first block
        /// and its `becomes` block: the fix runs where both blocks' names are declared.
        /// </summary>
        public static ImmutableArray<MetadataReference> For(
            IReadOnlyList<(CSharpCompilation Compilation, SyntaxTree Tree)> blocks,
            ImmutableArray<BoundAssembly> assemblies,
            IEnumerable<string> excluded,
            ImmutableArray<BoundProvidedName> hints,
            ImmutableArray<RuleType> ruleTypes,
            out ImmutableArray<(string Assembly, string Source)> sources)
        {
            sources = ImmutableArray<(string, string)>.Empty;
            if (assemblies.IsEmpty || blocks.Count == 0)
            {
                return ImmutableArray<MetadataReference>.Empty;
            }

            var stubs = new ProvidedStubs(blocks[0].Compilation, blocks[0].Tree, assemblies, excluded, hints);
            foreach (var (compilation, tree) in blocks)
            {
                stubs.Walk(compilation, tree);
            }

            stubs.AddRuleTypes(blocks[0].Compilation, ruleTypes);
            return stubs.Emit(out sources);
        }

        /// <summary>A stub for each type of <paramref name="ruleTypes"/> that <paramref name="compilation"/> and the walk don't have.</summary>
        private void AddRuleTypes(CSharpCompilation compilation, ImmutableArray<RuleType> ruleTypes)
        {
            foreach (var ruleType in ruleTypes.IsDefault ? ImmutableArray<RuleType>.Empty : ruleTypes)
            {
                if (ruleType.IsAttribute)
                {
                    // As in C#, the type with the suffix comes first.
                    var names = ruleType.Reference.EndsWith("Attribute", StringComparison.Ordinal)
                        ? new[] { ruleType.Reference }
                        : new[] { ruleType.Reference + "Attribute", ruleType.Reference };
                    if (!SymbolResolver.ResolveAttribute(compilation, ruleType.Reference).IsEmpty || names.Any(_types.ContainsKey))
                    {
                        continue;
                    }

                    if (names.Select(name => (Name: name, Assembly: Providing(name))).FirstOrDefault(n => n.Assembly != null) is { Assembly: { } assembly } provided)
                    {
                        Add(assembly.Name, provided.Name, 0).IsAttribute = true;
                    }

                    continue;
                }

                var definition = BoundNames.Definition(ruleType.Reference);
                var tick = definition.IndexOf('`');
                var stem = tick < 0 ? definition : definition.Substring(0, tick);
                if (stem.Contains("+") || !SymbolResolver.Resolve(compilation, definition).IsEmpty || _types.Keys.Any(key => key == stem || key.StartsWith(stem + "`", StringComparison.Ordinal)))
                {
                    continue;
                }

                var arity = Arity(ruleType.Reference);
                var metadata = arity > 0 ? $"{stem}`{arity}" : stem;
                if (Providing(metadata) is { } provider)
                {
                    var type = Add(provider.Name, stem, arity);
                    if (LooksLikeInterface(type.Name))
                    {
                        type.UsedAsInterface = true;
                    }
                    else
                    {
                        type.UsedAsBaseClass = true;
                    }
                }
            }
        }

        /// <summary>
        /// The fewest type parameters a reference's type can have: its arity, or for `X&lt;..&gt;`
        /// forms the type arguments other than `..`.
        /// </summary>
        private static int Arity(string reference)
        {
            var definition = BoundNames.Definition(reference);
            var tick = definition.IndexOf('`');
            if (tick < 0)
            {
                return 0;
            }

            if (int.TryParse(definition.Substring(tick + 1), out var arity))
            {
                return arity;
            }

            var open = reference.IndexOf('[');
            if (open < 0)
            {
                return 0;
            }

            // The arguments split at commas outside brackets.
            var depth = 0;
            var count = 0;
            var current = new StringBuilder();
            foreach (var c in reference.Substring(open + 1, reference.Length - open - 2) + ",")
            {
                if (c == ',' && depth == 0)
                {
                    if (current.ToString().Trim() != "..")
                    {
                        count++;
                    }

                    current.Clear();
                    continue;
                }

                depth += c == '[' ? 1 : c == ']' ? -1 : 0;
                current.Append(c);
            }

            return count;
        }

        private void Walk(CSharpCompilation compilation, SyntaxTree tree)
        {
            _compilation = compilation;
            _tree = tree;
            _model = compilation.GetSemanticModel(tree);
            var root = _tree.GetRoot();

            // Types first: their names don't hide one another, so the first compilation reports them all.
            foreach (var name in root.DescendantNodes().OfType<NameSyntax>().Where(IsOutermostTypeName))
            {
                TypeName(name);
            }

            foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(d => d.Alias == null && d.StaticKeyword == default && d.Name != null))
            {
                if (_model.GetSymbolInfo(directive.Name!).Symbol == null && Under(Dotted(directive.Name!)) != null)
                {
                    _namespaces.Add(Dotted(directive.Name!));
                }
            }

            // A dotted name's inner parts are reached through the whole name: in 'Contoso.Orders.Repo.Make()', 'Contoso.Orders' is no type.
            foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Where(a => a.IsKind(SyntaxKind.SimpleMemberAccessExpression))
                .Where(a => !(a.Parent is MemberAccessExpressionSyntax outer && outer.Expression == a && IsNameChain(a))))
            {
                Member(access);
            }

            // A call to a member the class inherits from a stub, written without a receiver.
            foreach (var identifier in root.DescendantNodes().OfType<SimpleNameSyntax>().Where(IsBareInheritedName))
            {
                Member(identifier);
            }

            // An override needs a virtual member to override.
            foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => m.Modifiers.Any(SyntaxKind.OverrideKeyword)))
            {
                Override(method);
            }
        }

        /// <summary>A name in a type's place, not inside a longer name, that doesn't resolve.</summary>
        private bool IsOutermostTypeName(NameSyntax name) =>
            name.Parent is not QualifiedNameSyntax
            && name.Parent is not UsingDirectiveSyntax
            && name.Parent is not BaseNamespaceDeclarationSyntax
            && !(name is IdentifierNameSyntax { IsVar: true })
            && (name.Parent is AttributeSyntax || SyntaxFacts.IsInNamespaceOrTypeContext(name))
            && _model.GetSymbolInfo(name).Symbol == null;

        /// <summary>Records the stub a name in a type's place needs, with what its place says about it.</summary>
        private void TypeName(NameSyntax name)
        {
            var attribute = name.Parent is AttributeSyntax;
            var type = attribute
                ? Type(name, name, suffix: "Attribute") ?? Type(name, name)
                : Type(name, name);
            if (type == null)
            {
                Namespace(name);
                return;
            }

            _typeAt[name] = type;
            switch (name.Parent)
            {
                case AttributeSyntax use:
                    type.IsAttribute = true;
                    AddConstructorAndProperties(type, use.ArgumentList);
                    break;
                case BaseTypeSyntax { Parent: BaseListSyntax list } entry:
                    var first = list.Types.IndexOf(entry) == 0;
                    var owner = list.Parent;
                    if (!first || owner is InterfaceDeclarationSyntax || owner is StructDeclarationSyntax || owner is RecordDeclarationSyntax { ClassOrStructKeyword.RawKind: (int)SyntaxKind.StructKeyword })
                    {
                        type.UsedAsInterface = true;
                    }
                    else if (LooksLikeInterface(type.Name) && entry is not PrimaryConstructorBaseTypeSyntax)
                    {
                        type.UsedAsInterface = true;
                    }
                    else
                    {
                        type.UsedAsBaseClass = true;
                        if (entry is PrimaryConstructorBaseTypeSyntax primary)
                        {
                            type.Constructors.Add(Parameters(primary.ArgumentList.Arguments));
                        }
                    }

                    break;
                case ObjectCreationExpressionSyntax creation:
                    type.Constructed = true;
                    type.Constructors.Add(Parameters(creation.ArgumentList?.Arguments ?? default));

                    // An object initializer sets properties: `new X { P = 1 }`.
                    foreach (var assignment in creation.Initializer is { RawKind: (int)SyntaxKind.ObjectInitializerExpression } initializer
                        ? initializer.Expressions.OfType<AssignmentExpressionSyntax>()
                        : Enumerable.Empty<AssignmentExpressionSyntax>())
                    {
                        if (assignment.Left is IdentifierNameSyntax property && _model.GetSymbolInfo(property).Symbol == null)
                        {
                            type.AddMember(new StubMember(property.Identifier.Text, isStatic: false, isMethod: false, ImmutableArray<string>.Empty, TypeOfArgument(assignment.Right, out var stub), stub, 0));
                        }
                    }

                    break;
            }
        }

        /// <summary>
        /// For a dotted name that nothing provides, as `Contoso.Orders.Missing`, the longest
        /// namespace before its last part that provided names are under: emitted, it lets C# name
        /// the missing part, where it would otherwise report the first part as missing.
        /// </summary>
        private void Namespace(NameSyntax name)
        {
            if (!TryParts(name, out var parts, out _) || parts.Count < 2)
            {
                return;
            }

            foreach (var candidate in Candidates(parts, name))
            {
                var names = candidate.Split('.');
                for (var length = names.Length - 1; length > 0; length--)
                {
                    var prefix = string.Join(".", names, 0, length);
                    if (Under(prefix) != null)
                    {
                        _namespaces.Add(prefix);
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// The assembly whose provided names are under <paramref name="ns"/>, when a name there may
        /// be a namespace: one that `ns.**` covers, or that provides a longer name starting with it.
        /// Null when an exact `provides` line names <paramref name="ns"/> itself, which may be a type.
        /// </summary>
        private BoundAssembly? Under(string ns)
        {
            var lines = _assemblies
                .Where(assembly => !_excluded.Contains(assembly.Name))
                .SelectMany(assembly => assembly.Provides, (assembly, provides) => (Assembly: assembly, Provides: provides))
                .ToList();
            if (lines.Any(line => line.Provides.Name == ns && !line.Provides.Below))
            {
                return null;
            }

            return Providing(ns)
                ?? lines.Where(line => line.Provides.Name.StartsWith(ns + ".", StringComparison.Ordinal)).Select(line => line.Assembly).FirstOrDefault();
        }

        private static bool LooksLikeInterface(string name) => name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]);

        private void AddConstructorAndProperties(StubType type, AttributeArgumentListSyntax? arguments)
        {
            var positional = new List<string>();
            foreach (var argument in arguments?.Arguments ?? default)
            {
                var argumentType = TypeOfArgument(argument.Expression, out _);
                if (argument.NameEquals is { } named)
                {
                    type.AddMember(new StubMember(named.Name.Identifier.Text, isStatic: false, isMethod: false, ImmutableArray<string>.Empty, argumentType, null, 0));
                }
                else
                {
                    positional.Add($"{argumentType} p{positional.Count + 1}");
                }
            }

            type.Constructors.Add(positional.ToImmutableArray());
        }

        /// <summary>
        /// The stub type that <paramref name="name"/>, written at <paramref name="at"/>, names:
        /// an existing stub, or a new one when an assembly provides it. Null when no candidate
        /// full name is provided.
        /// </summary>
        private StubType? Type(ExpressionSyntax name, SyntaxNode at, string suffix = "", bool create = true)
        {
            if (!TryParts(name, out var parts, out var arity))
            {
                return null;
            }

            if (suffix.Length > 0 && !parts[parts.Count - 1].EndsWith(suffix, StringComparison.Ordinal))
            {
                parts[parts.Count - 1] += suffix;
            }

            foreach (var candidate in Candidates(parts, at))
            {
                var metadata = arity > 0 ? $"{candidate}`{arity}" : candidate;
                if (_types.TryGetValue(metadata, out var existing))
                {
                    return existing;
                }

                if (create && Providing(metadata) is { } assembly)
                {
                    return Add(assembly.Name, candidate, arity);
                }
            }

            return null;
        }

        private StubType Add(string assembly, string fullName, int arity)
        {
            var metadata = arity > 0 ? $"{fullName}`{arity}" : fullName;
            if (_types.TryGetValue(metadata, out var existing))
            {
                return existing;
            }

            var dot = fullName.LastIndexOf('.');
            var type = new StubType(assembly, dot < 0 ? "" : fullName.Substring(0, dot), fullName.Substring(dot + 1), arity);
            _types.Add(metadata, type);
            return type;
        }

        /// <summary>The assembly that provides a full name in metadata form, unless the examples declare that assembly themselves.</summary>
        private BoundAssembly? Providing(string metadata) =>
            BoundAssembly.Providing(_assemblies, metadata) is { } assembly && !_excluded.Contains(assembly.Name) ? assembly : null;

        /// <summary>The full names a written name may stand for, in the order C# looks: as written, in each enclosing namespace, then under each using.</summary>
        private IEnumerable<string> Candidates(List<string> parts, SyntaxNode at)
        {
            var written = string.Join(".", parts);
            var aliases = Usings(at).Where(u => u.Alias != null && u.Name != null).ToDictionary(u => u.Alias!.Name.Identifier.Text, u => Dotted(u.Name!));
            if (aliases.TryGetValue(parts[0], out var target))
            {
                yield return parts.Count == 1 ? target : $"{target}.{string.Join(".", parts.Skip(1))}";
                yield break;
            }

            // C# binds a dotted name's first part on its own: when it already names a namespace, the name is under that one, as 'Contoso' in 'Contoso.Audit.Log' inside namespace Contoso.Orders.
            if (parts.Count > 1 && _model.LookupNamespacesAndTypes(at.SpanStart, name: parts[0]).FirstOrDefault() is INamespaceSymbol { IsGlobalNamespace: false } first)
            {
                yield return $"{first.ToDisplayString()}.{string.Join(".", parts.Skip(1))}";
                yield break;
            }

            foreach (var ns in at.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Select(n => Dotted(n.Name)))
            {
                var segments = ns.Split('.');
                for (var length = segments.Length; length > 0; length--)
                {
                    yield return $"{string.Join(".", segments.Take(length))}.{written}";
                }
            }

            yield return written;
            foreach (var directive in Usings(at).Where(u => u.Alias == null && u.StaticKeyword == default && u.Name != null))
            {
                yield return $"{Dotted(directive.Name!)}.{written}";
            }
        }

        /// <summary>The using directives in scope at a node: its namespaces', its file's, and every file's global ones.</summary>
        private IEnumerable<UsingDirectiveSyntax> Usings(SyntaxNode at) =>
            at.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Usings)
                .Concat(((CompilationUnitSyntax)_tree.GetRoot()).Usings)
                .Concat(_compilation.SyntaxTrees.Where(t => t != _tree).SelectMany(t => ((CompilationUnitSyntax)t.GetRoot()).Usings).Where(u => u.GlobalKeyword != default));

        /// <summary>The parts of a name made only of identifiers, and the last part's number of type arguments.</summary>
        private static bool TryParts(ExpressionSyntax name, out List<string> parts, out int arity)
        {
            parts = new List<string>();
            arity = 0;
            var current = name;
            while (true)
            {
                switch (current)
                {
                    case QualifiedNameSyntax qualified:
                        if (parts.Count == 0)
                        {
                            arity = Arity(qualified.Right);
                        }

                        parts.Insert(0, qualified.Right.Identifier.Text);
                        current = qualified.Left;
                        continue;
                    case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                        if (parts.Count == 0)
                        {
                            arity = Arity(access.Name);
                        }

                        parts.Insert(0, access.Name.Identifier.Text);
                        current = access.Expression;
                        continue;
                    case AliasQualifiedNameSyntax { Alias.Identifier.Text: "global" } global:
                        if (parts.Count == 0)
                        {
                            arity = Arity(global.Name);
                        }

                        parts.Insert(0, global.Name.Identifier.Text);
                        return true;
                    case SimpleNameSyntax simple:
                        if (parts.Count == 0)
                        {
                            arity = Arity(simple);
                        }

                        parts.Insert(0, simple.Identifier.Text);
                        return true;
                    default:
                        return false;
                }
            }
        }

        private static int Arity(SimpleNameSyntax name) => name is GenericNameSyntax generic ? generic.TypeArgumentList.Arguments.Count : 0;

        private static string Dotted(NameSyntax name) => TryParts(name, out var parts, out _) ? string.Join(".", parts) : name.ToString();

        /// <summary>
        /// The stub an expression's value has, and whether the expression names the type itself,
        /// as `Repo` does in `Repo.Make()`. Null when the expression isn't a stub's.
        /// </summary>
        private (StubType Type, bool Static)? StubOf(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    return StubOf(parenthesized.Expression);
                case CastExpressionSyntax cast:
                    return Instance(cast.Type);
                case ObjectCreationExpressionSyntax creation:
                    return Instance(creation.Type);
                case BaseExpressionSyntax or ThisExpressionSyntax:
                    return expression.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } declaration && BaseStub(declaration) is { } inherited
                        ? (inherited, false)
                        : null;
                case InvocationExpressionSyntax invocation:
                    return Member(invocation.Expression) is { ReturnStub: { } returned } ? (returned, false) : null;
            }

            if (_model.GetSymbolInfo(expression).Symbol is { } symbol)
            {
                return DeclaredType(symbol) is { } declared ? (declared, false) : null;
            }

            // A dotted name is a type up to where it splits, and members after it. A type is no value, so a name used as one ends in a member.
            if (IsNameChain(expression) && IsReceiver(expression) && Split(expression) == expression && Type(expression, expression) is { } named)
            {
                return (named, true);
            }

            return expression is MemberAccessExpressionSyntax access && Member(access) is { ReturnStub: { } type } ? (type, false) : null;
        }

        private static bool IsReceiver(ExpressionSyntax expression) =>
            expression.Parent is MemberAccessExpressionSyntax access && access.Expression == expression;

        private (StubType, bool)? Instance(TypeSyntax type) =>
            _typeAt.TryGetValue(Unwrap(type), out var stub) ? (stub, false) : null;

        private static TypeSyntax Unwrap(TypeSyntax type) => type is NullableTypeSyntax nullable ? nullable.ElementType : type;

        /// <summary>
        /// Where a dotted name in an expression, as `Contoso.Orders.Repo.Shared` in
        /// `Contoso.Orders.Repo.Shared.Delete()`, stops being a type: the longest part of it that
        /// is a stub already; else the longest that the rules name, or name a member of that the
        /// code uses after it; else the whole name.
        /// </summary>
        private ExpressionSyntax Split(ExpressionSyntax chain)
        {
            var prefixes = new List<ExpressionSyntax>();
            for (var current = chain; ; current = ((MemberAccessExpressionSyntax)current).Expression)
            {
                prefixes.Add(current);
                if (current is not MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression })
                {
                    break;
                }
            }

            if (prefixes.FirstOrDefault(prefix => Type(prefix, prefix, create: false) != null) is { } known)
            {
                return known;
            }

            // The names after each prefix: the rest of the chain, then the members the code reaches through it.
            var after = new List<string>();
            for (SyntaxNode node = chain; node.Parent is MemberAccessExpressionSyntax next && next.Expression == node || node.Parent is InvocationExpressionSyntax call && call.Expression == node; node = node.Parent)
            {
                if (node.Parent is MemberAccessExpressionSyntax access)
                {
                    after.Add(access.Name.Identifier.Text);
                }
            }

            var hints = HintNames();
            foreach (var prefix in prefixes)
            {
                if (TryParts(prefix, out var parts, out _)
                    && Candidates(parts, prefix).Any(candidate => Providing(candidate) != null && (hints.Contains(candidate) || after.Any(name => hints.Contains($"{candidate}.{name}")))))
                {
                    return prefix;
                }

                if (prefix is MemberAccessExpressionSyntax access)
                {
                    after.Insert(0, access.Name.Identifier.Text);
                }
            }

            return chain;
        }

        /// <summary>The names the rules mention, without arities, as `Contoso.Orders.Repo.Delete`.</summary>
        private ImmutableHashSet<string> HintNames() =>
            _hintNames ??= _hints
                .Where(hint => hint.Kind != BoundNameKind.Glob)
                .Select(hint => System.Text.RegularExpressions.Regex.Replace(BoundNames.Definition(hint.Reference), @"`(\d+|\*)", ""))
                .ToImmutableHashSet(StringComparer.Ordinal);

        private ImmutableHashSet<string>? _hintNames;

        private static string Owner(string reference)
        {
            var dot = reference.LastIndexOf('.');
            return dot < 0 ? "" : reference.Substring(0, dot);
        }

        /// <summary>
        /// Whether an expression is a name of identifiers, as `Contoso.Orders.Repo`, that resolves
        /// to nothing, and whose first part resolves to nothing or to a namespace.
        /// </summary>
        private bool IsNameChain(ExpressionSyntax expression)
        {
            var current = expression;
            while (current is MemberAccessExpressionSyntax access && access.IsKind(SyntaxKind.SimpleMemberAccessExpression))
            {
                current = access.Expression;
            }

            return current is SimpleNameSyntax first
                && _model.GetSymbolInfo(first).Symbol is null or INamespaceSymbol
                && _model.GetSymbolInfo(expression).Symbol == null;
        }

        /// <summary>The stub a local, parameter, field or property was declared with, as its declaration writes it.</summary>
        private StubType? DeclaredType(ISymbol symbol)
        {
            var syntax = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
            switch (syntax)
            {
                case ParameterSyntax { Type: { } type }:
                    return Instance(type)?.Item1;
                case PropertyDeclarationSyntax property:
                    return Instance(property.Type)?.Item1;
                case VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } declarator:
                    if (declaration.Type is IdentifierNameSyntax { IsVar: true })
                    {
                        return declarator.Initializer?.Value is { } value ? StubOf(value) is { Static: false } typed ? typed.Type : null : null;
                    }

                    return Instance(declaration.Type)?.Item1;
                default:
                    return null;
            }
        }

        /// <summary>The first entry of a class's base list, when it is a stub class.</summary>
        private StubType? BaseStub(TypeDeclarationSyntax declaration) =>
            declaration.BaseList?.Types.FirstOrDefault() is { } first && _typeAt.TryGetValue(first.Type, out var type) && !type.UsedAsInterface ? type : null;

        /// <summary>A name with no receiver that resolves to nothing, in a class whose base class is a stub.</summary>
        private bool IsBareInheritedName(SimpleNameSyntax name) =>
            name.Parent is not (MemberAccessExpressionSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax or UsingDirectiveSyntax)
            && !SyntaxFacts.IsInNamespaceOrTypeContext(name)
            && !(name.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment && assignment.Left == name)
            && _model.GetSymbolInfo(name).Symbol == null
            && name.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is { } declaration
            && BaseStub(declaration) != null;

        /// <summary>
        /// The member a member access, or a bare name inherited from a stub, needs; added to its
        /// stub the first time. Null when the receiver isn't a stub's, or the name resolves.
        /// </summary>
        private StubMember? Member(ExpressionSyntax node)
        {
            if (_members.TryGetValue(node, out var known))
            {
                return known;
            }

            if (!_visiting.Add(node))
            {
                return null;
            }

            var member = NewMember(node);
            _visiting.Remove(node);
            _members[node] = member;
            return member;
        }

        private StubMember? NewMember(ExpressionSyntax node)
        {
            SimpleNameSyntax name;
            (StubType Type, bool Static) receiver;
            switch (node)
            {
                case MemberAccessExpressionSyntax access when access.IsKind(SyntaxKind.SimpleMemberAccessExpression):
                    if (_model.GetSymbolInfo(access).Symbol != null || StubOf(access.Expression) is not { } found)
                    {
                        return null;
                    }

                    name = access.Name;
                    receiver = found;
                    break;
                case SimpleNameSyntax bare when IsBareInheritedName(bare):
                    name = bare;
                    receiver = (BaseStub(bare.Ancestors().OfType<TypeDeclarationSyntax>().First())!, false);
                    break;
                default:
                    return null;
            }

            var invocation = node.Parent is InvocationExpressionSyntax call && call.Expression == node ? call : null;
            var use = (ExpressionSyntax?)invocation ?? node;
            var (returnType, returnStub) = ReturnType(use, isMethod: invocation != null);
            var member = new StubMember(
                name.Identifier.Text,
                receiver.Static,
                invocation != null,
                invocation != null ? Parameters(invocation.ArgumentList.Arguments) : ImmutableArray<string>.Empty,
                returnType,
                returnStub,
                Arity(name))
            {
                Tentative = IsOverloadPick(use),
            };
            return receiver.Type.AddMember(member);
        }

        private void Override(MethodDeclarationSyntax method)
        {
            if (method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault() is not { } declaration || BaseStub(declaration) is not { } stub
                || _model.GetDeclaredSymbol(method) is not { OverriddenMethod: null } symbol)
            {
                return;
            }

            var parameters = symbol.Parameters.Select((p, i) => $"{Modifier(p.RefKind)}{Display(p.Type) ?? "object"} {p.Name}").ToImmutableArray();
            var returnType = symbol.ReturnsVoid ? "void" : Display(symbol.ReturnType) ?? Fallback;
            stub.AddMember(new StubMember(symbol.Name, isStatic: false, isMethod: true, parameters, returnType, null, symbol.Arity));
        }

        private static string Modifier(RefKind kind) => kind switch
        {
            RefKind.Ref => "ref ",
            RefKind.Out => "out ",
            RefKind.In => "in ",
            _ => "",
        };

        private ImmutableArray<string> Parameters(SeparatedSyntaxList<ArgumentSyntax> arguments) =>
            arguments.Select((argument, i) =>
            {
                var modifier = argument.RefKindKeyword.Kind() switch
                {
                    SyntaxKind.RefKeyword => "ref ",
                    SyntaxKind.OutKeyword => "out ",
                    SyntaxKind.InKeyword => "in ",
                    _ => "",
                };
                var type = argument.Expression is DeclarationExpressionSyntax declaration
                    ? declaration.Type is IdentifierNameSyntax { IsVar: true } ? "object" : Display(_model.GetTypeInfo(declaration.Type).Type) ?? "object"
                    : TypeOfArgument(argument.Expression, out _);
                var parameterName = argument.NameColon?.Name.Identifier.Text ?? $"p{i + 1}";
                return $"{modifier}{type} {parameterName}";
            }).ToImmutableArray();

        /// <summary>The type a parameter takes for an argument: the argument's own, a stub's, or object.</summary>
        private string TypeOfArgument(ExpressionSyntax expression, out StubType? stub)
        {
            stub = null;
            if (StubOf(expression) is { Static: false } typed)
            {
                stub = typed.Type;
                return typed.Type.Arity == 0 ? typed.Type.Display : "object";
            }

            if (expression is AnonymousFunctionExpressionSyntax function)
            {
                return DelegateFor(function);
            }

            return Display(_model.GetTypeInfo(expression).Type) ?? "object";
        }

        /// <summary>
        /// A delegate type a lambda converts to: Func with a parameter for each of the lambda's
        /// and its body's type, or object; Action for a block that returns no value.
        /// </summary>
        private string DelegateFor(AnonymousFunctionExpressionSyntax function)
        {
            var parameters = function switch
            {
                SimpleLambdaExpressionSyntax simple => new[] { simple.Parameter },
                ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters.ToArray(),
                AnonymousMethodExpressionSyntax method => method.ParameterList?.Parameters.ToArray() ?? Array.Empty<ParameterSyntax>(),
                _ => Array.Empty<ParameterSyntax>(),
            };
            var types = parameters.Select(p => p.Type is { } type ? Display(_model.GetTypeInfo(type).Type) ?? "object" : "object").ToList();
            string? result;
            if (function.Body is BlockSyntax block)
            {
                var returns = block.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax).OfType<ReturnStatementSyntax>().ToList();
                result = returns.All(r => r.Expression == null) ? null : "object";
            }
            else
            {
                result = function.ExpressionBody is { } body ? Display(_model.GetTypeInfo(body).Type) ?? "object" : "object";
            }

            if (result == null)
            {
                return types.Count == 0 ? "global::System.Action" : $"global::System.Action<{string.Join(", ", types)}>";
            }

            return $"global::System.Func<{string.Join(", ", types.Append(result))}>";
        }

        /// <summary>A real type as a stub may write it, or null when a stub can't refer to it, as to a type the example declares.</summary>
        private string? Display(ITypeSymbol? type) => type != null && Usable(type) ? type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) : null;

        private bool Usable(ITypeSymbol type) => type switch
        {
            IErrorTypeSymbol or ITypeParameterSymbol or IPointerTypeSymbol or IFunctionPointerTypeSymbol => false,
            IDynamicTypeSymbol => true,
            IArrayTypeSymbol array => Usable(array.ElementType),
            INamedTypeSymbol { IsAnonymousType: true } => false,
            INamedTypeSymbol named => !SymbolEqualityComparer.Default.Equals(named.ContainingAssembly, _compilation.Assembly)
                && named.TypeArguments.All(Usable)
                && (named.DeclaredAccessibility == Accessibility.Public || named.IsTupleType),
            _ => false,
        };

        /// <summary>What a member nothing declares has no type for: dynamic, which ends a chain of member accesses, or object where dynamic needs a reference the target hasn't.</summary>
        private string Fallback => _dynamic ? "dynamic" : "object";

        /// <summary>
        /// The type a member returns, from where its value goes: a member the rules name after
        /// it, a declared type, a condition, or a statement that drops it.
        /// </summary>
        private (string Type, StubType? Stub) ReturnType(ExpressionSyntax use, bool isMethod)
        {
            var node = (SyntaxNode)use;
            while (node.Parent is ParenthesizedExpressionSyntax)
            {
                node = node.Parent;
            }

            switch (node.Parent)
            {
                case MemberAccessExpressionSyntax next when next.Expression == node:
                    return ChainType(next.Name.Identifier.Text);
                case ExpressionStatementSyntax when isMethod:
                    return ("void", null);
                case ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax { ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } } } when isMethod:
                    return ("void", null);
                case AwaitExpressionSyntax awaited:
                    return awaited.Parent is ExpressionStatementSyntax
                        ? ("global::System.Threading.Tasks.Task", null)
                        : ($"global::System.Threading.Tasks.Task<{Fallback}>", null);
                case IfStatementSyntax or WhileStatementSyntax or DoStatementSyntax:
                case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression }:
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression }:
                    return ("bool", null);
                case ConditionalExpressionSyntax conditional when conditional.Condition == node:
                    return ("bool", null);
                case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax declaration } declarator }:
                    return declaration.Type is IdentifierNameSyntax { IsVar: true } ? LocalType(declarator) : Declared(declaration.Type);
                case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property }:
                    return Declared(property.Type);
                case ReturnStatementSyntax or ArrowExpressionClauseSyntax:
                    return node.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or PropertyDeclarationSyntax or AnonymousFunctionExpressionSyntax) switch
                    {
                        MethodDeclarationSyntax method => Returned(method.ReturnType, method.Modifiers.Any(SyntaxKind.AsyncKeyword)),
                        LocalFunctionStatementSyntax local => Returned(local.ReturnType, local.Modifiers.Any(SyntaxKind.AsyncKeyword)),
                        PropertyDeclarationSyntax property => Declared(property.Type),
                        _ => (Fallback, null),
                    };
                case AssignmentExpressionSyntax assignment when assignment.IsKind(SyntaxKind.SimpleAssignmentExpression):
                    var other = assignment.Right == node ? assignment.Left : assignment.Right;
                    if (StubOf(other) is { Static: false } typed && typed.Type.Arity == 0)
                    {
                        return (typed.Type.Display, typed.Type);
                    }

                    return (Display(_model.GetTypeInfo(other).Type) ?? Fallback, null);
                case ArgumentSyntax argument:
                    return (ArgumentTypes(argument).FirstOrDefault() ?? Fallback, null);
                default:
                    return (Fallback, null);
            }
        }

        /// <summary>What a return statement gives back: the declared type, or in an async method, T of Task&lt;T&gt; or ValueTask&lt;T&gt;.</summary>
        private (string, StubType?) Returned(TypeSyntax type, bool isAsync)
        {
            if (!isAsync)
            {
                return Declared(type);
            }

            var last = type is QualifiedNameSyntax qualified ? qualified.Right : type as SimpleNameSyntax;
            return last is GenericNameSyntax { Identifier.Text: "Task" or "ValueTask", TypeArgumentList.Arguments.Count: 1 } generic
                ? Declared(generic.TypeArgumentList.Arguments[0])
                : (Fallback, null);
        }

        /// <summary>The type a declaration writes: a stub, a real type, or the fallback.</summary>
        private (string, StubType?) Declared(TypeSyntax type)
        {
            if (Instance(type) is { } stub && stub.Item1.Arity == 0)
            {
                return (stub.Item1.Display, stub.Item1);
            }

            return (Display(_model.GetTypeInfo(type).Type) ?? Fallback, null);
        }

        /// <summary>For `var x = …`, a type with a member the code uses on x, when the rules name that member.</summary>
        private (string, StubType?) LocalType(VariableDeclaratorSyntax declarator)
        {
            if (_model.GetDeclaredSymbol(declarator) is not { } local)
            {
                return (Fallback, null);
            }

            var scope = declarator.Ancestors().FirstOrDefault(a => a is BlockSyntax or ArrowExpressionClauseSyntax or CompilationUnitSyntax) ?? declarator.SyntaxTree.GetRoot();
            foreach (var use in scope.DescendantNodes().OfType<IdentifierNameSyntax>().Where(id => id.Identifier.Text == local.Name))
            {
                if (use.Parent is MemberAccessExpressionSyntax access && access.Expression == use
                    && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(use).Symbol, local)
                    && ChainType(access.Name.Identifier.Text) is ({ } type, { } stub))
                {
                    return (type, stub);
                }
            }

            return (Fallback, null);
        }

        /// <summary>
        /// The type of a value whose member <paramref name="next"/> the code uses: the one stub
        /// that already has it, or the one provided type the rules name it under.
        /// </summary>
        private (string, StubType?) ChainType(string next)
        {
            var having = _types.Values.Where(t => t.Arity == 0 && t.HasMember(next)).ToList();
            if (having.Count == 1)
            {
                return (having[0].Display, having[0]);
            }

            var owners = _hints
                .Where(hint => hint.Kind != BoundNameKind.Glob)
                .Select(hint => BoundNames.Definition(hint.Reference))
                .Where(reference => reference.EndsWith("." + next, StringComparison.Ordinal))
                .Select(Owner)
                .Where(owner => owner.Length > 0 && !owner.Contains('`') && Providing(owner) != null)
                .Distinct()
                .ToList();
            if (owners.Count == 1)
            {
                var type = Add(Providing(owners[0])!.Name, owners[0], 0);
                return (type.Display, type);
            }

            return (Fallback, null);
        }

        /// <summary>Whether a use is an argument whose call's overloads take different types there.</summary>
        private bool IsOverloadPick(ExpressionSyntax use)
        {
            var node = (SyntaxNode)use;
            while (node.Parent is ParenthesizedExpressionSyntax)
            {
                node = node.Parent;
            }

            return node.Parent is ArgumentSyntax argument && ArgumentTypes(argument).Count > 1;
        }

        /// <summary>
        /// The types the overloads of the call an argument goes to take there, each once. A stub
        /// takes the first, and the call binds to that overload, as the rules see it: the overloads
        /// that take as many arguments as the call passes come first, then those whose parameter's
        /// name ends the argument's, as `options` ends `ExternalHttpOptions`, then the first declared.
        /// </summary>
        private List<string> ArgumentTypes(ArgumentSyntax argument)
        {
            if (argument.Parent?.Parent is not InvocationExpressionSyntax and not ObjectCreationExpressionSyntax || argument.Parent is not ArgumentListSyntax list)
            {
                return new List<string>();
            }

            var info = _model.GetSymbolInfo(argument.Parent.Parent);
            var candidates = (info.Symbol != null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray()).OfType<IMethodSymbol>().ToList();
            var index = list.Arguments.IndexOf(argument);
            var count = list.Arguments.Count;
            var written = argument.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
                SimpleNameSyntax name => name.Identifier.Text,
                _ => "",
            };
            var types = candidates
                .Select(method => (Method: method, Parameter: argument.NameColon is { } named
                    ? method.Parameters.FirstOrDefault(p => p.Name == named.Name.Identifier.Text)
                    : index < method.Parameters.Length ? method.Parameters[index] : null))
                .Select(c => (c.Method, c.Parameter, Type: Display(c.Parameter?.Type)))
                .Where(c => c.Type != null)
                .OrderBy(c => Fits(c.Method, count) ? 0 : 1)
                .ThenBy(c => c.Parameter!.Name.Length > 0 && written.EndsWith(c.Parameter.Name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(c => Declared(c.Method))
                .Select(c => c.Type!)
                .Distinct()
                .ToList();
            return types;

            static bool Fits(IMethodSymbol method, int arguments) =>
                method.Parameters.Count(p => !p.IsOptional && !p.IsParams) <= arguments
                && (arguments <= method.Parameters.Length || method.Parameters.LastOrDefault()?.IsParams == true);

            static int Declared(IMethodSymbol method) =>
                method.ContainingType is { } type ? type.GetMembers(method.Name).IndexOf(method.OriginalDefinition, SymbolEqualityComparer.Default) : 0;
        }

        /// <summary>Compiles each assembly's stubs, an assembly before those that use its types.</summary>
        private ImmutableArray<MetadataReference> Emit(out ImmutableArray<(string Assembly, string Source)> sources)
        {
            sources = ImmutableArray<(string, string)>.Empty;
            var byAssembly = _types.Values.GroupBy(t => t.Assembly, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            // A namespace a stub type is in, or that would hold the same name as a stub type, gets no marker.
            foreach (var ns in _namespaces.Where(ns => !_types.Values.Any(t => t.Namespace == ns || t.Namespace.StartsWith(ns + ".", StringComparison.Ordinal) || FullName(t) == ns || ns.StartsWith(FullName(t) + ".", StringComparison.Ordinal))))
            {
                var assembly = Under(ns)!.Name;
                var marker = new StubType(assembly, ns, "NosfyNamespace", 0) { IsMarker = true };
                if (!byAssembly.TryGetValue(assembly, out var list))
                {
                    byAssembly[assembly] = list = new List<StubType>();
                }

                list.Add(marker);
            }

            if (byAssembly.Count == 0)
            {
                return ImmutableArray<MetadataReference>.Empty;
            }

            var order = Order(byAssembly);
            if (order == null)
            {
                return ImmutableArray<MetadataReference>.Empty;
            }

            var references = _compilation.References.ToList();
            var stubs = ImmutableArray.CreateBuilder<MetadataReference>();
            var written = ImmutableArray.CreateBuilder<(string, string)>();
            foreach (var assembly in order)
            {
                var source = Source(byAssembly[assembly]);
                var tree = CSharpSyntaxTree.ParseText(source, ExampleSetup.ParseOptions, $"{assembly}.Stubs.cs");
                var compilation = CSharpCompilation.Create(assembly, new[] { tree }, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                if (compilation.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
                {
                    return ImmutableArray<MetadataReference>.Empty;
                }

                var reference = compilation.ToMetadataReference();
                references.Add(reference);
                stubs.Add(reference);
                written.Add((assembly, source));
            }

            sources = written.ToImmutable();
            return stubs.ToImmutable();
        }

        private static string FullName(StubType type) => type.Namespace.Length == 0 ? type.Name : $"{type.Namespace}.{type.Name}";

        /// <summary>The assemblies in an order where each comes after those whose stubs its own refer to; null when they refer to each other.</summary>
        private static List<string>? Order(Dictionary<string, List<StubType>> byAssembly)
        {
            var owner = byAssembly.SelectMany(pair => pair.Value.Select(type => (type.Display, pair.Key)))
                .GroupBy(p => p.Display)
                .ToDictionary(g => g.Key, g => g.First().Key);
            var needs = byAssembly.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.SelectMany(type => type.Referenced()).Where(owner.ContainsKey).Select(d => owner[d]).Where(a => a != pair.Key).ToHashSet(StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            while (needs.Count > 0)
            {
                var ready = needs.Where(pair => pair.Value.All(order.Contains)).Select(pair => pair.Key).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
                if (ready == null)
                {
                    return null;
                }

                order.Add(ready);
                needs.Remove(ready);
            }

            return order;
        }

        private string Source(List<StubType> types)
        {
            var text = new StringBuilder("#nullable disable\n");
            foreach (var ns in types.GroupBy(t => t.Namespace).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var indent = ns.Key.Length == 0 ? "" : "    ";
                if (ns.Key.Length > 0)
                {
                    text.Append($"namespace {ns.Key}\n{{\n");
                }

                foreach (var type in ns.OrderBy(t => t.Name, StringComparer.Ordinal))
                {
                    type.Write(text, indent, _defaultInterfaceMembers);
                }

                if (ns.Key.Length > 0)
                {
                    text.Append("}\n");
                }
            }

            return text.ToString();
        }

        /// <summary>A provided type that a rule tests by its exact name.</summary>
        /// <param name="Reference">The name in metadata form, with its type arguments, as the binder writes it.</param>
        /// <param name="IsAttribute">Whether it is an attribute type, whose name may leave out the "Attribute" suffix.</param>
        public sealed record RuleType(string Reference, bool IsAttribute);

        private sealed class StubType
        {
            private readonly Dictionary<string, StubMember> _members = new Dictionary<string, StubMember>(StringComparer.Ordinal);

            public StubType(string assembly, string ns, string name, int arity)
            {
                Assembly = assembly;
                Namespace = ns;
                Name = name;
                Arity = arity;
            }

            public string Assembly { get; }

            public string Namespace { get; }

            public string Name { get; }

            public int Arity { get; }

            public bool IsAttribute { get; set; }

            public bool UsedAsInterface { get; set; }

            public bool UsedAsBaseClass { get; set; }

            public bool Constructed { get; set; }

            /// <summary>An empty type that only makes its namespace exist, for a using directive.</summary>
            public bool IsMarker { get; init; }

            public HashSet<ImmutableArray<string>> Constructors { get; } = new HashSet<ImmutableArray<string>>(new SequenceComparer());

            public string Display => $"global::{(Namespace.Length == 0 ? "" : Namespace + ".")}{Name}";

            private bool IsInterface => UsedAsInterface && !Constructed && !UsedAsBaseClass && !IsAttribute;

            public bool HasMember(string name) => _members.Values.Any(m => m.Name == name);

            /// <summary>
            /// Adds a member, or returns the one with its signature already there, which takes
            /// this use's return type when its own was only a guess.
            /// </summary>
            public StubMember AddMember(StubMember member)
            {
                if (_members.TryGetValue(member.Key, out var existing))
                {
                    if (member.Doubt < existing.Doubt)
                    {
                        existing.ReturnType = member.ReturnType;
                        existing.ReturnStub = member.ReturnStub;
                        existing.Tentative = member.Tentative;
                    }

                    return existing;
                }

                // A property and a method, or a static and an instance member, can't share a name and parameters.
                _members.Add(member.Key, member);
                return member;
            }

            /// <summary>The stub types this type's members refer to.</summary>
            public IEnumerable<string> Referenced() =>
                _members.Values.SelectMany(m => m.Parameters.Append(m.ReturnType))
                    .Concat(Constructors.SelectMany(c => c))
                    .SelectMany(text => text.Split(' ', '<', '>', ',', '[', ']'))
                    .Where(part => part.StartsWith("global::", StringComparison.Ordinal));

            public void Write(StringBuilder text, string indent, bool defaultInterfaceMembers)
            {
                if (IsMarker)
                {
                    text.Append($"{indent}internal static class {Name} {{ }}\n");
                    return;
                }

                var typeParameters = Arity == 0 ? "" : $"<{string.Join(", ", Enumerable.Range(1, Arity).Select(i => $"T{i}"))}>";
                var keyword = IsInterface ? "interface" : "class";
                var bases = IsAttribute ? " : global::System.Attribute" : "";
                text.Append($"{indent}public {keyword} {Name}{typeParameters}{bases}\n{indent}{{\n");
                var inner = indent + "    ";
                if (!IsInterface)
                {
                    text.Append($"{inner}public {Name}() {{ }}\n");
                    foreach (var constructor in Constructors.Where(c => c.Length > 0).OrderBy(c => string.Join(",", c), StringComparer.Ordinal))
                    {
                        text.Append($"{inner}public {Name}({string.Join(", ", constructor)}) {{ }}\n");
                    }
                }

                foreach (var member in _members.Values.OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => m.Key, StringComparer.Ordinal))
                {
                    member.Write(text, inner, IsInterface, defaultInterfaceMembers);
                }

                text.Append($"{indent}}}\n");
            }
        }

        private sealed class StubMember
        {
            public StubMember(string name, bool isStatic, bool isMethod, ImmutableArray<string> parameters, string returnType, StubType? returnStub, int arity)
            {
                Name = name;
                IsStatic = isStatic;
                IsMethod = isMethod;
                Parameters = parameters;
                ReturnType = returnType;
                ReturnStub = returnStub;
                Arity = arity;
            }

            public string Name { get; }

            public bool IsStatic { get; }

            public bool IsMethod { get; }

            /// <summary>Each parameter as a declaration writes it, as "global::System.Guid p1".</summary>
            public ImmutableArray<string> Parameters { get; }

            public string ReturnType { get; set; }

            public StubType? ReturnStub { get; set; }

            /// <summary>Whether a return type says nothing of what the code needs: the fallback, or void from a call whose value was dropped.</summary>
            public static bool IsGuess(string type) => type is "object" or "dynamic" or "void";

            /// <summary>Whether <see cref="ReturnType"/> is one overload's pick among several, which a type another use shows replaces.</summary>
            public bool Tentative { get; set; }

            /// <summary>How sure the return type is: a type a use shows, then an overload's pick, then a guess.</summary>
            public int Doubt => IsGuess(ReturnType) ? 2 : Tentative ? 1 : 0;

            public int Arity { get; }

            /// <summary>The name with the parameter types, which overloads differ by.</summary>
            public string Key => IsMethod
                ? $"{Name}`{Arity}({string.Join(",", Parameters.Select(p => p.Substring(0, p.LastIndexOf(' '))))})"
                : Name;

            public void Write(StringBuilder text, string indent, bool inInterface, bool defaultInterfaceMembers)
            {
                var abstractMember = inInterface && !defaultInterfaceMembers;
                var modifiers = inInterface ? (IsStatic ? "static " : "") : $"public {(IsStatic ? "static " : "virtual ")}";
                if (IsMethod)
                {
                    var typeParameters = Arity == 0 ? "" : $"<{string.Join(", ", Enumerable.Range(1, Arity).Select(i => $"TM{i}"))}>";
                    var outs = Parameters.Where(p => p.StartsWith("out ", StringComparison.Ordinal)).Select(p => p.Substring(p.LastIndexOf(' ') + 1)).ToList();
                    var body = abstractMember ? ";" : ReturnType == "void" && outs.Count == 0 ? " { }" : $" {{ {string.Concat(outs.Select(o => $"{o} = default; "))}{(ReturnType == "void" ? "" : "throw null; ")}}}";
                    text.Append($"{indent}{modifiers}{ReturnType} {Name}{typeParameters}({string.Join(", ", Parameters)}){body}\n");
                }
                else
                {
                    var accessors = abstractMember ? "{ get; set; }" : "{ get => throw null; set { } }";
                    text.Append($"{indent}{modifiers}{ReturnType} {Name} {accessors}\n");
                }
            }
        }

        /// <summary>Compares parameter lists by their types, so that two constructors with the same types are one.</summary>
        private sealed class SequenceComparer : IEqualityComparer<ImmutableArray<string>>
        {
            public bool Equals(ImmutableArray<string> x, ImmutableArray<string> y) => x.Select(TypeOf).SequenceEqual(y.Select(TypeOf));

            public int GetHashCode(ImmutableArray<string> obj) => obj.Aggregate(17, (hash, item) => hash * 31 + StringComparer.Ordinal.GetHashCode(TypeOf(item)));

            private static string TypeOf(string parameter) => parameter.Substring(0, parameter.LastIndexOf(' '));
        }
    }
}
