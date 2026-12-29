using System.ComponentModel;
using System.Net.Sockets;

namespace FileWatcherService;

/// <summary>
/// Distinguishes share/network failures from access-denied folders that are intentionally locked.
/// </summary>
public static class NetworkPathError
{
    public const int ErrorFileNotFound = 2;
    public const int ErrorPathNotFound = 3;
    public const int ErrorAccessDenied = 5;
    public const int ErrorRemNotList = 51;
    public const int ErrorBadNetPath = 53;
    public const int ErrorNetworkBusy = 54;
    public const int ErrorDevNotExist = 55;
    public const int ErrorUnexpNetErr = 59;
    public const int ErrorNetNameDeleted = 64;
    public const int ErrorBadNetName = 67;
    public const int ErrorReqNotAccep = 71;
    public const int ErrorSemTimeout = 121;
    public const int ErrorBadDevice = 1200;
    public const int ErrorConnectionUnavailable = 1201;
    public const int ErrorNoNetOrBadPath = 1203;
    public const int ErrorNoNetwork = 1222;
    public const int ErrorNetworkUnreachable = 1231;
    public const int ErrorHostUnreachable = 1232;
    public const int ErrorRetry = 1237;
    public const int ErrorCannotAccessFile = 1920;
    public const int WsaTimedOut = 10060;
    public const int WsaHostUnreachable = 10065;

    private static readonly HashSet<int> ShareFailureCodes =
    [
        ErrorRemNotList,
        ErrorBadNetPath,
        ErrorNetworkBusy,
        ErrorDevNotExist,
        ErrorUnexpNetErr,
        ErrorNetNameDeleted,
        ErrorBadNetName,
        ErrorReqNotAccep,
        ErrorSemTimeout,
        ErrorBadDevice,
        ErrorConnectionUnavailable,
        ErrorNoNetOrBadPath,
        ErrorNoNetwork,
        ErrorNetworkUnreachable,
        ErrorHostUnreachable,
        ErrorRetry,
        ErrorCannotAccessFile,
        WsaTimedOut,
        WsaHostUnreachable
    ];

    public static bool IsAccessDenied(Exception? exception)
    {
        foreach (var ex in Flatten(exception))
        {
            if (ex is UnauthorizedAccessException)
                return true;
            if (GetWin32Code(ex) == ErrorAccessDenied)
                return true;
        }

        return false;
    }

    public static bool IsShareUnreachable(Exception? exception)
    {
        foreach (var ex in Flatten(exception))
        {
            if (ex is UnauthorizedAccessException)
                continue;
            if (GetWin32Code(ex) == ErrorAccessDenied)
                continue;

            if (ex is SocketException)
                return true;

            var code = GetWin32Code(ex);
            if (code is int win32 && ShareFailureCodes.Contains(win32))
                return true;

            if (MessageLooksLikeShareFailure(ex.Message))
                return true;
        }

        return false;
    }

    public static int? GetWin32Code(Exception exception)
    {
        if (exception is Win32Exception win32)
            return win32.NativeErrorCode;

        if (exception is SocketException socket)
            return socket.ErrorCode;

        var hresult = (uint)exception.HResult;
        if ((hresult & 0xFFFF0000) == 0x80070000)
            return (int)(hresult & 0xFFFF);

        return null;
    }

    public static IOException NetworkPathNotFound(string? message = null) =>
        WithWin32(message ?? "The network path was not found.", ErrorBadNetPath);

    public static IOException NetworkNameDeleted(string? message = null) =>
        WithWin32(message ?? "The specified network name is no longer available.", ErrorNetNameDeleted);

    public static IOException WithWin32(string message, int win32)
    {
        var ex = new IOException(message);
        ex.HResult = unchecked((int)(0x80070000 | (win32 & 0xFFFF)));
        return ex;
    }

    private static bool MessageLooksLikeShareFailure(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        return message.Contains("network path was not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("network path is not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("network name is no longer available", StringComparison.OrdinalIgnoreCase)
            || message.Contains("network name was not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("network name cannot be found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no network provider accepted", StringComparison.OrdinalIgnoreCase)
            || message.Contains("the network is not present", StringComparison.OrdinalIgnoreCase)
            || message.Contains("the specified network name", StringComparison.OrdinalIgnoreCase)
            || message.Contains("the specified server cannot perform", StringComparison.OrdinalIgnoreCase)
            || message.Contains("the remote computer refused", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<Exception> Flatten(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.Flatten().InnerExceptions)
                {
                    foreach (var nested in Flatten(inner))
                        yield return nested;
                }

                yield break;
            }

            yield return current;
        }
    }
}
