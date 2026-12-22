using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace LibraryManagementSystem.Web.Models;

public enum BookFormat
{
    Physical = 0,
    DigitalOnly = 1,
    Both = 2
}

/// <summary>
/// Represents a book in the library catalog with copy-count and archival invariants.
/// </summary>
[BsonIgnoreExtraElements]
public class Book
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    public string Title { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public string Isbn { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public int PublishedYear { get; set; }

    public string ShelfLocation { get; set; } = string.Empty;

    [BsonElement("Description")]
    public string Summary { get; set; } = string.Empty;

    public int TotalCopies { get; set; }

    public int AvailableCopies { get; set; }

    public int HeldCopies { get; set; }

    [BsonRepresentation(BsonType.String)]
    public BookFormat Format { get; set; } = BookFormat.Physical;

    public string? CoverImagePath { get; set; }

    public bool IsArchived { get; set; }

    public DateTime? ArchivedAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public static string NormalizeIsbn(string isbn)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(isbn);
        return isbn.Trim();
    }

    /// <summary>
    /// Validates and assigns copy counts, ensuring 0 &lt;= availableCopies and availableCopies + HeldCopies &lt;= totalCopies.
    /// </summary>
    public void SetCopies(int totalCopies, int availableCopies)
    {
        if (totalCopies < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(totalCopies), "Total copies cannot be negative.");
        }

        if (HeldCopies < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(HeldCopies), "Held copies cannot be negative.");
        }

        if (availableCopies < 0 || availableCopies + HeldCopies > totalCopies)
        {
            throw new ArgumentOutOfRangeException(
                nameof(availableCopies),
                "Available copies must be between 0 and total copies minus held copies.");
        }

        TotalCopies = totalCopies;
        AvailableCopies = availableCopies;
    }

    /// <summary>
    /// Updates TotalCopies while preserving active loans and held reservation copies so AvailableCopies stays consistent.
    /// </summary>
    public void UpdateTotalCopies(int newTotalCopies)
    {
        if (newTotalCopies < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(newTotalCopies), "Total copies cannot be negative.");
        }

        var allocated = TotalCopies - AvailableCopies;
        if (newTotalCopies < allocated)
        {
            throw new InvalidOperationException(
                $"Total copies ({newTotalCopies}) cannot be less than currently borrowed or reserved copies ({allocated}).");
        }

        TotalCopies = newTotalCopies;
        AvailableCopies = newTotalCopies - allocated;
    }

    /// <summary>
    /// Decrements available copies by 1 while preventing values below 0.
    /// </summary>
    public void DecrementAvailableCopies()
    {
        if (AvailableCopies <= 0)
        {
            throw new InvalidOperationException($"No available copies remain for '{Title}'.");
        }

        AvailableCopies--;
    }

    /// <summary>
    /// Increments available copies by 1 while preventing AvailableCopies + HeldCopies above TotalCopies.
    /// </summary>
    public void IncrementAvailableCopies()
    {
        if (AvailableCopies + HeldCopies >= TotalCopies)
        {
            throw new InvalidOperationException($"Available copies plus held copies for '{Title}' cannot exceed total copies ({TotalCopies}).");
        }

        AvailableCopies++;
    }

    /// <summary>
    /// Moves one available copy into a reservation hold.
    /// </summary>
    public void HoldAvailableCopy()
    {
        if (AvailableCopies <= 0)
        {
            throw new InvalidOperationException($"No available copies remain to hold for '{Title}'.");
        }

        AvailableCopies--;
        HeldCopies++;
    }

    /// <summary>
    /// Increments held copies by 1 when a returned or newly added copy is allocated directly to a reservation.
    /// </summary>
    public void IncrementHeldCopies()
    {
        if (AvailableCopies + HeldCopies >= TotalCopies)
        {
            throw new InvalidOperationException($"Available copies plus held copies for '{Title}' cannot exceed total copies ({TotalCopies}).");
        }

        HeldCopies++;
    }

    /// <summary>
    /// Releases one held reservation copy back into general availability.
    /// </summary>
    public void ReleaseHeldCopyToAvailable()
    {
        if (HeldCopies <= 0)
        {
            throw new InvalidOperationException($"No held copies exist to release for '{Title}'.");
        }

        HeldCopies--;
        AvailableCopies++;
    }

    /// <summary>
    /// Consumes one held reservation copy when approving the fulfilling borrow request.
    /// </summary>
    public void ConsumeHeldCopy()
    {
        if (HeldCopies <= 0)
        {
            throw new InvalidOperationException($"No held copies exist to consume for '{Title}'.");
        }

        HeldCopies--;
    }
}
