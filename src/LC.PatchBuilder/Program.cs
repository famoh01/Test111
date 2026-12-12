using System.Windows;

namespace LC.PatchBuilder;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--self-check"))
        {
            Console.WriteLine("builder self-check placeholder");
            return;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new Window { Title = "LC Patch Builder", Width = 400, Height = 200 });
    }
}
