using System.Text;

namespace LC.Core.Util;

/// <summary>
/// Minimal, encoding-tolerant INI reader/writer. Last Chaos-era configuration files are
/// commonly ANSI (Windows-1252) or UTF-16; this round-trips both without corrupting the
/// original lines it does not understand.
/// </summary>
public static class IniFile
{
    public static Dictionary<string, Dictionary<string, string>> Read(string path)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;

        var text = ReadAllTextDetect(path);
        var section = string.Empty;
        result[section] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim('\r', ' ', '\t');
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                if (!result.ContainsKey(section))
                    result[section] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            result[section][key] = value;
        }
        return result;
    }

    public static string? ReadValue(string path, string section, string key)
    {
        var data = Read(path);
        return data.TryGetValue(section, out var s) && s.TryGetValue(key, out var v) ? v : null;
    }

    public static string ReadAllTextDetect(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>Merges key/value pairs into the file, preserving comments, ordering and encoding where possible.</summary>
    public static void Update(string path, string section, IReadOnlyDictionary<string, string> values)
    {
        Encoding encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var lines = new List<string>();
        var hasBom = false;

        if (File.Exists(path))
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true);
                hasBom = true;
                lines.AddRange(Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split('\n').Select(l => l.TrimEnd('\r')));
            }
            else if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = Encoding.Unicode;
                lines.AddRange(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2).Split('\n').Select(l => l.TrimEnd('\r')));
            }
            else
            {
                var hadCrLf = ContainsCrLf(bytes);
                lines.AddRange(Encoding.Latin1.GetString(bytes).Split('\n').Select(l => l.TrimEnd('\r')));
                _ = hadCrLf;
            }
        }

        var remaining = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        var sectionStart = -1;
        var sectionEnd = lines.Count;
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                if (sectionStart >= 0)
                {
                    sectionEnd = i;
                    break;
                }
                if (string.Equals(trimmed[1..^1].Trim(), section, StringComparison.OrdinalIgnoreCase))
                {
                    sectionStart = i;
                }
            }
        }

        if (sectionStart < 0)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add(string.Empty);
            lines.Add($"[{section}]");
            foreach (var kv in remaining) lines.Add($"{kv.Key}={kv.Value}");
        }
        else
        {
            var insertAt = sectionStart + 1;
            for (var i = sectionStart + 1; i < sectionEnd; i++)
            {
                var line = lines[i];
                var eq = line.IndexOf('=');
                if (eq <= 0) { insertAt = i + 1; continue; }
                var key = line[..eq].Trim();
                foreach (var k in remaining.Keys.ToList())
                {
                    if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = $"{k}={remaining[k]}";
                        remaining.Remove(k);
                        break;
                    }
                }
                insertAt = i + 1;
            }
            foreach (var kv in remaining)
            {
                lines.Insert(insertAt, $"{kv.Key}={kv.Value}");
                insertAt++;
            }
        }

        var body = string.Join("\r\n", lines);
        if (!body.EndsWith("\r\n")) body += "\r\n";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, body, encoding);
        _ = hasBom;
    }

    private static bool ContainsCrLf(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length - 1; i++)
        {
            if (bytes[i] == (byte)'\r' && bytes[i + 1] == (byte)'\n') return true;
        }
        return false;
    }
}
