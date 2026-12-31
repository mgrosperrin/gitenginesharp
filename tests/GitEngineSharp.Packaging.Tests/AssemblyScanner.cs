using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace GitEngineSharp.Packaging.Tests;

/// <summary>Finds what a shipped assembly must not contain: native code and process launching.</summary>
internal static class AssemblyScanner
{
    private static readonly HashSet<string> ForbiddenTypes =
    [
        "System.Diagnostics.Process",
        "System.Diagnostics.ProcessStartInfo",
        "System.Runtime.InteropServices.NativeLibrary",
        "System.Runtime.InteropServices.DllImportAttribute",
        "System.Runtime.InteropServices.LibraryImportAttribute",
    ];

    private static readonly HashSet<string> ForbiddenMembers =
    [
        "System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer",
    ];

    public static IReadOnlyList<string> Scan(Stream assembly)
    {
        using var pe = new PEReader(assembly, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } header)
        {
            return ["native binary"];
        }

        var findings = new List<string>();
        if (!header.Flags.HasFlag(CorFlags.ILOnly))
        {
            findings.Add("mixed-mode assembly");
        }

        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.MethodDefinitions)
        {
            var method = metadata.GetMethodDefinition(handle);
            if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
            {
                findings.Add($"P/Invoke: {metadata.GetString(method.Name)}");
            }
        }

        foreach (var handle in metadata.TypeReferences)
        {
            var name = GetFullName(metadata, handle);
            if (ForbiddenTypes.Contains(name))
            {
                findings.Add($"forbidden type: {name}");
            }
        }

        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind == HandleKind.TypeReference)
            {
                var name = $"{GetFullName(metadata, (TypeReferenceHandle)member.Parent)}.{metadata.GetString(member.Name)}";
                if (ForbiddenMembers.Contains(name))
                {
                    findings.Add($"forbidden member: {name}");
                }
            }
        }

        // calli to an unmanaged function pointer leaves only a standalone signature behind.
        for (var row = 1; row <= metadata.GetTableRowCount(TableIndex.StandAloneSig); row++)
        {
            var signature = metadata.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(row));
            var signatureHeader = metadata.GetBlobReader(signature.Signature).ReadSignatureHeader();
            if (signatureHeader.Kind == SignatureKind.Method
                && signatureHeader.CallingConvention is not (SignatureCallingConvention.Default or SignatureCallingConvention.VarArgs))
            {
                findings.Add("unmanaged function pointer call");
            }
        }

        return findings;
    }

    private static string GetFullName(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var type = metadata.GetTypeReference(handle);
        return $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
    }
}
