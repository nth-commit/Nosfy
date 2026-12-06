using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Language.TreeReading;
using Kind = Nosfy.Compiler.Language.NosfyGrammar.Kind;
using Node = Nosfy.Compiler.Language.NosfyGrammar.Node;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Checks a parsed rule set and lowers it to the bound model. Anything the
    /// grammar allows but the compiler can't generate yet is reported as NOSFY002
    /// at the construct's span, so authors see exactly which feature is missing.
    /// </summary>
    public sealed class Binder
    {
        private static readonly string[] UsagePlaceholders = { "symbol", "target", "site", "rule" };

        /// <summary>The form of a rule ID: upper-case letters and digits, ending in a digit.</summary>
        private static readonly Regex RuleIdPattern = new Regex("^[A-Z][A-Z0-9]*[0-9]$");

        /// <summary>C# type keywords, which a condition may name on their own.</summary>
        private static readonly Dictionary<string, string> CSharpTypeNames = new Dictionary<string, string>
        {
            ["bool"] = "System.Boolean",
            ["byte"] = "System.Byte",
            ["sbyte"] = "System.SByte",
            ["char"] = "System.Char",
            ["decimal"] = "System.Decimal",
            ["double"] = "System.Double",
            ["float"] = "System.Single",
            ["int"] = "System.Int32",
            ["uint"] = "System.UInt32",
            ["nint"] = "System.IntPtr",
            ["nuint"] = "System.UIntPtr",
            ["long"] = "System.Int64",
            ["ulong"] = "System.UInt64",
            ["short"] = "System.Int16",
            ["ushort"] = "System.UInt16",
            ["object"] = "System.Object",
            ["string"] = "System.String",
            ["void"] = "System.Void",
        };

        private readonly List<NosfyDiagnostic> _diagnostics = new List<NosfyDiagnostic>();

        /// <summary>The syntax errors reported; a rule or case that adds one has failed.</summary>
        private int _syntaxErrors;

        private readonly HashSet<string> _selectors = new HashSet<string>();

        /// <summary>Each bound selector, by name, with the selectors its condition refers to.</summary>
        private readonly Dictionary<string, (BoundPredicate? Condition, List<NosfyGrammar.IdentifierToken> References)> _boundSelectors =
            new Dictionary<string, (BoundPredicate?, List<NosfyGrammar.IdentifierToken>)>();

        /// <summary>While a selector binds: the selectors it refers to.</summary>
        private List<NosfyGrammar.IdentifierToken>? _references;

        /// <summary>`using Alias = Name`: alias to the namespace or type it names.</summary>
        private readonly Dictionary<string, string> _aliases = new Dictionary<string, string>();

        /// <summary>`using Name`, in file order.</summary>
        private ImmutableArray<string> _imports = ImmutableArray<string>.Empty;

        /// <summary>The methods `custom` may call; null when there is no rules project to check.</summary>
        private readonly CustomMethods? _customs;

        /// <summary>The generated analyzer's full name, whose partial class holds `custom` methods.</summary>
        private string _analyzerType = "";

        /// <summary>
        /// While an attached occurrence's conditions bind, "an attribute" or "a modifier": they
        /// test the declaration carrying it.
        /// </summary>
        private string? _attachedOccurrence;

        /// <summary>Whether the conditions being bound belong to an effect whose occurrence is a conversion, where `via` belongs.</summary>
        private bool _conversionOccurrence;

        /// <summary>The ID of the rule being bound, for the TODO markers its fixes write.</summary>
        private string _ruleId = "";

        /// <summary>Each modifier occurrence's declarations, checked once every selector is bound.</summary>
        private readonly List<(BoundPredicate Declaration, string? Keyword, TextSpan Span)> _kindChecks =
            new List<(BoundPredicate, string?, TextSpan)>();

        /// <summary>Each reference occurrence's target, checked once every selector is bound.</summary>
        private readonly List<BoundPredicate> _useTargets = new List<BoundPredicate>();

        /// <summary>The rules file, to place C# errors in templates; without it they go on the whole template.</summary>
        private readonly SourceText? _source;

        /// <summary>One descriptor for each C# error ID a template has given, so the C# code shows in the rules file.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Microsoft.CodeAnalysis.DiagnosticDescriptor> CSharpErrors =
            new System.Collections.Concurrent.ConcurrentDictionary<string, Microsoft.CodeAnalysis.DiagnosticDescriptor>();

        private Binder(CustomMethods? customs, SourceText? source)
        {
            _customs = customs;
            _source = source;
        }

        /// <param name="className">The generated analyzer's class name: the rules file's name without its extension.</param>
        /// <param name="customs">
        /// The methods in the rules project that `custom` may call. Without it, `custom` conditions
        /// bind unchecked, as `static bool Name(ISymbol symbol)`.
        /// </param>
        /// <param name="rootNamespace">The rules project's RootNamespace: the namespace of a file without a `namespace` line.</param>
        /// <param name="source">The rules file's text, so a C# error in a template is reported where it is in the template.</param>
        public static (BoundRuleSet? RuleSet, ImmutableArray<NosfyDiagnostic> Diagnostics) Bind(NosfyGrammar.FileSyntax syntax, string className, CustomMethods? customs = null, string? rootNamespace = null, SourceText? source = null)
        {
            var binder = new Binder(customs, source);
            var ruleSet = binder.BindRuleSet(syntax, className, rootNamespace);
            var diagnostics = binder._diagnostics.ToImmutableArray();
            return (diagnostics.Any(d => d.IsError) ? null : ruleSet, diagnostics);
        }

        /// <summary>A class name like the file name: "unresolved-name" gives "UnresolvedName", "default" gives "Default".</summary>
        private static string Suggest(string fileName)
        {
            var name = new StringBuilder();
            var startOfWord = true;
            foreach (var c in fileName)
            {
                if (!char.IsLetterOrDigit(c))
                {
                    startOfWord = true;
                    continue;
                }

                name.Append(startOfWord ? char.ToUpperInvariant(c) : c);
                startOfWord = false;
            }

            if (name.Length == 0)
            {
                return "Rules";
            }

            return char.IsDigit(name[0]) ? "_" + name : name.ToString();
        }

        private void NotSupported(TextSpan span, string feature) =>
            _diagnostics.Add(new NosfyDiagnostic(NosfyDiagnostics.NotSupported, span, feature));

        private void Error(TextSpan span, string message) =>
            _diagnostics.Add(new NosfyDiagnostic(NosfyDiagnostics.SemanticError, span, message));

        private void Warning(Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor, TextSpan span, string message) =>
            _diagnostics.Add(new NosfyDiagnostic(descriptor, span, message));

        /// <summary>
        /// A line out of the grammar's order, or a rule, case or selector without what the
        /// grammar requires of it. The grammar gives these, so they are syntax errors (NOSFY001).
        /// </summary>
        private void SyntaxError(TextSpan span, string message)
        {
            _syntaxErrors++;
            _diagnostics.Add(new NosfyDiagnostic(NosfyDiagnostics.SyntaxError, span, message));
        }

        private BoundRuleSet BindRuleSet(NosfyGrammar.FileSyntax syntax, string className, string? rootNamespace)
        {
            var header = ReadHeader(syntax);

            // The file's lines after its header: usings, then items, and the lines that didn't parse.
            var usingLines = new List<NosfyGrammar.UsingSyntax>();
            var items = new List<Node>();
            foreach (var line in FileLines(syntax))
            {
                if (line == header.Line)
                {
                    continue;
                }

                var (node, misplaced) = Unwrap(line);
                switch (node.Kind)
                {
                    case Kind.Header when misplaced == null:
                        // Only the first line can be a header. The parser reported one it read out of place.
                        var keyword = FirstToken(node);
                        SyntaxError(keyword.Span, $"Expected 'rule', 'selector', 'prelude', 'target' or 'package', found '{keyword.Text}'");
                        break;

                    // A directive the parser stopped in has its error.
                    case Kind.Using when node.ErrorAtEnd() == null:
                        usingLines.Add(new NosfyGrammar.UsingSyntax(node));
                        break;
                    case Kind.Item:
                        items.Add(Unwrap(node.Children.OfType<Node>().First()).Node);
                        break;
                }
            }

            // Errors about the file as a whole point at its namespace, or, without one, at its first using or item.
            var headerSpan = header.Span ?? new TextSpan(
                usingLines.Select(u => u.Node.Span.Start)
                    .Concat(items.Where(i => i.Kind is Kind.Selector or Kind.Rule || (i.Kind is Kind.Prelude or Kind.Target or Kind.Package && i.ErrorAtEnd() == null)).Select(i => i.Span.Start))
                    .DefaultIfEmpty(0)
                    .Min(),
                0);

            string ruleSetNamespace;
            if (header.Namespace is { } name)
            {
                ruleSetNamespace = name;
            }
            else if (string.IsNullOrWhiteSpace(rootNamespace))
            {
                Error(headerSpan, "A rules file without a 'namespace' line takes its project's RootNamespace, and the project has none; start the file with a line such as 'namespace Contoso'");
                ruleSetNamespace = "";
            }
            else if (!rootNamespace!.Split('.').All(Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier))
            {
                Error(headerSpan, $"A rules file without a 'namespace' line takes its project's RootNamespace, and '{rootNamespace}' isn't a namespace; start the file with a line such as 'namespace Contoso', or set <RootNamespace> in the project");
                ruleSetNamespace = "";
            }
            else
            {
                ruleSetNamespace = rootNamespace;
            }

            // The file's name is the class's, so it has to be one C# accepts.
            if (!Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(className)
                || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(className) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None)
            {
                Error(headerSpan, $"A rules file's name is its analyzer's class name, so '{className}' must be a C# identifier that isn't a keyword; rename the file, as in '{Suggest(className)}.nosfy'");
            }

            if (header.Version is { } version && version.Text != "1")
            {
                Error(version.Span, $"Unknown language version {version.Text}; this compiler understands version 1");
            }

            var usings = BindUsings(usingLines);
            _analyzerType = ruleSetNamespace + "." + className;

            // Each selector's name, in order. A selector the parser stopped in keeps its name.
            var selectorNames = new List<Token>();
            foreach (var item in items)
            {
                if (item.Kind == Kind.Selector && new NosfyGrammar.SelectorSyntax(item).Identifier?.Token is { } selector)
                {
                    selectorNames.Add(selector);
                    if (!_selectors.Add(selector.Text))
                    {
                        Error(selector.Span, $"A selector named '{selector.Text}' is already defined");
                    }
                }
            }

            var rules = ImmutableArray.CreateBuilder<BoundRule>();
            var ids = new HashSet<string>();
            var preludes = ImmutableArray.CreateBuilder<BoundPrelude>();
            var preludeNames = new HashSet<string>();
            NosfyGrammar.TargetSyntax? target = null;
            var packages = ImmutableArray.CreateBuilder<BoundPackage>();
            foreach (var item in items)
            {
                switch (item.Kind)
                {
                    case Kind.Selector:
                        BindSelector(new NosfyGrammar.SelectorSyntax(item));
                        break;

                    // A prelude, target or package the parser stopped in has its error.
                    case Kind.Prelude when item.ErrorAtEnd() == null:
                        preludes.Add(BindPrelude(new NosfyGrammar.PreludeSyntax(item), preludeNames));
                        break;
                    case Kind.Target when item.ErrorAtEnd() == null:
                        if (target != null)
                        {
                            Error(item.Span, "A file has at most one 'target'");
                        }
                        else
                        {
                            target = new NosfyGrammar.TargetSyntax(item);
                            BindTarget(target);
                        }

                        break;
                    case Kind.Package when item.ErrorAtEnd() == null:
                        if (BindPackage(new NosfyGrammar.PackageSyntax(item), packages) is { } package)
                        {
                            packages.Add(package);
                        }

                        break;
                    case Kind.Rule:
                        var rule = new NosfyGrammar.RuleSyntax(item);
                        var id = RuleId(rule);
                        CheckRuleId(id, ids);
                        if (BindRule(rule, id, _analyzerType) is { } bound)
                        {
                            rules.Add(bound);
                        }

                        break;
                }
            }

            // Selectors may come after the rules that use them, so kinds are checked once all are bound.
            foreach (var (declaration, keyword, span) in _kindChecks)
            {
                CheckCanCarry(declaration, keyword, span);
            }

            foreach (var useTarget in _useTargets)
            {
                CheckCustomsAreNamed(useTarget);
            }

            return new BoundRuleSet(
                ruleSetNamespace,
                className,
                OrderSelectors(selectorNames),
                rules.ToImmutable(),
                new BoundExamples(target?.String!.Text ?? TargetFrameworks.Default, packages.ToImmutable(), preludes.ToImmutable(), usings));
        }

        /// <summary>A rule ID's form, and that no other rule has it. A missing ID was reported by the parser.</summary>
        private void CheckRuleId(Token id, HashSet<string> ids)
        {
            if (id.Text.Length > 0 && !RuleIdPattern.IsMatch(id.Text))
            {
                Error(id.Span, $"Rule ID '{id.Text}' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)");
            }
            else if (id.Text.Length > 0 && !ids.Add(id.Text))
            {
                Error(id.Span, $"Rule ID '{id.Text}' is already used in this rule set");
            }
        }

        private void BindSelector(NosfyGrammar.SelectorSyntax selector)
        {
            CheckSelectorLines(selector);
            _references = new List<NosfyGrammar.IdentifierToken>();
            var condition = BindConditions(Segments(selector.ConditionLines), 0, Context.Symbol);
            if (selector.Identifier is { } name && !_boundSelectors.ContainsKey(name.Text))
            {
                _boundSelectors.Add(name.Text, (condition, _references));
            }

            _references = null;
        }

        // Selector ::= 'selector' Identifier ( Line SelectorBlock? | SelectorBlock )
        /// <summary>
        /// The order of a selector's lines: its conditions, then its examples. A selector needs
        /// a condition. Reports each dropped <c>at</c> in the conditions that parsed.
        /// </summary>
        private void CheckSelectorLines(NosfyGrammar.SelectorSyntax selector)
        {
            var reports = _syntaxErrors;
            var header = selector.Identifier == null ? HeaderError(selector.Node) : null;
            var first = selector.Node.Children.OfType<Node>().TakeWhile(c => c.Kind != Kind.SelectorBlock).ToList();
            if (first.FirstOrDefault(c => c.Kind == Kind.Line) is { } line && !first.Any(c => c.Kind == Kind.Error && c != header))
            {
                ReportDroppedAt(line);
            }

            var examples = 0;
            foreach (var child in selector.SelectorBlock?.Node.Children.OfType<Node>() ?? Enumerable.Empty<Node>())
            {
                var (inner, misplaced) = Unwrap(child);
                if (inner.Kind == Kind.SelectorItem)
                {
                    inner = inner.Children.OfType<Node>().First();
                }

                switch (inner.Kind)
                {
                    case Kind.Line when misplaced == null && inner.ErrorAtEnd() == null:
                        ReportDroppedAt(inner);
                        if (examples > 0 && !Failed(inner))
                        {
                            SyntaxError(FirstToken(inner).Span, "A selector's conditions come before its examples");
                        }

                        break;
                    case Kind.Example when misplaced == null && inner.ErrorAtEnd() == null:
                        examples++;
                        break;
                }
            }

            if (selector.ConditionLines.Count == 0 && _syntaxErrors == reports && !Failed(selector.Node))
            {
                SyntaxError(new TextSpan(selector.ConditionsStart, 0), "Expected at least one condition before the examples");
            }
        }

        /// <summary>
        /// Puts each selector after the selectors it refers to, so generated code can initialize
        /// them in order. A selector that refers to itself, directly or through others, is an
        /// error at the reference that closes the loop.
        /// </summary>
        private ImmutableArray<BoundSelector> OrderSelectors(List<Token> selectors)
        {
            var ordered = ImmutableArray.CreateBuilder<BoundSelector>();
            var done = new HashSet<string>();
            var path = new List<string>();

            void Visit(string name)
            {
                if (done.Contains(name) || !_boundSelectors.TryGetValue(name, out var selector))
                {
                    return;
                }

                path.Add(name);
                foreach (var reference in selector.References)
                {
                    var target = reference.Text;
                    var loop = path.IndexOf(target);
                    if (loop >= 0)
                    {
                        var cycle = path.Skip(loop).Append(target);
                        Error(reference.Span, $"Selector '{target}' refers to itself: {string.Join(" -> ", cycle)}");
                    }
                    else
                    {
                        Visit(target);
                    }
                }

                path.RemoveAt(path.Count - 1);
                done.Add(name);
                if (selector.Condition is { } condition)
                {
                    ordered.Add(new BoundSelector(name, condition));
                }
            }

            foreach (var selector in selectors)
            {
                Visit(selector.Text);
            }

            return ordered.ToImmutable();
        }

        /// <summary>
        /// Records aliases and imports for symbol references. Whether each names a real
        /// namespace or type is up to the compilation: the example runner checks it.
        /// </summary>
        private ImmutableArray<BoundUsing> BindUsings(List<NosfyGrammar.UsingSyntax> usings)
        {
            var bound = ImmutableArray.CreateBuilder<BoundUsing>();
            var imports = ImmutableArray.CreateBuilder<string>();
            foreach (var directive in usings)
            {
                // A missing name was reported by the parser.
                if (directive.QualifiedName is not { } qualified)
                {
                    continue;
                }

                var name = string.Join(".", qualified.Identifiers.Select(i => i.Text));
                if (directive.Identifier is { } alias)
                {
                    if (CSharpTypeNames.ContainsKey(alias.Text))
                    {
                        Error(alias.Span, $"'{alias.Text}' is a C# type keyword, so it can't be an alias");
                        continue;
                    }

                    if (_aliases.ContainsKey(alias.Text))
                    {
                        Error(alias.Span, $"An alias named '{alias.Text}' is already defined");
                        continue;
                    }

                    _aliases.Add(alias.Text, name);
                }
                else
                {
                    if (imports.Contains(name))
                    {
                        Error(qualified.Node.Span, $"'{name}' is already imported");
                        continue;
                    }

                    imports.Add(name);
                }

                bound.Add(new BoundUsing(directive.Identifier?.Text, name, qualified.Node.Span));
            }

            _imports = imports.ToImmutable();
            return bound.ToImmutable();
        }

        private BoundPrelude BindPrelude(NosfyGrammar.PreludeSyntax prelude, HashSet<string> names)
        {
            if (prelude.String is { } name)
            {
                if (!IsAssemblyName(name.Text))
                {
                    Error(name.Token.Span, $"'{name.Text}' isn't an assembly name; use a dotted name such as \"Contoso.Stubs\"");
                }
                else if (!names.Add(name.Text))
                {
                    Error(name.Token.Span, $"A prelude named '{name.Text}' is already defined");
                }
            }

            return new BoundPrelude(prelude.String?.Text, prelude.CodeBlock!.Text, prelude.CodeBlock.Token.Span);
        }

        private void BindTarget(NosfyGrammar.TargetSyntax target)
        {
            var framework = target.String!.Text;
            if (!TargetFrameworks.Supported.Contains(framework))
            {
                Error(target.String.Token.Span, $"Unknown target '{framework}'; use one of {string.Join(", ", TargetFrameworks.Supported)}");
            }
        }

        /// <summary>A NuGet package ID: letters, digits and '_', in parts joined by '.' or '-'.</summary>
        private static readonly Regex PackageIdPattern = new Regex(@"^\w+([.-]\w+)*$", RegexOptions.CultureInvariant);

        /// <summary>One exact NuGet version: two to four numbers, then an optional SemVer prerelease and build.</summary>
        private static readonly Regex PackageVersionPattern = new Regex(
            @"^\d+(\.\d+){1,3}(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?(\+[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$",
            RegexOptions.CultureInvariant);

        /// <returns>The package, or null when its ID is already referenced.</returns>
        private BoundPackage? BindPackage(NosfyGrammar.PackageSyntax package, IEnumerable<BoundPackage> earlier)
        {
            var id = package.Strings[0];
            var version = package.Strings[1];
            if (!PackageIdPattern.IsMatch(id.Text) || id.Text.Length > 100)
            {
                Error(id.Token.Span, $"'{id.Text}' isn't a package ID; an ID is letters, digits, '.', '-' and '_', as in 'Microsoft.EntityFrameworkCore'");
            }
            else if (earlier.Any(p => string.Equals(p.Id, id.Text, StringComparison.OrdinalIgnoreCase)))
            {
                Error(package.Node.Span, $"The package '{id.Text}' is already referenced");
                return null;
            }

            if (version.Text.IndexOfAny(new[] { '[', '(', ',', '*' }) >= 0)
            {
                var what = version.Text.Contains('*') ? "floats" : "is a range";
                Error(version.Token.Span, $"A package's version is one exact version, as in '8.0.0', so every build compiles the examples against the same assemblies; '{version.Text}' {what}");
            }
            else if (!PackageVersionPattern.IsMatch(version.Text))
            {
                Error(version.Token.Span, $"'{version.Text}' isn't a package version; give one exact version, as in '8.0.0' or '9.0.0-preview.1'");
            }

            return new BoundPackage(id.Text, version.Text, package.Node.Span);
        }

        /// <summary>Identifiers joined by dots, as in Contoso.Stubs.</summary>
        private static bool IsAssemblyName(string name) =>
            name.Split('.').All(part =>
                part.Length > 0 &&
                (char.IsLetter(part[0]) || part[0] == '_') &&
                part.All(c => char.IsLetterOrDigit(c) || c == '_'));

        // ------------------------------------------------------------ rules

        /// <summary>A rule's ID, or a missing one after 'rule' when the parser found none; the parser reported that.</summary>
        private static Token RuleId(NosfyGrammar.RuleSyntax rule) =>
            rule.Identifier?.Token ?? new Token(TokenKind.Identifier, "", new TextSpan(FirstToken(rule.Node).Span.End, 0));

        /// <summary>A rule's or case's body, as its lines are read: an effect, its examples, its fixes.</summary>
        private sealed class Body
        {
            /// <param name="owner">"rule" or "case", for messages.</param>
            public Body(string owner) => Owner = owner;

            /// <summary>"rule" or "case", for messages.</summary>
            public string Owner { get; }

            /// <summary>Whether a line of the body has been read.</summary>
            public bool Started { get; set; }

            /// <summary>The Effect line, or the Error line of an effect that didn't parse.</summary>
            public Node? Effect { get; set; }

            public List<NosfyGrammar.ExampleSyntax> Examples { get; } = new List<NosfyGrammar.ExampleSyntax>();

            /// <summary>The fixes whose first line parsed.</summary>
            public List<NosfyGrammar.FixSyntax> Fixes { get; } = new List<NosfyGrammar.FixSyntax>();
        }

        /// <param name="Message">The string of the case's `message`, which replaces the rule's.</param>
        private sealed record Case(Token Keyword, Token? Message, Body Body);

        /// <summary>
        /// Reads a rule's lines in the order they stand, reports a line out of the grammar's
        /// order, and binds the rule. The parser keeps a line out of order as a Misplaced node
        /// and leaves it to this (<c>NosfyGrammar.ReportMisplaced</c>). A line that didn't parse
        /// has the parser's error, and no other.
        /// </summary>
        // Rule ::= 'rule' Identifier String INDENT ( Setting NEWLINE )* ( RuleBody | RuleCase ( NEWLINE RuleCase )+ ) DEDENT
        private BoundRule? BindRule(NosfyGrammar.RuleSyntax rule, Token id, string defaultCategory)
        {
            ReportDroppedAtIn(rule.Node);
            _ruleId = id.Text;
            var reports = _syntaxErrors;
            var settings = new List<NosfyGrammar.SettingSyntax>();
            var body = new Body("rule");
            var ruleCases = new List<Case>();

            // A 'case' line makes the rule one with cases, whether or not it parsed.
            var withCases = false;
            foreach (var line in BlockLines(rule.Node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var broken = ReportedByParser(inner, misplaced, Kind.Rule);
                var lineFailed = inner.Kind == Kind.Error || Failed(line);
                if (IsSetting(first))
                {
                    if (inner.Kind == Kind.Setting)
                    {
                        settings.Add(new NosfyGrammar.SettingSyntax(inner));
                        if ((body.Started || withCases) && !lineFailed)
                        {
                            SyntaxError(first.Span, withCases ? "Settings come before the cases" : "Settings come before the effect");
                        }
                    }
                }
                else if (first.IsKeyword("case"))
                {
                    if (body.Started)
                    {
                        if (!broken)
                        {
                            SyntaxError(first.Span, "A rule has one effect or two or more cases, not both");
                        }
                    }
                    else
                    {
                        withCases = true;
                        if (inner.Kind == Kind.RuleCase)
                        {
                            ruleCases.Add(ReadCase(inner));
                        }
                    }
                }
                else if (withCases && StartsBodyLine(first))
                {
                    if (!broken)
                    {
                        SyntaxError(first.Span, "In a rule with cases, effects, fixes and examples go inside a case");
                    }
                }
                else if (StartsBodyLine(first))
                {
                    BodyLine(body, inner, lineFailed);
                }
            }

            var failed = HeaderError(rule.Node) != null || _syntaxErrors != reports || Failed(rule.Node);
            if (ruleCases.Count == 1 && !failed)
            {
                SyntaxError(ruleCases[0].Keyword.Span, "A rule with cases needs two or more; move this case's lines into the rule");
            }

            if (ruleCases.Count == 0 && body.Effect == null && !failed)
            {
                SyntaxError(id.Span, $"Rule {id.Text} has no effect; add a 'forbid', 'require' or 'restrict' line");
            }

            NosfyGrammar.Severity? severity = null;
            Token? messageText = null;
            string? category = null, because = null, help = null;
            var set = new HashSet<string>();
            foreach (var setting in settings)
            {
                var keyword = setting.Node.Children[0] is NosfyGrammar.Leaf leaf ? leaf.Token.Text : "";
                if (!set.Add(keyword))
                {
                    Error(setting.Node.Span, $"'{keyword}' is set more than once");
                    continue;
                }

                switch (setting.Choice)
                {
                    case NosfyGrammar.SeveritySettingSyntax s:
                        severity = s.Severity;
                        break;
                    case NosfyGrammar.CategorySettingSyntax c:
                        category = c.String?.Text;
                        break;
                    case NosfyGrammar.MessageSettingSyntax m:
                        messageText = m.String?.Token;
                        break;
                    case NosfyGrammar.BecauseSettingSyntax b:
                        because = b.String?.Text;
                        break;
                    case NosfyGrammar.HelpSettingSyntax h:
                        help = h.String?.Text;
                        break;
                }
            }

            var title = rule.String?.Text ?? "";
            var message = messageText is { } text
                ? BindMessage(text)
                : EscapeFormat(title);
            var cases = ruleCases.Count == 0
                ? BindBody(body) is ({ } effect, { } fixes) && message != null && CheckExpected(messageText, effect, "message", "rule")
                    ? ImmutableArray.Create(new BoundCase(message, effect, fixes))
                    : (ImmutableArray<BoundCase>?)null
                : BindCases(ruleCases, message, messageText);

            if (cases is not { } boundCases || message == null)
            {
                return null;
            }

            return new BoundRule(
                id.Text,
                title,
                severity switch
                {
                    NosfyGrammar.Severity.Error => "Error",
                    NosfyGrammar.Severity.Info => "Info",
                    NosfyGrammar.Severity.Hidden => "Hidden",
                    _ => "Warning",
                },
                category ?? defaultCategory,
                because,
                help,
                boundCases);
        }

        // RuleCase ::= 'case' INDENT ( 'message' String NEWLINE )? RuleBody DEDENT
        /// <summary>Reads a case's lines in the order they stand, and reports a line out of that order.</summary>
        private Case ReadCase(Node node)
        {
            var reports = _syntaxErrors;
            var keyword = FirstToken(node);
            var body = new Body("case");

            // The message the grammar allows is part of the case's node.
            var message = new NosfyGrammar.RuleCaseSyntax(node).String?.Token;
            var brokenMessage = BrokenMessage(node);
            foreach (var line in BlockLines(node))
            {
                var (inner, misplaced) = Unwrap(line);
                if (line == brokenMessage || FirstLeaf(line)?.Token is not { } first)
                {
                    continue;
                }

                var broken = ReportedByParser(inner, misplaced, Kind.RuleCase);
                var lineFailed = inner.Kind == Kind.Error || Failed(line);
                if (IsSetting(first) && first.Text != "message")
                {
                    if (!broken)
                    {
                        SyntaxError(first.Span, $"A case may set only 'message'; '{first.Text}' belongs to the rule");
                    }
                }
                else if (IsSetting(first))
                {
                    if (inner.Kind == Kind.Setting)
                    {
                        var again = message != null || body.Started;
                        message ??= inner.Find("String")?.Token;
                        if (again && !lineFailed)
                        {
                            SyntaxError(first.Span, "A case's 'message' comes once, before its effect");
                        }
                    }
                }
                else if (StartsBodyLine(first))
                {
                    BodyLine(body, inner, lineFailed);
                }
            }

            if (body.Effect == null && _syntaxErrors == reports && !Failed(node))
            {
                SyntaxError(keyword.Span, "This case has no effect; add a 'forbid', 'require' or 'restrict' line");
            }

            return new Case(keyword, message, body);
        }

        // RuleBody ::= Effect ( NEWLINE Example )* ( NEWLINE Fix )*
        /// <summary>One line of a body, in the order the lines stand. A line out of order is reported and kept.</summary>
        private void BodyLine(Body body, Node line, bool lineFailed)
        {
            switch (line.Kind)
            {
                case Kind.Effect:
                case Kind.Error when FirstToken(line) is { Kind: TokenKind.Keyword, Text: "forbid" or "require" or "restrict" }:
                    body.Started = true;
                    if (body.Effect == null)
                    {
                        body.Effect = line;
                    }
                    else if (!lineFailed)
                    {
                        SyntaxError(FirstToken(line).Span, body.Owner == "rule"
                            ? "A rule has one effect; for several checks under one ID, use 'case' blocks"
                            : "A case has one effect");
                    }

                    break;
                case Kind.Fix:
                    var misplacedFix = body.Effect == null;
                    body.Started = true;
                    if (HeaderError(line) != null)
                    {
                        // The fix's first line didn't parse; it is only its error.
                        break;
                    }

                    body.Fixes.Add(new NosfyGrammar.FixSyntax(line));
                    if (misplacedFix && !lineFailed)
                    {
                        SyntaxError(FirstToken(line).Span, "Fixes come after the effect and its examples");
                    }

                    FixLineOrder(line);
                    break;
                case Kind.Example:
                    body.Started = true;
                    var afterFix = body.Fixes.Count > 0;
                    body.Examples.Add(new NosfyGrammar.ExampleSyntax(line));
                    if (body.Effect == null && !lineFailed)
                    {
                        SyntaxError(FirstToken(line).Span, "Examples come after the effect");
                    }
                    else if (afterFix && !lineFailed)
                    {
                        SyntaxError(FirstToken(line).Span, $"A {body.Owner}'s examples come before its fixes; an example of a fix goes inside the fix, with a 'becomes' block");
                    }

                    break;
                case Kind.Error:
                    body.Started = true;
                    break;
            }
        }

        // FixBody ::= INDENT FixAction ( NEWLINE FixAction )* ( NEWLINE FixExample )* DEDENT
        //           | INDENT FixExample ( NEWLINE FixExample )* DEDENT
        /// <summary>Reports a fix's action after its examples, which the parser read out of order.</summary>
        private void FixLineOrder(Node fix)
        {
            var examples = 0;
            foreach (var line in FixLines(fix))
            {
                var (inner, _) = Unwrap(line);
                if (inner.Kind == Kind.FixExample)
                {
                    examples++;
                }
                else if (inner.Kind == Kind.FixAction && examples > 0)
                {
                    SyntaxError(FirstToken(inner).Span, "A fix's actions come before its examples");
                }
            }
        }

        /// <summary>
        /// Whether the parser reported a line: one it couldn't read, or one it read as a line of
        /// the grammar that doesn't belong in a rule or case. Such a line has that error, and no
        /// message about its order.
        /// </summary>
        private static bool ReportedByParser(Node line, Node? misplaced, Kind within) =>
            line.Kind == Kind.Error || (misplaced != null && !NosfyGrammar.IsRuleLine(within, line.Kind));

        /// <summary>
        /// Whether a line or block failed: it holds a line the parser couldn't read, or one it
        /// read out of place and reported. An empty Error where a rule's or case's block ended
        /// early isn't a failure: it is the missing effect or case, which this reports.
        /// </summary>
        private static bool Failed(Node node) =>
            node.Children.Any(c => c is Node inner
                && ((inner.Kind == Kind.Error && !(inner.Children.Count == 0 && NosfyGrammar.EndsBlock(node, inner)))
                    || (inner.Kind == Kind.Misplaced && !(inner.Children.FirstOrDefault() is Node line && NosfyGrammar.IsRuleLine(node.Kind, line.Kind)))
                    || Failed(inner)));

        /// <summary>
        /// Each case is a check of its own, with its own message or the rule's. Of the cases that
        /// flag one kind of occurrence, the first that matches an occurrence reports it. Cases of
        /// different kinds flag different occurrences, so they report independently.
        /// </summary>
        /// <param name="ruleMessage">The rule's message format; null when it has errors.</param>
        /// <param name="ruleMessageText">The rule's `message`; null when it has none.</param>
        private ImmutableArray<BoundCase>? BindCases(List<Case> cases, string? ruleMessage, Token? ruleMessageText)
        {
            var bound = ImmutableArray.CreateBuilder<BoundCase>(cases.Count);
            var ok = true;
            foreach (var @case in cases)
            {
                var message = @case.Message is { } caseMessage ? BindMessage(caseMessage) : ruleMessage;
                var (effect, fixes) = BindBody(@case.Body);
                if (effect is { } e && fixes is { } f && message != null && CheckExpected(@case.Message ?? ruleMessageText, e, "message", "case"))
                {
                    bound.Add(new BoundCase(message, e, f));
                }
                else
                {
                    ok = false;
                }
            }

            return ok ? bound.MoveToImmutable() : null;
        }

        /// <summary>What an effect reports, for errors.</summary>
        private static string Flags(BoundEffect effect) => effect switch
        {
            BoundForbidUse => "references",
            BoundForbidConversion => "conversions",
            BoundForbidAttribute => "attributes",
            BoundForbidModifier => "modifiers",
            BoundRequireModifier or BoundRequireAttribute => "declarations that lack something",
            BoundForbidName or BoundRequireName => "names",
            BoundForbidFile or BoundRequireFile => "files",
        };

        private (BoundEffect? Effect, ImmutableArray<BoundFix>? Fixes) BindBody(Body body)
        {
            // An effect that is missing, or didn't parse, has its error already.
            var effect = body.Effect is { Kind: Kind.Effect } node && new NosfyGrammar.EffectSyntax(node) is var syntax
                ? BindEffect(FirstToken(node), syntax.Body?.ConditionLines ?? Array.Empty<NosfyGrammar.BlockLine>())
                : null;
            var fixes = BindFixes(body, effect);
            return CheckExampleReferences(body) ? (effect, fixes) : (effect, null);
        }

        /// <summary>
        /// Each `example N` in a fix names one of the body's `example`s, counted from 1. Nonexamples
        /// aren't counted, since a fix needs code that raises the rule.
        /// </summary>
        private bool CheckExampleReferences(Body body)
        {
            var ok = true;
            var owner = body.Owner;
            var count = body.Examples.Count(e => e.Kind == NosfyGrammar.ExampleKind.Example);
            foreach (var reference in body.Fixes.SelectMany(f => f.FixBody?.FixExamples ?? Array.Empty<NosfyGrammar.FixExampleSyntax>()).Select(e => e.Integer?.Token).OfType<Token>())
            {
                var valid = int.TryParse(reference.Text, out var n) && n >= 1 && n <= count;
                if (valid)
                {
                    continue;
                }

                Error(reference.Span, count switch
                {
                    0 => $"This {owner} has no examples for 'example {reference.Text}' to refer to; give the fix's example a code block of its own",
                    1 => $"This {owner} has one example, so a fix refers to it as 'example 1'; nonexamples aren't counted",
                    _ => $"This {owner} has {count} examples, so 'example {reference.Text}' refers to none; a fix refers to them as 'example 1' to 'example {count}', counting the {owner}'s examples but not its nonexamples",
                });
                ok = false;
            }

            return ok;
        }

        /// <summary>A body's fixes, in order. A fix's examples are checked by the example runner.</summary>
        /// <param name="effect">The body's effect; null when it has errors.</param>
        private ImmutableArray<BoundFix>? BindFixes(Body body, BoundEffect? effect)
        {
            var ok = true;
            var bound = ImmutableArray.CreateBuilder<BoundFix>(body.Fixes.Count);
            foreach (var fix in body.Fixes)
            {
                // A fix whose first line didn't parse isn't in the body, so the title is there.
                var fixTitle = fix.String!.Token;
                var title = BindMessage(fixTitle, "fix title");
                var action = BindFixAction(fix, fixTitle, effect);
                if (title != null && action is { } boundAction && CheckExpected(fixTitle, effect, "fix title", body.Owner, boundAction.Value is BoundDerivedFix))
                {
                    bound.Add(new BoundFix(title, boundAction));
                }
                else
                {
                    ok = false;
                }
            }

            return ok ? bound.MoveToImmutable() : null;
        }

        /// <summary>
        /// What a fix does. A fix without actions is derived from the effect, when the effect says
        /// what the code should be. Of the actions, only `custom` is built: other changes are
        /// written in C# until the language earns them.
        /// </summary>
        private BoundFixAction? BindFixAction(NosfyGrammar.FixSyntax fix, Token title, BoundEffect? effect)
        {
            if (fix.Derived)
            {
                switch (effect)
                {
                    case null:
                        return null;
                    case BoundForbidAttribute or BoundForbidModifier or BoundRequireModifier or BoundRequireAttribute or BoundRequireName or BoundRequireFile:
                    case BoundForbidName { Name: var shape } when !shape.Prefixes.IsEmpty || !shape.Suffixes.IsEmpty:
                        return new BoundDerivedFix(effect.Value);
                    case BoundForbidFile:
                        Error(title.Span, "There is no autofix for a rule 'forbid file …'. The body of the fix must be defined");
                        return null;
                    case BoundForbidConversion:
                        Error(title.Span, "There is no autofix for a rule 'forbid … as …'. The body of the fix must be defined");
                        return null;
                    case BoundForbidName:
                        Error(title.Span, "There is no autofix for a rule 'forbid case …' or 'forbid word …'. The body of the fix must be defined");
                        return null;
                    default:
                        Error(title.Span, "There is no autofix for a rule that forbids a reference, as 'forbid System.Console'. The body of the fix must be defined");
                        return null;
                }
            }

            var actions = fix.FixBody?.FixActions ?? Array.Empty<NosfyGrammar.FixActionSyntax>();
            if (actions.Count == 0)
            {
                // The parser reported the body's errors.
                return null;
            }

            // Several actions apply in order, as one code action.
            var bound = actions.Select(a => BindAction(a, effect)).ToList();
            if (bound.Any(b => b == null))
            {
                return null;
            }

            return bound.Count == 1 ? bound[0] : new BoundSequenceFix(bound.Select(b => b!.Value).ToImmutableArray());
        }

        /// <summary>One action of a fix. An action whose parts are missing has a syntax error, and binds to nothing.</summary>
        private BoundFixAction? BindAction(NosfyGrammar.FixActionSyntax action, BoundEffect? effect)
        {
            switch (action.Choice)
            {
                case NosfyGrammar.CustomFixActionSyntax custom:
                    return custom.Identifier is { } method ? BindCustomFix(method.Token) : null;
                case NosfyGrammar.SubstituteFixActionSyntax substitute:
                    return TemplateToken(substitute.Template) is { } substituteTemplate ? BindSubstitute(substituteTemplate, action.Node.Span, effect) : null;
                case NosfyGrammar.AddAttributeFixActionSyntax addAttribute:
                    return TemplateToken(addAttribute.Template) is { } addTemplate ? BindAddAttribute(addTemplate, addAttribute.FixTarget?.Kind, action.Node.Span, effect) : null;
                case NosfyGrammar.RemoveAttributeFixActionSyntax removeAttribute:
                    return removeAttribute.TypeRef is { } typeRef
                        && BindAttributeType(typeRef) is { } attribute
                        && BindPlace(removeAttribute.FixTarget?.Kind, effect, action.Node.Span, "remove attribute") is { } attributePlace
                        ? new BoundRemoveAttributeFix(attribute, attributePlace)
                        : null;
                case NosfyGrammar.AddModifierFixActionSyntax addModifier:
                    return ModifierText(action) is { } added
                        && BindPlace(addModifier.FixTarget?.Kind, effect, action.Node.Span, $"add {added}") is { } addPlace
                        ? new BoundModifierFix(added, Add: true, addPlace)
                        : null;
                case NosfyGrammar.RemoveModifierFixActionSyntax removeModifier:
                    return ModifierText(action) is { } removed
                        && BindPlace(removeModifier.FixTarget?.Kind, effect, action.Node.Span, $"remove {removed}") is { } removePlace
                        ? new BoundModifierFix(removed, Add: false, removePlace)
                        : null;
                case NosfyGrammar.RemoveStatementFixActionSyntax:
                    NotSupported(action.Node.Span, "'remove statement'");
                    return null;
                case NosfyGrammar.TodoFixActionSyntax:
                    NotSupported(action.Node.Span, "'todo'");
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>The string or code block of a template; null when the parser found neither.</summary>
        private static Token? TemplateToken(NosfyGrammar.TemplateSyntax? template) => template?.Choice switch
        {
            NosfyGrammar.StringToken text => text.Token,
            NosfyGrammar.CodeBlockToken code => code.Token,
            _ => null,
        };

        /// <summary>The modifier keyword of an 'add' or 'remove' action, as written.</summary>
        private static string? ModifierText(NosfyGrammar.FixActionSyntax action) =>
            action.Node.First(NosfyGrammar.Kind.Modifier) is { } modifier ? modifier.Words() : null;

        /// <summary>
        /// `add attribute "T"` adds the attributes the template writes, one or several separated
        /// by commas, in brackets of their own; the template may write those brackets itself. Where a rule flags
        /// references it goes on the member around the reference (`on site`, the default) or its
        /// type (`on site type`); otherwise on the flagged declaration (`on symbol`).
        /// </summary>
        private BoundFixAction? BindAddAttribute(Token template, NosfyGrammar.FixTargetKind? target, TextSpan span, BoundEffect? effect)
        {
            var code = new TemplateCode();
            if (!ExpandTemplate(template, template.Text, 0, code, nested: false, out _))
            {
                return null;
            }

            var (text, map) = code.Trimmed();

            // The attributes may come in one pair of brackets of the template's own. Any other
            // square bracket outside parentheses would split them into several pairs.
            var tokens = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseTokens(text)
                .Where(t => !Microsoft.CodeAnalysis.CSharpExtensions.IsKind(t, Microsoft.CodeAnalysis.CSharp.SyntaxKind.EndOfFileToken))
                .ToList();
            var bracketed = tokens.Count >= 2
                && Microsoft.CodeAnalysis.CSharpExtensions.IsKind(tokens[0], Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenBracketToken)
                && Microsoft.CodeAnalysis.CSharpExtensions.IsKind(tokens[tokens.Count - 1], Microsoft.CodeAnalysis.CSharp.SyntaxKind.CloseBracketToken);
            var depth = 0;
            foreach (var token in bracketed ? tokens.Skip(1).Take(tokens.Count - 2) : tokens)
            {
                switch (Microsoft.CodeAnalysis.CSharp.CSharpExtensions.Kind(token))
                {
                    case Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenParenToken:
                        depth++;
                        break;
                    case Microsoft.CodeAnalysis.CSharp.SyntaxKind.CloseParenToken:
                        depth--;
                        break;
                    case Microsoft.CodeAnalysis.CSharp.SyntaxKind.OpenBracketToken or Microsoft.CodeAnalysis.CSharp.SyntaxKind.CloseBracketToken when depth <= 0:
                        Error(TemplatePlace(template, token.Span, 0, text.Length, map), "An 'add attribute' template must be valid C# for a single attribute (or attribute list)");
                        return null;
                }
            }

            var attributes = bracketed
                ? text.Substring(tokens[0].Span.End, tokens[tokens.Count - 1].SpanStart - tokens[0].Span.End).Trim()
                : text;
            if (attributes.Length == 0)
            {
                Error(template.Span, "An 'add attribute' template must be valid C# for a single attribute (or attribute list)");
                return null;
            }

            var before = bracketed ? "" : "[";
            var after = bracketed ? "" : "]";
            var unit = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseCompilationUnit($"{before}{text}{after} class C {{ }}");
            var errors = unit.GetDiagnostics().Select(d =>
                (d.Id, Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), Span: d.Location.SourceSpan, d.Severity));
            if (ReportCSharpErrors(template, errors, before.Length, text.Length, map)
                || ReportGlobalInInterpolation(template, unit, before.Length, text.Length, map))
            {
                return null;
            }

            return BindPlace(target, effect, span, "add attribute") is { } place
                ? new BoundAddAttributeFix(ToFormat(attributes), place)
                : null;
        }

        /// <summary>
        /// The declaration an action changes, as a FixPlace member's name: the flagged declaration
        /// (`on symbol`, the default where the rule flags declarations), or around a flagged
        /// reference, the member (`on site`, the default there) or its type (`on site type`).
        /// Null after an error, or without an effect.
        /// </summary>
        /// <param name="target">The action's 'on' target; null without one.</param>
        private string? BindPlace(NosfyGrammar.FixTargetKind? target, BoundEffect? effect, TextSpan span, string action)
        {
            if (effect is not { } bound)
            {
                return null;
            }

            // A conversion, like a reference, is in a member's code.
            var references = bound.Value is BoundForbidUse or BoundForbidConversion;
            switch (target)
            {
                case NosfyGrammar.FixTargetKind.Symbol when references:
                    NotSupported(span, $"'{action} … on symbol' for a rule that flags {Flags(bound)}");
                    return null;
                case NosfyGrammar.FixTargetKind.Site or NosfyGrammar.FixTargetKind.SiteType when !references:
                    Error(span, $"'on site' and 'on site type' are for a rule that flags references, and this rule flags {Flags(bound)}; leave the target out to change the flagged declaration");
                    return null;
            }

            return target switch
            {
                NosfyGrammar.FixTargetKind.SiteType => "SiteType",
                NosfyGrammar.FixTargetKind.Site => "Site",
                null when references => "Site",
                _ => "Declaration",
            };
        }

        /// <summary>Stand-ins for placeholders while a template is checked as C#; each is an identifier, so the C# still parses.</summary>
        private const string NameStandIn = "__rules_name__";
        private const string TargetStandIn = "__rules_target__";
        private const string SiteStandIn = "__rules_site__";

        /// <summary>A template's checked text as the format the engine fills: {0} {name}, {1} {target}, {2} {site}.</summary>
        private static string ToFormat(string text) =>
            text.Replace("{", "{{").Replace("}", "}}")
                .Replace(NameStandIn, "{0}").Replace(TargetStandIn, "{1}").Replace(SiteStandIn, "{2}");

        private static string StandIn(string placeholder) => placeholder switch
        {
            "name" => NameStandIn,
            "target" => TargetStandIn,
            _ => SiteStandIn,
        };

        /// <summary>
        /// `substitute T` replaces the flagged reference with the template's C#: a call with its
        /// arguments, a member access with its receiver, or a name. Each `$todo` becomes a TODO
        /// marker comment. Placeholders such as `{name}` aren't built yet.
        /// </summary>
        /// <param name="span">The action's line, for errors about the action as a whole.</param>
        private BoundFixAction? BindSubstitute(Token template, TextSpan span, BoundEffect? effect)
        {
            switch (effect)
            {
                case BoundForbidAttribute or BoundForbidModifier:
                    Error(span, $"'substitute' replaces a flagged reference or renames a flagged declaration, and this rule flags {Flags(effect.Value)}");
                    return null;
                case BoundForbidConversion:
                    NotSupported(span, "'substitute' for a rule that flags conversions");
                    return null;
                case { } bound when bound.Value is not BoundForbidUse:
                    return BindRename(template, bound);
            }

            var code = new TemplateCode();
            if (!ExpandTemplate(template, template.Text, 0, code, nested: false, out _))
            {
                return null;
            }

            var (text, map) = code.Trimmed();
            if (text.Length == 0)
            {
                Error(template.Span, "A 'substitute' template is a C# expression once its $todo markers are written, and this one is empty");
                return null;
            }

            // Roslyn puts "Unexpected token" for text after the expression on the whole expression;
            // the C# compiler would point at the text after it.
            var expression = Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(text);
            var skipped = expression.GetTrailingTrivia().FirstOrDefault(t => Microsoft.CodeAnalysis.CSharpExtensions.IsKind(t, Microsoft.CodeAnalysis.CSharp.SyntaxKind.SkippedTokensTrivia));
            var errors = expression.GetDiagnostics().Select(d =>
                (d.Id, Message: d.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
                 Span: d.Id == "CS1073" && skipped.Span.Length > 0 ? skipped.Span : d.Location.SourceSpan,
                 d.Severity));
            if (ReportCSharpErrors(template, errors, 0, text.Length, map)
                || ReportGlobalInInterpolation(template, expression, 0, text.Length, map))
            {
                return null;
            }

            return effect == null ? (BoundFixAction?)null : new BoundSubstituteFix(ToFormat(text));
        }

        /// <summary>
        /// `substitute T` on a rule that flags declarations, by what they lack or by their names,
        /// renames the declaration across the solution: T is the new name, with {name} for the
        /// current one.
        /// </summary>
        private BoundFixAction? BindRename(Token template, BoundEffect effect)
        {
            var code = new TemplateCode();
            if (!ExpandTemplate(template, template.Text, 0, code, nested: false, out _))
            {
                return null;
            }

            var (text, _) = code.Trimmed();
            var problem = code.HasTodo
                ? "a name has no room for a $todo"
                : !Microsoft.CodeAnalysis.CSharp.SyntaxFacts.IsValidIdentifier(text.Replace(NameStandIn, "Name"))
                  || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(text) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
                    ? "this one isn't a C# name"
                    : null;
            if (problem != null)
            {
                Error(template.Span, $"'substitute' on a rule that flags {Flags(effect)} renames the declaration, so its template is the new name, as in \"{{name}}Async\"; {problem}");
                return null;
            }

            return new BoundRenameFix(ToFormat(text));
        }

        /// <summary>
        /// Reports each C# error from parsing a template's code under its own C# ID, at its place
        /// in the template. Returns whether there were any.
        /// </summary>
        /// <param name="before">How many characters the parsed text has ahead of the template's code, such as an opening bracket.</param>
        /// <param name="length">The template code's length; the parsed text may go on after it.</param>
        /// <param name="map">For each character of the template's code, its offset in the template's value.</param>
        private bool ReportCSharpErrors(
            Token template,
            IEnumerable<(string Id, string Message, TextSpan Span, Microsoft.CodeAnalysis.DiagnosticSeverity Severity)> diagnostics,
            int before,
            int length,
            int[] map)
        {
            var any = false;
            foreach (var error in diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error))
            {
                any = true;
                var descriptor = CSharpErrors.GetOrAdd(error.Id, id => new Microsoft.CodeAnalysis.DiagnosticDescriptor(
                    id, "C# error in a fix template", "{0}", "Nosfy.Compiler", Microsoft.CodeAnalysis.DiagnosticSeverity.Error, true));
                _diagnostics.Add(new NosfyDiagnostic(descriptor, TemplatePlace(template, error.Span, before, length, map), error.Message));
            }

            return any;
        }

        /// <summary>
        /// Reports each interpolation hole that starts with `global::`. C# reads the hole's first
        /// ':' as the start of its format, so `{global::System.DateTime.UtcNow}` is the name
        /// `global` with a format, and the fix would write code that doesn't compile. Returns
        /// whether there were any.
        /// </summary>
        private bool ReportGlobalInInterpolation(Token template, Microsoft.CodeAnalysis.SyntaxNode root, int before, int length, int[] map)
        {
            var any = false;
            foreach (var hole in root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InterpolationSyntax>())
            {
                if (hole.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.IdentifierNameSyntax { Identifier.Text: "global" }
                    && hole.FormatClause is { } format
                    && format.FormatStringToken.Text.StartsWith(":", System.StringComparison.Ordinal))
                {
                    any = true;
                    var span = TextSpan.FromBounds(hole.Expression.SpanStart, format.Span.End);
                    Error(TemplatePlace(template, span, before, length, map),
                        "In an interpolation hole, C# reads the first ':' of 'global::' as the start of a format; put the expression in parentheses, as in {{(global::System.DateTime.UtcNow)}}");
                }
            }

            return any;
        }

        /// <summary>
        /// The place in the rules file of a span in text parsed from a template's code; the whole
        /// template without the file's text.
        /// </summary>
        /// <param name="before">How many characters the parsed text has ahead of the template's code.</param>
        private TextSpan TemplatePlace(Token template, TextSpan span, int before, int length, int[] map)
        {
            var start = ValueOffset(span.Start - before, length, map);
            var end = Math.Max(start, ValueOffset(span.End - before, length, map));
            return FileOffset(template, start) is { } from && FileOffset(template, end) is { } to
                ? TextSpan.FromBounds(from, Math.Max(from, to))
                : template.Span;
        }

        /// <summary>
        /// The offset in a template's value of an offset in its code. An offset past the code's
        /// end is just after its last character; one before its start is its first.
        /// </summary>
        private static int ValueOffset(int offset, int length, int[] map)
        {
            if (length == 0)
            {
                return 0;
            }

            return offset <= 0 ? map[0] : offset >= length ? map[length - 1] + 1 : map[offset];
        }

        /// <summary>
        /// The offset in the rules file of an offset in a template token's value: a string's
        /// escapes take two characters, and a code block's lines keep their indentation. Null
        /// without the file's text.
        /// </summary>
        private int? FileOffset(Token template, int valueOffset)
        {
            if (_source == null)
            {
                return null;
            }

            if (template.Kind == TokenKind.CodeBlock)
            {
                var line = 0;
                var lineStart = 0;
                for (var i = 0; i < valueOffset && i < template.Text.Length; i++)
                {
                    if (template.Text[i] == '\n')
                    {
                        line++;
                        lineStart = i + 1;
                    }
                }

                return CodeBlocks.ToFile(_source, template.Span, new LinePosition(line, valueOffset - lineStart));
            }

            // A string: after its opening quote, one value character is one source character, or
            // two for an escape. The end of the value is the closing quote.
            var position = template.Span.Start + 1;
            for (var i = 0; i < valueOffset && position < template.Span.End; i++)
            {
                position += _source[position] == '\\' && position + 1 < template.Span.End ? 2 : 1;
            }

            return Math.Min(position, Math.Max(template.Span.Start, template.Span.End - 1));
        }

        /// <summary>A template's C# as it is written out, with each character's offset in the template's value.</summary>
        private sealed class TemplateCode
        {
            private readonly StringBuilder _text = new StringBuilder();
            private readonly List<int> _map = new List<int>();

            /// <summary>Whether the template writes a $todo.</summary>
            public bool HasTodo { get; set; }

            public void Append(char c, int at)
            {
                _text.Append(c);
                _map.Add(at);
            }

            /// <summary>Text the template doesn't spell out, such as a TODO marker comment, placed at <paramref name="at"/>.</summary>
            public void Append(string text, int at)
            {
                foreach (var c in text)
                {
                    Append(c, at);
                }
            }

            public void Append(TemplateCode code)
            {
                HasTodo |= code.HasTodo;
                var (text, map) = code.Trimmed();
                for (var i = 0; i < text.Length; i++)
                {
                    Append(text[i], map[i]);
                }
            }

            /// <summary>The code without the white space at either end, and its offsets.</summary>
            public (string Text, int[] Map) Trimmed()
            {
                var text = _text.ToString();
                var start = text.Length - text.TrimStart().Length;
                var length = text.Trim().Length;
                return (text.Substring(start, length), _map.Skip(start).Take(length).ToArray());
            }
        }

        /// <summary>The placeholders a template's C# may name: the flagged symbol's simple name.</summary>
        private static readonly string[] TemplatePlaceholders = { "name" };

        /// <summary>The placeholders a $todo's note may name: the message's.</summary>
        private static readonly string[] NotePlaceholders = { "name", "target", "site" };

        /// <summary>
        /// Writes template text as C#, from <paramref name="start"/>: `{{` and `}}` as braces, and
        /// each `$todo("note")` or `$todo("note", code)` as a comment `/* TODO(RuleId): note */`
        /// before the code. Any other `$` is C#. Parentheses nest; with <paramref name="nested"/>,
        /// an unmatched `)` ends the text, and <paramref name="end"/> is where.
        /// </summary>
        private bool ExpandTemplate(Token template, string text, int start, TemplateCode code, bool nested, out int end)
        {
            var depth = 0;
            for (var i = start; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    if (depth == 0 && nested)
                    {
                        end = i;
                        return true;
                    }

                    depth--;
                }
                else if (c == '{' || c == '}')
                {
                    if (!Brace(template, text, i, TemplatePlaceholders, "a fix template", out var next, out var placeholder))
                    {
                        end = i;
                        return false;
                    }

                    if (placeholder != null)
                    {
                        code.Append(StandIn(placeholder), i);
                    }
                    else
                    {
                        code.Append(c, i);
                    }

                    i = next;
                    continue;
                }
                else if (c == '$' && string.CompareOrdinal(text, i, "$todo(", 0, 6) == 0)
                {
                    if (!ExpandTodo(template, text, i + 6, code, out i))
                    {
                        end = i;
                        return false;
                    }

                    continue;
                }

                code.Append(c, i);
            }

            end = text.Length;
            if (nested)
            {
                Error(template.Span, "This template's $todo( has no closing ')'");
                return false;
            }

            return true;
        }

        /// <summary>
        /// A brace in template text at <paramref name="at"/>: `{{` or `}}` is a brace of its own,
        /// and `{name}` one of <paramref name="placeholders"/>, given in <paramref name="placeholder"/>.
        /// <paramref name="next"/> is the last character read. Anything else is an error.
        /// </summary>
        private bool Brace(Token template, string text, int at, string[] placeholders, string where, out int next, out string? placeholder)
        {
            var c = text[at];
            next = at + 1;
            placeholder = null;
            if (next < text.Length && text[next] == c)
            {
                return true;
            }

            var close = c == '{' ? text.IndexOf('}', at + 1) : -1;
            var name = close > at ? text.Substring(at + 1, close - at - 1) : "";
            if (name.Length > 0 && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_'))
            {
                if (placeholders.Contains(name))
                {
                    placeholder = name;
                    next = close;
                    return true;
                }

                var names = placeholders.Select(p => $"{{{p}}}").ToList();
                var known = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " or " + names[names.Count - 1];
                Error(TemplateSpan(template, at, close + 1), $"Unknown placeholder '{{{name}}}' in {where}; use {known}, and '{{{{' and '}}}}' for braces of their own");
                return false;
            }

            Error(TemplateSpan(template, at, at + 1), c == '{'
                ? $"A '{{' in {where} starts a placeholder; write '{{{{' for a brace of its own"
                : $"Write '}}}}' for a '}}' of its own in {where}");
            return false;
        }

        /// <summary>The place in the rules file of a span of a template token's value; the whole template without the file's text.</summary>
        private TextSpan TemplateSpan(Token template, int start, int end) =>
            FileOffset(template, start) is { } from && FileOffset(template, Math.Max(start, end)) is { } to
                ? TextSpan.FromBounds(from, Math.Max(from, to))
                : template.Span;

        /// <summary>`$todo("note")` or `$todo("note", code)`, from just after `$todo(`; <paramref name="end"/> is at its `)`.</summary>
        private bool ExpandTodo(Token template, string text, int start, TemplateCode code, out int end)
        {
            var dollar = start - 6;
            end = start;
            var i = start;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            var note = new StringBuilder();
            var closed = false;
            if (i < text.Length && text[i] == '"')
            {
                for (i++; i < text.Length; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        note.Append(text[++i]);
                    }
                    else if (text[i] == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }
                    else if (text[i] == '{' || text[i] == '}')
                    {
                        if (!Brace(template, text, i, NotePlaceholders, "a $todo's note", out var next, out var placeholder))
                        {
                            end = i;
                            return false;
                        }

                        note.Append(placeholder != null ? StandIn(placeholder) : text[i].ToString());
                        i = next;
                    }
                    else
                    {
                        note.Append(text[i]);
                    }
                }
            }

            if (!closed || note.ToString().Trim().Length == 0 || note.ToString().Contains("*/") || note.ToString().Contains("\n"))
            {
                Error(template.Span, "A $todo starts with its note in quotes, on one line and without '*/', as in $todo(\"Translate the settings\")");
                return false;
            }

            code.Append($"/* TODO({_ruleId}): {note.ToString().Trim()} */", dollar);
            code.HasTodo = true;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i < text.Length && text[i] == ',')
            {
                code.Append(' ', i);
                var inner = new TemplateCode();
                if (!ExpandTemplate(template, text, i + 1, inner, nested: true, out end))
                {
                    return false;
                }

                code.Append(inner);
                return true;
            }

            if (i < text.Length && text[i] == ')')
            {
                end = i;
                return true;
            }

            Error(template.Span, "A $todo's note is followed by ')' or by ', ' and the code to start from");
            return false;
        }

        /// <summary>`custom Name` as a fix action binds to a static method on the analyzer's partial class.</summary>
        private BoundFixAction? BindCustomFix(Token method)
        {
            var name = method.Text;
            var signature = $"static Task<Document> {name}(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)";
            if (_customs == null)
            {
                return new BoundCustomFix(name);
            }

            var overloads = _customs.Find(_analyzerType, name);
            if (overloads.IsEmpty)
            {
                Error(method.Span, $"'custom {name}' calls a static method {name} on the partial class {_analyzerType}, and it has none; add '{signature}'");
                return null;
            }

            if (!overloads.Any(o => o.Form == CustomForm.Fix))
            {
                Error(method.Span, $"A fix's 'custom {name}' can't call {overloads[0].Signature}; it calls '{signature}'");
                return null;
            }

            return new BoundCustomFix(name);
        }

        /// <summary>
        /// Splits an effect's top-level conditions into the occurrence's and the `in` or `to`
        /// after them, which the parser puts last. An `attribute T` or `modifier M` among the
        /// occurrence's conditions makes the occurrence that attribute or keyword, and name tests
        /// make it the declaration's name; the other conditions then test the declaration it is
        /// on. A `require` takes one of these, and reports the declarations that lack it.
        /// </summary>
        /// <param name="verbToken">forbid, require or restrict.</param>
        /// <param name="lines">The lines of the effect's conditions, joined by AND.</param>
        private BoundEffect? BindEffect(Token verbToken, IReadOnlyList<NosfyGrammar.BlockLine> lines)
        {
            var verb = verbToken.Text;
            var restrict = verb == "restrict";
            var require = verb == "require";
            var context = restrict ? Context.Restrict : Context.Effect;
            var segments = Segments(lines);

            // The conditions before the first `in` or `to` describe the occurrence; that keyword takes the rest.
            var locateAt = segments.FindIndex(s => s is NosfyGrammar.LocateSyntax);
            var locate = locateAt >= 0 && segments[locateAt] is NosfyGrammar.LocateSyntax firstLocate ? firstLocate : null;
            var occurrence = locateAt >= 0 ? segments.GetRange(0, locateAt) : segments;

            // The first attribute, modifier, name test or file decides what the occurrence is.
            // Name tests side by side make up one name.
            var attachedIndexes = Enumerable.Range(0, occurrence.Count)
                .Where(i => Attached(occurrence[i]) != null)
                .ToList();
            var first = attachedIndexes.Count > 0 ? Attached(occurrence[attachedIndexes[0]]) : null;
            var attribute = first as NosfyGrammar.AttributePrimarySyntax;
            var modifier = first as NosfyGrammar.ModifierPrimarySyntax;
            var file = first as NosfyGrammar.FilePrimarySyntax;
            var nameIndexes = first is NosfyGrammar.NameTestSyntax ? attachedIndexes.Where(i => Attached(occurrence[i]) is NosfyGrammar.NameTestSyntax).ToList() : new List<int>();
            var nameTests = nameIndexes.Select(i => (NosfyGrammar.NameTestSyntax)Attached(occurrence[i])!).ToList();
            var keyword = modifier == null ? null : ModifierText(modifier.Node);
            var attached = attribute != null ? $"attribute {attribute.TypeRef}"
                : modifier != null ? $"modifier {keyword}"
                : nameTests.Count > 0 ? string.Join(" ", nameTests.Select(Describe))
                : file != null ? $"file \"{file.String?.Text}\""
                : null;
            TextSpan attachedSpan = attribute != null ? attribute.Node.Span
                : modifier != null ? modifier.Node.Span
                : file != null ? file.Node.Span
                : nameTests.Count > 0 ? TextSpan.FromBounds(nameTests[0].Node.Span.Start, nameTests[nameTests.Count - 1].Node.Span.End)
                : default;
            foreach (var extra in attachedIndexes.Skip(1).Except(nameIndexes))
            {
                Error(SpanOf(occurrence[extra]), $"An occurrence is one attribute, modifier, name or file, and this effect's is '{attached}'");
            }

            // `X as Y` makes the occurrence a conversion: X tests the type converted from, Y the type
            // converted to, and the other conditions test the converted-from type where it is.
            var conversions = occurrence.Select(s => s is ConversionSegment c ? c : null).OfType<ConversionSegment>().ToList();
            var conversion = conversions.FirstOrDefault();
            foreach (var extra in conversions.Skip(1))
            {
                Error(Keyword(extra.Conversion.Node).Span, "An occurrence is one conversion, and this effect already has an 'as'; put this check in a rule of its own");
            }

            if (conversion != null && attached != null)
            {
                Error(Keyword(conversion.Conversion.Node).Span, $"An occurrence is one attribute, modifier, name, file or conversion, and this effect's is '{attached}'");
            }

            var occurrenceIndexes = attribute != null || modifier != null || file != null ? new List<int> { attachedIndexes[0] } : nameIndexes;
            var conditions = occurrence.Where((s, i) => !occurrenceIndexes.Contains(i) && s is not ConversionSegment).ToList();
            _attachedOccurrence = attribute != null ? "an attribute" : modifier != null ? "a modifier" : nameTests.Count > 0 ? "a name" : file != null ? "a file" : null;
            _conversionOccurrence = conversion != null;
            var bound = BindOperands(conditions, context);
            _attachedOccurrence = null;
            _conversionOccurrence = false;
            var attributeType = attribute?.TypeRef is { } attributeName ? BindAttributeType(attributeName) : null;
            var shape = nameTests.Count > 0 ? BindNameShape(nameTests) : null;
            var glob = file != null ? BindFileGlob(file) : null;
            var (source, converted) = conversion != null ? BindConversionParts(conversion) : (null, null);
            var ok = bound != null && (attribute == null || attributeType != null) && (nameTests.Count == 0 || shape != null) && (file == null || glob != null)
                && (conversion == null || (source != null && converted != null && conversions.Count == 1 && attached == null));

            if (require && conversion != null)
            {
                Error(Keyword(conversion.Conversion.Node).Span, "'as' makes the occurrence a conversion, which 'forbid' and 'restrict' report; a 'require' needs what each declaration must have, such as 'modifier sealed'");
                ok = false;
            }
            else if (require && attached == null)
            {
                Error(verbToken.Span, "A 'require' needs what each declaration must have, such as 'modifier sealed', 'attribute Serializable', 'suffix \"Async\"' or 'file \"{name}.cs\"'");
                ok = false;
            }

            if (require && glob != null && glob.IndexOfAny(new[] { '*', '?' }) >= 0)
            {
                Error(file!.String!.Span, "A 'require file' with a wildcard can't say which file name would satisfy it; give the whole name, as in 'file \"{name}.cs\"'");
                ok = false;
            }

            if (require && nameTests.FirstOrDefault(t => NameKeyword(t).Text == "word") is { } word)
            {
                Error(NameKeyword(word).Span, "A 'require' with 'word' can't say which name would satisfy it; require a 'prefix' or 'suffix', or use 'word' in a 'forbid'");
                ok = false;
            }

            if (require && attached != null && conditions.Count == 0 && locate == null)
            {
                Error(verbToken.Span, $"A 'require' needs a condition that says which declarations must have '{attached}', such as a kind, a selector or 'in', as in 'class' on the line after 'require modifier sealed'");
                ok = false;
            }

            if (require && keyword == "const")
            {
                Error(attachedSpan, "A const needs a constant value, so adding the keyword can't meet 'require modifier const'; use 'forbid' for the declarations that must not be const");
                ok = false;
            }

            BoundPredicate? where = null;
            BoundPredicate? allowed = null;
            if (restrict)
            {
                if (locate == null)
                {
                    Error(verbToken.Span, "A 'restrict' needs 'to' and where the occurrence is allowed, as in 'restrict Infrastructure to Contoso.**.Composition'");
                    ok = false;
                }
                else if (Keyword(locate.Node) is { Text: not "to" } locateKeyword)
                {
                    Error(locateKeyword.Span, $"A 'restrict' says where the occurrence is allowed with 'to'; '{locateKeyword.Text}' can't come before it");
                    ok = false;
                }
                else
                {
                    // Like `in`'s operand, `to`'s tests declarations, each on its own.
                    allowed = BindConditions(segments, locateAt + 1, Context.Symbol);
                    ok &= allowed != null;
                }

                if (conditions.Count == 0 && attached == null && conversion == null)
                {
                    Error(verbToken.Span, "A 'restrict' needs an occurrence before 'to', such as a name or a selector");
                    ok = false;
                }
            }
            else if (locate != null)
            {
                where = BindLocate(locate, segments, locateAt + 1, context);
                ok &= where != null;
            }

            if (!ok)
            {
                return null;
            }

            var tested = All(bound!.Value.Select(b => (BoundPredicate?)b).ToArray());
            if (conversion != null)
            {
                // A conversion gets no allowance for matching its own conditions: those test a type,
                // and `to` tests the declarations around the conversion.
                var others = bound!.Value.Select(b => (BoundPredicate?)b);
                BoundPredicate? place = restrict ? new BoundNotPredicate(new BoundInPredicate(allowed!.Value)) : where;
                var occurring = All(new[] { source }.Concat(others).Append(place).ToArray());
                return new BoundForbidConversion(source!.Value, converted!.Value, occurring);
            }

            if (attached != null)
            {
                // An attached occurrence gets no allowance for matching its own conditions: the
                // declaration carrying it always does.
                var declaration = restrict
                    ? All(tested, new BoundNotPredicate(new BoundInPredicate(allowed!.Value)))
                    : All(tested, where);
                if (keyword != null || glob != null)
                {
                    _kindChecks.Add((declaration, keyword, attachedSpan));
                }

                if (shape != null)
                {
                    return require ? new BoundRequireName(shape, declaration) : new BoundForbidName(shape, declaration);
                }

                if (glob != null)
                {
                    return require ? new BoundRequireFile(glob, declaration) : new BoundForbidFile(glob, declaration);
                }

                return (require, keyword) switch
                {
                    (true, null) => new BoundRequireAttribute(attributeType!, declaration),
                    (true, _) => new BoundRequireModifier(keyword, declaration),
                    (false, null) => new BoundForbidAttribute(attributeType!, declaration),
                    (false, _) => new BoundForbidModifier(keyword, declaration),
                };
            }

            // A reference is allowed where `to` holds, and where its own conditions hold around
            // it, so infrastructure may use infrastructure.
            var target = restrict
                ? All(tested, new BoundNotPredicate(new BoundInPredicate(new BoundOrPredicate(ImmutableArray.Create(allowed!.Value, tested)))))
                : All(tested, where);
            _useTargets.Add(target);
            return new BoundForbidUse(target);
        }

        /// <summary>
        /// Reports a modifier occurrence whose declarations can't spell the keyword, as far as
        /// their kinds tell: `require modifier sealed` on namespaces could never report.
        /// </summary>
        /// <param name="keyword">The modifier; null for a `file` occurrence, which only types carry.</param>
        private void CheckCanCarry(BoundPredicate declaration, string? keyword, TextSpan span)
        {
            var kinds = DeclarationKindsOf.Of(declaration, name => _boundSelectors.TryGetValue(name, out var s) ? s.Condition : null);
            if (keyword == null)
            {
                if ((kinds & DeclarationKinds.Type) == 0)
                {
                    Error(span, $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, and 'file' checks the documents that top-level types are declared in, so it would never report");
                }

                return;
            }

            var spelling = DeclarationKindsOf.Spelling(keyword);
            if ((kinds & spelling) == 0)
            {
                Error(span, $"This rule's declarations are {DeclarationKindsOf.Describe(kinds)}, which can't be '{keyword}', so it would never report; 'modifier {keyword}' goes on {DeclarationKindsOf.Describe(spelling)}");
            }
        }

        /// <summary>
        /// Warns of each `custom` that the target of a reference occurrence calls with nothing
        /// beside it naming a type or member. The analyzer can't tell which names such a target
        /// matches, so it binds every name in the code and calls the method on each reference.
        /// A `custom` reached through a selector is reported at the selector's reference.
        /// </summary>
        private void CheckCustomsAreNamed(BoundPredicate target)
        {
            foreach (var (custom, through) in UnnamedCustoms(target, null, new HashSet<string>()))
            {
                var place = through == null ? $"'custom {custom.Method}'" : $"'custom {custom.Method}' in selector {through.Name}";
                Warning(
                    NosfyDiagnostics.UnconstrainedCustom,
                    through?.Span ?? custom.Span,
                    $"{place} runs on every reference in the project. Refine the selection to reduce calls to the custom method.");
            }
        }

        /// <summary>The `custom` tests in <paramref name="condition"/> that no name narrows, each with the outermost selector it is reached through.</summary>
        private IEnumerable<(BoundCustomPredicate Custom, BoundSelectorPredicate? Through)> UnnamedCustoms(BoundPredicate condition, BoundSelectorPredicate? through, HashSet<string> seen) => condition switch
        {
            BoundCustomPredicate custom => new[] { (custom, through) },

            // The operands of an AND are tested in order, but any one that names its symbols
            // lets the analyzer skip every other name.
            BoundAndPredicate and => and.Operands.Any(o => Names(o, new HashSet<string>()))
                ? Enumerable.Empty<(BoundCustomPredicate, BoundSelectorPredicate?)>()
                : and.Operands.SelectMany(o => UnnamedCustoms(o, through, seen)).ToList(),
            BoundOrPredicate or => or.Operands.SelectMany(o => UnnamedCustoms(o, through, seen)).ToList(),
            BoundNotPredicate not => UnnamedCustoms(not.Operand, through, seen),
            BoundInPredicate @in => UnnamedCustoms(@in.Operand, through, seen),
            BoundRelationPredicate relation => UnnamedCustoms(relation.Operand, through, seen),
            BoundViaPredicate via => UnnamedCustoms(via.Method, through, seen),
            BoundSelectorPredicate selector => seen.Add(selector.Name) && _boundSelectors.TryGetValue(selector.Name, out var bound) && bound.Condition is { } selected
                ? UnnamedCustoms(selected, through ?? selector, seen)
                : Enumerable.Empty<(BoundCustomPredicate, BoundSelectorPredicate?)>(),
            _ => Enumerable.Empty<(BoundCustomPredicate, BoundSelectorPredicate?)>(),
        };

        /// <summary>
        /// Whether <paramref name="condition"/> matches only symbols it names: a type or member, a
        /// pattern with a name in it, all of the operands of an `or`, or any operand of an AND.
        /// </summary>
        private bool Names(BoundPredicate condition, HashSet<string> seen) => condition switch
        {
            BoundSymbolPredicate => true,
            BoundGlobPredicate glob => glob.Parts.Any(p => p != "*" && p != "**"),
            BoundAndPredicate and => and.Operands.Any(o => Names(o, seen)),
            BoundOrPredicate or => or.Operands.All(o => Names(o, seen)),
            BoundSelectorPredicate selector => seen.Add(selector.Name) && _boundSelectors.TryGetValue(selector.Name, out var bound) && bound.Condition is { } selected && Names(selected, seen),
            _ => false,
        };

        /// <summary>The conditions that are there, joined by AND: `any` for none, the condition itself for one.</summary>
        private static BoundPredicate All(params BoundPredicate?[] conditions)
        {
            var present = conditions
                .Where(c => c.HasValue)
                .SelectMany(c => c!.Value is BoundAndPredicate and ? and.Operands : ImmutableArray.Create(c.Value))
                .ToImmutableArray();
            return present.Length switch
            {
                0 => new BoundKeywordPredicate("any"),
                1 => present[0],
                _ => new BoundAndPredicate(present),
            };
        }

        /// <summary>Where a condition is, which decides what `in`, `at` and `to` may do there.</summary>
        private enum Context
        {
            /// <summary>An effect's conditions: they test an occurrence, and `in` tests where it is.</summary>
            Effect,

            /// <summary>A `restrict`'s conditions, where `to` belongs.</summary>
            Restrict,

            /// <summary>A selector, or the operand of a relation: a symbol on its own, where `at` and `to` mean nothing.</summary>
            Symbol,
        }

        // ------------------------------------------------------------ conditions

        /// <summary>
        /// One of a body's conditions in order: a factor, an `or` of terms, an `in` or `to`
        /// keyword, or a line that didn't parse. Juxtaposed factors join the lines' AND, so
        /// `type X` then `to Y` is all(type, X, to(Y)).
        /// </summary>
        private union Segment(NosfyGrammar.FactorSyntax, NosfyGrammar.OrExprSyntax, NosfyGrammar.LocateSyntax, ConversionSegment, Unread);

        /// <summary>
        /// `X as Y`: a line's conditions before `as`, which test the type converted from, and the
        /// conversion. Only an effect's own lines may hold one: it makes the occurrence a conversion.
        /// </summary>
        private sealed record ConversionSegment(NosfyGrammar.OrExprSyntax? Source, NosfyGrammar.ConversionSyntax Conversion)
        {
            public TextSpan Span => TextSpan.FromBounds(Source?.Node.Span.Start ?? Conversion.Node.Span.Start, Conversion.Node.Span.End);
        }

        /// <summary>
        /// A line the parser couldn't read or read out of place, or conditions it found none of.
        /// The parser reported why; a condition holding one can't be bound, and says nothing more.
        /// </summary>
        private sealed record Unread
        {
            public static readonly Unread Line = new Unread();
        }

        private static List<Segment> Segments(IReadOnlyList<NosfyGrammar.BlockLine> lines)
        {
            var segments = new List<Segment>();
            foreach (var line in lines)
            {
                switch (line.Value)
                {
                    case NosfyGrammar.LineSyntax read:
                        AddLine(read, segments);
                        break;
                    case NosfyGrammar.ErrorSyntax or NosfyGrammar.MisplacedSyntax:
                        segments.Add(Unread.Line);
                        break;
                }
            }

            if (segments.Count == 0)
            {
                segments.Add(Unread.Line);
            }

            return segments;
        }

        private static List<Segment> Segments(NosfyGrammar.LineSyntax line)
        {
            var segments = new List<Segment>();
            AddLine(line, segments);
            return segments;
        }

        // Line ::= OrExpr Conversion? Locate? | Locate, and Locate ::= 'in' OrExpr Locate? | 'to' OrExpr Locate?
        private static void AddLine(NosfyGrammar.LineSyntax line, List<Segment> segments)
        {
            if (line.Conversion is { } conversion)
            {
                segments.Add(new ConversionSegment(line.OrExpr, conversion));
            }
            else
            {
                AddOr(line.OrExpr, segments);
            }

            for (var locate = line.Locate; locate != null; locate = locate.Locate)
            {
                segments.Add(locate);
                AddOr(locate.OrExpr, segments);
            }
        }

        // OrExpr ::= Term ( 'or' Term )*, and Term ::= Factor+
        private static void AddOr(NosfyGrammar.OrExprSyntax? or, List<Segment> segments)
        {
            if (or == null)
            {
                return;
            }

            if (or.Terms.Count != 1)
            {
                segments.Add(or);
                return;
            }

            foreach (var factor in Factors(or.Terms[0]))
            {
                segments.Add(factor);
            }
        }

        /// <summary>
        /// A term's factors, without the dropped word `at`: the grammar reads it as a name, and
        /// <see cref="ReportDroppedAt"/> reports it. A term that is only `at` keeps it, as a name.
        /// </summary>
        private static IReadOnlyList<NosfyGrammar.FactorSyntax> Factors(NosfyGrammar.TermSyntax term)
        {
            var factors = term.Factors;
            return factors.Count > 1 ? factors.Where(f => DroppedAt(f.Node) == null).ToList() : factors;
        }

        /// <summary>
        /// Reports each dropped <c>at</c> in a rule's or case's effects, as their lines stand in
        /// the block. A line out of order or that didn't parse is read by its first token.
        /// </summary>
        private void ReportDroppedAtIn(Node block)
        {
            var brokenMessage = block.Kind == Kind.RuleCase ? BrokenMessage(block) : null;
            foreach (var line in BlockLines(block))
            {
                var (inner, _) = Unwrap(line);
                if (line == brokenMessage || FirstLeaf(line)?.Token is not { } first
                    || !(IsSetting(first) || (block.Kind == Kind.Rule && first.IsKeyword("case")) || StartsBodyLine(first)))
                {
                    continue;
                }

                switch (inner.Kind)
                {
                    case Kind.RuleCase:
                        ReportDroppedAtIn(inner);
                        break;

                    // Effect ::= ( 'forbid' | 'require' | 'restrict' ) Body, and Body ::= Line Block? | Block
                    case Kind.Effect when inner.Nodes(Kind.Body).FirstOrDefault() is { } body:
                        var block2 = body.Nodes(Kind.Block).FirstOrDefault();
                        var broken = body.Children.OfType<Node>().Any(c => c.Kind == Kind.Error && (block2 == null || c.Span.Start < block2.Span.Start));
                        if (body.Nodes(Kind.Line).FirstOrDefault() is { } first2 && !broken && first2.ErrorAtEnd() == null)
                        {
                            ReportDroppedAt(first2);
                        }

                        foreach (var child in block2?.Children.OfType<Node>() ?? Enumerable.Empty<Node>())
                        {
                            ReportDroppedAt(child);
                        }

                        break;
                }
            }
        }

        /// <summary>
        /// Reports each `at` in a line of conditions, in its terms and in the lines nested in it.
        /// `at` was dropped from the language; the grammar reads it as a name, and the Binder
        /// leaves it out of a term with other factors. A term's `at` is reported once the term
        /// parses; a nested line that didn't parse is its own error.
        /// </summary>
        private void ReportDroppedAt(Node node)
        {
            if (node.Kind is Kind.Error or Kind.Misplaced || (node.Kind == Kind.Line && node.ErrorAtEnd() != null))
            {
                return;
            }

            if (node.Kind == Kind.Term)
            {
                var factors = node.Nodes(Kind.Factor).ToList();
                foreach (var factor in factors)
                {
                    if (factors.Count > 1 && DroppedAt(factor) is { } at && !Failed(node))
                    {
                        SyntaxError(at.Span, "Leave out 'at': an effect's conditions on an attribute, modifier, name or file already test the declaration it's on");
                    }
                }
            }

            foreach (var child in node.Children.OfType<Node>())
            {
                ReportDroppedAt(child);
            }
        }

        /// <summary>The token of a factor that is the dropped word `at`, read as a name.</summary>
        private static Token? DroppedAt(Node factor) =>
            factor.Children.Count == 1 && factor.Children[0] is Node { Kind: Kind.Primary } primary
                && primary.Children.Count == 1 && primary.Children[0] is NosfyGrammar.Leaf { Terminal: "Identifier", Token.Text: "at" } leaf
                ? leaf.Token
                : null;

        /// <summary>Where a segment is, for errors.</summary>
        private static TextSpan SpanOf(Segment segment) => segment switch
        {
            NosfyGrammar.FactorSyntax factor => factor.Node.Span,
            NosfyGrammar.OrExprSyntax or => or.Node.Span,
            NosfyGrammar.LocateSyntax locate => locate.Node.Span,
            ConversionSegment conversion => conversion.Span,
            Unread => default,
        };

        /// <summary>
        /// What a condition of the occurrence attaches it to: `attribute T`, `modifier M`, a name
        /// test or `file "G"`, not inside `not` or parentheses. Null for any other condition.
        /// </summary>
        private static object? Attached(Segment segment) =>
            segment is NosfyGrammar.FactorSyntax factor && factor.Choice?.Value is NosfyGrammar.PrimarySyntax primary
                ? primary.Choice?.Value switch
                {
                    NosfyGrammar.AttributePrimarySyntax attribute => attribute,
                    NosfyGrammar.ModifierPrimarySyntax modifier => modifier,
                    NosfyGrammar.NameTestSyntax test => test,
                    NosfyGrammar.FilePrimarySyntax file => file,
                    _ => null,
                }
                : null;

        /// <summary>
        /// Lowers the conditions from <paramref name="from"/> on, joined by AND. An `in` or `to`
        /// takes every condition after it as its operand.
        /// </summary>
        private BoundPredicate? BindConditions(List<Segment> segments, int from, Context context)
        {
            var at = segments.FindIndex(from, s => s is NosfyGrammar.LocateSyntax);
            var operands = segments.GetRange(from, (at >= 0 ? at : segments.Count) - from);
            var bound = BindOperands(operands, context);
            var located = at >= 0 && segments[at] is NosfyGrammar.LocateSyntax locate ? BindLocate(locate, segments, at + 1, context) : null;
            if (bound is not { } all || (at >= 0 && located == null))
            {
                return null;
            }

            var predicates = at >= 0 ? all.Add(located!.Value) : all;
            return predicates.Length == 1 ? predicates[0] : new BoundAndPredicate(predicates);
        }

        private BoundPredicate? BindSegment(Segment segment, Context context) => segment switch
        {
            NosfyGrammar.FactorSyntax factor => BindFactor(factor, context),
            NosfyGrammar.OrExprSyntax or => BindOr(or, context),

            // A locate keyword is bound with the conditions after it, in BindConditions.
            NosfyGrammar.LocateSyntax => null,

            // An effect binds its own conversion, in BindEffect; anywhere else it is misplaced.
            ConversionSegment conversion => MisplacedConversion(conversion, context),

            // The parser reported why the line is broken; nothing more to say about it.
            Unread => null,
        };

        /// <summary>Reports an `as` that isn't on one of an effect's own lines, and what is wrong inside it.</summary>
        private BoundPredicate? MisplacedConversion(ConversionSegment conversion, Context context)
        {
            var keyword = Keyword(conversion.Conversion.Node);
            Error(keyword.Span, context == Context.Symbol
                ? "'as' makes an effect's occurrence a conversion, so it can't be used here: selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own"
                : "'as' makes the effect's occurrence a conversion, so it goes on one of the effect's own lines, outside parentheses, 'either' and 'neither'");
            BindConversionParts(conversion);
            return null;
        }

        /// <summary>The conditions on the two sides of `as`, each testing a type on its own.</summary>
        private (BoundPredicate? Source, BoundPredicate? Target) BindConversionParts(ConversionSegment conversion) =>
            (conversion.Source is { } source ? BindOr(source, Context.Symbol) : null,
             conversion.Conversion.Factor is { } target ? BindFactor(target, Context.Symbol) : null);

        // OrExpr ::= Term ( 'or' Term )*
        private BoundPredicate? BindOr(NosfyGrammar.OrExprSyntax or, Context context)
        {
            if (or.Terms.Count == 1)
            {
                return BindTerm(or.Terms[0], context);
            }

            return BindJoined(or.Terms, t => Factors(t) is { Count: 1 } one ? NameTestOf(one[0]) : null, t => BindTerm(t, context)) is { } operands
                ? (BoundPredicate?)new BoundOrPredicate(operands)
                : null;
        }

        // Term ::= Factor+
        private BoundPredicate? BindTerm(NosfyGrammar.TermSyntax term, Context context)
        {
            var factors = Factors(term);
            if (factors.Count == 1)
            {
                return BindFactor(factors[0], context);
            }

            return BindJoined(factors, f => NameTestOf(f), f => BindFactor(f, context)) is { } operands ? (BoundPredicate?)new BoundAndPredicate(operands) : null;
        }

        // Factor ::= 'not' Factor | Primary
        private BoundPredicate? BindFactor(NosfyGrammar.FactorSyntax factor, Context context) => factor.Choice switch
        {
            NosfyGrammar.NotFactorSyntax not => not.Factor is { } operand && BindFactor(operand, context) is { } bound ? new BoundNotPredicate(bound) : null,
            NosfyGrammar.PrimarySyntax primary => BindPrimary(primary, context),
            null => null,
        };

        /// <summary>Lowers the conditions the engine can test.</summary>
        private BoundPredicate? BindPrimary(NosfyGrammar.PrimarySyntax primary, Context context)
        {
            TextSpan span = primary.Node.Span;
            return primary.Choice switch
            {
                NosfyGrammar.ParenthesizedPrimarySyntax parenthesized => parenthesized.Line is { } line ? BindConditions(Segments(line), 0, context) : null,
                NosfyGrammar.IdentifierToken name => BindSelectorReference(name),
                NosfyGrammar.PatternSyntax { HasWildcards: true } pattern => BindGlob(pattern),
                NosfyGrammar.PatternSyntax pattern => BindSymbol(pattern.PatternParts.Select(p => p.Choice?.Value).OfType<NosfyGrammar.NamePartSyntax>().ToList(), pattern.Node.Span),

                // A symbol kind or a bare modifier.
                NosfyGrammar.SymbolKind => new BoundKeywordPredicate(primary.Node.Words()),
                NosfyGrammar.Modifier => new BoundKeywordPredicate(primary.Node.Words()),
                NosfyGrammar.NestedPrimarySyntax => new BoundKeywordPredicate("nested"),
                NosfyGrammar.AnyPrimarySyntax => new BoundKeywordPredicate("any"),
                NosfyGrammar.IsPrimarySyntax @is => @is.SymbolRef?.TypeRef is { } symbol ? BindIs(symbol) : null,
                NosfyGrammar.DerivesPrimarySyntax derives => BindRelation(BoundRelation.Derives, derives.Factor),
                NosfyGrammar.ImplementsPrimarySyntax implements => BindRelation(BoundRelation.Implements, implements.Factor),
                NosfyGrammar.ReturnsPrimarySyntax returns => BindRelation(BoundRelation.Returns, returns.Factor),
                NosfyGrammar.ParametersPrimarySyntax parameters => BindParameters(parameters),
                NosfyGrammar.AssemblyPrimarySyntax => Unsupported<BoundPredicate>(span, "'assembly'"),
                NosfyGrammar.AttributePrimarySyntax attribute => attribute.TypeRef is { } type && BindAttributeType(type) is { } bound ? new BoundAttributePredicate(bound) : (BoundPredicate?)null,
                NosfyGrammar.ModifierPrimarySyntax modifier => ModifierText(modifier.Node) is { } keyword ? new BoundModifierPredicate(keyword) : null,
                NosfyGrammar.NameTestSyntax test => BindNameShape(new[] { test }) is { } shape ? new BoundNamePredicate(shape) : null,
                NosfyGrammar.FilePrimarySyntax file => BindFileGlob(file) is { } glob ? new BoundFilePredicate(glob) : null,
                NosfyGrammar.EitherPrimarySyntax either => either.Block is { } block && BindBlock(block, context) is { } operands ? new BoundOrPredicate(operands) : null,
                NosfyGrammar.NeitherPrimarySyntax neither => neither.Block is { } block && BindBlock(block, context) is { } operands
                    ? new BoundNotPredicate(new BoundOrPredicate(operands))
                    : null,
                NosfyGrammar.CustomPrimarySyntax custom => custom.Identifier is { } method ? BindCustom(method, context) : null,
                NosfyGrammar.ExpressionPrimarySyntax => BindExpression(span, context),
                NosfyGrammar.ViaPrimarySyntax via => BindVia(via, span, context),
                null => null,
            };
        }

        /// <summary>The lines of an `either` or `neither` block: one operand each.</summary>
        private ImmutableArray<BoundPredicate>? BindBlock(NosfyGrammar.BlockSyntax block, Context context)
        {
            // A line the parser couldn't read, or read out of place, is reported already.
            var lines = block.Node.Children.OfType<NosfyGrammar.Node>()
                .Select(child => NosfyGrammar.LineSyntax.From(child) is { } line && line.Node.ErrorAtEnd() == null ? Segments(line) : null)
                .ToList();
            return BindJoined(
                lines,
                segments => segments is { Count: 1 } one ? NameTestOf(one[0]) : null,
                segments => segments == null ? null : BindConditions(segments, 0, context));
        }

        /// <summary>The keyword a node starts with.</summary>
        private static Token Keyword(NosfyGrammar.Node node) => ((NosfyGrammar.Leaf)node.Children[0]).Token;

        /// <summary>The modifier keyword in a node that holds a Modifier, as written; null when the parser found none.</summary>
        private static string? ModifierText(NosfyGrammar.Node node) =>
            node.First(NosfyGrammar.Kind.Modifier) is { } modifier ? modifier.Words() : null;

        /// <summary>
        /// `in` tests the declarations around a symbol or reference. A `restrict`'s top-level `to`
        /// is bound with its effect, so any `to` here is misplaced.
        /// </summary>
        /// <param name="from">Where the locate's operand starts: every condition after the keyword.</param>
        private BoundPredicate? BindLocate(NosfyGrammar.LocateSyntax locate, List<Segment> segments, int from, Context context)
        {
            var keyword = Keyword(locate.Node);
            if (keyword.Text == "in")
            {
                // The operand tests declarations, each on its own.
                return BindConditions(segments, from, Context.Symbol) is { } operand ? (BoundPredicate?)new BoundInPredicate(operand) : null;
            }

            if (context == Context.Symbol)
            {
                Error(keyword.Span, $"'{keyword.Text}' can't be used here: selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; use 'in' for the declarations around it");
            }
            else
            {
                Error(keyword.Span, context == Context.Restrict
                    ? "'to' goes at the top level of a 'restrict', after the occurrence, as in 'restrict Infrastructure to Contoso.**.Composition'"
                    : "'to' belongs to 'restrict'; use 'in' to say where an occurrence is");
            }

            // Bind the operand only to report what is wrong inside it.
            BindConditions(segments, from, Context.Symbol);
            return null;
        }

        /// <summary>
        /// `custom Name` binds to a static method on the generated analyzer's partial class, by its
        /// signature. A method that takes a Reference tests a reference, so it can only be one of a
        /// reference occurrence's conditions.
        /// </summary>
        private BoundPredicate? BindCustom(NosfyGrammar.IdentifierToken method, Context context)
        {
            var name = method.Text;
            if (_customs == null)
            {
                return new BoundCustomPredicate(name, CustomForm.Symbol, method.Span);
            }

            var overloads = _customs.Find(_analyzerType, name);
            if (overloads.IsEmpty)
            {
                Error(method.Span, $"'custom {name}' calls a static method {name} on the partial class {_analyzerType}, and it has none; add one such as 'static bool {name}(ISymbol symbol)'");
                return null;
            }

            var usable = overloads.Where(o => o.Form is { } f && f != CustomForm.Fix).ToList();
            if (usable.Count == 0)
            {
                Error(method.Span, $"'custom {name}' can't call {overloads[0].Signature}; it calls 'static bool {name}(ISymbol symbol)' or 'static bool {name}(Reference reference)', or a 'static Func<ISymbol, bool> {name}(Compilation compilation)' or 'static Func<Reference, bool> {name}(Compilation compilation)' that returns the test");
                return null;
            }

            if (usable.Count > 1)
            {
                Error(method.Span, $"'custom {name}' could call more than one overload of {name} ({string.Join(", ", usable.Select(u => u.Signature))}); keep one");
                return null;
            }

            var form = usable[0].Form!.Value;
            if (form is CustomForm.Reference or CustomForm.ReferenceSetup)
            {
                if (context == Context.Symbol)
                {
                    Error(method.Span, $"'custom {name}' takes a Reference, but selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; take an ISymbol instead");
                    return null;
                }

                if (_attachedOccurrence is { } attached)
                {
                    Error(method.Span, $"'custom {name}' takes a Reference, but this effect's occurrence is {attached}, and its conditions test the declaration carrying it; take an ISymbol instead");
                    return null;
                }
            }

            return new BoundCustomPredicate(name, form, method.Span);
        }

        /// <summary>
        /// `expression` tests whether a reference or conversion is in an expression tree, so it can only be one of such an
        /// occurrence's conditions.
        /// </summary>
        private BoundPredicate? BindExpression(TextSpan span, Context context)
        {
            if (context == Context.Symbol)
            {
                Error(span, "'expression' tests whether an occurrence is inside an expression tree, but selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; put it among the effect's conditions");
                return null;
            }

            if (_attachedOccurrence is { } attached)
            {
                Error(span, $"'expression' tests whether a reference or conversion is inside an expression tree, and this effect's occurrence is {attached}, which a declaration carries");
                return null;
            }

            return BoundExpressionPredicate.Instance;
        }

        /// <summary>
        /// `via M` tests the member a conversion's value is passed to, so it can only be one of a
        /// conversion occurrence's conditions. Its operand tests the member on its own.
        /// </summary>
        private BoundPredicate? BindVia(NosfyGrammar.ViaPrimarySyntax via, TextSpan span, Context context)
        {
            var keyword = Keyword(via.Node).Span;
            var ok = true;
            if (context == Context.Symbol)
            {
                Error(keyword, "'via' tests the method a converted value is passed to, but selectors, and the operands of 'in', 'to', 'derives', 'implements', 'returns', 'as' and 'via', test a symbol on its own; put it among the effect's conditions");
                ok = false;
            }
            else if (!_conversionOccurrence)
            {
                Error(keyword, "'via' tests the method a converted value is passed to, so it belongs to an effect with 'as', as in 'forbid System.Linq.IQueryable as System.Collections.IEnumerable not via System.Linq.Queryable.*'");
                ok = false;
            }

            var operand = via.Factor != null ? BindFactor(via.Factor, Context.Symbol) : null;
            return ok && operand is { } method ? new BoundViaPredicate(method) : null;
        }

        private BoundPredicate? BindRelation(BoundRelation kind, NosfyGrammar.FactorSyntax? operand) =>
            operand != null && BindFactor(operand, Context.Symbol) is { } bound ? new BoundRelationPredicate(kind, bound) : (BoundPredicate?)null;

        /// <summary>`parameters (T, …)`: each name must be a type, so a C# type keyword stands for its System type.</summary>
        private BoundPredicate? BindParameters(NosfyGrammar.ParametersPrimarySyntax parameters)
        {
            var list = parameters.ParameterList?.TypeRefs ?? Array.Empty<NosfyGrammar.TypeRefSyntax>();
            var types = ImmutableArray.CreateBuilder<BoundTypeName>(list.Count);
            var ok = true;
            foreach (var type in list)
            {
                var parts = type.NameParts;
                if (parts.Count == 1 && parts[0].GenericSuffix == null &&
                    CSharpTypeNames.TryGetValue(parts[0].Identifier?.Text ?? "", out var metadataName))
                {
                    types.Add(new BoundTypeName(metadataName, ImmutableArray<string>.Empty, type.Node.Span));
                }
                else if (BindName(parts) is { } name)
                {
                    types.Add(new BoundTypeName(name.Reference, name.Imports, type.Node.Span));
                }
                else
                {
                    ok = false;
                }
            }

            if (parameters.Contains && types.Count == 0 && ok)
            {
                Error(parameters.Node.Span, "'parameters contains ()' holds for every method; list the types to look for, as in 'parameters contains (string)'");
                return null;
            }

            return ok ? new BoundParametersPredicate(parameters.Contains, types.MoveToImmutable()) : null;
        }

        /// <summary>A single name in a condition: a C# type keyword names that type; any other name is a selector.</summary>
        private BoundPredicate? BindSelectorReference(NosfyGrammar.IdentifierToken reference)
        {
            if (CSharpTypeNames.TryGetValue(reference.Text, out var metadataName))
            {
                return new BoundSymbolPredicate(metadataName, ImmutableArray<string>.Empty, reference.Span);
            }

            if (!_selectors.Contains(reference.Text))
            {
                Error(reference.Span, $"No selector is named '{reference.Text}'; a single name must be a selector or a C# type keyword such as 'bool'");
                return null;
            }

            _references?.Add(reference);
            return new BoundSelectorPredicate(reference.Text, reference.Span);
        }

        private BoundPredicate? BindIs(NosfyGrammar.TypeRefSyntax symbol)
        {
            var parts = symbol.NameParts;
            if (parts.Count == 1 && parts[0].GenericSuffix == null &&
                CSharpTypeNames.TryGetValue(parts[0].Identifier?.Text ?? "", out var metadataName))
            {
                return new BoundSymbolPredicate(metadataName, ImmutableArray<string>.Empty, symbol.Node.Span);
            }

            return BindSymbol(parts, symbol.Node.Span);
        }

        /// <summary>
        /// Lowers a reference, expanding a leading alias. Without one, the reference keeps
        /// the file's imports, searched when it doesn't resolve as written (see Name
        /// resolution in docs/conditions.md).
        /// </summary>
        private BoundPredicate? BindSymbol(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference, TextSpan span) =>
            BindName(reference) is { } name ? new BoundSymbolPredicate(name.Reference, name.Imports, span) : (BoundPredicate?)null;

        /// <summary>`attribute T`'s name, resolved like any other, with the "Attribute" suffix optional.</summary>
        private BoundAttributeType? BindAttributeType(NosfyGrammar.TypeRefSyntax reference) =>
            BindName(reference.NameParts) is { } name ? new BoundAttributeType(name.Reference, name.Imports, reference.Node.Span) : null;

        /// <summary>A name in metadata form, with a leading alias expanded, and the imports to search when it has none.</summary>
        private (string Reference, ImmutableArray<string> Imports)? BindName(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference)
        {
            if (reference.Count == 0 || BindSymbolReference(reference) is not { } name)
            {
                return null;
            }

            var first = reference[0];
            var firstName = first.Identifier?.Text ?? "";
            if (first.GenericSuffix == null && _aliases.TryGetValue(firstName, out var aliased))
            {
                return (aliased + name.Substring(firstName.Length), ImmutableArray<string>.Empty);
            }

            return (name, _imports);
        }

        /// <summary>
        /// A pattern with wildcards. It matches fully qualified names as written, so `using`
        /// doesn't apply.
        /// </summary>
        private BoundPredicate? BindGlob(NosfyGrammar.PatternSyntax pattern)
        {
            var parts = ImmutableArray.CreateBuilder<string>(pattern.PatternParts.Count);
            foreach (var part in pattern.PatternParts)
            {
                switch (part.Choice)
                {
                    case NosfyGrammar.OneSegmentPatternPartSyntax:
                        parts.Add("*");
                        break;
                    case NosfyGrammar.AnySegmentsPatternPartSyntax:
                        parts.Add("**");
                        break;
                    case NosfyGrammar.NamePartSyntax name when name.GenericSuffix is { TypeRefs.Count: > 0 }:
                        NotSupported(name.Node.Span, "A closed generic type reference");
                        return null;
                    case NosfyGrammar.NamePartSyntax name:
                        parts.Add(MetadataName(name));
                        break;
                    case null:
                        return null;
                }
            }

            return new BoundGlobPredicate(parts.MoveToImmutable());
        }

        /// <returns>The bound operands, or null when any operand failed to bind.</returns>
        /// <summary>
        /// Operands that all hold. Name tests among them join into one test of the name, since
        /// the prefix and suffix come off before the case is checked.
        /// </summary>
        private ImmutableArray<BoundPredicate>? BindOperands(IReadOnlyList<Segment> operands, Context context) =>
            BindJoined(operands, NameTestOf, o => BindSegment(o, context));

        /// <summary>
        /// Binds operands side by side, joining the name tests among them into one test, as
        /// <see cref="BindOperands"/> does for an AND. An `or` and an `either` block bind their
        /// operands the same way.
        /// </summary>
        /// <param name="nameTestOf">The name test an operand is on its own; null for any other operand.</param>
        private ImmutableArray<BoundPredicate>? BindJoined<T>(IReadOnlyList<T> operands, Func<T, NosfyGrammar.NameTestSyntax?> nameTestOf, Func<T, BoundPredicate?> bind)
        {
            var bound = ImmutableArray.CreateBuilder<BoundPredicate>(operands.Count);
            var nameTests = operands.Select(nameTestOf).OfType<NosfyGrammar.NameTestSyntax>().ToList();
            var ok = true;
            foreach (var operand in operands)
            {
                BoundPredicate? b;
                if (nameTestOf(operand) is { } test)
                {
                    if (test.Node != nameTests[0].Node)
                    {
                        continue;
                    }

                    b = BindNameShape(nameTests) is { } shape ? new BoundNamePredicate(shape) : (BoundPredicate?)null;
                }
                else
                {
                    b = bind(operand);
                }

                if (b is { } value)
                {
                    bound.Add(value);
                }
                else
                {
                    ok = false;
                }
            }

            return ok ? bound.ToImmutable() : null;
        }

        /// <summary>The name test a segment is, not inside `not` or parentheses; null for any other.</summary>
        private static NosfyGrammar.NameTestSyntax? NameTestOf(Segment segment) =>
            segment is NosfyGrammar.FactorSyntax factor && factor.Choice?.Value is NosfyGrammar.PrimarySyntax primary
                ? primary.Choice?.Value as NosfyGrammar.NameTestSyntax
                : null;

        /// <summary>A name test's keyword: prefix, suffix, case or word.</summary>
        private static Token NameKeyword(NosfyGrammar.NameTestSyntax test) => Keyword(test.Node);

        /// <summary>The strings of a prefix, suffix or word test, or the case keyword of a case test.</summary>
        private static List<Token> NameValues(NosfyGrammar.NameTestSyntax test) => test.Choice switch
        {
            NosfyGrammar.PrefixNameTestSyntax prefix => Strings(prefix.StringSet),
            NosfyGrammar.SuffixNameTestSyntax suffix => Strings(suffix.StringSet),
            NosfyGrammar.WordNameTestSyntax word => Strings(word.StringSet),
            NosfyGrammar.CaseNameTestSyntax => test.Node.First(NosfyGrammar.Kind.Case) is { } @case ? new List<Token> { Keyword(@case) } : new List<Token>(),
            null => new List<Token>(),
        };

        private static List<Token> Strings(NosfyGrammar.StringSetSyntax? set) =>
            set?.Strings.Select(s => s.Token).ToList() ?? new List<Token>();

        /// <summary>Name tests side by side, as one test: a prefix, a suffix, a case and a word, each at most once.</summary>
        private BoundNameShape? BindNameShape(IReadOnlyList<NosfyGrammar.NameTestSyntax> tests)
        {
            var seen = new Dictionary<string, List<Token>>();
            var ok = true;
            foreach (var test in tests)
            {
                var kind = NameKeyword(test).Text;
                if (seen.ContainsKey(kind))
                {
                    Error(test.Node.Span, kind == "case"
                        ? "A name has one case, and this is its second 'case'"
                        : $"A name has one '{kind}' test, and this is its second; give the alternatives in one, as in '{kind} (\"A\" or \"B\")'");
                    ok = false;
                    continue;
                }

                var values = NameValues(test);
                seen.Add(kind, values);
                if (kind != "case" && values.Where(v => v.Text.Length == 0).Select(v => (Token?)v).FirstOrDefault() is { } empty)
                {
                    Error(empty.Span, kind == "word"
                        ? "A word has at least one letter or digit; give the word to look for"
                        : $"An empty {kind} holds for every name; give the text it must have");
                    ok = false;
                }
            }

            if (!ok)
            {
                return null;
            }

            ImmutableArray<string> Values(string kind) =>
                seen.TryGetValue(kind, out var values) ? values.Select(v => v.Text).ToImmutableArray() : ImmutableArray<string>.Empty;

            var @case = seen.TryGetValue("case", out var caseValues) && caseValues.Count > 0
                ? caseValues[0].Text switch
                {
                    "pascal" => "Pascal",
                    "camel" => "Camel",
                    "upper_snake" => "UpperSnake",
                    _ => "LowerSnake",
                }
                : "None";
            return new BoundNameShape(Values("prefix"), Values("suffix"), @case, Values("word"));
        }

        /// <summary>
        /// A file glob matches a document's name without its directories, and holds no
        /// placeholder but {name}.
        /// </summary>
        private string? BindFileGlob(NosfyGrammar.FilePrimarySyntax file)
        {
            if (file.String is not { } token)
            {
                return null;
            }

            var glob = token.Text;
            if (glob.Length == 0)
            {
                Error(token.Span, "A file glob needs a file name to match, as in \"{name}.cs\"");
                return null;
            }

            if (glob.IndexOfAny(new[] { '/', '\\' }) >= 0)
            {
                Error(token.Span, "A file glob matches a document's file name, and directories aren't compared; leave out the directories");
                return null;
            }

            var unknown = System.Text.RegularExpressions.Regex.Matches(glob, @"\{([^}]*)\}")
                .Cast<System.Text.RegularExpressions.Match>()
                .FirstOrDefault(match => match.Groups[1].Value != "name");
            if (unknown != null)
            {
                Error(token.Span, $"Unknown placeholder '{unknown.Value}' in a file glob; use {{name}}, the symbol's simple name");
                return null;
            }

            return glob;
        }

        /// <summary>A name test as written, as in `prefix ("Is" or "Has")`, for messages.</summary>
        private static string Describe(NosfyGrammar.NameTestSyntax test)
        {
            var keyword = NameKeyword(test).Text;
            if (keyword == "case")
            {
                return $"case {NameValues(test).Select(v => v.Text).FirstOrDefault()}";
            }

            var values = NameValues(test).Select(v => $"\"{v.Text}\"").ToList();
            return values.Count == 1 ? $"{keyword} {values[0]}" : $"{keyword} ({string.Join(" or ", values)})";
        }

        private T? Unsupported<T>(TextSpan span, string feature)
            where T : struct
        {
            NotSupported(span, feature);
            return null;
        }

        /// <summary>Lowers a SymbolRef to the engine's dotted metadata-style form.</summary>
        private string? BindSymbolReference(IReadOnlyList<NosfyGrammar.NamePartSyntax> reference)
        {
            var parts = new List<string>();
            foreach (var part in reference)
            {
                if (part.GenericSuffix is { TypeRefs.Count: > 0 })
                {
                    NotSupported(part.Node.Span, "A closed generic type reference");
                    return null;
                }

                parts.Add(MetadataName(part));
            }

            return string.Join(".", parts);
        }

        /// <summary>A name part in metadata form: <c>List`1</c> for <c>List&lt;&gt;</c>.</summary>
        private static string MetadataName(NosfyGrammar.NamePartSyntax part)
        {
            var name = part.Identifier?.Text ?? "";
            return part.GenericSuffix is { OpenArity: > 0 } open ? $"{name}`{open.OpenArity}" : name;
        }

        /// <summary>
        /// Turns a message with {name} placeholders into a string.Format pattern,
        /// doubling every other brace.
        /// </summary>
        /// <param name="what">What the text is, for errors: "message" or "fix title".</param>
        private string? BindMessage(Token message, string what = "message")
        {
            var text = message.Text;
            var result = new StringBuilder();
            var ok = true;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '{')
                {
                    var close = text.IndexOf('}', i + 1);
                    var name = close > i ? text.Substring(i + 1, close - i - 1) : "";
                    var index = System.Array.IndexOf(UsagePlaceholders, name);
                    if (index >= 0)
                    {
                        result.Append('{').Append(index).Append('}');
                        i = close;
                        continue;
                    }

                    if (name == "expected")
                    {
                        // Whether the effect has an expected name is checked with the effect.
                        result.Append("{4}");
                        i = close;
                        continue;
                    }

                    if (name.Length > 0 && name.All(char.IsLetter))
                    {
                        Error(message.Span, $"Unknown placeholder '{{{name}}}' in {what}; use {{symbol}}, {{target}}, {{site}}, {{rule}} or {{expected}}");
                        ok = false;
                        i = close;
                        continue;
                    }

                    result.Append("{{");
                }
                else if (c == '}')
                {
                    result.Append("}}");
                }
                else
                {
                    result.Append(c);
                }
            }

            return ok ? result.ToString() : null;
        }

        /// <summary>
        /// The {expected} placeholder is the name a `require` with name tests asks for, so only
        /// such an effect's message and fix titles may hold it.
        /// </summary>
        /// <param name="text">The message or fix title; null for none.</param>
        /// <param name="effect">The effect it reports for; null when it has errors.</param>
        /// <param name="derived">Whether the text is the title of a derived fix, whose rename gives {expected} for a 'forbid prefix' or 'forbid suffix'.</param>
        private bool CheckExpected(Token? text, BoundEffect? effect, string what, string owner, bool derived = false)
        {
            if (text == null || effect is not { } bound || bound is BoundRequireName or BoundRequireFile || !text.Value.Text.Contains("{expected}"))
            {
                return true;
            }

            if (derived && bound is BoundForbidName)
            {
                return true;
            }

            var forbid = what == "fix title" ? ", or the new name of a fix derived from 'forbid prefix' or 'forbid suffix'" : "";
            Error(text.Value.Span, $"The '{{expected}}' placeholder is the name that a 'require' with name tests or 'file' asks for{forbid}, and this {what} is for a {owner} that flags {Flags(bound)}");
            return false;
        }

        private static string EscapeFormat(string text) => text.Replace("{", "{{").Replace("}", "}}");
    }
}
