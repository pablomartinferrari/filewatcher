using System.Text.RegularExpressions;

namespace FileWatcherService;

/// <summary>
/// Classifies Microsoft Entra / Graph authentication failures, including expired client secrets.
/// </summary>
public static class SharePointAuthError
{
    public const string ExpiredSecretCode = "AADSTS7000222";
    public const string InvalidSecretCode = "AADSTS7000215";
    public const string InvalidClient = "invalid_client";

    private static readonly Regex AadstsRegex = new(@"AADSTS\d+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryClassify(string? message, out string? errorCode, out bool isExpiredSecret)
    {
        errorCode = null;
        isExpiredSecret = false;
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var match = AadstsRegex.Match(message);
        if (match.Success)
            errorCode = match.Value.ToUpperInvariant();

        if (message.Contains(ExpiredSecretCode, StringComparison.OrdinalIgnoreCase) ||
            message.Contains("expired", StringComparison.OrdinalIgnoreCase) &&
            message.Contains("client secret", StringComparison.OrdinalIgnoreCase))
        {
            errorCode ??= ExpiredSecretCode;
            isExpiredSecret = errorCode == ExpiredSecretCode ||
                              message.Contains(ExpiredSecretCode, StringComparison.OrdinalIgnoreCase);
        }

        if (message.Contains(InvalidSecretCode, StringComparison.OrdinalIgnoreCase))
            errorCode ??= InvalidSecretCode;

        if (message.Contains(InvalidClient, StringComparison.OrdinalIgnoreCase) && errorCode is null)
            errorCode = InvalidClient;

        return errorCode is not null || isExpiredSecret ||
               message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("invalid_client", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsAuthFailure(Exception exception, out string? errorCode, out bool isExpiredSecret)
    {
        errorCode = null;
        isExpiredSecret = false;
        for (var ex = exception; ex is not null; ex = ex.InnerException)
        {
            if (TryClassify(ex.Message, out errorCode, out isExpiredSecret))
                return true;
        }

        return false;
    }
}

public sealed class SharePointAuthException : Exception
{
    public SharePointAuthException(string message, string? errorCode, bool isExpiredSecret, Exception? inner = null)
        : base(message, inner)
    {
        ErrorCode = errorCode;
        IsExpiredSecret = isExpiredSecret;
    }

    public string? ErrorCode { get; }
    public bool IsExpiredSecret { get; }
}
