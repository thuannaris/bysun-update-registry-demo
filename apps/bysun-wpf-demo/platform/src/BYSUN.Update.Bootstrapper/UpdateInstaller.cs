using BYSUN.Update.Security;

namespace BYSUN.Update.Bootstrapper;

internal sealed class UpdateInstaller(UpdateConfiguration settings, Action<string> log,
    Action<string, string>? directoryMove = null)
{
    private readonly Action<string, string> moveDirectory = directoryMove ?? Directory.Move;
    private string Staging => Path.Combine(settings.Root, ".bysun-staging");
    private string Backup => Path.Combine(settings.Root, ".bysun-previous");
    private string Current => settings.InstallDirectory;

    public async Task ApplyAsync(Guid job, Func<CancellationToken, Task> waitForHost,
        CancellationToken cancellationToken = default)
    {
        using var installLock = AcquireLock();
        string jobDirectory = settings.JobDirectory(job);
        await waitForHost(cancellationToken).ConfigureAwait(false);
        HostProcesses.RequireStopped(settings);
        RecoverDirectories();
        string manifestPath = Path.Combine(jobDirectory, UpdateConfiguration.ManifestFileName);
        string packagePath = Path.Combine(jobDirectory, UpdateConfiguration.PackageFileName);
        UpdateConfiguration.EnsureOrdinaryPath(manifestPath);
        UpdateConfiguration.EnsureOrdinaryPath(packagePath);

        await using (var manifest = File.OpenRead(manifestPath))
        {
            byte[] signed = await UpdateVerification.ReadBoundedAsync(manifest, UpdateVerification.MaxManifestBytes,
                cancellationToken).ConfigureAwait(false);
            var installed = await settings.ReadInstalledVersionAsync(cancellationToken).ConfigureAwait(false);
            var release = UpdateVerification.FindUpdate(signed, settings, installed)
                ?? throw new InvalidDataException("No signed, newer release is applicable to this installation.");
            log($"Preparing {settings.AppId} {installed} -> {release.Version}.");

            await using var package = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous);
            await UpdateVerification.VerifyPackageAsync(package, release, cancellationToken).ConfigureAwait(false);
            UpdateConfiguration.RequireDiskSpace(Staging, release.ExpandedSize);
            try
            {
                Directory.CreateDirectory(Staging);
                await ZipPackage.ExtractAsync(package, Staging, release, settings.EntryPoint, cancellationToken)
                    .ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                HostProcesses.RequireStopped(settings);

                moveDirectory(Current, Backup);
                try
                {
                    moveDirectory(Staging, Current);
                }
                catch (Exception installationError)
                {
                    try
                    {
                        moveDirectory(Backup, Current);
                        log("Previous installation restored.");
                    }
                    catch (Exception recoveryError)
                    {
                        throw new AggregateException("Rollback incomplete. Run the Bootstrapper in recover mode.",
                            installationError, recoveryError);
                    }
                    throw;
                }
            }
            finally
            {
                TryCleanup(() => DeleteTree(Staging));
            }
            log($"Installed {settings.AppId} {release.Version}.");
        }

        TryCleanup(() => DeleteTree(Backup));
        TryCleanup(() =>
        {
            File.Delete(packagePath);
            File.Delete(manifestPath);
            Directory.Delete(jobDirectory);
        });
    }

    public void Recover()
    {
        using var installLock = AcquireLock();
        HostProcesses.RequireStopped(settings);
        RecoverDirectories();
    }

    private FileStream AcquireLock()
    {
        string lockPath = Path.Combine(settings.StateDirectory, "install.lock");
        UpdateConfiguration.EnsureOrdinaryPath(lockPath);
        Directory.CreateDirectory(settings.StateDirectory);
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void RecoverDirectories()
    {
        UpdateConfiguration.EnsureOrdinaryPath(Current);
        UpdateConfiguration.EnsureOrdinaryPath(Staging);
        UpdateConfiguration.EnsureOrdinaryPath(Backup);
        if (Directory.Exists(Backup))
        {
            // The second rename is the commit point. If it did not happen, restore the old tree.
            if (!Directory.Exists(Current))
            {
                moveDirectory(Backup, Current);
                log("Recovered previous installation after an interrupted update.");
            }
            else
            {
                DeleteTree(Backup);
            }
        }

        if (!Directory.Exists(Current))
            throw new DirectoryNotFoundException("Application installation directory is missing.");
        DeleteTree(Staging);
    }

    private static void DeleteTree(string path)
    {
        UpdateConfiguration.EnsureOrdinaryPath(path);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private void TryCleanup(Action cleanup)
    {
        try { cleanup(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log($"Cleanup deferred ({exception.GetType().Name}).");
        }
    }
}
