using System.Text;

namespace ProcoreSync;

public static class FileUtil
{
    static readonly char[] Invalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Makes a Procore file or folder name safe for Windows.</summary>
    public static string SanitizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "_";
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(c < 32 || Array.IndexOf(Invalid, c) >= 0 ? '_' : c);
        var s = sb.ToString().Trim().TrimEnd('.', ' ');
        if (s.Length == 0) return "_";
        var stem = s.Split('.')[0];
        if (Reserved.Contains(stem)) s = "_" + s;
        return s;
    }

    /// <summary>"Plan.pdf" -> "Plan (local edit 2026-12-02 1430).pdf", unique in its folder.</summary>
    public static string ConflictPath(string path, DateTime now)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var baseName = $"{stem} (local edit {now:yyyy-MM-dd HHmm})";
        var candidate = Path.Combine(dir, baseName + ext);
        for (int i = 2; File.Exists(candidate); i++)
            candidate = Path.Combine(dir, $"{baseName} {i}{ext}");
        return candidate;
    }

    /// <summary>"Plan.pdf" -> "Plan (12345).pdf". Used when two Procore files in one folder share a name.</summary>
    public static string WithSuffix(string fileName, string suffix)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        return $"{stem} ({suffix}){ext}";
    }

    public static void WriteAllTextAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Last-write times are compared to the second; some file systems round them.</summary>
    public static bool SameTime(DateTime a, DateTime b) => Math.Abs((a - b).TotalSeconds) < 2;
}
