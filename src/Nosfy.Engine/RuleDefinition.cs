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
        public RuleCase(DiagnosticDescriptor descriptor, RuleEffect effect)
        {
            Descriptor = descriptor;
            Effect = effect;
        }

        public DiagnosticDescriptor Descriptor { get; }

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
        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.Attribute"/>.</param>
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
        /// <param name="attribute">The attribute type's name, as for <see cref="SymbolPredicate.Attribute"/>.</param>
        public RequireAttribute(SymbolPredicate declaration, string attribute)
        {
            Declaration = declaration;
            Attribute = attribute;
        }

        public SymbolPredicate Declaration { get; }

        public string Attribute { get; }
    }

    /// <summary>
    /// `require implements X`: each class, struct or interface that matches
    /// <see cref="Declaration"/>, other than a static class, implements an interface, directly or
    /// not, that matches <see cref="Type"/>.
    /// </summary>
    public sealed class RequireImplements : RuleEffect
    {
        /// <param name="type">X: tests each interface on its own.</param>
        /// <param name="target">What {target} prints.</param>
        public RequireImplements(SymbolPredicate declaration, SymbolPredicate type, string target)
            : this(declaration, type, target, new string[0], new TypeBinding[0])
        {
        }

        /// <param name="type">X: tests each interface on its own, with its type variables bound.</param>
        /// <param name="variables">The type variables, as in "$T", in the order of the message's slots after {expected}.</param>
        /// <param name="bindings">The conditions that bind <paramref name="variables"/>; <paramref name="declaration"/> tests them too, with each variable as '_'.</param>
        public RequireImplements(SymbolPredicate declaration, SymbolPredicate type, string target, string[] variables, TypeBinding[] bindings)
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
    /// `require derives X`: each class that matches <see cref="Declaration"/>, other than a static
    /// class, has a base class, however far up, that matches <see cref="Type"/>.
    /// </summary>
    public sealed class RequireDerives : RuleEffect
    {
        /// <param name="type">X: tests each base class on its own.</param>
        /// <param name="target">What {target} prints.</param>
        public RequireDerives(SymbolPredicate declaration, SymbolPredicate type, string target)
            : this(declaration, type, target, new string[0], new TypeBinding[0])
        {
        }

        /// <param name="type">X: tests each base class on its own, with its type variables bound.</param>
        /// <param name="variables">The type variables, as in "$T", in the order of the message's slots after {expected}.</param>
        /// <param name="bindings">The conditions that bind <paramref name="variables"/>; <paramref name="declaration"/> tests them too, with each variable as '_'.</param>
        public RequireDerives(SymbolPredicate declaration, SymbolPredicate type, string target, string[] variables, TypeBinding[] bindings)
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
    /// A `require`'s top-level `implements N` or `derives N` whose type arguments bind type
    /// variables, as in <c>implements Contoso.IValidator&lt;$T&gt;</c>: each construction of N that
    /// a declaration implements, or derives from, binds them to its type arguments.
    /// </summary>
    public sealed class TypeBinding
    {
        private TypeBinding(bool derives, string reference)
        {
            IsDerives = derives;
            Reference = reference;
        }

        /// <param name="reference">N, as for <see cref="SymbolPredicate.Symbol"/>, with its variables, as in "Contoso.IValidator`1[$T]".</param>
        public static TypeBinding Implements(string reference) => new TypeBinding(false, reference);

        /// <param name="reference">N, as for <see cref="SymbolPredicate.Symbol"/>, with its variables, as in "Contoso.HandlerBase`1[$T]".</param>
        public static TypeBinding Derives(string reference) => new TypeBinding(true, reference);

        /// <summary>Whether N is a base class, however far up; otherwise an interface, directly or not.</summary>
        public bool IsDerives { get; }

        public string Reference { get; }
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
