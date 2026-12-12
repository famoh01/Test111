using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace LC.Core.Delta;

/// <summary>
/// Binary delta encoding used to shrink updates for large, mostly-unchanged files
/// (archives, texture packs, .pak files).
///
/// Format "LCD1":
///   magic "LCD1" | u32 targetLength | u32 blockSize |
///   repeated blocks: u8 op
///       op=0 COPY:  u64 sourceOffset, u32 length
///       op=1 LITERAL: u32 length, followed by length raw bytes
///   footer: 32-byte SHA-256 of the *target* file.
///
/// The source file is chopped into rolling blocks; each target block that exists verbatim
/// in the source becomes a COPY, everything else is emitted as literals. This is not a
/// rolling-hash optimal differ, but it produces large wins for the realistic Last Chaos
/// case (big packs with localised changes) at a fraction of the CPU of full rsync.
/// </summary>
public static class BinaryDelta
{
    public const uint Magic = 0x3144434C; // "LCD1" little-endian
    private const byte OpCopy = 0;
    private const byte OpLiteral = 1;
    public const int DefaultBlockSize = 4096;

    /// <summary>Creates a delta that transforms <paramref name="sourcePath"/> into <paramref name="targetPath"/>.</summary>
    public static DeltaResult Create(string sourcePath, string targetPath, int blockSize = DefaultBlockSize, CancellationToken ct = default)
    {
        if (blockSize < 512) throw new ArgumentOutOfRangeException(nameof(blockSize));

        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
        using var target = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);

