using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Data;

/// <summary>
/// Idempotent development-only data seeder creating 1 Admin, 1 Librarian, 2 Students, and 15 books.
/// </summary>
public sealed class DevelopmentDataSeeder
{
    private readonly IUserRepository _userRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IOptions<SeedSettings> _seedSettings;
    private readonly ILogger<DevelopmentDataSeeder> _logger;
    private readonly ICategoryService? _categoryService;

    public DevelopmentDataSeeder(
        IUserRepository userRepository,
        IBookRepository bookRepository,
        IPasswordHasher<User> passwordHasher,
        IOptions<SeedSettings> seedSettings,
        ILogger<DevelopmentDataSeeder> logger,
        ICategoryService? categoryService = null)
    {
        _userRepository = userRepository;
        _bookRepository = bookRepository;
        _passwordHasher = passwordHasher;
        _seedSettings = seedSettings;
        _logger = logger;
        _categoryService = categoryService;
    }

    public async Task<SeedSummary> SeedAsync(CancellationToken cancellationToken = default)
    {
        var seedPassword = _seedSettings.Value.Password;
        if (string.IsNullOrWhiteSpace(seedPassword))
        {
            throw new InvalidOperationException(
                "Development seed password is missing. Set 'Seed:Password' using .NET User Secrets before seeding.");
        }

        var usersAdded = 0;
        foreach (var template in GetSeedUsers())
        {
            var existing = await _userRepository.GetByEmailAsync(template.Email, cancellationToken);
            if (existing is not null)
            {
                continue;
            }

            template.PasswordHash = _passwordHasher.HashPassword(template, seedPassword);
            await _userRepository.CreateAsync(template, cancellationToken);
            usersAdded++;
        }

        var booksAdded = 0;
        foreach (var book in GetSeedBooks())
        {
            var existing = await _bookRepository.GetByIsbnAsync(book.Isbn, cancellationToken);
            if (existing is not null)
            {
                continue;
            }

            await _bookRepository.CreateAsync(book, cancellationToken);
            booksAdded++;
        }

        if (_categoryService is not null)
        {
            await _categoryService.MigrateExistingCategoriesAsync(cancellationToken);
        }

        _logger.LogInformation(
            "Development seed completed. Added {UsersAdded} users and {BooksAdded} books.",
            usersAdded,
            booksAdded);

        return new SeedSummary(usersAdded, booksAdded);
    }

    public static IReadOnlyList<User> GetSeedUsers() =>
    [
        new User
        {
            FullName = "Marcus Reid",
            Email = "admin@library.local",
            Role = UserRole.Admin,
            Department = "Systems & Audit"
        },
        new User
        {
            FullName = "Elena Vance",
            Email = "librarian@library.local",
            Role = UserRole.Librarian,
            Department = "Circulation Desk"
        },
        new User
        {
            FullName = "Maya Patel",
            Email = "student1@library.local",
            Role = UserRole.Student,
            Department = "Computer Science"
        },
        new User
        {
            FullName = "Daniel Kim",
            Email = "student2@library.local",
            Role = UserRole.Student,
            Department = "Software Engineering"
        }
    ];

    public static IReadOnlyList<Book> GetSeedBooks() =>
    [
        CreateBook("Designing Data-Intensive Applications", "Martin Kleppmann", "978-1449373320", "Distributed Systems", 2017, "Floor 2 · Aisle B4", 6, 4, "Principles behind reliable, scalable, and maintainable distributed data systems."),
        CreateBook("Clean Architecture", "Robert C. Martin", "978-0134494166", "Software Engineering", 2017, "Floor 2 · Aisle A2", 5, 3, "Component boundaries, dependency inversion, and maintainable application structure."),
        CreateBook("Domain-Driven Design", "Eric Evans", "978-0321125215", "Software Engineering", 2003, "Floor 2 · Aisle A3", 4, 2, "Ubiquitous language, bounded contexts, aggregates, and domain events."),
        CreateBook("MongoDB: The Definitive Guide", "Shannon Bradshaw", "978-1491954461", "Databases", 2019, "Floor 1 · Aisle D1", 4, 4, "Document modeling, indexing strategies, aggregation pipelines, and replication."),
        CreateBook("ASP.NET Core in Action", "Andrew Lock", "978-1633439979", "Web Development", 2023, "Floor 1 · Aisle C5", 7, 5, "Comprehensive guide to ASP.NET Core MVC, DI, configuration, and testing."),
        CreateBook("Don't Make Me Think", "Steve Krug", "978-0321965516", "UI & Accessibility", 2014, "Floor 3 · Aisle E2", 3, 2, "Intuitive navigation, scannable layouts, and human-friendly web usability."),
        CreateBook("Refactoring", "Martin Fowler", "978-0134757599", "Software Engineering", 2018, "Floor 2 · Aisle A4", 5, 4, "Improving the design of existing code through safe, incremental transformations."),
        CreateBook("C# 12 in a Nutshell", "Joseph Albahari", "978-1098147440", "Programming Languages", 2023, "Floor 1 · Aisle C1", 6, 6, "Authoritative reference on C# language features, LINQ, async, and .NET runtime."),
        CreateBook("Enterprise Integration Patterns", "Gregor Hohpe", "978-0321200686", "Distributed Systems", 2003, "Floor 2 · Aisle B2", 3, 2, "Messaging patterns for reliable asynchronous and event-driven systems."),
        CreateBook("The Pragmatic Programmer", "David Thomas & Andrew Hunt", "978-0135957059", "Software Engineering", 2019, "Floor 2 · Aisle A1", 5, 3, "Foundational habits for adaptable, maintainable software craftsmanship."),
        CreateBook("Building Microservices", "Sam Newman", "978-1492034025", "Distributed Systems", 2021, "Floor 2 · Aisle B5", 4, 3, "Designing fine-grained systems, event streams, and resilient service boundaries."),
        CreateBook("Unit Testing Principles, Practices, and Patterns", "Vladimir Khorikov", "978-1617296277", "Testing", 2020, "Floor 1 · Aisle C7", 4, 4, "Writing valuable, maintainable unit and integration tests for business logic."),
        CreateBook("Database Internals", "Alex Petrov", "978-1492040347", "Databases", 2019, "Floor 1 · Aisle D3", 3, 2, "Deep dive into B-Trees, LSM-trees, distributed consensus, and storage engines."),
        CreateBook("Web Accessibility Cookbook", "Manuel Matuzovic", "978-1098145606", "UI & Accessibility", 2024, "Floor 3 · Aisle E4", 3, 3, "Practical recipes for keyboard navigation, ARIA patterns, and inclusive UI."),
        CreateBook("Release It!", "Michael T. Nygard", "978-1680502398", "Systems & Operations", 2018, "Floor 2 · Aisle B6", 4, 3, "Stability patterns, circuit breakers, and production readiness for distributed apps.")
    ];

    private static Book CreateBook(
        string title,
        string author,
        string isbn,
        string category,
        int publishedYear,
        string shelfLocation,
        int totalCopies,
        int availableCopies,
        string summary)
    {
        var book = new Book
        {
            Title = title,
            Author = author,
            Isbn = isbn,
            Category = category,
            PublishedYear = publishedYear,
            ShelfLocation = shelfLocation,
            Summary = summary
        };
        book.SetCopies(totalCopies, availableCopies);
        return book;
    }
}

public sealed record SeedSummary(int UsersAdded, int BooksAdded);
