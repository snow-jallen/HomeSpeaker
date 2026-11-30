namespace HomeSpeaker.Server2.Services.YouTube;

/// <summary>
/// What <see cref="YouTubeDownloadQueue.TryEnqueue"/> did: <see cref="Added"/> videos queued, <see cref="Invalid"/>
/// refused for not having a YouTube video id, <see cref="OverCapacity"/> refused because
/// <see cref="YouTubeDownloadQueue.MaxPending"/> are already waiting. <see cref="Error"/> explains a refusal.
/// </summary>
public sealed record YouTubeEnqueueResult(int Added, int Invalid, int OverCapacity)
{
    /// <summary>True when anything was refused; an endpoint should answer 400 (invalid) or 429/503 (queue full).</summary>
    public bool Rejected => Invalid > 0 || OverCapacity > 0;

    public string? Error =>
        Invalid > 0 ? $"{Invalid} of these aren't YouTube video ids."
        : OverCapacity > 0 ? $"The download queue is full ({YouTubeDownloadQueue.MaxPending} waiting); {OverCapacity} not queued. Try again when some have finished."
        : null;
}
