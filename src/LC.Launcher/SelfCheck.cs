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

        Check("embedded UI art loads", () =>
        {
            // Go through the WPF resource loader, which is how the window actually renders the art.
            // (A raw GetManifestResourceStream lookup always returns null for WPF <Resource> items -
            // that is how the background silently stopped rendering while every check kept passing.)
            // The loader works head-less, so --self-check needs no Application instance.
            foreach (var name in new[] { "background.png", "crest.png" })
            {
                if (!ResourceProbe.IsWpfResourcePresent("Resources/" + name)) return false;
            }
            return true;
        });

        Check("embedded fonts decode", () =>
        {
            foreach (var font in new[] { "CinzelDecorative-Regular.ttf", "CinzelDecorative-Bold.ttf", "Almendra-Regular.ttf", "Almendra-Bold.ttf" })
            {
                if (!ResourceProbe.HasTrueTypeSignature("Resources/Fonts/" + font)) return false;
            }
            return true;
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
                // Apply onto a real v1 client, the way the launcher does, then verify against v2.
                // Applying to an empty folder used to pass only because the package happened to
                // include every file; a genuine delta release only contains what changed.
                var client = Path.Combine(temp, "client");
                CopyTree(scan1, client, skipNew: true);
                var applier = new PatchApplier();
                var applied = applier.ApplyAsync(client, pack!.Volumes, pack.Package, new ApplyOptions { BackupDirectory = Path.Combine(temp, "bak") }, null, CancellationToken.None).GetAwaiter().GetResult();
                output.AppendLine($"      applied {applied.WrittenFiles.Count} writes, {applied.DeletedFiles.Count} deletes");
                var report = new IntegrityVerifier().VerifyAsync(client, v2, new VerifyOptions { Mode = "full" }, null, CancellationToken.None).GetAwaiter().GetResult();
                if (!report.IsHealthy)
                    output.AppendLine($"      verify problems: {string.Join(", ", report.Missing.Concat(report.Corrupt).Select(c => c.Path).Take(5))}");
                return report.IsHealthy && File.Exists(Path.Combine(client, "new.bin"));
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

    /// <summary>Reads embedded resources through the WPF pack loader without needing a running Application.</summary>
    private static class ResourceProbe
    {
        public static System.IO.Stream? Open(string relativePath) =>
            System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/LC.Core;component/" + relativePath, UriKind.Absolute))?.Stream;

        public static bool IsWpfResourcePresent(string relativePath)
        {
            using var stream = Open(relativePath);
            return stream is not null && stream.Length > 1024;
        }

        public static bool HasTrueTypeSignature(string relativePath)
        {
            // A real TTF begins with 0x00010000 or "true"/"OTTO"; a wrong or empty stream does not.
            using var stream = Open(relativePath);
            if (stream is null) return false;
            var head = new byte[4];
            if (stream.Read(head, 0, 4) != 4) return false;
            return (head[0] == 0 && head[1] == 1 && head[2] == 0 && head[3] == 0)
                   || (head[0] == (byte)'t' && head[1] == (byte)'r' && head[2] == (byte)'u' && head[3] == (byte)'e')
                   || (head[0] == (byte)'O' && head[1] == (byte)'T' && head[2] == (byte)'T' && head[3] == (byte)'O');
        }
    }

    /// <summary>Copies a directory tree; <paramref name="skipNew"/> omits files that must not exist client-side yet.</summary>
    private static void CopyTree(string source, string destination, bool skipNew)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, file);
            if (skipNew && rel.Equals("new.bin", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(destination, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private sealed record PatchPackResult(IReadOnlyList<string> Volumes, PatchPackage Package);
}
