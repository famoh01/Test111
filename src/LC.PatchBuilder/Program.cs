using System.Windows;

namespace LC.PatchBuilder;

/// <summary>Entry point. Supports a headless <c>--self-check</c> used by CI.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--self-check", StringComparison.OrdinalIgnoreCase)))
        {
            return BuilderSelfCheck.Run(args);
        }

        if (args.Any(a => a.Equals("--render-screens", StringComparison.OrdinalIgnoreCase)))
        {
            return ScrollFreeScreens.Run(args);
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
