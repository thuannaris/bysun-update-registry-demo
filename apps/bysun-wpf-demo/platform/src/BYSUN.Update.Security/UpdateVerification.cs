using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BYSUN.Update.Models;

namespace BYSUN.Update.Security;

public static class UpdateVerification
{
    public const int MaxManifestBytes = 1024 * 1024;
    public const int MaxConfigBytes = 64 * 1024;
    internal static readonly JsonSerializerOptions StrictJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        MaxDepth = 16
    };

    private sealed record Envelope(string Payload, string Signature);
    private sealed record Manifest(int SchemaVersion, DateTimeOffset ExpiresUtc, Entry[] Releases);
    private sealed record Entry(string AppId, string Version, string Channel, string ReleaseNotes,
        string PackageUrl, string Sha256, long PackageSize, long ExpandedSize);

    public static UpdateRelease? FindUpdate(ReadOnlySpan<byte> envelopeJson, UpdateConfiguration configuration,
        SemanticVersion installedVersion)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(installedVersion);
        if (envelopeJson.Length > MaxManifestBytes)
            throw new InvalidDataException("Manifest exceeds maximum size.");

        var envelope = ReadJson<Envelope>(envelopeJson);
        byte[] payload = Convert.FromBase64String(envelope.Payload);
        byte[] signature = Convert.FromBase64String(envelope.Signature);
        using var key = OpenPublicKey(configuration.PublicKeyPem);
        if (signature.Length != 64 ||
            !key.VerifyData(payload, signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException("Manifest signature is invalid.");

        var manifest = ReadJson<Manifest>(payload);
        if (manifest.SchemaVersion != 1 || manifest.ExpiresUtc.Offset != TimeSpan.Zero ||
            manifest.ExpiresUtc <= DateTimeOffset.UtcNow || manifest.Releases.Length > 2048)
            throw new InvalidDataException("Unsupported, expired or oversized manifest.");

        var versions = new Dictionary<(string, UpdateChannel), SortedSet<SemanticVersion>>();
        UpdateRelease? latest = null;
        foreach (Entry entry in manifest.Releases)
        {
            if (entry is null)
                throw new InvalidDataException("Null release.");
            ValidateAppId(entry.AppId);
            if (entry.Version.Length > 256 || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit) ||
                entry.PackageSize <= 0 || entry.ExpandedSize <= 0 || entry.ReleaseNotes.Length > 32768)
                throw new InvalidDataException("Invalid release metadata.");

            var version = SemanticVersion.Parse(entry.Version);
            var channel = ReadChannel(entry.Channel);
            if (version.IsPrerelease != (channel == UpdateChannel.Beta))
                throw new InvalidDataException("Release version and channel disagree.");

            var url = RequireHttps(entry.PackageUrl);
            var series = (entry.AppId, channel);
            if (!versions.TryGetValue(series, out var knownVersions))
                versions.Add(series, knownVersions = new SortedSet<SemanticVersion>());
            if (!knownVersions.Add(version))
                throw new InvalidDataException("Duplicate release precedence.");

            // Beta subscribers can also receive a newer Stable release.
            if (entry.AppId == configuration.AppId &&
                (channel == UpdateChannel.Stable || configuration.Channel == UpdateChannel.Beta) &&
                version.CompareTo(installedVersion) > 0 &&
                (latest is null || version.CompareTo(latest.Version) > 0))
            {
                latest = new(entry.AppId, version, channel, entry.ReleaseNotes, url, entry.Sha256,
                    entry.PackageSize, entry.ExpandedSize);
            }
        }
        return latest;
    }

    public static async Task VerifyPackageAsync(Stream package, UpdateRelease release,
        CancellationToken cancellationToken = default)
    {
        if (!package.CanSeek || package.Length != release.PackageSize)
            throw new InvalidDataException("Package size differs from the signed manifest.");
        package.Position = 0;
        byte[] actual = await SHA256.HashDataAsync(package, cancellationToken).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(release.Sha256)))
            throw new CryptographicException("Package SHA-256 differs from the signed manifest.");
        package.Position = 0;
    }

    public static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (content.Length + count > limit)
                throw new InvalidDataException("Input exceeds maximum size.");
            content.Write(buffer, 0, count);
        }
        return content.ToArray();
    }

    internal static T ReadJson<T>(ReadOnlySpan<byte> bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, StrictJson) ?? throw new InvalidDataException("Empty JSON object.");

    internal static UpdateChannel ReadChannel(string text) => text switch
    {
        "stable" => UpdateChannel.Stable,
        "beta" => UpdateChannel.Beta,
        _ => throw new InvalidDataException("Unknown update channel.")
    };

    internal static void ValidateAppId(string appId)
    {
        if (appId.Length is < 1 or > 64 || !char.IsAsciiLetterOrDigit(appId[0]) ||
            !appId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            throw new InvalidDataException("Invalid AppId.");
    }

    internal static Uri RequireHttps(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.Host.Length == 0 || url.UserInfo.Length != 0 || url.Fragment.Length != 0 ||
            text.Contains('\\') || text.Any(char.IsControl))
            throw new InvalidDataException("An absolute HTTPS URL without credentials or fragments is required.");
        return url;
    }

    internal static ECDsa OpenPublicKey(string pem)
    {
        ReadOnlySpan<char> value = pem.AsSpan().Trim();
        if (!PemEncoding.TryFind(value, out var fields) || !value[fields.Label].SequenceEqual("PUBLIC KEY") ||
            value[fields.Location].Length != value.Length)
            throw new CryptographicException("Expected one SPKI PEM public key.");

        var key = ECDsa.Create();
        try
        {
            byte[] der = Convert.FromBase64String(value[fields.Base64Data].ToString());
            key.ImportSubjectPublicKeyInfo(der, out int consumed);
            if (consumed != der.Length || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new CryptographicException("A named ECDSA P-256 public key is required.");
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }
}
