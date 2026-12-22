using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Manages library book categories, safe idempotent migration from legacy books, cascading renames, and delete guards.
/// </summary>
public sealed class CategoryService : ICategoryService
{
    private readonly ICategoryRepository _categoryRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly ILogger<CategoryService> _logger;
    private readonly TimeProvider _timeProvider;

    public CategoryService(
        ICategoryRepository categoryRepository,
        IBookRepository bookRepository,
        IActivityLogRepository activityLogRepository,
        ILogger<CategoryService> logger,
        TimeProvider? timeProvider = null)
    {
        _categoryRepository = categoryRepository;
        _bookRepository = bookRepository;
        _activityLogRepository = activityLogRepository;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<CategorySummary>> GetAllWithCountsAsync(
        bool includeInactive = true,
        bool includeArchivedBooks = false,
        CancellationToken cancellationToken = default)
    {
        var categoriesTask = _categoryRepository.GetAllAsync(includeInactive, cancellationToken);
        var booksTask = _bookRepository.GetAllAsync(cancellationToken);

        await Task.WhenAll(categoriesTask, booksTask);

        var categories = await categoriesTask;
        var allBooks = await booksTask;

        var activeBookGroups = allBooks
            .Where(b => (includeArchivedBooks || !b.IsArchived) && !string.IsNullOrWhiteSpace(b.Category))
            .GroupBy(b => Category.NormalizeKey(b.Category), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (Count: g.Count(), Available: g.Sum(x => x.AvailableCopies)),
                StringComparer.Ordinal);

        var allBookGroups = allBooks
            .Where(b => !string.IsNullOrWhiteSpace(b.Category))
            .GroupBy(b => Category.NormalizeKey(b.Category), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        return categories
            .Select(c =>
            {
                activeBookGroups.TryGetValue(c.NormalizedName, out var visibleStats);
                allBookGroups.TryGetValue(c.NormalizedName, out var totalIncludingArchived);

                return new CategorySummary(
                    c.Id,
                    c.Name,
                    c.Description,
                    c.IsActive,
                    visibleStats.Count,
                    totalIncludingArchived,
                    visibleStats.Available);
            })
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<string>> GetActiveCategoryNamesAsync(CancellationToken cancellationToken = default)
    {
        var active = await _categoryRepository.GetAllAsync(includeInactive: false, cancellationToken);
        return active
            .Select(c => c.Name)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<Category?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        return _categoryRepository.GetByIdAsync(id, cancellationToken);
    }

    public async Task<ServiceResult<Category>> CreateAsync(
        string name,
        string? description,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var validationError = ValidateNameAndDescription(name, description, out var normalizedDisplay, out var normalizedKey, out var cleanDescription);
        if (validationError is not null)
        {
            return ServiceResult<Category>.Fail(validationError);
        }

        var existing = await _categoryRepository.GetByNormalizedNameAsync(normalizedKey, cancellationToken);
        if (existing is not null)
        {
            return ServiceResult<Category>.Fail($"Category '{existing.Name}' already exists.");
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var category = new Category
        {
            Description = cleanDescription,
            IsActive = true,
            CreatedAtUtc = utcNow
        };
        category.SetName(normalizedDisplay);

        try
        {
            await _categoryRepository.CreateAsync(category, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<Category>.Fail($"Category '{normalizedDisplay}' already exists.");
        }

        await LogActivityAsync(
            actingUserId,
            "CategoryCreated",
            category.Id,
            $"Created category '{category.Name}'.",
            utcNow,
            cancellationToken);

        return ServiceResult<Category>.Success(category);
    }

    public async Task<ServiceResult<Category>> RenameAsync(
        string id,
        string newName,
        string? description,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var category = await _categoryRepository.GetByIdAsync(id, cancellationToken);
        if (category is null)
        {
            return ServiceResult<Category>.Fail("Category was not found.");
        }

        var validationError = ValidateNameAndDescription(newName, description, out var normalizedDisplay, out var normalizedKey, out var cleanDescription);
        if (validationError is not null)
        {
            return ServiceResult<Category>.Fail(validationError);
        }

        var collision = await _categoryRepository.GetByNormalizedNameAsync(normalizedKey, cancellationToken);
        if (collision is not null && !string.Equals(collision.Id, category.Id, StringComparison.Ordinal))
        {
            return ServiceResult<Category>.Fail($"Another category named '{collision.Name}' already exists.");
        }

        var oldName = category.Name;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        category.SetName(normalizedDisplay);
        category.Description = cleanDescription;
        category.UpdatedAtUtc = utcNow;

        try
        {
            var updated = await _categoryRepository.UpdateAsync(category, cancellationToken);
            if (!updated)
            {
                return ServiceResult<Category>.Fail("Category was not found.");
            }
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<Category>.Fail($"Another category named '{normalizedDisplay}' already exists.");
        }

        long updatedBooks = 0;
        if (!string.Equals(oldName, category.Name, StringComparison.Ordinal))
        {
            updatedBooks = await _bookRepository.UpdateCategoryNameAsync(oldName, category.Name, cancellationToken);
        }

        await LogActivityAsync(
            actingUserId,
            "CategoryRenamed",
            category.Id,
            $"Renamed category '{oldName}' to '{category.Name}' (updated {updatedBooks} book record(s)).",
            utcNow,
            cancellationToken);

        return ServiceResult<Category>.Success(category);
    }

    public async Task<ServiceResult<Category>> SetActiveAsync(
        string id,
        bool isActive,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var category = await _categoryRepository.GetByIdAsync(id, cancellationToken);
        if (category is null)
        {
            return ServiceResult<Category>.Fail("Category was not found.");
        }

        if (category.IsActive == isActive)
        {
            return ServiceResult<Category>.Success(category);
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        category.IsActive = isActive;
        category.UpdatedAtUtc = utcNow;

        var updated = await _categoryRepository.UpdateAsync(category, cancellationToken);
        if (!updated)
        {
            return ServiceResult<Category>.Fail("Category was not found.");
        }

        await LogActivityAsync(
            actingUserId,
            isActive ? "CategoryActivated" : "CategoryDeactivated",
            category.Id,
            $"{(isActive ? "Activated" : "Deactivated")} category '{category.Name}'.",
            utcNow,
            cancellationToken);

        return ServiceResult<Category>.Success(category);
    }

    public async Task<ServiceResult<bool>> DeleteAsync(
        string id,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var category = await _categoryRepository.GetByIdAsync(id, cancellationToken);
        if (category is null)
        {
            return ServiceResult<bool>.Fail("Category was not found.");
        }

        var assignedCount = await _bookRepository.CountByCategoryAsync(category.Name, includeArchived: true, cancellationToken);
        if (assignedCount > 0)
        {
            return ServiceResult<bool>.Fail(
                $"Cannot delete category '{category.Name}' because it has {assignedCount} book(s). Deactivate it or reassign those books first.");
        }

        var deleted = await _categoryRepository.DeleteAsync(id, cancellationToken);
        if (!deleted)
        {
            return ServiceResult<bool>.Fail("Category could not be deleted.");
        }

        await LogActivityAsync(
            actingUserId,
            "CategoryDeleted",
            id,
            $"Deleted unused category '{category.Name}'.",
            _timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);

        return ServiceResult<bool>.Success(true);
    }

    public async Task<CategoryMigrationResult> MigrateExistingCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var existingCategories = await _categoryRepository.GetAllAsync(includeInactive: true, cancellationToken);
        var byKey = existingCategories.ToDictionary(c => c.NormalizedName, StringComparer.Ordinal);

        var books = await _bookRepository.GetAllAsync(cancellationToken);
        var createdCount = 0;
        var normalizedBookCount = 0;
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        foreach (var book in books)
        {
            if (string.IsNullOrWhiteSpace(book.Category))
            {
                continue;
            }

            var display = Category.NormalizeDisplayName(book.Category);
            var key = display.ToLowerInvariant();

            if (!byKey.TryGetValue(key, out var category))
            {
                var candidate = new Category
                {
                    Description = "Library subject collection.",
                    IsActive = true,
                    CreatedAtUtc = utcNow
                };
                candidate.SetName(display);

                try
                {
                    await _categoryRepository.CreateAsync(candidate, cancellationToken);
                    category = candidate;
                    byKey[key] = category;
                    createdCount++;
                }
                catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
                {
                    category = await _categoryRepository.GetByNormalizedNameAsync(key, cancellationToken);
                    if (category is not null)
                    {
                        byKey[key] = category;
                    }
                }
            }

            if (category is not null && !string.Equals(book.Category, category.Name, StringComparison.Ordinal))
            {
                book.Category = category.Name;
                if (await _bookRepository.UpdateAsync(book, cancellationToken))
                {
                    normalizedBookCount++;
                }
            }
        }

        if (createdCount > 0 || normalizedBookCount > 0)
        {
            _logger.LogInformation(
                "Category migration ensured {CategoriesCreated} new category document(s) and normalized {BooksNormalized} book record(s).",
                createdCount,
                normalizedBookCount);
        }

        return new CategoryMigrationResult(createdCount, normalizedBookCount);
    }

    private static string? ValidateNameAndDescription(
        string name,
        string? description,
        out string normalizedDisplay,
        out string normalizedKey,
        out string cleanDescription)
    {
        normalizedDisplay = string.Empty;
        normalizedKey = string.Empty;
        cleanDescription = (description ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(name))
        {
            return "Category name is required.";
        }

        normalizedDisplay = Category.NormalizeDisplayName(name);
        if (normalizedDisplay.Length is < 2 or > 80)
        {
            return "Category name must be between 2 and 80 characters.";
        }

        if (cleanDescription.Length > 300)
        {
            return "Category description cannot exceed 300 characters.";
        }

        normalizedKey = normalizedDisplay.ToLowerInvariant();
        return null;
    }

    private Task LogActivityAsync(
        string actingUserId,
        string action,
        string entityId,
        string details,
        DateTime timestampUtc,
        CancellationToken cancellationToken)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = string.IsNullOrWhiteSpace(actingUserId) ? null : actingUserId,
            Action = action,
            EntityType = nameof(Category),
            EntityId = entityId,
            Details = details,
            TimestampUtc = timestampUtc
        }, cancellationToken);
    }
}
