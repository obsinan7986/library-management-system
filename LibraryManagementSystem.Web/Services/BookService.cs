using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Manages book catalog operations, ISBN uniqueness checks, copy-count invariants, and safe archival.
/// </summary>
public sealed class BookService : IBookService
{
    private readonly IBookRepository _bookRepository;
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<BookService> _logger;
    private readonly IReservationRepository? _reservationRepository;
    private readonly IReservationService? _reservationService;
    private readonly ICategoryRepository? _categoryRepository;
    private readonly TimeProvider _timeProvider;

    public BookService(
        IBookRepository bookRepository,
        IBorrowRequestRepository borrowRequestRepository,
        IActivityLogRepository activityLogRepository,
        IEventPublisher eventPublisher,
        ILogger<BookService> logger,
        IReservationRepository? reservationRepository = null,
        IReservationService? reservationService = null,
        TimeProvider? timeProvider = null,
        ICategoryRepository? categoryRepository = null)
    {
        _bookRepository = bookRepository;
        _borrowRequestRepository = borrowRequestRepository;
        _activityLogRepository = activityLogRepository;
        _eventPublisher = eventPublisher;
        _logger = logger;
        _reservationRepository = reservationRepository;
        _reservationService = reservationService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _categoryRepository = categoryRepository;
    }

    public Task<PagedResult<Book>> SearchBooksAsync(
        string? query,
        string? category,
        bool? onlyAvailable,
        bool includeArchived,
        BookSortOption sortBy,
        int page,
        int pageSize = 9,
        CancellationToken cancellationToken = default)
    {
        return _bookRepository.SearchPagedAsync(
            query,
            category,
            onlyAvailable,
            includeArchived,
            sortBy,
            page,
            pageSize,
            cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetCategoriesAsync(
        bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        return _bookRepository.GetCategoriesAsync(includeArchived, cancellationToken);
    }

    public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        return _bookRepository.GetByIdAsync(id, cancellationToken);
    }

    public async Task<ServiceResult<Book>> CreateBookAsync(
        BookUpsertInput input,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var normalizedIsbn = Book.NormalizeIsbn(input.Isbn);

        var existing = await _bookRepository.GetByIsbnAsync(normalizedIsbn, cancellationToken);
        if (existing is not null)
        {
            return ServiceResult<Book>.Fail($"A book with ISBN '{normalizedIsbn}' already exists.");
        }

        var normalizedCopies = input.Format == BookFormat.DigitalOnly ? 0 : input.TotalCopies;
        var normalizedShelf = input.Format == BookFormat.DigitalOnly
            ? string.Empty
            : (input.ShelfLocation ?? string.Empty).Trim();

        if (normalizedCopies < 0)
        {
            return ServiceResult<Book>.Fail("Total copies cannot be negative.");
        }

        var categoryResult = await ResolveAndValidateCategoryAsync(input.Category, null, cancellationToken);
        if (!categoryResult.Succeeded || string.IsNullOrWhiteSpace(categoryResult.Data))
        {
            return ServiceResult<Book>.Fail(categoryResult.ErrorMessage ?? "Invalid category.");
        }

        var book = new Book
        {
            Title = (input.Title ?? string.Empty).Trim(),
            Author = (input.Author ?? string.Empty).Trim(),
            Isbn = normalizedIsbn,
            Category = categoryResult.Data,
            Summary = (input.Description ?? string.Empty).Trim(),
            PublishedYear = input.PublicationYear,
            ShelfLocation = normalizedShelf,
            Format = input.Format,
            CoverImagePath = input.CoverImagePath,
            IsArchived = false,
            CreatedAtUtc = DateTime.UtcNow
        };
        book.SetCopies(normalizedCopies, normalizedCopies);

        try
        {
            await _bookRepository.CreateAsync(book, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<Book>.Fail($"A book with ISBN '{normalizedIsbn}' already exists.");
        }

        await _eventPublisher.PublishAsync(
            new BookAdded(book.Id, book.Title, book.Author, book.Isbn, book.TotalCopies, actingUserId),
            cancellationToken);

        _logger.LogInformation("User {UserId} created book {BookId} (ISBN {Isbn}).", actingUserId, book.Id, book.Isbn);
        return ServiceResult<Book>.Success(book);
    }

    public async Task<ServiceResult<Book>> UpdateBookAsync(
        string id,
        BookUpsertInput input,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(id, cancellationToken);
        if (book is null)
        {
            return ServiceResult<Book>.Fail("Book was not found.");
        }

        var normalizedIsbn = Book.NormalizeIsbn(input.Isbn);
        var existingByIsbn = await _bookRepository.GetByIsbnAsync(normalizedIsbn, cancellationToken);
        if (existingByIsbn is not null && !string.Equals(existingByIsbn.Id, book.Id, StringComparison.Ordinal))
        {
            return ServiceResult<Book>.Fail($"Another book already uses ISBN '{normalizedIsbn}'.");
        }

        var effectiveTotalCopies = input.Format == BookFormat.DigitalOnly ? 0 : input.TotalCopies;
        var effectiveShelfLocation = input.Format == BookFormat.DigitalOnly
            ? string.Empty
            : (input.ShelfLocation ?? string.Empty).Trim();

        var oldTotalCopies = book.TotalCopies;
        var addedCopies = effectiveTotalCopies - oldTotalCopies;

        if (effectiveTotalCopies < 0)
        {
            return ServiceResult<Book>.Fail("Total copies cannot be negative.");
        }

        var allocated = book.TotalCopies - book.AvailableCopies;
        if (effectiveTotalCopies < allocated)
        {
            return ServiceResult<Book>.Fail(
                $"Total copies ({effectiveTotalCopies}) cannot be less than currently borrowed or reserved copies ({allocated}).");
        }

        var categoryResult = await ResolveAndValidateCategoryAsync(input.Category, book.Category, cancellationToken);
        if (!categoryResult.Succeeded || string.IsNullOrWhiteSpace(categoryResult.Data))
        {
            return ServiceResult<Book>.Fail(categoryResult.ErrorMessage ?? "Invalid category.");
        }

        book.Title = (input.Title ?? string.Empty).Trim();
        book.Author = (input.Author ?? string.Empty).Trim();
        book.Isbn = normalizedIsbn;
        book.Category = categoryResult.Data;
        book.Summary = (input.Description ?? string.Empty).Trim();
        book.PublishedYear = input.PublicationYear;
        book.ShelfLocation = effectiveShelfLocation;
        book.Format = input.Format;

        if (!string.IsNullOrWhiteSpace(input.CoverImagePath))
        {
            book.CoverImagePath = input.CoverImagePath;
        }

        try
        {
            if (_reservationService is not null)
            {
                var updated = await _bookRepository.TryUpdateBookWithCopyDeltaAsync(
                    book,
                    oldTotalCopies,
                    addedCopies,
                    holdAddedCopies: addedCopies > 0,
                    cancellationToken);

                if (!updated)
                {
                    return ServiceResult<Book>.Fail("Book copy counts changed concurrently. Please refresh and try again.");
                }

                if (addedCopies > 0)
                {
                    await _reservationService.PromoteWaitingFromHeldCopiesAsync(
                        book.Id,
                        addedCopies,
                        _timeProvider.GetUtcNow().UtcDateTime,
                        cancellationToken);
                }

                book = await _bookRepository.GetByIdAsync(book.Id, cancellationToken) ?? book;
            }
            else
            {
                book.UpdateTotalCopies(effectiveTotalCopies);
                await _bookRepository.UpdateAsync(book, cancellationToken);
            }
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<Book>.Fail($"Another book already uses ISBN '{normalizedIsbn}'.");
        }

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = actingUserId,
            Action = "BookUpdated",
            EntityType = nameof(Book),
            EntityId = book.Id,
            Details = $"Updated book '{book.Title}' (ISBN {book.Isbn}, {book.AvailableCopies}/{book.TotalCopies} available, {book.HeldCopies} held)."
        }, cancellationToken);

        return ServiceResult<Book>.Success(book);
    }

