namespace Nosfy.Compiler.Binding
{
    /// <summary>
    /// A binder of one section of a file. It reaches the file's facts and the other sections'
    /// binders through its <see cref="BindSession"/>, and returns its problems with its values.
    /// </summary>
    internal abstract class SectionBinder
    {
        protected SectionBinder(BindSession session) => Session = session;

        protected BindSession Session { get; }

        protected ReferenceBinder References => Session.References;

        protected SelectorBinder Selectors => Session.Selectors;

        protected TypesetBinder Typesets => Session.Typesets;

        protected RuleBinder Rules => Session.Rules;

        protected EffectBinder Effects => Session.Effects;

        protected FixBinder Fixes => Session.Fixes;

        protected TemplateBinder Templates => Session.Templates;

        protected ConditionBinder Conditions => Session.Conditions;
    }
}
