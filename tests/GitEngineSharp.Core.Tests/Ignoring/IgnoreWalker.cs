using System.Text;
using GitEngineSharp.Ignoring;

namespace GitEngineSharp.Core.Tests.Ignoring;

/// <summary>Walks a working tree without tracked files, to compare it with "git check-ignore" and "git ls-files".</summary>
internal sealed class IgnoreWalker
{
    /// <summary>The rule of each entry, in the format of "git check-ignore -v -z": source, line, pattern and path.</summary>
    public Dictionary<string, string> Rules { get; } = [];

    /// <summary>All the ignored files, even in ignored directories.</summary>
    public SortedSet<string> IgnoredFiles { get; } = new(StringComparer.Ordinal);

    /// <summary>The ignored entries, but not the content of ignored directories. Directories end with "/".</summary>
    public SortedSet<string> IgnoredEntries { get; } = new(StringComparer.Ordinal);

    /// <summary>The files and the directories that contain something to add, without the content of these directories.</summary>
    public SortedSet<string> UntrackedEntries { get; } = new(StringComparer.Ordinal);

    public void Walk(IgnoreDirectory root, string path) => Walk(root, path, "", isInsideEntry: false);

    /// <summary>Returns whether there is a file that is not ignored.</summary>
    /// <param name="directory">The rules.</param>
    /// <param name="path">The directory on the disk.</param>
    /// <param name="prefix">The same directory relative to the working tree, with a slash at the end.</param>
    /// <param name="isInsideEntry">Whether the directory is already in the ignored entries, or in one of them.</param>
    private bool Walk(IgnoreDirectory directory, string path, string prefix, bool isInsideEntry)
    {
        var hasUntracked = false;
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if (entry.Name == ".git")
            {
                continue;
            }

            var isDirectory = entry is DirectoryInfo && entry.LinkTarget is null;
            var name = prefix + entry.Name;
            var rule = directory.Find(entry.Name, isDirectory);
            var isIgnored = rule is { IsNegated: false };
            Rules.Add(name, rule is null ? "|||" : $"{rule.Source}|{rule.Line}|{Encoding.Latin1.GetString(rule.Text)}|");
            if (isIgnored && !isInsideEntry)
            {
                IgnoredEntries.Add(isDirectory ? name + "/" : name);
            }

            if (isDirectory)
            {
                var untracked = new List<string>(UntrackedEntries);
                if (Walk(directory.Enter(entry.Name), entry.FullName, name + "/", isInsideEntry || isIgnored))
                {
                    // The directory replaces its content.
                    UntrackedEntries.IntersectWith(untracked);
                    UntrackedEntries.Add(name + "/");
                    hasUntracked = true;
                }
            }
            else if (isIgnored)
            {
                IgnoredFiles.Add(name);
            }
            else
            {
                UntrackedEntries.Add(name);
                hasUntracked = true;
            }
        }

        return hasUntracked;
    }
}
