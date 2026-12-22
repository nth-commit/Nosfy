using System.Collections.Immutable;
using System.Linq;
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

    /// <summary>What a node that binds on its own binds to: the file, a selector's or a typeset's condition, or a rule.</summary>
    public union BoundItem(BoundRuleSet, BoundPredicate, BoundRule);

    /// <param name="Selectors">Every selector and typeset, each after the selectors and typesets it refers to.</param>
    /// <param name="Assemblies">The file's `assembly` items, in file order.</param>
    /// <param name="Provided">The names the analyzer checks when it runs on the assembly that provides them.</param>
    public sealed record BoundRuleSet(
        string Namespace,
        string ClassName,
        ImmutableArray<BoundSelector> Selectors,
        ImmutableArray<BoundRule> Rules,
        BoundExamples Examples,
        ImmutableArray<BoundAssembly> Assemblies,
        ImmutableArray<BoundProvidedName> Provided);

    /// <summary>`assembly "Name"`: a project the rules run on, and the names its source declares.</summary>
    public sealed record BoundAssembly(string Name, ImmutableArray<BoundProvides> Provides)
    {
        /// <summary>
        /// The assembly that provides <paramref name="reference"/>, a name in metadata form: the one
        /// with the exact name, or else the longest name that <paramref name="reference"/> is under.
        /// Null when there is none.
        /// </summary>
        public static BoundAssembly? Providing(ImmutableArray<BoundAssembly> assemblies, string reference) =>
            assemblies
                .SelectMany(assembly => assembly.Provides.Select(provides => (Assembly: assembly, Provides: provides)))
                .Where(line => line.Provides.Covers(reference))
                .OrderByDescending(line => line.Provides.Name.Length)
                .ThenBy(line => line.Provides.EveryArity)
                .ThenBy(line => line.Provides.Below)
                .Select(line => line.Assembly)
                .FirstOrDefault();

        /// <summary>
        /// The assembly that provides the attribute type <paramref name="reference"/> names, which
        /// may leave out the "Attribute" suffix as C# lets `[X]` do: the one providing the name as
        /// written, or else the name with the suffix.
        /// </summary>
        public static BoundAssembly? ProvidingAttribute(ImmutableArray<BoundAssembly> assemblies, string reference) =>
            Providing(assemblies, reference)
            ?? (reference.EndsWith("Attribute", System.StringComparison.Ordinal) || reference.Contains("`") ? null : Providing(assemblies, reference + "Attribute"));

        /// <summary>
        /// The only assembly that can declare what a pattern matches: the one that provides
        /// everything under the names before the pattern's first wildcard. Null when there is
        /// none, or when another assembly provides a name under them.
        /// </summary>
        public static BoundAssembly? ProvidingAll(ImmutableArray<BoundAssembly> assemblies, string pattern)
        {
            var under = string.Join(".", pattern.Split('.').TakeWhile(part => part != "*" && part != "**"));
            return Providing(assemblies, under + ".*") is { } owner
                && !assemblies.Any(other => other != owner && other.Provides.Any(provides => provides.Name.StartsWith(under + ".", System.StringComparison.Ordinal)))
                ? owner
                : null;
        }
    }

    /// <summary>`provides N` or `provides N.**`, where N's last part may be `X&lt;..&gt;` for every arity of X.</summary>
    /// <param name="Name">N in metadata form, as for <see cref="BoundSymbolPredicate.Reference"/>: <c>Contoso.IHandler`*</c> for <c>Contoso.IHandler&lt;..&gt;</c>.</param>
    /// <param name="Below">Whether the line covers every name under N too.</param>
    /// <param name="Span">Where the name is written in the rules file.</param>
    public sealed record BoundProvides(string Name, bool Below, TextSpan Span)
    {
        /// <summary>Whether N ends in `X&lt;..&gt;`, which covers X at every arity, none included.</summary>
        public bool EveryArity => Name.EndsWith("`" + ReferenceBinder.AnyArity, System.StringComparison.Ordinal);

        public bool Covers(string reference)
        {
            if (!EveryArity)
            {
                return reference == Name || (Below && reference.StartsWith(Name + ".", System.StringComparison.Ordinal));
            }

            // X, X`k or X`* in the same place, then the end or, for '.**', a name under it.
            var stem = Name.Substring(0, Name.Length - 1 - ReferenceBinder.AnyArity.Length);
            if (!reference.StartsWith(stem, System.StringComparison.Ordinal))
            {
                return false;
            }

            var rest = reference.Substring(stem.Length);
            if (rest.StartsWith("`", System.StringComparison.Ordinal))
            {
                var end = rest.IndexOf('.');
                var arity = end < 0 ? rest.Substring(1) : rest.Substring(1, end - 1);
                if (arity != ReferenceBinder.AnyArity && !(arity.Length > 0 && arity.All(char.IsDigit)))
                {
                    return false;
                }

                rest = end < 0 ? "" : rest.Substring(end);
            }

            return rest.Length == 0 || (Below && rest.StartsWith(".", System.StringComparison.Ordinal));
        }

        public override string ToString() => Below ? Name + ".**" : Name;
    }

    /// <summary>A name that the source of the assembly <paramref name="Assembly"/> must declare, or a pattern that must match something it declares.</summary>
    /// <param name="Position">Where the rules file first writes the name.</param>
    /// <param name="Written">For an overload, the name and its lists as the rules file writes them.</param>
    /// <param name="Lists">For an overload, its parameter lists in the engine's encoding.</param>
    public sealed record BoundProvidedName(string Assembly, string Reference, BoundNameKind Kind, LinePosition Position, string? Written = null, string[][]? Lists = null);

    /// <summary>
    /// `selector Name` or `typeset Name`: a named condition that rules, selectors and typesets
    /// share. A typeset's condition is its type test, and the generated analyzer holds it as it
    /// holds a selector's.
    /// </summary>
    /// <param name="Typeset">Whether it is a typeset.</param>
    public sealed record BoundSelector(string Name, BoundPredicate Condition, bool Typeset = false);

    /// <summary>How the examples compile. The emitter ignores it; the example runner uses it.</summary>
    /// <param name="Target">A member of <see cref="TargetFrameworks.Supported"/>.</param>
    /// <param name="Frameworks">In file order, each name once.</param>
    /// <param name="Packages">In file order, each ID once.</param>
    /// <param name="Preludes">In file order.</param>
    public sealed record BoundExamples(string Target, ImmutableArray<BoundFramework> Frameworks, ImmutableArray<BoundPackage> Packages, ImmutableArray<BoundPrelude> Preludes);

    /// <summary>`framework "Name"`: a shared framework whose reference assemblies the examples compile against, beside the target's.</summary>
    /// <param name="Name">A member of <see cref="SharedFrameworks.Supported"/>.</param>
    /// <param name="Span">The `framework` line in the rules file.</param>
    public sealed record BoundFramework(string Name, TextSpan Span);

    /// <summary>`package "Id" "Version"`: a NuGet package the examples compile against.</summary>
    /// <param name="Span">The `package` line in the rules file.</param>
    public sealed record BoundPackage(string Id, string Version, TextSpan Span);

    /// <param name="AssemblyName">Null for a prelude compiled into every example.</param>
    /// <param name="Code">The code block's content.</param>
    /// <param name="CodeSpan">The code block token's span in the rules file, fences included.</param>
    public sealed record BoundPrelude(string? AssemblyName, string Code, TextSpan CodeSpan);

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
    /// A string.Format pattern over the diagnostic's slots: {0} the symbol, declaration or type
    /// converted from, {1} the attribute, modifier, name, file or type converted to, {2} the
    /// member around the occurrence, {3} the rule ID, {4} the name or file a `require` expects,
    /// {5} the simple name, then from {6} the effect's type variables, in the order of
    /// <see cref="BoundRequireRelation.Variables"/>.
    /// The case's `message`, or else the rule's.
    /// </param>
    /// <param name="Fixes">The case's `fix` lines, in order.</param>
    public sealed record BoundCase(string MessageFormat, BoundEffect Effect, ImmutableArray<BoundFix> Fixes);

    /// <summary>A `fix`: one code action.</summary>
    /// <param name="TitleFormat">The code action's title, with placeholders numbered as in MessageFormat.</param>
    public sealed record BoundFix(string TitleFormat, BoundFixAction Action);

    public union BoundFixAction(BoundDerivedFix, BoundSubstituteFix, BoundRenameFix, BoundAddAttributeFix, BoundRemoveAttributeFix, BoundModifierFix, BoundSequenceFix, BoundCustomFix);

    /// <summary>
    /// `add` with C#: the attribute list's C#, as a format with {0} for {name}, and where it goes:
    /// a FixPlace member's name.
    /// </summary>
    public sealed record BoundAddAttributeFix(string Attribute, string Place);

    /// <summary>`remove attribute=A`: each A on the declaration at Place, a FixPlace member's name.</summary>
    public sealed record BoundRemoveAttributeFix(BoundAttributeType Attribute, string Place);

    /// <summary>`add M` or `remove M`: the keyword, on the declaration at Place, a FixPlace member's name.</summary>
    public sealed record BoundModifierFix(string Keyword, bool Add, string Place);

    /// <summary>`substitute "T"` on a rule that flags declarations: the new name, as a format with {0} for the current one.</summary>
    public sealed record BoundRenameFix(string Format);

    /// <summary>A fix's several actions, applied in order as one code action.</summary>
    public sealed record BoundSequenceFix(ImmutableArray<BoundFixAction> Actions);

    /// <summary>
    /// `substitute T` on a rule that flags references: replace the flagged reference or conversion with C#, its TODO markers
    /// written, as a format with {0} for {name}, {1} for {symbol} and {2} for {member}.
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

    public union BoundEffect(BoundForbidUse, BoundForbidAttribute, BoundForbidModifier, BoundRequireModifier, BoundRequireAttribute, BoundForbidName, BoundRequireName, BoundForbidFile, BoundRequireFile, BoundForbidConversion, BoundRequireRelation, BoundDeclaredType, BoundForbidValue, BoundForbidNameof, BoundForbidStringContent, BoundForbidBase, BoundCounterpart, BoundForbidMultiple);

    /// <summary>`forbid reference X`: <paramref name="Target"/> tests the referenced symbol, with the clauses' tests of where the reference is, and the filters of its unindented `where` lines.</summary>
    public sealed record BoundForbidUse(BoundPredicate Target);

    /// <summary>
    /// `forbid conversion X to Y`: an expression whose type matches <paramref name="Source"/>,
    /// used as a type that matches <paramref name="Target"/> and doesn't match
    /// <paramref name="Source"/>. <paramref name="Occurrence"/> is everything the effect tests at
    /// the conversion: <paramref name="Source"/> and the clauses, over the type converted from.
    /// </summary>
    /// <param name="Source">X, with the filters of the unindented `where` lines: tests the type converted from, on its own.</param>
    /// <param name="Target">Y: tests the type converted to, on its own.</param>
    public sealed record BoundForbidConversion(BoundPredicate Source, BoundPredicate Target, BoundPredicate Occurrence);

    /// <summary>
    /// `forbid value C`: each value whose own type matches <paramref name="Type"/>, C with the
    /// unindented `where` filters, where <paramref name="Occurrence"/>, it and the clauses, holds.
    /// </summary>
    public sealed record BoundForbidValue(BoundPredicate Type, BoundPredicate Occurrence);

    /// <summary>`forbid nameof C`: each `nameof` that names a symbol <paramref name="Target"/> matches: C, the unindented `where` filters and the clauses.</summary>
    public sealed record BoundForbidNameof(BoundPredicate Target);

    /// <summary>
    /// `forbid string_content "G"`: each line of a string's contents that one of <paramref name="Globs"/>
    /// matches, where <paramref name="Occurrence"/> holds: the clauses and the unindented `where` lines.
    /// </summary>
    public sealed record BoundForbidStringContent(ImmutableArray<string> Globs, BoundPredicate Occurrence);

    /// <summary>
    /// `forbid attribute T`, where the occurrence is the attribute. <paramref name="Declaration"/>
    /// tests the declaration the attribute is attached to, and its `inside` starts at that declaration.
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
    /// `require base X`: each declaration that matches, and could have a base class or interface,
    /// has one, at any depth, that matches <paramref name="Type"/>.
    /// </summary>
    /// <param name="Type">X: tests each base type on its own.</param>
    /// <param name="Target">What {expected} prints: X in C# form when it is one name, otherwise X as written.</param>
    /// <param name="Variables">
    /// The effect's type variables, with their '$', as in "$T", in the order the tests first
    /// bind them; empty for none. X uses them, and {$T} prints the type each is bound to.
    /// </param>
    /// <param name="Bindings">The tests that bind <paramref name="Variables"/>, in order; empty for none.</param>
    /// <summary>`forbid base X`: a declaration with a base class or interface, at any depth, that matches <paramref name="Type"/>.</summary>
    public sealed record BoundForbidBase(BoundPredicate Type, BoundPredicate Declaration);

    /// <summary>
    /// `require counterpart C` and `forbid counterpart C`, with `of $T`: a counterpart is a type
    /// with a base class or interface matching <paramref name="Type"/>, at any depth, which binds
    /// <paramref name="Variable"/>; it belongs to the declaration of the type the variable binds to.
    /// </summary>
    /// <param name="Reference">C's reference, as for <see cref="BoundSymbolPredicate.Reference"/>, with the variable as written.</param>
    /// <param name="Expected">C as written, which {expected} prints.</param>
    /// <param name="Counterpart">The unindented `where` lines, which test the counterpart.</param>
    /// <param name="Owner">The `where` lines under `of`, which test the declaration it belongs to.</param>
    public sealed record BoundCounterpart(bool Require, string Variable, string Reference, string Expected, BoundPredicate Type, BoundPredicate Counterpart, BoundPredicate Owner);

    /// <summary>
    /// `forbid multiple D`: two or more source declarations that match <paramref name="Declaration"/>,
    /// in one group. Without `by`, the assembly is one group. `by base=C` groups by the types C's
    /// <paramref name="Variables"/> bind to; `by P` by the constant value of the property P.
    /// </summary>
    /// <param name="Declaration">The operand and the unindented `where` lines.</param>
    /// <param name="KeyType">C as a test, for the names it needs; null without a `by base=`.</param>
    /// <param name="KeyReference">C's reference, with the variables as written; null without a `by base=`.</param>
    /// <param name="Variables">C's type variables, in the order they are written; empty without a `by base=`.</param>
    /// <param name="Property">P's name; null without a `by P`.</param>
    /// <param name="PropertySpan">Where P is written, for the example runner.</param>
    public sealed record BoundForbidMultiple(BoundPredicate Declaration, BoundPredicate? KeyType, string? KeyReference, ImmutableArray<string> Variables, string? Property, Microsoft.CodeAnalysis.Text.TextSpan PropertySpan);

    public sealed record BoundRequireRelation(BoundPredicate Type, string Target, BoundPredicate Declaration, ImmutableArray<string> Variables, ImmutableArray<BoundTypeBinding> Bindings);

    /// <summary>
    /// A filter whose type arguments bind type variables. `base=N`, in a `where` of a `require
    /// base=`'s `on` or of a typeset's scan: each construction of N among the declaration's base
    /// classes and interfaces binds them to its type arguments. `type=N` and `return=N`, in a scan:
    /// the type the declaration holds or returns, when it is a construction of N.
    /// </summary>
    /// <param name="Reference">N, as for <see cref="BoundSymbolPredicate.Reference"/>, with its variables as written, as in "Contoso.IValidator`1[$T]".</param>
    public sealed record BoundTypeBinding(string Reference, BoundRelation Relation = BoundRelation.Base);

    /// <summary>
    /// `forbid` with name tests: the name of each declaration that matches, whose author chooses
    /// it, and that passes the tests.
    /// </summary>
    public sealed record BoundForbidName(BoundNameShape Name, BoundPredicate Declaration);

    /// <summary>
    /// `forbid type C` or `require type C`, and `return C`: the type a declaration holds or
    /// returns, at the type as written. <paramref name="Target"/> is C as written, for {expected}.
    /// </summary>
    public sealed record BoundDeclaredType(BoundPredicate Type, bool Returns, bool Require, string Target, BoundPredicate Declaration);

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
    /// <param name="Cases">The capitalization's alternatives, each a Nosfy.Engine.NameCase member name; empty for no `capitalization`.</param>
    /// <param name="Words">The word's alternatives; empty for no `word`.</param>
    public sealed record BoundNameShape(ImmutableArray<string> Prefixes, ImmutableArray<string> Suffixes, ImmutableArray<string> Cases, ImmutableArray<string> Words, ImmutableArray<string> Names);

    /// <summary>An attribute type's name, which may leave out the "Attribute" suffix.</summary>
    /// <param name="Reference">As for <see cref="BoundSymbolPredicate.Reference"/>.</param>
    /// <param name="Derived">Whether it is written `any(A)`, so the attributes deriving from A count too.</param>
    public sealed record BoundAttributeType(string Reference, TextSpan Span, bool Derived = false)
    {
        /// <summary>The reference as the engine's attribute effects and fixes take it: after "+" when <see cref="Derived"/>.</summary>
        public string Encoded => (Derived ? "+" : "") + Reference;
    }

    /// <summary>
    /// A test over a symbol. A `reference`'s tests test the referenced symbol, and `inside` tests
    /// the declarations around the occurrence. Selectors and the values of `base=`, `return=`,
    /// `declared_in=` and `via` test a symbol on its own.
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
        BoundDeclaredInPredicate,
        BoundGlobPredicate,
        BoundAttributePredicate,
        BoundAttributeTypePredicate,
        BoundCustomPredicate,
        BoundParametersPredicate,
        BoundModifierPredicate,
        BoundNamePredicate,
        BoundFilePredicate,
        BoundExpressionPredicate,
        BoundViaPredicate,
        BoundScanPredicate);

    /// <summary>A name: a namespace, a type and its constructions, or a member, its overrides and its implementations.</summary>
    /// <param name="Reference">
    /// Dotted metadata-style name, e.g. "System.Collections.Generic.List`1", with any
    /// `alias` already expanded.
    /// </param>
    /// <param name="Span">Where the reference is written in the rules file.</param>
    /// <param name="Arguments">
    /// The names its type arguments mention, nested ones included, each of which must be a type.
    /// The reference carries the arguments themselves, as in "Contoso.IHandler`2[Contoso.Command,_]",
    /// where "_" is any type, and each argument is a type test as for <see cref="BoundTypeName.Reference"/>.
    /// </param>
    public sealed record BoundSymbolPredicate(string Reference, TextSpan Span, ImmutableArray<BoundName> Arguments);

    public sealed record BoundOrPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundAndPredicate(ImmutableArray<BoundPredicate> Operands);

    public sealed record BoundNotPredicate(BoundPredicate Operand);

    /// <summary>A symbol kind (`class`, `local_function`), a bare modifier (`static`), `nested` or `any`.</summary>
    public sealed record BoundKeywordPredicate(string Keyword);

    /// <summary>A reference to a selector or a typeset, by name.</summary>
    /// <param name="Span">Where the reference is written in the rules file.</param>
    public sealed record BoundSelectorPredicate(string Name, TextSpan Span);

    public enum BoundRelation
    {
        /// <summary>A base class or interface, at any depth, matches the operand.</summary>
        Base,

        /// <summary>`return=`: the return type of a method, local function or delegate matches the operand.</summary>
        Returns,

        /// <summary>`type=`: the type of a property, field, parameter, local or event matches the operand.</summary>
        ValueType,
    }

    /// <param name="Span">Where the filter is written, for errors; empty for a relation the compiler makes.</param>
    /// <param name="Value">The filter's value as written, for errors.</param>
    public sealed record BoundRelationPredicate(BoundRelation Relation, BoundPredicate Operand, TextSpan Span = default, string? Value = null);

    /// <summary>`inside P`: a declaration around the occurrence, the one it is in included, matches the operand. `not inside P` is its negation.</summary>
    public sealed record BoundInPredicate(BoundPredicate Operand);

    /// <summary>`declared_in=P`: a declaration around the symbol, the symbol itself not included, matches the operand.</summary>
    public sealed record BoundDeclaredInPredicate(BoundPredicate Operand);

    /// <summary>A dotted pattern with wildcards, matched against fully qualified names.</summary>
    /// <param name="Parts">Each a name ("IHandler`2" for an open generic), "*" or "**".</param>
    /// <param name="Span">Where the pattern is written in the rules file.</param>
    public sealed record BoundGlobPredicate(ImmutableArray<string> Parts, TextSpan Span);

    /// <summary>`attribute=T`: the declaration has an attribute whose type <paramref name="Type"/> matches.</summary>
    public sealed record BoundAttributePredicate(BoundPredicate Type);

    /// <summary>An attribute's name in `attribute=`: the attribute type it names, exactly.</summary>
    public sealed record BoundAttributeTypePredicate(BoundAttributeType Attribute);

    /// <summary>
    /// A parameter list, as in `M(string)` or `parameters=(.., T, ..)`: a method or indexer whose
    /// parameter types match the pattern in order.
    /// </summary>
    /// <param name="Pattern">Each a type test, or null for `..`, any run of parameters.</param>
    public sealed record BoundParametersPredicate(ImmutableArray<BoundTypeName?> Pattern);

    /// <summary>A type test, as in a parameter list.</summary>
    /// <param name="Reference">
    /// The test in the engine's encoding, as for a type argument: a name as for
    /// <see cref="BoundSymbolPredicate.Reference"/>, "_", or alternatives joined by "|", each of
    /// which may be "+(T)" for any(T), "^(T)" for base(T), "!(T)" for not(T) or "#kind".
    /// </param>
    /// <param name="Arguments">The names the test mentions, each of which must be a type.</param>
    public sealed record BoundTypeName(string Reference, TextSpan Span, ImmutableArray<BoundName> Arguments);

    /// <summary>`custom=Name`: a static method on the generated analyzer's partial class.</summary>
    /// <param name="Form">How the method is called, by its signature.</param>
    /// <param name="Span">Where the method's name is written in the rules file.</param>
    public sealed record BoundCustomPredicate(string Method, CustomForm Form, TextSpan Span);

    /// <summary>`modifier=M` as a test: a declaration of the symbol spells the keyword.</summary>
    public sealed record BoundModifierPredicate(string Keyword);

    /// <summary>Name tests as a test: the symbol's simple name passes them.</summary>
    public sealed record BoundNamePredicate(BoundNameShape Shape);

    /// <summary>`file="G"` as a test: a declaration of the symbol is in a document whose name matches.</summary>
    /// <param name="Glob">`*` and `?` wildcards, and {name} for the symbol's simple name.</param>
    public sealed record BoundFilePredicate(string Glob);

    /// <summary>
    /// `inside expression`: the occurrence is inside a lambda that C# converts to an expression
    /// tree, or inside a lambda nested in one. Only a reference or a conversion has a place to test.
    /// </summary>
    public sealed record BoundExpressionPredicate
    {
        public static readonly BoundExpressionPredicate Instance = new BoundExpressionPredicate();
    }

    /// <summary>
    /// `via M`: a conversion's or reference's value is passed to a method, constructor, indexer or
    /// delegate matching <paramref name="Method"/>, an extension method's receiver included. A
    /// value that isn't an argument, as in an assignment or a return, goes via nothing.
    /// </summary>
    /// <param name="Method">Tests the receiving member on its own.</param>
    public sealed record BoundViaPredicate(BoundPredicate Method);

    /// <summary>
    /// A typeset's scan, `typeset Name = $T` with `on` lines under it: a type whose definition
    /// <paramref name="Variable"/> binds to, in a declaration of the compilation or of an assembly
    /// it references that one of <paramref name="Lines"/> holds for. It is a typeset's whole
    /// condition, and only analysis finds its members.
    /// </summary>
    /// <param name="Variable">With its '$', as in "$T".</param>
    /// <param name="Shareable">
    /// Whether what the lines find in a referenced assembly depends on that assembly alone: they
    /// call no `custom` method and use no other scan, through selectors and typesets too.
    /// </param>
    public sealed record BoundScanPredicate(string Variable, ImmutableArray<BoundScanLine> Lines, bool Shareable);

    /// <summary>One `on` line of a scan, with the `where` lines under it.</summary>
    /// <param name="Declaration">The `on` line and its `where` lines, each type variable as `_`.</param>
    /// <param name="Bindings">The `type=`, `return=` and `base=` filters that bind the variables.</param>
    /// <param name="Requires">
    /// Groups of type names, as for <see cref="BoundSymbolPredicate.Reference"/>, from filters
    /// that must hold: an assembly that doesn't reach one type's assembly of each group can't
    /// declare a match, and the scan skips it.
    /// </param>
    public sealed record BoundScanLine(BoundPredicate Declaration, ImmutableArray<BoundTypeBinding> Bindings, ImmutableArray<ImmutableArray<string>> Requires);
}
