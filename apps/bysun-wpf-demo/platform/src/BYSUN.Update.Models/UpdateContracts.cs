namespace BYSUN.Update.Models;

public enum UpdateChannel { Stable, Beta }

public enum UpdatePhase
{
    Uninitialized, Ready, Checking, Current, Available, Downloading, Downloaded, HandedOff, Canceled, Failed
}

public sealed record UpdateRelease(
    string AppId, SemanticVersion Version, UpdateChannel Channel, string ReleaseNotes,
    Uri PackageUrl, string Sha256, long PackageSize, long ExpandedSize);

public sealed record DownloadProgress(long BytesReceived, long TotalBytes, int Attempt)
{
    public double Percent => 100.0 * BytesReceived / TotalBytes;
}

public sealed record UpdateStatus(UpdatePhase Phase, UpdateRelease? Release = null, string? Message = null);
