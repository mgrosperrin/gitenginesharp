using GitEngineSharp.Committing;
using GitEngineSharp.References;
using GitEngineSharp.Repositories;
using GitEngineSharp.Staging;

namespace GitEngineSharp.Features;

/// <summary>Finds what prevents the index of a repository from being changed or committed.</summary>
internal static class IndexChangeSupport
{
    private static readonly string[] CommitHooks = ["pre-commit", "prepare-commit-msg", "commit-msg", "reference-transaction", "post-commit"];

    /// <summary>Examines an operation that changes the index.</summary>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static OperationSupport CheckChange(DiskRepository repository)
    {
        var support = new OperationSupport(repository.Options);
        if (IndexSettings.Read(repository.Configuration).UnsupportedFeature is var (feature, key))
        {
            support.Require(feature, $"the setting '{key}'");
        }

        HookFinder.Check(repository, "post-index-change", support);
        return support;
    }

    /// <summary>Examines an operation that also reads the last commit.</summary>
    /// <inheritdoc cref="CheckChange"/>
    public static OperationSupport CheckRemoval(DiskRepository repository, IReferenceStore references)
    {
        var support = CheckChange(repository);
        if (Replacements.Find(repository, references) is { } place)
        {
            support.Require(GitFeature.ReplacementReferences, place);
        }

        return support;
    }

    /// <summary>Examines the creation of a commit.</summary>
    /// <param name="repository">The repository.</param>
    /// <param name="references">Its references.</param>
    /// <param name="amends">Whether the last commit is replaced.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static OperationSupport CheckCommit(DiskRepository repository, IReferenceStore references, bool amends)
    {
        const string NotesKey = "notes.rewriteRef";
        var configuration = repository.Configuration;
        var support = CheckRemoval(repository, references);
        foreach (var hook in CommitHooks)
        {
            HookFinder.Check(repository, hook, support);
        }

        CheckCommitSettings(configuration, support);
        if (CommitState.FindAutostash(repository.Location) is { } autostash)
        {
            support.Require(GitFeature.CommitSetting, $"the file '{autostash}'", "'git commit' creates the commit, then brings these changes back.");
        }

        if (amends)
        {
            HookFinder.Check(repository, "post-rewrite", support);
            if (configuration.GetAll(NotesKey).Count > 0 && configuration.GetBoolean("notes.rewrite.amend") != false)
            {
                support.Require(GitFeature.CommitSetting, $"the setting '{NotesKey}'", "Git would also copy the notes of the commit.");
            }
        }

        return support;
    }

    /// <summary>Examines the settings that change the content of any new commit.</summary>
    /// <param name="configuration">The configuration of the repository.</param>
    /// <param name="support">Receives the obstacles.</param>
    /// <exception cref="GitException">The configuration is invalid.</exception>
    public static void CheckCommitSettings(GitConfiguration configuration, OperationSupport support)
    {
        const string EncodingKey = "i18n.commitEncoding";
        const string SignatureKey = "commit.gpgSign";
        if (configuration.GetString(EncodingKey) is { Length: > 0 } encoding && !Conversion.WorkingTreeEncoding.IsUtf8(encoding))
        {
            support.Require(GitFeature.CommitSetting, $"the setting '{EncodingKey}'", "Use UTF-8, which is the default value.");
        }

        if (configuration.GetBoolean(SignatureKey) == true)
        {
            support.Require(GitFeature.RequiredSignature, $"the setting '{SignatureKey}'");
        }
    }
}
