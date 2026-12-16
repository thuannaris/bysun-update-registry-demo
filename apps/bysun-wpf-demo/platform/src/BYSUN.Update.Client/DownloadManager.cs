using System.Net;
using BYSUN.Update.Models;
using BYSUN.Update.Security;

namespace BYSUN.Update.Client;

internal sealed class DownloadManager(HttpClient http)
{
    private const int Attempts = 3;
    private sealed class RetryableDownloadException(string message, Exception? inner = null) : IOException(message, inner);

    public async Task<byte[]> GetManifestAsync(Uri url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var response = await GetAsync(url, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        return await UpdateVerification.ReadBoundedAsync(stream, UpdateVerification.MaxManifestBytes,
            timeout.Token).ConfigureAwait(false);
    }

    public async Task DownloadAsync(UpdateRelease release, string destination, IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            UpdateConfiguration.RequireDiskSpace(destination, release.PackageSize);
            string partial = destination + ".partial";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            try
            {
                await DownloadAttemptAsync(release, partial, progress, attempt, timeout.Token).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(partial, destination);
                return;
            }
            catch (Exception exception) when (attempt < Attempts && !cancellationToken.IsCancellationRequested &&
                (exception is RetryableDownloadException ||
                 exception is OperationCanceledException && timeout.IsCancellationRequested ||
                 exception is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or
                     HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded }))
            {
                // A retry starts with an empty file and a fresh response.
            }
            finally
            {
                File.Delete(partial);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DownloadAttemptAsync(UpdateRelease release, string partial, IProgress<DownloadProgress>? progress,
        int attempt, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(release.PackageUrl, cancellationToken, allowGitHubAsset: true)
            .ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
            (int)response.StatusCode is >= 500 and <= 599)
            throw new RetryableDownloadException($"Temporary HTTP failure ({(int)response.StatusCode}).");
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long length && length != release.PackageSize)
            throw new InvalidDataException("Unexpected package response.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var file = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            65536, FileOptions.Asynchronous);
        byte[] buffer = new byte[65536];
        long received = 0;
        progress?.Report(new(0, release.PackageSize, attempt));
        while (true)
        {
            int count;
            try
            {
                count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw new RetryableDownloadException("Connection lost while receiving the package.", exception);
            }

            if (count == 0)
                break;
            if (count > release.PackageSize - received)
                throw new InvalidDataException("Package exceeds its signed size.");
            await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            received += count;
            progress?.Report(new(received, release.PackageSize, attempt));
        }

        if (received != release.PackageSize)
            throw new RetryableDownloadException("Connection ended before the complete package arrived.");
        await file.FlushAsync(cancellationToken).ConfigureAwait(false);
        await UpdateVerification.VerifyPackageAsync(file, release, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken cancellationToken,
        bool allowGitHubAsset = false)
    {
        if (url.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("HTTPS is required.");
        var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri != url)
        {
            response.Dispose();
            throw new InvalidDataException("HTTP redirects are disabled.");
        }
        if ((int)response.StatusCode is < 300 or >= 400)
            return response;

        Uri? target = response.Headers.Location;
        bool isAssetRedirect = allowGitHubAsset && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
            IsGitHubRelease(url) && IsGitHubAsset(target);
        response.Dispose();
        if (!isAssetRedirect)
            throw new InvalidDataException("HTTP redirect is not an approved GitHub Release asset redirect.");

        response = await http.GetAsync(target!, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (response.RequestMessage?.RequestUri != target || (int)response.StatusCode is >= 300 and < 400)
        {
            response.Dispose();
            throw new InvalidDataException("Multiple HTTP redirects are disabled.");
        }
        return response;
    }

    private static bool IsGitHubRelease(Uri url) =>
        url.Host == "github.com" && url.IsDefaultPort && url.UserInfo.Length == 0 &&
        url.Query.Length == 0 && url.Fragment.Length == 0 &&
        url.AbsolutePath.Split('/') is ["", { Length: > 0 }, { Length: > 0 }, "releases", "download",
            { Length: > 0 }, { Length: > 0 }];

    private static bool IsGitHubAsset(Uri? target) =>
        target is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } &&
        target.UserInfo.Length == 0 && target.Fragment.Length == 0 &&
        target.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";
}
