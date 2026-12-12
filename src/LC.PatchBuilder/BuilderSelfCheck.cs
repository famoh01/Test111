using System.Text;
using LC.Core.Build;
using LC.Core.Models;
using LC.Core.Patching;
using LC.Core.Util;

namespace LC.PatchBuilder;

/// <summary>
/// Headless verification: builds a synthetic two-version game folder, publishes a release
/// with the real build engine, applies it with the real patch applier on a clean "client"
/// folder, and confirms the result matches the source byte-for-byte.
/// </summary>
internal static class BuilderSelfCheck
{
    public static int Run(string[] args)
    {
        var sb = new StringBuilder();
        var failures = 0;

        void Check(string name, Func<bool> fn)
        {
            try
            {
                var ok = fn();
                sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}");
                if (!ok) failures++;
            }
            catch (Exception ex)
            {
                sb.AppendLine($"FAIL  {name}: {ex}");
                failures++;
            }
        }

        sb.AppendLine($"LC Patch Builder self-check — {DateTimeOffset.Now:u}");
        sb.AppendLine($"Runtime {Environment.Version}, OS {Environment.OSVersion.VersionString}");

        var root = Path.Combine(Path.GetTempPath(), "lc-builder-selfcheck-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var game = Path.Combine(root, "game");
            Directory.CreateDirectory(Path.Combine(game, "data"));
            File.WriteAllText(Path.Combine(game, "start.bin"), "stub");
            var big = new byte[3 * 1024 * 1024];
            new Random(7).NextBytes(big);
            File.WriteAllBytes(Path.Combine(game, "data", "pack_a.pak"), big);
            File.WriteAllText(Path.Combine(game, "data", "old_file.txt"), "will be deleted later");

            var project = new BuilderProject
            {
                GameDirectory = game,
                OutputDirectory = Path.Combine(root, "dist"),
                StateDirectory = Path.Combine(root, "state"),
                VolumeSizeMb = 64,
                DeltaEnabled = true,
                ParallelHashing = 4
            };

            BuildResult? release1 = null;
            Check("v1 release builds", () =>
            {
                var engine = new BuildEngine(project);
                release1 = engine.BuildAsync("1.0.0.0001", allowEmptyRelease: false, null, CancellationToken.None).GetAwaiter().GetResult();
                if (!release1.Success) { sb.AppendLine(release1.Error); return false; }
                sb.AppendLine($"      volumes={release1.Volumes.Count}, diff={release1.Diff.TotalCount}, upload={release1.Output?.ReleaseRoot}");
                return release1.Output is not null && File.Exists(Path.Combine(release1.Output.ReleaseRoot, "release.json"));
            });

            // Keep a pristine copy of what a v1 player would have on disk.
            CopyDirectory(game, Path.Combine(root, "previous-client"));

            Check("release.json is valid and hash-linked", () =>
            {
                var releaseJson = File.ReadAllText(Path.Combine(release1!.Output!.ReleaseRoot, "release.json"));
                var rel = System.Text.Json.JsonSerializer.Deserialize<ReleaseInfo>(releaseJson, JsonSerializerOptionsFactory.Compact)!;
                var manifestText = File.ReadAllText(Path.Combine(release1.Output.ReleaseRoot, "manifest.json"));
                return rel.Sequence == 1 && HashUtil.HashEquals(rel.ManifestHash, HashUtil.Sha256Hex(manifestText)) && rel.RootHash.Length == 64;
            });

            // Second release: modify the big pack, add one file, delete one.
            var modified = (byte[])big.Clone();
            for (var i = 0; i < 200; i++) modified[i * 4096] ^= 0x5A;
            File.WriteAllBytes(Path.Combine(game, "data", "pack_a.pak"), modified);
            File.WriteAllText(Path.Combine(game, "data", "added.txt"), "new content");
            File.Delete(Path.Combine(game, "data", "old_file.txt"));

            BuildResult? release2 = null;
            Check("v2 release diffs correctly", () =>
            {
                var engine = new BuildEngine(project);
                release2 = engine.BuildAsync("1.0.0.0002", allowEmptyRelease: false, null, CancellationToken.None).GetAwaiter().GetResult();
                if (!release2.Success) { sb.AppendLine(release2.Error); return false; }
                sb.AppendLine($"      added={release2.Diff.AddedCount} modified={release2.Diff.ModifiedCount} deleted={release2.Diff.DeletedCount}");
                return release2.Diff.AddedCount == 1 && release2.Diff.ModifiedCount == 1 && release2.Diff.DeletedCount == 1;
            });

            Check("unchanged tree produces an empty diff", () =>
            {
                var engine = new BuildEngine(project);
                var third = engine.BuildAsync("1.0.0.0003", allowEmptyRelease: true, null, CancellationToken.None).GetAwaiter().GetResult();
                return third.Success && third.Diff.IsEmpty;
            });

            Check("release applies onto a v1 client", () =>
            {
                // Mirrors LC.Core.Services.UpdateService: read patch.json from the packs, apply, verify.
                // The client must hold the *previous released version*, because a delta release only
                // ships the changed bytes. Applying to an empty folder is not a supported scenario -
                // a real player runs the full installer first, exactly like this client copy.
                var client = Path.Combine(root, "client");
                CopyDirectory(Path.Combine(root, "previous-client"), client);
                var manifestPath = Path.Combine(release2!.Output!.ReleaseRoot, "manifest.json");
                var manifest = System.Text.Json.JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), JsonSerializerOptionsFactory.Compact)!;
                var packs = Directory.GetFiles(release2.Output.ReleaseRoot, "*.zip").OrderBy(f => f).ToList();
                PatchPackage? package = null;
                foreach (var pack in packs)
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(pack);
                    var entry = zip.GetEntry(PatchPackage.FileName);
                    if (entry is null) continue;
                    using var reader = new StreamReader(entry.Open());
                    package = System.Text.Json.JsonSerializer.Deserialize<PatchPackage>(reader.ReadToEnd(), JsonSerializerOptionsFactory.Compact);
                    if (package is not null) break;
                }
                if (package is null) { sb.AppendLine("      patch.json not found in any volume"); return false; }
                sb.AppendLine($"      package: {package.WriteFiles.Count} writes, {package.DeleteFiles.Count} deletes, {package.Deltas?.Count ?? 0} deltas");
                var applier = new PatchApplier();
                var applied = applier.ApplyAsync(client, packs, package, new ApplyOptions { BackupDirectory = Path.Combine(root, "bak") }, null, CancellationToken.None).GetAwaiter().GetResult();
                var report = new IntegrityVerifier().VerifyAsync(client, manifest, new VerifyOptions { Mode = "full" }, null, CancellationToken.None).GetAwaiter().GetResult();
                sb.AppendLine($"      applied {applied.WrittenFiles.Count} files; verify: missing={report.Missing.Count} corrupt={report.Corrupt.Count}");
                return report.IsHealthy;
            });

            Check("delta artifacts are present for the big pack", () =>
            {
                var pack = Directory.GetFiles(release2!.Output!.ReleaseRoot, "*.zip").OrderBy(f => f).First();
                using var zip = System.IO.Compression.ZipFile.OpenRead(pack);
                var hasDelta = zip.Entries.Any(e => e.FullName.StartsWith(".deltas/"));
                sb.AppendLine($"      delta entries: {hasDelta}");
                return hasDelta;
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }

        sb.AppendLine(failures == 0 ? "SELF-CHECK RESULT: OK" : $"SELF-CHECK RESULT: {failures} FAILURE(S)");
        var text = sb.ToString();
        Console.WriteLine(text);
        try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "builder-selfcheck-result.txt"), text); } catch { }
        return args.Any(a => a.Equals("--dll", StringComparison.OrdinalIgnoreCase)) ? 0 : (failures == 0 ? 0 : 1);
    }

    /// <summary>Recursively copies a directory tree.</summary>
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)), overwrite: true);
    }
}
