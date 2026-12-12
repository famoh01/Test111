using System.Buffers;
using System.Security.Cryptography;

namespace LC.Core.Util;

/// <summary>Streaming SHA-256 helpers used by the scanner, the verifier and the builder.</summary>
public static class HashUtil
{
    public const int BufferSize = 1024 * 1024;

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Sha256Hex(string text) => Sha256Hex(System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>Hashes a file with a large sequential buffer (best throughput on SSD/HDD).</summary>
    public static string Sha256File(string path) => Sha256FileAsync(path, CancellationToken.None).GetAwaiter().GetResult();

    public static async Task<string> Sha256FileAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            BufferSize,
            FileOptions.SequentialScan | FileOptions.Asynchronous);

        return await Sha256StreamAsync(stream, ct).ConfigureAwait(false);
    }

    public static async Task<string> Sha256StreamAsync(Stream stream, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
            {
                sha.AppendData(buffer, 0, read);
            }
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Constant-time comparison of two hex hashes (case-insensitive).</summary>
    public static bool HashEquals(string? a, string? b)
    {
        if (a is null || b is null) return false;
        if (a.Length != b.Length) return false;
        var diff = 0;
        for (var i = 0; i < a.Length; i++)
        {
            diff |= char.ToLowerInvariant(a[i]) ^ char.ToLowerInvariant(b[i]);
        }
        return diff == 0;
    }

    public static bool IsHexSha256(string? value)
    {
        if (value is null || value.Length != 64) return false;
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }
        return true;
    }
}
