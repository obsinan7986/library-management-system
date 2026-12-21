using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Tests;

public class Part2PagesAndSampleDataTests
{
    [Fact]
    public void SampleBorrowRecords_IncludeAllFiveStatuses()
    {
        var statuses = SampleLibraryData.BorrowRecords.Select(r => r.Status).Distinct().ToHashSet();

        Assert.Contains(BorrowStatus.Pending, statuses);
        Assert.Contains(BorrowStatus.Approved, statuses);
        Assert.Contains(BorrowStatus.Rejected, statuses);
        Assert.Contains(BorrowStatus.Returned, statuses);
        Assert.Contains(BorrowStatus.Overdue, statuses);
    }

    [Fact]
    public async Task BooksController_Index_FiltersByQueryAndAvailability()
    {
        var controller = new BooksController(new StubBookService(), new StubCoverImageService());

        var result = Assert.IsType<ViewResult>(await controller.Index(query: "Kleppmann", availability: "available"));
        var model = Assert.IsType<BookListViewModel>(result.Model);

        Assert.Single(model.Books);
        Assert.Equal("bk-101", model.Books[0].Id);
    }

    [Fact]
    public async Task BooksController_Details_ReturnsNotFoundForUnknownBook()
    {
        var controller = new BooksController(new StubBookService(), new StubCoverImageService());

        Assert.IsType<NotFoundResult>(await controller.Details("unknown-id"));
    }

    [Fact]
    public async Task BooksController_Details_ReturnsBookWithDefaultCoverWhenNoneUploaded()
    {
        var controller = new BooksController(new StubBookService(), new StubCoverImageService());

        var result = Assert.IsType<ViewResult>(await controller.Details("bk-101"));
        var model = Assert.IsType<BookDetailsViewModel>(result.Model);

        Assert.Equal("bk-101", model.Book.Id);
        Assert.Equal(ICoverImageService.DefaultCoverPath, model.Book.CoverImagePath);
    }

    [Fact]
    public async Task AccountController_PostInvalidLoginAndDuplicateRegister_ReturnValidationOrNotice()
    {
        var controller = new AccountController(new StubAuthService());

        var loginResult = Assert.IsType<ViewResult>(await controller.Login(new LoginViewModel
        {
            Email = "unknown@library.local",
            Password = "WrongPassword123"
        }, CancellationToken.None));
        var loginModel = Assert.IsType<LoginViewModel>(loginResult.Model);
        Assert.NotNull(loginModel.PreviewNotice);

        var registerResult = Assert.IsType<ViewResult>(await controller.Register(new RegisterViewModel
        {
            FullName = "Maya Patel",
            Email = "duplicate@library.local",
            Department = "CS",
            Password = "Password123!",
            ConfirmPassword = "Password123!"
        }, CancellationToken.None));
        var registerModel = Assert.IsType<RegisterViewModel>(registerResult.Model);
        Assert.NotNull(registerModel.PreviewNotice);
    }

    private sealed class StubAuthService : IAuthService
    {
        public Task<ServiceResult<User>> RegisterStudentAsync(string fullName, string email, string department, string password, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<User>.Fail("Duplicate email."));

        public Task<AuthResult> AuthenticateAsync(string email, string password, DateTime? utcNow = null, CancellationToken cancellationToken = default)
            => Task.FromResult(AuthResult.Fail(AuthService.InvalidCredentialsMessage));

        public Task<ServiceResult> ChangePasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult.Success());

        public Task<ServiceResult<User>> UpdateProfileAsync(string userId, string fullName, string department, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<User>.Fail("Not found"));

        public Task<User?> GetUserByIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<User?>(null);
    }

    [Fact]
    public async Task DashboardController_ReturnsAllThreeRoleDashboards()
    {
        var controller = new DashboardController(new StubDashboardAndReportService())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "user-1")],
                        "TestAuth"))
                }
            }
        };

        var studentResult = Assert.IsType<ViewResult>(await controller.Student());
        Assert.IsType<StudentDashboardViewModel>(studentResult.Model);

        var librarianResult = Assert.IsType<ViewResult>(await controller.Librarian());
        Assert.IsType<LibrarianDashboardViewModel>(librarianResult.Model);

        var adminResult = Assert.IsType<ViewResult>(await controller.Admin());
        Assert.IsType<AdminDashboardViewModel>(adminResult.Model);
    }

    private sealed class StubCoverImageService : ICoverImageService
    {
        public Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<string>.Success(ICoverImageService.DefaultCoverPath));

        public void DeleteCoverIfUploaded(string? coverImagePath) { }
    }

    private sealed class StubBookService : IBookService
    {
        private readonly Book _sampleBook = new()
        {
            Id = "bk-101",
            Title = "Designing Data-Intensive Applications",
            Author = "Martin Kleppmann",
            Isbn = "978-1449373320",
            Category = "Distributed Systems",
            PublishedYear = 2017,
            TotalCopies = 6,
            AvailableCopies = 3
        };

        public Task<PagedResult<Book>> SearchBooksAsync(string? query, string? category, bool? onlyAvailable, bool includeArchived, BookSortOption sortBy, int page, int pageSize = 9, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<Book>([_sampleBook], 1, 1, pageSize));

        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(["Distributed Systems"]);

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(id == "bk-101" ? _sampleBook : null);

        public Task<ServiceResult<Book>> CreateBookAsync(BookUpsertInput input, string actingUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<Book>.Success(_sampleBook));

        public Task<ServiceResult<Book>> UpdateBookAsync(string id, BookUpsertInput input, string actingUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<Book>.Success(_sampleBook));

        public Task<ServiceResult<Book>> ArchiveBookAsync(string id, string actingUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<Book>.Success(_sampleBook));

        public Task<ServiceResult<Book>> RestoreBookAsync(string id, string actingUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(ServiceResult<Book>.Success(_sampleBook));
    }

    private sealed class StubDashboardAndReportService : IDashboardAndReportService
    {
        public Task<StudentDashboardViewModel> GetStudentDashboardAsync(string studentUserId, CancellationToken cancellationToken = default)
            => Task.FromResult(new StudentDashboardViewModel());

        public Task<LibrarianDashboardViewModel> GetLibrarianDashboardAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new LibrarianDashboardViewModel());

        public Task<AdminDashboardViewModel> GetAdminDashboardAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AdminDashboardViewModel());

        public Task<BorrowingHistoryPageViewModel> GetBorrowingHistoryAsync(string currentUserId, bool isStaff, DateOnly? fromDate, DateOnly? toDate, string? statusFilter, string? query, int page = 1, int pageSize = 10, CancellationToken cancellationToken = default)
            => Task.FromResult(new BorrowingHistoryPageViewModel());

        public Task<ReportsPageViewModel> GetReportAsync(ReportTab tab, DateOnly? fromDate, DateOnly? toDate, string? statusFilter, CancellationToken cancellationToken = default)
            => Task.FromResult(new ReportsPageViewModel());

        public Task<(byte[] Content, string FileName)> ExportReportCsvAsync(ReportTab tab, DateOnly? fromDate, DateOnly? toDate, string? statusFilter, CancellationToken cancellationToken = default)
            => Task.FromResult((Array.Empty<byte>(), "report.csv"));
    }
}
