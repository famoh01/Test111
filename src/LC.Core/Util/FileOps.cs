using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LC.Core.Util;

/// <summary>
/// Cross-platform file-system helpers. Windows gets atomic replace semantics via
/// <see cref="ReplaceFile"/>; other platforms fall back to File.Move with overwrite.
/// </summary>
public static class FileOps
{
    public static void AtomicReplace(string source, string destination, string? backup = null)
    {
        var fullDest = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);

        if (OperatingSystem.IsWindows() && File.Exists(fullDest))
        {
            // ReplaceFile preserves ACLs and streams and is atomic on NTFS.
            if (ReplaceFileW(fullDest, Path.GetFullPath(source), backup, 0, IntPtr.Zero, IntPtr.Zero))
                return;

            // Fall back (e.g. destination on FAT32).
        }

        if (File.Exists(fullDest))
        {
            try
            {
                File.Move(source, fullDest, overwrite: true);
                return;
            }
            catch (IOException)
            {
                // Anti-virus locks: retry briefly.
                for (var i = 0; i < 5; i++)
                {
                    Thread.Sleep(100);
                    try
                    {
                        File.Move(source, fullDest, overwrite: true);
                        return;
                    }
                    catch (IOException) { }
                }
            }
        }

        File.Move(source, fullDest, overwrite: true);
    }

    public static void ClearDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (var file in Directory.EnumerateFiles(path))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); } catch { }
        }
        foreach (var dir in Directory.EnumerateDirectories(path))
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    public static void CopyFileWithRetry(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(120);
            }
            catch (UnauthorizedAccessException) when (attempt < 4)
            {
                Thread.Sleep(120);
            }
        }
    }

    /// <summary>Deletes a file, retrying around anti-virus and indexer locks.</summary>
    public static void DeleteFileRetry(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
                return;
            }
            catch (IOException) when (attempt < 6) { Thread.Sleep(120); }
            catch (UnauthorizedAccessException) when (attempt < 6) { Thread.Sleep(120); }
        }
    }

    /// <summary>True when the given process name is currently running (case-insensitive).</summary>
    public static bool IsProcessRunning(string processName)
    {
        var name = Path.GetFileNameWithoutExtension(processName);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (string.Equals(p.ProcessName, name, StringComparison.OrdinalIgnoreCase))
                {
                    p.Dispose();
                    return true;
                }
            }
            catch
            {
                // ignored: some system processes deny access
            }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ReplaceFileW(string lpReplacedFileName, string lpReplacementFileName, string? lpBackupFileName, uint dwReplaceFlags, IntPtr lpExclude, IntPtr lpReserved);
}
