using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Manages student borrow requests ("My Books" and fines), librarian approvals/rejections, and active-loan returns.
/// </summary>
[Authorize]
public class BorrowingsController : Controller
{
    private readonly IBorrowService _borrowService;
    private readonly IReturnAndFineService _returnAndFineService;
    private readonly IWebHostEnvironment _environment;

    public BorrowingsController(
        IBorrowService borrowService,
        IReturnAndFineService returnAndFineService,
        IWebHostEnvironment environment)
    {
        _borrowService = borrowService;
        _returnAndFineService = returnAndFineService;
        _environment = environment;
    }

    [HttpGet]
    [Authorize(Roles = nameof(UserRole.Student))]
    public async Task<IActionResult> MyBooks(CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var items = await _borrowService.GetStudentBorrowingsAsync(studentId, cancellationToken: cancellationToken);
        var fines = await _returnAndFineService.GetStudentFinesAsync(studentId, cancellationToken);

        var activeOrPending = items.Count(i =>
            i.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved);

        var model = new MyBooksViewModel
        {
            ActiveOrPendingCount = activeOrPending,
            MaxAllowed = IBorrowService.MaxActiveOrPendingRequests,
            CurrentOverdueTotalKes = items
                .Where(i => i.Status == BorrowRequestStatus.Approved)
                .Sum(i => i.AccruedOverdueAmountKes),
            UnpaidFinesTotalKes = fines.Where(f => !f.IsSettled).Sum(f => f.Amount),
            Items = items.Select(MapToRow).ToList(),
            Fines = fines.Select(MapFineToRow).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [ActionName("Request")]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestBorrow(string bookId, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _borrowService.RequestBorrowAsync(studentId, bookId, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BookError"] = result.ErrorMessage ?? "Unable to submit borrow request.";
            return RedirectToAction("Details", "Books", new { id = bookId });
        }

        TempData["BorrowSuccess"] = "Your borrow request has been submitted and is pending librarian approval.";
        return RedirectToAction(nameof(MyBooks));
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(string id, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _borrowService.CancelRequestAsync(id, studentId, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to cancel request.";
        }
        else
        {
            TempData["BorrowSuccess"] = "Your pending borrow request was cancelled.";
        }

        return RedirectToAction(nameof(MyBooks));
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> Pending(CancellationToken cancellationToken = default)
    {
        var items = await _borrowService.GetPendingRequestsAsync(cancellationToken: cancellationToken);

        var model = new PendingRequestsViewModel
        {
            Items = items.Select(MapToRow).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(string id, CancellationToken cancellationToken = default)
    {
        var librarianId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _borrowService.ApproveRequestAsync(id, librarianId, cancellationToken: cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to approve borrow request.";
        }
        else
        {
            var dueEat = TimeZoneHelper.FormatEastAfrica(result.Data.DueDateUtc, "MMM dd, yyyy HH:mm");
            TempData["BorrowSuccess"] = $"Borrow request approved. Due date set to {dueEat}.";
        }

        return RedirectToAction(nameof(Pending));
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reject(string id, string reason, CancellationToken cancellationToken = default)
    {
        var librarianId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _borrowService.RejectRequestAsync(id, librarianId, reason, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to reject borrow request.";
        }
        else
        {
            TempData["BorrowSuccess"] = "Borrow request rejected with reason recorded.";
        }

        return RedirectToAction(nameof(Pending));
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> ActiveLoans(string? query = null, CancellationToken cancellationToken = default)
    {
        var items = await _returnAndFineService.SearchActiveLoansAsync(query, cancellationToken);

        var model = new ActiveLoansViewModel
        {
            Query = query,
            IsDevelopment = _environment.IsDevelopment(),
            Items = items.Select(MapToRow).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Return(string id, string? query = null, CancellationToken cancellationToken = default)
    {
        var librarianId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.ReturnBookAsync(id, librarianId, cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to record book return.";
        }
        else if (result.Data.CreatedFine is not null)
        {
            var fine = result.Data.CreatedFine;
            TempData["BorrowSuccess"] =
                $"Return recorded ({result.Data.DaysLateEat} day(s) late). Issued fine of {fine.Currency} {fine.Amount:N2}.";
        }
        else
        {
            TempData["BorrowSuccess"] = "Book returned on time. Available copies updated.";
        }

        return RedirectToAction(nameof(ActiveLoans), new { query });
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExtendDueDate(
        string id,
        int extensionDays,
        string reason,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var librarianId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.ExtendDueDateAsync(id, extensionDays, reason, librarianId, cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to extend due date.";
        }
        else
        {
            var newDueEat = TimeZoneHelper.FormatEastAfrica(result.Data.DueDateUtc, "MMM dd, yyyy HH:mm");
            TempData["BorrowSuccess"] = $"Extended due date by {extensionDays} day(s) to {newDueEat}.";
        }

        return RedirectToAction(nameof(ActiveLoans), new { query });
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SimulateOverdue(
        string id,
        int daysPastDue = 3,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        if (!_environment.IsDevelopment())
        {
            return NotFound();
        }

        var result = await _returnAndFineService.MakeLoanOverdueForDevelopmentAsync(id, daysPastDue, cancellationToken);
        if (!result.Succeeded)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to shift due date.";
        }
        else
        {
            TempData["BorrowSuccess"] = $"Development test helper shifted due date {daysPastDue} day(s) into the past and ran overdue check.";
        }

        return RedirectToAction(nameof(ActiveLoans), new { query });
    }

    private AlertBannerViewModel? ReadTempNotice()
    {
        if (TempData?["BorrowSuccess"] is string successMsg)
        {
            return new AlertBannerViewModel { Tone = "success", Title = "Success", Message = successMsg };
        }

        if (TempData?["BorrowError"] is string errorMsg)
        {
            return new AlertBannerViewModel { Tone = "danger", Title = "Action Blocked", Message = errorMsg };
        }

        return null;
    }

    private static BorrowRequestRowViewModel MapToRow(BorrowRequestSummary s)
    {
        var displayStatus = s.IsOverdue
            ? BorrowStatus.Overdue
            : s.Status switch
            {
                BorrowRequestStatus.Approved => BorrowStatus.Approved,
                BorrowRequestStatus.Rejected => BorrowStatus.Rejected,
                BorrowRequestStatus.Returned => BorrowStatus.Returned,
                BorrowRequestStatus.Cancelled => BorrowStatus.Cancelled,
                _ => BorrowStatus.Pending
            };

        return new BorrowRequestRowViewModel
        {
            Id = s.Id,
            BookId = s.BookId,
            BookTitle = s.BookTitle,
            BookAuthor = s.BookAuthor,
            BookIsbn = s.BookIsbn,
            BookAvailableCopies = s.BookAvailableCopies,
            BookTotalCopies = s.BookTotalCopies,
            StudentName = s.StudentName,
            StudentEmail = s.StudentEmail,
            DisplayStatus = displayStatus,
            CanCancel = s.Status == BorrowRequestStatus.Pending,
            DaysLateEat = s.DaysLateEat,
            AccruedOverdueAmountKes = s.AccruedOverdueAmountKes,
            RequestedAtEat = TimeZoneHelper.FormatEastAfrica(s.RequestDateUtc),
            BorrowedAtEat = TimeZoneHelper.FormatEastAfrica(s.BorrowDateUtc),
            DueAtEat = TimeZoneHelper.FormatEastAfrica(s.DueDateUtc),
            ReturnedAtEat = TimeZoneHelper.FormatEastAfrica(s.ReturnDateUtc),
            RejectionReason = s.RejectionReason,
            ExtensionCount = s.ExtensionCount,
            ExtensionReason = s.ExtensionReason,
            ExtendedAtEat = TimeZoneHelper.FormatEastAfrica(s.ExtendedAtUtc),
            HasUnpaidFine = s.HasUnpaidFine,
            ReservationId = s.ReservationId,
            CanExtend = s.Status == BorrowRequestStatus.Approved
                && !s.IsOverdue
                && s.DaysLateEat == 0
                && s.ExtensionCount == 0
                && !s.HasUnpaidFine
        };
    }

    internal static FineRowViewModel MapFineToRow(FineSummary f)
    {
        var settledAt = f.IsWaived ? f.WaivedAtUtc : f.PaidAtUtc;
        return new FineRowViewModel
        {
            Id = f.Id,
            BorrowRequestId = f.BorrowRequestId,
            BookTitle = f.BookTitle,
            StudentName = f.StudentName,
            StudentEmail = f.StudentEmail,
            Amount = f.Amount,
            Currency = f.Currency,
            Reason = f.Reason,
            IsPaid = f.IsPaid,
            IsWaived = f.IsWaived,
            IsSettled = f.IsSettled,
            IssuedAtEat = TimeZoneHelper.FormatEastAfrica(f.IssuedAtUtc),
            SettledAtEat = TimeZoneHelper.FormatEastAfrica(settledAt),
            WaiveReason = f.WaiveReason
        };
    }
}
