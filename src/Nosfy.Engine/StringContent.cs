using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Nosfy.Engine
{
    /// <summary>
    /// A line of a string's contents that a `custom` condition under `forbid string_content` tests.
    /// A method in the rules project takes it as `static bool Name(StringContent content)`.
    /// </summary>
    public sealed class StringContent
    {
        /// <summary>The character that stands for a hole, such as `{name}`, in <see cref="Line"/>.</summary>
        public const char Hole = '\uFFFC';

        internal StringContent(string line, ImmutableArray<InterpolationSyntax> holes, SyntaxNode syntax, IOperation? operation, Location location, SemanticModel semanticModel, CancellationToken cancellationToken)
        {
            Line = line;
            Holes = holes;
            Syntax = syntax;
            Operation = operation;
            Location = location;
            SemanticModel = semanticModel;
            CancellationToken = cancellationToken;
        }

        /// <summary>
        /// The line, without the whitespace at its ends. Escapes are applied, and each hole is one
        /// <see cref="Hole"/> character.
        /// </summary>
        public string Line { get; }

        /// <summary>The holes in the line, in order: one for each <see cref="Hole"/> in <see cref="Line"/>.</summary>
        public ImmutableArray<InterpolationSyntax> Holes { get; }

        /// <summary>
        /// The whole string: a string literal, an interpolated string, or literals and
        /// interpolated strings joined by `+`.
        /// </summary>
        public SyntaxNode Syntax { get; }

        /// <summary>The operation of <see cref="Syntax"/>; null where it has none.</summary>
        public IOperation? Operation { get; }

        /// <summary>Where the rule reports: the literal or the interpolated string's text part that the line starts in.</summary>
        public Location Location { get; }

        public SemanticModel SemanticModel { get; }

        public CancellationToken CancellationToken { get; }
    }

    /// <summary>
    /// A `string_content` glob: `*` matches any run of characters, holes included, and `?` one
    /// character or hole. Every other character matches itself, and never a hole. Case counts.
    /// </summary>
    public sealed class ContentGlob
    {
        private readonly string _glob;

        public ContentGlob(string glob) => _glob = glob;

        public bool Matches(string line)
        {
            int g = 0, l = 0, star = -1, resume = 0;
            while (l < line.Length)
            {
                if (g < _glob.Length && _glob[g] == '*')
                {
                    star = g++;
                    resume = l;
                }
                else if (g < _glob.Length && (_glob[g] == '?' || (_glob[g] == line[l] && line[l] != StringContent.Hole)))
                {
                    g++;
                    l++;
                }
                else if (star >= 0)
                {
                    g = star + 1;
                    l = ++resume;
                }
                else
                {
                    return false;
                }
            }

            while (g < _glob.Length && _glob[g] == '*')
            {
                g++;
            }

            return g == _glob.Length;
        }

        public override string ToString() => _glob;
    }
}
