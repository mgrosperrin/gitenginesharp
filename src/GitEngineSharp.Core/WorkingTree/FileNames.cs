using System.Text;
using GitEngineSharp.References;

namespace GitEngineSharp.WorkingTree;

/// <summary>Converts paths between Git, for which they are bytes, and the file system as .NET shows it.</summary>
internal static class FileNames
{
    private const char Replacement = '\uFFFD';

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Converts a path that Git stores, relative to the working tree.</summary>
    /// <returns>The path, or null if no file can have it on this system.</returns>
    /// <exception cref="IOException">The path is not valid UTF-8: .NET cannot designate the file.</exception>
    public static string? ToFileSystem(GitPath path)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(path.Bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new IOException($"The file '{UntrustedText.Neutralize(path.ToString())}' cannot be used: its path is not valid UTF-8.", e);
        }

        // Windows would silently designate something else, such as a device.
        return !OperatingSystem.IsWindows() || text.Split('/').All(IsPossibleOnWindows) ? text : null;
    }

    /// <summary>Converts the name of an entry of a directory.</summary>
    /// <param name="directory">The full path of the directory.</param>
    /// <param name="name">The name.</param>
    /// <param name="isComposed">Whether accents are combined with their letters, whatever the file system does: "core.precomposeUnicode".</param>
    /// <exception cref="IOException">The name is not valid UTF-8, or not valid UTF-16 on Windows.</exception>
    public static GitPath FromFileSystem(string directory, string name, bool isComposed)
    {
        // .NET replaces the bytes that it cannot decode. The name then designates nothing.
        var isReplaced = name.Contains(Replacement, StringComparison.Ordinal)
            && new FileInfo(Path.Join(directory, name)).Attributes == (FileAttributes)(-1);
        try
        {
            return !isReplaced ? new GitPath(isComposed ? name.Normalize() : name) : throw CreateInvalid(null);
        }
        catch (ArgumentException e)
        {
            throw CreateInvalid(e);
        }

        IOException CreateInvalid(Exception? inner) =>
            new($"The name of the file '{UntrustedText.Neutralize(name)}' in '{UntrustedText.Neutralize(directory)}' is not valid Unicode.", inner);
    }

    /// <summary>
    /// Whether the usual file systems can contain a path, as far as its length is concerned. A hostile repository must not be able to interrupt
    /// a checkout in the middle with a name that is too long.
    /// </summary>
    /// <param name="root">The directory of the working tree.</param>
    /// <param name="path">The path that Git stores.</param>
    public static bool HasPossibleLength(string root, GitPath path)
    {
        const int MaxName = 255;
        var (maxPath, isCountedInBytes) = OperatingSystem.IsWindows() ? (32_000, false) : OperatingSystem.IsMacOS() ? (1_023, false) : (4_095, true);
        var text = path.ToString();
        return Encoding.UTF8.GetByteCount(root) + 1 + path.Bytes.Length <= maxPath
            && text.Split('/').All(n => (isCountedInBytes ? Encoding.UTF8.GetByteCount(n) : n.Length) <= MaxName);
    }

    private static bool IsPossibleOnWindows(string name) =>
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith(' ') && ReferenceFile.IsPossibleOnWindows(name);
}
