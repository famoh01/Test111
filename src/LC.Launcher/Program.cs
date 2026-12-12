using System.Windows;
using LC.Core.Logging;

namespace LC.Launcher;

/// <summary>
/// Explicit entry point (instead of the generated one) so the launcher can run headless
/// self-checks in CI without needing an interactive desktop session.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--self-check", StringComparison.OrdinalIgnoreCase)))
        {
            return SelfCheck.Run(args);
        }

        if (args.Any(a => a.Equals("--render-screens", StringComparison.OrdinalIgnoreCase)))
        {
            return ScreenshotRunner.Run(args);
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
