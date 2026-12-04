using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.Text;

// Syntax tree for .rules files. Node names follow the productions in
// grammar/rules.ebnf, and every node records the span it was parsed from.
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

    /// <param name="Condition">Every line of the selector's conditions, joined by AND.</param>
    public sealed record SelectorSyntax(Token Name, ConditionSyntax Condition, ImmutableArray<ExampleSyntax> Examples, TextSpan Span);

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
    /// <param name="Condition">
    /// The effect's lines joined by AND. An `in`, `at` or `to` holds the conditions after
    /// it as its operand, so the conditions outside every LocateConditionSyntax describe
    /// the occurrence.
    /// </param>
    public sealed record EffectSyntax(Token Verb, ConditionSyntax Condition, TextSpan Span);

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

    // Line, OrExpr, Term, Factor and Primary, flattened into one union.
    public union ConditionSyntax(
        AllConditionSyntax,
        EitherConditionSyntax,
        NeitherConditionSyntax,
        NotConditionSyntax,
        LocateConditionSyntax,
        SelectorReferenceSyntax,
        PatternConditionSyntax,
        IsConditionSyntax,
        KeywordConditionSyntax,
        RelationConditionSyntax,
        ParametersConditionSyntax,
        AssemblyConditionSyntax,
        AttributeConditionSyntax,
        ModifierConditionSyntax,
        NameTestSyntax,
        FileConditionSyntax,
        CustomConditionSyntax,
        ErrorConditionSyntax)
    {
        public TextSpan Span => this switch
        {
            AllConditionSyntax c => c.Span,
            EitherConditionSyntax c => c.Span,
            NeitherConditionSyntax c => c.Span,
            NotConditionSyntax c => c.Span,
            LocateConditionSyntax c => c.Span,
            SelectorReferenceSyntax c => c.Span,
            PatternConditionSyntax c => c.Span,
            IsConditionSyntax c => c.Span,
            KeywordConditionSyntax c => c.Span,
            RelationConditionSyntax c => c.Span,
            ParametersConditionSyntax c => c.Span,
            AssemblyConditionSyntax c => c.Span,
            AttributeConditionSyntax c => c.Span,
            ModifierConditionSyntax c => c.Span,
            NameTestSyntax c => c.Span,
            FileConditionSyntax c => c.Span,
            CustomConditionSyntax c => c.Span,
            ErrorConditionSyntax c => c.Span,
        };
    }

    /// <summary>Every operand holds: conditions side by side, or on consecutive lines.</summary>
    public sealed record AllConditionSyntax(ImmutableArray<ConditionSyntax> Operands, TextSpan Span);

    /// <summary>At least one operand holds: `or`, or an `either` list.</summary>
    public sealed record EitherConditionSyntax(ImmutableArray<ConditionSyntax> Operands, TextSpan Span);

    /// <summary>No operand holds: a `neither` list.</summary>
    public sealed record NeitherConditionSyntax(ImmutableArray<ConditionSyntax> Operands, TextSpan Span);

    public sealed record NotConditionSyntax(ConditionSyntax Operand, TextSpan Span);

    /// <param name="Keyword">in, at or to.</param>
    /// <param name="Operand">Everything after the keyword in its line and body.</param>
    public sealed record LocateConditionSyntax(Token Keyword, ConditionSyntax Operand, TextSpan Span);

    public sealed record SelectorReferenceSyntax(Token Name, TextSpan Span);

    /// <summary>A dotted name, maybe with wildcards.</summary>
    public sealed record PatternConditionSyntax(PatternSyntax Pattern, TextSpan Span);

    /// <summary>`is SymbolRef`, or a C# type keyword such as `bool`.</summary>
    public sealed record IsConditionSyntax(TypeRefSyntax Symbol, TextSpan Span);

    /// <summary>
    /// A symbol kind, a bare modifier, `nested` or `any`. "local function" is one
    /// keyword here.
    /// </summary>
    public sealed record KeywordConditionSyntax(string Keyword, TextSpan Span);

    /// <param name="Keyword">derives, implements or returns.</param>
    public sealed record RelationConditionSyntax(Token Keyword, ConditionSyntax Operand, TextSpan Span);

    /// <param name="Contains">`parameters contains (…)`; otherwise the list is exact.</param>
    public sealed record ParametersConditionSyntax(bool Contains, ImmutableArray<TypeRefSyntax> Types, TextSpan Span);

    public sealed record AssemblyConditionSyntax(PatternSyntax Name, TextSpan Span);

    public sealed record AttributeConditionSyntax(TypeRefSyntax Attribute, TextSpan Span);

    /// <summary>`modifier M`: the keyword as written in the declaration.</summary>
    public sealed record ModifierConditionSyntax(Token Modifier, TextSpan Span);

    /// <param name="Keyword">prefix, suffix, case or word.</param>
    /// <param name="Values">Strings for prefix, suffix and word; the case keyword for case.</param>
    public sealed record NameTestSyntax(Token Keyword, ImmutableArray<Token> Values, TextSpan Span);

    public sealed record FileConditionSyntax(Token Glob, TextSpan Span);

    public sealed record CustomConditionSyntax(Token Method, TextSpan Span);

    /// <summary>
    /// A line of conditions that didn't parse; its error is already reported. A
    /// condition holding one can't be bound, and says nothing more about it.
    /// </summary>
    public sealed record ErrorConditionSyntax(TextSpan Span);

    // ---------------------------------------------------------------- type references

    /// <summary>Pattern or AssemblyName: dotted parts, each a name or a wildcard.</summary>
    public sealed record PatternSyntax(ImmutableArray<PatternPartSyntax> Parts, TextSpan Span)
    {
        public bool HasWildcards => Parts.Any(p => p.Wildcard != null);

        /// <summary>The pattern as a symbol reference; null when it has wildcards.</summary>
        public TypeRefSyntax? AsTypeRef() =>
            HasWildcards ? null : new TypeRefSyntax(Parts.Select(p => p.Name!).ToImmutableArray(), Span);

        public override string ToString() => string.Join(".", Parts.Select(p => p.ToString()));
    }

    /// <summary>Exactly one of Name and Wildcard (`*` or `**`) is set.</summary>
    public sealed record PatternPartSyntax(NamePartSyntax? Name, Token? Wildcard, TextSpan Span)
    {
        public override string ToString() => Wildcard?.Text ?? Name!.ToString();
    }

    public sealed record TypeRefSyntax(ImmutableArray<NamePartSyntax> Parts, TextSpan Span)
    {
        public override string ToString() => string.Join(".", Parts.Select(p => p.ToString()));
    }

    /// <param name="OpenArity">Arity of an open generic suffix (`&lt;,&gt;` is 2); 0 otherwise.</param>
    /// <param name="Arguments">Type arguments of a closed generic suffix.</param>
    public sealed record NamePartSyntax(
        Token Name,
        int OpenArity,
        ImmutableArray<TypeRefSyntax> Arguments,
        TextSpan Span)
    {
        public override string ToString() =>
            OpenArity > 0 ? $"{Name.Text}<{new string(',', OpenArity - 1)}>"
            : Arguments.Length > 0 ? $"{Name.Text}<{string.Join(", ", Arguments)}>"
            : Name.Text;
    }
}
