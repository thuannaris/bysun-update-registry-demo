using System.Diagnostics;
using System.Globalization;
using BYSUN.Update.Models;
using BYSUN.Update.Security;

namespace BYSUN.Update.Client;

/// <summary>Coordinates updates for one installer-provisioned application directory.</summary>
public sealed class UpdateClient : IDisposable
{
    private readonly string root;
    private readonly HttpClient http;
    private readonly DownloadManager downloads;
    private readonly SemaphoreSlim gate = new(1, 1);
    private UpdateConfiguration? configuration;
    private UpdateRelease? release;
    private byte[]? signedManifest;
    private Guid? downloadedJob;
    private bool handedOff;
    private UpdateStatus status = new(UpdatePhase.Uninitialized);

    public UpdateClient(string applicationRoot) : this(applicationRoot,
        new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(20) }) { }

    internal UpdateClient(string applicationRoot, HttpMessageHandler transport)
    {
        root = applicationRoot;
        http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        downloads = new DownloadManager(http);
    }

    public UpdateStatus GetUpdateStatus() => Volatile.Read(ref status);

    public Task InitializeAsync(CancellationToken cancellationToken = default) => RunAsync(async () =>
    {
        ClearOffer();
        configuration = null;
        var settings = await UpdateConfiguration.LoadAsync(root, cancellationToken).ConfigureAwait(false);
        await settings.ReadInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
        configuration = settings;
        SetStatus(UpdatePhase.Ready);
    }, cancellationToken);

    public async Task<UpdateRelease?> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        UpdateRelease? result = null;
        await RunAsync(async () =>
        {
            var settings = Initialized();
            ClearOffer();
            SetStatus(UpdatePhase.Checking);
            var installed = await settings.ReadInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
            var manifest = await downloads.GetManifestAsync(settings.ManifestUrl, cancellationToken).ConfigureAwait(false);
            result = UpdateVerification.FindUpdate(manifest, settings, installed);
            signedManifest = result is null ? null : manifest;
            release = result;
            SetStatus(result is null ? UpdatePhase.Current : UpdatePhase.Available);
        }, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public Task DownloadUpdateAsync(IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default) => RunAsync(async () =>
    {
        var settings = Initialized();
        if (downloadedJob is not null)
        {
            SetStatus(UpdatePhase.Downloaded);
            return;
        }

        byte[] manifest = signedManifest ?? throw new InvalidOperationException("Check for an available update first.");
        var installed = await settings.ReadInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
        var candidate = UpdateVerification.FindUpdate(manifest, settings, installed)
            ?? throw new InvalidOperationException("The selected update is no longer applicable.");
        SetStatus(UpdatePhase.Downloading);
        Guid job = Guid.NewGuid();
        string directory = settings.JobDirectory(job);
        UpdateConfiguration.EnsureOrdinaryPath(directory);
        Directory.CreateDirectory(directory);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(directory, UpdateConfiguration.ManifestFileName), manifest,
                cancellationToken).ConfigureAwait(false);
            await downloads.DownloadAsync(candidate, Path.Combine(directory, UpdateConfiguration.PackageFileName),
                progress, cancellationToken).ConfigureAwait(false);
            downloadedJob = job;
            SetStatus(UpdatePhase.Downloaded);
        }
        finally
        {
            if (downloadedJob != job)
                DeleteJob(directory);
        }
    }, cancellationToken);

    /// <summary>Starts the Bootstrapper. The host must exit normally after this succeeds.</summary>
    public Task StartUpdateAsync(CancellationToken cancellationToken = default) =>
        StartUpdateAsync(restartAfterUpdate: false, cancellationToken);

    /// <summary>Hands over the update and optionally asks the Bootstrapper to relaunch the installed host.</summary>
    public Task StartUpdateAsync(bool restartAfterUpdate, CancellationToken cancellationToken = default) => RunAsync(() =>
    {
        var settings = Initialized();
        Guid job = downloadedJob ?? throw new InvalidOperationException("Download the verified update first.");
        if (!OperatingSystem.IsWindows() ||
            !string.Equals(Environment.ProcessPath, settings.HostPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run from the configured Windows application entry point.");

        UpdateConfiguration.EnsureOrdinaryPath(settings.BootstrapperPath);
        cancellationToken.ThrowIfCancellationRequested();
        using var current = Process.GetCurrentProcess();
        var start = new ProcessStartInfo(settings.BootstrapperPath)
        {
            WorkingDirectory = settings.UpdaterDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("apply");
        start.ArgumentList.Add(job.ToString("N"));
        start.ArgumentList.Add(current.Id.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
        if (restartAfterUpdate)
            start.ArgumentList.Add("--restart");
        using var process = Process.Start(start) ?? throw new IOException("Could not launch the Bootstrapper.");
        handedOff = true;
        downloadedJob = null;
        SetStatus(UpdatePhase.HandedOff);
        return Task.CompletedTask;
    }, cancellationToken);

    private async Task RunAsync(Func<Task> operation, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (handedOff)
                throw new InvalidOperationException("The update has been handed over to the Bootstrapper.");
            await operation().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetStatus(UpdatePhase.Canceled);
            throw;
        }
        catch (Exception exception)
        {
            if (!handedOff)
                SetStatus(UpdatePhase.Failed, exception.Message);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private UpdateConfiguration Initialized() =>
        configuration ?? throw new InvalidOperationException("Call InitializeAsync first.");

    private void SetStatus(UpdatePhase phase, string? message = null) =>
        Volatile.Write(ref status, new(phase, release, message));

    private void ClearOffer()
    {
        if (downloadedJob is Guid job)
            DeleteJob(Initialized().JobDirectory(job));
        downloadedJob = null;
        signedManifest = null;
        release = null;
    }

    private static void DeleteJob(string directory)
    {
        try
        {
            UpdateConfiguration.EnsureOrdinaryPath(directory);
            File.Delete(Path.Combine(directory, UpdateConfiguration.ManifestFileName));
            File.Delete(Path.Combine(directory, UpdateConfiguration.PackageFileName));
            Directory.Delete(directory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        ClearOffer();
        http.Dispose();
        gate.Dispose();
    }
}
