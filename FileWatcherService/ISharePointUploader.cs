namespace FileWatcherService;

/// <summary>
/// Interface for SharePoint upload functionality
/// </summary>
public interface ISharePointUploader
{
    /// <summary>
    /// Uploads a file to SharePoint
    /// </summary>
    /// <param name="localFilePath">The full path to the local file to upload</param>
    /// <returns>A task representing the upload operation</returns>
    Task UploadAsync(string localFilePath);

    /// <summary>
    /// Uploads a file to SharePoint, honoring cancellation.
    /// </summary>
    Task UploadAsync(string localFilePath, CancellationToken cancellationToken)
        => UploadAsync(localFilePath);

    /// <summary>
    /// Returns true when the corresponding file already exists in SharePoint (Graph).
    /// Default is false (always upload).
    /// </summary>
    Task<bool> RemoteFileExistsAsync(string localFilePath, CancellationToken cancellationToken = default)
        => Task.FromResult(false);
}
