using System.Text.RegularExpressions;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class BookRepository : IBookRepository
{
    private readonly IMongoCollection<Book> _books;

    public BookRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _books = context.GetCollection<Book>(MongoCollectionNames.Books);
    }

    public async Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _books.Find(b => b.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
    {
        var normalizedIsbn = Book.NormalizeIsbn(isbn);
        return await _books.Find(b => b.Isbn == normalizedIsbn).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _books.Find(FilterDefinition<Book>.Empty)
            .SortBy(b => b.Title)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Book>> SearchAsync(
        string? query = null,
        string? category = null,
        bool? onlyAvailable = null,
        CancellationToken cancellationToken = default)
    {
        var filter = BuildFilter(query, category, onlyAvailable, includeArchived: false);
        return await _books.Find(filter)
            .SortBy(b => b.Title)
            .ToListAsync(cancellationToken);
    }

    public async Task<PagedResult<Book>> SearchPagedAsync(
        string? query = null,
        string? category = null,
        bool? onlyAvailable = null,
        bool includeArchived = false,
        BookSortOption sortBy = BookSortOption.TitleAsc,
        int page = 1,
        int pageSize = 9,
        CancellationToken cancellationToken = default)
    {
        var safePageSize = Math.Clamp(pageSize, 1, 50);
        var safePage = Math.Max(1, page);

        var filter = BuildFilter(query, category, onlyAvailable, includeArchived);
        var totalCount = await _books.CountDocumentsAsync(filter, cancellationToken: cancellationToken);

        var totalPages = Math.Max(1, (int)Math.Ceiling((double)totalCount / safePageSize));
        if (safePage > totalPages)
        {
            safePage = totalPages;
        }

        var sort = BuildSort(sortBy);
        var items = await _books.Find(filter)
            .Sort(sort)
            .Skip((safePage - 1) * safePageSize)
            .Limit(safePageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<Book>(items, totalCount, safePage, safePageSize);
    }

    public async Task<IReadOnlyList<string>> GetCategoriesAsync(
        bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        var filter = includeArchived
            ? FilterDefinition<Book>.Empty
            : Builders<Book>.Filter.Eq(b => b.IsArchived, false);

        var categories = await _books.Distinct(b => b.Category, filter, cancellationToken: cancellationToken)
            .ToListAsync(cancellationToken);

        return categories
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<long> CountByCategoryAsync(
        string categoryName,
        bool includeArchived = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
        {
            return 0;
        }

        var regex = new BsonRegularExpression($"^{Regex.Escape(categoryName.Trim())}$", "i");
        var filter = includeArchived
            ? Builders<Book>.Filter.Regex(b => b.Category, regex)
            : Builders<Book>.Filter.And(
                Builders<Book>.Filter.Eq(b => b.IsArchived, false),
                Builders<Book>.Filter.Regex(b => b.Category, regex));

        return await _books.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
    }

    public async Task<long> UpdateCategoryNameAsync(
        string oldCategoryName,
        string newCategoryName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(oldCategoryName) || string.IsNullOrWhiteSpace(newCategoryName))
        {
            return 0;
        }

        var regex = new BsonRegularExpression($"^{Regex.Escape(oldCategoryName.Trim())}$", "i");
        var filter = Builders<Book>.Filter.Regex(b => b.Category, regex);
        var update = Builders<Book>.Update.Set(b => b.Category, newCategoryName.Trim());
        var result = await _books.UpdateManyAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount;
    }

    public async Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        book.Isbn = Book.NormalizeIsbn(book.Isbn);
        book.SetCopies(book.TotalCopies, book.AvailableCopies);

        await _books.InsertOneAsync(book, cancellationToken: cancellationToken);
        return book;
    }

    public async Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        book.Isbn = Book.NormalizeIsbn(book.Isbn);
        book.SetCopies(book.TotalCopies, book.AvailableCopies);

        var result = await _books.ReplaceOneAsync(b => b.Id == book.Id, book, cancellationToken: cancellationToken);
        return result.IsAcknowledged && result.MatchedCount > 0;
    }

    public async Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Book>.Filter.And(
            Builders<Book>.Filter.Eq(b => b.Id, bookId),
            Builders<Book>.Filter.Eq(b => b.IsArchived, false),
            Builders<Book>.Filter.Gt(b => b.AvailableCopies, 0));

        var update = Builders<Book>.Update.Inc(b => b.AvailableCopies, -1);
        var result = await _books.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Book>.Filter.And(
            Builders<Book>.Filter.Eq(b => b.Id, bookId),
            BuildBelowTotalFilter());

        var update = Builders<Book>.Update.Inc(b => b.AvailableCopies, 1);
        var result = await _books.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryHoldAvailableCopyAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Book>.Filter.And(
            Builders<Book>.Filter.Eq(b => b.Id, bookId),
            Builders<Book>.Filter.Eq(b => b.IsArchived, false),
            Builders<Book>.Filter.Gt(b => b.AvailableCopies, 0));

        var update = Builders<Book>.Update
            .Inc(b => b.AvailableCopies, -1)
            .Inc(b => b.HeldCopies, 1);

        var result = await _books.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryIncrementHeldCopiesAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Book>.Filter.And(
            Builders<Book>.Filter.Eq(b => b.Id, bookId),
            BuildBelowTotalFilter());

        var update = Builders<Book>.Update.Inc(b => b.HeldCopies, 1);
        var result = await _books.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryReleaseHeldCopyToAvailableAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Book>.Filter.And(
            Builders<Book>.Filter.Eq(b => b.Id, bookId),
            Builders<Book>.Filter.Gt(b => b.HeldCopies, 0));

        var update = Builders<Book>.Update
            .Inc(b => b.HeldCopies, -1)
            .Inc(b => b.AvailableCopies, 1);

        var result = await _books.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryConsumeHeldCopyAsync(string bookId, CancellationToken cancellationToken = default)
    {
        var filter = Builders<Book>.Filter.And(
            Builders<Book>.Filter.Eq(b => b.Id, bookId),
            Builders<Book>.Filter.Eq(b => b.IsArchived, false),
            Builders<Book>.Filter.Gt(b => b.HeldCopies, 0));

        var update = Builders<Book>.Update.Inc(b => b.HeldCopies, -1);
        var result = await _books.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryUpdateBookWithCopyDeltaAsync(
        Book book,
        int expectedTotalCopies,
        int copyDelta,
        bool holdAddedCopies,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        var normalizedIsbn = Book.NormalizeIsbn(book.Isbn);

        var filters = new List<FilterDefinition<Book>>
        {
            Builders<Book>.Filter.Eq(b => b.Id, book.Id),
            Builders<Book>.Filter.Eq(b => b.TotalCopies, expectedTotalCopies)
        };

        if (copyDelta < 0)
        {
            filters.Add(Builders<Book>.Filter.Gte(b => b.AvailableCopies, -copyDelta));
        }

        var updates = new List<UpdateDefinition<Book>>
        {
            Builders<Book>.Update.Set(b => b.Title, book.Title),
            Builders<Book>.Update.Set(b => b.Author, book.Author),
            Builders<Book>.Update.Set(b => b.Isbn, normalizedIsbn),
            Builders<Book>.Update.Set(b => b.Category, book.Category),
            Builders<Book>.Update.Set(b => b.Summary, book.Summary),
            Builders<Book>.Update.Set(b => b.PublishedYear, book.PublishedYear),
            Builders<Book>.Update.Set(b => b.ShelfLocation, book.ShelfLocation)
        };

        if (!string.IsNullOrWhiteSpace(book.CoverImagePath))
        {
            updates.Add(Builders<Book>.Update.Set(b => b.CoverImagePath, book.CoverImagePath));
        }

        if (copyDelta > 0 && holdAddedCopies)
        {
            updates.Add(Builders<Book>.Update.Inc(b => b.TotalCopies, copyDelta));
            updates.Add(Builders<Book>.Update.Inc(b => b.HeldCopies, copyDelta));
        }
        else if (copyDelta != 0)
        {
            updates.Add(Builders<Book>.Update.Inc(b => b.TotalCopies, copyDelta));
            updates.Add(Builders<Book>.Update.Inc(b => b.AvailableCopies, copyDelta));
        }

        var result = await _books.UpdateOneAsync(
            Builders<Book>.Filter.And(filters),
            Builders<Book>.Update.Combine(updates),
            cancellationToken: cancellationToken);

        return result.IsAcknowledged && result.MatchedCount > 0;
    }

    private static FilterDefinition<Book> BuildBelowTotalFilter()
    {
        return new BsonDocumentFilterDefinition<Book>(
            new BsonDocument("$expr",
                new BsonDocument("$lt", new BsonArray
                {
                    new BsonDocument("$add", new BsonArray
                    {
                        "$AvailableCopies",
                        new BsonDocument("$ifNull", new BsonArray { "$HeldCopies", 0 })
                    }),
                    "$TotalCopies"
                })));
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await _books.DeleteOneAsync(b => b.Id == id, cancellationToken);
        return result.DeletedCount > 0;
    }

    public async Task<long> CountAsync(CancellationToken cancellationToken = default)
    {
        return await _books.CountDocumentsAsync(FilterDefinition<Book>.Empty, cancellationToken: cancellationToken);
    }

    private static FilterDefinition<Book> BuildFilter(
        string? query,
        string? category,
        bool? onlyAvailable,
        bool includeArchived)
    {
        var filters = new List<FilterDefinition<Book>>();

        if (!includeArchived)
        {
            filters.Add(Builders<Book>.Filter.Eq(b => b.IsArchived, false));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var regex = new BsonRegularExpression(Regex.Escape(query.Trim()), "i");
            filters.Add(Builders<Book>.Filter.Or(
                Builders<Book>.Filter.Regex(b => b.Title, regex),
                Builders<Book>.Filter.Regex(b => b.Author, regex),
                Builders<Book>.Filter.Regex(b => b.Isbn, regex)));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            var categoryRegex = new BsonRegularExpression($"^{Regex.Escape(category.Trim())}$", "i");
            filters.Add(Builders<Book>.Filter.Regex(b => b.Category, categoryRegex));
        }

        if (onlyAvailable == true)
        {
            filters.Add(Builders<Book>.Filter.Gt(b => b.AvailableCopies, 0));
        }
        else if (onlyAvailable == false)
        {
            filters.Add(Builders<Book>.Filter.Eq(b => b.AvailableCopies, 0));
        }

        return filters.Count == 0
            ? FilterDefinition<Book>.Empty
            : Builders<Book>.Filter.And(filters);
    }

    private static SortDefinition<Book> BuildSort(BookSortOption sortBy)
    {
        return sortBy switch
        {
            BookSortOption.TitleDesc => Builders<Book>.Sort.Descending(b => b.Title),
            BookSortOption.AuthorAsc => Builders<Book>.Sort.Ascending(b => b.Author).Ascending(b => b.Title),
            BookSortOption.YearDesc => Builders<Book>.Sort.Descending(b => b.PublishedYear).Ascending(b => b.Title),
            BookSortOption.YearAsc => Builders<Book>.Sort.Ascending(b => b.PublishedYear).Ascending(b => b.Title),
            BookSortOption.AvailableDesc => Builders<Book>.Sort.Descending(b => b.AvailableCopies).Ascending(b => b.Title),
            _ => Builders<Book>.Sort.Ascending(b => b.Title)
        };
    }
}
