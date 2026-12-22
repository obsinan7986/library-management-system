using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public sealed record CategorySummary(
    string Id,
    string Name,
    string Description,
    bool IsActive,
    int BookCount,
    int TotalBookCountIncludingArchived,
    int AvailableCopies);

public sealed record CategoryMigrationResult(
    int CategoriesCreated,
    int BooksNormalized);

public interface ICategoryService
{
    Task<IReadOnlyList<CategorySummary>> GetAllWithCountsAsync(
        bool includeInactive = true,
        bool includeArchivedBooks = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetActiveCategoryNamesAsync(
        CancellationToken cancellationToken = default);

    Task<Category?> GetByIdAsync(
        string id,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Category>> CreateAsync(
        string name,
        string? description,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Category>> RenameAsync(
        string id,
        string newName,
        string? description,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Category>> SetActiveAsync(
        string id,
        bool isActive,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<bool>> DeleteAsync(
        string id,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<CategoryMigrationResult> MigrateExistingCategoriesAsync(
        CancellationToken cancellationToken = default);
}
