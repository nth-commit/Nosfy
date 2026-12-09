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
        /// Each keyword tests one part of the declared accessibility:
        /// <code>
        /// public     public
        /// internal   internal, protected internal
        /// protected  protected, protected internal, private protected
        /// private    private, private protected
        /// </code>
        /// Combinations follow from juxtaposition, as in C#:
        /// <c>protected internal</c> and <c>private protected</c> match exactly
        /// those accessibilities. To test both keywords as written, repeat
        /// <c>modifier</c>: <c>modifier protected modifier internal</c>.
        /// </remarks>
        public sealed partial class AccessibilitySyntax
        {
        }

        /// <remarks>
        /// Glob over the assembly name: <c>Contoso.Orders.*</c>.
        /// </remarks>
        public sealed partial class AssemblyNameSyntax
        {
        }

        /// <remarks>
        /// Every line holds (AND): the line after the keyword, and the
        /// lines indented under it.
        /// </remarks>
        public sealed partial class ConditionsSyntax
        {
        }

        /// <remarks>
        /// A Verb's line alone, or an <c>effect</c> block: the Verb first,
        /// then <c>in</c> (or <c>to</c> in a <c>restrict</c>), then
        /// <c>when</c>, each at most once. See docs/rules.md, Effects.
        /// <code>
        /// forbid System.Console
        ///
        /// effect
        ///     forbid DataAccess
        ///     in Controller
        ///
        /// effect
        ///     require implements System.IDisposable
        ///     when class suffix "Connection"
        ///
        /// effect
        ///     restrict Infrastructure
        ///     to Contoso.**.Composition
        /// </code>
        /// </remarks>
        public sealed partial class EffectSyntax
        {
        }

        /// <remarks>
        /// <c>example</c>: code that violates the rule.
        /// <c>nonexample</c>: code that looks similar but complies.
        /// String is an optional label shown when the check fails.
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
        /// Path of the example's document, relative to the project.
        /// Defaults to "Example.cs". After <c>becomes</c>, the document's
        /// path once the fix has run; it defaults to the first path.
        /// The fixed document's path must equal it, so a fix that
        /// renames the document needs it.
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
        /// Without a FixAction the fix is derived from the effect
        /// (<c>restrict</c> counts as <c>forbid</c>):
        /// <code>
        /// require attribute A   -&gt;  add attribute A
        /// forbid attribute A    -&gt;  remove attribute A
        /// require modifier M    -&gt;  add M
        /// forbid modifier M     -&gt;  remove M
        /// require &lt;name tests&gt;  -&gt;  rename to {expected}; one code action
        ///                           per alternative when a StringSet has
        ///                           several
        /// forbid prefix P       -&gt;  rename without the prefix
        /// forbid suffix S       -&gt;  rename without the suffix
        /// require file F        -&gt;  rename the document to {expected}
        /// </code>
        /// Other effects have no derived fix and need a FixAction.
        /// See the notes under Fixes for how each one writes code.
        /// </para>
        /// </remarks>
        public sealed partial class FixSyntax
        {
        }

        /// <remarks>
        /// One verb each: add, remove, substitute, plus todo and custom.
        /// </remarks>
        public sealed partial class FixActionSyntax
        {
        }

        /// <remarks>
        /// the statement containing the reference
        /// </remarks>
        public sealed partial class RemoveStatementFixActionSyntax
        {
        }

        /// <remarks>
        /// the flagged reference, with the template; or
        /// the flagged declaration's name: a rename
        /// </remarks>
        public sealed partial class SubstituteFixActionSyntax
        {
        }

        /// <remarks>
        /// TODO comment above the target; see $todo
        /// </remarks>
        public sealed partial class TodoFixActionSyntax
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
        /// is checked once, as an example; when it fails, the fix's
        /// example isn't run. The fix is applied to every diagnostic of this
        /// rule (in a case, of this case) in the first block, one at a
        /// time. The result must equal the second block, and the second
        /// block must produce no diagnostic of this rule. When the fix has
        /// one code action per alternative, the example applies the
        /// first. Only a FixExample has a <c>becomes</c> block, and a fix has
        /// no nonexamples.
        /// </remarks>
        public sealed partial class FixExampleSyntax
        {
        }

        /// <remarks>
        /// Default: <c>site</c> for references, <c>symbol</c> otherwise. <c>site</c> is
        /// the member containing the reference; <c>site type</c> is the type
        /// containing it.
        /// </remarks>
        public sealed partial class FixTargetSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// A type argument is a type, matched by identity, <c>_</c> for any
        /// type, or a type variable such as <c>$T</c>, so
        /// <c>IHandler&lt;_, _&gt;</c> matches every construction of the
        /// definition. Only a name's last part may have type arguments other
        /// than <c>_</c>.
        /// </para>
        /// <para>
        /// <c>'&lt;' ','* '&gt;'</c>: the empty form, as in IHandler&lt;,&gt;, is an error that suggests IHandler&lt;_, _&gt;
        /// </para>
        /// <para>
        /// <c>'&lt;' TypeArgument ( ',' TypeArgument )* '&gt;'</c>: type arguments: IHandler&lt;Command, _&gt;
        /// </para>
        /// </remarks>
        public sealed partial class GenericSuffixSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// <c>TypeRef</c>: a type, or <c>_</c> for any type
        /// </para>
        /// <para>
        /// <c>'$' Identifier</c>: a type variable, as in IHandler&lt;$T&gt;. A
        /// <c>require implements</c> or <c>require derives</c> binds it in the
        /// top-level <c>implements</c> and <c>derives</c> conditions under its
        /// <c>when</c>, and the
        /// occurrence and <c>{$T}</c> use the bound type. Anywhere else it is
        /// not supported yet (NOSFY002).
        /// </para>
        /// </remarks>
        public sealed partial class TypeArgumentSyntax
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
        /// <para>
        /// <c>'in' OrExpr</c>: inside, or attached to, a matching declaration
        /// </para>
        /// <para>
        /// <c>'to' OrExpr</c>: <c>restrict</c> only: where the occurrence is allowed
        /// </para>
        /// <para>
        /// A Line's Locate is the form inside parentheses and selectors. An
        /// <c>effect</c> block's <c>in</c> and <c>to</c> are Clauses.
        /// </para>
        /// </remarks>
        public sealed partial class LocateSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// <c>'in' OrExpr</c>: inside, or attached to, a matching declaration.
        /// <c>forbid</c> and <c>require</c> only.
        /// </para>
        /// <para>
        /// <c>'to' OrExpr</c>: <c>restrict</c> only: where the occurrence is allowed.
        /// </para>
        /// <para>
        /// <c>'when' OrExpr</c>: tests the declaration that carries an
        /// attribute, modifier, name or file occurrence, or the declaration
        /// a <c>require</c> asks for a relation. A reference or conversion
        /// has none: its conditions go with the occurrence.
        /// </para>
        /// <para>
        /// A clause is a line of an <c>effect</c> block, after the Verb.
        /// </para>
        /// </remarks>
        public sealed partial class ClauseSyntax
        {
        }

        /// <remarks>
        /// <c>OrExpr 'as' Factor</c> in a <c>forbid</c> or <c>restrict</c>: a value
        /// whose type matches OrExpr converts implicitly or explicitly to a type
        /// that matches Factor and not OrExpr. Both test the types on their own.
        /// Conversions include arguments, assignments, returns, casts, an
        /// extension method's receiver and a foreach collection (its
        /// GetEnumerator's type). The diagnostic's <c>{symbol}</c> is the
        /// value's type and <c>{target}</c> the converted-to type. The
        /// occurrence's other conditions test the value's type where the
        /// conversion occurs. See docs/rules.md, Conversions.
        /// </remarks>
        public sealed partial class ConversionSyntax
        {
        }

        /// <remarks>
        /// A bare modifier tests what the symbol is, not which keywords
        /// its declaration spells out:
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
        /// <c>sealed</c>. <c>require modifier M</c> tests only declarations where
        /// C# allows M and doesn't imply it (see Effects). In fix
        /// actions (<c>add</c> / <c>remove</c>), a modifier is the keyword.
        /// </remarks>
        public sealed partial class ModifierSyntax
        {
        }

        /// <remarks>
        /// Prefix and suffix are removed before <c>case</c> is checked, so
        /// <c>prefix "I" case pascal</c> accepts IRepository and rejects Item.
        /// </remarks>
        public sealed partial class NameTestSyntax
        {
        }

        /// <remarks>
        /// any word of the name; see docs/names-and-files.md
        /// </remarks>
        public sealed partial class WordNameTestSyntax
        {
        }

        /// <remarks>
        /// Without wildcards, a SymbolRef: a type matches itself and the
        /// types that derive from or implement it; a member matches
        /// itself and its overrides; a namespace matches itself, not
        /// the namespaces inside it (<c>in Contoso.Orders</c> covers those). With
        /// wildcards, a glob over the fully qualified name of a namespace,
        /// type or member: <c>**.Main</c>, <c>Contoso.**.Infrastructure</c>.
        /// A single identifier is always a Selector or a C# type keyword,
        /// so a type imported with <c>using</c> needs <c>is</c>: <c>is DbContext</c>.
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
        /// without real package references.
        /// Without a String, the source is added to every example
        /// compilation in this file.
        /// With a String, the source compiles to a separate assembly of
        /// that name, which every example references. Use it when a rule
        /// tests <c>assembly</c>, or depends on <c>internal</c> visibility.
        /// </remarks>
        public sealed partial class PreludeSyntax
        {
        }

        /// <remarks>
        /// <para>
        /// <c>Identifier</c>: a Selector, or a C# type keyword; see
        /// docs/conditions.md, Symbol names
        /// </para>
        /// <para>
        /// <c>Pattern</c>: a dotted name, maybe with wildcards
        /// </para>
        /// <para>
        /// <c>Modifier</c>: what the symbol is; see Modifier
        /// </para>
        /// <para>
        /// <c>NameTest</c>: the declaration's name; see Names
        /// </para>
        /// </remarks>
        public sealed partial class PrimarySyntax
        {
        }

        /// <remarks>
        /// for a name brought in by <c>using</c>
        /// </remarks>
        public sealed partial class IsPrimarySyntax
        {
        }

        /// <remarks>
        /// strict, transitive base class matches.
        /// Only classes and records match, so a
        /// kind test next to it is redundant
        /// </remarks>
        public sealed partial class DerivesPrimarySyntax
        {
        }

        /// <remarks>
        /// a transitive interface matches: one the
        /// type, a base type or an interface it
        /// extends declares. A type parameter has
        /// its constraints' interfaces
        /// </remarks>
        public sealed partial class ImplementsPrimarySyntax
        {
        }

        /// <remarks>
        /// method return type, or property, field,
        /// parameter or local type, matches.
        /// Constructors, destructors, events and
        /// types have no type to test
        /// </remarks>
        public sealed partial class ReturnsPrimarySyntax
        {
        }

        /// <remarks>
        /// parameter types: exactly and in order,
        /// or with <c>contains</c>, each one present
        /// (a type listed twice must appear
        /// twice). Selects overloads. Holds only
        /// for methods and indexers. A parameter
        /// matches its type as used or as
        /// declared, so <c>IEnumerable&lt;_&gt;</c> matches
        /// both Join(string, IEnumerable&lt;string&gt;)
        /// and Join&lt;T&gt;(string, IEnumerable&lt;T&gt;),
        /// and <c>IEnumerable&lt;string&gt;</c> only
        /// the first. An extension
        /// method's receiver is its first
        /// parameter, whether it is called as an
        /// extension or as a static method.
        /// <c>parameters contains ()</c> is an error
        /// </remarks>
        public sealed partial class ParametersPrimarySyntax
        {
        }

        /// <remarks>
        /// a type declared inside another type
        /// </remarks>
        public sealed partial class NestedPrimarySyntax
        {
        }

        /// <remarks>
        /// declared in an assembly whose name
        /// matches
        /// </remarks>
        public sealed partial class AssemblyPrimarySyntax
        {
        }

        /// <remarks>
        /// an attribute on the declaration
        /// </remarks>
        public sealed partial class AttributePrimarySyntax
        {
        }

        /// <remarks>
        /// the keyword, as written in the
        /// declaration
        /// </remarks>
        public sealed partial class ModifierPrimarySyntax
        {
        }

        /// <remarks>
        /// glob over the name of a document that
        /// declares the symbol; {name}: the
        /// symbol's simple name
        /// </remarks>
        public sealed partial class FilePrimarySyntax
        {
        }

        /// <remarks>
        /// at least one line holds
        /// </remarks>
        public sealed partial class EitherPrimarySyntax
        {
        }

        /// <remarks>
        /// no line holds
        /// </remarks>
        public sealed partial class NeitherPrimarySyntax
        {
        }

        /// <remarks>
        /// escape hatch; see docs/custom.md
        /// </remarks>
        public sealed partial class CustomPrimarySyntax
        {
        }

        /// <remarks>
        /// the occurrence is inside a lambda
        /// converted to an expression tree
        /// (System.Linq.Expressions.Expression
        /// or a type derived from it), at any
        /// depth. Occurrences only
        /// </remarks>
        public sealed partial class ExpressionPrimarySyntax
        {
        }

        /// <remarks>
        /// a conversion's value is an argument of
        /// a method, constructor, indexer or
        /// delegate that the operand matches, on
        /// its own. An extension method's receiver
        /// is its first argument. Only in an effect
        /// with 'as'
        /// </remarks>
        public sealed partial class ViaPrimarySyntax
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
        /// Exactly one Effect; zero or more Fixes.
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
        /// Named condition. Order-independent; cycles are an error.
        /// <code>
        /// selector Handler
        ///     implements MediatR.IRequestHandler&lt;_, _&gt;
        ///     not abstract
        /// </code>
        /// </para>
        /// <para>
        /// <code>
        /// example ```
        ///     public sealed class [|GetOrder|] : MediatR.IRequestHandler&lt;int, string&gt; { }
        ///     ```
        /// </code>
        /// Every line holds (AND). Examples follow the conditions; see
        /// docs/examples.md, Selector examples, for how they are checked.
        /// </para>
        /// </remarks>
        public sealed partial class SelectorSyntax
        {
        }

        /// <remarks>
        /// message: format string with placeholders
        /// <code>
        /// {symbol}   the symbol the diagnostic is about: the referenced
        ///            symbol for a reference, otherwise the declaration
        /// {target}   references: the referenced symbol; attributes:
        ///            the attribute type; modifiers: the keyword;
        ///            names: the name; files: the document's
        ///            file name; `require implements X` and
        ///            `require derives X`: X
        /// {site}     references: the member containing the reference;
        ///            attributes: the declaration carrying it
        /// {rule}     the rule title
        /// {expected} `require` with name tests or `file`: the name or
        ///            file name that would satisfy the rule
        /// </code>
        /// because: long description (DiagnosticDescriptor.Description).
        /// help:    help link URI.
        /// </remarks>
        public sealed partial class SettingSyntax
        {
        }

        /// <remarks>
        /// <c>typeparam</c> is a generic type parameter, named after the XML
        /// doc tag. <c>local</c> is a local variable or local constant:
        /// foreach, catch and pattern variables included.
        /// <c>local_function</c> is a local function.
        /// <code>
        /// type      every named type, nested ones included
        /// class     record classes too
        /// struct    record structs too; not enums, and not
        ///           System.Void, so `returns struct` means a value
        /// record    record classes and record structs
        /// method    what a type declares as a method: operators,
        ///           conversions, destructors and explicit interface
        ///           implementations too; not constructors,
        ///           accessors, local functions or lambdas
        /// constructor  instance and static constructors
        /// property  indexers too
        /// field     consts and enum members too
        /// member    a method, constructor, property, field or event
        /// </code>
        /// <c>nested</c> is a type declared inside another type.
        /// </remarks>
        public sealed partial class SymbolKindSyntax
        {
        }

        /// <remarks>
        /// Resolved like a C# cref: the longest prefix that names a type,
        /// then a member of that type. <c>System.DateTime.Now</c> is a property.
        /// A name that is no type or member may name a namespace.
        /// A method name matches every overload; narrow it with
        /// <c>parameters</c>:
        /// <code>
        /// System.Console.WriteLine parameters (string)
        /// </code>
        /// </remarks>
        public sealed partial class SymbolRefSyntax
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
        /// ID and one exact version, e.g. "Microsoft.EntityFrameworkCore"
        /// "8.0.0". The example runner restores it for the file's target
        /// and adds its compile assemblies, and its dependencies', to the
        /// references. It doesn't change the analyzer. Any number per
        /// file, each ID once.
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
        /// C# with placeholders in braces, as in messages, titles and
        /// file globs:
        /// <code>
        /// {name}           simple name of the violating symbol
        /// {{ }}            a literal brace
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
        /// juxtaposition = AND
        /// </remarks>
        public sealed partial class TermSyntax
        {
        }

        /// <remarks>
        /// Must resolve to a type. After <c>attribute</c>, the name may omit
        /// the "Attribute" suffix, as in C#. C# keyword aliases (void,
        /// bool, int, string, object, ...) resolve to their System types.
        /// </remarks>
        public sealed partial class TypeRefSyntax
        {
        }

        /// <remarks>
        /// A short name for a namespace or type, which other names can
        /// start with; see docs/conditions.md, Name resolution.
        /// </remarks>
        public sealed partial class AliasSyntax
        {
        }
    }
}
