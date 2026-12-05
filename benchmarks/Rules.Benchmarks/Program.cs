using System.Threading.Tasks;
using BenchmarkDotNet.Running;

namespace Rules.Benchmarks
{
    public static class Program
    {
        /// <summary>
        /// `report` prints what each generated analyzer reports on each corpus, and how long it takes.
        /// Anything else goes to BenchmarkDotNet, as in `--filter *Compiler*`.
        /// </summary>
        public static async Task Main(string[] args)
        {
            if (args is ["report"])
            {
                await Report.RunAsync();
                return;
            }

            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        }
    }
}
