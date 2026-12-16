using BYSUN.Update.Models;

namespace BYSUN.Update.Security;

/// <summary>Trusted installer-owned settings and per-application directory layout.</summary>
public sealed class UpdateConfiguration
{
    public const string ConfigFileName = "update-config.json";
    public const string BootstrapperFileName = "BYSUN.Update.Bootstrapper.exe";
    public const string VersionFileName = ".bysun-version";
    public const string ManifestFileName = "manifest.json";
    public const string PackageFileName = "package.zip";

    private sealed record Settings(string AppId, string Channel, string ManifestUrl, string PublicKeyPem,
        string EntryPoint);

    private UpdateConfiguration(string root, Settings settings)
    {
        Root = root;
        AppId = settings.AppId;
        Channel = UpdateVerification.ReadChannel(settings.Channel);
        ManifestUrl = UpdateVerification.RequireHttps(settings.ManifestUrl);
        PublicKeyPem = settings.PublicKeyPem;
        EntryPoint = settings.EntryPoint;
    }

    public string Root { get; }
    public string AppId { get; }
    public UpdateChannel Channel { get; }
    public Uri ManifestUrl { get; }
    public string PublicKeyPem { get; }
    public string EntryPoint { get; }
    public string UpdaterDirectory => Path.Combine(Root, "Updater");
    public string InstallDirectory => Path.Combine(Root, "Current");
    public string StateDirectory => Path.Combine(Root, ".bysun");
    public string BootstrapperPath => Path.Combine(UpdaterDirectory, BootstrapperFileName);
    public string HostPath => Path.Combine(InstallDirectory, EntryPoint);

    public static async Task<UpdateConfiguration> LoadAsync(string applicationRoot,
        CancellationToken cancellationToken = default)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationRoot));
        if (!Path.IsPathFullyQualified(applicationRoot) || Path.GetDirectoryName(root) is null ||
            (OperatingSystem.IsWindows() && (root.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(root)!).DriveType != DriveType.Fixed)))
            throw new ArgumentException("A dedicated, absolute local application directory is required.", nameof(applicationRoot));

        string configFile = Path.Combine(root, "Updater", ConfigFileName);
        EnsureOrdinaryPath(configFile);
        await using var stream = File.OpenRead(configFile);
        byte[] json = await UpdateVerification.ReadBoundedAsync(stream, UpdateVerification.MaxConfigBytes,
            cancellationToken).ConfigureAwait(false);
        var settings = UpdateVerification.ReadJson<Settings>(json);
        UpdateVerification.ValidateAppId(settings.AppId);
        if (!IsSafeWindowsName(settings.EntryPoint) ||
            !settings.EntryPoint.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("EntryPoint must be a single safe executable filename.");
        using var key = UpdateVerification.OpenPublicKey(settings.PublicKeyPem);
        return new UpdateConfiguration(root, settings);
    }

    public async Task<SemanticVersion> ReadInstalledVersionAsync(CancellationToken cancellationToken = default)
    {
        string path = Path.Combine(InstallDirectory, VersionFileName);
        EnsureOrdinaryPath(path);
        await using var stream = File.OpenRead(path);
        byte[] version = await UpdateVerification.ReadBoundedAsync(stream, 1024, cancellationToken).ConfigureAwait(false);
        return SemanticVersion.Parse(new System.Text.UTF8Encoding(false, true).GetString(version).Trim());
    }

    public string JobDirectory(Guid job) => Path.Combine(StateDirectory, "jobs", job.ToString("N"));

    public static bool IsSafeWindowsName(string name)
    {
        if (name.Length is < 1 or > 255 || name[^1] is ' ' or '.' ||
            name.Any(c => c < 32 || "<>:\"/\\|?*".Contains(c)))
            return false;
        string stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]));
    }

    public static void EnsureOrdinaryPath(string fullPath)
    {
        for (string? path = fullPath; path is not null; path = Path.GetDirectoryName(path))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Reparse points are forbidden in update paths.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    public static void RequireDiskSpace(string path, long bytes)
    {
        if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace < bytes)
            throw new IOException("Insufficient free disk space for the update.");
    }
}
