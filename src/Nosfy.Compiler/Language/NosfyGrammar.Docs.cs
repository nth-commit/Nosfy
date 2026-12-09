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
        /// One token, read only after <c>add</c>: the C# between the brackets,
        /// as in <c>add [global::System.Obsolete("Use Orders")]</c>. A ']' in a
        /// string, or a nested pair of brackets, doesn't end it. It holds one or
        /// more attributes, separated by commas, as C# writes them.
        /// </remarks>
        public sealed partial class AttributeCodeToken
        {
        }

        /// <remarks>
        /// Each keyword tests one part of the declared accessibility:
        /// <code>
        /// public     public
        /// internal   internal, protected internal
        /// protected  protected, protected internal, private protected
        /// private    private, private protected
        /// </code>
        /// In a declaration header they combine as in C#:
        /// <c>protected internal</c> and <c>private protected</c> match exactly
        /// those accessibilities. To test the keywords as written, use
        /// <c>modifier</c>: <c>modifier protected</c> with <c>modifier internal</c>
        /// on the line under it.
        /// </remarks>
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
        /// A verb, an occurrence, and clauses, one per line. The occurrence may
        /// sit on the verb's line; then the lines under the verb are clauses.
        /// When the occurrence needs lines of its own, the verb stands alone and
        /// the occurrence is its first line. See docs/rules.md, Effects.
        /// <code>
        /// forbid reference System.Console
        ///
        /// forbid reference DataAccess
        ///     inside Controller
        ///
        /// require base System.IDisposable
        ///     on class
        ///         suffix="Connection"
        ///
        /// forbid
        ///     reference type
        ///         System.IO.*
        ///         not System.IO.Path
        ///     inside method
        /// </code>
        /// </para>
        /// <para>
        /// <c>forbid</c> reports each occurrence that matches. <c>require</c>
        /// reports each declaration its <c>on</c> clause matches that lacks
        /// the part, so it needs <c>on</c> and a part as its occurrence.
        /// </para>
        /// </remarks>
        public sealed partial class EffectSyntax
        {
        }

        /// <remarks>
        /// A line under a verb that stands alone: the occurrence, with its own
        /// lines under it, or a clause.
        /// </remarks>
        public sealed partial class EffectLineSyntax
        {
        }

        /// <remarks>
        /// What the effect flags: a reference, a conversion, or a part of a
        /// declaration (a name, a modifier, an attribute, a file or a base
        /// type).
        /// </remarks>
        public sealed partial class OccurrenceSyntax
        {
        }

        /// <remarks>
        /// Each reference to a symbol the tests match. A member name matches
        /// its overrides and, for an interface member, its implementations.
        /// <c>reference any</c> is every reference. <c>forbid</c>
        /// only. <c>{symbol}</c> prints the referenced symbol.
        /// </remarks>
        public sealed partial class ReferenceOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// <c>conversion A to B</c>: a value whose type matches A, converted
        /// implicitly or explicitly to a type that matches B and not A. Both
        /// sides test the types on their own. Conversions include arguments,
        /// assignments, returns, casts, an extension method's receiver and a
        /// foreach collection (its GetEnumerator's type). <c>forbid</c> only.
        /// <c>{from}</c> and <c>{to}</c> print the two types. See
        /// docs/rules.md, Conversions.
        /// </remarks>
        public sealed partial class ConversionOccurrenceOccurrenceSyntax
        {
        }

        /// <remarks>
        /// A part a declaration has or lacks. With <c>forbid</c>, each part
        /// that matches is flagged; <c>on</c>, when given, tests the
        /// declaration that owns it. With <c>require</c>, each declaration
        /// <c>on</c> matches must have the part. <c>{declaration}</c> prints
        /// the owner.
        /// </remarks>
        public sealed partial class PartSyntax
        {
        }

        /// <remarks>
        /// The declaration's name, by its facets: <c>prefix="I" capitalization=pascal_case</c>.
        /// A <c>require</c> reports a name that fails them, and <c>{expected}</c>
        /// prints a name that would pass. A <c>forbid</c> reports a name that
        /// passes them. Names the code's author doesn't choose are skipped.
        /// </remarks>
        public sealed partial class NamePartPartSyntax
        {
        }

        /// <remarks>
        /// The keyword as the declaration spells it. <c>require modifier M</c>
        /// tests only declarations where C# allows M and doesn't imply it.
        /// </remarks>
        public sealed partial class ModifierPartPartSyntax
        {
        }

        /// <remarks>
        /// Each attribute of the class, or of a class deriving from it, on a
        /// declaration: <c>forbid [System.Obsolete]</c>. As in C#, the name may
        /// leave out the "Attribute" suffix.
        /// </remarks>
        public sealed partial class AttributePartPartSyntax
        {
        }

        /// <remarks>
        /// The document a top-level type is declared in, by a glob over its
        /// name without directories: <c>require file="{name}.cs"</c>. <c>{name}</c>
        /// is the type's simple name without arity. One glob.
        /// </remarks>
        public sealed partial class FilePartPartSyntax
        {
        }

        /// <remarks>
        /// <c>require</c> only: the declaration must have a base class or
        /// interface matching the test, at any depth. Type variables bind in
        /// the <c>base</c> lines under <c>on</c>; the diagnostic goes on the
        /// base-list entry that bound them, or on the identifier.
        /// </remarks>
        public sealed partial class BasePartPartSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// on D        the declaration that owns the flagged part matches D;
        ///             parts only, and required with require
        /// inside D    a declaration around the occurrence matches D, at
        ///             any depth; D may be a namespace pattern
        /// outside D   no declaration around the occurrence matches D
        /// via M       the value is passed to M: a method, constructor,
        ///             indexer or delegate; references and conversions
        /// not via M   it isn't
        /// where C     a test on the occurrence itself: custom M, where M
        ///             takes a Reference; references only
        /// </code>
        /// <c>inside expression</c> and <c>outside expression</c> test whether the
        /// occurrence is in a lambda converted to an expression tree.
        /// <c>not</c> goes before <c>via</c> only.
        /// </remarks>
        public sealed partial class ClauseSyntax
        {
        }

        /// <remarks>
        /// The tests on a line, and the lines indented under it, which hold as
        /// well (AND). Under <c>either</c> each line is an alternative, and under
        /// <c>except</c> each is an exclusion.
        /// </remarks>
        public sealed partial class LineSyntax
        {
        }

        /// <remarks>
        /// One test, or single tests joined by <c>or</c>. Besides an
        /// <c>or</c> chain, a line holds one test: a declaration header, or the
        /// facets of one name. Everything else goes on a line of its own.
        /// </remarks>
        public sealed partial class TestsSyntax
        {
        }

        /// <remarks>
        /// <c>not</c> takes one test.
        /// </remarks>
        public sealed partial class NotTestTestSyntax
        {
        }

        /// <remarks>
        /// At least one of the lines indented under it holds.
        /// </remarks>
        public sealed partial class EitherTestTestSyntax
        {
        }

        /// <remarks>
        /// None of the lines indented under it holds.
        /// </remarks>
        public sealed partial class ExceptTestTestSyntax
        {
        }

        /// <remarks>
        /// A base class or interface of the symbol, at any depth, matches the
        /// test. Each base type is tested on its own, so <c>base abstract class</c>
        /// works. A type parameter has its constraints.
        /// </remarks>
        public sealed partial class BaseTestTestSyntax
        {
        }

        /// <remarks>
        /// The symbol matches the test, or <c>base</c> of it holds: a type and
        /// what derives from or implements it. <c>any</c> alone matches every
        /// symbol.
        /// </remarks>
        public sealed partial class AnyTestTestSyntax
        {
        }

        /// <remarks>
        /// A declaration around the symbol, up to its namespaces, matches the
        /// test. The symbol itself doesn't count.
        /// </remarks>
        public sealed partial class DeclaredInTestTestSyntax
        {
        }

        /// <remarks>
        /// The method's return type, or the type of a property, field,
        /// parameter or local, matches the test. A type name is exact;
        /// <c>returns any X</c> includes subtypes. Constructors, destructors,
        /// events and types have no type to test.
        /// </remarks>
        public sealed partial class ReturnsTestTestSyntax
        {
        }

        /// <remarks>
        /// The keyword, as written in the declaration.
        /// </remarks>
        public sealed partial class ModifierTestTestSyntax
        {
        }

        /// <remarks>
        /// A static method on the generated analyzer's partial class:
        /// <c>static bool M(ISymbol symbol)</c>, or a <c>Func&lt;ISymbol, bool&gt;</c>
        /// set up once per compilation. Under <c>where</c> it takes a
        /// <c>Reference</c> instead. See docs/custom.md.
        /// </remarks>
        public sealed partial class CustomTestTestSyntax
        {
        }

        /// <remarks>
        /// A lambda converted to an expression tree
        /// (System.Linq.Expressions.Expression or a type derived from it).
        /// A clause's operand only: <c>inside expression</c>,
        /// <c>outside expression</c>.
        /// </remarks>
        public sealed partial class ExpressionTestTestSyntax
        {
        }

        /// <remarks>
        /// The symbol's name, by its facets. See Facet.
        /// </remarks>
        public sealed partial class NameTestTestSyntax
        {
        }

        /// <remarks>
        /// A glob over the name, without directories, of a document that
        /// declares the symbol. <c>{name}</c> is the symbol's simple name.
        /// </remarks>
        public sealed partial class FileTestTestSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// A name, a pattern, a selector or a C# type keyword, with an
        /// optional parameter list. Without wildcards, the name is resolved
        /// like a C# cref and matches that symbol only: a type, not its
        /// subtypes; a member, its overrides and its implementations; a namespace, not the
        /// namespaces inside it. Without type arguments, a generic name
        /// matches every arity.
        /// </para>
        /// <para>
        /// A single identifier is a selector, an alias or a C# type keyword.
        /// </para>
        /// </remarks>
        public sealed partial class NameRefTestSyntax
        {
        }

        /// <remarks>
        /// Attributes, accessibility, modifiers and a kind on one line, as C#
        /// writes a declaration: <c>[Xunit.Fact] method</c>, <c>private field</c>,
        /// <c>public static class</c>. Each part holds. A parameter list may
        /// follow: <c>method(.., Contoso.Order, ..)</c>.
        /// </remarks>
        public sealed partial class DeclarationHeaderSyntax
        {
        }

        /// <remarks>
        /// <code>
        /// type            every named type, nested ones included
        /// class           record classes too
        /// struct          record structs too; not enums, and not
        ///                 System.Void, so 'returns struct' means a value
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
        /// A bare modifier tests what the symbol is, not which keywords its
        /// declaration spells out:
        /// <code>
        /// abstract  cannot be instantiated or called directly:
        ///           abstract classes and members, and interfaces
        /// sealed    cannot be derived from or overridden: sealed
        ///           classes, structs, enums, delegates, and sealed
        ///           overrides
        /// virtual   declared virtual; an interface member with a
        ///           body is virtual too
        /// static    static classes, members, constructors and local
        ///           functions, and consts; never a namespace
        /// readonly  readonly fields, readonly structs and their
        ///           members, readonly members of other structs, and
        ///           properties without a setter (an init-only
        ///           property has one)
        /// async     async methods, local functions and lambdas
        /// partial   types, methods and properties declared partial
        /// const     consts and constant locals
        /// </code>
        /// So <c>not abstract</c> excludes interfaces. <c>modifier M</c> tests the
        /// keyword as written: a struct is sealed, but doesn't spell
        /// <c>sealed</c>. In fix actions (<c>add</c> / <c>remove</c>), a modifier
        /// is the keyword.
        /// </remarks>
        public sealed partial class ModifierSyntax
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
        /// prefix="P"                 the name starts with P
        /// suffix="S"                 the name ends with S
        /// word="W"                   the name has W as a whole word
        /// capitalization=pascal_case the name, without its prefix and
        ///                            suffix, has that style
        /// </code>
        /// Each facet takes alternatives separated by <c>|</c>:
        /// <c>prefix="Is"|"Has"|"Can"</c>. A name has each facet once. Prefix
        /// and suffix come off before capitalization is checked, so
        /// <c>prefix="I" capitalization=pascal_case</c> accepts IRepository and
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
        /// require modifier M    -&gt;  add M
        /// forbid modifier M     -&gt;  remove M
        /// require &lt;facets&gt;     -&gt;  rename to {expected}; one code action
        ///                           per alternative when a facet has
        ///                           several
        /// forbid prefix=P       -&gt;  rename without the prefix
        /// forbid suffix=S       -&gt;  rename without the suffix
        /// require file=F        -&gt;  rename the document to {expected}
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
        /// add [A]              adds the attributes the brackets hold
        /// add M, remove M      adds or removes a modifier keyword
        /// remove [A]           removes each matching attribute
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
        /// <c>'&lt;' ','* '&gt;'</c>: the empty form, as in IHandler&lt;,&gt;, is an error that suggests IHandler&lt;_, _&gt;
        /// </para>
        /// </remarks>
        public sealed partial class GenericSuffixSyntax
        {
        }

        /// <remarks>
        /// A type variable, as in IHandler&lt;$T&gt;. A <c>require base</c> binds
        /// it in the <c>base</c> lines under its <c>on</c> clause, and the
        /// occurrence and <c>{$T}</c> use the bound type. Anywhere else it is
        /// not supported yet (NOSFY002).
        /// </remarks>
        public sealed partial class VariableTypeArgumentSyntax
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
        /// A named test. Order-independent; cycles are an error. Its test
        /// follows <c>=</c> on one line, or its lines are indented under it
        /// and every one holds (AND).
        /// <code>
        /// selector EntryPoint = static class
        ///
        /// selector Handler
        ///     base MediatR.IRequestHandler&lt;_, _&gt;
        ///     not abstract
        ///
        ///     example ```
        ///         public sealed class [|GetOrder|] : MediatR.IRequestHandler&lt;int, string&gt; { }
        ///         ```
        /// </code>
        /// Examples follow the tests; see docs/examples.md, Selector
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
        /// net472, net8.0, net9.0, net10.0.
        /// </remarks>
        public sealed partial class TargetSyntax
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

        /// <remarks>
        /// Must resolve to a type. In brackets, the name may leave out the
        /// "Attribute" suffix, as in C#. C# keyword aliases (void, bool,
        /// int, string, object, ...) resolve to their System types.
        /// </remarks>
        public sealed partial class TypeRefSyntax
        {
        }
    }
}
