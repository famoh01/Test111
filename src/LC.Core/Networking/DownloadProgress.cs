namespace LC.Core.Networking;

public sealed record DownloadProgress(
    string Url,
    long BytesReceived,
    long? TotalBytes,
    double BytesPerSecond,
    TimeSpan Elapsed,
    string CurrentItem,
    int ItemsCompleted,
    int ItemsTotal)
{
    public double Percent => TotalBytes is > 0 ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0, 100) : 0;

    public TimeSpan? Eta => BytesPerSecond > 1024 && TotalBytes is > 0
        ? TimeSpan.FromSeconds(Math.Max(0, (TotalBytes.Value - BytesReceived) / BytesPerSecond))
        : null;
}

public sealed record VerifyingProgress(string CurrentItem, int FilesCompleted, int FilesTotal, long BytesCompleted, long BytesTotal, bool IsRepair)
{
    public double Percent => BytesTotal > 0 ? Math.Clamp(BytesCompleted * 100.0 / BytesTotal, 0, 100) : 100;
}
