namespace HomeSpeaker.Server2;

/// <summary>What a rescan compares to decide whether a file's tags need reading again.</summary>
public readonly record struct FileStamp(long Size, DateTime LastWriteUtc);