    private async Task<ServiceResult<string>> ResolveAndValidateCategoryAsync(
        string? rawCategory,
        string? existingBookCategory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rawCategory))
        {
            return ServiceResult<string>.Fail("Category is required.");
        }

        var display = Category.NormalizeDisplayName(rawCategory);
        if (_categoryRepository is null)
        {
            return ServiceResult<string>.Success(display);
        }

        var key = Category.NormalizeKey(display);
        var matched = await _categoryRepository.GetByNormalizedNameAsync(key, cancellationToken);
        if (matched is null)
        {
            return ServiceResult<string>.Fail($"Category '{display}' does not exist. Select a valid category.");
        }

        var keepingExisting = !string.IsNullOrWhiteSpace(existingBookCategory)
            && string.Equals(Category.NormalizeKey(existingBookCategory), matched.NormalizedName, StringComparison.Ordinal);

        if (!matched.IsActive && !keepingExisting)
        {
            return ServiceResult<string>.Fail($"Category '{matched.Name}' is inactive. Select an active category.");
        }

        return ServiceResult<string>.Success(matched.Name);
    }

    public async Task<ServiceResult<Book>> ArchiveBookAsync(
        string id,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(id, cancellationToken);
        if (book is null)
        {
            return ServiceResult<Book>.Fail("Book was not found.");
        }

        if (book.IsArchived)
        {
            return ServiceResult<Book>.Fail("This book is already archived.");
        }

        var hasActiveLoans = await _borrowRequestRepository.HasActiveLoansAsync(book.Id, cancellationToken);
        if (hasActiveLoans || book.AvailableCopies < book.TotalCopies || book.HeldCopies > 0)
        {
            return ServiceResult<Book>.Fail(
                "Cannot archive this book while one or more copies are currently loaned out or held for reservations.");
        }

        if (_reservationRepository is not null && await _reservationRepository.HasActiveForBookAsync(book.Id, cancellationToken))
        {
            return ServiceResult<Book>.Fail(
                "Cannot archive this book while it has active reservations in the queue.");
        }

        book.IsArchived = true;
        book.ArchivedAtUtc = DateTime.UtcNow;
        await _bookRepository.UpdateAsync(book, cancellationToken);

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = actingUserId,
            Action = "BookArchived",
            EntityType = nameof(Book),
            EntityId = book.Id,
            Details = $"Archived book '{book.Title}' (ISBN {book.Isbn})."
        }, cancellationToken);

        _logger.LogInformation("User {UserId} archived book {BookId}.", actingUserId, book.Id);
        return ServiceResult<Book>.Success(book);
    }

    public async Task<ServiceResult<Book>> RestoreBookAsync(
        string id,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(id, cancellationToken);
        if (book is null)
        {
            return ServiceResult<Book>.Fail("Book was not found.");
        }

        if (!book.IsArchived)
        {
            return ServiceResult<Book>.Success(book);
        }

        book.IsArchived = false;
        book.ArchivedAtUtc = null;
        await _bookRepository.UpdateAsync(book, cancellationToken);

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = actingUserId,
            Action = "BookRestored",
            EntityType = nameof(Book),
            EntityId = book.Id,
            Details = $"Restored archived book '{book.Title}' (ISBN {book.Isbn})."
        }, cancellationToken);

        return ServiceResult<Book>.Success(book);
    }
}
