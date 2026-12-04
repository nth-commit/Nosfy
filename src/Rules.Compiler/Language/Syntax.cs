using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;

// Syntax tree for .rules files. Node names follow the productions in
// grammar/rules.ebnf, and every node records the span it was parsed from.
// Settings, fixes and lines of conditions are the views RulesGrammar generates.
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
        public ImmutableArray<RuleSyntax> Rules =>
            Items.Select(i => i.Value).OfType<RuleSyntax>().ToImmutableArray();

        public ImmutableArray<SelectorSyntax> Selectors =>
            Items.Select(i => i.Value).OfType<SelectorSyntax>().ToImmutableArray();
    }

    public sealed record QualifiedNameSyntax(ImmutableArray<Token> Parts, TextSpan Span)
    {
        public override string ToString() => string.Join(".", Parts.Select(p => p.Text));
    }

    public sealed record UsingSyntax(Token? Alias, QualifiedNameSyntax Name, TextSpan Span);

    // Item ::= Selector | Prelude | Target | Rule
    public union ItemSyntax(SelectorSyntax, PreludeSyntax, TargetSyntax, RuleSyntax)
    {
        public TextSpan Span => this switch
        {
            SelectorSyntax selector => selector.Span,
            PreludeSyntax prelude => prelude.Span,
            TargetSyntax target => target.Span,
            RuleSyntax rule => rule.Span,
        };
    }

    /// <param name="Lines">The lines of the selector's conditions, joined by AND.</param>
    public sealed record SelectorSyntax(Token Name, ImmutableArray<ConditionLineSyntax> Lines, ImmutableArray<ExampleSyntax> Examples, TextSpan Span);

    public sealed record PreludeSyntax(Token? AssemblyName, Token Code, TextSpan Span);

    public sealed record TargetSyntax(Token Framework, TextSpan Span);

    // ---------------------------------------------------------------- rules

    public sealed record RuleSyntax(
        Token Id,
        Token Title,
        ImmutableArray<RulesGrammar.SettingSyntax> Settings,
        RuleContentSyntax Content,
        TextSpan Span)
    {
        /// <summary>The rule's body, or each case's body in order.</summary>
        public ImmutableArray<RuleBodySyntax> Bodies => Content switch
        {
            RuleBodySyntax body => ImmutableArray.Create(body),
            RuleCasesSyntax cases => cases.Cases.Select(c => c.Body).ToImmutableArray(),
        };
    }

    // ( RuleBody | RuleCase ( NEWLINE RuleCase )+ )
    public union RuleContentSyntax(RuleBodySyntax, RuleCasesSyntax)
    {
        public TextSpan Span => this switch
        {
            RuleBodySyntax body => body.Span,
            RuleCasesSyntax cases => cases.Span,
        };
    }

    /// <param name="Cases">Two or more cases.</param>
    public sealed record RuleCasesSyntax(ImmutableArray<CaseSyntax> Cases, TextSpan Span);

    /// <param name="Effect">Null when the effect line is missing or didn't parse; an error is already reported.</param>
    public sealed record RuleBodySyntax(
        EffectSyntax? Effect,
        ImmutableArray<FixSyntax> Fixes,
        ImmutableArray<ExampleSyntax> Examples,
        TextSpan Span);

    /// <param name="Message">The string of a `message` setting replacing the rule's.</param>
    public sealed record CaseSyntax(Token Keyword, Token? Message, RuleBodySyntax Body, TextSpan Span);

    // ---------------------------------------------------------------- effects

    /// <param name="Verb">forbid, require or restrict.</param>
    /// <param name="Lines">
    /// The lines of the effect's conditions, joined by AND. The conditions before the first
    /// `in` or `to` describe the occurrence; see Static semantics in the grammar.
    /// </param>
    public sealed record EffectSyntax(Token Verb, ImmutableArray<ConditionLineSyntax> Lines, TextSpan Span);

    // ---------------------------------------------------------------- fixes

    // Fix ::= 'fix' String FixBody?
    /// <param name="View">The fix's node in the generated tree. The Binder reads its title and actions from it.</param>
    /// <param name="Derived">True when the fix has no action lines, so it is derived from the effect.</param>
    /// <param name="Examples">The examples of what the fix writes, after its actions.</param>
    public sealed record FixSyntax(RulesGrammar.FixSyntax View, bool Derived, ImmutableArray<FixExampleSyntax> Examples)
    {
        /// <summary>The fix's title. A fix whose first line didn't parse has no FixSyntax, so the title is there.</summary>
        public Token Title => View.String!.Token;

        public TextSpan Span => View.Node.Span;
    }

    // ---------------------------------------------------------------- examples

    // Example ::= 'example' String? FileName? CodeBlock
    //           | 'nonexample' String? FileName? CodeBlock
    public union ExampleSyntax(ViolationExampleSyntax, NonexampleSyntax)
    {
        public TextSpan Span => this switch
        {
            ViolationExampleSyntax example => example.Span,
            NonexampleSyntax nonexample => nonexample.Span,
        };
    }

    /// <summary>`example`: code that violates the rule.</summary>
    public sealed record ViolationExampleSyntax(Token? Label, Token? Path, Token Code, TextSpan Span);

    /// <summary>`nonexample`: code that complies.</summary>
    public sealed record NonexampleSyntax(Token? Label, Token? Path, Token Code, TextSpan Span);

    // FixExample ::= 'example' ( String? FileName? CodeBlock | Integer ) NEWLINE 'becomes' FileName? CodeBlock
    /// <summary>`example … becomes …` inside a fix: the fix applied to the first block gives the second.</summary>
    /// <param name="Reference">
    /// For `example 2`, the place of one of the body's `example`s, from 1, whose code is the first
    /// block; null when the example has its own. Then Label, Path and Before are null.
    /// </param>
    /// <param name="Before">The first block; null for a reference.</param>
    public sealed record FixExampleSyntax(
        Token? Reference,
        Token? Label,
        Token? Path,
        Token? Before,
        Token? AfterPath,
        Token After,
        TextSpan Span);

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
