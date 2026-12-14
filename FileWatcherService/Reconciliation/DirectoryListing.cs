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

    private static readonly EnumerationOptions EntryOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.None,
        ReturnSpecialDirectories = false
    };

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IEnumerable<string> EnumerateFiles(string path) =>
        Directory.EnumerateFiles(path, "*", EntryOptions);

    public IEnumerable<string> EnumerateDirectories(string path) =>
        Directory.EnumerateDirectories(path, "*", EntryOptions);

    public FileAttributes GetAttributes(string path) => File.GetAttributes(path);
}
