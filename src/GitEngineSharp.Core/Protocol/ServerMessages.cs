using System.Buffers;
using System.Text;

namespace GitEngineSharp.Protocol;

/// <summary>What the server says for humans, such as the reason of a refusal. Bounded and safe to show.</summary>
internal sealed class ServerMessages
{
    /// <summary>Enough for any reasonable explanation. The rest is dropped, with a visible mark.</summary>
    public const int MaxLength = 64 * 1024;

    private readonly ArrayBufferWriter<byte> _bytes = new();
    private bool _isTruncated;

    public void Append(ReadOnlySpan<byte> text)
    {
        var kept = Math.Min(text.Length, MaxLength - _bytes.WrittenCount);
        _bytes.Write(text[..kept]);
        _isTruncated |= kept < text.Length;
    }

    /// <summary>Returns the lines received. In each one, only what a terminal would still show after "\r" is kept.</summary>
    public IReadOnlyList<string> GetLines()
    {
        var lines = Encoding.UTF8.GetString(_bytes.WrittenSpan).Split('\n')
            .Select(line => line.TrimEnd('\r', ' '))
            .Select(line => UntrustedText.Neutralize(line[(line.LastIndexOf('\r') + 1)..]))
            .Where(line => line.Length > 0)
            .ToList();
        if (_isTruncated)
        {
            lines.Add("[truncated]");
        }

        return lines;
    }
}
