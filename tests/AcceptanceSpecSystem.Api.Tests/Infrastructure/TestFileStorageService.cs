using AcceptanceSpecSystem.Api.Services;

namespace AcceptanceSpecSystem.Api.Tests.Infrastructure;

public class TestFileStorageService : IFileStorageService
{
    private readonly string _root;

    public TestFileStorageService(string root)
    {
        _root = root;
    }

    public Task<string> SaveUploadedWordAsync(string originalFileName, byte[] content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/word-files", originalFileName, content, cancellationToken);

    public Task<string> SaveUploadedWordAsync(string originalFileName, Stream content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/word-files", originalFileName, content, cancellationToken);

    public Task<string> SaveUploadedExcelAsync(string originalFileName, byte[] content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/excel-files", originalFileName, content, cancellationToken);

    public Task<string> SaveUploadedExcelAsync(string originalFileName, Stream content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/excel-files", originalFileName, content, cancellationToken);

    public Task<string> SaveFilledWordAsync(string originalFileName, byte[] content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/filled-files", originalFileName, content, cancellationToken);

    public Task<string> SaveFilledWordAsync(string originalFileName, Stream content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/filled-files", originalFileName, content, cancellationToken);

    public Task<string> SaveSmartFillPlaybackArchiveAsync(string originalFileName, byte[] content, CancellationToken cancellationToken = default)
        => SaveAsync("uploads/execution-history/smart-fill", originalFileName, content, cancellationToken);

    public Task<string> SaveSmartFillResultArchiveAsync(string originalFileName, byte[] content, CancellationToken cancellationToken = default)
        => SaveAsync(SmartFillResultArchivePathPolicy.Namespace, originalFileName, content, cancellationToken);

    public Stream OpenReadStream(string relativePath)
    {
        return new FileStream(
            GetAbsolutePath(relativePath),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public Task<string> WriteHealthCheckFileAsync(CancellationToken cancellationToken = default)
        => SaveAsync("health", "health.txt", Array.Empty<byte>(), cancellationToken);

    public string GetAbsolutePath(string relativePath)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.GetFullPath(Path.Combine(_root, normalized));
    }

    public Task DeleteIfExistsAsync(string? relativePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return Task.CompletedTask;

        var fullPath = GetAbsolutePath(relativePath);
        if (File.Exists(fullPath))
            File.Delete(fullPath);

        return Task.CompletedTask;
    }

    public virtual Task DeleteUploadedWordFileIfExistsAsync(
        string? relativePath,
        AcceptanceSpecSystem.Data.Entities.UploadedFileType fileType,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(relativePath))
            return Task.CompletedTask;
        if (!WordFileStoragePathPolicy.IsAllowed(relativePath, fileType))
            throw new UnsafeWordFilePathException();

        var fullPath = GetAbsolutePath(relativePath);
        var current = Path.GetFullPath(_root);
        foreach (var segment in Path.GetRelativePath(current, fullPath).Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new UnsafeWordFilePathException();
        }

        if (File.Exists(fullPath))
            File.Delete(fullPath);
        return Task.CompletedTask;
    }

    private async Task<string> SaveAsync(string baseRelativeDir, string originalFileName, byte[] content, CancellationToken cancellationToken)
    {
        var ext = Path.GetExtension(originalFileName);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".docx";

        var dateDir = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var fileName = $"{Guid.NewGuid():N}{ext}";

        var relativePath = $"{baseRelativeDir}/{dateDir}/{fileName}";
        var fullPath = GetAbsolutePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await File.WriteAllBytesAsync(fullPath, content, cancellationToken);
        return relativePath;
    }

    private async Task<string> SaveAsync(string baseRelativeDir, string originalFileName, Stream content, CancellationToken cancellationToken)
    {
        var ext = Path.GetExtension(originalFileName);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".docx";

        var dateDir = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var fileName = $"{Guid.NewGuid():N}{ext}";
        var relativePath = $"{baseRelativeDir}/{dateDir}/{fileName}";
        var fullPath = GetAbsolutePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await using var output = new FileStream(
            fullPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await content.CopyToAsync(output, cancellationToken);
        return relativePath;
    }
}
