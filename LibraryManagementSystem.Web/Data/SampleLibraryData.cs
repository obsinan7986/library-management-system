using LibraryManagementSystem.Web.ViewModels;

namespace LibraryManagementSystem.Web.Data;

/// <summary>
/// In-memory sample data for Part 2 UI design preview. No database queries are performed here.
/// </summary>
public static class SampleLibraryData
{
    public static IReadOnlyList<BookCardViewModel> Books { get; } =
    [
        new BookCardViewModel
        {
            Id = "bk-101",
            Title = "Designing Data-Intensive Applications",
            Author = "Martin Kleppmann",
            Category = "Distributed Systems",
            Isbn = "978-1449373320",
            PublishedYear = 2017,
            TotalCopies = 6,
            AvailableCopies = 3,
            ShelfLocation = "Floor 2 · Aisle B4",
            CoverAccent = "#312e81",
            Summary = "A practical guide to the principles behind reliable, scalable, and maintainable distributed data systems, event logs, and storage engines."
        },
        new BookCardViewModel
        {
            Id = "bk-102",
            Title = "Clean Architecture",
            Author = "Robert C. Martin",
            Category = "Software Engineering",
            Isbn = "978-0134494166",
            PublishedYear = 2017,
            TotalCopies = 5,
            AvailableCopies = 2,
            ShelfLocation = "Floor 2 · Aisle A2",
            CoverAccent = "#3730a3",
            Summary = "Explores component boundaries, dependency inversion, and maintainable application structure across enterprise web platforms."
        },
        new BookCardViewModel
        {
            Id = "bk-103",
            Title = "Domain-Driven Design",
            Author = "Eric Evans",
            Category = "Software Engineering",
            Isbn = "978-0321125215",
            PublishedYear = 2003,
            TotalCopies = 4,
            AvailableCopies = 0,
            ShelfLocation = "Floor 2 · Aisle A3",
            CoverAccent = "#1e3a8a",
            Summary = "Introduces ubiquitous language, bounded contexts, aggregates, and domain events for modeling complex business domains."
        },
        new BookCardViewModel
        {
            Id = "bk-104",
            Title = "MongoDB: The Definitive Guide",
            Author = "Shannon Bradshaw",
            Category = "Databases",
            Isbn = "978-1491954461",
            PublishedYear = 2019,
            TotalCopies = 4,
            AvailableCopies = 4,
            ShelfLocation = "Floor 1 · Aisle D1",
            CoverAccent = "#0f766e",
            Summary = "Covers document modeling, indexing strategies, aggregation pipelines, and replication clusters for modern MongoDB applications."
        },
        new BookCardViewModel
        {
            Id = "bk-105",
            Title = "ASP.NET Core in Action",
            Author = "Andrew Lock",
            Category = "Web Development",
            Isbn = "978-1633439979",
            PublishedYear = 2023,
            TotalCopies = 7,
            AvailableCopies = 5,
            ShelfLocation = "Floor 1 · Aisle C5",
            CoverAccent = "#4338ca",
            Summary = "Comprehensive coverage of ASP.NET Core MVC, dependency injection, configuration, middleware pipelines, and testing."
        },
        new BookCardViewModel
        {
            Id = "bk-106",
            Title = "Don't Make Me Think",
            Author = "Steve Krug",
            Category = "UI & Accessibility",
            Isbn = "978-0321965516",
            PublishedYear = 2014,
            TotalCopies = 3,
            AvailableCopies = 1,
            ShelfLocation = "Floor 3 · Aisle E2",
            CoverAccent = "#4f46e5",
            Summary = "A timeless handbook on intuitive navigation, scannable layouts, accessible forms, and human-friendly web usability."
        }
    ];

