using System;
using System.Threading.Tasks;

namespace Contoso.Minimal.Consumer
{
    public static class Program
    {
        public static void Main()
        {
            var started = DateTime.UtcNow;   // MIN001
            Console.WriteLine(started);      // MIN002 (an error by default; see .editorconfig)

            var name = Environment.GetEnvironmentVariable("NAME");   // fine: Program is the entry point
            Console.WriteLine(new Greeter().Greet(name));            // MIN002
        }
    }

    public class Greeter
    {
        public string Greet(string? name) =>
            "Hello, " + (name ?? Environment.GetEnvironmentVariable("USER"));   // MIN003
    }

    public class Orders
    {
        public Guid Place() => OrderIds.Next();

        public Guid Copy() => Guid.NewGuid();   // MIN005
    }

    // MIN005 allows this class by name. If it's renamed here and not in Minimal.nosfy, the build fails with NOSFY020.
    public static class OrderIds
    {
        public static Guid Next() => Guid.NewGuid();
    }

    public class Loader
    {
        public async Task<string> Load(Task<string> name)
        {
            await Task.Yield();
            return name.Result;   // MIN004
        }
    }
}
