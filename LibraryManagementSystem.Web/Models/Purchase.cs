using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

public enum PurchaseStatus
{
    Pending = 0,
    Paid = 1,
    Failed = 2
}

/// <summary>
/// Records a user's digital resource purchase without storing any phone numbers or card details.
/// Only one Paid purchase may exist per (UserId, ResourceId).
/// </summary>
[BsonIgnoreExtraElements]
public class Purchase
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    [BsonRepresentation(BsonType.ObjectId)]
    public string UserId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.ObjectId)]
    public string BookId { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.ObjectId)]
    public string ResourceId { get; set; } = string.Empty;

    public string ResourceTitle { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    [BsonRepresentation(BsonType.Decimal128)]
    public decimal AmountKes { get; set; }

    public string Currency { get; set; } = "KES";

    [BsonRepresentation(BsonType.String)]
    public PurchaseStatus Status { get; set; } = PurchaseStatus.Pending;

    public string Reference { get; set; } = string.Empty;

    public string Provider { get; set; } = "Fake";

    public string? FailureReason { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? CompletedAtUtc { get; set; }
}
