using System.Windows;
using System.Windows.Threading;
using LC.Core.Build;
using LC.Core.Logging;

namespace LC.PatchBuilder;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var dataDir = Path.Combine(AppContext.BaseDirectory, "builder-state");
        Directory.CreateDirectory(dataDir);
        Log.Initialize(Path.Combine(dataDir, "logs", "builder.log"));
        Log.Info($"LC Patch Builder starting v{typeof(App).Assembly.GetName().Version}.");

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled builder exception", args.Exception);
            args.Handled = true;
            MessageBox.Show("The patch builder hit an unexpected problem:\n\n" + args.Exception.Message +
                            "\n\nDetails are in builder-state\\logs\\builder.log.", "LC Patch Builder", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled domain exception", args.ExceptionObject as Exception);

        var project = BuilderProject.Load(BuilderProject.FileName);
        var window = new MainWindow(project);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("LC Patch Builder exiting.");
        Log.Shutdown();
        base.OnExit(e);
    }
}
