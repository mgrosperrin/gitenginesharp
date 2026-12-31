using System.Formats.Tar;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace GitEngineSharp.Files;

/// <summary>Tells who owns a file, to detect a repository that another user has put there.</summary>
internal static class FileOwner
{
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
    /// Gives the number of the owner. .NET has no direct access to it, but writes it in the header of an archive.
    /// </summary>
    internal static int GetUnixOwner(string path)
    {
        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            writer.WriteEntry(Path.TrimEndingDirectorySeparator(path), "entry");
        }

        archive.Position = 0;
        using var reader = new TarReader(archive);
        return reader.GetNextEntry()?.Uid ?? throw new IOException($"The owner of '{path}' cannot be read.");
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
