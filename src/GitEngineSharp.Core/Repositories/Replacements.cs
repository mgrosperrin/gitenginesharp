using GitEngineSharp.Configuration;
using GitEngineSharp.Files;
using GitEngineSharp.References;

namespace GitEngineSharp.Repositories;

/// <summary>Tells whether Git would replace some objects of a repository by others when it follows the history.</summary>
internal static class Replacements
{
    private const int MaxGraftsLength = 16 * 1024 * 1024;

    /// <returns>What replaces objects, or null if nothing does.</returns>
    public static string? Find(DiskRepository repository, IReferenceStore references)
    {
        if (repository.Configuration.GetBoolean("core.useReplaceRefs") != false && references.List("refs/replace/") is [var first, ..])
        {
            return $"the reference '{first.Name}'";
        }

        // An older mechanism, that Git still applies.
        var path = Path.Join(repository.Location.CommonDirectory, "info", "grafts");
        return HasGrafts(path) ? $"the file '{path}'" : null;
    }

    private static bool HasGrafts(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        FileOwner.ThrowIfNotOrdinaryFile(path);
        var content = ConfigurationLoader.ReadFile(path, MaxGraftsLength).AsSpan();
        foreach (var range in content.Split((byte)'\n'))
        {
            var line = content[range].Trim(" \t\r"u8);
            if (!line.IsEmpty && line[0] != '#')
            {
                return true;
            }
        }

        return false;
    }
}
