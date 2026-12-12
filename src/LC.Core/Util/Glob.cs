using System.Text.RegularExpressions;

namespace LC.Core.Util;

/// <summary>
/// Glob matcher supporting <c>*</c>, <c>?</c>, <c>**</c> and character classes.
/// Patterns are matched against forward-slash relative paths and are case-insensitive
/// (Windows file system semantics). Used for scan exclusions and integrity ignores.
/// </summary>
public sealed class Glob
{
    private readonly Regex _regex;
    public string Pattern { get; }

    public Glob(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("Glob pattern is empty.", nameof(pattern));
        Pattern = pattern;
        _regex = new Regex(Translate(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    public bool IsMatch(string relativePath) => _regex.IsMatch(Normalize(relativePath));

    public static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string Translate(string glob)
    {
        glob = Normalize(glob);
        var sb = new System.Text.StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        // "**/" matches zero or more directories, bare "**" matches anything.
                        if (i + 2 < glob.Length && glob[i + 2] == '/')
                        {
                            sb.Append("(?:.*/)?");
                            i += 2;
                        }
                        else
                        {
                            sb.Append(".*");
                            i += 1;
                        }
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                case '[':
                    {
                        var end = glob.IndexOf(']', i + 1);
                        if (end < 0)
                        {
                            sb.Append("\\[");
                        }
                        else
                        {
                            var cls = glob.Substring(i + 1, end - i - 1);
                            if (cls.StartsWith('!')) cls = "^" + cls[1..];
                            cls = cls.Replace("\\", "\\\\");
                            sb.Append('[').Append(cls).Append(']');
                            i = end;
                        }
                        break;
                    }
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        sb.Append('$');
        return sb.ToString();
    }
}

/// <summary>An ordered set of inclusion/exclusion globs.</summary>
public sealed class GlobSet
{
    private readonly List<Glob> _glob;

    public GlobSet(IEnumerable<string> patterns)
    {
        _glob = patterns
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => new Glob(p.Trim()))
            .ToList();
    }

    public static GlobSet Empty { get; } = new(Array.Empty<string>());

    public int Count => _glob.Count;

    public bool IsMatch(string relativePath)
    {
        if (_glob.Count == 0) return false;
        var normalized = Glob.Normalize(relativePath);
        foreach (var g in _glob)
        {
            if (g.IsMatch(normalized)) return true;
        }
        return false;
    }

    /// <summary>
    /// Matches a pattern against the full relative path or any parent directory,
    /// so "Screenshots" also excludes "Screenshots/a.jpg".
    /// </summary>
    public static bool MatchesPathOrAncestor(GlobSet set, string relativePath)
    {
        var normalized = Glob.Normalize(relativePath);
        if (set.IsMatch(normalized)) return true;
        var segments = normalized.Split('/');
        var prefix = string.Empty;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            prefix = i == 0 ? segments[i] : prefix + "/" + segments[i];
            if (set.IsMatch(prefix)) return true;
        }
        return false;
    }
}
