namespace GitEngineSharp;

/// <summary>The lines of one of the contents of a merge that are part of a conflict.</summary>
/// <param name="Start">The first line, counted from 0. If there is no line, the one before which others were removed or added.</param>
/// <param name="Count">The number of lines.</param>
/// <param name="Content">The lines, with their line feeds. The last line of a content can lack it.</param>
public readonly record struct GitMergeSection(int Start, int Count, ReadOnlyMemory<byte> Content);
