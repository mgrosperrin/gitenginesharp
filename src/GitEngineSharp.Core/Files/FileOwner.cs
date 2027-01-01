using System.Formats.Tar;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace GitEngineSharp.Files;

/// <summary>
/// Tells who owns a file, and whether it is an ordinary one, to detect what another user has put there. On Unix, .NET gives no direct
/// access to this information, but writes it in the header of an archive.
/// </summary>
internal static class FileOwner
{
    /// <summary>The content of an ordinary file is also written in the archive.</summary>
    private const int MaxLength = 1024 * 1024;

    private static readonly Lazy<int> CurrentUnixUser = new(FindCurrentUnixUser);

    /// <summary>Whether a file or a directory belongs to the user who runs this program. A symbolic link is not followed.</summary>
    /// <param name="path">The path, which must exist.</param>
    /// <param name="sudoUser">The value of the variable SUDO_UID, or null.</param>
    /// <exception cref="IOException">The owner cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The owner cannot be read.</exception>
    public static bool IsCurrentUser(string path, string? sudoUser)
    {
        if (OperatingSystem.IsWindows())
        {
            return IsCurrentWindowsUser(path);
        }

        // With "sudo", the user who has launched the command is also accepted, as in Git.
        var owner = GetUnixOwner(path);
        return owner == CurrentUnixUser.Value || (CurrentUnixUser.Value == 0 && int.TryParse(sudoUser, out var user) && owner == user);
    }

    /// <summary>
    /// Whether this is an ordinary file, not a pipe for instance, on which a program could wait forever. A symbolic link is not followed.
    /// </summary>
    /// <exception cref="IOException">The file is too large.</exception>
    public static bool IsOrdinaryFile(string path) =>
        File.Exists(path) && (OperatingSystem.IsWindows() || GetUnixEntry(path).EntryType is TarEntryType.RegularFile or TarEntryType.HardLink);

    /// <summary>Checks that opening a file cannot block forever. Unlike <see cref="IsOrdinaryFile"/>, accepts any size and a link.</summary>
    /// <exception cref="FileNotFoundException">The file does not exist, or is a directory.</exception>
    /// <exception cref="GitInvalidDataException">This is not an ordinary file.</exception>
    public static void ThrowIfNotOrdinaryFile(string path) => FileRetry.Run(() => CheckOrdinaryFile(path));

    private static void CheckOrdinaryFile(string path)
    {
        // Only pipes and devices have no length, besides empty files. Most of the time, this avoids a slower check.
        var file = new FileInfo(path);
        if (file.LinkTarget is not null)
        {
            path = RealPath.Resolve(path);
            file = new FileInfo(path);
        }

        if (file.Length == 0 && !IsOrdinaryFile(path) && File.Exists(path))
        {
            throw new GitInvalidDataException($"'{UntrustedText.Neutralize(path)}' is not an ordinary file.");
        }
    }

    private static int GetUnixOwner(string path) => GetUnixEntry(path).Uid;

    private static TarEntry GetUnixEntry(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists && file.LinkTarget is null && file.Length > MaxLength)
        {
            throw new IOException($"The file '{path}' is too large.");
        }

        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(Path.TrimEndingDirectorySeparator(path), "entry");
        }

        archive.Position = 0;
        using var reader = new TarReader(archive);
        return reader.GetNextEntry() ?? throw new IOException($"The properties of '{path}' cannot be read.");
    }

    private static int FindCurrentUnixUser()
    {
        if (Environment.IsPrivilegedProcess)
        {
            return 0;
        }

        // A new file belongs to the current user.
        var file = Path.GetTempFileName();
        try
        {
            return GetUnixOwner(file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsCurrentWindowsUser(string path)
    {
        FileSystemSecurity security = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Owner);
        using var user = WindowsIdentity.GetCurrent();
        var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;

        // What an administrator creates can belong to the group of administrators.
        return owner is not null
            && (owner == user.User
                || (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) && new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)));
    }
}
