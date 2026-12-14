namespace FileWatcherService;

/// <summary>
/// Directory enumeration used by the reconcile walker. Tests can inject a fake that throws
/// <see cref="UnauthorizedAccessException"/> without depending on Windows ACLs.
/// </summary>
public interface IDirectoryListing
{
    bool DirectoryExists(string path);
    IEnumerable<string> EnumerateFiles(string path);
    IEnumerable<string> EnumerateDirectories(string path);
    FileAttributes GetAttributes(string path);
}

public sealed class FileSystemDirectoryListing : IDirectoryListing
{
    public static readonly FileSystemDirectoryListing Instance = new();

    public bool DirectoryExists(string path) => Directory.Exists(path);

    // Classic overloads (not EnumerationOptions): include hidden/system and DFS/reparse
    // children. EnumerationOptions defaults skip ReparsePoint, which hid person folders
    // on \\etlrom-dc1\lab\Scans while FileSystemWatcher still saw live files there.
    public IEnumerable<string> EnumerateFiles(string path) =>
        Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly);

    public IEnumerable<string> EnumerateDirectories(string path) =>
        Directory.EnumerateDirectories(path, "*", SearchOption.TopDirectoryOnly);

    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);
}