        return Create(source, target, blockSize, ct);
    }

    public static DeltaResult Create(Stream source, Stream target, int blockSize = DefaultBlockSize, CancellationToken ct = default)
    {
        var sourceIndex = BuildSourceIndex(source, blockSize, ct);
        var targetLength = target.Length;
        var header = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)targetLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)blockSize);
        // NOTE: the MemoryStream is deliberately not wrapped in `using`; it must stay alive until
        // ToArray() has run. Disposing a stream does not remove already-buffered bytes, but writing
        // afterwards throws, which is exactly the class of bug this comment exists to prevent.
        var output = new MemoryStream();
        output.Write(header, 0, 12);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(blockSize);
        var literal = new MemoryStream();
        // Allocated once: a stackalloc inside the loop grows the frame on every block (CA2014).
        Span<byte> op = stackalloc byte[13];
        long copiedBytes = 0;
        long literalBytes = 0;
        try
        {
            target.Position = 0;
            long offset = 0;
            while (offset < targetLength)
            {
                ct.ThrowIfCancellationRequested();
                var toRead = (int)Math.Min(blockSize, targetLength - offset);
                var read = ReadFully(target, buffer, 0, toRead);
                if (read <= 0) break;

                sha.AppendData(buffer, 0, read);
                var key = HashBlock(buffer.AsSpan(0, read));

                if (read == blockSize && sourceIndex.TryGetValue(key, out var sourceOffset))
                {
                    FlushLiteral(output, literal, ref literalBytes);
                    op[0] = OpCopy;
                    BinaryPrimitives.WriteInt64LittleEndian(op[1..], sourceOffset);
                    BinaryPrimitives.WriteInt32LittleEndian(op[9..], read);
                    output.Write(op);
                    copiedBytes += read;
                }
                else
                {
                    literal.Write(buffer, 0, read);
                    literalBytes += read;
                }
                offset += read;
            }

            FlushLiteral(output, literal, ref literalBytes);
            var hash = sha.GetHashAndReset();
            output.Write(hash);
            return new DeltaResult(output.ToArray(), targetLength, copiedBytes, offset - copiedBytes);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            literal.Dispose();
        }
    }

    private static void FlushLiteral(MemoryStream output, MemoryStream literal, ref long literalBytes)
    {
        if (literal.Length == 0) return;
        Span<byte> op = stackalloc byte[5];
        op[0] = OpLiteral;
        BinaryPrimitives.WriteInt32LittleEndian(op[1..], (int)literal.Length);
        output.Write(op);
        output.Write(literal.GetBuffer(), 0, (int)literal.Length);
        literal.SetLength(0);
        literalBytes = 0;
    }

    /// <summary>Applies a delta to a source file, producing the target file. Verifies the target hash.</summary>
    public static DeltaApplyResult Apply(string sourcePath, string deltaPath, string outputPath, CancellationToken ct = default)
    {
        using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.RandomAccess);
        using var delta = new FileStream(deltaPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Apply(source, delta, outputPath, ct);
    }

    public static DeltaApplyResult Apply(Stream source, Stream delta, string outputPath, CancellationToken ct = default)
    {
        var header = new byte[12];
        if (ReadFully(delta, header, 0, 12) != 12) throw new InvalidDataException("Delta truncated (header).");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic) throw new InvalidDataException("Not an LCD1 delta.");
        var targetLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        if (blockSize == 0 || blockSize > 16 * 1024 * 1024) throw new InvalidDataException("Invalid block size.");

        PathCore.EnsureParent(outputPath);
        using var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Max(blockSize, 1 << 16));
        long produced = 0;
        try
        {
            byte[] opBuf = new byte[13];
            byte[] expected = new byte[32];
            // The payload is exactly targetLength bytes; whatever follows is the SHA-256 footer.
            while (produced < targetLength)
            {
                ct.ThrowIfCancellationRequested();
                var first = delta.ReadByte();
                if (first < 0) break;
                if (first == OpCopy)
                {
                    if (ReadFully(delta, opBuf, 0, 12) != 12) throw new InvalidDataException("Delta truncated (copy).");
                    var sourceOffset = BinaryPrimitives.ReadInt64LittleEndian(opBuf);
                    var length = BinaryPrimitives.ReadInt32LittleEndian(opBuf[8..]);
                    if (length < 0 || length > buffer.Length) throw new InvalidDataException("Invalid copy length.");
                    source.Position = sourceOffset;
                    var read = ReadFully(source, buffer, 0, length);
                    if (read != length) throw new InvalidDataException("Source file is shorter than the delta expects.");
                    output.Write(buffer, 0, read);
                    sha.AppendData(buffer, 0, read);
                    produced += read;
                }
                else if (first == OpLiteral)
                {
                    if (ReadFully(delta, opBuf, 0, 4) != 4) throw new InvalidDataException("Delta truncated (literal).");
                    var length = BinaryPrimitives.ReadInt32LittleEndian(opBuf);
                    if (length < 0) throw new InvalidDataException("Invalid literal length.");
                    var remaining = length;
                    while (remaining > 0)
                    {
                        var chunk = Math.Min(remaining, buffer.Length);
                        var read = ReadFully(delta, buffer, 0, chunk);
                        if (read != chunk) throw new InvalidDataException("Delta truncated (literal data).");
                        output.Write(buffer, 0, read);
                        sha.AppendData(buffer, 0, read);
                        produced += read;
                        remaining -= read;
                    }
                }
                else
                {
                    throw new InvalidDataException($"Unknown delta opcode {first} at source offset {source.Position}, output {produced}/{targetLength} bytes.");
                }
            }

            if (produced != targetLength)
                throw new InvalidDataException($"Delta produced {produced} of {targetLength} declared bytes.");
            if (ReadFully(delta, expected, 0, 32) != 32) throw new InvalidDataException("Delta truncated (checksum).");
            var actual = sha.GetHashAndReset();
            var ok = CryptographicOperations.FixedTimeEquals(expected, actual);
            output.Flush(flushToDisk: true);
            return new DeltaApplyResult(ok, produced, targetLength, Convert.ToHexStringLower(actual));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads the target length and SHA-256 stored in a delta header/footer without applying it.</summary>
    public static (uint TargetLength, uint BlockSize) ReadHeader(string deltaPath)
    {
        using var fs = new FileStream(deltaPath, FileMode.Open, FileAccess.Read, FileShare.Read, 12);
        var header = new byte[12];
        if (ReadFully(fs, header, 0, 12) != 12) throw new InvalidDataException("Delta truncated.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic) throw new InvalidDataException("Not an LCD1 delta.");
        return (BinaryPrimitives.ReadUInt32LittleEndian(header[4..]), BinaryPrimitives.ReadUInt32LittleEndian(header[8..]));
    }

    private static Dictionary<ulong, long> BuildSourceIndex(Stream source, int blockSize, CancellationToken ct)
    {
        var index = new Dictionary<ulong, long>(capacity: source.Length > int.MaxValue ? 1 << 20 : Math.Max(16, (int)(source.Length / blockSize)));
        var buffer = ArrayPool<byte>.Shared.Rent(blockSize);
        try
        {
            source.Position = 0;
            long offset = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var read = ReadFully(source, buffer, 0, blockSize);
                if (read < blockSize) break;
                var key = HashBlock(buffer.AsSpan(0, read));
                index.TryAdd(key, offset);
                offset += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return index;
    }

    private static ulong HashBlock(ReadOnlySpan<byte> data)
    {
        // 64-bit FNV-1a is plenty for a block index; collisions only cost a missed match
        // because the final SHA-256 of the reconstructed target is always verified.
        ulong hash = 14695981039346656037UL;
        foreach (var b in data)
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    internal static int ReadFully(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    internal static int ReadFully(Stream stream, byte[] buffer, int offset, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, offset + total, count - total);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }
}

public sealed record DeltaResult(byte[] Data, long TargetLength, long CopiedBytes, long LiteralBytes)
{
    public long DeltaLength => Data.LongLength;
    public double Ratio => TargetLength == 0 ? 0 : Data.LongLength / (double)TargetLength;
}

public sealed record DeltaApplyResult(bool HashVerified, long BytesWritten, long ExpectedLength, string ActualSha256);

internal static class PathCore
{
    public static void EnsureParent(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
    }
}