    public static IReadOnlyList<BorrowRecordViewModel> BorrowRecords { get; } =
    [
        new BorrowRecordViewModel
        {
            Id = "br-2041",
            BookId = "bk-101",
            BookTitle = "Designing Data-Intensive Applications",
            BookAuthor = "Martin Kleppmann",
            BorrowerName = "Maya Patel",
            BorrowerRole = "Student",
            RequestedDate = new DateOnly(2026, 12, 15),
            DueDate = new DateOnly(2026, 12, 29),
            Status = BorrowStatus.Pending
        },
        new BorrowRecordViewModel
        {
            Id = "br-2038",
            BookId = "bk-102",
            BookTitle = "Clean Architecture",
            BookAuthor = "Robert C. Martin",
            BorrowerName = "Daniel Kim",
            BorrowerRole = "Student",
            RequestedDate = new DateOnly(2026, 12, 10),
            DueDate = new DateOnly(2026, 12, 24),
            Status = BorrowStatus.Approved
        },
        new BorrowRecordViewModel
        {
            Id = "br-2034",
            BookId = "bk-103",
            BookTitle = "Domain-Driven Design",
            BookAuthor = "Eric Evans",
            BorrowerName = "Sofia Alvarez",
            BorrowerRole = "Student",
            RequestedDate = new DateOnly(2026, 11, 20),
            DueDate = new DateOnly(2026, 12, 04),
            Status = BorrowStatus.Overdue
        },
        new BorrowRecordViewModel
        {
            Id = "br-2029",
            BookId = "bk-105",
            BookTitle = "ASP.NET Core in Action",
            BookAuthor = "Andrew Lock",
            BorrowerName = "Maya Patel",
            BorrowerRole = "Student",
            RequestedDate = new DateOnly(2026, 11, 25),
            DueDate = new DateOnly(2026, 12, 09),
            Status = BorrowStatus.Returned
        },
        new BorrowRecordViewModel
        {
            Id = "br-2025",
            BookId = "bk-103",
            BookTitle = "Domain-Driven Design",
            BookAuthor = "Eric Evans",
            BorrowerName = "Liam O'Connor",
            BorrowerRole = "Student",
            RequestedDate = new DateOnly(2026, 12, 12),
            DueDate = null,
            Status = BorrowStatus.Rejected
        },
        new BorrowRecordViewModel
        {
            Id = "br-2021",
            BookId = "bk-104",
            BookTitle = "MongoDB: The Definitive Guide",
            BookAuthor = "Shannon Bradshaw",
            BorrowerName = "Maya Patel",
            BorrowerRole = "Student",
            RequestedDate = new DateOnly(2026, 12, 11),
            DueDate = new DateOnly(2026, 12, 25),
            Status = BorrowStatus.Approved
        }
    ];

    public static IReadOnlyList<SampleUserViewModel> Users { get; } =
    [
        new SampleUserViewModel
        {
            Name = "Maya Patel",
            Email = "maya.patel@campus.edu",
            Role = "Student",
            Department = "Computer Science",
            AccountState = "Active"
        },
        new SampleUserViewModel
        {
            Name = "Elena Vance",
            Email = "elena.vance@library.org",
            Role = "Librarian",
            Department = "Circulation Desk",
            AccountState = "Active"
        },
        new SampleUserViewModel
        {
            Name = "Marcus Reid",
            Email = "marcus.reid@library.org",
            Role = "Admin",
            Department = "Systems & Audit",
            AccountState = "Active"
        },
        new SampleUserViewModel
        {
            Name = "Sofia Alvarez",
            Email = "sofia.alvarez@campus.edu",
            Role = "Student",
            Department = "Information Systems",
            AccountState = "Overdue Hold"
        }
    ];

    public static IReadOnlyList<string> GetCategories()
    {
        return Books
            .Select(b => b.Category)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c)
            .ToList();
    }

    public static IReadOnlyList<BookCardViewModel> FilterBooks(string? query, string? category, string? availability)
    {
        IEnumerable<BookCardViewModel> items = Books;

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            items = items.Where(b =>
                b.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                b.Author.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                b.Isbn.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                b.Category.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(category))
        {
            items = items.Where(b => string.Equals(b.Category, category, StringComparison.OrdinalIgnoreCase));
        }

        if (string.Equals(availability, "available", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(b => b.IsAvailable);
        }
        else if (string.Equals(availability, "unavailable", StringComparison.OrdinalIgnoreCase))
        {
            items = items.Where(b => !b.IsAvailable);
        }

        return items.ToList();
    }

    public static BookCardViewModel? FindBookById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return Books.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}
