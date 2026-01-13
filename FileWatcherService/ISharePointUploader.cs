using System.Threading.Tasks;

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
}
