using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace GitEngineSharp.Packaging.Tests;

public class GuardTests
{
    private const string Core = "GitEngineSharp.Core";
    private const string Client = "GitEngineSharp.Client";

    [Fact]
    public void Core_package_is_fully_managed_and_has_no_dependency() =>
        Assert.Empty(ScanPackage(Core));

    [Fact]
    public void Client_package_is_fully_managed_and_depends_only_on_Core() =>
        Assert.Empty(ScanPackage(Client, Core));

    [Fact]
    public void No_other_package_is_produced()
    {
        var version = GetMetadata("PackageVersion");

        Assert.Equal(
            [$"{Client}.{version}.nupkg", $"{Core}.{version}.nupkg"],
            Directory.GetFiles(GetMetadata("PackageDirectory"), $"*.{version}.nupkg").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("P/Invoke: NativeCall")]
    [InlineData("COM import: ComClass")]
    [InlineData("embedded resource: sample.bin")]
    [InlineData("forbidden member: System.Type.GetTypeFromProgID")]
    [InlineData("forbidden type: System.Diagnostics.Process")]
    [InlineData("forbidden type: System.Diagnostics.ProcessStartInfo")]
    [InlineData("forbidden type: System.Runtime.InteropServices.Marshal")]
    [InlineData("forbidden type: System.Runtime.InteropServices.NativeLibrary")]
    [InlineData("forbidden type: System.Runtime.Loader.AssemblyLoadContext")]
    [InlineData("unmanaged function pointer call")]
    public void Scanner_detects_forbidden_code(string expected)
    {
        using var stream = File.OpenRead(typeof(Sample).Assembly.Location);

        Assert.Contains(expected, AssemblyScanner.Scan(stream));
    }

    [Theory]
    [InlineData("runtimes/linux-x64/native/libsample.so")]
    [InlineData("tools/sample.exe")]
    [InlineData("build/sample.targets")]
    [InlineData("lib/net11.0/other.dll")]
    public void Scanner_detects_unexpected_files(string path)
    {
        using var package = CreatePackage((path, "x"u8.ToArray()));

        Assert.Contains($"unexpected file: {path}", PackageScanner.Scan(package, Core));
    }

    [Fact]
    public void Scanner_detects_a_native_binary_in_place_of_the_library()
    {
        using var package = CreatePackage(($"lib/net11.0/{Core}.dll", "\u007fELF not managed"u8.ToArray()));

        Assert.Contains("native binary", PackageScanner.Scan(package, Core));
    }

    [Fact]
    public void Scanner_detects_a_missing_library()
    {
        using var package = CreatePackage();

        Assert.Contains("missing library", PackageScanner.Scan(package, Core));
    }

    [Fact]
    public void Scanner_detects_unexpected_dependencies()
    {
        var nuspec = """<package><metadata><dependencies><dependency id="Native.Sample" /></dependencies></metadata></package>""";
        using var package = CreatePackage(($"{Core}.nuspec", Encoding.UTF8.GetBytes(nuspec)));

        Assert.Contains("unexpected dependency: Native.Sample", PackageScanner.Scan(package, Core));
    }

    private static IReadOnlyList<string> ScanPackage(string id, params string[] allowedDependencies)
    {
        var path = Path.Combine(GetMetadata("PackageDirectory"), $"{id}.{GetMetadata("PackageVersion")}.nupkg");
        using var stream = File.OpenRead(path);
        return PackageScanner.Scan(stream, id, allowedDependencies);
    }

    private static string GetMetadata(string key) =>
        typeof(GuardTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    private static MemoryStream CreatePackage(params (string Path, byte[] Content)[] files)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var entry = archive.CreateEntry(path).Open();
                entry.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }
}
