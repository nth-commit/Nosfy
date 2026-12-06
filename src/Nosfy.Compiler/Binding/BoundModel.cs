using System.Collections.Immutable;
using Microsoft.CodeAnalysis.Text;

// The checked form of a rule set: the features the compiler can generate code
// for, and what the example runner needs to check them. The binder produces it
// from the syntax tree; the emitter turns it into C#. Each union grows a case as
// the compiler learns a feature.

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// What the caller gives a file's binding from outside the text. The file's name, without its
    /// extension, is <paramref name="ClassName"/>.
    /// </summary>
    /// <param name="ClassName">The generated analyzer's class name: the rules file's name without its extension.</param>
    /// <param name="Customs">
    /// The methods in the rules project that `custom` may call. Without it, `custom` conditions
    /// bind unchecked, as `static bool Name(ISymbol symbol)`.
    /// </param>
    /// <param name="RootNamespace">The rules project's RootNamespace: the namespace of a file without a `namespace` line.</param>
    /// <param name="Source">The rules file's text, so a C# error in a template is reported where it is in the template.</param>
    public sealed record BindOptions(string ClassName, CustomMethods? Customs = null, string? RootNamespace = null, SourceText? Source = null);

    /// <summary>What a node that binds on its own binds to: the file, a selector's condition, or a rule.</summary>
    public union BoundItem(BoundRuleSet, BoundPredicate, BoundRule);

    /// <param name="Selectors">Every selector, each after the selectors it refers to.</param>
    public sealed record BoundRuleSet(
        string Namespace,
        string ClassName,
        ImmutableArray<BoundSelector> Selectors,
        ImmutableArray<BoundRule> Rules,
        BoundExamples Examples);

    /// <summary>`selector Name`: a named condition that rules and other selectors share.</summary>
    public sealed record BoundSelector(string Name, BoundPredicate Condition);

    /// <summary>How the examples compile. The emitter ignores it; the example runner uses it.</summary>
    /// <param name="Target">A member of <see cref="TargetFrameworks.Supported"/>.</param>
    /// <param name="Packages">In file order, each ID once.</param>
    /// <param name="Preludes">In file order.</param>
    public sealed record BoundExamples(string Target, ImmutableArray<BoundPackage> Packages, ImmutableArray<BoundPrelude> Preludes, ImmutableArray<BoundUsing> Usings);

    /// <summary>`package "Id" "Version"`: a NuGet package the examples compile against.</summary>
    /// <param name="Span">The `package` line in the rules file.</param>
    public sealed record BoundPackage(string Id, string Version, TextSpan Span);

    /// <param name="AssemblyName">Null for a prelude compiled into every example.</param>
    /// <param name="Code">The code block's content.</param>
    /// <param name="CodeSpan">The code block token's span in the rules file, fences included.</param>
    public sealed record BoundPrelude(string? AssemblyName, string Code, TextSpan CodeSpan);

    /// <param name="Alias">Null for a namespace import.</param>
    /// <param name="Name">The imported namespace, or the alias's namespace or type.</param>
    /// <param name="NameSpan">Where <paramref name="Name"/> is written in the rules file.</param>
    public sealed record BoundUsing(string? Alias, string Name, TextSpan NameSpan);

    /// <param name="Severity">A Microsoft.CodeAnalysis.DiagnosticSeverity member name.</param>
    /// <param name="Cases">
    /// The rule's checks, in the order they are tried: one for a rule without `case` blocks, or
    /// one per `case`.
    /// </param>
    public sealed record BoundRule(
        string Id,
        string Title,
        string Severity,
        string Category,
        string? Description,
        string? HelpLink,
        ImmutableArray<BoundCase> Cases)
    {
        /// <summary>Whether the rule is written with `case` blocks, which always number two or more.</summary>
        public bool HasCases => Cases.Length > 1;
    }

    /// <summary>One check of a rule. For each occurrence, the first case that matches reports it.</summary>
    /// <param name="MessageFormat">
    /// A string.Format pattern: {0} symbol, {1} target, {2} site, {3} rule, {4} expected. The
    /// case's `message`, or else the rule's.
    /// </param>
    /// <param name="Fixes">The case's `fix` lines, in order.</param>
    public sealed record BoundCase(string MessageFormat, BoundEffect Effect, ImmutableArray<BoundFix> Fixes);

    /// <summary>A `fix`: one code action.</summary>
    /// <param name="TitleFormat">The code action's title, with placeholders numbered as in MessageFormat.</param>
    public sealed record BoundFix(string TitleFormat, BoundFixAction Action);

    public union BoundFixAction(BoundDerivedFix, BoundSubstituteFix, BoundRenameFix, BoundAddAttributeFix, BoundRemoveAttributeFix, BoundModifierFix, BoundSequenceFix, BoundCustomFix);

    /// <summary>
    /// `add attribute "T"`: the attribute's C#, as a format with {0} for {name}, and where it goes:
    /// a FixPlace member's name.
    /// </summary>
    public sealed record BoundAddAttributeFix(string Attribute, string Place);

    /// <summary>`remove attribute A`: each A on the declaration at Place, a FixPlace member's name.</summary>
    public sealed record BoundRemoveAttributeFix(BoundAttributeType Attribute, string Place);

    /// <summary>`add M` or `remove M`: the keyword, on the declaration at Place, a FixPlace member's name.</summary>
    public sealed record BoundModifierFix(string Keyword, bool Add, string Place);

    /// <summary>`substitute T` on a rule that flags declarations: the new name, as a format with {0} for the current one.</summary>
    public sealed record BoundRenameFix(string Format);

    /// <summary>A fix's several actions, applied in order as one code action.</summary>
    public sealed record BoundSequenceFix(ImmutableArray<BoundFixAction> Actions);

    /// <summary>
    /// `substitute T`: replace the flagged reference with C#, its TODO markers written, as a format
    /// with {0} for {name}, {1} for {target} and {2} for {site}.
    /// </summary>
    public sealed record BoundSubstituteFix(string Code);

    /// <summary>
    /// A fix without actions, derived from the effect: remove a forbidden attribute or modifier,
    /// add a required one, rename to the required name or without a forbidden prefix or suffix,
    /// or rename the document to the required file name.
    /// </summary>
    public sealed record BoundDerivedFix(BoundEffect Effect);

    /// <summary>`custom Name`: a static method on the analyzer's partial class.</summary>
    public sealed record BoundCustomFix(string Method);

    public union BoundEffect(BoundForbidUse, BoundForbidAttribute, BoundForbidModifier, BoundRequireModifier, BoundRequireAttribute, BoundForbidName, BoundRequireName, BoundForbidFile, BoundRequireFile, BoundForbidConversion);

    /// <summary>
    /// `forbid Target`, where the occurrence is a reference. A `restrict` lowers to this too:
    /// `restrict X to P` is `forbid X` where neither P nor X holds around the reference.
    /// </summary>
    public sealed record BoundForbidUse(BoundPredicate Target);

    /// <summary>
    /// `forbid X as Y`, where the occurrence is a conversion: an expression whose type matches
    /// <paramref name="Source"/>, used as a type that matches <paramref name="Target"/> and doesn't
    /// match <paramref name="Source"/>. <paramref name="Occurrence"/> is everything the effect
    /// tests at the conversion: <paramref name="Source"/>, the effect's other conditions and its
    /// `in` or `to`, over the type converted from. A `restrict` lowers to this too.
    /// </summary>
    /// <param name="Source">X: tests the type converted from, on its own.</param>
    /// <param name="Target">Y: tests the type converted to, on its own.</param>
    public sealed record BoundForbidConversion(BoundPredicate Source, BoundPredicate Target, BoundPredicate Occurrence);

    /// <summary>
    /// `forbid attribute T`, where the occurrence is the attribute. <paramref name="Declaration"/>
    /// tests the declaration the attribute is attached to, and its `in` starts at that declaration.
    /// </summary>
    public sealed record BoundForbidAttribute(BoundAttributeType Attribute, BoundPredicate Declaration);

    /// <summary>
    /// `forbid modifier M`, where the occurrence is the keyword as written. <paramref name="Declaration"/>
    /// tests the declaration that spells it.
    /// </summary>
    public sealed record BoundForbidModifier(string Keyword, BoundPredicate Declaration);

    /// <summary>`require modifier M`: each declaration that matches, and could spell the keyword, spells it.</summary>
    public sealed record BoundRequireModifier(string Keyword, BoundPredicate Declaration);

    /// <summary>`require attribute T`: each declaration that matches, and could carry the attribute, has it.</summary>
    public sealed record BoundRequireAttribute(BoundAttributeType Attribute, BoundPredicate Declaration);

    /// <summary>
    /// `forbid` with name tests: the name of each declaration that matches, whose author chooses
    /// it, and that passes the tests.
    /// </summary>
    public sealed record BoundForbidName(BoundNameShape Name, BoundPredicate Declaration);

    /// <summary>
    /// `require` with name tests: each declaration that matches, and whose author chooses its
    /// name, has a name that passes the tests.
    /// </summary>
    public sealed record BoundRequireName(BoundNameShape Name, BoundPredicate Declaration);

    /// <summary>
    /// `forbid file "G"`: each declaration of a top-level type that matches, in a document whose
    /// name matches the glob.
    /// </summary>
    public sealed record BoundForbidFile(string Glob, BoundPredicate Declaration);

    /// <summary>
    /// `require file "G"`: each top-level type that matches has a declaration in a document whose
    /// name matches the glob, which has no wildcards.
    /// </summary>
    public sealed record BoundRequireFile(string Glob, BoundPredicate Declaration);

    /// <summary>Name tests side by side, joined: each kind at most once.</summary>
    /// <param name="Prefixes">The prefix's alternatives; empty for no `prefix`.</param>
    /// <param name="Suffixes">The suffix's alternatives; empty for no `suffix`.</param>
    /// <param name="Case">A Nosfy.Engine.NameCase member name.</param>
    /// <param name="Words">The word's alternatives; empty for no `word`.</param>
    public sealed record BoundNameShape(ImmutableArray<string> Prefixes, ImmutableArray<string> Suffixes, string Case, ImmutableArray<string> Words);

    /// <summary>An attribute type's name, which may leave out the "Attribute" suffix.</summary>
    /// <param name="Reference">As for <see cref="BoundSymbolPredicate.Reference"/>.</param>
    /// <param name="Imports">As for <see cref="BoundSymbolPredicate.Imports"/>.</param>
    public sealed record BoundAttributeType(string Reference, ImmutableArray<string> Imports, TextSpan Span);

    /// <summary>
    /// A test over a symbol. Effect conditions test the referenced symbol, except under `in`,
    /// which tests the declarations around the reference. Selectors and the operands of
    /// relations test a symbol on its own, so `in` there tests the declarations around it.
    /// </summary>
    public union BoundPredicate(
        BoundSymbolPredicate,
        BoundOrPredicate,
        BoundAndPredicate,
        BoundNotPredicate,
        BoundKeywordPredicate,
        BoundSelectorPredicate,
        BoundRelationPredicate,
        BoundInPredicate,
        BoundGlobPredicate,
        BoundAttributePredicate,
        BoundCustomPredicate,
        BoundParametersPredicate,
        BoundModifierPredicate,
        BoundNamePredicate,
        BoundFilePredicate,
        BoundExpressionPredicate,
        BoundViaPredicate);

    /// <summary>A name: a namespace, a type and the types deriving from it, or a member and its overrides.</summary>
    /// <param name="Reference">
    /// Dotted metadata-style name, e.g. "System.Collections.Generic.List`1", with any
    /// `using` alias already expanded.
    /// </param>
    /// <param name="Imports">
    /// Namespaces from `using` directives, searched in order when <paramref name="Reference"/>
    /// doesn't resolve as written. Empty when the reference starts with an alias.
    /// </param>
    /// <param name="Span">Where the reference is written in the rules file.</param>
    public sealed record BoundSymbolPredicate(string Reference, ImmutableArray<string> Imports, TextSpan Span);

    public sealed record BoundOrPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundAndPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundNotPredicate(BoundPredicate Operand);

    /// <summary>A symbol kind (`class`, `local_function`), a bare modifier (`static`), `nested` or `any`.</summary>
    public sealed record BoundKeywordPredicate(string Keyword);

    /// <summary>A reference to a selector, by name.</summary>
    /// <param name="Span">Where the reference is written in the rules file.</param>
    public sealed record BoundSelectorPredicate(string Name, TextSpan Span);

    public enum BoundRelation
    {
        /// <summary>A strict base class matches the operand.</summary>
        Derives,

        /// <summary>An interface the type implements, directly or not, matches the operand.</summary>
        Implements,

        /// <summary>The return type, or the type of a property, field, parameter or local, matches the operand.</summary>
        Returns,
    }

    public sealed record BoundRelationPredicate(BoundRelation Relation, BoundPredicate Operand);

    /// <summary>`in P`: a declaration around the symbol or reference matches the operand.</summary>
    public sealed record BoundInPredicate(BoundPredicate Operand);

    /// <summary>A dotted pattern with wildcards, matched against fully qualified names.</summary>
    /// <param name="Parts">Each a name ("IHandler`2" for an open generic), "*" or "**".</param>
    public sealed record BoundGlobPredicate(ImmutableArray<string> Parts);

    /// <summary>`attribute T`: the declaration has an attribute of type T, or of a type deriving from it.</summary>
    public sealed record BoundAttributePredicate(BoundAttributeType Attribute);

    /// <summary>
    /// `parameters (T, …)`: a method or indexer with exactly these parameter types, in order;
    /// with <paramref name="Contains"/>, `parameters contains (T, …)`, each of them among its
    /// parameter types.
    /// </summary>
    public sealed record BoundParametersPredicate(bool Contains, ImmutableArray<BoundTypeName> Types);

    /// <summary>A type's name, as in a parameter list.</summary>
    /// <param name="Reference">As for <see cref="BoundSymbolPredicate.Reference"/>.</param>
    /// <param name="Imports">As for <see cref="BoundSymbolPredicate.Imports"/>.</param>
    public sealed record BoundTypeName(string Reference, ImmutableArray<string> Imports, TextSpan Span);

    /// <summary>`custom Name`: a static method on the generated analyzer's partial class.</summary>
    /// <param name="Form">How the method is called, by its signature.</param>
    /// <param name="Span">Where the method's name is written in the rules file.</param>
    public sealed record BoundCustomPredicate(string Method, CustomForm Form, TextSpan Span);

    /// <summary>`modifier M` as a test: a declaration of the symbol spells the keyword.</summary>
    public sealed record BoundModifierPredicate(string Keyword);

    /// <summary>Name tests as a test: the symbol's simple name passes them.</summary>
    public sealed record BoundNamePredicate(BoundNameShape Shape);

    /// <summary>`file "G"` as a test: a declaration of the symbol is in a document whose name matches.</summary>
    /// <param name="Glob">`*` and `?` wildcards, and {name} for the symbol's simple name.</param>
    public sealed record BoundFilePredicate(string Glob);

    /// <summary>
    /// `expression`: the occurrence is inside a lambda that C# converts to an expression tree, or
    /// inside a lambda nested in one. Only a reference or a conversion has a place to test.
    /// </summary>
    public sealed record BoundExpressionPredicate
    {
        public static readonly BoundExpressionPredicate Instance = new BoundExpressionPredicate();
    }

    /// <summary>
    /// `via M`: a conversion's value is passed to a method, constructor, indexer or delegate
    /// matching <paramref name="Method"/>, an extension method's receiver included. A conversion
    /// that isn't an argument, as in an assignment or a return, goes via nothing.
    /// </summary>
    /// <param name="Method">Tests the receiving member on its own.</param>
    public sealed record BoundViaPredicate(BoundPredicate Method);
}
