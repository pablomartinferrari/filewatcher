using System.Runtime.Versioning;

namespace FileWatcherService;

/// <summary>
/// Resolves the name used to tell multiple service copies apart in App Insights.
/// </summary>
public static class InstanceNameResolver
{
    public const string DefaultInstanceName = "default";

    /// <summary>
    /// Prefer an explicit config value, then the Windows service name, then "default".
    /// </summary>
    public static string Resolve(string? configured, Func<string?>? windowsServiceName = null)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim();

        var fromService = windowsServiceName?.Invoke();
        if (!string.IsNullOrWhiteSpace(fromService))
            return fromService.Trim();

        return DefaultInstanceName;
    }

    public static string? TryGetWindowsServiceName()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        return TryGetWindowsServiceNameCore();
    }

    [SupportedOSPlatform("windows")]
    private static string? TryGetWindowsServiceNameCore()
    {
        try
        {
            var pid = Environment.ProcessId;
            using var searcher = new System.Management.ManagementObjectSearcher(
                $"SELECT Name FROM Win32_Service WHERE ProcessId = {pid}");
            using var results = searcher.Get();
            foreach (var raw in results)
            {
                using var service = (System.Management.ManagementObject)raw;
                var name = service["Name"]?.ToString();
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }
        }
        catch
        {
            // Interactive run, or WMI unavailable.
        }

        return null;
    }

    public static string SanitizeFolderName(string instanceName)
    {
        if (string.IsNullOrWhiteSpace(instanceName))
            return DefaultInstanceName;

        var name = instanceName.Trim();
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? DefaultInstanceName : name;
    }
}

public sealed record FileWatcherInstance(string Name)
{
    public override string ToString() => Name;
}
