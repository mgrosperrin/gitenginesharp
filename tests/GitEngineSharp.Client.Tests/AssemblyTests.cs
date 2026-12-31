using System.Reflection;

namespace GitEngineSharp.Client.Tests;

public class AssemblyTests
{
    [Fact]
    public void References_only_the_expected_assemblies()
    {
        var references = Assembly.Load("GitEngineSharp.Client").GetReferencedAssemblies();

        Assert.DoesNotContain(references, r => !IsAllowed(r.Name!));
    }

    private static bool IsAllowed(string name) =>
        name.StartsWith("System.", StringComparison.Ordinal) || name == "GitEngineSharp.Core";
}
