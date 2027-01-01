using System.Text;

namespace GitEngineSharp.Committing;

/// <summary>Cleans up the messages of commits, according to "commit.cleanup".</summary>
internal sealed class CommitMessage
{
    private const string DefaultMarker = "#";

    private readonly bool _isVerbatim;

    /// <summary>The start of the lines to remove, or null to keep all of them.</summary>
    private readonly string? _comment;

    /// <summary>The start of the lines that are comments in an editor, or null if Git chooses it according to the message.</summary>
    private readonly string? _marker;

    /// <summary>Whether the configuration chooses how to clean up.</summary>
    private readonly bool _isConfigured;

    /// <param name="configuration">The configuration of the repository, or null if it is in memory.</param>
    /// <exception cref="GitInvalidDataException">A setting is invalid.</exception>
    public CommitMessage(GitConfiguration? configuration)
    {
        const string Key = "commit.cleanup";
        var mode = configuration?.GetString(Key);
        _marker = configuration is null ? DefaultMarker : ReadMarker(configuration);
        _isConfigured = mode is not (null or "default");
        switch (mode)
        {
            // The last one only has an effect in an editor.
            case null or "default" or "whitespace" or "scissors":
                break;
            case "verbatim":
                _isVerbatim = true;
                break;
            case "strip":
                _comment = _marker;
                break;
            default:
                throw new GitInvalidDataException($"The value of '{Key}' is invalid.");
        }
    }

    /// <summary>Whether a message says nothing. As in Git, signatures such as "Signed-off-by" do not count.</summary>
    public bool IsEmpty(string message) => _isVerbatim ? message.Length == 0
        : message.Split('\n').All(l => string.IsNullOrWhiteSpace(l) || l.StartsWith("Signed-off-by: ", StringComparison.Ordinal));

    /// <summary>Gives the message to store.</summary>
    public string Clean(string message) => _isVerbatim ? message : RemoveSpaces(message, _comment);

    /// <summary>
    /// Gives the message to store for a commit that is replayed, such as by "git cherry-pick". It stays as it is, unless the configuration says
    /// otherwise or a line was added to it.
    /// </summary>
    /// <param name="message">The message, in which each character stands for one byte.</param>
    /// <param name="hasNewLine">Whether a line was added.</param>
    public string CleanCopy(string message, bool hasNewLine) => _isVerbatim || !(_isConfigured || hasNewLine)
        ? message
        : RemoveSpaces(message, ToBytes(_comment));

    /// <summary>
    /// Gives the message of several commits that are combined, in which each character stands for one byte. Git always removes the lines that are
    /// comments, whatever "commit.cleanup" says.
    /// </summary>
    public string CleanCombination(string message) => RemoveSpaces(message, ToBytes(_marker));

    /// <summary>Gives the message of a commit that is replayed after a conflict, in the same form. Git then opens it in an editor.</summary>
    public string CleanEdited(string message) => _isVerbatim ? (message.Length == 0 || message.EndsWith('\n') ? message : message + '\n') : RemoveSpaces(message, ToBytes(_isConfigured ? _comment : _marker));

    /// <summary>Gives the message that Git leaves in the file "COMMIT_EDITMSG": with its comments.</summary>
    public string CleanForEditor(string message) => _isVerbatim ? message : RemoveSpaces(message, null);

    /// <summary>
    /// Removes the spaces at the end of the lines, the empty lines at both ends and those that follow another one, and possibly the lines that
    /// start with a marker.
    /// </summary>
    private static string RemoveSpaces(string message, string? comment)
    {
        var result = new StringBuilder();
        var hasEmptyLine = false;
        foreach (var line in message.Split('\n'))
        {
            if (comment is not null && line.StartsWith(comment, StringComparison.Ordinal))
            {
                continue;
            }

            var text = line.TrimEnd([' ', '\t', '\r']);
            if (text.Length == 0)
            {
                hasEmptyLine = true;
                continue;
            }

            if (hasEmptyLine && result.Length > 0)
            {
                result.Append('\n');
            }

            hasEmptyLine = false;
            result.Append(text).Append('\n');
        }

        return result.ToString();
    }

    private static string? ToBytes(string? text) => text is null ? null : Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));

    private static string? ReadMarker(GitConfiguration configuration)
    {
        // The last one of the two names counts. Recent versions of Git accept several characters.
        var value = configuration.Entries.LastOrDefault(e => e.Key is "core.commentchar" or "core.commentstring");
        return value is null ? DefaultMarker
            : string.Equals(value.Value, "auto", StringComparison.OrdinalIgnoreCase) ? null // Git then chooses a character that starts no line.
            : value.Value is { Length: > 0 } text && !text.Contains('\n', StringComparison.Ordinal) ? text
            : throw new GitInvalidDataException("The value of 'core.commentChar' is invalid.");
    }
}
