using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

public enum DigitalResourceKind
{
    File = 0,
    Link = 1
}

public enum DigitalResourceAccessType
{
    BorrowToRead = 0,
    Free = 1,
    Paid = 2
}

/// <summary>
/// Represents a downloadable digital file (stored in MongoDB GridFS) or an external online link attached to a book.
/// </summary>
[BsonIgnoreExtraElements]
public class DigitalResource
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    [BsonRepresentation(BsonType.ObjectId)]
    public string BookId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.String)]
    public DigitalResourceKind Kind { get; set; }

    public string Title { get; set; } = string.Empty;

    // File properties (Kind == DigitalResourceKind.File)
    public string? GridFsFileId { get; set; }

    public string? StoredFileName { get; set; }

    public string? SafeFileName { get; set; }

    public string? DetectedExtension { get; set; }

    public string? ContentType { get; set; }

    public long FileSizeBytes { get; set; }

    public bool RightsConfirmed { get; set; }

    public string? RightsConfirmedByUserId { get; set; }

    public DateTime? RightsConfirmedAtUtc { get; set; }

    // Access tier (applies to files and online links)
    [BsonRepresentation(BsonType.String)]
    public DigitalResourceAccessType AccessType { get; set; } = DigitalResourceAccessType.BorrowToRead;

    [BsonRepresentation(BsonType.Decimal128)]
    public decimal? PriceKes { get; set; }

    // Online link property (Kind == DigitalResourceKind.Link)
    public string? Url { get; set; }

    public string UploadedByUserId { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}
