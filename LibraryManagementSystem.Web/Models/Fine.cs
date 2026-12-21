using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

/// <summary>
/// Represents a late-return fine associated with a borrow request.
/// </summary>
[BsonIgnoreExtraElements]
public class Fine
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    [BsonRepresentation(BsonType.ObjectId)]
    public string BorrowRequestId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.Decimal128)]
    public decimal Amount { get; set; }

    public string Currency { get; set; } = "KES";

    public string Reason { get; set; } = string.Empty;

    public bool IsPaid { get; set; }

    public DateTime IssuedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? PaidAtUtc { get; set; }

    public string? PaidByUserId { get; set; }

    public bool IsWaived { get; set; }

    public DateTime? WaivedAtUtc { get; set; }

    public string? WaivedByUserId { get; set; }

    public string? WaiveReason { get; set; }

    [BsonIgnore]
    public bool IsSettled => IsPaid || IsWaived;
}
