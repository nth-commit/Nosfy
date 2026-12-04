using System;

namespace Contoso.Minimal.Consumer
{
    public static class Program
    {
        public static void Main()
        {
            var started = DateTime.UtcNow;   // MIN001
            Console.WriteLine(started);      // MIN002 (an error by default; see .editorconfig)
        }
    }
}
