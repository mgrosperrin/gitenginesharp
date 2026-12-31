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

    public static unsafe int CallPointer(nint pointer) => ((delegate* unmanaged<int>)pointer)();
}
