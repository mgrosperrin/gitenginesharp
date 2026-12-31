using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GitEngineSharp.Packaging.Tests;

/// <summary>Forbidden calls, never executed, that prove the scanner detects them.</summary>
internal static class Sample
{
#pragma warning disable SYSLIB1054, CA5392 // The classic DllImport is precisely what must be detected.
    [DllImport("sample")]
    private static extern int NativeCall();
#pragma warning restore SYSLIB1054, CA5392

    public static int CallNative() => NativeCall();

    public static void StartProcess() => Process.Start("git")?.Dispose();

    public static nint LoadLibrary() => NativeLibrary.Load("sample");

    public static object CreateComObject() => new ComClass();

    public static object? CreateFromProgId() =>
        OperatingSystem.IsWindows() ? Type.GetTypeFromProgID("Sample") : null;

    public static ProcessStartInfo DescribeProcess() => new("git");

    public static Action FromPointer(nint pointer) => Marshal.GetDelegateForFunctionPointer<Action>(pointer);

    public static System.Runtime.Loader.AssemblyLoadContext LoadContext() =>
        System.Runtime.Loader.AssemblyLoadContext.Default;

    public static unsafe int CallPointer(nint pointer) => ((delegate* unmanaged<int>)pointer)();

    [ComImport, Guid("00000000-0000-0000-0000-000000000001")]
    private class ComClass;
}
