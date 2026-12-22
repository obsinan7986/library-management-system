using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

/// <summary>
/// Represents a student's request to borrow a book and its lifecycle dates (stored in UTC).
/// </summary>
[BsonIgnoreExtraElements]
public class BorrowRequest
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    [BsonRepresentation(BsonType.ObjectId)]
    public string BookId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.String)]
    public BorrowRequestStatus Status { get; set; } = BorrowRequestStatus.Pending;

    public DateTime RequestDateUtc { get; set; } = DateTime.UtcNow;

    public DateTime? BorrowDateUtc { get; set; }

    public DateTime? DueDateUtc { get; set; }

    public DateTime? ReturnDateUtc { get; set; }

    public string? ReviewedByUserId { get; set; }

    public DateTime? ReviewedAtUtc { get; set; }

    public string? ReturnedByUserId { get; set; }

    public DateTime? DueSoonNotifiedAtUtc { get; set; }

    public DateTime? OverdueNotifiedAtUtc { get; set; }

    public string? RejectionReason { get; set; }

    public DateTime? CancelledAtUtc { get; set; }

    public int ExtensionCount { get; set; }

    public string? ExtensionReason { get; set; }

    public string? ExtendedByUserId { get; set; }

    public DateTime? ExtendedAtUtc { get; set; }

    public string? Notes { get; set; }

    public string? ReservationId { get; set; }

    public bool IsDigitalLoan { get; set; }

    public DateTime? ReturnRequestedAtUtc { get; set; }

    public DateTime? ReturnCancelledAtUtc { get; set; }

    public List<string> OpenedDigitalResourceIds { get; set; } = [];

    /// <summary>
    /// Calculated property: a request is overdue when it is Approved and past its due date.
    /// </summary>
    [BsonIgnore]
    public bool IsOverdue => IsOverdueAt(DateTime.UtcNow);

    /// <summary>
    /// Evaluates whether the request is overdue as of the supplied UTC timestamp.
    /// </summary>
    public bool IsOverdueAt(DateTime utcNow)
    {
        return Status == BorrowRequestStatus.Approved
            && DueDateUtc.HasValue
            && utcNow > DueDateUtc.Value;
    }
}
