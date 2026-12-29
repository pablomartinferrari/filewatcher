namespace FileWatcherService;

public interface IWatchPathProbe
{
    bool Exists(string path);
    void CreateDirectory(string path);
}

public sealed class FileSystemWatchPathProbe : IWatchPathProbe
{
    public bool Exists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
}
