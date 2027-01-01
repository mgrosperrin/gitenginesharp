using System.Text;
using GitEngineSharp.Objects;

namespace GitEngineSharp.Replaying;

/// <summary>
/// The texts of a commit to cherry-pick or to revert, converted to UTF-8 as Git does. Each character stands for one byte, so that what is not
/// valid is not lost.
/// </summary>
internal sealed class SourceCommit
{
    public SourceCommit(GitCommit commit)
    {
        Commit = commit;
        var (headers, message) = HeaderFormat.Split(ConvertToUtf8(commit.Content.Span));
        while (Author is null && !headers.IsEmpty)
        {
            var (name, value) = HeaderFormat.ReadHeader(ref headers);
            if (name.SequenceEqual("author"u8))
            {
                // What could follow on other lines would forge headers.
                Author = Encoding.Latin1.GetString(value).Split('\n')[0];
            }
        }

        Message = RemoveFirstEmptyLines(Encoding.Latin1.GetString(message));
        Title = Message.Split('\n', 2)[0];
    }

    public GitCommit Commit { get; }

    /// <summary>The author with its date, even if they are malformed, or null if there is none.</summary>
    public string? Author { get; }

    /// <summary>The message, without the empty lines at its start.</summary>
    public string Message { get; }

    /// <summary>The first line of the message.</summary>
    public string Title { get; }

    private static ReadOnlySpan<byte> ConvertToUtf8(ReadOnlySpan<byte> content)
    {
        try
        {
            return HeaderFormat.FindEncoding(HeaderFormat.Split(content).Headers) is { } encoding
                ? GitText.StrictUtf8.GetBytes(encoding.GetString(content))
                : content;
        }
        catch (DecoderFallbackException)
        {
            return content;
        }
    }

    private static string RemoveFirstEmptyLines(string message)
    {
        var start = 0;
        for (var i = 0; i < message.Length && message[i] is ' ' or '\t' or '\r' or '\n'; i++)
        {
            if (message[i] == '\n')
            {
                start = i + 1;
            }
        }

        // The last line can have spaces only, without a line feed.
        return message.AsSpan(start).ContainsAnyExcept(" \t\r\n") ? message[start..] : "";
    }
}
