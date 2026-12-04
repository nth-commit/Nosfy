using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Text;
using Rules.Compiler.Language;

namespace Rules.Compiler.Binding
{
    /// <summary>
    /// Checks a parsed rule set and lowers it to the bound model. Anything the
    /// grammar allows but the compiler can't generate yet is reported as RULES002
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

        private readonly List<RulesDiagnostic> _diagnostics = new List<RulesDiagnostic>();

        private readonly HashSet<string> _selectors = new HashSet<string>();

        /// <summary>Each bound selector, by name, with the selectors its condition refers to.</summary>
        private readonly Dictionary<string, (BoundPredicate? Condition, List<SelectorReferenceSyntax> References)> _boundSelectors =
            new Dictionary<string, (BoundPredicate?, List<SelectorReferenceSyntax>)>();

        /// <summary>While a selector binds: the selectors it refers to.</summary>
        private List<SelectorReferenceSyntax>? _references;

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
        public static (BoundRuleSet? RuleSet, ImmutableArray<RulesDiagnostic> Diagnostics) Bind(RuleSetSyntax syntax, string className, CustomMethods? customs = null, string? rootNamespace = null, SourceText? source = null)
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
            _diagnostics.Add(new RulesDiagnostic(RulesDiagnostics.NotSupported, span, feature));

        private void Error(TextSpan span, string message) =>
            _diagnostics.Add(new RulesDiagnostic(RulesDiagnostics.SemanticError, span, message));

        private void Warning(Microsoft.CodeAnalysis.DiagnosticDescriptor descriptor, TextSpan span, string message) =>
            _diagnostics.Add(new RulesDiagnostic(descriptor, span, message));

        private BoundRuleSet BindRuleSet(RuleSetSyntax syntax, string className, string? rootNamespace)
        {
            // Errors about the file as a whole point at its header, or, without one, at its first line.
            var headerSpan = syntax.Name?.Span ?? new TextSpan(syntax.Usings.Select(u => u.Span.Start).Concat(syntax.Items.Select(i => i.Span.Start)).DefaultIfEmpty(0).Min(), 0);

            string ruleSetNamespace;
            if (syntax.Name is { } name)
            {
                ruleSetNamespace = name.ToString();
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
                Error(headerSpan, $"A rules file's name is its analyzer's class name, so '{className}' must be a C# identifier that isn't a keyword; rename the file, as in '{Suggest(className)}.rules'");
            }

            if (syntax.Version is { } version && version.Text != "1")
            {
                Error(version.Span, $"Unknown language version {version.Text}; this compiler understands version 1");
            }

            var usings = BindUsings(syntax.Usings);
            _analyzerType = ruleSetNamespace + "." + className;

            foreach (var selector in syntax.Selectors)
            {
                // A selector whose name is missing was reported by the parser.
                if (selector.Name.Text.Length > 0 && !_selectors.Add(selector.Name.Text))
                {
                    Error(selector.Name.Span, $"A selector named '{selector.Name.Text}' is already defined");
                }
            }

            var rules = ImmutableArray.CreateBuilder<BoundRule>();
            var ids = new HashSet<string>();
            var preludes = ImmutableArray.CreateBuilder<BoundPrelude>();
            var preludeNames = new HashSet<string>();
            TargetSyntax? target = null;
            foreach (var item in syntax.Items)
            {
                switch (item.Value)
                {
                    case SelectorSyntax selector:
                        BindSelector(selector);
                        break;
                    case PreludeSyntax prelude:
                        preludes.Add(BindPrelude(prelude, preludeNames));
                        break;
                    case TargetSyntax targetSyntax:
                        if (target != null)
                        {
                            Error(targetSyntax.Span, "A file has at most one 'target'");
                        }
                        else
                        {
                            target = targetSyntax;
                            BindTarget(targetSyntax);
                        }

                        break;
                    case RuleSyntax rule:
                        // A rule whose ID is missing was reported by the parser.
                        if (rule.Id.Text.Length > 0 && !RuleIdPattern.IsMatch(rule.Id.Text))
                        {
                            Error(rule.Id.Span, $"Rule ID '{rule.Id.Text}' must be upper-case letters and digits, ending in a digit (e.g. ARCH001)");
                        }
                        else if (rule.Id.Text.Length > 0 && !ids.Add(rule.Id.Text))
                        {
                            Error(rule.Id.Span, $"Rule ID '{rule.Id.Text}' is already used in this rule set");
                        }

                        if (BindRule(rule, _analyzerType) is { } bound)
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
                OrderSelectors(syntax.Selectors),
                rules.ToImmutable(),
                new BoundExamples(target?.Framework.Text ?? TargetFrameworks.Default, preludes.ToImmutable(), usings));
        }

        private void BindSelector(SelectorSyntax selector)
        {
            _references = new List<SelectorReferenceSyntax>();
            var condition = BindCondition(selector.Condition, Context.Symbol);
            if (selector.Name.Text.Length > 0 && !_boundSelectors.ContainsKey(selector.Name.Text))
            {
                _boundSelectors.Add(selector.Name.Text, (condition, _references));
            }

            _references = null;
        }

        /// <summary>
        /// Puts each selector after the selectors it refers to, so generated code can initialize
        /// them in order. A selector that refers to itself, directly or through others, is an
        /// error at the reference that closes the loop.
        /// </summary>
        private ImmutableArray<BoundSelector> OrderSelectors(ImmutableArray<SelectorSyntax> selectors)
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
                    var target = reference.Name.Text;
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
                Visit(selector.Name.Text);
            }

