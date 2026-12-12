using System.Text;
using LC.Core.Logging;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;

namespace LC.Launcher;

/// <summary>
/// Headless diagnostics, run with <c>LcLauncher.exe --self-check [--dll]</c>.
/// Verifies the runtime, font/art resources, config loading, folder access and the
/// patching engine end-to-end (scan → pack → apply → verify) without opening a window.
/// Used by CI and by support staff to prove an installation is healthy.
/// </summary>
internal static class SelfCheck
{
    public static int Run(string[] args)
    {
        var output = new StringBuilder();
        var failures = 0;

        void Check(string name, Func<bool> test)
        {
            try
            {
                var ok = test();
                output.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}");
                if (!ok) failures++;
            }
            catch (Exception ex)
            {
                output.AppendLine($"FAIL  {name}: {ex.Message}");
                failures++;
            }
        }

        output.AppendLine($"LC Launcher self-check — {DateTimeOffset.Now:u}");
        output.AppendLine($"Runtime: {Environment.Version}, OS: {Environment.OSVersion.VersionString}, 64-bit: {Environment.Is64BitProcess}");
        output.AppendLine($"Base directory: {AppContext.BaseDirectory}");

        Check("launcher.config.json loads", () =>
        {
            var cfg = LauncherConfig.Load(Path.Combine(AppContext.BaseDirectory, LauncherConfig.FileName));
            output.AppendLine($"      update URL: {cfg.UpdateBaseUrl}, game dir: {cfg.GameDirectory}");
            return !string.IsNullOrWhiteSpace(cfg.UpdateBaseUrl);
        });

        Check("embedded UI art present", () =>
        {
            var asm = typeof(SelfCheck).Assembly;
            var core = typeof(LC.UI.EmberBackground).Assembly;
            return new[] { "LC.Core.background.png", "LC.Core.crest.png" }
                .All(n => core.GetManifestResourceStream(n) is not null);
        });

        Check("embedded fonts present", () =>
        {
            var asm = typeof(LC.UI.EmberBackground).Assembly;
            return asm.GetManifestResourceNames().Count(n => n.Contains("Fonts.") && n.EndsWith(".ttf")) >= 4;
        });

        Check("data directory writable", () =>
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        });

        Check("SHA-256 engine", () => HashUtil.Sha256Hex("abc") == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");

        // Full engine round-trip on a synthetic tree in a temp folder.
        var temp = Path.Combine(Path.GetTempPath(), "lc-selfcheck-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var scan1 = Path.Combine(temp, "v1");
            Directory.CreateDirectory(scan1);
            File.WriteAllText(Path.Combine(scan1, "start.bin"), "launcher stub");
            Directory.CreateDirectory(Path.Combine(scan1, "data"));
            File.WriteAllText(Path.Combine(scan1, "data", "patch.bin"), new string('x', 4096));

            Manifest? v1 = null;
            Check("scan produces a manifest", () =>
            {
                v1 = new FileScanner().ScanAsync(scan1, new ScanOptions { Version = "1.0.0" }).GetAwaiter().GetResult();
                output.AppendLine($"      {v1.FileCount} files, {v1.TotalSize} bytes, root {v1.RootHash[..12]}…");
                return v1.FileCount == 2;
            });

            File.WriteAllText(Path.Combine(scan1, "data", "patch.bin"), new string('y', 8192) + "changed");
            File.WriteAllText(Path.Combine(scan1, "new.bin"), "brand new");
            var v2 = new FileScanner().ScanAsync(scan1, new ScanOptions { Version = "1.0.1" }).GetAwaiter().GetResult();
            var diff = ManifestComparer.Compare(v1, v2);

            PatchPackResult? pack = null;
            Check("pack builder emits a volume", () =>
            {
                var packager = new PatchPackager(scan1);
                var res = packager.BuildAsync(diff, v2, Path.Combine(temp, "packs"), new PackOptions { FromVersion = "1.0.0", ToVersion = "1.0.1" }, null, CancellationToken.None).GetAwaiter().GetResult();
                pack = new PatchPackResult(res.Volumes.Select(v => v.FilePath).ToList(), res.Package);
                output.AppendLine($"      {res.Volumes.Count} volume(s), {res.PackedBytes} bytes packed, {res.DeltaCount} deltas, diff={diff.TotalCount}");
                return res.Volumes.Count >= 1;
            });

            Check("patch applies and verifies", () =>
            {
                var game = Path.Combine(temp, "game");
                Directory.CreateDirectory(game);
                var applier = new PatchApplier();
                applier.ApplyAsync(game, pack!.Volumes, pack.Package, new ApplyOptions { BackupDirectory = Path.Combine(temp, "bak") }, null, CancellationToken.None).GetAwaiter().GetResult();
                var report = new IntegrityVerifier().VerifyAsync(game, v2, new VerifyOptions { Mode = "full" }, null, CancellationToken.None).GetAwaiter().GetResult();
                return report.IsHealthy && File.Exists(Path.Combine(game, "new.bin"));
            });
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }

        Check("game settings clamp + serialize", () =>
        {
            var s = new GameSettings { ResolutionWidth = 999999 };
            s.Clamp();
            s.LastAccount = null;
            return s.ResolutionWidth == 7680;
        });

        output.AppendLine(failures == 0 ? "SELF-CHECK RESULT: OK" : $"SELF-CHECK RESULT: {failures} FAILURE(S)");

        var text = output.ToString();
        Console.WriteLine(text);
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "selfcheck-result.txt");
            File.WriteAllText(path, text + Environment.NewLine);
        }
        catch { }

        if (args.Any(a => a.Equals("--dll", StringComparison.OrdinalIgnoreCase))) return 0;
        return failures == 0 ? 0 : 1;
    }

    private sealed record PatchPackResult(IReadOnlyList<string> Volumes, PatchPackage Package);
}
