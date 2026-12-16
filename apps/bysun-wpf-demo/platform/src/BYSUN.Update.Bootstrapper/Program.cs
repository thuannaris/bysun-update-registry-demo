using System.Diagnostics;
using System.Globalization;
using BYSUN.Update.Bootstrapper;
using BYSUN.Update.Security;

if (args is ["--version"])
{
    Console.WriteLine(typeof(UpdateInstaller).Assembly.GetName().Version?.ToString(3));
    return 0;
}

if (args is ["--help"])
{
    Console.WriteLine("BYSUN.Update.Bootstrapper --version | recover | apply <job:N> <pid> <utc-start-ticks> [--restart]");
    return 0;
}

bool recover = args is ["recover"];
bool restart = args is ["apply", _, _, _, "--restart"];
string[] command = restart ? args[..^1] : args;
Guid job = default;
int pid = 0;
long ticks = 0;
if (!recover && !(command is ["apply", var jobText, var pidText, var ticksText] &&
    Guid.TryParseExact(jobText, "N", out job) && job != Guid.Empty &&
    int.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out pid) && pid > 0 &&
    long.TryParse(ticksText, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) && ticks > 0))
{
    Console.Error.WriteLine("Invalid arguments. Use --help.");
    return 2;
}

UpdateConfiguration? settings = null;
void Log(string message)
{
    string line = $"{DateTimeOffset.UtcNow:O} {message}";
    Console.Error.WriteLine(line);
    if (settings is null)
        return;
    try
    {
        string path = Path.Combine(settings.StateDirectory, "update.log");
        UpdateConfiguration.EnsureOrdinaryPath(path);
        Directory.CreateDirectory(settings.StateDirectory);
        File.AppendAllText(path, line + Environment.NewLine);
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Could not append update log ({exception.GetType().Name}).");
    }
}

try
{
    string baseDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    if (!OperatingSystem.IsWindows() ||
        !Path.GetFileName(baseDirectory).Equals("Updater", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Run the Windows Bootstrapper from its provisioned Updater directory.");
    settings = await UpdateConfiguration.LoadAsync(Path.GetDirectoryName(baseDirectory)!);
    var installer = new UpdateInstaller(settings, Log);
    if (recover)
    {
        installer.Recover();
        Log("Recovery check completed.");
    }
    else
    {
        Log($"Update requested for {settings.AppId}.");
        await installer.ApplyAsync(job, token => HostProcesses.WaitAsync(settings, pid, ticks, token));
        if (restart)
        {
            try
            {
                UpdateConfiguration.EnsureOrdinaryPath(settings.HostPath);
                var launch = new ProcessStartInfo(settings.HostPath)
                {
                    UseShellExecute = false,
                    WorkingDirectory = settings.InstallDirectory
                };
                using var host = Process.Start(launch) ?? throw new IOException("Unable to relaunch the application.");
                Log($"Restarted {settings.AppId} (PID {host.Id}).");
            }
            catch (Exception exception)
            {
                Log($"Installed successfully. Restart failed ({exception.GetType().Name}): {exception.Message}");
                return 3;
            }
        }
    }
    return 0;
}
catch (Exception exception)
{
    Log($"Update failed ({exception.GetType().Name}): {exception.Message}");
    return 1;
}
