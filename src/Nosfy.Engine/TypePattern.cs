using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>
    /// A test of one type that a rules file writes in a type argument or a parameter list. Its
    /// reference is a type test as the rules compiler encodes it: alternatives joined by
    /// <c>|</c>, each one of <c>_</c> for any type, a name (a definition matches each of its
    /// constructions), a name with type arguments in brackets, <c>#kind</c> for a kind such as
    /// <c>#class</c>, <c>+(T)</c> for <c>any(T)</c>, <c>^(T)</c> for <c>base(T)</c> and
    /// <c>!(T)</c> for <c>not(T)</c>.
    /// </summary>
    internal abstract class TypeTest
    {
        /// <summary>Marks <c>any(T)</c>: T, or a type deriving from or implementing it.</summary>
        public const string AnyPrefix = "+";

        /// <summary>Marks <c>base(T)</c>: a type deriving from or implementing T, not T itself.</summary>
        public const string BasePrefix = "^";

        /// <summary>Marks <c>not(T)</c>.</summary>
        public const string NotPrefix = "!";

        /// <summary>Marks a kind, as in <c>#class</c>.</summary>
        public const string KindPrefix = "#";

        /// <summary>
        /// Marks a typeset that scans, as in <c>@Entity</c>: its members are known only at
        /// analysis, so the rules compiler writes its name in place of its value.
        /// </summary>
        public const string TypesetPrefix = "@";

        public abstract bool Matches(ITypeSymbol type);

        /// <summary>The test <paramref name="reference"/> encodes, bound to <paramref name="binding"/>'s compilation. A name that names no type matches nothing.</summary>
        public static TypeTest Resolve(SymbolPredicate.Binding binding, string reference)
        {
            var alternatives = Split(reference, '|');
            if (alternatives.Count > 1)
            {
                var tests = alternatives.Select(a => Resolve(binding, a)).ToArray();
                return new Of(type => tests.Any(t => t.Matches(type)));
            }

            if (reference.StartsWith(TypesetPrefix, System.StringComparison.Ordinal))
            {
                var typeset = binding.Typeset(reference.Substring(TypesetPrefix.Length));
                return typeset == null ? new Of(_ => false) : new Of(type => typeset(type, type.ContainingSymbol, null, null));
            }

            if (reference == TypeArguments.Any)
            {
                return new Of(_ => true);
            }

            if (reference.StartsWith(KindPrefix, System.StringComparison.Ordinal))
            {
                var test = SymbolKeywords.Test(reference.Substring(KindPrefix.Length));
                return new Of(type => test(type));
            }

            if (Wrapped(reference, NotPrefix) is { } negated)
            {
                var operand = Resolve(binding, negated);
                return new Of(type => !operand.Matches(type));
            }

            if (Wrapped(reference, AnyPrefix) is { } inherited)
            {
                var operand = Resolve(binding, inherited);
                return new Of(type => operand.Matches(type) || SymbolPredicate.BasesOf(type).Any(operand.Matches));
            }

            if (Wrapped(reference, BasePrefix) is { } based)
            {
                var operand = Resolve(binding, based);
                return new Of(type => SymbolPredicate.BasesOf(type).Any(operand.Matches));
            }

            var patterns = TypePattern.Resolve(binding, reference);
            return new Of(type => patterns.Any(p => p.Matches(type)));
        }

        /// <summary>The names a test mentions, without their type arguments, for a check that they resolve.</summary>
        public static IEnumerable<string> Names(string reference)
        {
            var alternatives = Split(reference, '|');
            if (alternatives.Count > 1)
            {
                return alternatives.SelectMany(Names);
            }

            if (reference == TypeArguments.Any || reference.StartsWith(KindPrefix, System.StringComparison.Ordinal) || reference.StartsWith(TypesetPrefix, System.StringComparison.Ordinal))
            {
                return Enumerable.Empty<string>();
            }

            if ((Wrapped(reference, NotPrefix) ?? Wrapped(reference, AnyPrefix) ?? Wrapped(reference, BasePrefix)) is { } operand)
            {
                return Names(operand);
            }

            return new[] { TypeArguments.Split(reference, out _) };
        }

        /// <summary>The test in <c>prefix(…)</c>; null when <paramref name="reference"/> isn't one.</summary>
        private static string? Wrapped(string reference, string prefix) =>
            reference.StartsWith(prefix + "(", System.StringComparison.Ordinal) && reference.EndsWith(")", System.StringComparison.Ordinal)
                ? reference.Substring(prefix.Length + 1, reference.Length - prefix.Length - 2)
                : null;

        /// <summary>Splits <paramref name="text"/> at each <paramref name="separator"/> outside brackets and parentheses.</summary>
        public static List<string> Split(string text, char separator)
        {
            var parts = new List<string>();
            var depth = 0;
            var start = 0;
            for (var i = 0; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '[' or '(':
                        depth++;
                        break;
                    case ']' or ')':
                        depth--;
                        break;
                    default:
                        if (text[i] == separator && depth == 0)
                        {
                            parts.Add(text.Substring(start, i - start));
                            start = i + 1;
                        }

                        break;
                }
            }

            parts.Add(text.Substring(start));
            return parts;
        }

        private sealed class Of : TypeTest
        {
            private readonly Func<ITypeSymbol, bool> _test;

            public Of(Func<ITypeSymbol, bool> test) => _test = test;

            public override bool Matches(ITypeSymbol type) => _test(type);
        }
    }

    /// <summary>
    /// A type named in a type test: one type, matched by identity; a generic definition, which
    /// matches each of its constructions; or a definition with type arguments, as in
    /// <c>List&lt;int&gt;</c> or <c>IHandler&lt;Command, _&gt;</c>.
    /// </summary>
    internal sealed class TypePattern
    {
        private readonly ITypeSymbol _type;
        private readonly TypeArguments? _arguments;

        private TypePattern(ITypeSymbol type, TypeArguments? arguments)
        {
            _type = type;
            _arguments = arguments;
        }

        /// <returns>A pattern for each type <paramref name="reference"/> names; empty when it names none.</returns>
        public static ImmutableArray<TypePattern> Resolve(SymbolPredicate.Binding binding, string reference)
        {
            var definition = TypeArguments.Split(reference, out var arguments);
            if (!TypeArguments.TryResolve(binding, arguments, out var resolved))
            {
                return ImmutableArray<TypePattern>.Empty;
            }

            return binding.Resolve(definition)
                .OfType<ITypeSymbol>()
                .Select(type => new TypePattern(type, resolved))
                .ToImmutableArray();
        }

        public bool Matches(ITypeSymbol type)
        {
            if (_arguments != null)
            {
                return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, _type) && _arguments.Match(type);
            }

            if (_type is INamedTypeSymbol { IsGenericType: true } definition && SymbolEqualityComparer.Default.Equals(definition, definition.OriginalDefinition))
            {
                return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition);
            }

            // The default comparer ignores nullable annotations, so string? is string.
            return SymbolEqualityComparer.Default.Equals(type, _type);
        }
    }

    /// <summary>
    /// The type arguments a rules file writes after a name's last part, as in
    /// <c>IHandler&lt;Command, _&gt;</c>. A reference carries them in brackets after the
    /// definition's metadata name, <c>Contoso.IHandler`2[Contoso.Command,_]</c>, with <c>_</c> for
    /// any type, and a type variable as written, as in <c>Contoso.IHandler`1[$T]</c>. A test
    /// without <see cref="TypeValues"/> treats a variable as <c>_</c>.
    /// </summary>
    internal sealed class TypeArguments
    {
        public const string Any = "_";

        /// <summary>Any run of type arguments, none included, as in <c>Func&lt;.., bool&gt;</c>.</summary>
        public const string AnyRun = "..";

        /// <summary>Each argument's test; null for <c>_</c>, <c>..</c> or a type variable.</summary>
        private readonly TypeTest?[] _arguments;

        /// <summary>Each argument's type variable, as in "$T"; null for any other argument.</summary>
        private readonly string?[] _variables;

        /// <summary>Whether each argument is <c>..</c>. The compiler allows no type variable beside one.</summary>
        private readonly bool[] _runs;

        private TypeArguments(TypeTest?[] arguments, string?[] variables, bool[] runs)
        {
            _arguments = arguments;
            _variables = variables;
            _runs = runs;
        }

        /// <summary>Whether a reference's argument is a type variable, as in "$T".</summary>
        public static bool IsVariable(string argument) => argument.Length > 1 && argument[0] == '$';

        /// <summary>
        /// Splits <paramref name="reference"/> into its definition's metadata name and its type
        /// arguments' references; <paramref name="arguments"/> is null when it has none.
        /// </summary>
        public static string Split(string reference, out string[]? arguments)
        {
            var open = reference.IndexOf('[');
            if (open < 0 || reference[reference.Length - 1] != ']')
            {
                arguments = null;
                return reference;
            }

            var parts = new List<string>();
            var depth = 0;
            var start = open + 1;
            for (var i = start; i < reference.Length - 1; i++)
            {
                switch (reference[i])
                {
                    case '[' or '(':
                        depth++;
                        break;
                    case ']' or ')':
                        depth--;
                        break;
                    case ',' when depth == 0:
                        parts.Add(reference.Substring(start, i - start));
                        start = i + 1;
                        break;
                }
            }

            parts.Add(reference.Substring(start, reference.Length - 1 - start));
            arguments = parts.ToArray();
            return reference.Substring(0, open);
        }

        /// <returns>
        /// True: an argument that names no type matches no type. <paramref name="resolved"/> is
        /// null when <paramref name="references"/> is.
        /// </returns>
        public static bool TryResolve(SymbolPredicate.Binding binding, string[]? references, out TypeArguments? resolved)
        {
            resolved = null;
            if (references == null)
            {
                return true;
            }

            var arguments = new TypeTest?[references.Length];
            var variables = new string?[references.Length];
            var runs = new bool[references.Length];
            for (var i = 0; i < references.Length; i++)
            {
                if (references[i] == Any)
                {
                    continue;
                }

                if (references[i] == AnyRun)
                {
                    runs[i] = true;
                    continue;
                }

                if (IsVariable(references[i]))
                {
                    variables[i] = references[i];
                    continue;
                }

                arguments[i] = TypeTest.Resolve(binding, references[i]);
            }

            resolved = new TypeArguments(arguments, variables, runs);
            return true;
        }

        /// <summary>Whether <paramref name="type"/> is a construction whose type arguments match.</summary>
        /// <param name="values">The types the variables are bound to; null treats each variable as <c>_</c>.</param>
        public bool Match(ITypeSymbol type, TypeValues? values = null) => type is INamedTypeSymbol named && Match(named.TypeArguments, values);

        /// <param name="values">The types the variables are bound to; null treats each variable as <c>_</c>.</param>
        public bool Match(ImmutableArray<ITypeSymbol> types, TypeValues? values = null)
        {
            if (_runs.Contains(true))
            {
                return MatchRuns(types, 0, 0);
            }

            if (types.Length != _arguments.Length)
            {
                return false;
            }

            for (var i = 0; i < types.Length; i++)
            {
                if (_arguments[i] is { } test && !test.Matches(types[i]))
                {
                    return false;
                }

                // The default comparer ignores nullable annotations, as a type argument's match does.
                if (values != null && _variables[i] is { } variable && values.Get(variable) is { } value && !SymbolEqualityComparer.Default.Equals(types[i], value))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Binds the variables to <paramref name="types"/>, a construction's type arguments, in
        /// <paramref name="values"/>, when the other arguments match. A variable already bound, by
        /// another condition or another argument, must be bound to the same type.
        /// </summary>
        /// <returns>False when the construction doesn't match; <paramref name="values"/> may then hold some of its bindings.</returns>
        public bool Bind(ImmutableArray<ITypeSymbol> types, TypeValues values)
        {
            if (_runs.Contains(true))
            {
                return MatchRuns(types, 0, 0);
            }

            if (types.Length != _arguments.Length)
            {
                return false;
            }

            for (var i = 0; i < types.Length; i++)
            {
                if (_arguments[i] is { } test && !test.Matches(types[i]))
                {
                    return false;
                }

                if (_variables[i] is { } variable && !values.TryBind(variable, types[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Whether the types from <paramref name="at"/> on match the arguments from <paramref name="part"/> on, where a <c>..</c> takes any run of them.</summary>
        private bool MatchRuns(ImmutableArray<ITypeSymbol> types, int at, int part)
        {
            if (part == _arguments.Length)
            {
                return at == types.Length;
            }

            if (_runs[part])
            {
                for (var next = at; next <= types.Length; next++)
                {
                    if (MatchRuns(types, next, part + 1))
                    {
                        return true;
                    }
                }

                return false;
            }

            return at < types.Length
                && (_arguments[part] is not { } test || test.Matches(types[at]))
                && MatchRuns(types, at + 1, part + 1);
        }
    }

    /// <summary>
    /// The types an effect's type variables are bound to, for one match of its conditions. A
    /// variable not yet bound has none. An effect has few variables, so lookups are loops.
    /// </summary>
    internal sealed class TypeValues
    {
        private readonly string[] _names;
        private readonly ITypeSymbol?[] _types;

        /// <param name="names">The effect's variables, as in "$T", in their placeholders' order.</param>
        public TypeValues(string[] names)
            : this(names, new ITypeSymbol?[names.Length])
        {
        }

        private TypeValues(string[] names, ITypeSymbol?[] types)
        {
            _names = names;
            _types = types;
        }

        /// <summary>The type <paramref name="name"/> is bound to; null when it is bound to none.</summary>
        public ITypeSymbol? Get(string name)
        {
            for (var i = 0; i < _names.Length; i++)
            {
                if (_names[i] == name)
                {
                    return _types[i];
                }
            }

            return null;
        }

        /// <summary>Binds <paramref name="name"/> to <paramref name="type"/>; false when it is bound to another type already.</summary>
        public bool TryBind(string name, ITypeSymbol type)
        {
            for (var i = 0; i < _names.Length; i++)
            {
                if (_names[i] == name)
                {
                    if (_types[i] is { } bound)
                    {
                        return SymbolEqualityComparer.Default.Equals(bound, type);
                    }

                    _types[i] = type;
                    return true;
                }
            }

            return false;
        }

        public TypeValues Copy() => new TypeValues(_names, (ITypeSymbol?[])_types.Clone());

        /// <summary>Whether each variable is bound to the same type in both.</summary>
        public bool SameAs(TypeValues other)
        {
            for (var i = 0; i < _types.Length; i++)
            {
                if (!SymbolEqualityComparer.Default.Equals(_types[i], other._types[i]))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Each variable's type in C# form, as the compiler's errors write it, in order; empty for one bound to none.</summary>
        public string[] Display()
        {
            var shown = new string[_types.Length];
            for (var i = 0; i < _types.Length; i++)
            {
                shown[i] = _types[i]?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) ?? "";
            }

            return shown;
        }
    }
}
