namespace ETCStorageHelper;

public sealed class UploadHandle
{
    public string UploadId { get; } = Guid.NewGuid().ToString("N");

    public bool IsComplete() => true;
}