            return ordered.ToImmutable();
        }

        /// <summary>
        /// Records aliases and imports for symbol references. Whether each names a real
        /// namespace or type is up to the compilation: the example runner checks it.
        /// </summary>
        private ImmutableArray<BoundUsing> BindUsings(ImmutableArray<UsingSyntax> usings)
        {
            var bound = ImmutableArray.CreateBuilder<BoundUsing>();
            var imports = ImmutableArray.CreateBuilder<string>();
            foreach (var directive in usings)
            {
                // A missing name was reported by the parser.
                if (directive.Name.Parts.Any(p => p.Text.Length == 0) || directive.Alias is { Text.Length: 0 })
                {
                    continue;
                }

                var name = directive.Name.ToString();
                if (directive.Alias is { } alias)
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
                        Error(directive.Name.Span, $"'{name}' is already imported");
                        continue;
                    }

                    imports.Add(name);
                }

                bound.Add(new BoundUsing(directive.Alias?.Text, name, directive.Name.Span));
            }

            _imports = imports.ToImmutable();
            return bound.ToImmutable();
        }

        private BoundPrelude BindPrelude(PreludeSyntax prelude, HashSet<string> names)
        {
            if (prelude.AssemblyName is { } name)
            {
                if (!IsAssemblyName(name.Text))
                {
                    Error(name.Span, $"'{name.Text}' isn't an assembly name; use a dotted name such as \"Contoso.Stubs\"");
                }
                else if (!names.Add(name.Text))
                {
                    Error(name.Span, $"A prelude named '{name.Text}' is already defined");
                }
            }

            return new BoundPrelude(prelude.AssemblyName?.Text, prelude.Code.Text, prelude.Code.Span);
        }

        private void BindTarget(TargetSyntax target)
        {
            var framework = target.Framework.Text;
            if (!TargetFrameworks.Supported.Contains(framework))
            {
                Error(target.Framework.Span, $"Unknown target '{framework}'; use one of {string.Join(", ", TargetFrameworks.Supported)}");
            }
        }

        /// <summary>Identifiers joined by dots, as in Contoso.Stubs.</summary>
        private static bool IsAssemblyName(string name) =>
            name.Split('.').All(part =>
                part.Length > 0 &&
                (char.IsLetter(part[0]) || part[0] == '_') &&
                part.All(c => char.IsLetterOrDigit(c) || c == '_'));

        private BoundRule? BindRule(RuleSyntax rule, string defaultCategory)
        {
            _ruleId = rule.Id.Text;
            RulesGrammar.Severity? severity = null;
            Token? messageText = null;
            string? category = null, because = null, help = null;
            var set = new HashSet<string>();
            foreach (var setting in rule.Settings)
            {
                var keyword = setting.Node.Children[0] is RulesGrammar.Leaf leaf ? leaf.Token.Text : "";
                if (!set.Add(keyword))
                {
                    Error(setting.Node.Span, $"'{keyword}' is set more than once");
                    continue;
                }

                switch (setting.Choice)
                {
                    case RulesGrammar.SeveritySettingSyntax s:
                        severity = s.Severity;
                        break;
                    case RulesGrammar.CategorySettingSyntax c:
                        category = c.String?.Text;
                        break;
                    case RulesGrammar.MessageSettingSyntax m:
                        messageText = m.String?.Token;
                        break;
                    case RulesGrammar.BecauseSettingSyntax b:
                        because = b.String?.Text;
                        break;
                    case RulesGrammar.HelpSettingSyntax h:
                        help = h.String?.Text;
                        break;
                }
            }

            var message = messageText is { } text
                ? BindMessage(text)
                : EscapeFormat(rule.Title.Text);
            var cases = rule.Content switch
            {
                RuleBodySyntax body => BindBody(body, "rule") is ({ } effect, { } fixes) && message != null && CheckExpected(messageText, effect, "message", "rule")
                    ? ImmutableArray.Create(new BoundCase(message, effect, fixes))
                    : (ImmutableArray<BoundCase>?)null,
                RuleCasesSyntax ruleCases => BindCases(ruleCases, message, messageText),
            };

            if (cases is not { } boundCases || message == null)
            {
                return null;
            }

            return new BoundRule(
                rule.Id.Text,
                rule.Title.Text,
                severity switch
                {
                    RulesGrammar.Severity.Error => "Error",
                    RulesGrammar.Severity.Info => "Info",
                    RulesGrammar.Severity.Hidden => "Hidden",
                    _ => "Warning",
                },
                category ?? defaultCategory,
                because,
                help,
                boundCases);
        }

        /// <summary>
        /// Each case is a check of its own, with its own message or the rule's. An occurrence is
        /// a reference, an attribute, a modifier or a declaration that lacks one, and a rule's
        /// cases all flag one kind, so the first case
        /// that matches an occurrence is the one that reports it.
        /// </summary>
        /// <param name="ruleMessage">The rule's message format; null when it has errors.</param>
        /// <param name="ruleMessageText">The rule's `message`; null when it has none.</param>
        private ImmutableArray<BoundCase>? BindCases(RuleCasesSyntax cases, string? ruleMessage, Token? ruleMessageText)
        {
            var bound = ImmutableArray.CreateBuilder<BoundCase>(cases.Cases.Length);
            var ok = true;
            string? flags = null;
            foreach (var @case in cases.Cases)
            {
                var message = @case.Message is { } caseMessage ? BindMessage(caseMessage) : ruleMessage;
                var (effect, fixes) = BindBody(@case.Body, "case");
                if (effect is { } boundEffect)
                {
                    var kind = Flags(boundEffect);
                    if (flags != null && flags != kind)
                    {
                        Error(@case.Keyword.Span, $"This case flags {kind}, and the rule's first case flags {flags}; a rule's cases all flag one kind of occurrence, so put this check in a rule of its own");
                        ok = false;
                    }

                    flags ??= kind;
                }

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
            BoundForbidAttribute => "attributes",
            BoundForbidModifier => "modifiers",
            BoundRequireModifier or BoundRequireAttribute => "declarations that lack something",
            BoundForbidName or BoundRequireName => "names",
            BoundForbidFile or BoundRequireFile => "files",
        };

        /// <param name="owner">"rule" or "case", for errors.</param>
        private (BoundEffect? Effect, ImmutableArray<BoundFix>? Fixes) BindBody(RuleBodySyntax body, string owner)
        {
            // A missing effect was reported by the parser.
            var effect = body.Effect is { } syntax ? BindEffect(syntax) : null;
            var fixes = BindFixes(body, effect, owner);
            return CheckExampleReferences(body, owner) ? (effect, fixes) : (effect, null);
        }

        /// <summary>
        /// Each `example N` in a fix names one of the body's `example`s, counted from 1. Nonexamples
        /// aren't counted, since a fix needs code that raises the rule.
        /// </summary>
        private bool CheckExampleReferences(RuleBodySyntax body, string owner)
        {
            var ok = true;
            var count = body.Examples.Count(e => e.Value is ViolationExampleSyntax);
            foreach (var reference in body.Fixes.SelectMany(f => f.Examples).Select(e => e.Reference).OfType<Token>())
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
        /// <param name="owner">"rule" or "case", for errors.</param>
        private ImmutableArray<BoundFix>? BindFixes(RuleBodySyntax body, BoundEffect? effect, string owner)
        {
            var ok = true;
            var bound = ImmutableArray.CreateBuilder<BoundFix>(body.Fixes.Length);
            foreach (var fix in body.Fixes)
            {
                var title = BindMessage(fix.Title, "fix title");
                var action = BindFixAction(fix, effect);
                if (title != null && action is { } boundAction && CheckExpected(fix.Title, effect, "fix title", owner, boundAction.Value is BoundDerivedFix))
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
        private BoundFixAction? BindFixAction(FixSyntax fix, BoundEffect? effect)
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
                        Error(fix.Title.Span, "This fix has no actions, so it is derived from the effect, and a 'forbid file' has no fix to derive, since the file's right name is up to a person; give the fix a 'custom' action that calls a C# method in the rules project");
                        return null;
                    case BoundForbidName:
                        Error(fix.Title.Span, "This fix has no actions, so it is derived from the effect, and a 'forbid' of a name without a prefix or suffix has no fix to derive, since a better name needs a person; give the fix a 'custom' action that calls a C# method in the rules project");
                        return null;
                    default:
                        Error(fix.Title.Span, "This fix has no actions, so it is derived from the effect, and a 'forbid' of a reference has no fix to derive; give the fix a 'custom' action that calls a C# method in the rules project");
                        return null;
                }
            }

            var actions = fix.View.FixBody?.FixActions ?? Array.Empty<RulesGrammar.FixActionSyntax>();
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
        private BoundFixAction? BindAction(RulesGrammar.FixActionSyntax action, BoundEffect? effect)
        {
            switch (action.Choice)
            {
                case RulesGrammar.CustomFixActionSyntax custom:
                    return custom.Identifier is { } method ? BindCustomFix(method.Token) : null;
                case RulesGrammar.SubstituteFixActionSyntax substitute:
                    return TemplateToken(substitute.Template) is { } substituteTemplate ? BindSubstitute(substituteTemplate, action.Node.Span, effect) : null;
                case RulesGrammar.AddAttributeFixActionSyntax addAttribute:
                    return TemplateToken(addAttribute.Template) is { } addTemplate ? BindAddAttribute(addTemplate, addAttribute.FixTarget?.Kind, action.Node.Span, effect) : null;
                case RulesGrammar.RemoveAttributeFixActionSyntax removeAttribute:
                    return removeAttribute.TypeRef is { } typeRef
                        && BindAttributeType(SyntaxBuilder.TypeRef(typeRef.Node)) is { } attribute
                        && BindPlace(removeAttribute.FixTarget?.Kind, effect, action.Node.Span, "remove attribute") is { } attributePlace
                        ? new BoundRemoveAttributeFix(attribute, attributePlace)
                        : null;
                case RulesGrammar.AddModifierFixActionSyntax addModifier:
                    return ModifierText(action) is { } added
                        && BindPlace(addModifier.FixTarget?.Kind, effect, action.Node.Span, $"add {added}") is { } addPlace
                        ? new BoundModifierFix(added, Add: true, addPlace)
                        : null;
                case RulesGrammar.RemoveModifierFixActionSyntax removeModifier:
                    return ModifierText(action) is { } removed
                        && BindPlace(removeModifier.FixTarget?.Kind, effect, action.Node.Span, $"remove {removed}") is { } removePlace
                        ? new BoundModifierFix(removed, Add: false, removePlace)
                        : null;
                case RulesGrammar.RemoveStatementFixActionSyntax:
                    NotSupported(action.Node.Span, "'remove statement'");
                    return null;
                case RulesGrammar.TodoFixActionSyntax:
                    NotSupported(action.Node.Span, "'todo'");
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>The string or code block of a template; null when the parser found neither.</summary>
        private static Token? TemplateToken(RulesGrammar.TemplateSyntax? template) => template?.Choice switch
        {
            RulesGrammar.StringToken text => text.Token,
            RulesGrammar.CodeBlockToken code => code.Token,
            _ => null,
        };

        /// <summary>The modifier keyword of an 'add' or 'remove' action, as written.</summary>
        private static string? ModifierText(RulesGrammar.FixActionSyntax action) =>
            action.Node.First(RulesGrammar.Kind.Modifier) is { } modifier ? modifier.Words() : null;

        /// <summary>
        /// `add attribute "T"` adds the attributes the template writes, one or several separated
        /// by commas, in brackets of their own; the template may write those brackets itself. Where a rule flags
        /// references it goes on the member around the reference (`on site`, the default) or its
        /// type (`on site type`); otherwise on the flagged declaration (`on symbol`).
        /// </summary>
        private BoundFixAction? BindAddAttribute(Token template, RulesGrammar.FixTargetKind? target, TextSpan span, BoundEffect? effect)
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
        private string? BindPlace(RulesGrammar.FixTargetKind? target, BoundEffect? effect, TextSpan span, string action)
        {
            if (effect is not { } bound)
            {
                return null;
            }

            var references = bound.Value is BoundForbidUse;
            switch (target)
            {
                case RulesGrammar.FixTargetKind.Symbol when references:
                    NotSupported(span, $"'{action} … on symbol' for a rule that flags references");
                    return null;
                case RulesGrammar.FixTargetKind.Site or RulesGrammar.FixTargetKind.SiteType when !references:
                    Error(span, $"'on site' and 'on site type' are for a rule that flags references, and this rule flags {Flags(bound)}; leave the target out to change the flagged declaration");
                    return null;
            }

            return target switch
            {
                RulesGrammar.FixTargetKind.SiteType => "SiteType",
                RulesGrammar.FixTargetKind.Site => "Site",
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
                    id, "C# error in a fix template", "{0}", "Rules.Compiler", Microsoft.CodeAnalysis.DiagnosticSeverity.Error, true));
                _diagnostics.Add(new RulesDiagnostic(descriptor, TemplatePlace(template, error.Span, before, length, map), error.Message));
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
        private BoundEffect? BindEffect(EffectSyntax effect)
        {
            var verb = effect.Verb.Text;
            var restrict = verb == "restrict";
            var require = verb == "require";
            var context = restrict ? Context.Restrict : Context.Effect;
            var operands = effect.Condition is AllConditionSyntax all ? all.Operands : ImmutableArray.Create(effect.Condition);
            var locate = operands[operands.Length - 1] is LocateConditionSyntax last ? last : null;
            var occurrence = locate == null ? operands : operands.RemoveAt(operands.Length - 1);

            // The first attribute, modifier, name test or file decides what the occurrence is.
            // Name tests side by side make up one name.
            var attachedIndexes = Enumerable.Range(0, occurrence.Length)
                .Where(i => occurrence[i] is AttributeConditionSyntax or ModifierConditionSyntax or NameTestSyntax or FileConditionSyntax)
                .ToList();
            var first = attachedIndexes.Count > 0 ? (ConditionSyntax?)occurrence[attachedIndexes[0]] : null;
            var attribute = first is AttributeConditionSyntax a ? a : null;
            var modifier = first is ModifierConditionSyntax m ? m : null;
            var file = first is FileConditionSyntax f ? f : null;
            var nameIndexes = first is NameTestSyntax ? attachedIndexes.Where(i => occurrence[i] is NameTestSyntax).ToList() : new List<int>();
            var nameTests = nameIndexes.Select(i => occurrence[i] is NameTestSyntax t ? t : null!).ToList();
            var attached = attribute != null ? $"attribute {attribute.Attribute}"
                : modifier != null ? $"modifier {modifier.Modifier.Text}"
                : nameTests.Count > 0 ? string.Join(" ", nameTests.Select(Describe))
                : file != null ? $"file \"{file.Glob.Text}\""
                : null;
            var attachedSpan = attribute?.Span ?? modifier?.Span ?? file?.Span ?? (nameTests.Count > 0 ? TextSpan.FromBounds(nameTests[0].Span.Start, nameTests[nameTests.Count - 1].Span.End) : default);
            foreach (var extra in attachedIndexes.Skip(1).Except(nameIndexes))
            {
                Error(occurrence[extra].Span, $"An occurrence is one attribute, modifier, name or file, and this effect's is '{attached}'");
            }

            var occurrenceIndexes = attribute != null || modifier != null || file != null ? new List<int> { attachedIndexes[0] } : nameIndexes;
            var conditions = occurrence.Where((_, i) => !occurrenceIndexes.Contains(i)).ToImmutableArray();
            _attachedOccurrence = attribute != null ? "an attribute" : modifier != null ? "a modifier" : nameTests.Count > 0 ? "a name" : file != null ? "a file" : null;
            var bound = BindOperands(conditions, context);
            _attachedOccurrence = null;
            var attributeType = attribute == null ? null : BindAttributeType(attribute.Attribute);
            var keyword = modifier?.Modifier.Text;
            var shape = nameTests.Count > 0 ? BindNameShape(nameTests) : null;
            var glob = file != null ? BindFileGlob(file) : null;
            var ok = bound != null && (attribute == null || attributeType != null) && (nameTests.Count == 0 || shape != null) && (file == null || glob != null);

            if (require && attached == null)
            {
                Error(effect.Verb.Span, "A 'require' needs what each declaration must have, such as 'modifier sealed', 'attribute Serializable', 'suffix \"Async\"' or 'file \"{name}.cs\"'");
                ok = false;
            }

            if (require && glob != null && glob.IndexOfAny(new[] { '*', '?' }) >= 0)
            {
                Error(file!.Glob.Span, "A 'require file' with a wildcard can't say which file name would satisfy it; give the whole name, as in 'file \"{name}.cs\"'");
                ok = false;
            }

            if (require && nameTests.FirstOrDefault(t => t.Keyword.Text == "word") is { } word)
            {
                Error(word.Keyword.Span, "A 'require' with 'word' can't say which name would satisfy it; require a 'prefix' or 'suffix', or use 'word' in a 'forbid'");
                ok = false;
            }

            if (require && attached != null && conditions.IsEmpty && locate == null)
            {
                Error(effect.Verb.Span, $"A 'require' needs a condition that says which declarations must have '{attached}', such as a kind, a selector or 'in', as in 'class' on the line after 'require modifier sealed'");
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
                    Error(effect.Verb.Span, "A 'restrict' needs 'to' and where the occurrence is allowed, as in 'restrict Infrastructure to Contoso.**.Composition'");
                    ok = false;
                }
                else if (locate.Keyword.Text != "to")
                {
                    Error(locate.Keyword.Span, $"A 'restrict' says where the occurrence is allowed with 'to'; '{locate.Keyword.Text}' can't come before it");
                    ok = false;
                }
                else
                {
                    // Like `in`'s operand, `to`'s tests declarations, each on its own.
                    allowed = BindCondition(locate.Operand, Context.Symbol);
                    ok &= allowed != null;
                }

                if (conditions.IsEmpty && attached == null)
                {
                    Error(effect.Verb.Span, "A 'restrict' needs an occurrence before 'to', such as a name or a selector");
                    ok = false;
                }
            }
            else if (locate != null)
            {
                where = BindLocate(locate, context);
                ok &= where != null;
            }

            if (!ok)
            {
                return null;
            }

            var tested = All(bound!.Value.Select(b => (BoundPredicate?)b).ToArray());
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
                    RulesDiagnostics.UnconstrainedCustom,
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

        /// <summary>Lowers the conditions the engine can test.</summary>
        private BoundPredicate? BindCondition(ConditionSyntax condition, Context context) => condition switch
        {
            AllConditionSyntax all => BindOperands(all.Operands, context) is { } operands ? new BoundAndPredicate(operands) : null,
            EitherConditionSyntax either => BindOperands(either.Operands, context) is { } operands ? new BoundOrPredicate(operands) : null,
            NeitherConditionSyntax neither => BindOperands(neither.Operands, context) is { } operands
                ? new BoundNotPredicate(new BoundOrPredicate(operands))
                : null,
            NotConditionSyntax not => BindCondition(not.Operand, context) is { } operand ? new BoundNotPredicate(operand) : null,
            LocateConditionSyntax locate => BindLocate(locate, context),
            SelectorReferenceSyntax selector => BindSelectorReference(selector),
            PatternConditionSyntax { Pattern.HasWildcards: true } pattern => BindGlob(pattern.Pattern),
            PatternConditionSyntax pattern => BindSymbol(pattern.Pattern.AsTypeRef()!),
            IsConditionSyntax @is => BindIs(@is),
            KeywordConditionSyntax keyword => new BoundKeywordPredicate(keyword.Keyword),
            RelationConditionSyntax relation => BindRelation(relation),
            ParametersConditionSyntax parameters => BindParameters(parameters),
            AssemblyConditionSyntax assembly => Unsupported<BoundPredicate>(assembly.Span, "'assembly'"),
            AttributeConditionSyntax attribute => BindAttributeType(attribute.Attribute) is { } type ? new BoundAttributePredicate(type) : (BoundPredicate?)null,
            ModifierConditionSyntax modifier => new BoundModifierPredicate(modifier.Modifier.Text),
            NameTestSyntax test => BindNameShape(new[] { test }) is { } shape ? new BoundNamePredicate(shape) : null,
            FileConditionSyntax file => BindFileGlob(file) is { } glob ? new BoundFilePredicate(glob) : null,
            CustomConditionSyntax custom => BindCustom(custom, context),

            // The parser reported why the line is broken; nothing more to say about it.
            ErrorConditionSyntax => null,
        };

        /// <summary>
        /// `in` tests the declarations around a symbol or reference. A `restrict`'s top-level `to`
        /// is bound with its effect, so any `to` here is misplaced.
        /// </summary>
        private BoundPredicate? BindLocate(LocateConditionSyntax locate, Context context)
        {
            var keyword = locate.Keyword.Text;
            if (keyword == "in")
            {
                // The operand tests declarations, each on its own.
                return BindCondition(locate.Operand, Context.Symbol) is { } operand ? (BoundPredicate?)new BoundInPredicate(operand) : null;
            }

            if (context == Context.Symbol)
            {
                Error(locate.Keyword.Span, $"'{keyword}' can't be used here: selectors, and the operands of 'in', 'to', 'derives', 'implements' and 'returns', test a symbol on its own; use 'in' for the declarations around it");
            }
            else
            {
                Error(locate.Keyword.Span, context == Context.Restrict
                    ? "'to' goes at the top level of a 'restrict', after the occurrence, as in 'restrict Infrastructure to Contoso.**.Composition'"
                    : "'to' belongs to 'restrict'; use 'in' to say where an occurrence is");
            }

            // Bind the operand only to report what is wrong inside it.
            BindCondition(locate.Operand, Context.Symbol);
            return null;
        }

        /// <summary>
        /// `custom Name` binds to a static method on the generated analyzer's partial class, by its
        /// signature. A method that takes a Reference tests a reference, so it can only be one of a
        /// reference occurrence's conditions.
        /// </summary>
        private BoundPredicate? BindCustom(CustomConditionSyntax custom, Context context)
        {
            var name = custom.Method.Text;
            if (_customs == null)
            {
                return new BoundCustomPredicate(name, CustomForm.Symbol, custom.Method.Span);
            }

            var overloads = _customs.Find(_analyzerType, name);
            if (overloads.IsEmpty)
            {
                Error(custom.Method.Span, $"'custom {name}' calls a static method {name} on the partial class {_analyzerType}, and it has none; add one such as 'static bool {name}(ISymbol symbol)'");
                return null;
            }

            var usable = overloads.Where(o => o.Form is { } f && f != CustomForm.Fix).ToList();
            if (usable.Count == 0)
            {
                Error(custom.Method.Span, $"'custom {name}' can't call {overloads[0].Signature}; it calls 'static bool {name}(ISymbol symbol)' or 'static bool {name}(Reference reference)', or a 'static Func<ISymbol, bool> {name}(Compilation compilation)' or 'static Func<Reference, bool> {name}(Compilation compilation)' that returns the test");
                return null;
            }

            if (usable.Count > 1)
            {
                Error(custom.Method.Span, $"'custom {name}' could call more than one overload of {name} ({string.Join(", ", usable.Select(u => u.Signature))}); keep one");
                return null;
            }

            var form = usable[0].Form!.Value;
            if (form is CustomForm.Reference or CustomForm.ReferenceSetup)
            {
                if (context == Context.Symbol)
                {
                    Error(custom.Method.Span, $"'custom {name}' takes a Reference, but selectors, and the operands of 'in', 'to', 'derives', 'implements' and 'returns', test a symbol on its own; take an ISymbol instead");
                    return null;
                }

                if (_attachedOccurrence is { } attached)
                {
                    Error(custom.Method.Span, $"'custom {name}' takes a Reference, but this effect's occurrence is {attached}, and its conditions test the declaration carrying it; take an ISymbol instead");
                    return null;
                }
            }

            return new BoundCustomPredicate(name, form, custom.Method.Span);
        }

        private BoundPredicate? BindRelation(RelationConditionSyntax relation)
        {
            var kind = relation.Keyword.Text switch
            {
                "derives" => BoundRelation.Derives,
                "implements" => BoundRelation.Implements,
                _ => BoundRelation.Returns,
            };

            return BindCondition(relation.Operand, Context.Symbol) is { } operand ? (BoundPredicate?)new BoundRelationPredicate(kind, operand) : null;
        }

        /// <summary>`parameters (T, …)`: each name must be a type, so a C# type keyword stands for its System type.</summary>
        private BoundPredicate? BindParameters(ParametersConditionSyntax parameters)
        {
            var types = ImmutableArray.CreateBuilder<BoundTypeName>(parameters.Types.Length);
            var ok = true;
            foreach (var type in parameters.Types)
            {
                var parts = type.Parts;
                if (parts.Length == 1 && parts[0].OpenArity == 0 && parts[0].Arguments.IsEmpty &&
                    CSharpTypeNames.TryGetValue(parts[0].Name.Text, out var metadataName))
                {
                    types.Add(new BoundTypeName(metadataName, ImmutableArray<string>.Empty, type.Span));
                }
                else if (BindName(type) is { } name)
                {
                    types.Add(new BoundTypeName(name.Reference, name.Imports, type.Span));
                }
                else
                {
                    ok = false;
                }
            }

            if (parameters.Contains && types.Count == 0 && ok)
            {
                Error(parameters.Span, "'parameters contains ()' holds for every method; list the types to look for, as in 'parameters contains (string)'");
                return null;
            }

            return ok ? new BoundParametersPredicate(parameters.Contains, types.MoveToImmutable()) : null;
        }

        /// <summary>A single name in a condition: a C# type keyword names that type; any other name is a selector.</summary>
        private BoundPredicate? BindSelectorReference(SelectorReferenceSyntax reference)
        {
            if (CSharpTypeNames.TryGetValue(reference.Name.Text, out var metadataName))
            {
                return new BoundSymbolPredicate(metadataName, ImmutableArray<string>.Empty, reference.Span);
            }

            if (!_selectors.Contains(reference.Name.Text))
            {
                Error(reference.Span, $"No selector is named '{reference.Name.Text}'; a single name must be a selector or a C# type keyword such as 'bool'");
                return null;
            }

            _references?.Add(reference);
            return new BoundSelectorPredicate(reference.Name.Text, reference.Span);
        }

        private BoundPredicate? BindIs(IsConditionSyntax @is)
        {
            var parts = @is.Symbol.Parts;
            if (parts.Length == 1 && parts[0].OpenArity == 0 && parts[0].Arguments.IsEmpty &&
                CSharpTypeNames.TryGetValue(parts[0].Name.Text, out var metadataName))
            {
                return new BoundSymbolPredicate(metadataName, ImmutableArray<string>.Empty, @is.Symbol.Span);
            }

            return BindSymbol(@is.Symbol);
        }

        /// <summary>
        /// Lowers a reference, expanding a leading alias. Without one, the reference keeps
        /// the file's imports, searched when it doesn't resolve as written (see Names in
        /// the grammar's static semantics).
        /// </summary>
        private BoundPredicate? BindSymbol(TypeRefSyntax reference) =>
            BindName(reference) is { } name ? new BoundSymbolPredicate(name.Reference, name.Imports, reference.Span) : (BoundPredicate?)null;

        /// <summary>`attribute T`'s name, resolved like any other, with the "Attribute" suffix optional.</summary>
        private BoundAttributeType? BindAttributeType(TypeRefSyntax reference) =>
            BindName(reference) is { } name ? new BoundAttributeType(name.Reference, name.Imports, reference.Span) : null;

        /// <summary>A name in metadata form, with a leading alias expanded, and the imports to search when it has none.</summary>
        private (string Reference, ImmutableArray<string> Imports)? BindName(TypeRefSyntax reference)
        {
            if (BindSymbolReference(reference) is not { } name)
            {
                return null;
            }

            var first = reference.Parts[0];
            if (first.OpenArity == 0 && first.Arguments.IsEmpty && _aliases.TryGetValue(first.Name.Text, out var aliased))
            {
                return (aliased + name.Substring(first.Name.Text.Length), ImmutableArray<string>.Empty);
            }

            return (name, _imports);
        }

        /// <summary>
        /// A pattern with wildcards. It matches fully qualified names as written, so `using`
        /// doesn't apply.
        /// </summary>
        private BoundPredicate? BindGlob(PatternSyntax pattern)
        {
            var parts = ImmutableArray.CreateBuilder<string>(pattern.Parts.Length);
            foreach (var part in pattern.Parts)
            {
                if (part.Wildcard is { } wildcard)
                {
                    parts.Add(wildcard.Text);
                    continue;
                }

                var name = part.Name!;
                if (!name.Arguments.IsEmpty)
                {
                    NotSupported(name.Span, "A closed generic type reference");
                    return null;
                }

                parts.Add(name.OpenArity > 0 ? $"{name.Name.Text}`{name.OpenArity}" : name.Name.Text);
            }

            return new BoundGlobPredicate(parts.MoveToImmutable());
        }

        /// <returns>The bound operands, or null when any operand failed to bind.</returns>
        /// <summary>
        /// Operands that all hold. Name tests among them join into one test of the name, since
        /// the prefix and suffix come off before the case is checked.
        /// </summary>
        private ImmutableArray<BoundPredicate>? BindOperands(ImmutableArray<ConditionSyntax> operands, Context context)
        {
            var bound = ImmutableArray.CreateBuilder<BoundPredicate>(operands.Length);
            var nameTests = operands.Select(o => o is NameTestSyntax t ? t : null).OfType<NameTestSyntax>().ToList();
            var ok = true;
            foreach (var operand in operands)
            {
                BoundPredicate? b;
                if (operand is NameTestSyntax test)
                {
                    if (test != nameTests[0])
                    {
                        continue;
                    }

                    b = BindNameShape(nameTests) is { } shape ? new BoundNamePredicate(shape) : (BoundPredicate?)null;
                }
                else
                {
                    b = BindCondition(operand, context);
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

        /// <summary>Name tests side by side, as one test: a prefix, a suffix, a case and a word, each at most once.</summary>
        private BoundNameShape? BindNameShape(IReadOnlyList<NameTestSyntax> tests)
        {
            var seen = new Dictionary<string, NameTestSyntax>();
            var ok = true;
            foreach (var test in tests)
            {
                var kind = test.Keyword.Text;
                if (seen.ContainsKey(kind))
                {
                    Error(test.Span, kind == "case"
                        ? "A name has one case, and this is its second 'case'"
                        : $"A name has one '{kind}' test, and this is its second; give the alternatives in one, as in '{kind} (\"A\" or \"B\")'");
                    ok = false;
                    continue;
                }

                seen.Add(kind, test);
                if (kind != "case" && test.Values.Where(v => v.Text.Length == 0).Select(v => (Token?)v).FirstOrDefault() is { } empty)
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
                seen.TryGetValue(kind, out var test) ? test.Values.Select(v => v.Text).ToImmutableArray() : ImmutableArray<string>.Empty;

            var @case = seen.TryGetValue("case", out var caseTest)
                ? caseTest.Values[0].Text switch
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
        private string? BindFileGlob(FileConditionSyntax file)
        {
            var glob = file.Glob.Text;
            if (glob.Length == 0)
            {
                Error(file.Glob.Span, "A file glob needs a file name to match, as in \"{name}.cs\"");
                return null;
            }

            if (glob.IndexOfAny(new[] { '/', '\\' }) >= 0)
            {
                Error(file.Glob.Span, "A file glob matches a document's file name, and directories aren't compared; leave out the directories");
                return null;
            }

            var unknown = System.Text.RegularExpressions.Regex.Matches(glob, @"\{([^}]*)\}")
                .Cast<System.Text.RegularExpressions.Match>()
                .FirstOrDefault(match => match.Groups[1].Value != "name");
            if (unknown != null)
            {
                Error(file.Glob.Span, $"Unknown placeholder '{unknown.Value}' in a file glob; use {{name}}, the symbol's simple name");
                return null;
            }

            return glob;
        }

        /// <summary>A name test as written, as in `prefix ("Is" or "Has")`, for messages.</summary>
        private static string Describe(NameTestSyntax test)
        {
            if (test.Keyword.Text == "case")
            {
                return $"case {test.Values.Select(v => v.Text).FirstOrDefault()}";
            }

            var values = test.Values.Select(v => $"\"{v.Text}\"").ToList();
            return values.Count == 1 ? $"{test.Keyword.Text} {values[0]}" : $"{test.Keyword.Text} ({string.Join(" or ", values)})";
        }

        private T? Unsupported<T>(TextSpan span, string feature)
            where T : struct
        {
            NotSupported(span, feature);
            return null;
        }

        /// <summary>Lowers a SymbolRef to the engine's dotted metadata-style form.</summary>
        private string? BindSymbolReference(TypeRefSyntax reference)
        {
            var parts = new List<string>();
            foreach (var part in reference.Parts)
            {
                if (!part.Arguments.IsEmpty)
                {
                    NotSupported(part.Span, "A closed generic type reference");
                    return null;
                }

                parts.Add(part.OpenArity > 0 ? $"{part.Name.Text}`{part.OpenArity}" : part.Name.Text);
            }

            return string.Join(".", parts);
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
