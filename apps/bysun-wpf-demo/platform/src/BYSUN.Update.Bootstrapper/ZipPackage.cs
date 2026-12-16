using System.IO.Compression;
using BYSUN.Update.Models;
using BYSUN.Update.Security;

namespace BYSUN.Update.Bootstrapper;

internal static class ZipPackage
{
    public static async Task ExtractAsync(Stream package, string stage, UpdateRelease release, string entryPoint,
        CancellationToken cancellationToken)
    {
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count is < 1 or > 20000)
            throw new InvalidDataException("ZIP entry count is invalid.");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        byte[] buffer = new byte[65536];
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = entry.FullName;
            bool directory = name.EndsWith('/');
            string relative = directory ? name[..^1] : name;
            string[] components = relative.Split('/');
            uint attributes = (uint)entry.ExternalAttributes;
            uint unixType = (attributes >> 16) & 0xF000;
            if (relative.Length > 1024 || components.Length > 32 ||
                components.Any(part => !UpdateConfiguration.IsSafeWindowsName(part)) ||
                components[0].Equals(UpdateConfiguration.VersionFileName, StringComparison.OrdinalIgnoreCase) ||
                !paths.Add(relative) || (attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
                (unixType != 0 && unixType != (directory ? 0x4000u : 0x8000u)))
                throw new InvalidDataException("ZIP contains an unsafe or duplicate path.");

            string target = Path.Combine(stage, Path.Combine(components));
            if (directory)
            {
                if (entry.Length != 0)
                    throw new InvalidDataException("ZIP directory has an unexpected data payload.");
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.Length > release.ExpandedSize - expanded)
                throw new InvalidDataException("ZIP exceeds its signed expanded size.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var source = entry.Open();
            await using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous);
            long written = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (count > entry.Length - written)
                    throw new InvalidDataException("ZIP entry exceeds its declared size.");
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                written += count;
            }
            if (written != entry.Length)
                throw new InvalidDataException("ZIP entry is incomplete.");
            expanded += written;
        }

        if (expanded != release.ExpandedSize || !File.Exists(Path.Combine(stage, entryPoint)))
            throw new InvalidDataException("ZIP size or application entry point is invalid.");
        await File.WriteAllTextAsync(Path.Combine(stage, UpdateConfiguration.VersionFileName),
            release.Version.ToString(), cancellationToken).ConfigureAwait(false);
    }
}
