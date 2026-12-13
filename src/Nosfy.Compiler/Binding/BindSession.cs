using Microsoft.CodeAnalysis.Text;
using Nosfy.Compiler.Language;

namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// One node's binding: the file's facts, the binding that reads other nodes, and the binder
    /// of each section of the file. Each node binds in a session of its own, which holds nothing
    /// that changes: the binders return their problems with their values, in
    /// <see cref="Bound{T}"/>.
    /// </summary>
    internal sealed class BindSession
    {
        private BindSession(NosfyCompiler.Binding binding, string ruleId)
        {
            Binding = binding;
            Facts = binding.Context;
            RuleId = ruleId;
            File = new FileBinder(this);
            References = new ReferenceBinder(this);
            Selectors = new SelectorBinder(this);
            Typesets = new TypesetBinder(this);
            Rules = new RuleBinder(this);
            Effects = new EffectBinder(this);
            Fixes = new FixBinder(this);
            Templates = new TemplateBinder(this);
            Conditions = new ConditionBinder(this);
        }

        /// <summary>What the file says before anything binds.</summary>
        public FileFacts Facts { get; }

        /// <summary>The binding that calls <see cref="Process"/>, to read other nodes.</summary>
        public NosfyCompiler.Binding Binding { get; }

        /// <summary>The ID of the rule this node is, for the TODO markers its fixes write; empty for any other node.</summary>
        public string RuleId { get; }

        /// <summary>The methods `custom` may call; null when there is no rules project to check.</summary>
        public CustomMethods? Customs => Facts.Options.Customs;

        /// <summary>The rules file, to place C# errors in templates; without it they go on the whole template.</summary>
        public SourceText? Source => Facts.Options.Source;

        /// <summary>The generated analyzer's full name, whose partial class holds `custom` methods.</summary>
        public string AnalyzerType => Facts.AnalyzerType;

        public FileBinder File { get; }

        public ReferenceBinder References { get; }

        public SelectorBinder Selectors { get; }

        public TypesetBinder Typesets { get; }

        public RuleBinder Rules { get; }

        public EffectBinder Effects { get; }

        public FixBinder Fixes { get; }

        public TemplateBinder Templates { get; }

        public ConditionBinder Conditions { get; }

        /// <summary>
        /// The binding of <paramref name="unit"/>: the file, a selector, a typeset or a rule binds on its own,
        /// and everything else binds inside one of them.
        /// </summary>
        public static Bound<BoundItem> Process(NosfyCompiler.BindingUnit unit, NosfyCompiler.Binding binding) => unit switch
        {
            NosfyGrammar.FileSyntax file => new BindSession(binding, "").File.Bind(file).Select(set => (BoundItem)set),
            NosfyGrammar.SelectorSyntax selector => new BindSession(binding, "").Selectors.Bind(selector).Select(condition => (BoundItem)condition),
            NosfyGrammar.TypesetSyntax typeset => new BindSession(binding, "").Typesets.Bind(typeset).Select(condition => (BoundItem)condition),
            NosfyGrammar.RuleSyntax rule => new BindSession(binding, RuleBinder.RuleId(rule).Text).Rules.Bind(rule).Select(r => (BoundItem)r),
        };
    }
}
