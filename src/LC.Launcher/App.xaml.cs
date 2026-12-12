using System.Windows;
using System.Windows.Threading;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.State;
using LC.Core.Services;
using LC.Core.Services;

namespace LC.Launcher;

public partial class App : Application
{
    private SettingsRepository? _repository;
    private LauncherViewModel? _viewModel;
    private Mutex? _instanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Single instance: a second launcher would fight over the game files and SQLite.
        _instanceMutex = new Mutex(true, "Global\\LcLauncher.LastChaos.2018", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("LC Launcher is already running.", "LC Launcher", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dataDir);
        Log.Initialize(Path.Combine(dataDir, "logs", "launcher.log"));
        Log.Info($"LC Launcher starting (v{typeof(App).Assembly.GetName().Version}).");

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            Log.Error("Unhandled domain exception", args.ExceptionObject as Exception);
        };

        var config = LauncherConfig.Load(Path.Combine(AppContext.BaseDirectory, LauncherConfig.FileName));
        _repository = new SettingsRepository(Path.Combine(dataDir, "launcher.db"));
        if (!_repository.IntegrityCheck())
        {
            Log.Warn("Launcher database failed its integrity check; a new database will be created.");
            var backup = Path.Combine(dataDir, $"launcher.corrupt-{DateTime.Now:yyyyMMddHHmmss}.db");
            try
            {
                _repository.Dispose();
                File.Move(Path.Combine(dataDir, "launcher.db"), backup);
            }
            catch { }
            _repository = new SettingsRepository(Path.Combine(dataDir, "launcher.db"));
        }
        var state = ClientState.Load(ClientState.DefaultPath(AppContext.BaseDirectory));

        _viewModel = new LauncherViewModel(Dispatcher, config, _repository, state);
        var window = new MainWindow(_viewModel, config);
        MainWindow = window;
        window.Show();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;
        MessageBox.Show(
            "The launcher hit an unexpected problem. Details were written to data\\logs\\launcher.log.\n\n" + e.Exception.Message,
            "LC Launcher",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_viewModel is not null) await _viewModel.DisposeAsync();
            _repository?.Dispose();
            Log.Info("LC Launcher exiting.");
            Log.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown", ex);
        }
        finally
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        base.OnExit(e);
    }
}
