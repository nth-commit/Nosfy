using MiniDsl;
using Nosfy.Compiler.Binding;

namespace Nosfy.Compiler.Language
{
    /// <summary>
    /// Nosfy's binding, which checks a parsed rule set and lowers it to the bound model. Anything
    /// the grammar allows but the compiler can't generate yet is reported as NOSFY002 at the
    /// construct's span, so authors see exactly which feature is missing. <c>Compile</c>, which
    /// MiniDsl generates, runs <see cref="NosfyLexer"/>, <see cref="NosfyGrammar"/> and this binding.
    /// </summary>
    /// <remarks>
    /// <see cref="Prepare"/> reads the <see cref="FileFacts"/> from the syntax: the file's
    /// namespace, usings, selector names and rule IDs. The generated binding then calls
    /// <see cref="Process"/> for each binding unit: the file, each selector and each rule. Each
    /// binds on its own, once, when something first reads it: the file reads every selector, then
    /// every rule, and a condition that names a selector reads it, so a selector binds before what
    /// uses it, wherever it is in the file. A selector that reads itself, through others or not, is
    /// a loop. Each unit binds in its own <see cref="BindSession"/>, which holds the binder of each
    /// section of the file, as the grammar lays them out: <see cref="FileBinder"/>,
    /// <see cref="SelectorBinder"/>, <see cref="RuleBinder"/>, <see cref="EffectBinder"/>,
    /// <see cref="FixBinder"/>, <see cref="ConditionBinder"/> and the rest. Each binder returns
    /// its problems with its value, in a <see cref="Bound{T}"/>, so the unit's result carries
    /// them, and what one unit binds can't change what another sees.
    /// </remarks>
    [GeneratedCompiler(
        typeof(NosfyGrammar),
        Binds = typeof(BoundItem),
        Context = typeof(FileFacts),
        Input = typeof(BindOptions),
        BindingUnits = new[] { "File", "Selector", "Typeset", "Rule" })]
    public static partial class NosfyCompiler
    {
        private static partial FileFacts Prepare(NosfyGrammar.FileSyntax root, BindOptions input) => FileFacts.Of(root, input);

        private static partial Bound<BoundItem> Process(BindingUnit unit, Binding binding) => BindSession.Process(unit, binding);
    }
}
