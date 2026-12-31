using System.Text;
using GitEngineSharp.Files;

namespace GitEngineSharp.Repositories;

/// <summary>A reference that a fetch has just read on a server.</summary>
/// <param name="Name">The complete name on the server.</param>
/// <param name="Id">What it designates.</param>
/// <param name="IsForMerge">Whether "git pull" would merge it into the current branch.</param>
internal sealed record FetchHeadEntry(GitPath Name, ObjectId Id, bool IsForMerge);

/// <summary>Writes the file "FETCH_HEAD", which tells other commands what the last fetch read, stored in a local reference or not.</summary>
internal static class FetchHead
{
    private const int Timeout = 1000;

    /// <summary>Prepares the file, without replacing the previous one yet.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="entries">What was read.</param>
    /// <param name="url">The URL of the server, without credentials.</param>
    /// <param name="cancellationToken">Stops waiting for another program.</param>
    /// <exception cref="GitLockedException">Another program is writing the file.</exception>
    public static LockFile Prepare(DiskRepository repository, IEnumerable<FetchHeadEntry> entries, string url, CancellationToken cancellationToken)
    {
        var path = Path.Join(repository.Location.GitDirectory, "FETCH_HEAD");
        var file = LockFile.Wait(path, Timeout, cancellationToken);
        try
        {
            // The sort keeps the order of the references that have the same purpose.
            var name = TrimUrl(url);
            foreach (var entry in entries.OrderBy(e => e.IsForMerge ? 0 : 1))
            {
                file.Content.Write(Encoding.ASCII.GetBytes($"{entry.Id}\t{(entry.IsForMerge ? "" : "not-for-merge")}\t"));
                Describe(entry.Name, file.Content);
                file.Content.Write(Encoding.UTF8.GetBytes(name + "\n"));
            }

            file.Content.Dispose();
            repository.SharedPermissions?.Apply(path + ".lock");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static void Describe(GitPath name, Stream output)
    {
        if (name == "HEAD")
        {
            return;
        }

        var (kind, prefix) = name.Bytes.StartsWith("refs/heads/"u8) ? ("branch ", 11)
            : name.Bytes.StartsWith("refs/tags/"u8) ? ("tag ", 10)
            : name.Bytes.StartsWith("refs/remotes/"u8) ? ("remote-tracking branch ", 13)
            : ("", 0);
        output.Write(Encoding.ASCII.GetBytes(kind + "'"));
        output.Write(name.Bytes[prefix..]);
        output.Write("' of "u8);
    }

    private static string TrimUrl(string url)
    {
        var trimmed = url.TrimEnd('/');
        return trimmed.EndsWith(".git", StringComparison.Ordinal) ? trimmed[..^4] : trimmed;
    }
}
