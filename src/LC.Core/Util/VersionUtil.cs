using System.Globalization;

namespace LC.Core.Util;

/// <summary>
/// Version semantics for the launcher.
/// A release has a human version (e.g. "2018.11.03") and a strictly increasing
/// integer sequence that drives update ordering. The sequence is authoritative;
/// dotted versions are compared numerically when no sequence exists.
/// </summary>
public static class VersionUtil
{
    public static bool TryParse(string? value, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(value)) return false;
        var cleaned = value.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(cleaned, out var parsed)) return false;
        // Normalise "2018.11" to "2018.11.0.0" so dotted versions compare numerically.
        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
        return true;
    }

    public static int Compare(string? a, string? b)
    {
        var pa = TryParse(a, out var va);
        var pb = TryParse(b, out var vb);
        if (pa && pb) return va.CompareTo(vb);
        if (pa) return 1;
        if (pb) return -1;
        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Formats "2018.11.03.0001" style release identifiers.</summary>
    public static string DefaultReleaseVersion(DateTimeOffset now, int sequence) =>
        string.Format(CultureInfo.InvariantCulture, "{0:yyyy.MM.dd}.{1:0000}", now, sequence % 10000);

    public static string SanitizeForFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = value.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray();
        return new string(chars);
    }

    public static bool IsNewer(string? candidate, string? current) => Compare(candidate, current) > 0;
}
