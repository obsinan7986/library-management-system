using LibraryManagementSystem.Web.Data;
using MongoDB.Bson;
using MongoDB.Driver.GridFS;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Stores and streams digital book files (PDF, DOC, DOCX, PPT, PPTX) in MongoDB GridFS.
/// </summary>
public sealed class MongoGridFsFileStorage : IDigitalFileStorage
{
    private readonly IGridFSBucket _bucket;

    public MongoGridFsFileStorage(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _bucket = new GridFSBucket(
            context.Database,
            new GridFSBucketOptions
            {
                BucketName = "book_resources",
                ChunkSizeBytes = 255 * 1024
            });
    }

    public async Task<string> UploadAsync(
        string safeFileName,
        Stream content,
        string bookId,
        string contentType,
        string uploadedByUserId,
        CancellationToken cancellationToken = default)
    {
        var options = new GridFSUploadOptions
        {
            Metadata = new BsonDocument
            {
                { "bookId", bookId },
                { "contentType", contentType },
                { "uploadedByUserId", uploadedByUserId },
                { "uploadedAtUtc", DateTime.UtcNow }
            }
        };

        var fileId = await _bucket.UploadFromStreamAsync(safeFileName, content, options, cancellationToken);
        return fileId.ToString();
    }

    public async Task<Stream?> OpenDownloadStreamAsync(string gridFsFileId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(gridFsFileId, out var objectId))
        {
            return null;
        }

        try
        {
            return await _bucket.OpenDownloadStreamAsync(objectId, cancellationToken: cancellationToken);
        }
        catch (GridFSFileNotFoundException)
        {
            return null;
        }
    }

    public async Task DeleteAsync(string gridFsFileId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(gridFsFileId, out var objectId))
        {
            return;
        }

        try
        {
            await _bucket.DeleteAsync(objectId, cancellationToken);
        }
        catch (GridFSFileNotFoundException)
        {
            // Ignore when the GridFS file was already removed.
        }
    }
}
