using MiniDsl.LanguageServer;
using Nosfy.LanguageServer;

namespace Nosfy.Playground
{
    /// <summary>The playground's language: Nosfy's, for a server in a browser. The project's PlaygroundCreate names <see cref="Create"/>.</summary>
    public static class PlaygroundLanguage
    {
        public static DslLanguage Create() => NosfyLanguage.Create(NosfyHost.Browser);
    }
}
