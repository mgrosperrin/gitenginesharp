using System.Collections.Immutable;
using System.Text;
using GitEngineSharp.Committing;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Replaying;

/// <summary>A commit that is being made from one or several steps of a rebase. In the texts, each character stands for one byte.</summary>
internal sealed record CombinedCommit
{
    private static readonly string[] CombinationPrefixes = ["squash! ", "fixup! ", "amend! "];

    /// <summary>The tree before the first step.</summary>
    public required ObjectId ParentTreeId { get; init; }

    public required string Author { get; init; }

    /// <summary>Whether the first commit already changed nothing. It is then kept.</summary>
    public required bool IsKeptEmpty { get; init; }

    public required ImmutableList<ObjectId> SourceIds { get; init; }

    public required ImmutableList<string> Messages { get; init; }

    /// <summary>How many messages are used. As in Git, that of a commit that changes nothing is not, unless another step follows.</summary>
    public int UsedMessageCount { get; init; } = 1;

    /// <summary>Adds a step.</summary>
    public CombinedCommit Add(SourceCommit source, GitRebaseStep step, CommitMessage format, bool hasEffect)
    {
        var messages = step.Message is { } given ? [Prepare(given, format)]
            : step.Action == GitRebaseAction.Squash ? Messages.Add(RemoveCombinationTitle(source.Message))
            : Messages;
        return this with
        {
            SourceIds = SourceIds.Add(source.Commit.Id),
            Messages = messages,
            UsedMessageCount = hasEffect || step.Message is not null ? messages.Count : UsedMessageCount,
        };
    }

    /// <summary>Gives the final message.</summary>
    public string GetMessage(CommitMessage format) =>
        UsedMessageCount == 1 ? Messages[0] : format.CleanCombination(string.Join("\n\n", Messages.Take(UsedMessageCount)));

    /// <summary>Cleans up a message that the caller gives.</summary>
    public static string Prepare(string message, CommitMessage format) =>
        Encoding.Latin1.GetString(GitText.StrictUtf8.GetBytes(format.Clean(message)));

    /// <summary>Removes a title that only told Git with which commit to combine this one.</summary>
    private static string RemoveCombinationTitle(string message)
    {
        if (!Array.Exists(CombinationPrefixes, p => message.StartsWith(p, StringComparison.Ordinal)))
        {
            return message;
        }

        var end = message.IndexOf("\n\n", StringComparison.Ordinal);
        return end < 0 ? "" : message[end..];
    }
}
