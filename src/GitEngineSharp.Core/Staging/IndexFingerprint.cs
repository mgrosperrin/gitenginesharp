namespace GitEngineSharp.Staging;

/// <summary>Identifies the content of the index file, to know whether it has changed. The default value is that of a missing file.</summary>
/// <param name="Checksum">The end of the file: a hash of the content, or zeros if it was not computed.</param>
/// <param name="Length">The size of the file.</param>
/// <param name="ModificationTime">When the file was written.</param>
internal readonly record struct IndexFingerprint(ObjectId Checksum, long Length, DateTime ModificationTime)
{
    /// <summary>When the file was written, as in an entry, or zero if there is no file.</summary>
    public uint ModificationSeconds => Length == 0 ? 0 : FileStamp.Split(ModificationTime).Seconds;

    /// <summary>Whether two files have the same content.</summary>
    public bool HasSameContent(IndexFingerprint other) =>
        Checksum == other.Checksum && Length == other.Length && (!Checksum.IsNull || ModificationTime == other.ModificationTime);
}
