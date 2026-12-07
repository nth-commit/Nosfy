using System.Threading.Tasks;
using MiniDsl.LanguageServer.Server;

namespace Nosfy.LanguageServer
{
    /// <summary>Runs Nosfy's language server over stdio, as an editor starts it.</summary>
    public static class Program
    {
        public static Task Main() => DslServer.RunOverStdioAsync(NosfyLanguage.Create(NosfyHost.Editor));
    }
}
