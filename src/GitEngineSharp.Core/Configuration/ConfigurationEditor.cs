using System.Text;

namespace GitEngineSharp.Configuration;

/// <summary>Changes the content of a configuration file at the same places as Git, and keeps everything else.</summary>
internal static class ConfigurationEditor
{
    /// <summary>Adds a value after the last one of the section, or in a new section at the end.</summary>
    public static byte[] Add(ReadOnlySpan<byte> content, ConfigurationFile file, ConfigurationKey key, string value)
    {
        var line = Encoding.UTF8.GetBytes(FormatLine(key.Name, value));
        var index = file.Sections.FindLastIndex(s => s.Name == key.CanonicalSection);
        if (index < 0)
        {
            return [.. content, .. GetMissingLineFeed(content), .. Encoding.UTF8.GetBytes(FormatHeader(key)), .. line];
        }

        var last = file.Entries.FindLast(e => e.Section == file.Sections[index]);
        var position = last?.End ?? SkipEndOfLine(content, file.Sections[index].HeaderEnd);
        return [.. content[..position], .. GetMissingLineFeed(content[..position]), .. line, .. content[position..]];
    }

    /// <summary>Replaces a value. A comment on the same line is lost, as with Git.</summary>
    public static byte[] Replace(ReadOnlySpan<byte> content, ConfigurationFile.Entry entry, ConfigurationKey key, string value)
    {
        var before = content[..GetLineStart(content, entry.Start)];
        return [.. before, .. GetMissingLineFeed(before), .. Encoding.UTF8.GetBytes(FormatLine(key.Name, value)), .. content[entry.End..]];
    }

    /// <summary>Removes values, and the sections that become empty, unless a comment could be about them.</summary>
    public static byte[] Remove(ReadOnlySpan<byte> content, ConfigurationFile file, string key)
    {
        var result = new List<byte>(content.Length);
        var position = 0;
        var keptUntil = 0;
        for (var i = 0; i < file.Items.Count; i++)
        {
            if (file.Items[i] is not ConfigurationFile.Entry entry || entry.Key != key)
            {
                continue;
            }

            var start = GetLineStart(content, entry.Start);
            var end = entry.End;
            if (i >= keptUntil && FindSectionStart(file, i) is { } sectionStart)
            {
                var next = FindSectionEnd(file, i, out var isEmpty);
                if (isEmpty)
                {
                    start = sectionStart;
                    end = next < file.Items.Count ? ((ConfigurationFile.Section)file.Items[next]!).Start : content.Length;
                    i = next - 1;
                }
                else
                {
                    // What was found also concerns the values that come before it.
                    keptUntil = next;
                }
            }

            result.AddRange(content[position..start]);
            if (result.Count > 0 && result[^1] != '\n')
            {
                result.Add((byte)'\n');
            }

            position = end;
        }

        return [.. result, .. content[position..]];
    }

    /// <summary>
    /// Gives the start of the headers that precede a value, or null if they must be kept because of another value or a comment.
    /// </summary>
    private static int? FindSectionStart(ConfigurationFile file, int index)
    {
        var name = ((ConfigurationFile.Entry)file.Items[index]!).Section?.Name;
        int? start = null;
        for (var i = index - 1; i >= 0; i--)
        {
            switch (file.Items[i])
            {
                case null:
                    return null;
                case ConfigurationFile.Section section when section.Name == name:
                    start = section.Start;
                    break;
                default:
                    return start;
            }
        }

        return start;
    }

    /// <summary>Gives the index of the next section, or that of another value or a comment that comes before it.</summary>
    private static int FindSectionEnd(ConfigurationFile file, int index, out bool isEmpty)
    {
        var entry = (ConfigurationFile.Entry)file.Items[index]!;
        for (var i = index + 1; i < file.Items.Count; i++)
        {
            switch (file.Items[i])
            {
                case ConfigurationFile.Section section when section.Name == entry.Section?.Name:
                case ConfigurationFile.Entry other when other.Name == entry.Name && other.Section?.Name == entry.Section?.Name:
                    break;
                default:
                    isEmpty = file.Items[i] is ConfigurationFile.Section;
                    return i;
            }
        }

        isEmpty = true;
        return file.Items.Count;
    }

    private static byte[] GetMissingLineFeed(ReadOnlySpan<byte> content) => content.Length == 0 || content[^1] == '\n' ? [] : [(byte)'\n'];

    private static int GetLineStart(ReadOnlySpan<byte> content, int position)
    {
        while (position > 0 && content[position - 1] is (byte)' ' or (byte)'\t')
        {
            position--;
        }

        return position;
    }

    private static int SkipEndOfLine(ReadOnlySpan<byte> content, int position)
    {
        var lineFeed = content[position..].IndexOf((byte)'\n');
        return lineFeed >= 0 && content.Slice(position, lineFeed).Trim(" \t\r"u8).IsEmpty ? position + lineFeed + 1 : position;
    }

    private static string FormatHeader(ConfigurationKey key) => key.Subsection is { } subsection
        ? $"[{key.Section} \"{subsection.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"]\n"
        : $"[{key.Section}]\n";

    private static string FormatLine(string name, string value)
    {
        // Without quotes, spaces at the ends would be lost, and the rest of the line could be a comment.
        var needsQuotes = value.StartsWith(' ') || value.EndsWith(' ') || value.AsSpan().ContainsAny(';', '#', '\r');
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
        return needsQuotes ? $"\t{name} = \"{escaped}\"\n" : $"\t{name} = {escaped}\n";
    }
}
