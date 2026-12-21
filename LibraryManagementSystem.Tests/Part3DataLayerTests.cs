using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Tests;

public class Part3DataLayerTests
{
    [Fact]
    public void Book_SetCopies_RejectsOutOfRangeValues()
    {
        var book = new Book { Title = "Test Book" };

        Assert.Throws<ArgumentOutOfRangeException>(() => book.SetCopies(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.SetCopies(3, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.SetCopies(3, 4));
    }

    [Fact]
    public void Book_AvailableCopies_NeverGoesBelowZeroOrAboveTotal()
    {
        var book = new Book { Title = "Clean Architecture" };
        book.SetCopies(totalCopies: 2, availableCopies: 1);

        book.DecrementAvailableCopies();
        Assert.Equal(0, book.AvailableCopies);
        Assert.Throws<InvalidOperationException>(() => book.DecrementAvailableCopies());

        book.IncrementAvailableCopies();
        book.IncrementAvailableCopies();
        Assert.Equal(2, book.AvailableCopies);
        Assert.Throws<InvalidOperationException>(() => book.IncrementAvailableCopies());
    }

    [Fact]
    public void BorrowRequest_IsOverdueAt_OnlyTrueWhenApprovedAndPastDueDate()
    {
        var dueDate = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        var approvedPastDue = new BorrowRequest
        {
            Status = BorrowRequestStatus.Approved,
            DueDateUtc = dueDate
        };
        Assert.True(approvedPastDue.IsOverdueAt(dueDate.AddMinutes(1)));
        Assert.False(approvedPastDue.IsOverdueAt(dueDate));
        Assert.False(approvedPastDue.IsOverdueAt(dueDate.AddHours(-1)));

        var returnedPastDue = new BorrowRequest
        {
            Status = BorrowRequestStatus.Returned,
            DueDateUtc = dueDate,
            ReturnDateUtc = dueDate.AddDays(2)
        };
        Assert.False(returnedPastDue.IsOverdueAt(dueDate.AddDays(3)));

        var pendingPastDue = new BorrowRequest
        {
            Status = BorrowRequestStatus.Pending,
            DueDateUtc = dueDate
        };
        Assert.False(pendingPastDue.IsOverdueAt(dueDate.AddDays(1)));

        var rejectedPastDue = new BorrowRequest
        {
            Status = BorrowRequestStatus.Rejected,
            DueDateUtc = dueDate
        };
        Assert.False(rejectedPastDue.IsOverdueAt(dueDate.AddDays(1)));
    }

    [Fact]
    public void IndexInitializer_DefinesUniqueIndexesOnEmailAndIsbn()
    {
        var userIndexes = MongoDbIndexInitializer.BuildUserIndexes();
        var emailIndex = Assert.Single(userIndexes, i => i.Options?.Name == "ux_users_email");
        Assert.True(emailIndex.Options?.Unique);

        var bookIndexes = MongoDbIndexInitializer.BuildBookIndexes();
        var isbnIndex = Assert.Single(bookIndexes, i => i.Options?.Name == "ux_books_isbn");
        Assert.True(isbnIndex.Options?.Unique);
        Assert.Contains(bookIndexes, i => i.Options?.Name == "tx_books_search");
    }

    [Fact]
    public async Task DevelopmentDataSeeder_ThrowsWhenSeedPasswordMissing()
    {
        var userRepo = new InMemoryUserRepository();
        var bookRepo = new InMemoryBookRepository();
        var seeder = new DevelopmentDataSeeder(
            userRepo,
            bookRepo,
            new PasswordHasher<User>(),
            Options.Create(new SeedSettings { Password = string.Empty }),
            NullLogger<DevelopmentDataSeeder>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => seeder.SeedAsync());
    }

    [Fact]
    public async Task DevelopmentDataSeeder_SeedsRolesAndBooksIdempotentlyWithHashedPasswords()
    {
        const string secretPassword = "DevSeed!TestPassword2026";
        var userRepo = new InMemoryUserRepository();
        var bookRepo = new InMemoryBookRepository();
        var passwordHasher = new PasswordHasher<User>();

        var seeder = new DevelopmentDataSeeder(
            userRepo,
            bookRepo,
            passwordHasher,
            Options.Create(new SeedSettings { Password = secretPassword }),
            NullLogger<DevelopmentDataSeeder>.Instance);

        var firstRun = await seeder.SeedAsync();
        Assert.Equal(4, firstRun.UsersAdded);
        Assert.Equal(15, firstRun.BooksAdded);

        var users = await userRepo.GetAllAsync();
        Assert.Equal(1, users.Count(u => u.Role == UserRole.Admin));
        Assert.Equal(1, users.Count(u => u.Role == UserRole.Librarian));
        Assert.Equal(2, users.Count(u => u.Role == UserRole.Student));

        foreach (var user in users)
        {
            Assert.NotEqual(secretPassword, user.PasswordHash);
            var verify = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, secretPassword);
            Assert.Equal(PasswordVerificationResult.Success, verify);
        }

        var books = await bookRepo.GetAllAsync();
        Assert.Equal(15, books.Count);
        Assert.All(books, b => Assert.InRange(b.AvailableCopies, 0, b.TotalCopies));

        // Second run must be safe and add zero duplicates.
        var secondRun = await seeder.SeedAsync();
        Assert.Equal(0, secondRun.UsersAdded);
        Assert.Equal(0, secondRun.BooksAdded);
        Assert.Equal(4, await userRepo.CountAsync());
        Assert.Equal(15, await bookRepo.CountAsync());
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly List<User> _items = [];

        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(u => u.Id == id));

        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
        {
            var normalized = User.NormalizeEmail(email);
            return Task.FromResult(_items.FirstOrDefault(u => u.Email == normalized));
        }

        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.ToList());

        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.Where(u => u.Role == role).ToList());

        public Task<IReadOnlyList<User>> SearchAsync(
            string? query = null,
            UserRole? role = null,
            bool? isActive = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.ToList());

        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default)
        {
            user.Email = User.NormalizeEmail(user.Email);
            _items.Add(user);
            return Task.FromResult(user);
        }

        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly List<Book> _items = [];

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(b => b.Id == id));

        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
        {
            var normalized = Book.NormalizeIsbn(isbn);
            return Task.FromResult(_items.FirstOrDefault(b => b.Isbn == normalized));
        }

        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.ToList());

        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.ToList());

        public Task<PagedResult<Book>> SearchPagedAsync(
            string? query = null,
            string? category = null,
            bool? onlyAvailable = null,
            bool includeArchived = false,
            BookSortOption sortBy = BookSortOption.TitleAsc,
            int page = 1,
            int pageSize = 9,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<Book>(_items.ToList(), _items.Count, 1, pageSize));

        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(_items.Select(b => b.Category).Distinct().ToList());

        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default)
        {
            book.Isbn = Book.NormalizeIsbn(book.Isbn);
            book.SetCopies(book.TotalCopies, book.AvailableCopies);
            _items.Add(book);
            return Task.FromResult(book);
        }

        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }
}
