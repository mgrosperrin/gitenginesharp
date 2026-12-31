using System.Buffers;
using System.Text;
using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.Objects;

namespace GitEngineSharp.References;

/// <summary>The logs of the moves of references. A log is only changed while its reference is locked.</summary>
internal sealed class Reflog(GitConfiguration configuration, SharedPermissions? permissions, GitHashAlgorithm algorithm, bool isBare)
{
    private const int FirstBufferLength = 8 * 1024;
    private const int MaxLineLength = 1024 * 1024;

    private static readonly string[] LoggedPrefixes = ["refs/heads/", "refs/remotes/", "refs/notes/"];

    /// <summary>Puts a message on one line, like Git.</summary>
    /// <exception cref="ArgumentException">The message contains a null character or is not valid Unicode.</exception>
    public static byte[] FormatMessage(string message)
    {
        if (message.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("The message contains NUL.", nameof(message));
        }

        return GitText.StrictUtf8.GetBytes(string.Join(' ', message.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <summary>Whether the moves of a reference must be written. Checks that this is possible, without changing the log.</summary>
    /// <exception cref="GitException">The logs of other references are in the way.</exception>
    public bool IsLogged(GitPath name, ReferenceFile file)
    {
        if (File.Exists(file.LogPath))
        {
            FileOwner.ThrowIfNotOrdinaryFile(file.LogPath);
            return true;
        }

        if (!IsCreated(name.ToString()))
        {
            return false;
        }

        // Git removes empty directories, but keeps the logs that they could contain.
        if (Directory.Exists(file.LogPath) && !EmptyDirectories.Remove(file.LogPath))
        {
            throw new GitException($"The log of the reference '{Show(name)}' cannot be created: there are other logs in '{file.LogPath}'.");
        }

        for (var parent = Path.GetDirectoryName(file.LogPath)!; parent.Length > file.Directory.Length; parent = Path.GetDirectoryName(parent)!)
        {
            if (File.Exists(parent))
            {
                throw new GitException($"The log of the reference '{Show(name)}' cannot be created: '{parent}' is a file.");
            }
        }

        return true;
    }

    /// <summary>Adds an entry to a log, which is created if necessary.</summary>
    public void Append(ReferenceFile file, ObjectId? oldId, ObjectId? newId, GitIdentity committer, ReadOnlySpan<byte> message)
    {
        var line = new ArrayBufferWriter<byte>();
        foreach (var id in new[] { oldId, newId })
        {
            var value = id ?? ObjectId.Null(algorithm);
            value.CopyHexTo(line.GetSpan(2 * value.ByteLength));
            line.Advance(2 * value.ByteLength);
            line.Write(" "u8);
        }

        IdentityFormat.Write(line, committer);
        if (!message.IsEmpty)
        {
            line.Write("\t"u8);
            line.Write(message);
        }

        line.Write("\n"u8);
        using var log = Open(file.LogPath);
        log.Seek(0, SeekOrigin.End);
        log.Write(line.WrittenSpan);
    }

    /// <summary>Deletes the log of a deleted reference, with the directories that become empty.</summary>
    public static void Delete(ReferenceFile file)
    {
        if (File.Exists(file.LogPath))
        {
            FileRetry.Run(() => File.Delete(file.LogPath));
            EmptyDirectories.RemoveParents(file.LogPath, file.RemovableParentCount);
        }
    }

    /// <summary>
    /// Reads a log, the most recent entry first. Like Git, ignores the lines that are not valid, such as one that is being written.
    /// </summary>
    /// <exception cref="GitInvalidDataException">A line is too long, or this is not an ordinary file.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be read.</exception>
    public IEnumerable<ReflogEntry> Read(ReferenceFile reference)
    {
        if (!File.Exists(reference.LogPath))
        {
            yield break;
        }

        FileOwner.ThrowIfNotOrdinaryFile(reference.LogPath);
        using var file = FileRetry.Run(() => File.OpenHandle(reference.LogPath, share: FileShare.ReadWrite | FileShare.Delete));

        // The buffer contains, at its end, what precedes the last line that was read.
        var buffer = new byte[FirstBufferLength];
        var (start, end) = (buffer.Length, buffer.Length);
        var position = RandomAccess.GetLength(file);
        while (true)
        {
            var separator = end - start < 2 ? -1 : buffer.AsSpan(start, end - start - 1).LastIndexOf((byte)'\n');
            if (separator < 0 && position > 0)
            {
                (buffer, start) = Fill(file, buffer, start, end, ref position, reference.LogPath);
                end = buffer.Length;
                continue;
            }

            if (start == end)
            {
                yield break;
            }

            var lineStart = start + separator + 1;
            var entry = Parse(buffer.AsSpan(lineStart, end - lineStart));
            end = lineStart;
            if (entry is not null)
            {
                yield return entry;
            }
        }
    }

    /// <summary>Moves what remains to the end of the buffer, enlarged if necessary, and reads what precedes it in the file.</summary>
    private static (byte[] Buffer, int Start) Fill(
        Microsoft.Win32.SafeHandles.SafeFileHandle file, byte[] buffer, int start, int end, ref long position, string path)
    {
        var length = end - start;
        if (length >= MaxLineLength)
        {
            throw new GitInvalidDataException($"A line of the log '{path}' is too long.");
        }

        var target = length > buffer.Length / 2 ? new byte[2 * buffer.Length] : buffer;
        buffer.AsSpan(start, length).CopyTo(target.AsSpan(target.Length - length));
        var count = (int)Math.Min(position, target.Length - length);
        var newStart = target.Length - length - count;
        position -= count;
        for (var read = 0; read < count;)
        {
            var part = RandomAccess.Read(file, target.AsSpan(newStart + read, count - read), position + read);
            read += part > 0 ? part : throw new GitInvalidDataException($"The log '{path}' was truncated while it was being read.");
        }

        return (target, newStart);
    }

    private static string Show(GitPath name) => UntrustedText.Neutralize(name.ToString());

    private bool IsCreated(string name)
    {
        if (configuration.GetAll("core.logAllRefUpdates") is not [.., var setting])
        {
            return !isBare && IsLoggedByDefault(name);
        }

        return string.Equals(setting.Value, "always", StringComparison.OrdinalIgnoreCase)
            || ((ConfigurationValue.ParseBoolean(setting.Value) ?? throw new GitInvalidDataException("The value of 'core.logAllRefUpdates' is invalid."))
                && IsLoggedByDefault(name));
    }

    private static bool IsLoggedByDefault(string name) =>
        name == "HEAD" || LoggedPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));

    private FileStream Open(string path)
    {
        if (File.Exists(path))
        {
            return OpenOrCreate();
        }

        return EmptyDirectories.CreateFile(Path.GetDirectoryName(path)!, permissions, () =>
        {
            if (Directory.Exists(path))
            {
                EmptyDirectories.Remove(path);
            }

            var log = OpenOrCreate();
            permissions?.Apply(path);
            return log;
        });

        FileStream OpenOrCreate() => new(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
    }

    private ReflogEntry? Parse(ReadOnlySpan<byte> line)
    {
        var length = 2 * ObjectId.GetByteLength(algorithm);
        if (line.Length < (2 * length) + 2
            || line[^1] != '\n'
            || line[length] != ' '
            || line[(2 * length) + 1] != ' '
            || !ObjectId.TryParse(line[..length], out var oldId)
            || !ObjectId.TryParse(line.Slice(length + 1, length), out var newId))
        {
            return null;
        }

        // The identity ends with an offset of four digits. The message can contain anything.
        var rest = line[((2 * length) + 2)..^1];
        var date = rest.IndexOf("> "u8) + 2;
        var digits = date < 2 ? -1 : rest[date..].IndexOfAnyExceptInRange((byte)'0', (byte)'9');
        var offset = date + digits + 1;
        if (digits <= 0
            || rest.IndexOf((byte)'>') != date - 2
            || rest.Length < offset + 5
            || rest[offset - 1] != ' '
            || rest[offset] is not ((byte)'+' or (byte)'-')
            || rest.Slice(offset + 1, 4).ContainsAnyExceptInRange((byte)'0', (byte)'9'))
        {
            return null;
        }

        var committer = IdentityFormat.Read(rest[..(offset + 5)], null);
        var message = rest[(offset + 5)..];
        return committer.UnixTimeSeconds == 0
            ? null
            : new ReflogEntry(oldId, newId, committer, GitText.Decode(message.StartsWith("\t"u8) ? message[1..] : message, null));
    }
}
