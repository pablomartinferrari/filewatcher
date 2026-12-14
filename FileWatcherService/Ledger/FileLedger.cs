using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace FileWatcherService;

/// <summary>
/// Durable on-disk ledger of files seen, uploaded, and failed. Survives service restarts.
/// </summary>
public sealed class FileLedger : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string _path;
    private readonly ILogger<FileLedger> _logger;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, FileLedgerEntry> _entries =
        new(StringComparer.OrdinalIgnoreCase);
    private int _bulkDepth;
    private bool _dirty;

    public FileLedger(string path, ILogger<FileLedger> logger)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _logger = logger;
    }

    public string Path => _path;
    public DateTimeOffset? LastSuccessfulUploadUtc { get; private set; }
    public string? LastSuccessfulFile { get; private set; }

    public void Load()
    {
        lock (_sync)
        {
            _entries.Clear();
            LastSuccessfulUploadUtc = null;
            LastSuccessfulFile = null;

            var loaded = TryRead(_path) ?? TryRead(_path + ".bak");
            if (loaded is null)
            {
                _logger.LogInformation("No existing file ledger at {LedgerPath}; starting empty.", _path);
                return;
            }

            LastSuccessfulUploadUtc = loaded.LastSuccessfulUploadUtc;
            LastSuccessfulFile = loaded.LastSuccessfulFile;
            if (loaded.Entries is not null)
            {
                foreach (var kvp in loaded.Entries)
                {
                    var entry = kvp.Value;
                    var key = string.IsNullOrEmpty(entry.FilePath) ? kvp.Key : entry.FilePath;
                    entry.FilePath = key;
                    _entries[key] = entry;
                }
            }

            _logger.LogInformation(
                "Loaded file ledger from {LedgerPath} with {Count} entries. Last success: {LastSuccess} ({LastFile})",
                _path, _entries.Count, LastSuccessfulUploadUtc, LastSuccessfulFile);
        }
    }

    public FileLedgerEntry? Get(string filePath)
    {
        _entries.TryGetValue(filePath, out var entry);
        return entry;
    }

    public IReadOnlyCollection<FileLedgerEntry> GetAll() => _entries.Values.ToArray();

    public FileLedgerEntry MarkSeen(string filePath, long fileSize, DateTimeOffset lastWriteUtc, string? sharePointPath = null)
    {
        var entry = _entries.AddOrUpdate(
            filePath,
            _ => new FileLedgerEntry
            {
                FilePath = filePath,
                Status = FileLedgerStatus.Pending,
                FirstSeenUtc = DateTimeOffset.UtcNow,
                LastAttemptUtc = DateTimeOffset.MinValue,
                FileSize = fileSize,
                LastWriteUtc = lastWriteUtc,
                SharePointPath = sharePointPath
            },
            (_, existing) =>
            {
                if (existing.FileSize != fileSize || !SameWriteTime(existing.LastWriteUtc, lastWriteUtc))
                {
                    if (existing.Status == FileLedgerStatus.Uploaded ||
                        existing.Status == FileLedgerStatus.SkippedRemoteExists)
                    {
                        existing.Status = FileLedgerStatus.Pending;
                        existing.AttemptCount = 0;
                        existing.LastError = null;
                        existing.LastErrorCode = null;
                        existing.UploadedUtc = null;
                    }
                }

                existing.FileSize = fileSize;
                existing.LastWriteUtc = lastWriteUtc;
                if (!string.IsNullOrEmpty(sharePointPath))
                    existing.SharePointPath = sharePointPath;
                return existing;
            });

        MarkDirtyAndMaybeFlush();
        return entry;
    }

    public FileLedgerEntry MarkInProgress(string filePath)
    {
        var entry = GetOrCreate(filePath);
        entry.Status = FileLedgerStatus.InProgress;
        entry.LastAttemptUtc = DateTimeOffset.UtcNow;
        entry.AttemptCount++;
        MarkDirtyAndMaybeFlush();
        return entry;
    }

    public FileLedgerEntry MarkUploaded(string filePath, long fileSize, DateTimeOffset lastWriteUtc, string? sharePointPath = null)
    {
        var now = DateTimeOffset.UtcNow;
        var entry = GetOrCreate(filePath);
        entry.Status = FileLedgerStatus.Uploaded;
        entry.UploadedUtc = now;
        entry.LastAttemptUtc = now;
        entry.LastError = null;
        entry.LastErrorCode = null;
        entry.FileSize = fileSize;
        entry.LastWriteUtc = lastWriteUtc;
        if (!string.IsNullOrEmpty(sharePointPath))
            entry.SharePointPath = sharePointPath;

        LastSuccessfulUploadUtc = now;
        LastSuccessfulFile = filePath;
        MarkDirtyAndMaybeFlush();
        return entry;
    }

    public FileLedgerEntry MarkFailed(string filePath, string error, string? errorCode = null)
    {
        var entry = GetOrCreate(filePath);
        entry.Status = FileLedgerStatus.Failed;
        entry.LastAttemptUtc = DateTimeOffset.UtcNow;
        entry.LastError = Truncate(error, 2000);
        entry.LastErrorCode = errorCode;
        MarkDirtyAndMaybeFlush();
        return entry;
    }

    public FileLedgerEntry MarkSkippedRemoteExists(string filePath, long fileSize, DateTimeOffset lastWriteUtc, string? sharePointPath = null)
    {
        var now = DateTimeOffset.UtcNow;
        var entry = GetOrCreate(filePath);
        entry.Status = FileLedgerStatus.SkippedRemoteExists;
        entry.UploadedUtc = now;
        entry.LastAttemptUtc = now;
        entry.LastError = null;
        entry.LastErrorCode = null;
        entry.FileSize = fileSize;
        entry.LastWriteUtc = lastWriteUtc;
        if (!string.IsNullOrEmpty(sharePointPath))
            entry.SharePointPath = sharePointPath;
        MarkDirtyAndMaybeFlush();
        return entry;
    }

    public bool IsUploadedAndUnchanged(string filePath, long fileSize, DateTimeOffset lastWriteUtc)
    {
        if (!_entries.TryGetValue(filePath, out var entry))
            return false;

        if (entry.Status is not FileLedgerStatus.Uploaded and not FileLedgerStatus.SkippedRemoteExists)
            return false;

        return entry.FileSize == fileSize && SameWriteTime(entry.LastWriteUtc, lastWriteUtc);
    }

    public int CountBacklog()
    {
        var count = 0;
        foreach (var entry in _entries.Values)
        {
            if (entry.Status is FileLedgerStatus.Pending or FileLedgerStatus.Failed or FileLedgerStatus.InProgress)
                count++;
        }

        return count;
    }

    public IDisposable BeginBulkUpdate()
    {
        Interlocked.Increment(ref _bulkDepth);
        return new BulkScope(this);
    }

    public void Flush()
    {
        lock (_sync)
        {
            try
            {
                FlushLocked();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Transient ledger flush error for {LedgerPath}; in-memory state is kept.", _path);
            }
        }
    }

    public void Dispose()
    {
        Flush();
    }

    public static bool SameWriteTime(DateTimeOffset left, DateTimeOffset right)
    {
        return Math.Abs((left - right).TotalSeconds) < 2;
    }

    public static string ResolveDefaultPath(string? instanceName = null)
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            root = System.IO.Path.GetTempPath();
        var instanceFolder = InstanceNameResolver.SanitizeFolderName(
            string.IsNullOrWhiteSpace(instanceName) ? InstanceNameResolver.DefaultInstanceName : instanceName);
        return System.IO.Path.Combine(root, "FileWatcherService", instanceFolder, "ledger.json");
    }

    private FileLedgerEntry GetOrCreate(string filePath)
    {
        return _entries.GetOrAdd(filePath, path => new FileLedgerEntry
        {
            FilePath = path,
            Status = FileLedgerStatus.Pending,
            FirstSeenUtc = DateTimeOffset.UtcNow
        });
    }

    private void MarkDirtyAndMaybeFlush()
    {
        _dirty = true;
        if (Volatile.Read(ref _bulkDepth) == 0)
            Flush();
    }

    private void EndBulk()
    {
        if (Interlocked.Decrement(ref _bulkDepth) == 0)
            Flush();
    }

    private void FlushLocked()
    {
        if (!_dirty && File.Exists(_path))
            return;

        var directory = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var snapshot = new LedgerSnapshot
        {
            Version = 1,
            LastSuccessfulUploadUtc = LastSuccessfulUploadUtc,
            LastSuccessfulFile = LastSuccessfulFile,
            Entries = _entries.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase)
        };

        var json = JsonSerializer.Serialize(snapshot, JsonOptions);
        var tempPath = _path + ".tmp";
        const int maxAttempts = 6;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                File.WriteAllText(tempPath, json);
                if (File.Exists(_path))
                {
                    File.Replace(tempPath, _path, _path + ".bak", ignoreMetadataErrors: true);
                }
                else if (File.Exists(tempPath))
                {
                    File.Move(tempPath, _path, overwrite: true);
                }

                _dirty = false;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (attempt == maxAttempts)
                    break;
                var delayMs = (int)Math.Min(1000, 50 * Math.Pow(2, attempt - 1));
                Thread.Sleep(delayMs);
            }
        }

        _logger.LogWarning(
            lastError,
            "Could not flush ledger to {LedgerPath} after {Attempts} attempts (file may be in use). In-memory state is kept and flush will retry.",
            _path,
            maxAttempts);
    }

    private LedgerSnapshot? TryRead(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<LedgerSnapshot>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read ledger file {LedgerPath}", path);
            return null;
        }
    }

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max];

    private sealed class BulkScope : IDisposable
    {
        private FileLedger? _owner;

        public BulkScope(FileLedger owner) => _owner = owner;

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndBulk();
        }
    }

    private sealed class LedgerSnapshot
    {
        public int Version { get; set; } = 1;
        public DateTimeOffset? LastSuccessfulUploadUtc { get; set; }
        public string? LastSuccessfulFile { get; set; }
        public Dictionary<string, FileLedgerEntry>? Entries { get; set; }
    }
}
