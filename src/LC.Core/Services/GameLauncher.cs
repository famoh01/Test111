using System.ComponentModel;
using System.Diagnostics;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Util;

namespace LC.Core.Services;

public sealed record GameLaunchResult(bool Started, int ProcessId, string ExecutablePath, string? Error = null);

/// <summary>
/// Starts the game client. Supports the common Last Chaos launch chains:
///  * directly starting the client executable (LastChaos.exe) in the game folder
///  * starting the official start.bin / updater stub with arguments
///  * optional elevation (UAC) for legacy clients that write to Program Files
/// The launcher verifies the executable exists first and reports a helpful error instead of
/// silently doing nothing.
/// </summary>
public sealed class GameLauncher
{
    private readonly LauncherConfig _config;
    private Process? _lastProcess;

    public GameLauncher(LauncherConfig config) => _config = config;

    public bool IsGameRunning()
    {
        if (_lastProcess is { HasExited: false }) return true;
        var clientName = Path.GetFileNameWithoutExtension(_config.ClientExecutable);
        return !string.IsNullOrEmpty(clientName) && FileOps.IsProcessRunning(clientName);
    }

    public string? PendingExecutable
    {
        get
        {
            var candidates = new[] { _config.ClientExecutable, _config.GameExecutable }
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in candidates)
            {
                try
                {
                    var path = PathUtil.ResolveInside(_config.GameDirectory, candidate);
                    if (File.Exists(path)) return path;
                }
                catch (PathTraversalException)
                {
                    Log.Warn($"Configured executable '{candidate}' escapes the game directory; ignoring.");
                }
            }
            return null;
        }
    }

    /// <summary>Launches the game. Must be called on a UI thread-free context; returns immediately.</summary>
    public GameLaunchResult Start(GameSettings settings)
    {
        var exe = PendingExecutable;
        if (exe is null)
        {
            return new GameLaunchResult(false, 0, string.Empty,
                $"{_config.ClientExecutable} was not found in {_config.GameDirectory}. Verify that the game is installed in the folder configured in launcher.config.json.");
        }

        if (IsGameRunning())
        {
            return new GameLaunchResult(false, 0, exe, "The game is already running.");
        }

        var arguments = BuildArguments(settings);
        var workingDir = Path.GetDirectoryName(exe)!;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = workingDir,
            UseShellExecute = true
        };
        if (!string.IsNullOrWhiteSpace(arguments)) psi.Arguments = arguments;
        if (_config.RequireElevation) psi.Verb = "runas";

        try
        {
            var process = Process.Start(psi);
            if (process is null)
            {
                return new GameLaunchResult(false, 0, exe, "Windows did not return a process handle.");
            }
            _lastProcess = process;
            Log.Info($"Started '{exe} {arguments}' (pid {process.Id}).");
            return new GameLaunchResult(true, process.Id, exe);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new GameLaunchResult(false, 0, exe, "Launch was cancelled at the Windows elevation prompt.");
        }
        catch (Exception ex)
        {
            Log.Error("Game launch failed", ex);
            return new GameLaunchResult(false, 0, exe, $"Could not start the game: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds the command line. The launcher does not pass credentials on the command line
    /// (visible to other users via WMI); only display/launch parameters are forwarded.
    /// </summary>
    private string BuildArguments(GameSettings settings)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_config.ClientArguments)) parts.Add(_config.ClientArguments.Trim());

        // Standard Last Chaos client switches; unknown switches are harmless for clients that ignore them.
        parts.Add(settings.Fullscreen ? "-fullscreen" : "-windowed");
        if (settings.WindowedBorderless) parts.Add("-borderless");
        parts.Add($"-res {settings.ResolutionWidth}x{settings.ResolutionHeight}");
        if (settings.VideoPreset == VideoPreset.Performance) parts.Add("-lowdetail");
        else if (settings.VideoPreset == VideoPreset.Quality) parts.Add("-highdetail");
        if (!settings.VSync) parts.Add("-novsync");
        parts.Add($"-volume {settings.MasterVolume}");
        parts.Add($"-lang {settings.Language}");
        if (!string.IsNullOrWhiteSpace(settings.ExtraArguments)) parts.Add(settings.ExtraArguments.Trim());

        return string.Join(' ', parts.Select(QuoteIfNeeded));
    }

    private static string QuoteIfNeeded(string value) =>
        value.Contains(' ') && !(value.StartsWith('"') && value.EndsWith('"')) ? $"\"{value}\"" : value;

    /// <summary>Pipes the configured settings into a legacy INI file when the operator enabled mirroring.</summary>
    public void WriteIniMirror(GameSettings settings, string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(settings.IniMirrorFile)) return;
        try
        {
            var path = PathUtil.ResolveInside(gameDirectory, settings.IniMirrorFile);
            IniFile.Update(path, "GRAPHIC", new Dictionary<string, string>
            {
                ["Width"] = settings.ResolutionWidth.ToString(),
                ["Height"] = settings.ResolutionHeight.ToString(),
                ["FullScreen"] = settings.Fullscreen ? "1" : "0",
                ["Vsync"] = settings.VSync ? "1" : "0"
            });
            IniFile.Update(path, "SOUND", new Dictionary<string, string>
            {
                ["MasterVolume"] = settings.MasterVolume.ToString(),
                ["BgmVolume"] = settings.MusicVolume.ToString(),
                ["EffectVolume"] = settings.EffectsVolume.ToString()
            });
            IniFile.Update(path, "NETWORK", new Dictionary<string, string>
            {
                ["Language"] = settings.Language,
                ["Region"] = settings.Region
            });
            Log.Info($"Game settings mirrored to {path}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not write settings mirror: {ex.Message}");
        }
    }
}
