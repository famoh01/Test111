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
            // The pack:// scheme is registered by WPF's Application type. Creating one (and never
            // calling Run) makes Application.GetResourceStream resolve component resources in a
            // headless process, which is exactly what the resource assertions need.
            EnsureWpfResourceContext();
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

    /// <summary>Registers the pack:// URI scheme without showing a window.</summary>
    private static void EnsureWpfResourceContext()
    {
        if (Application.Current is not null) return;
        try
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not create a WPF Application for resource probing: {ex.Message}");
        }
    }
}
