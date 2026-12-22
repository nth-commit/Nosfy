using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Nosfy.Compiler.Language;
using static Nosfy.Compiler.Binding.BoundProblems;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// Binds the messages of rules and cases and the titles of fixes, whose placeholders the
    /// engine fills.
    /// </summary>
    internal static class MessageBinder
    {
        /// <summary>The placeholders every effect fills, with their slots: {rule} the rule ID, {member} the member around the occurrence.</summary>
        private static readonly Dictionary<string, int> Fixed = new Dictionary<string, int>
        {
            ["member"] = 2,
            ["rule"] = 3,
        };

        /// <summary>The placeholders whose meaning depends on the effect; <see cref="ResolveVariables"/> numbers them.</summary>
        private static readonly string[] Named = { "symbol", "declaration", "attribute", "modifier", "file", "type", "base", "others", "count", "key", "from", "to", "expected", "name", "content" };

        /// <summary>
        /// Turns a message with {name} placeholders into a string.Format pattern, doubling every
        /// other brace. {rule} and {member} take their slots here; the placeholders whose
        /// meaning depends on the effect, and type variables, stay named for
        /// <see cref="ResolveVariables"/>.
        /// </summary>
        /// <param name="what">What the text is, for errors: "message" or "fix title".</param>
        public static Bound<string> BindMessage(Token message, string what = "message")
        {
            var text = message.Text;
            var result = new StringBuilder();
            var problems = new List<Problem>();
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '{')
                {
                    if (i + 1 < text.Length && text[i + 1] == '{')
                    {
                        result.Append("{{");
                        i++;
                        continue;
                    }

                    var close = text.IndexOf('}', i + 1);
                    var name = close > i ? text.Substring(i + 1, close - i - 1) : "";
                    if (Fixed.TryGetValue(name, out var slot))
                    {
                        result.Append('{').Append(slot).Append('}');
                        i = close;
                        continue;
                    }

                    if (IsVariable(name) || Named.Contains(name))
                    {
                        result.Append('{').Append(name).Append('}');
                        i = close;
                        continue;
                    }

                    if (name.Length > 0 && name.All(ch => char.IsLetter(ch) || ch == '_'))
                    {
                        problems.Add(Error(message.Span, $"Unknown placeholder '{{{name}}}' in {what}; use {{rule}}, {{symbol}}, {{declaration}}, {{member}}, {{attribute}}, {{modifier}}, {{file}}, {{type}}, {{base}}, {{others}}, {{count}}, {{key}}, {{from}}, {{to}}, {{expected}} or {{name}}"));
                        i = close;
                        continue;
                    }

                    problems.Add(Error(message.Span, $"A '{{' in {what} starts a placeholder; write '{{{{' for a brace of its own"));
                }
                else if (c == '}')
                {
                    if (i + 1 < text.Length && text[i + 1] == '}')
                    {
                        result.Append("}}");
                        i++;
                        continue;
                    }

                    problems.Add(Error(message.Span, $"Write '}}}}' for a '}}' of its own in {what}"));
                }
                else
                {
                    result.Append(c);
                }
            }

            return problems.Count == 0 ? Bound<string>.Of(result.ToString()) : Fail<string>(problems);
        }

        /// <summary>
        /// The {expected} placeholder is what a `require` asks for: the name or file that would
        /// pass, the keyword, the attribute or the base type. Only such an effect's message and
        /// fix titles may hold it, and the title of a fix derived from a `forbid name_prefix` or
        /// `forbid name_suffix`, which gives the new name.
        /// </summary>
        /// <param name="text">The message or fix title; null for none.</param>
        /// <param name="effect">The effect it reports for.</param>
        /// <param name="derived">Whether the text is the title of a derived fix.</param>
        /// <returns>The error, or null when the text may hold {expected}.</returns>
        public static Problem? CheckExpected(Token? text, BoundEffect effect, string what, string owner, bool derived = false)
        {
            if (text == null || ExpectedSlot(effect, derived) != null || !text.Value.Text.Contains("{expected}"))
            {
                return null;
            }

            var forbid = what == "fix title" ? ", or the new name of a fix derived from 'forbid name_prefix=' or 'forbid name_suffix='" : "";
            return Error(text.Value.Span, $"The '{{expected}}' placeholder is what a 'require' asks for{forbid}, and this {what} is for a {owner} that flags {EffectBinder.Flags(effect)}");
        }

        /// <summary>The slot {expected} prints for an effect; null for an effect that expects nothing.</summary>
        private static int? ExpectedSlot(BoundEffect effect, bool derived) => effect switch
        {
            BoundRequireName or BoundRequireFile => 4,
            BoundForbidName when derived => 4,
            BoundRequireModifier or BoundRequireAttribute or BoundRequireRelation => 1,
            BoundDeclaredType { Require: true } => 4,
            BoundCounterpart { Require: true } => 4,
            _ => null,
        };

        /// <summary>
        /// The slot a named placeholder prints for an effect; null when the effect has nothing it
        /// could print. {expected} is checked by <see cref="CheckExpected"/>.
        /// </summary>
        private static int? Slot(string name, BoundEffect effect, bool derived)
        {
            var reference = effect is BoundForbidUse or BoundForbidNameof;
            var conversion = effect is BoundForbidConversion;
            var value = effect is BoundForbidValue;
            var content = effect is BoundForbidStringContent;
            var part = !reference && !conversion && !value && !content;
            return name switch
            {
                "symbol" when reference || value => 0,
                "declaration" when part => 0,
                "from" when conversion => 0,
                "to" when conversion => 1,
                "attribute" when effect is BoundForbidAttribute or BoundRequireAttribute => 1,
                "modifier" when effect is BoundForbidModifier or BoundRequireModifier => 1,
                "file" when effect is BoundForbidFile or BoundRequireFile => 1,
                "type" when effect is BoundDeclaredType => 1,
                "base" when effect is BoundForbidBase or BoundCounterpart { Require: false } => 1,
                "others" when effect is BoundForbidMultiple => 1,
                "count" when effect is BoundForbidMultiple => 4,
                "key" when effect is BoundForbidMultiple { Property: not null } => FirstVariableSlot,
                "content" when content => 1,
                "name" when !conversion && !value && !content => 5,
                "expected" => ExpectedSlot(effect, derived) ?? 4,
                _ => null,
            };
        }

        /// <summary>What a placeholder needs, for errors.</summary>
        private static string Needs(string name) => name switch
        {
            "symbol" => "the symbol a 'reference' refers to",
            "declaration" => "the declaration that owns a flagged part, such as a modifier",
            "from" or "to" => "a 'conversion''s types",
            "attribute" => "the attribute an '[A]' effect flags",
            "modifier" => "the keyword a 'modifier' effect flags",
            "file" => "the document a 'file' effect checks",
            "type" => "the type a 'type' or 'return' effect checks",
            "base" => "the base type a 'forbid base' or 'forbid counterpart' flags",
            "others" => "the other declarations in a 'forbid multiple' group",
            "count" => "how many declarations a 'forbid multiple' group has",
            "key" => "the property value a 'forbid multiple' groups by, with 'by' and a property's name",
            "content" => "the line a 'string_content' effect flags",
            _ => "the simple name of the flagged symbol or declaration",
        };

        /// <summary>Whether a placeholder's name is a type variable's, as in "$T".</summary>
        private static bool IsVariable(string name) =>
            name.Length > 1 && name[0] == '$' && (name[1] == '_' || char.IsLetter(name[1])) && name.Skip(2).All(c => c == '_' || char.IsLetterOrDigit(c));

        /// <summary>
        /// Numbers the named placeholders of a format from <see cref="BindMessage"/> for its
        /// effect: each prints the slot the engine fills for it, and each {$T} the type the effect
        /// binds the variable to, from <see cref="FirstVariableSlot"/> on, in the order of
        /// <see cref="BoundRequireRelation.Variables"/>. A placeholder the effect has nothing for
        /// is an error.
        /// </summary>
        /// <param name="text">The message or fix title the format is from; null for none.</param>
        /// <param name="what">"message" or "fix title".</param>
        /// <param name="owner">"rule" or "case".</param>
        /// <param name="derived">Whether the text is the title of a derived fix.</param>
        public static Bound<string> ResolveVariables(string format, Token? text, BoundEffect effect, string what, string owner, bool derived = false)
        {
            if (text == null)
            {
                return Bound<string>.Of(format);
            }

            var variables = effect switch
            {
                BoundRequireRelation relation => relation.Variables,
                BoundCounterpart counterpart => ImmutableArray.Create(counterpart.Variable),
                BoundForbidMultiple multiple => multiple.Variables,
                _ => ImmutableArray<string>.Empty,
            };
            var result = new StringBuilder();
            var problems = new List<Problem>();
            for (var i = 0; i < format.Length; i++)
            {
                if (format[i] == '{' && i + 1 < format.Length && format[i + 1] == '{')
                {
                    // An escaped brace, which BindMessage doubled.
                    result.Append("{{");
                    i++;
                }
                else if (format[i] == '{' && i + 1 < format.Length && (format[i + 1] == '$' || char.IsLetter(format[i + 1])))
                {
                    var close = format.IndexOf('}', i);
                    var name = format.Substring(i + 1, close - i - 1);
                    int slot;
                    if (name[0] == '$')
                    {
                        var index = variables.IndexOf(name);
                        if (index < 0)
                        {
                            var binds = variables.IsEmpty ? "binds no type variables" : $"binds {string.Join(", ", variables.Select(v => $"{{{v}}}"))}";
                            problems.Add(Error(text.Value.Span, $"Unknown placeholder '{{{name}}}' in {what}; this {owner}'s effect {binds}"));
                        }

                        slot = FirstVariableSlot + index;
                    }
                    else if (Slot(name, effect, derived) is { } found)
                    {
                        slot = found;
                    }
                    else
                    {
                        problems.Add(Error(text.Value.Span, $"'{{{name}}}' prints {Needs(name)}, and this {what} is for a {owner} that flags {EffectBinder.Flags(effect)}"));
                        slot = 0;
                    }

                    result.Append('{').Append(slot).Append('}');
                    i = close;
                }
                else
                {
                    result.Append(format[i]);
                }
            }

            return problems.Count == 0 ? Bound<string>.Of(result.ToString()) : Fail<string>(problems);
        }

        /// <summary>The format slot of an effect's first type variable: after {0} to {5}.</summary>
        public const int FirstVariableSlot = 6;

        public static string EscapeFormat(string text) => text.Replace("{", "{{").Replace("}", "}}");
    }
}
