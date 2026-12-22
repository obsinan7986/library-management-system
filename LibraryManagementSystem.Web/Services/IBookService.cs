using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;

namespace LibraryManagementSystem.Web.Services;

public sealed record BookUpsertInput(
    string Title,
    string Author,
    string Isbn,
    string Category,
    string Description,
    int PublicationYear,
    string? ShelfLocation,
    int TotalCopies,
    string? CoverImagePath = null,
    BookFormat Format = BookFormat.Physical);

public interface IBookService
{
    Task<PagedResult<Book>> SearchBooksAsync(
        string? query,
        string? category,
        bool? onlyAvailable,
        bool includeArchived,
        BookSortOption sortBy,
        int page,
        int pageSize = 9,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetCategoriesAsync(
        bool includeArchived = false,
        CancellationToken cancellationToken = default);

    Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<ServiceResult<Book>> CreateBookAsync(
        BookUpsertInput input,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Book>> UpdateBookAsync(
        string id,
        BookUpsertInput input,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Book>> ArchiveBookAsync(
        string id,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Book>> RestoreBookAsync(
        string id,
        string actingUserId,
        CancellationToken cancellationToken = default);
}
