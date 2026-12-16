using System.Diagnostics;

namespace BYSUN.Update.Bootstrapper;

internal static class HostProcesses
{
    public static async Task WaitAsync(Security.UpdateConfiguration settings, int pid, long startTicks,
        CancellationToken cancellationToken)
    {
        Process host;
        try { host = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }

        using (host)
        {
            try
            {
                // A recycled PID belongs to a different process, so the original host already exited.
                if (host.StartTime.ToUniversalTime().Ticks != startTicks)
                    return;
                if (!string.Equals(host.MainModule?.FileName, settings.HostPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Host process path differs from trusted configuration.");
            }
            catch (Exception exception) when ((exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                && host.HasExited)
            {
                return;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            await host.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
    }

    public static void RequireStopped(Security.UpdateConfiguration settings)
    {
        if (!Directory.Exists(settings.InstallDirectory))
            return;

        // Look for the host and helper executables shipped within the installation.
        var names = Directory.EnumerateFiles(settings.InstallDirectory, "*.exe", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Select(path => Path.GetFileNameWithoutExtension(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        string prefix = settings.InstallDirectory + Path.DirectorySeparatorChar;
        foreach (string name in names)
        {
            Process[] processes = Process.GetProcessesByName(name);
            try
            {
                foreach (Process process in processes)
                {
                    try
                    {
                        if (process.MainModule?.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
                            throw new IOException("An executable from the installation is still running.");
                    }
                    catch (Exception exception) when ((exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                        && process.HasExited) { }
                }
            }
            finally
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }
    }
}
