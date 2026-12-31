using System.Text;

namespace GitEngineSharp.Configuration;

/// <summary>A configuration file, with the position of everything, so that it can be changed without losing comments and formatting.</summary>
internal sealed class ConfigurationFile
{
    /// <summary>The sections, in order. The same one can appear several times.</summary>
    public List<Section> Sections { get; } = [];

    /// <summary>The values, in order.</summary>
    public List<Entry> Entries { get; } = [];

    /// <summary>The sections, the values, and null for each comment that has its own line or follows a header, in order.</summary>
    public List<object?> Items { get; } = [];

    /// <summary>Reads a file.</summary>
    /// <param name="content">The content.</param>
    /// <param name="path">The path to show in errors.</param>
    /// <exception cref="GitInvalidDataException">Git would not accept the file.</exception>
    public static ConfigurationFile Parse(ReadOnlySpan<byte> content, string path)
    {
        var file = new ConfigurationFile();
        var reader = new Reader(content);
        if (!reader.TryRead(file))
        {
            // The content is not shown: it can be a secret.
            var line = content[..Math.Min(reader.ErrorPosition, content.Length)].Count((byte)'\n') + 1;
            throw new GitInvalidDataException($"The configuration file '{UntrustedText.Neutralize(path)}' is invalid at line {line}.");
        }

        return file;
    }

    /// <param name="Name">The section and the subsection, in the form in which they are compared.</param>
    /// <param name="Start">The position of "[".</param>
    /// <param name="HeaderEnd">The position after "]".</param>
    public sealed record Section(string Name, int Start, int HeaderEnd);

    /// <param name="Section">The section, or null for a value that comes before the first one.</param>
    /// <param name="Name">The name in the section, in lowercase.</param>
    /// <param name="Value">The value, or null if there is no "=".</param>
    /// <param name="Start">The position of the name.</param>
    /// <param name="End">The position after the end of the line.</param>
    public sealed record Entry(Section? Section, string Name, byte[]? Value, int Start, int End)
    {
        /// <summary>
        /// The key, in the form in which keys are compared. It is not stored: the name of a section can be long, and have many values.
        /// </summary>
        public string Key => Section is null ? Name : $"{Section.Name}.{Name}";
    }

    private ref struct Reader(ReadOnlySpan<byte> content)
    {
        private const int EndOfFile = -1;
        private readonly ReadOnlySpan<byte> _content = content;
        private int _position;

        /// <summary>A position on the line that is invalid.</summary>
        public int ErrorPosition { get; private set; }

        public bool TryRead(ConfigurationFile file)
        {
            if (_content.StartsWith(Encoding.UTF8.Preamble))
            {
                _position = Encoding.UTF8.Preamble.Length;
            }

            while (true)
            {
                var start = _position;
                var c = Next();
                ErrorPosition = start;
                if (c == EndOfFile)
                {
                    return true;
                }

                if (IsSpace(c))
                {
                    continue;
                }

                if (c is '#' or ';')
                {
                    file.Items.Add(null);
                    SkipLine();
                }
                else if (c == '[')
                {
                    if (ReadHeader() is not { } name)
                    {
                        return false;
                    }

                    file.Sections.Add(new Section(name, start, _position));
                    file.Items.Add(file.Sections[^1]);
                }
                else if (!char.IsAsciiLetter((char)c) || !TryReadEntry(file, start))
                {
                    return false;
                }
            }
        }

        private static bool IsSpace(int c) => c is ' ' or '\t' or '\n' or '\r';

        private static bool IsNameCharacter(int c) => c >= 0 && ConfigurationKey.IsNameCharacter((char)c);

        /// <summary>Reads a byte. A carriage return followed by a line feed counts as a line feed.</summary>
        private int Next()
        {
            if (_position == _content.Length)
            {
                return EndOfFile;
            }

            if (_content[_position] == '\r' && _position + 1 < _content.Length && _content[_position + 1] == '\n')
            {
                _position++;
            }

            return _content[_position++];
        }

        private void SkipLine()
        {
            var length = _content[_position..].IndexOf((byte)'\n');
            _position = length < 0 ? _content.Length : _position + length + 1;
        }

        /// <summary>Reads what follows "[", and returns the name of the section, or null if it is invalid.</summary>
        private string? ReadHeader()
        {
            var name = new StringBuilder();
            var c = Next();
            while (IsNameCharacter(c) || c == '.')
            {
                name.Append(char.ToLowerInvariant((char)c));
                c = Next();
            }

            if (c == ']')
            {
                return name.Length > 0 ? name.ToString() : null;
            }

            if (!IsSpace(c))
            {
                return null;
            }

            while (c is ' ' or '\t' or '\r')
            {
                c = Next();
            }

            if (c != '"')
            {
                return null;
            }

            var subsection = new List<byte>();
            while ((c = Next()) != '"')
            {
                if (c == '\\')
                {
                    c = Next();
                }

                if (c is EndOfFile or '\n')
                {
                    return null;
                }

                subsection.Add((byte)c);
            }

            return Next() == ']' ? $"{name}.{Encoding.UTF8.GetString([.. subsection])}" : null;
        }

        private bool TryReadEntry(ConfigurationFile file, int start)
        {
            var c = Next();
            while (IsNameCharacter(c))
            {
                c = Next();
            }

            var nameEnd = c == EndOfFile ? _position : _position - 1;
            if (c == '\n' && _content[nameEnd - 1] == '\r')
            {
                nameEnd--;
            }

            while (c is ' ' or '\t')
            {
                c = Next();
            }

            byte[]? value = null;
            if (c is not ('\n' or EndOfFile) && (c != '=' || !TryReadValue(out value)))
            {
                return false;
            }

            var name = Encoding.ASCII.GetString(_content[start..nameEnd]).ToLowerInvariant();
            file.Entries.Add(new Entry(file.Sections.Count == 0 ? null : file.Sections[^1], name, value, start, _position));
            file.Items.Add(file.Entries[^1]);
            return true;
        }

        private bool TryReadValue(out byte[]? value)
        {
            var bytes = new List<byte>();
            var isQuoted = false;
            var length = 0;
            value = null;
            while (true)
            {
                ErrorPosition = _position;
                var c = Next();
                if (c is '\n' or EndOfFile)
                {
                    break;
                }

                if (!isQuoted && IsSpace(c))
                {
                    // Kept only if something follows.
                    if (bytes.Count > 0)
                    {
                        bytes.Add((byte)c);
                    }

                    continue;
                }

                if (!isQuoted && c is '#' or ';')
                {
                    SkipLine();
                    break;
                }

                if (c == '"')
                {
                    isQuoted = !isQuoted;
                    length = bytes.Count;
                    continue;
                }

                if (c == '\\')
                {
                    c = Next();
                    if (c is '\n' or EndOfFile)
                    {
                        // The spaces before the backslash are kept, even if nothing follows.
                        length = bytes.Count;
                        continue;
                    }

                    c = c switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'b' => '\b',
                        '\\' or '"' => c,
                        _ => EndOfFile,
                    };
                    if (c == EndOfFile)
                    {
                        return false;
                    }
                }

                bytes.Add((byte)c);
                length = bytes.Count;
            }

            // Git handles values as texts that end with a null byte.
            bytes.RemoveRange(length, bytes.Count - length);
            var end = bytes.IndexOf(0);
            value = [.. end < 0 ? bytes : bytes.GetRange(0, end)];
            return !isQuoted;
        }
    }
}
