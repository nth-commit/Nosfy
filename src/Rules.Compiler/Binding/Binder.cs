using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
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

        private readonly HashSet<string> _filters = new HashSet<string>();

        /// <summary>`using Alias = Name`: alias to the namespace or type it names.</summary>
        private readonly Dictionary<string, string> _aliases = new Dictionary<string, string>();

        /// <summary>`using Name`, in file order.</summary>
        private ImmutableArray<string> _imports = ImmutableArray<string>.Empty;

        public static (BoundRuleSet? RuleSet, ImmutableArray<RulesDiagnostic> Diagnostics) Bind(RuleSetSyntax syntax)
        {
            var binder = new Binder();
            var ruleSet = binder.BindRuleSet(syntax);
            var diagnostics = binder._diagnostics.ToImmutableArray();
            return (diagnostics.Any(d => d.IsError) ? null : ruleSet, diagnostics);
        }

        private void NotSupported(TextSpan span, string feature) =>
            _diagnostics.Add(new RulesDiagnostic(RulesDiagnostics.NotSupported, span, feature));

        private void Error(TextSpan span, string message) =>
            _diagnostics.Add(new RulesDiagnostic(RulesDiagnostics.SemanticError, span, message));

        private BoundRuleSet BindRuleSet(RuleSetSyntax syntax)
        {
            if (syntax.Version is { } version && version.Value != "1")
            {
                Error(version.Span, $"Unknown language version {version.Value}; this compiler understands version 1");
            }

            var usings = BindUsings(syntax.Usings);

            foreach (var filter in syntax.Filters)
            {
                // A filter whose name is missing was reported by the parser.
                if (filter.Name.Value.Length > 0 && !_filters.Add(filter.Name.Value))
                {
                    Error(filter.Name.Span, $"A filter named '{filter.Name.Value}' is already defined");
                }
            }

            var rules = ImmutableArray.CreateBuilder<BoundRule>();
            var ids = new HashSet<string>();
            var preludes = ImmutableArray.CreateBuilder<BoundPrelude>();
            var preludeNames = new HashSet<string>();
            ExampleTargetSyntax? target = null;
            foreach (var item in syntax.Items)
            {
                switch (item.Value)
                {
                    case FilterSyntax filter:
                        NotSupported(filter.Span, "'filter'");
                        BindCondition(filter.Condition);
                        break;
                    case PreludeSyntax prelude:
                        preludes.Add(BindPrelude(prelude, preludeNames));
                        break;
                    case ExampleTargetSyntax exampleTarget:
                        if (target != null)
                        {
                            Error(exampleTarget.Span, "A file has at most one 'examples target'");
                        }
                        else
                        {
                            target = exampleTarget;
                            BindExampleTarget(exampleTarget);
                        }

                        break;
                    case RuleSyntax rule:
                        if (rule.Id.Value.Length > 0 && !ids.Add(rule.Id.Value))
                        {
                            Error(rule.Id.Span, $"Rule ID '{rule.Id.Value}' is already used in this rule set");
                        }

                        if (BindRule(rule, syntax.Name.ToString()) is { } bound)
                        {
                            rules.Add(bound);
                        }

                        break;
                }
            }

            var parts = syntax.Name.Parts;
            return new BoundRuleSet(
                syntax.Name.ToString(),
                parts[parts.Length - 1].Value + "RuleSetAnalyzer",
                rules.ToImmutable(),
                new BoundExamples(target?.Framework.Value ?? ExampleTargets.Default, preludes.ToImmutable(), usings));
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
                if (directive.Name.Parts.Any(p => p.Value.Length == 0) || directive.Alias is { Value.Length: 0 })
                {
                    continue;
                }

                var name = directive.Name.ToString();
                if (directive.Alias is { } alias)
                {
                    if (CSharpTypeNames.ContainsKey(alias.Value))
                    {
                        Error(alias.Span, $"'{alias.Value}' is a C# type keyword, so it can't be an alias");
                        continue;
                    }

                    if (_aliases.ContainsKey(alias.Value))
                    {
                        Error(alias.Span, $"An alias named '{alias.Value}' is already defined");
                        continue;
                    }

                    _aliases.Add(alias.Value, name);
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

                bound.Add(new BoundUsing(directive.Alias?.Value, name, directive.Name.Span));
            }

            _imports = imports.ToImmutable();
            return bound.ToImmutable();
        }

        private BoundPrelude BindPrelude(PreludeSyntax prelude, HashSet<string> names)
        {
            if (prelude.AssemblyName is { } name)
            {
                if (!IsAssemblyName(name.Value))
                {
                    Error(name.Span, $"'{name.Value}' isn't an assembly name; use a dotted name such as \"Contoso.Stubs\"");
                }
                else if (!names.Add(name.Value))
                {
                    Error(name.Span, $"A prelude named '{name.Value}' is already defined");
                }
            }

            return new BoundPrelude(prelude.AssemblyName?.Value, prelude.Code.Value, prelude.Code.Span);
        }

        private void BindExampleTarget(ExampleTargetSyntax target)
        {
            var framework = target.Framework.Value;
            if (!ExampleTargets.Supported.Contains(framework))
            {
                Error(target.Framework.Span, $"Unknown examples target '{framework}'; use one of {string.Join(", ", ExampleTargets.Supported)}");
            }
        }

        /// <summary>Identifiers joined by dots, as in Contoso.Stubs.</summary>
        private static bool IsAssemblyName(string name) =>
            name.Split('.').All(part =>
                part.Length > 0 &&
                (char.IsLetter(part[0]) || part[0] == '_') &&
                part.All(c => char.IsLetterOrDigit(c) || c == '_'));

        private BoundRule? BindRule(RuleSyntax rule, string ruleSetName)
        {
            var settings = new Dictionary<string, SettingSyntax>();
            foreach (var setting in rule.Settings)
            {
                if (settings.ContainsKey(setting.Keyword.Value))
                {
                    Error(setting.Span, $"'{setting.Keyword.Value}' is set more than once");
                }
                else
                {
                    settings.Add(setting.Keyword.Value, setting);
                }
            }

            var severity = settings.TryGetValue("severity", out var s) ? s.Value.Value : "warning";
            var effect = rule.Content switch
            {
                RuleBodySyntax body => BindBody(body),
                RuleCasesSyntax cases => BindCases(cases),
            };

            var message = settings.TryGetValue("message", out var m)
                ? BindMessage(m.Value)
                : EscapeFormat(rule.Title.Value);

            if (effect is not { } boundEffect || message == null)
            {
                return null;
            }

            return new BoundRule(
                rule.Id.Value,
                rule.Title.Value,
                severity switch
                {
                    "error" => "Error",
                    "info" => "Info",
                    "hidden" => "Hidden",
                    _ => "Warning",
                },
                message,
                settings.TryGetValue("category", out var category) ? category.Value.Value : ruleSetName,
                settings.TryGetValue("because", out var because) ? because.Value.Value : null,
                settings.TryGetValue("help", out var help) ? help.Value.Value : null,
                boundEffect);
        }

        /// <summary>Reports cases as unsupported, binding each one so everything else wrong inside it is reported too.</summary>
        private BoundEffect? BindCases(RuleCasesSyntax cases)
        {
            foreach (var @case in cases.Cases)
            {
                NotSupported(@case.Keyword.Span, "'case'");
                if (@case.Message is { } message)
                {
                    BindMessage(message.Value);
                }

                BindBody(@case.Body);
            }

            return null;
        }

        private BoundEffect? BindBody(RuleBodySyntax body)
        {
            // A missing effect was reported by the parser.
            var effect = body.Effect is { } syntax ? BindEffect(syntax) : null;

            foreach (var fix in body.Fixes)
            {
                NotSupported(fix.Span, "'fix'");
            }

            foreach (var example in body.Examples)
            {
                if (example.Value is FixExampleSyntax fixExample)
                {
                    NotSupported(fixExample.Span, "'example fix'");
                }
            }

            return effect;
        }

        private BoundEffect? BindEffect(EffectSyntax effect)
        {
            if (effect.Verb.Value != "forbid")
            {
                // Walk the conditions anyway, so unknown filters and the like are reported too.
                BindCondition(effect.Condition);
                NotSupported(effect.Verb.Span, $"'{effect.Verb.Value}'");
                return null;
            }

            return BindCondition(effect.Condition) is { } predicate ? (BoundEffect?)new BoundForbidUse(predicate) : null;
        }

        /// <summary>Lowers the conditions the engine can test: names and their combinations.</summary>
        private BoundPredicate? BindCondition(ConditionSyntax condition) => condition switch
        {
            AllConditionSyntax all => BindOperands(all.Operands) is { } operands ? new BoundAndPredicate(operands) : null,
            EitherConditionSyntax either => BindOperands(either.Operands) is { } operands ? new BoundOrPredicate(operands) : null,
            NeitherConditionSyntax neither => BindOperands(neither.Operands) is { } operands
                ? new BoundNotPredicate(new BoundOrPredicate(operands))
                : null,
            NotConditionSyntax not => BindCondition(not.Operand) is { } operand ? new BoundNotPredicate(operand) : null,
            LocateConditionSyntax locate => UnsupportedOperand(locate.Keyword.Span, $"'{locate.Keyword.Value}'", locate.Operand),
            FilterReferenceSyntax filter => BindFilterReference(filter),
            PatternConditionSyntax { Pattern.HasWildcards: true } pattern => Unsupported<BoundPredicate>(pattern.Span, "A wildcard pattern"),
            PatternConditionSyntax pattern => BindSymbol(pattern.Pattern.AsTypeRef()!),
            IsConditionSyntax @is => BindIs(@is),
            KeywordConditionSyntax keyword => Unsupported<BoundPredicate>(keyword.Span, $"The '{keyword.Keyword}' condition"),
            RelationConditionSyntax relation => UnsupportedOperand(relation.Keyword.Span, $"'{relation.Keyword.Value}'", relation.Operand),
            ParametersConditionSyntax parameters => Unsupported<BoundPredicate>(parameters.Span, parameters.Contains ? "'parameters contains'" : "'parameters'"),
            AssemblyConditionSyntax assembly => Unsupported<BoundPredicate>(assembly.Span, "'assembly'"),
            AttributeConditionSyntax attribute => Unsupported<BoundPredicate>(attribute.Span, "'attribute'"),
            ModifierConditionSyntax modifier => Unsupported<BoundPredicate>(modifier.Span, "'modifier'"),
            NameTestSyntax test => Unsupported<BoundPredicate>(test.Span, $"'{test.Keyword.Value}'"),
            FileConditionSyntax file => Unsupported<BoundPredicate>(file.Span, "'file'"),
            CustomConditionSyntax custom => Unsupported<BoundPredicate>(custom.Span, "'custom'"),

            // The parser reported why the line is broken; nothing more to say about it.
            ErrorConditionSyntax => null,
        };

        /// <summary>Reports <paramref name="feature"/>, and binds the operand only to report what is wrong inside it.</summary>
        private BoundPredicate? UnsupportedOperand(TextSpan span, string feature, ConditionSyntax operand)
        {
            NotSupported(span, feature);
            BindCondition(operand);
            return null;
        }

        private BoundPredicate? BindFilterReference(FilterReferenceSyntax reference)
        {
            if (!_filters.Contains(reference.Name.Value))
            {
                Error(reference.Span, $"No filter is named '{reference.Name.Value}'; a single name must be a filter or a C# type keyword such as 'bool'");
                return null;
            }

            return Unsupported<BoundPredicate>(reference.Span, $"Using a filter ('{reference.Name.Value}')");
        }

        private BoundPredicate? BindIs(IsConditionSyntax @is)
        {
            var parts = @is.Symbol.Parts;
            if (parts.Length == 1 && parts[0].OpenArity == 0 && parts[0].Arguments.IsEmpty &&
                CSharpTypeNames.TryGetValue(parts[0].Name.Value, out var metadataName))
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
        private BoundPredicate? BindSymbol(TypeRefSyntax reference)
        {
            if (BindSymbolReference(reference) is not { } name)
            {
                return null;
            }

            var first = reference.Parts[0];
            if (first.OpenArity == 0 && first.Arguments.IsEmpty && _aliases.TryGetValue(first.Name.Value, out var aliased))
            {
                var rest = name.Substring(first.Name.Value.Length);
                return new BoundSymbolPredicate(aliased + rest, ImmutableArray<string>.Empty, reference.Span);
            }

            return new BoundSymbolPredicate(name, _imports, reference.Span);
        }

        /// <returns>The bound operands, or null when any operand failed to bind.</returns>
        private ImmutableArray<BoundPredicate>? BindOperands(ImmutableArray<ConditionSyntax> operands)
        {
            var bound = ImmutableArray.CreateBuilder<BoundPredicate>(operands.Length);
            var ok = true;
            foreach (var operand in operands)
            {
                if (BindCondition(operand) is { } b)
                {
                    bound.Add(b);
                }
                else
                {
                    ok = false;
                }
            }

            return ok ? bound.MoveToImmutable() : null;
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

                parts.Add(part.OpenArity > 0 ? $"{part.Name.Value}`{part.OpenArity}" : part.Name.Value);
            }

            return string.Join(".", parts);
        }

        /// <summary>
        /// Turns a message with {name} placeholders into a string.Format pattern,
        /// doubling every other brace.
        /// </summary>
        private string? BindMessage(Token message)
        {
            var text = message.Value;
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
                        NotSupported(message.Span, "The '{expected}' placeholder");
                        ok = false;
                        i = close;
                        continue;
                    }

                    if (name.Length > 0 && name.All(char.IsLetter))
                    {
                        Error(message.Span, $"Unknown placeholder '{{{name}}}' in message; use {{symbol}}, {{target}}, {{site}}, {{rule}} or {{expected}}");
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

        private static string EscapeFormat(string text) => text.Replace("{", "{{").Replace("}", "}}");
    }
}
