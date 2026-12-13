using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>What a provided name must resolve to.</summary>
    public enum ProvidedNameKind
    {
        /// <summary>A namespace, type or member.</summary>
        Symbol,

        /// <summary>An attribute type, which may leave out the "Attribute" suffix.</summary>
        Attribute,

        /// <summary>A type, as in a parameter list.</summary>
        Type,

        /// <summary>A pattern with wildcards, which must match at least one namespace, type or member.</summary>
        Glob,

        /// <summary>A member's name with parameter lists, which one overload must match.</summary>
        Overload,
    }

    /// <summary>
    /// A name in a rules file that an `assembly` item says its assembly provides. The examples
    /// can't see that assembly's source, so the analyzer checks the name when it runs on it.
    /// </summary>
    public sealed class ProvidedName
    {
        /// <summary>
        /// Reported without a location: the name is written in the rules file, which isn't part of
        /// the compilation. The message gives its place.
        /// </summary>
        internal static readonly DiagnosticDescriptor Undeclared = new DiagnosticDescriptor(
            "NOSFY020",
            "A rule names something its assembly doesn't declare",
            "'{0}' in {1} {2} {3}",
            "Nosfy",
            DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            customTags: new[] { WellKnownDiagnosticTags.CompilationEnd });

        /// <param name="reference">The name in metadata form, as <see cref="SymbolResolver"/> takes it, or a pattern of such names.</param>
        /// <param name="position">The rules file and the name's place in it, as "Contoso.nosfy(4,12)".</param>
        /// <param name="written">For an overload, the name and its list as the rules file writes them.</param>
        /// <param name="lists">For an overload, the parameter lists, as <see cref="Overloads.CanMatch"/> takes them.</param>
        public ProvidedName(string assembly, string reference, ProvidedNameKind kind, string position, string? written = null, string[][]? lists = null)
        {
            Assembly = assembly;
            Reference = reference;
            Kind = kind;
            Position = position;
            _written = written;
            _lists = lists ?? new string[0][];
        }

        private readonly string? _written;

        private readonly string[][] _lists;

        public string Assembly { get; }

        public string Reference { get; }

        public ProvidedNameKind Kind { get; }

        public string Position { get; }

        internal string Display => _written ?? SymbolResolver.Display(Reference);

        internal Diagnostic Missing() =>
            Diagnostic.Create(Undeclared, Location.None, Display, Position, Kind switch
            {
                ProvidedNameKind.Glob => "matches nothing declared in",
                ProvidedNameKind.Overload => "matches no overload declared in",
                _ => "isn't declared in",
            }, Assembly);

        /// <summary>Whether <paramref name="compilation"/> is the name's assembly and its source doesn't declare the name.</summary>
        internal bool IsMissingFrom(Compilation compilation) =>
            string.Equals(compilation.AssemblyName, Assembly, StringComparison.OrdinalIgnoreCase) &&
            Kind switch
            {
                ProvidedNameKind.Glob => !SymbolPredicate.GlobMatchesAny(Reference.Split('.'), compilation.Assembly),
                // A name that isn't declared is reported on its own, so this reports only a list that no declared overload has.
                // So is an entry's name that doesn't resolve.
                ProvidedNameKind.Overload => Resolve(compilation).Any(symbol => IsDeclaredIn(symbol, compilation.Assembly))
                    && _lists.SelectMany(list => list).Where(entry => entry != SymbolPredicate.AnyParameters).SelectMany(TypeTest.Names)
                        .All(name => !SymbolResolver.Resolve(compilation, name).IsEmpty)
                    && !Overloads.CanMatch(compilation, Reference, _lists),
                _ => !Resolve(compilation).Any(symbol => IsDeclaredIn(symbol, compilation.Assembly)),
            };

        private ImmutableArray<ISymbol> Resolve(Compilation compilation) => Kind switch
        {
            ProvidedNameKind.Attribute => SymbolResolver.ResolveAttribute(compilation, Reference).CastArray<ISymbol>(),
            ProvidedNameKind.Type => SymbolResolver.Resolve(compilation, Reference).Where(symbol => symbol is ITypeSymbol).ToImmutableArray(),
            _ => SymbolResolver.Resolve(compilation, Reference),
        };

        /// <summary>A namespace spans assemblies, so one of its parts has to be in this one.</summary>
        private static bool IsDeclaredIn(ISymbol symbol, IAssemblySymbol assembly) => symbol is INamespaceSymbol ns
            ? ns.ConstituentNamespaces.Any(part => SymbolEqualityComparer.Default.Equals(part.ContainingAssembly, assembly))
            : SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, assembly);
    }
}
