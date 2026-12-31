namespace GitEngineSharp.Features;

/// <summary>Finds the transport that Git would use for the URL of a remote repository.</summary>
internal static class RemoteUrl
{
    private const string HttpsAdvice = "Use the HTTPS URL of the repository.";

    /// <summary>Records why the URL cannot be used, if that is the case. HTTP and HTTPS are supported.</summary>
    /// <param name="url">The URL, once Git's rewriting rules such as "insteadOf" have been applied.</param>
    /// <param name="support">The operation that uses the URL.</param>
    public static void CheckTransport(string url, OperationSupport support)
    {
        if (GetUnsupportedTransport(url) is { } feature)
        {
            support.Require(feature, $"the URL '{RemoveCredentials(url)}'", HttpsAdvice);
        }
    }

    public static GitFeature? GetUnsupportedTransport(string url)
    {
        // "helper::address" names the program to run.
        var name = GetSchemeLength(url);
        if (url.AsSpan(name).StartsWith("::"))
        {
            return GitFeature.RemoteHelper;
        }

        if (url.AsSpan(name).StartsWith("://"))
        {
            // As in Git, the case matters: "HTTPS://" designates a remote helper named "HTTPS".
            return url[..name] switch
            {
                "https" or "http" => null,
                "ssh" or "git+ssh" or "ssh+git" => GitFeature.SshTransport,
                "git" => GitFeature.GitProtocolTransport,
                "file" => GitFeature.LocalTransport,
                _ => GitFeature.RemoteHelper,
            };
        }

        // "host:path" means SSH, unless a slash comes before the colon or, on Windows, unless it is a drive.
        var colon = url.IndexOf(':', StringComparison.Ordinal);
        var slash = url.IndexOf('/', StringComparison.Ordinal);
        var isDrive = OperatingSystem.IsWindows() && colon == 1 && char.IsAsciiLetter(url[0]);
        return colon >= 0 && (slash < 0 || colon < slash) && !isDrive ? GitFeature.SshTransport : GitFeature.LocalTransport;
    }

    /// <summary>Returns the URL in a form that can be shown: without user, password, query or control characters.</summary>
    public static string RemoveCredentials(string url)
    {
        var name = GetSchemeLength(url);
        if (url.AsSpan(name).StartsWith("::"))
        {
            // The address can be anything, including another URL or a command line.
            return $"{url[..name]}::...";
        }

        // A password can contain "/", "?" or "@" if it was not encoded: everything up to the last "@" is hidden.
        var start = url.AsSpan(name).StartsWith("://") ? name + 3 : 0;
        var rest = url[Math.Max(start, url.LastIndexOf('@') + 1)..];
        var end = rest.AsSpan().IndexOfAny('?', '#');
        var shown = string.Concat(url.AsSpan(0, start), end < 0 ? rest : rest.AsSpan(0, end));
        return string.Create(shown.Length, shown, static (span, text) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = char.IsControl(text[i]) ? '?' : text[i];
            }
        });
    }

    private static int GetSchemeLength(string url)
    {
        var length = 0;
        while (length < url.Length && (char.IsAsciiLetterOrDigit(url[length]) || url[length] is '+' or '-' or '.'))
        {
            length++;
        }

        return length;
    }
}
