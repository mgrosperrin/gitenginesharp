using System.IO.Compression;
using System.Xml.Linq;

namespace GitEngineSharp.Packaging.Tests;

/// <summary>Checks a NuGet package against the exact list of files and dependencies it may contain.</summary>
internal static class PackageScanner
{
    public static IReadOnlyList<string> Scan(Stream package, string id, params string[] allowedDependencies)
    {
        var findings = new List<string>();
        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName == $"lib/net11.0/{id}.dll")
            {
                findings.AddRange(ScanAssembly(entry));
            }
            else if (entry.FullName == $"{id}.nuspec")
            {
                findings.AddRange(ScanDependencies(entry, allowedDependencies));
            }
            else if (!IsAllowed(entry.FullName, id))
            {
                findings.Add($"unexpected file: {entry.FullName}");
            }
        }

        if (archive.GetEntry($"lib/net11.0/{id}.dll") is null)
        {
            findings.Add("missing library");
        }

        return findings;
    }

    private static bool IsAllowed(string path, string id) =>
        path == $"lib/net11.0/{id}.xml"
        || path is "README.md" or "THIRD-PARTY-NOTICES.txt" or "[Content_Types].xml" or "_rels/.rels"
        || (path.StartsWith("package/services/metadata/core-properties/", StringComparison.Ordinal)
            && path.EndsWith(".psmdcp", StringComparison.Ordinal));

    private static IReadOnlyList<string> ScanAssembly(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        try
        {
            return AssemblyScanner.Scan(buffer);
        }
        catch (BadImageFormatException)
        {
            return ["native binary"];
        }
    }

    private static List<string> ScanDependencies(ZipArchiveEntry entry, string[] allowed)
    {
        using var stream = entry.Open();
        return XDocument.Load(stream).Descendants()
            .Where(e => e.Name.LocalName == "dependency")
            .Select(e => (string?)e.Attribute("id") ?? "")
            .Where(dependency => !allowed.Contains(dependency))
            .Select(dependency => $"unexpected dependency: {dependency}")
            .ToList();
    }
}
