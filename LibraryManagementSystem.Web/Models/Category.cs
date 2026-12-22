using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

/// <summary>
/// Represents a curated library book category with case-insensitive unique normalization.
/// </summary>
[BsonIgnoreExtraElements]
public class Category
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    public string Name { get; set; } = string.Empty;

    public string NormalizedName { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAtUtc { get; set; }

    public static string NormalizeDisplayName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var tokens = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            throw new ArgumentException("Category name cannot be empty.", nameof(name));
        }

        return string.Join(' ', tokens);
    }

    public static string NormalizeKey(string name)
    {
        return NormalizeDisplayName(name).ToLowerInvariant();
    }

    public void SetName(string name)
    {
        Name = NormalizeDisplayName(name);
        NormalizedName = Name.ToLowerInvariant();
    }
}
