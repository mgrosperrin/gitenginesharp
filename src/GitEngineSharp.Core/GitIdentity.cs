using System.Diagnostics.CodeAnalysis;

namespace GitEngineSharp;

/// <summary>Who did something and when: the author or the committer of a commit, or the creator of a tag.</summary>
public sealed record GitIdentity
{
    // What Git removes at both ends of names and email addresses: control characters, spaces and this punctuation.
    private const string TrimmedPunctuation = ",:;<>\"\\'";

    // Characters that would break the format of a commit or forge other headers.
    private const string Forbidden = "<>\0\n";

    private static readonly long MinSeconds = DateTimeOffset.MinValue.ToUnixTimeSeconds();
    private static readonly long MaxSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    /// <summary>Creates an identity.</summary>
    /// <param name="name">The name. As in Git, spaces, quotes and some punctuation are removed at both ends.</param>
    /// <param name="email">The email address, which can be empty. Cleaned up in the same way.</param>
    /// <param name="when">The date, stored with its offset and to the second.</param>
    /// <exception cref="ArgumentException">
    /// The name is empty once cleaned up, or a text contains a character that Git cannot store: "&lt;", "&gt;", NUL or a line feed.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The date is before 1970, which Git cannot store.</exception>
    public GitIdentity(string name, string email, DateTimeOffset when)
        : this(
            Validate(name, nameof(name)),
            Validate(email, nameof(email)),
            when.ToUnixTimeSeconds(),
            (int)when.Offset.TotalMinutes)
    {
        ArgumentException.ThrowIfNullOrEmpty(Name, nameof(name));
        ArgumentOutOfRangeException.ThrowIfNegative(UnixTimeSeconds, nameof(when));
    }

    internal GitIdentity(string name, string email, long unixTimeSeconds, int offsetMinutes)
    {
        Name = name;
        Email = email;
        UnixTimeSeconds = unixTimeSeconds;
        OffsetMinutes = offsetMinutes;
    }

    internal static GitIdentity Empty { get; } = new("", "", 0, 0);

    /// <summary>The name. Can be empty if the object was not written by Git.</summary>
    public string Name { get; }

    /// <summary>The email address. Can be empty.</summary>
    public string Email { get; }

    /// <summary>The date, in seconds since January 1, 1970 UTC.</summary>
    public long UnixTimeSeconds { get; }

    /// <summary>The offset from UTC, in minutes. Can be out of the usual range if the object was not written by Git.</summary>
    public int OffsetMinutes { get; }

    /// <summary>The date with its offset.</summary>
    /// <remarks>
    /// Git can store dates and offsets that .NET cannot represent: the date is then the closest one possible,
    /// and the offset is ignored.
    /// </remarks>
    public DateTimeOffset When
    {
        get
        {
            var date = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(UnixTimeSeconds, MinSeconds, MaxSeconds));
            var local = date.UtcTicks + (OffsetMinutes * TimeSpan.TicksPerMinute);
            return Math.Abs((long)OffsetMinutes) <= 14 * 60 && local >= DateTime.MinValue.Ticks && local <= DateTime.MaxValue.Ticks
                ? date.ToOffset(TimeSpan.FromMinutes(OffsetMinutes))
                : date;
        }
    }

    /// <summary>Checks an identity that may come from a malformed object, before writing it in another one.</summary>
    internal void ThrowIfNotWritable(string parameterName)
    {
        if (Name.AsSpan().ContainsAny(Forbidden)
            || Email.AsSpan().ContainsAny(Forbidden)
            || UnixTimeSeconds < 0
            || Math.Abs(OffsetMinutes) >= 100 * 60)
        {
            throw new ArgumentException("The identity comes from a malformed object and cannot be written.", parameterName);
        }
    }

    private static string Validate([NotNull] string? value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (value.AsSpan().ContainsAny(Forbidden))
        {
            throw new ArgumentException("The text contains '<', '>', NUL or a line feed.", parameterName);
        }

        var start = 0;
        var end = value.Length;
        while (start < end && IsTrimmed(value[start]))
        {
            start++;
        }

        while (end > start && IsTrimmed(value[end - 1]))
        {
            end--;
        }

        return value[start..end];
    }

    private static bool IsTrimmed(char c) => c <= ' ' || TrimmedPunctuation.Contains(c, StringComparison.Ordinal);
}
