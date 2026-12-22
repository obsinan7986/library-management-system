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
    private readonly IDigitalResourceService? _digitalResourceService;
    private readonly TimeProvider _timeProvider;

    public BorrowingsController(
        IBorrowService borrowService,
        IReturnAndFineService returnAndFineService,
        IWebHostEnvironment environment,
        IDigitalResourceService? digitalResourceService = null,
        TimeProvider? timeProvider = null)
    {
        _borrowService = borrowService;
        _returnAndFineService = returnAndFineService;
        _environment = environment;
        _digitalResourceService = digitalResourceService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    [HttpGet]
    [Authorize(Roles = nameof(UserRole.Student))]
    public async Task<IActionResult> MyBooks(CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var items = await _borrowService.GetStudentBorrowingsAsync(studentId, cancellationToken: cancellationToken);
        var fines = await _returnAndFineService.GetStudentFinesAsync(studentId, cancellationToken);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var currentLoans = items
            .Where(i => (i.Status == BorrowRequestStatus.Approved || i.Status == BorrowRequestStatus.ReturnRequested)
                && i.ReturnDateUtc is null)
            .OrderBy(i => i.DueDateUtc ?? DateTime.MaxValue)
            .ToList();

        var pendingRequests = items
            .Where(i => i.Status == BorrowRequestStatus.Pending)
            .OrderByDescending(i => i.RequestDateUtc)
            .ToList();

        var activeOrPending = currentLoans.Count + pendingRequests.Count;

        var resourcesByBook = new Dictionary<string, IReadOnlyList<MyBookDigitalActionViewModel>>(StringComparer.Ordinal);
        if (_digitalResourceService is not null)
        {
            foreach (var bookId in currentLoans.Select(l => l.BookId).Distinct(StringComparer.Ordinal))
            {
                var bookResources = await _digitalResourceService.GetForBookAsync(bookId, cancellationToken);
                resourcesByBook[bookId] = bookResources
                    .Where(r => r.Kind == DigitalResourceKind.File)
                    .Select(r =>
                    {
                        var ext = string.IsNullOrWhiteSpace(r.DetectedExtension)
                            ? "FILE"
                            : r.DetectedExtension.TrimStart('.').ToUpperInvariant();
                        return new MyBookDigitalActionViewModel
                        {
                            ResourceId = r.Id,
                            Title = r.Title,
                            ExtensionLabel = ext,
                            IsPdf = string.Equals(r.DetectedExtension, ".pdf", StringComparison.OrdinalIgnoreCase),
                            IsLink = false
                        };
                    })
                    .ToList();
            }
        }

        var currentLoanRows = currentLoans
            .Select(loan => MapCurrentLoanRow(loan, utcNow, resourcesByBook.GetValueOrDefault(loan.BookId) ?? Array.Empty<MyBookDigitalActionViewModel>()))
            .ToList();

        var model = new MyBooksViewModel
        {
            ActiveOrPendingCount = activeOrPending,
            MaxAllowed = IBorrowService.MaxActiveOrPendingRequests,
            CurrentOverdueTotalKes = currentLoans.Sum(i => i.AccruedOverdueAmountKes),
            UnpaidFinesTotalKes = fines.Where(f => !f.IsSettled).Sum(f => f.Amount),
            Items = currentLoanRows,
            PendingRequests = pendingRequests.Select(MapToRow).ToList(),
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

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RequestReturn(string id, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.RequestStudentReturnAsync(id, studentId, cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to process book return.";
        }
        else if (result.Data.ReturnedImmediately)
        {
            if (result.Data.CreatedFine is { } fine)
            {
                TempData["BorrowSuccess"] =
                    $"Digital loan returned immediately ({result.Data.DaysLateEat} day(s) late). Access ended and fine of {fine.Currency} {fine.Amount:N2} issued.";
            }
            else
            {
                TempData["BorrowSuccess"] = "Digital loan returned immediately. Digital reading access has ended.";
            }
        }
        else
        {
            TempData["BorrowSuccess"] =
                "Return request submitted. Please hand the physical copy to a librarian for confirmation.";
        }

        return RedirectToAction(nameof(MyBooks));
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelReturnRequest(string id, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.CancelStudentReturnRequestAsync(id, studentId, cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to cancel return request.";
        }
        else
        {
            TempData["BorrowSuccess"] = "Your return request was cancelled and the loan remains active.";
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

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> ReturnRequests(string? query = null, CancellationToken cancellationToken = default)
    {
        var items = await _returnAndFineService.SearchReturnRequestsAsync(query, cancellationToken);

        var model = new ReturnRequestsViewModel
        {
            Query = query,
            Items = items.Select(MapToRow).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmReturnRequest(string id, string? query = null, CancellationToken cancellationToken = default)
    {
        var librarianId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.ConfirmReturnRequestAsync(id, librarianId, cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BorrowError"] = result.ErrorMessage ?? "Unable to confirm physical return receipt.";
        }
        else if (result.Data.CreatedFine is { } fine)
        {
            TempData["BorrowSuccess"] =
                $"Physical return confirmed ({result.Data.DaysLateEat} day(s) late based on student return date). Issued fine of {fine.Currency} {fine.Amount:N2}.";
        }
        else
        {
            TempData["BorrowSuccess"] = "Physical return receipt confirmed. Book copy status updated.";
        }

        return RedirectToAction(nameof(ReturnRequests), new { query });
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

    private static BorrowRequestRowViewModel MapCurrentLoanRow(
        BorrowRequestSummary summary,
        DateTime utcNow,
        IReadOnlyList<MyBookDigitalActionViewModel> openResources)
    {
        var row = MapToRow(summary);
        row.OpenResources = openResources;

        if (summary.DueDateUtc is DateTime dueUtc)
        {
            if (utcNow > dueUtc)
            {
                var daysPast = Math.Max(1, TimeZoneHelper.CalculateDaysLateEat(dueUtc, utcNow));
                row.DaysRemainingEat = -daysPast;
                row.DaysLeftLabel = $"{daysPast} day(s) past due";
            }
            else
            {
                var daysRemaining = TimeZoneHelper.ToEastAfricaDate(dueUtc).DayNumber - TimeZoneHelper.ToEastAfricaDate(utcNow).DayNumber;
                row.DaysRemainingEat = Math.Max(0, daysRemaining);
                row.DaysLeftLabel = daysRemaining switch
                {
                    > 1 => $"{daysRemaining} days left",
                    1 => "1 day left",
                    _ => "Due today"
                };
            }
        }

        return row;
    }

    private static BorrowRequestRowViewModel MapToRow(BorrowRequestSummary s)
    {
        var displayStatus = s.Status == BorrowRequestStatus.ReturnRequested
            ? BorrowStatus.ReturnRequested
            : s.IsOverdue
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
            CanRequestReturn = s.Status == BorrowRequestStatus.Approved,
            CanCancelReturnRequest = s.Status == BorrowRequestStatus.ReturnRequested,
            IsDigitalLoan = s.IsDigitalLoan,
            DaysLateEat = s.DaysLateEat,
            AccruedOverdueAmountKes = s.AccruedOverdueAmountKes,
            RequestedAtEat = TimeZoneHelper.FormatEastAfrica(s.RequestDateUtc),
            BorrowedAtEat = TimeZoneHelper.FormatEastAfrica(s.BorrowDateUtc),
            DueAtEat = TimeZoneHelper.FormatEastAfrica(s.DueDateUtc),
            ReturnRequestedAtEat = TimeZoneHelper.FormatEastAfrica(s.ReturnRequestedAtUtc),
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
