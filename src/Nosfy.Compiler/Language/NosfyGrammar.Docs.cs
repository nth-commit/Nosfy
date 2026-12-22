namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// What each part of the syntax tree means in the language: remarks on the views
    /// <see cref="NosfyGrammar"/>'s generator writes. The compiler joins them to the summary
    /// the generator writes, which quotes the production. The grammar itself is in
    /// nosfy.ebnf, and the language's docs are in docs/.
    /// </summary>
    public static partial class NosfyGrammar
    {
        /// <remarks>
        /// One token. Content runs until the first line whose only
        /// non-whitespace text is ```. The closing fence's indentation
        /// (FenceIndent) is stripped from every content line, like a
        /// C# raw string literal.
        /// </remarks>
        public sealed partial class CodeBlockToken
        {
        }

        /// <remarks>
        /// One token: C# between backticks, on one line. The text a
        /// <c>substitute</c> writes; see Template.
        /// </remarks>
        public sealed partial class InlineCodeToken
        {
        }

        /// <remarks>
        /// An <c>access=</c> value: the accessibility C# works out for a
        /// declaration, defaults included, so a field without a keyword is
        /// <c>private</c>. Each value is that accessibility alone, so
        /// <c>access=internal</c> doesn't hold for <c>protected internal</c>;
        /// that one is <c>access=protected_internal</c>.
        /// </remarks>
        public sealed partial class AccessSyntax
        {
        }

        public sealed partial class AccessibilitySyntax
        {
        }

        /// <remarks>
        /// A short name for a namespace or type, which other names can start
        /// with and which can stand where a name goes, type arguments
        /// included: <c>alias Mvc = Microsoft.AspNetCore.Mvc</c>, then
        /// <c>Mvc.ControllerBase</c>. Always one line, anywhere among the
        /// file's items. See docs/conditions.md, Name resolution.
        /// </remarks>
        public sealed partial class AliasSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// A verb and an occurrence on one line, then clauses, one per line
        /// under the verb. A clause line names which declarations, a kind or a
        /// name, and the <c>where</c> lines indented under it filter them. An
        /// unindented <c>where</c>, after the clauses, filters the effect's main
        /// subject. See docs/rules.md, Effects.
        /// <code>
        /// forbid reference System.Console
        ///
        /// forbid reference type
        ///     where is=DataAccess
        ///     inside class
        ///         where is=Controller
        ///
        /// require base System.IDisposable
        ///     on class
        ///     where name_suffix="Connection"
        /// </code>
        /// </para>
        /// <para>
        /// <c>forbid</c> reports each occurrence that matches. <c>require</c>
        /// reports each declaration its <c>on</c> clauses match that lacks
        /// the part, so it needs <c>on</c> and a part as its occurrence.
        /// </para>
        /// </remarks>
        public sealed partial class EffectSyntax
        {
        }

        /// <remarks>
        /// What the effect flags: a reference, a conversion, a value, a <c>nameof</c>, a line of a string, or a part of a
        /// declaration (a name, a modifier, an attribute, a file or a base
        /// type).
        /// </remarks>
        public sealed partial class OccurrenceSyntax
        {
        }

        /// <remarks>
        /// Each reference to a symbol the kinds or names on the line match, joined
        /// by <c>|</c> or <c>or</c>, and the unindented <c>where</c> lines under it.
        /// A member name matches its overrides and, for an interface member, its
        /// implementations. The kinds or names may be left out when an unindented
        /// <c>where</c> says which references. <c>reference any</c> is every reference.
        /// <c>forbid</c> only. <c>{symbol}</c> prints the referenced symbol.
        /// </remarks>
        public sealed partial class ReferenceOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// <c>conversion A to B</c>: a value whose type matches A, converted
        /// implicitly or explicitly to a type that matches B and not A. Both
        /// sides are type tests, and test the types on their own; an unindented
        /// <c>where</c> filters the type converted from. Conversions include arguments,
        /// assignments, returns, casts, an extension method's receiver and a
        /// foreach collection (its GetEnumerator's type). <c>forbid</c> only.
        /// <c>{from}</c> and <c>{to}</c> print the two types. See
        /// docs/rules.md, Conversions.
        /// </remarks>
        public sealed partial class ConversionOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// Each <c>nameof</c> that names a symbol the kinds or names on the line match,
        /// and the unindented <c>where</c> lines under it. <c>nameof</c> alone is every one.
        /// A method's name matches when any of its overloads does. <c>forbid</c> only.
        /// <c>{symbol}</c> prints the named symbol. A fix without actions writes the
        /// string in its place.
        /// </remarks>
        public sealed partial class NameofOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// Each line of a string's contents that a glob matches: <c>*</c> any run of
        /// characters, <c>?</c> one. Literals and interpolated strings joined by <c>+</c>
        /// are one string; each hole is one character that only <c>*</c> and <c>?</c>
        /// match. A line is tested without the whitespace at its ends. An unindented
        /// <c>where</c> takes only <c>custom=</c>, with a StringContent. <c>forbid</c>
        /// only. <c>{content}</c> prints the line. See docs/rules.md, String content.
        /// </remarks>
        public sealed partial class StringContentOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// A counterpart: a type, other than the one it belongs to, with a base
        /// class or interface matching the type on the line, at any depth. The
        /// type holds one type variable as a whole type argument, as in
        /// <c>Contoso.View&lt;$T&gt;</c>, and <c>of $T</c> names the declaration
        /// it binds to. An unindented <c>where</c> filters the counterpart.
        /// <c>require</c> reports each declaration <c>of</c> matches without
        /// exactly one counterpart, at its identifier, and <c>{counterparts}</c>
        /// prints those found. <c>forbid</c> reports each counterpart of a
        /// declaration <c>of</c> matches, at its base-list entry. See
        /// docs/rules.md, Counterparts.
        /// </remarks>
        public sealed partial class CounterpartOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// A part a declaration has or lacks. With <c>forbid</c>, each part
        /// that matches is flagged; <c>on</c>, when given, tests the
        /// declaration that owns it, and so does an unindented <c>where</c> when
        /// <c>on</c> is the only clause word. With <c>require</c>, each declaration
        /// <c>on</c> matches must have the part. <c>{declaration}</c> prints
        /// the owner.
        /// </remarks>
        public sealed partial class PartSyntax
        {
        }

        /// <remarks>
        /// The declaration's name, by its facets: <c>name_prefix="I" name_case=pascal_case</c>.
        /// A <c>require</c> reports a name that fails them, and <c>{expected}</c>
        /// prints a name that would pass. A <c>forbid</c> reports a name that
        /// passes them. Names the code's author doesn't choose are skipped.
        /// </remarks>
        public sealed partial class NamePartPartSyntax
        {
        }

        /// <remarks>
        /// The keyword as the declaration writes it. <c>require modifier K</c>
        /// tests only declarations where C# allows K and doesn't imply it. As
        /// an occurrence it takes one keyword.
        /// </remarks>
        public sealed partial class ModifierPartPartSyntax
        {
        }

        /// <remarks>
        /// Each attribute of the class on a declaration:
        /// <c>forbid attribute System.Obsolete</c>. <c>attribute=any(A)</c> counts
        /// the attributes deriving from A too. One attribute. As in C#, the name
        /// may leave out the "Attribute" suffix.
        /// </remarks>
        public sealed partial class AttributePartPartSyntax
        {
        }

        /// <remarks>
        /// The document a top-level type is declared in, by a glob over its
        /// name without directories: <c>require file "{name}.cs"</c>. <c>{name}</c>
        /// is the type's simple name without arity. One glob.
        /// </remarks>
        public sealed partial class FilePartPartSyntax
        {
        }

        /// <remarks>
        /// <c>require</c> only: the declaration must have a base class or
        /// interface matching the type test, at any depth; narrowing it goes in
        /// the value, as a selector. Type variables bind in the <c>base=</c>
        /// filters of the <c>where</c> lines that test the declaration; the
        /// diagnostic goes on the base-list entry that bound them, or on the
        /// identifier.
        /// </remarks>
        public sealed partial class BasePartPartSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// on D           the declaration that owns the flagged part matches D;
        ///                parts only, and required with require; repeated
        ///                'on' lines are alternatives
        /// inside D       a declaration around the occurrence matches D, at
        ///                any depth; D may be a namespace pattern
        /// not inside D   no declaration around the occurrence matches D
        /// via M          the value is passed to M: a method, constructor,
        ///                indexer or delegate; references and conversions
        /// not via M      it isn't
        /// of $T          the declaration a counterpart belongs to: the type
        ///                $T binds to; counterparts only
        /// where F        filters: indented under a clause, they test its
        ///                subject; unindented, the effect's main subject
        /// not where F    the subject doesn't match the line
        /// </code>
        /// A clause line holds a kind or a name; filters go after <c>where</c>.
        /// <c>inside expression</c> and <c>not inside expression</c> test whether
        /// the occurrence is in a lambda converted to an expression tree.
        /// </remarks>
        public sealed partial class ClauseSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// Filters, each of which holds: <c>is=</c>, <c>attribute=</c>,
        /// <c>return=</c>, <c>base=</c>, <c>declared_in=</c>,
        /// <c>parameters=</c>, <c>custom=</c>, <c>modifier=</c>,
        /// <c>access=</c>, <c>file=</c>, a name's facets, and a declared
        /// selector's name alone. A <c>where</c> line has no lines under it:
        /// several <c>where</c> lines each hold. <c>not where</c> negates
        /// the line.
        /// </para>
        /// <para>
        /// <c>custom=M</c> takes an ISymbol, or under <c>forbid reference</c>
        /// a Reference, which tests the occurrence itself. See docs/custom.md.
        /// </para>
        /// </remarks>
        public sealed partial class WhereSyntax
        {
        }

        /// <remarks>
        /// Filters joined by <c>or</c>: one holds. Each side is one filter, and
        /// a line that has <c>or</c> has no other filters beside it.
        /// </remarks>
        public sealed partial class FilterChainSyntax
        {
        }

        /// <remarks>
        /// <c>key=value</c>, a declared selector's name alone, or <c>not</c>
        /// before one. A value has no spaces outside brackets. A value
        /// continues on the lines below that start with <c>|</c>, or after a
        /// line that ends with <c>|</c>, indented deeper than the line it
        /// starts on. After a <c>=</c> that ends its line, every line of the
        /// value starts with <c>|</c>.
        /// </remarks>
        public sealed partial class FilterSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// T                  T exactly: a type, not its subtypes
        /// Contoso.Api.*      the glob
        /// A|B                A or B
        /// any(T)             T, or what derives from it or implements it
        /// base(T)            derives from T or implements it, and isn't T
        /// not(T)             doesn't match T
        /// declared_in(P)     declared in a namespace or type matching P
        /// _                  anything
        /// $T                 binds a type variable, as a type argument
        /// class, method, …   a kind
        /// Selector           the selector; a whole value or one alternative
        /// </code>
        /// A test in a place that tests a type (<c>attribute=</c>,
        /// <c>return=</c>, <c>base=</c>, type arguments, parameter lists)
        /// takes no member kind.
        /// </remarks>
        public sealed partial class SymbolTestSyntax
        {
        }


        /// <remarks>
        /// <para>
        /// A name, a pattern, a selector or a C# type keyword, with an
        /// optional parameter list. Without wildcards, the name is resolved
        /// like a C# cref and matches that symbol only: a type, not its
        /// subtypes; a member, its overrides and its implementations; a namespace, not the
        /// namespaces inside it. Without type arguments, a name is the type
        /// without them; <c>X&lt;..&gt;</c> matches every arity.
        /// </para>
        /// <para>
        /// A single identifier is a selector, an alias or a C# type keyword.
        /// </para>
        /// </remarks>
        public sealed partial class NameTestSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// type            every named type, nested ones included
        /// class           record classes too
        /// struct          record structs too; not enums, and not
        ///                 System.Void, so 'return=struct' means a value
        /// record          record classes and record structs
        /// method          what a type declares as a method: operators,
        ///                 conversions, destructors and explicit interface
        ///                 implementations too; not constructors,
        ///                 accessors, local functions or lambdas
        /// constructor     instance and static constructors
        /// property        indexers too
        /// field           consts and enum members too
        /// member          a method, constructor, property, field or event
        /// type_parameter  a generic type parameter
        /// local           a local variable or constant: foreach, catch
        ///                 and pattern variables included
        /// local_function  a local function
        /// nested          a type declared inside another type
        /// </code>
        /// </remarks>
        public sealed partial class SymbolKindSyntax
        {
        }

        /// <remarks>
        /// What an <c>add</c> or <c>remove</c> fix action writes or takes away,
        /// in the form of a filter: <c>modifier=static</c> or <c>access=private</c>.
        /// </remarks>
        public sealed partial class ModifierSyntax
        {
        }

        /// <remarks>
        /// A <c>modifier=</c> value: the keyword as the declaration writes it.
        /// What C# implies doesn't count, so a const isn't <c>static</c> and a
        /// struct isn't <c>sealed</c>. A symbol from a referenced assembly
        /// writes what the compiler records, less what C# implies.
        /// </remarks>
        public sealed partial class ModifierKeywordSyntax
        {
        }

        /// <remarks>
        /// Parameter types, exactly and in order. <c>..</c> stands for any run of
        /// parameters, including none, so <c>Join(.., char, ..)</c> needs a char
        /// among them and <c>WriteLine()</c> none at all. Holds only for methods
        /// and indexers. A parameter matches its type as used or as declared,
        /// so <c>IEnumerable&lt;_&gt;</c> matches both
        /// Join(string, IEnumerable&lt;string&gt;) and
        /// Join&lt;T&gt;(string, IEnumerable&lt;T&gt;), and
        /// <c>IEnumerable&lt;string&gt;</c> only the first. An extension method's
        /// receiver is its first parameter. A C# type keyword stands for its
        /// System type.
        /// </remarks>
        public sealed partial class ParametersSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// name_prefix="P"                 the name starts with P
        /// name_suffix="S"                 the name ends with S
        /// name_word="W"                   the name has W as a whole word
        /// name_case=pascal_case the name, without its prefix and
        ///                            suffix, has that style
        /// </code>
        /// Each facet takes alternatives separated by <c>|</c>:
        /// <c>name_prefix="Is"|"Has"|"Can"</c>. A name has each facet once. Prefix
        /// and suffix come off before capitalization is checked, so
        /// <c>name_prefix="I" name_case=pascal_case</c> accepts IRepository and
        /// rejects Item. See docs/names-and-files.md.
        /// </remarks>
        public sealed partial class FacetSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// pascal_case       OrderLine
        /// camel_case        orderLine
        /// all_upper         ORDER_LINE
        /// all_lower         order_line
        /// first_word_upper  Order line
        /// </code>
        /// </remarks>
        public sealed partial class CapitalizationSyntax
        {
        }

        /// <remarks>
        /// <c>example</c>: code that violates the rule.
        /// <c>nonexample</c>: code that looks similar but complies.
        /// String is an optional description, shown when the check fails.
        /// Markup inside an <c>example</c> block or a FixExample's first block:
        /// <code>
        /// [| ... |]   span where a diagnostic of this rule is expected.
        /// </code>
        /// An <c>example</c> without markup expects at least one diagnostic of
        /// this rule anywhere. A <c>nonexample</c> expects none.
        /// </remarks>
        public sealed partial class ExampleSyntax
        {
        }

        /// <remarks>
        /// <c>file="Orders/Service.cs"</c>: the example document's path,
        /// relative to the project. Defaults to "Example.cs". After
        /// <c>becomes</c>, the document's path once the fix has run; it
        /// defaults to the first path. The fixed document's path must equal
        /// it, so a fix that renames the document needs it.
        /// </remarks>
        public sealed partial class FileNameSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// String is the code action title; it accepts the message
        /// placeholders.
        /// </para>
        /// <para>
        /// Without a FixAction the fix is derived from the effect:
        /// <code>
        /// require [A]           -&gt;  add the attribute A
        /// forbid [A]            -&gt;  remove [A]
        /// require modifier K    -&gt;  add K
        /// require access A      -&gt;  replace the access keywords with A
        /// forbid modifier K     -&gt;  remove K
        /// require &lt;facets&gt;     -&gt;  rename to {expected}; one code action
        ///                           per alternative when a facet has
        ///                           several
        /// forbid name_prefix="P" -&gt;  rename without the prefix
        /// forbid name_suffix="S" -&gt;  rename without the suffix
        /// require file F        -&gt;  rename the document to {expected}
        /// </code>
        /// Other effects have no derived fix and need a FixAction.
        /// </para>
        /// </remarks>
        public sealed partial class FixSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// substitute "N"       on a rule that flags declarations by name,
        ///                      file or relation, renames the declaration
        ///                      across the solution
        /// substitute `C#`      on a rule that flags references, replaces
        ///                      the reference with the template
        /// add `[A]`            adds the attributes the brackets hold
        /// add M, remove M      adds or removes a modifier keyword
        /// remove attribute=A   removes each attribute of class A;
        ///                      any(A) for those deriving from it too
        /// custom M             calls a C# fix method
        /// </code>
        /// </remarks>
        public sealed partial class FixActionSyntax
        {
        }

        /// <remarks>
        /// Where <c>add</c> and <c>remove</c> act in a reference rule: the member
        /// around the reference (<c>to member</c>, the default) or its type
        /// (<c>to type</c>). <c>remove</c> writes <c>from</c>. A part rule acts on
        /// the declaration that owns the part.
        /// </remarks>
        public sealed partial class FixPlaceSyntax
        {
        }

        /// <remarks>
        /// Actions apply in order and produce one code action. The
        /// examples after them show what the fix writes.
        /// </remarks>
        public sealed partial class FixBodySyntax
        {
        }

        /// <remarks>
        /// An example inside a fix. Its first block is checked as an
        /// <c>example</c> is. <c>example N</c> takes as its first block, with its
        /// file name, the Nth <c>example</c> of the rule (in a case, of the
        /// case), counting from 1 and skipping nonexamples. That example
        /// is checked once, as an example; when it fails, the fix's example
        /// isn't run. The fix is applied to every diagnostic of this rule (in
        /// a case, of this case) in the first block, one at a time. The
        /// result must equal the <c>becomes</c> block, and that block must
        /// produce no diagnostic of this rule. When the fix has one code
        /// action per alternative, the example applies the first. Only a
        /// FixExample has a <c>becomes</c> block, and a fix has no
        /// nonexamples.
        /// </remarks>
        public sealed partial class FixExampleSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// A type argument is a test of one type: a name matches that type by
        /// identity, <c>any X</c> includes its subtypes, <c>_</c> is any type,
        /// and a type variable such as <c>$T</c> binds. So
        /// <c>IHandler&lt;_, _&gt;</c> matches every construction of the
        /// definition.
        /// </para>
        /// <para>
        /// <c>..</c> is any run of type arguments, none included, as in a
        /// parameter list: <c>Action&lt;..&gt;</c> matches Action and each
        /// Action&lt;…&gt;, and <c>Func&lt;.., bool&gt;</c> each Func whose last
        /// argument is bool. A name without type arguments is the type without
        /// them.
        /// </para>
        /// <para>
        /// <c>'&lt;' ','* '&gt;'</c>: the empty form, as in IHandler&lt;,&gt;, is an error that suggests IHandler&lt;_, _&gt;
        /// </para>
        /// </remarks>
        public sealed partial class GenericSuffixSyntax
        {
        }

        /// <remarks>
        /// A type variable, as in IHandler&lt;$T&gt;. A <c>require base </c> binds
        /// it in the <c>base=</c> filters that test its declaration, and the
        /// occurrence and <c>{$T}</c> use the bound type. Anywhere else it is
        /// not supported yet (NOSFY002).
        /// </remarks>
        public sealed partial class VariableSymbolSymbolAltSyntax
        {
        }

        /// <remarks>
        /// QualifiedName is the generated analyzer's namespace. Without
        /// it, the analyzer takes the rules project's RootNamespace
        /// (build/Nosfy.targets makes it visible to the compiler); a
        /// file without either is an error. The analyzer's class is
        /// named after the file, without its extension: Minimal.nosfy
        /// with <c>namespace Contoso</c> gives Contoso.Minimal, in
        /// Contoso.Minimal.g.cs. So the file name must be a C#
        /// identifier that isn't a keyword. <c>version</c> is the DSL
        /// language version; it defaults to 1.
        /// </remarks>
        public sealed partial class HeaderSyntax
        {
        }

        /// <remarks>
        /// A glob over the fully qualified name of a namespace, type or
        /// member: <c>**.Main</c>, <c>Contoso.**.Infrastructure</c>. Parameters,
        /// locals, type parameters and lambdas have no full name.
        /// </remarks>
        public sealed partial class PatternSyntax
        {
        }

        /// <remarks>
        /// exactly one segment
        /// </remarks>
        public sealed partial class OneSegmentPatternPartSyntax
        {
        }

        /// <remarks>
        /// zero or more segments
        /// </remarks>
        public sealed partial class AnySegmentsPatternPartSyntax
        {
        }

        /// <remarks>
        /// Stubs for the types the rules refer to, so examples compile
        /// without real package references. Without <c>assembly="Name"</c>,
        /// the source is added to every example compilation in this file.
        /// With it, the source compiles to a separate assembly of that name,
        /// which every example references. Use it when a rule depends on
        /// <c>internal</c> visibility.
        /// </remarks>
        public sealed partial class PreludeSyntax
        {
        }

        /// <remarks>
        /// Identifier is the rule ID, of the form [A-Z] [A-Z0-9]* [0-9];
        /// see docs/rules.md.
        /// String is the rule title (DiagnosticDescriptor.Title).
        /// A rule has one RuleBody, or two or more RuleCases; never both.
        /// </remarks>
        public sealed partial class RuleSyntax
        {
        }

        /// <remarks>
        /// Exactly one Effect; zero or more examples and fixes.
        /// </remarks>
        public sealed partial class RuleBodySyntax
        {
        }

        /// <remarks>
        /// Several checks sharing one diagnostic ID. A case's <c>message</c>
        /// replaces the rule's; no other setting is allowed in a case.
        /// A case's fixes and examples belong to that case alone.
        /// </remarks>
        public sealed partial class RuleCaseSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// A named test. Order-independent; cycles are an error. Its filters
        /// follow <c>=</c> on one line, or its lines of filters are indented
        /// under it and every one holds (AND), as <c>where</c> lines do.
        /// <code>
        /// selector EntryPoint = is=class modifier=static
        ///
        /// selector Handler
        ///     base=MediatR.IRequestHandler&lt;_, _&gt;
        ///     not modifier=abstract
        ///
        ///     example ```
        ///         public sealed class [|GetOrder|] : MediatR.IRequestHandler&lt;int, string&gt; { }
        ///         ```
        /// </code>
        /// Examples follow the filters; see docs/examples.md, Selector
        /// examples, for how they are checked.
        /// </para>
        /// </remarks>
        public sealed partial class SelectorSyntax
        {
        }

        /// <remarks>
        /// message: format string with placeholders
        /// <code>
        /// {rule}         the rule ID
        /// {symbol}       the symbol a reference refers to
        /// {declaration}  the declaration that owns a flagged part
        /// {member}       the member or type the occurrence is written in
        /// {attribute}    the flagged attribute's class
        /// {modifier}     the flagged keyword
        /// {file}         the flagged document's name
        /// {from}, {to}   a conversion's two types
        /// {expected}     what a require asks for: the name or file that
        ///                would pass, the keyword, the attribute, or the
        ///                base type as written
        /// {name}         the simple name of {declaration} or {symbol}
        /// {$T}           the type $T is bound to
        /// </code>
        /// A placeholder the rule's effect has nothing for is an error.
        /// because: long description (DiagnosticDescriptor.Description).
        /// help:    help link URI.
        /// </remarks>
        public sealed partial class SettingSyntax
        {
        }

        /// <remarks>
        /// Target framework whose reference assemblies the preludes and
        /// examples compile against, e.g. "net8.0": named preludes
        /// compile to assemblies against it, and unnamed preludes join
        /// each example's compilation. It doesn't change the analyzer,
        /// which targets netstandard2.0. Defaults to "netstandard2.0".
        /// At most one per file. One of: netstandard2.0, netstandard2.1,
        /// net472, net8.0, net9.0, net10.0, net11.0.
        /// </remarks>
        public sealed partial class TargetSyntax
        {
        }

        /// <remarks>
        /// A shared framework the preludes and examples compile against,
        /// beside the target's own: <c>framework "Microsoft.AspNetCore.App"</c>.
        /// The example runner adds the framework's reference assemblies for
        /// the file's target, which must be net8.0 or later. It doesn't
        /// change the analyzer. Each framework once per file. One of:
        /// Microsoft.AspNetCore.App.
        /// </remarks>
        public sealed partial class FrameworkSyntax
        {
        }

        /// <remarks>
        /// A NuGet package the preludes and examples compile against, by
        /// ID and one exact version:
        /// <c>package "Microsoft.EntityFrameworkCore" version="8.0.0"</c>.
        /// The example runner restores it for the file's target and adds its
        /// compile assemblies, and its dependencies', to the references. It
        /// doesn't change the analyzer. Any number per file, each ID once.
        /// </remarks>
        public sealed partial class PackageSyntax
        {
        }

        /// <remarks>
        /// A project the rules run on, by its assembly name. Names it
        /// provides needn't resolve in the examples. The analyzer checks
        /// them when it runs on that assembly instead.
        /// </remarks>
        public sealed partial class AssemblySyntax
        {
        }

        /// <remarks>
        /// An exact name, or one followed by <c>.**</c> for the name and
        /// everything under it. The longest name that covers a reference
        /// decides its assembly.
        /// </remarks>
        public sealed partial class ProvidesSyntax
        {
        }

        /// <remarks>
        /// C# between backticks, or a code block, with placeholders in
        /// braces:
        /// <code>
        /// {name}                the simple name of the flagged symbol
        /// {symbol}              the referenced symbol, as C#
        /// {member}              the member the reference is written in
        /// {{ }}                 a literal brace
        /// $todo("note")         a span left for a person to translate
        /// $todo("note", code)   the same, starting from `code`
        /// </code>
        /// Any other <c>$</c> is C#, so <c>$"..."</c> needs no escape. An unknown
        /// placeholder, or a brace on its own, is an error.
        /// Write type names fully qualified (global::System.Text.Json...).
        /// The fix shortens them and adds the using directive. In an
        /// interpolation hole, C# reads the first ':' as the start of a
        /// format, so a global:: name there goes in parentheses:
        /// $"{{(global::System.DateTime.UtcNow)}}". Without them it is an
        /// error.
        /// Lexical form of the template text: TemplateText.
        /// </remarks>
        public sealed partial class TemplateSyntax
        {
        }

    }
}
