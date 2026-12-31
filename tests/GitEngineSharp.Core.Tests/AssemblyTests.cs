using System.Reflection;

namespace GitEngineSharp.Core.Tests;

public class AssemblyTests
{
    [Fact]
    public void References_only_the_expected_assemblies()
    {
        var references = Assembly.Load("GitEngineSharp.Core").GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => !IsAllowed(r.Name!));
    }

    // Core has no network access: HTTP and credentials belong to the client.
    private static bool IsAllowed(string name) =>
        name.StartsWith("System.", StringComparison.Ordinal)
        && !name.StartsWith("System.Net", StringComparison.Ordinal);
}
