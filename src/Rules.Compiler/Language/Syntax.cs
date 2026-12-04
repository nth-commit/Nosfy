using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;

// Syntax tree for .rules files. Node names follow the productions in
// grammar/rules.ebnf, and every node records the span it was parsed from.
// Rules, examples and lines of conditions are the views RulesGrammar generates.
//
// A production with alternatives is a union of one record per alternative, so a
// `switch` over it must handle every alternative (C# 15 union types).

namespace Rules.Compiler.Language
{
    // ---------------------------------------------------------------- file

    /// <param name="Name">The header's namespace; null when the file has none.</param>
    public sealed record RuleSetSyntax(
        QualifiedNameSyntax? Name,
        Token? Version,
        ImmutableArray<UsingSyntax> Usings,
        ImmutableArray<ItemSyntax> Items,
        TextSpan Span)
    {
        /// <summary>The rules that parsed as rules; a rule line that didn't is a <see cref="BrokenRuleSyntax"/>.</summary>
        public ImmutableArray<RulesGrammar.RuleSyntax> Rules =>
            Items.Select(i => i.Value).OfType<RulesGrammar.RuleSyntax>().ToImmutableArray();

        public ImmutableArray<SelectorSyntax> Selectors =>
            Items.Select(i => i.Value).OfType<SelectorSyntax>().ToImmutableArray();
    }

    public sealed record QualifiedNameSyntax(ImmutableArray<Token> Parts, TextSpan Span)
    {
        public override string ToString() => string.Join(".", Parts.Select(p => p.Text));
    }

    public sealed record UsingSyntax(Token? Alias, QualifiedNameSyntax Name, TextSpan Span);

    // Item ::= Selector | Prelude | Target | Rule
    public union ItemSyntax(SelectorSyntax, PreludeSyntax, TargetSyntax, RulesGrammar.RuleSyntax, BrokenRuleSyntax)
    {
        public TextSpan Span => this switch
        {
            SelectorSyntax selector => selector.Span,
            PreludeSyntax prelude => prelude.Span,
            TargetSyntax target => target.Span,
            RulesGrammar.RuleSyntax rule => rule.Node.Span,
            BrokenRuleSyntax rule => rule.Span,
        };
    }

    /// <param name="Lines">The lines of the selector's conditions, joined by AND.</param>
    public sealed record SelectorSyntax(Token Name, ImmutableArray<ConditionLineSyntax> Lines, ImmutableArray<RulesGrammar.ExampleSyntax> Examples, TextSpan Span);

    public sealed record PreludeSyntax(Token? AssemblyName, Token Code, TextSpan Span);

    public sealed record TargetSyntax(Token Framework, TextSpan Span);

    // ---------------------------------------------------------------- rules

    /// <summary>
    /// A rule line the parser couldn't read as a rule: its ID and title, so that a rule that
    /// refers to it, or defines it again, is checked. Its error is already reported.
    /// </summary>
    public sealed record BrokenRuleSyntax(Token Id, Token Title, TextSpan Span);

    // ---------------------------------------------------------------- conditions

    /// <summary>A line of conditions: Line, or a line that didn't parse.</summary>
    public union ConditionLineSyntax(RulesGrammar.LineSyntax, ErrorConditionSyntax)
    {
        public TextSpan Span => this switch
        {
            RulesGrammar.LineSyntax line => line.Node.Span,
            ErrorConditionSyntax error => error.Span,
        };
    }

    /// <summary>
    /// A line of conditions that didn't parse; its error is already reported. A
    /// condition holding one can't be bound, and says nothing more about it.
    /// </summary>
    public sealed record ErrorConditionSyntax(TextSpan Span);
}
