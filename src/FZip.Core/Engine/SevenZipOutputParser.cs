using System.Globalization;
using System.Text.RegularExpressions;
using FZip.Core.Models;

namespace FZip.Core.Engine;

public static partial class SevenZipOutputParser
{
    [GeneratedRegex(@"^\s*(\d{1,3})%\s*(.*)$")]
    private static partial Regex ProgressRegex();

    public static List<ArchiveEntry> ParseSltListing(string output)
    {
        var entries = new List<ArchiveEntry>();
        var lines = output.Replace("\r\n", "\n").Split('\n');

        bool inListSection = false;
        string? path = null;
        long size = 0;
        long packedSize = 0;
        DateTime? modified = null;
        bool isDir = false;
        bool isEncrypted = false;
        string? attributes = null;

        void Flush()
        {
            if (string.IsNullOrEmpty(path)) return;
            entries.Add(new ArchiveEntry
            {
                FullPath = path,
                Size = size,
                PackedSize = packedSize,
                Modified = modified,
                IsDirectory = isDir,
                IsEncrypted = isEncrypted,
                Attributes = attributes
            });
            path = null;
            size = 0;
            packedSize = 0;
            modified = null;
            isDir = false;
            isEncrypted = false;
            attributes = null;
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (!inListSection)
            {
                if (line == "----------")
                    inListSection = true;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                continue;
            }

            int eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (eq < 0) continue;

            var key = line[..eq].Trim();
            var val = line[(eq + 3)..].Trim();

            switch (key)
            {
                case "Path":
                    path = val;
                    break;
                case "Size":
                    long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out size);
                    break;
                case "Packed Size":
                    long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out packedSize);
                    break;
                case "Modified":
                    if (DateTime.TryParse(val, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                        modified = dt;
                    break;
                case "Folder":
                    isDir = val == "+";
                    break;
                case "Attributes":
                    attributes = val;
                    if (val.StartsWith("D", StringComparison.OrdinalIgnoreCase))
                        isDir = true;
                    break;
                case "Encrypted":
                    isEncrypted = val == "+";
                    break;
            }
        }

        Flush();
        return entries;
    }

    public static bool TryParseProgress(string chunk, out double percent, out string item)
    {
        percent = 0;
        item = string.Empty;
        if (string.IsNullOrWhiteSpace(chunk)) return false;

        var m = ProgressRegex().Match(chunk);
        if (!m.Success) return false;

        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out percent))
            return false;

        item = m.Groups[2].Value.Trim();
        // Strip leading operation tokens like "- ", "+ ", "U " or file count prefixes
        if (item.Length > 2 && (item[0] == '-' || item[0] == '+') && item[1] == ' ')
            item = item[2..].Trim();

        return true;
    }

    public static bool IsPasswordError(string stdout, string stderr)
    {
        var combined = stdout + "\n" + stderr;
        return combined.Contains("Wrong password", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Can not open encrypted archive", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Enter password", StringComparison.OrdinalIgnoreCase);
    }
}
