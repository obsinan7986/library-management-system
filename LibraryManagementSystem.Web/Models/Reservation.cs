using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

/// <summary>
/// Represents a student's FIFO reservation for a book with all lifecycle timestamps stored in UTC.
/// </summary>
[BsonIgnoreExtraElements]
public class Reservation
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    [BsonRepresentation(BsonType.ObjectId)]
    public string BookId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.String)]
    public ReservationStatus Status { get; set; } = ReservationStatus.Waiting;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? ReadyAtUtc { get; set; }

    public DateTime? ExpiresAtUtc { get; set; }

    public DateTime? FulfilledAtUtc { get; set; }

    public string? FulfilledBorrowRequestId { get; set; }

    public DateTime? CancelledAtUtc { get; set; }

    public DateTime? ExpiredAtUtc { get; set; }

    [BsonIgnore]
    public bool IsActive => Status is ReservationStatus.Waiting or ReservationStatus.Ready;

    /// <summary>
    /// Evaluates whether a Ready reservation has reached or passed its hold expiry timestamp in UTC.
    /// </summary>
    public bool IsExpiredAt(DateTime utcNow)
    {
        return Status == ReservationStatus.Ready
            && ExpiresAtUtc.HasValue
            && utcNow >= ExpiresAtUtc.Value;
    }
}
