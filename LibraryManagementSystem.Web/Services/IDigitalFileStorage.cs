namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Abstracts binary storage for digital book resources (backed by MongoDB GridFS in production).
/// </summary>
public interface IDigitalFileStorage
{
    Task<string> UploadAsync(
        string safeFileName,
        Stream content,
        string bookId,
        string contentType,
        string uploadedByUserId,
        CancellationToken cancellationToken = default);

    Task<Stream?> OpenDownloadStreamAsync(string gridFsFileId, CancellationToken cancellationToken = default);

    Task DeleteAsync(string gridFsFileId, CancellationToken cancellationToken = default);
}
