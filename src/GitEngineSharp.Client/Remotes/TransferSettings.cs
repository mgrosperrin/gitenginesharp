using GitEngineSharp.Configuration;
using GitEngineSharp.Features;
using GitEngineSharp.Fetching;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Remotes;

/// <summary>Finds what Git would do during a fetch or a push because of a repository or its configuration, and that is not supported.</summary>
internal static class TransferSettings
{
    /// <summary>Records what prevents a fetch.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="remoteName">The name of the server, or null if it is only known by its URL.</param>
    /// <param name="endpoint">How to reach the server.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void CheckFetch(DiskRepository repository, string? remoteName, RemoteEndpoint endpoint, OperationSupport support)
    {
        var configuration = repository.Configuration;
        if (repository.Format.PartialCloneRemote is not null)
        {
            support.Require(GitFeature.PartialClone, "the configuration 'extensions.partialClone'");
        }

        if (remoteName is not null)
        {
            if (configuration.GetBoolean($"remote.{remoteName}.promisor") == true)
            {
                Require(support, GitFeature.PartialClone, $"remote.{remoteName}.promisor");
            }

            RequireIfSet(configuration, $"remote.{remoteName}.partialclonefilter", GitFeature.PartialClone, support);
            RequireIfSet(configuration, $"remote.{remoteName}.serveroption", GitFeature.TransferSetting, support);
            RequireIfSet(configuration, $"remote.{remoteName}.vcs", GitFeature.RemoteHelper, support);
            // Fails if the setting is invalid, as the fetch.
            _ = RemoteHead.Read(configuration, remoteName);
            foreach (var rule in configuration.GetAll($"remote.{remoteName}.fetch").Where(e => Refspec.DesignatesObject(e.Value ?? "")))
            {
                support.Require(
                    GitFeature.TransferSetting,
                    $"the rule '{UntrustedText.Neutralize(rule.Value!)}', which designates an object by its ID",
                    "Use the name of a reference.");
            }
        }

        foreach (var key in new[] { "fetch.fsckObjects", "transfer.fsckObjects" })
        {
            if (configuration.GetBoolean(key) is { } isChecked)
            {
                if (isChecked)
                {
                    Require(support, GitFeature.TransferSetting, key);
                }

                break;
            }
        }

        CheckSubmodules(repository, "fetch.recurseSubmodules", support);
        CheckTransport(configuration, remoteName, endpoint, support);
        HookFinder.Check(repository, "reference-transaction", support);
    }

    /// <summary>Records what prevents a push.</summary>
    /// <inheritdoc cref="CheckFetch"/>
    public static void CheckPush(DiskRepository repository, string? remoteName, RemoteEndpoint endpoint, OperationSupport support)
    {
        var configuration = repository.Configuration;
        if (remoteName is not null)
        {
            RequireIfSet(configuration, $"remote.{remoteName}.vcs", GitFeature.RemoteHelper, support);
            RequireIfTrue(configuration, $"remote.{remoteName}.mirror", support);
        }

        RequireIfSet(configuration, "push.pushOption", GitFeature.TransferSetting, support);
        RequireIfTrue(configuration, "push.followTags", support);

        if (configuration.GetString("push.gpgSign") is { } signature && ConfigurationValue.ParseBoolean(signature) != false)
        {
            support.Require(GitFeature.RequiredSignature, "the configuration 'push.gpgSign'");
        }

        CheckSubmodules(repository, "push.recurseSubmodules", support);
        CheckTransport(configuration, remoteName, endpoint, support);
        HookFinder.Check(repository, "pre-push", support);
        HookFinder.Check(repository, "reference-transaction", support);
    }

    /// <summary>Records what prevents any exchange with a server.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="remoteName">The name of the server, or null if the configuration does not know it.</param>
    /// <param name="endpoint">How to reach the server.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void CheckTransport(GitConfiguration configuration, string? remoteName, RemoteEndpoint endpoint, OperationSupport support)
    {
        if (endpoint.Address is not { } address)
        {
            return;
        }

        var key = configuration.GetString($"protocol.{address.Scheme}.allow") is not null ? $"protocol.{address.Scheme}.allow" : "protocol.allow";
        if (configuration.GetString(key) == "never")
        {
            Require(support, GitFeature.TransferSetting, key);
        }

        if (endpoint.HasPassword && configuration.GetString("transfer.credentialsInUrl") == "die")
        {
            Require(support, GitFeature.TransferSetting, "transfer.credentialsInUrl");
        }

        if (!endpoint.UsesApplicationClient)
        {
            HttpSettings.Check(configuration, address, endpoint.UserName, remoteName, support);
        }
    }

    /// <summary>Records that Git would use another URL than the one that the application gave.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="url">The URL, without credentials.</param>
    /// <param name="isPush">Whether the exchange is a push.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void CheckUrl(GitConfiguration configuration, string url, bool isPush, OperationSupport support)
    {
        if (RemoteUrls.IsRewritten(configuration, url, isPush))
        {
            support.Require(
                GitFeature.TransferSetting,
                $"the configuration 'url.*.{(isPush ? "insteadOf' or 'url.*.pushInsteadOf" : "insteadOf")}', which replaces the URL '{UntrustedText.Neutralize(url)}'",
                "Give the URL that Git would use.");
        }
    }

    /// <summary>Submodules are not supported. This only matters if the repository contains some.</summary>
    private static void CheckSubmodules(DiskRepository repository, string key, OperationSupport support)
    {
        foreach (var name in new[] { key, "submodule.recurse" })
        {
            // Other values than Booleans ask for something too.
            if (repository.Configuration.GetAll(name) is [.., var entry])
            {
                if (ConfigurationValue.ParseBoolean(entry.Value) != false
                    && Directory.Exists(Path.Join(repository.Location.CommonDirectory, "modules")))
                {
                    Require(support, GitFeature.TransferSetting, name);
                }

                return;
            }
        }
    }

    private static void RequireIfTrue(GitConfiguration configuration, string key, OperationSupport support)
    {
        if (configuration.GetBoolean(key) == true)
        {
            Require(support, GitFeature.TransferSetting, key);
        }
    }

    private static void RequireIfSet(GitConfiguration configuration, string key, GitFeature feature, OperationSupport support)
    {
        // Several of these settings are lists, which an empty value resets.
        if (configuration.GetAll(key) is [.., { Value: not "" }])
        {
            Require(support, feature, key);
        }
    }

    private static void Require(OperationSupport support, GitFeature feature, string key) =>
        support.Require(feature, $"the configuration '{UntrustedText.Neutralize(key)}'");
}
