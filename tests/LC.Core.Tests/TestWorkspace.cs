using System.Runtime.CompilerServices;

namespace LC.Core.Tests;

/// <summary>Creates isolated temp directories per test and cleans them up on dispose.</summary>
public sealed class TestWorkspace : IDisposable
{
    public string Root { get; }

    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "lc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Path_(params string[] parts) => System.IO.Path.Combine(new[] { Root }.Concat(parts).ToArray());

    public string WriteFile(string relative, string content, DateTime? lastWriteUtc = null)
    {
        var full = Path_(relative.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        if (lastWriteUtc is not null) File.SetLastWriteTimeUtc(full, lastWriteUtc.Value);
        return full;
    }

    public string WriteBytes(string relative, byte[] content)
    {
        var full = Path_(relative.Split('/'));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, content);
        return full;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    public static string CallerFile([CallerFilePath] string file = "") => file;
}
