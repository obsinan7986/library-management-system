using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public enum BookSortOption
{
    TitleAsc,
    TitleDesc,
    AuthorAsc,
    YearDesc,
    YearAsc,
    AvailableDesc
}

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    long TotalCount,
    int Page,
    int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));
    public bool HasPreviousPage => Page > 1;
    public bool HasNextPage => Page < TotalPages;
}

public interface IBookRepository
{
    Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Book>> SearchAsync(
        string? query = null,
        string? category = null,
        bool? onlyAvailable = null,
        CancellationToken cancellationToken = default);
    Task<PagedResult<Book>> SearchPagedAsync(
        string? query = null,
        string? category = null,
        bool? onlyAvailable = null,
        bool includeArchived = false,
        BookSortOption sortBy = BookSortOption.TitleAsc,
        int page = 1,
        int pageSize = 9,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetCategoriesAsync(
        bool includeArchived = false,
        CancellationToken cancellationToken = default);
    Task<long> CountByCategoryAsync(
        string categoryName,
        bool includeArchived = true,
        CancellationToken cancellationToken = default) => Task.FromResult(0L);
    Task<long> UpdateCategoryNameAsync(
        string oldCategoryName,
        string newCategoryName,
        CancellationToken cancellationToken = default) => Task.FromResult(0L);
    Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default);
    Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default);
    Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default);
    Task<bool> TryHoldAvailableCopyAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryIncrementHeldCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryReleaseHeldCopyToAvailableAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryConsumeHeldCopyAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryUpdateBookWithCopyDeltaAsync(
        Book book,
        int expectedTotalCopies,
        int copyDelta,
        bool holdAddedCopies,
        CancellationToken cancellationToken = default) => UpdateAsync(book, cancellationToken);
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
    Task<long> CountAsync(CancellationToken cancellationToken = default);
}
