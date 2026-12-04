using Microsoft.CodeAnalysis;

namespace Rules.Engine
{
    /// <summary>One rule of a rule set: its descriptor and its effect.</summary>
    public sealed class RuleDefinition
    {
        public RuleDefinition(DiagnosticDescriptor descriptor, string title, RuleEffect effect)
        {
            Descriptor = descriptor;
            Title = title;
            Effect = effect;
        }

        public DiagnosticDescriptor Descriptor { get; }

        public string Title { get; }

        public RuleEffect Effect { get; }
    }

    /// <summary>What a rule checks. Mirrors the Effect production of grammar/rules.ebnf.</summary>
    public abstract class RuleEffect
    {
    }

    /// <summary>`forbid Target`: any reference to a matching symbol is a violation.</summary>
    public sealed class ForbidUse : RuleEffect
    {
        public ForbidUse(SymbolPredicate target) => Target = target;

        public SymbolPredicate Target { get; }
    }
}
