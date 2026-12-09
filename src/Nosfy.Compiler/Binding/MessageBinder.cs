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
        private static readonly string[] UsagePlaceholders = { "symbol", "target", "site", "rule" };

        /// <summary>
        /// Turns a message with {name} placeholders into a string.Format pattern,
        /// doubling every other brace.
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
                    var close = text.IndexOf('}', i + 1);
                    var name = close > i ? text.Substring(i + 1, close - i - 1) : "";
                    var index = System.Array.IndexOf(UsagePlaceholders, name);
                    if (index >= 0)
                    {
                        result.Append('{').Append(index).Append('}');
                        i = close;
                        continue;
                    }

                    if (IsVariable(name))
                    {
                        // A type variable's slot depends on the effect, so ResolveVariables numbers it.
                        result.Append('{').Append(name).Append('}');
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
                        problems.Add(Error(message.Span, $"Unknown placeholder '{{{name}}}' in {what}; use {{symbol}}, {{target}}, {{site}}, {{rule}} or {{expected}}"));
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

            return problems.Count == 0 ? Bound<string>.Of(result.ToString()) : Fail<string>(problems);
        }

        /// <summary>
        /// The {expected} placeholder is the name a `require` with name tests asks for, so only
        /// such an effect's message and fix titles may hold it.
        /// </summary>
        /// <param name="text">The message or fix title; null for none.</param>
        /// <param name="effect">The effect it reports for.</param>
        /// <param name="derived">Whether the text is the title of a derived fix, whose rename gives {expected} for a 'forbid prefix' or 'forbid suffix'.</param>
        /// <returns>The error, or null when the text may hold {expected}.</returns>
        public static Problem? CheckExpected(Token? text, BoundEffect effect, string what, string owner, bool derived = false)
        {
            if (text == null || effect is BoundRequireName or BoundRequireFile || !text.Value.Text.Contains("{expected}"))
            {
                return null;
            }

            if (derived && effect is BoundForbidName)
            {
                return null;
            }

            var forbid = what == "fix title" ? ", or the new name of a fix derived from 'forbid prefix' or 'forbid suffix'" : "";
            return Error(text.Value.Span, $"The '{{expected}}' placeholder is the name that a 'require' with name tests or 'file' asks for{forbid}, and this {what} is for a {owner} that flags {EffectBinder.Flags(effect)}");
        }

        /// <summary>Whether a placeholder's name is a type variable's, as in "$T".</summary>
        private static bool IsVariable(string name) =>
            name.Length > 1 && name[0] == '$' && (name[1] == '_' || char.IsLetter(name[1])) && name.Skip(2).All(c => c == '_' || char.IsLetterOrDigit(c));

        /// <summary>
        /// Numbers the {$T} placeholders of a format from <see cref="BindMessage"/>: each prints the
        /// type the effect binds the variable to, from {5} on, in the order of
        /// <see cref="BoundRequireRelation.Variables"/>. A variable the effect doesn't bind is an
        /// unknown placeholder.
        /// </summary>
        /// <param name="text">The message or fix title the format is from; null for none.</param>
        /// <param name="what">"message" or "fix title".</param>
        /// <param name="owner">"rule" or "case".</param>
        public static Bound<string> ResolveVariables(string format, Token? text, BoundEffect effect, string what, string owner)
        {
            if (text == null || !format.Contains("{$"))
            {
                return Bound<string>.Of(format);
            }

            var variables = effect is BoundRequireRelation relation ? relation.Variables : ImmutableArray<string>.Empty;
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
                else if (format[i] == '{' && i + 1 < format.Length && format[i + 1] == '$')
                {
                    var close = format.IndexOf('}', i);
                    var name = format.Substring(i + 1, close - i - 1);
                    var index = variables.IndexOf(name);
                    if (index < 0)
                    {
                        var binds = variables.IsEmpty ? "binds no type variables" : $"binds {string.Join(", ", variables.Select(v => $"{{{v}}}"))}";
                        problems.Add(Error(text.Value.Span, $"Unknown placeholder '{{{name}}}' in {what}; this {owner}'s effect {binds}"));
                    }

                    result.Append('{').Append(FirstVariableSlot + index).Append('}');
                    i = close;
                }
                else
                {
                    result.Append(format[i]);
                }
            }

            return problems.Count == 0 ? Bound<string>.Of(result.ToString()) : Fail<string>(problems);
        }

        /// <summary>The format slot of an effect's first type variable: after {0} to {4}, {symbol} to {expected}.</summary>
        public const int FirstVariableSlot = 5;

        public static string EscapeFormat(string text) => text.Replace("{", "{{").Replace("}", "}}");
    }
}
