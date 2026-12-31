namespace GitEngineSharp.Merging;

/// <summary>Lines that follow each other. The end is excluded.</summary>
internal readonly record struct LineRange(int Start, int End)
{
    public int Count => End - Start;
}
