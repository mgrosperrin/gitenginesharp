using GitEngineSharp.Configuration;
using GitEngineSharp.Features;
using GitEngineSharp.Repositories;

namespace GitEngineSharp.Remotes;

/// <summary>Finds what Git would do during a fetch or a push because of a repository or its configuration, and that is not supported.</summary>
internal static class TransferSettings
{
    /// <summary>Records what prevents a fetch.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="remoteName">The name of the server.</param>
    /// <param name="endpoint">How to reach the server.</param>
    /// <param name="support">The operation.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void CheckFetch(DiskRepository repository, string remoteName, RemoteEndpoint endpoint, OperationSupport support)
    {
        var configuration = repository.Configuration;
        if (repository.Format.PartialCloneRemote is not null)
        {
            support.Require(GitFeature.PartialClone, "the configuration 'extensions.partialClone'");
        }

        if (configuration.GetBoolean($"remote.{remoteName}.promisor") == true)
        {
            Require(support, GitFeature.PartialClone, $"remote.{remoteName}.promisor");
        }

        RequireIfSet(configuration, $"remote.{remoteName}.partialclonefilter", GitFeature.PartialClone, support);
        RequireIfSet(configuration, $"remote.{remoteName}.serveroption", GitFeature.TransferSetting, support);
        RequireIfSet(configuration, $"remote.{remoteName}.vcs", GitFeature.RemoteHelper, support);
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
    public static void CheckPush(DiskRepository repository, string remoteName, RemoteEndpoint endpoint, OperationSupport support)
    {
        var configuration = repository.Configuration;
        RequireIfSet(configuration, $"remote.{remoteName}.vcs", GitFeature.RemoteHelper, support);
        RequireIfSet(configuration, "push.pushOption", GitFeature.TransferSetting, support);
        foreach (var key in new[] { $"remote.{remoteName}.mirror", "push.followTags" })
        {
            if (configuration.GetBoolean(key) == true)
            {
                Require(support, GitFeature.TransferSetting, key);
            }
        }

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
