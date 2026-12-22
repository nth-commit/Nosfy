using System.Linq;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Nosfy.Engine
{
    /// <summary>One rule of a rule set: its title and its checks.</summary>
    public sealed class RuleDefinition
    {
        /// <summary>A rule with one check.</summary>
        public RuleDefinition(DiagnosticDescriptor descriptor, string title, RuleEffect effect)
            : this(title, new RuleCase(descriptor, effect))
        {
        }

        /// <summary>
        /// A rule with several checks under one ID. For each occurrence, the first case that
        /// matches reports it, with that case's descriptor, so its message.
        /// </summary>
        public RuleDefinition(string title, params RuleCase[] cases)
        {
            Title = title;
            Cases = cases.ToImmutableArray();
        }

        public string Title { get; }

        /// <summary>In the order they are tried; at least one.</summary>
        public ImmutableArray<RuleCase> Cases { get; }
    }

    /// <summary>One check of a rule: what it reports with, and what it checks.</summary>
    public sealed class RuleCase
    {
        /// <param name="descriptor">The rule's ID, with this case's message.</param>
        /// <param name="liveDescriptor">
        /// For an effect that needs every source type, the same descriptor without the
        /// CompilationEnd tag, which live mode reports with; null for other effects.
        /// </param>
        public RuleCase(DiagnosticDescriptor descriptor, RuleEffect effect, DiagnosticDescriptor? liveDescriptor = null)
        {
            Descriptor = descriptor;
            Effect = effect;
            LiveDescriptor = liveDescriptor;
        }

        public DiagnosticDescriptor Descriptor { get; }

        public DiagnosticDescriptor? LiveDescriptor { get; }

        public RuleEffect Effect { get; }
    }

    /// <summary>What a rule checks. Mirrors the Effect production of nosfy.ebnf.</summary>
    public abstract class RuleEffect
    {
    }

    /// <summary>`forbid Target`: any reference to a matching symbol is a violation.</summary>
    public sealed class ForbidUse : RuleEffect
    {
        public ForbidUse(SymbolPredicate target) => Target = target;

        public SymbolPredicate Target { get; }
    }

    /// <summary>
    /// `forbid nameof C`: each `nameof` that names a symbol <see cref="Target"/> matches. A method's
    /// name matches when any of its overloads does.
    /// </summary>
    public sealed class ForbidNameof : RuleEffect
    {
        public ForbidNameof(SymbolPredicate target) => Target = target;

        public SymbolPredicate Target { get; }
    }

    /// <summary>
    /// `forbid string_content "G"`: each line of a string's contents that one of <see cref="Globs"/>
    /// matches, where <see cref="Occurrence"/> holds. The occurrence is tested with System.String as
    /// its symbol, which only the clauses' and `custom=` tests read past.
    /// </summary>
    public sealed class ForbidStringContent : RuleEffect
    {
        public ForbidStringContent(string[] globs, SymbolPredicate occurrence)
        {
            Globs = globs.Select(glob => new ContentGlob(glob)).ToImmutableArray();
            Occurrence = occurrence;
        }

        public ImmutableArray<ContentGlob> Globs { get; }

        public SymbolPredicate Occurrence { get; }
    }

    /// <summary>
    /// `forbid value C`: each value written in source whose own type, before any conversion,
    /// matches <see cref="Type"/>, where <see cref="Occurrence"/> holds. Of nested values, only
    /// the outermost that matches reports.
    /// </summary>
    public sealed class ForbidValue : RuleEffect
    {
        /// <param name="type">C, with the unindented `where` filters: tests the value's type on its own.</param>
        /// <param name="occurrence">Tests the value's type where the value is: <paramref name="type"/> and the clauses.</param>
        public ForbidValue(SymbolPredicate type, SymbolPredicate occurrence)
        {
            Type = type;
            Occurrence = occurrence;
        }

        public SymbolPredicate Type { get; }

        public SymbolPredicate Occurrence { get; }
    }

    /// <summary>
    /// `forbid X as Y`: each place where an expression whose type matches <see cref="Source"/> is
    /// used as a type that matches <see cref="Target"/> and doesn't match <see cref="Source"/>:
    /// a conversion, implicit or written, or the collection of a `foreach`, used as the type
    /// whose GetEnumerator it calls.
    /// </summary>
    public sealed class ForbidConversion : RuleEffect
    {
        /// <param name="source">Tests the type converted from, on its own.</param>
        /// <param name="target">Tests the type converted to, on its own.</param>
        /// <param name="occurrence">
        /// Tests the type converted from where the conversion is: <paramref name="source"/>, and
        /// the effect's other conditions, whose `in` starts at the declaration the conversion is in.
        /// </param>
        public ForbidConversion(SymbolPredicate source, SymbolPredicate target, SymbolPredicate occurrence)
        {
            Source = source;
            Target = target;
            Occurrence = occurrence;
        }

        public SymbolPredicate Source { get; }

        public SymbolPredicate Target { get; }

        public SymbolPredicate Occurrence { get; }
    }

    /// <summary>
    /// `forbid attribute T`: any attribute whose class is, or derives from, the attribute type
    /// <see cref="Attribute"/> names, on a declaration that matches <see cref="Declaration"/>.
    /// </summary>
    public sealed class ForbidAttribute : RuleEffect
    {
        /// <param name="declaration">Tests the declaration the attribute is attached to; its `in` starts at that declaration.</param>
        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.AttributeType"/>, after "+" for one written <c>any(A)</c>.</param>
        public ForbidAttribute(SymbolPredicate declaration, string attribute)
        {
            Declaration = declaration;
            Attribute = attribute;
        }

        public SymbolPredicate Declaration { get; }

        public string Attribute { get; }
    }

    /// <summary>`forbid modifier M`: the keyword, as written, on a declaration that matches <see cref="Declaration"/>.</summary>
    public sealed class ForbidModifier : RuleEffect
    {
        /// <param name="declaration">Tests the declaration that spells the keyword; its `in` starts at that declaration.</param>
        public ForbidModifier(SymbolPredicate declaration, string keyword)
        {
            Declaration = declaration;
            Keyword = keyword;
        }

        public SymbolPredicate Declaration { get; }

        public string Keyword { get; }
    }

    /// <summary>
    /// `require modifier M`: each declaration that matches <see cref="Declaration"/>, and could spell
    /// the keyword, spells it.
    /// </summary>
    public sealed class RequireModifier : RuleEffect
    {
        public RequireModifier(SymbolPredicate declaration, string keyword)
        {
            Declaration = declaration;
            Keyword = keyword;
        }

        public SymbolPredicate Declaration { get; }

        public string Keyword { get; }
    }

    /// <summary>
    /// `require attribute T`: each declaration that matches <see cref="Declaration"/>, and that the
    /// attribute's AttributeUsage allows it on, has the attribute or one deriving from it.
    /// </summary>
    public sealed class RequireAttribute : RuleEffect
    {
        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.AttributeType"/>, after "+" for one written <c>any(A)</c>.</param>
        public RequireAttribute(SymbolPredicate declaration, string attribute)
        {
            Declaration = declaration;
            Attribute = attribute;
        }

        public SymbolPredicate Declaration { get; }

        public string Attribute { get; }
    }

    /// <summary>
    /// `require base X`: each class, struct or interface that matches <see cref="Declaration"/>,
    /// other than a static class, has a base class or an interface, at any depth, that matches
    /// <see cref="Type"/>.
    /// </summary>
    public sealed class RequireBase : RuleEffect
    {
        /// <param name="type">X: tests each base class and interface on its own.</param>
        /// <param name="target">What {expected} prints.</param>
        public RequireBase(SymbolPredicate declaration, SymbolPredicate type, string target)
            : this(declaration, type, target, new string[0], new TypeBinding[0])
        {
        }

        /// <param name="type">X: tests each base class and interface on its own, with its type variables bound.</param>
        /// <param name="variables">The type variables, as in "$T", in the order of the message's slots after {name}.</param>
        /// <param name="bindings">The conditions that bind <paramref name="variables"/>; <paramref name="declaration"/> tests them too, with each variable as '_'.</param>
        public RequireBase(SymbolPredicate declaration, SymbolPredicate type, string target, string[] variables, TypeBinding[] bindings)
        {
            Declaration = declaration;
            Type = type;
            Target = target;
            Variables = variables.ToImmutableArray();
            Bindings = bindings.ToImmutableArray();
        }

        public SymbolPredicate Declaration { get; }

        public SymbolPredicate Type { get; }

        public string Target { get; }

        /// <summary>The type variables; empty for none. Each match of <see cref="Bindings"/> is checked, and reported, on its own.</summary>
        public ImmutableArray<string> Variables { get; }

        public ImmutableArray<TypeBinding> Bindings { get; }
    }

    /// <summary>
    /// A filter whose type arguments bind type variables. `base=N`, as in
    /// <c>base=Contoso.IValidator&lt;$T&gt;</c>: each construction of N among a declaration's
    /// base classes and interfaces binds them to its type arguments. `type=N` and `return=N`, in a
    /// typeset's scan: the type the declaration holds or returns, when it is a construction of N.
    /// </summary>
    public sealed class TypeBinding
    {
        private TypeBinding(string reference, TypeRelation relation)
        {
            Reference = reference;
            Relation = relation;
        }

        /// <param name="reference">N, as for <see cref="SymbolPredicate.Symbol"/>, with its variables, as in "Contoso.IValidator`1[$T]".</param>
        public static TypeBinding Base(string reference) => new TypeBinding(reference, TypeRelation.Base);

        /// <summary>`type=N`: the type a property, field, parameter or event holds.</summary>
        public static TypeBinding ValueType(string reference) => new TypeBinding(reference, TypeRelation.ValueType);

        /// <summary>`return=N`: the type a method or delegate returns.</summary>
        public static TypeBinding Returns(string reference) => new TypeBinding(reference, TypeRelation.Returns);

        public string Reference { get; }

        public TypeRelation Relation { get; }
    }

    /// <summary>Which types of a declaration a <see cref="TypeBinding"/> looks at.</summary>
    public enum TypeRelation
    {
        /// <summary>Its base classes and interfaces, at any depth.</summary>
        Base,

        /// <summary>The type it holds.</summary>
        ValueType,

        /// <summary>The type it returns.</summary>
        Returns,
    }

    /// <summary>
    /// `forbid` with name tests: the name of each declaration that matches
    /// <see cref="Declaration"/>, whose author chooses it, and that passes <see cref="Name"/>.
    /// </summary>
    public sealed class ForbidName : RuleEffect
    {
        /// <param name="declaration">Tests the declaration; its `in` starts at that declaration.</param>
        public ForbidName(SymbolPredicate declaration, NameShape name)
        {
            Declaration = declaration;
            Name = name;
        }

        public SymbolPredicate Declaration { get; }

        public NameShape Name { get; }
    }

    /// <summary>
    /// `require` with name tests: each declaration that matches <see cref="Declaration"/>, and
    /// whose author chooses its name, has a name that passes <see cref="Name"/>.
    /// </summary>
    public sealed class RequireName : RuleEffect
    {
        public RequireName(SymbolPredicate declaration, NameShape name)
        {
            Declaration = declaration;
            Name = name;
        }

        public SymbolPredicate Declaration { get; }

        public NameShape Name { get; }
    }

    /// <summary>
    /// `forbid base X`: each class, struct or interface written in source with a base class or
    /// interface, at any depth, that matches <see cref="Type"/>. It reports at the base-list entry
    /// that brings X in.
    /// </summary>
    public sealed class ForbidBase : RuleEffect
    {
        /// <param name="type">X: tests each base class and interface on its own.</param>
        public ForbidBase(SymbolPredicate declaration, SymbolPredicate type)
        {
            Declaration = declaration;
            Type = type;
        }

        public SymbolPredicate Declaration { get; }

        public SymbolPredicate Type { get; }
    }

    /// <summary>
    /// `forbid multiple D`: the source declarations <see cref="Declaration"/> matches, in groups,
    /// and each declaration of a group of two or more is reported. Without a key the assembly is
    /// one group. With <see cref="KeyReference"/>, from `by base=C`, a declaration joins a group
    /// for each binding of C's variables among its base types; with <see cref="Property"/>, from
    /// `by P`, the group of P's constant value on it.
    /// </summary>
    public sealed class ForbidMultiple : RuleEffect
    {
        /// <param name="keyReference">C's reference, with the variables among its type arguments; null without one.</param>
        /// <param name="variables">C's variables, in the order of their placeholders.</param>
        /// <param name="keyType">C as a test, for the names it needs; null without one.</param>
        /// <param name="property">P's name; null without one.</param>
        public ForbidMultiple(SymbolPredicate declaration, string? keyReference, string[] variables, SymbolPredicate? keyType, string? property)
        {
            Declaration = declaration;
            KeyReference = keyReference;
            Variables = variables.ToImmutableArray();
            KeyType = keyType;
            Property = property;
        }

        public SymbolPredicate Declaration { get; }

        public string? KeyReference { get; }

        public ImmutableArray<string> Variables { get; }

        public SymbolPredicate? KeyType { get; }

        public string? Property { get; }
    }

    /// <summary>
    /// `require counterpart C` and `forbid counterpart C`, with `of $T`: a counterpart is a type
    /// with a base class or interface, at any depth, that is a construction of C, and it belongs to
    /// the declaration of the type C's variable binds to there. A `require` reports each source
    /// declaration <see cref="Owner"/> matches without a counterpart; a `forbid` reports each
    /// counterpart of a declaration <see cref="Owner"/> matches.
    /// </summary>
    public sealed class Counterpart : RuleEffect
    {
        /// <param name="variable">C's type variable, as in "$T".</param>
        /// <param name="reference">C's reference, with the variable among its type arguments, as in "Contoso.View`1[$T]".</param>
        /// <param name="expected">C as written, for {expected}.</param>
        /// <param name="type">C as a test, for the names it needs.</param>
        /// <param name="counterpart">Tests the counterpart.</param>
        /// <param name="owner">Tests the declaration a counterpart belongs to.</param>
        public Counterpart(bool require, string variable, string reference, string expected, SymbolPredicate type, SymbolPredicate counterpart, SymbolPredicate owner)
        {
            Require = require;
            Variable = variable;
            Reference = reference;
            Expected = expected;
            Type = type;
            Declaration = counterpart;
            Owner = owner;
        }

        public bool Require { get; }

        public string Variable { get; }

        public string Reference { get; }

        public string Expected { get; }

        public SymbolPredicate Type { get; }

        /// <summary>Tests the counterpart.</summary>
        public SymbolPredicate Declaration { get; }

        public SymbolPredicate Owner { get; }
    }

    /// <summary>
    /// `forbid type C` and `require type C`: the type a property, field, parameter, local or event
    /// holds, at the type as written. `return C` is the same for what a method, local function or
    /// delegate returns. A `forbid` reports a declaration whose type matches C; a `require` one
    /// whose type doesn't.
    /// </summary>
    public sealed class DeclaredType : RuleEffect
    {
        /// <param name="declaration">Tests the declaration that writes the type; its `in` starts at that declaration.</param>
        /// <param name="type">C, a type test.</param>
        /// <param name="returns">Whether it is the type returned; false for the type held.</param>
        /// <param name="target">What {expected} prints: C as written.</param>
        public DeclaredType(SymbolPredicate declaration, SymbolPredicate type, bool returns, bool require, string target)
        {
            Declaration = declaration;
            Type = type;
            Returns = returns;
            Require = require;
            Target = target;
        }

        public SymbolPredicate Declaration { get; }

        public SymbolPredicate Type { get; }

        public bool Returns { get; }

        public bool Require { get; }

        public string Target { get; }
    }

    /// <summary>
    /// `forbid file "G"`: each declaration of a top-level type that matches
    /// <see cref="Declaration"/>, in a document whose name matches <see cref="File"/>.
    /// </summary>
    public sealed class ForbidFile : RuleEffect
    {
        /// <param name="declaration">Tests the type; its `in` starts at the type.</param>
        public ForbidFile(SymbolPredicate declaration, FileGlob file)
        {
            Declaration = declaration;
            File = file;
        }

        public SymbolPredicate Declaration { get; }

        public FileGlob File { get; }
    }

    /// <summary>
    /// `require file "G"`: each top-level type that matches <see cref="Declaration"/> has a
    /// declaration in a document whose name matches <see cref="File"/>.
    /// </summary>
    public sealed class RequireFile : RuleEffect
    {
        public RequireFile(SymbolPredicate declaration, FileGlob file)
        {
            Declaration = declaration;
            File = file;
        }

        public SymbolPredicate Declaration { get; }

        public FileGlob File { get; }
    }
}
