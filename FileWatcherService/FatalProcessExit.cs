using System.Reflection;
using Microsoft.Extensions.Hosting;

namespace FileWatcherService;

/// <summary>
/// Makes a fatal host stop look like a service failure so SCM recovery can restart it.
/// </summary>
/// <remarks>
/// On .NET 10, <c>BackgroundServiceExceptionBehavior.StopHost</c> stops the host and
/// <c>IHost.Run</c> returns successfully, so the process exits 0. WindowsServiceLifetime then
/// reports SERVICE_STOPPED. SCM recovery does not run unless failure actions on non-crash
/// failures are enabled (<c>sc.exe failureflag ... 1</c>) and the service Win32 exit code
/// is nonzero. .NET 11 rethrows from Run() (nonzero process exit) but still signals a graceful
/// stop first, so the service exit code and failureflag remain required.
/// </remarks>
public sealed class FatalProcessExit
{
    public const int FailureExitCode = 1;

    public bool Requested { get; private set; }

    public void MarkFailed(IHostLifetime? lifetime = null)
    {
        Requested = true;
        Environment.ExitCode = FailureExitCode;
        TrySetServiceExitCode(lifetime);
    }

    public void ApplyProcessExitCode()
    {
        if (Requested)
            Environment.ExitCode = FailureExitCode;
    }

    internal static bool TrySetServiceExitCode(object? lifetime)
    {
        if (lifetime is null)
            return false;

        var property = lifetime.GetType().GetProperty("ExitCode", BindingFlags.Instance | BindingFlags.Public);
        if (property is null || !property.CanWrite || property.PropertyType != typeof(int))
            return false;

        property.SetValue(lifetime, FailureExitCode);
        return true;
    }
}
