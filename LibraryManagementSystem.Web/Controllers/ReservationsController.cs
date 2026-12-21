using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Manages student reservations ("My Reservations" and history), fulfillment, cancellations, and librarian book queue views.
/// </summary>
[Authorize]
public class ReservationsController : Controller
{
    private readonly IReservationService _reservationService;
    private readonly IOptions<ReservationSettings> _reservationSettings;

    public ReservationsController(
        IReservationService reservationService,
        IOptions<ReservationSettings>? reservationSettings = null)
    {
        _reservationService = reservationService;
        _reservationSettings = reservationSettings ?? Options.Create(new ReservationSettings());
    }

    [HttpGet]
    [Authorize(Roles = nameof(UserRole.Student))]
    public async Task<IActionResult> MyReservations(CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var all = await _reservationService.GetStudentReservationsAsync(studentId, cancellationToken);

        var active = all
            .Where(r => r.Status is ReservationStatus.Ready or ReservationStatus.Waiting)
            .Select(MapToRow)
            .ToList();

        var history = all
            .Where(r => r.Status is not (ReservationStatus.Ready or ReservationStatus.Waiting))
            .Select(MapToRow)
            .ToList();

        var maxAllowed = _reservationSettings.Value.MaxActiveReservations > 0
            ? _reservationSettings.Value.MaxActiveReservations
            : IReservationService.DefaultMaxActiveReservations;

        var holdHours = _reservationSettings.Value.HoldDurationHours > 0
            ? _reservationSettings.Value.HoldDurationHours
            : IReservationService.DefaultHoldDurationHours;

        var model = new MyReservationsViewModel
        {
            ActiveCount = active.Count,
            MaxAllowed = maxAllowed,
            HoldDurationHours = holdHours,
            ActiveReservations = active,
            HistoryReservations = history,
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string bookId, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _reservationService.CreateReservationAsync(studentId, bookId, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BookError"] = result.ErrorMessage ?? "Unable to reserve this book.";
            return RedirectToAction("Details", "Books", new { id = bookId });
        }

        TempData["ReservationSuccess"] = "Book reserved! We will notify you as soon as a copy is held for you.";
        return RedirectToAction(nameof(MyReservations));
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(string id, string? returnToBookId = null, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _reservationService.CancelReservationAsync(id, studentId, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            if (!string.IsNullOrWhiteSpace(returnToBookId))
            {
                TempData["BookError"] = result.ErrorMessage ?? "Unable to cancel reservation.";
                return RedirectToAction("Details", "Books", new { id = returnToBookId });
            }

            TempData["ReservationError"] = result.ErrorMessage ?? "Unable to cancel reservation.";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(returnToBookId))
            {
                TempData["BookSuccess"] = "Your reservation was cancelled.";
                return RedirectToAction("Details", "Books", new { id = returnToBookId });
            }

            TempData["ReservationSuccess"] = "Your reservation was cancelled.";
        }

        return RedirectToAction(nameof(MyReservations));
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Student))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Fulfill(string id, string? returnToBookId = null, CancellationToken cancellationToken = default)
    {
        var studentId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _reservationService.FulfillReservationAsync(id, studentId, cancellationToken: cancellationToken);

        if (!result.Succeeded)
        {
            if (!string.IsNullOrWhiteSpace(returnToBookId))
            {
                TempData["BookError"] = result.ErrorMessage ?? "Unable to borrow reserved book.";
                return RedirectToAction("Details", "Books", new { id = returnToBookId });
            }

            TempData["ReservationError"] = result.ErrorMessage ?? "Unable to borrow reserved book.";
            return RedirectToAction(nameof(MyReservations));
        }

        TempData["BorrowSuccess"] =
            "Your reserved copy has been converted into a borrow request and is pending librarian approval.";
        return RedirectToAction("MyBooks", "Borrowings");
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> Queues(CancellationToken cancellationToken = default)
    {
        var overviews = await _reservationService.GetQueueOverviewsAsync(cancellationToken);

        var model = new ReservationQueuesViewModel
        {
            TotalReadyHolds = overviews.Sum(o => o.ReadyCount),
            TotalWaitingEntries = overviews.Sum(o => o.WaitingCount),
            Queues = overviews.Select(o => new ReservationQueueOverviewItemViewModel
            {
                BookId = o.BookId,
                BookTitle = o.BookTitle,
                BookAuthor = o.BookAuthor,
                BookIsbn = o.BookIsbn,
                AvailableCopies = o.AvailableCopies,
                HeldCopies = o.HeldCopies,
                TotalCopies = o.TotalCopies,
                ReadyCount = o.ReadyCount,
                WaitingCount = o.WaitingCount,
                EarliestExpiryEat = TimeZoneHelper.FormatEastAfrica(o.EarliestExpiryUtc)
            }).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> Queue(string bookId, CancellationToken cancellationToken = default)
    {
        var queue = await _reservationService.GetBookQueueAsync(bookId, cancellationToken);
        if (queue is null)
        {
            return NotFound();
        }

        var model = new BookReservationQueueViewModel
        {
            BookId = queue.Book.Id,
            BookTitle = queue.Book.Title,
            BookAuthor = queue.Book.Author,
            BookIsbn = queue.Book.Isbn,
            AvailableCopies = queue.Book.AvailableCopies,
            HeldCopies = queue.Book.HeldCopies,
            TotalCopies = queue.Book.TotalCopies,
            IsArchived = queue.Book.IsArchived,
            ReadyHolds = queue.ReadyHolds.Select(MapToRow).ToList(),
            WaitingQueue = queue.WaitingQueue.Select(MapToRow).ToList(),
            History = queue.History.Select(MapToRow).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    private AlertBannerViewModel? ReadTempNotice()
    {
        if (TempData?["ReservationSuccess"] is string successMsg)
        {
            return new AlertBannerViewModel { Tone = "success", Title = "Success", Message = successMsg };
        }

        if (TempData?["ReservationError"] is string errorMsg)
        {
            return new AlertBannerViewModel { Tone = "danger", Title = "Action Blocked", Message = errorMsg };
        }

        return null;
    }

    private static ReservationRowViewModel MapToRow(ReservationSummary s)
    {
        return new ReservationRowViewModel
        {
            Id = s.Id,
            BookId = s.BookId,
            BookTitle = s.BookTitle,
            BookAuthor = s.BookAuthor,
            BookIsbn = s.BookIsbn,
            BookAvailableCopies = s.BookAvailableCopies,
            BookHeldCopies = s.BookHeldCopies,
            BookTotalCopies = s.BookTotalCopies,
            StudentName = s.StudentName,
            StudentEmail = s.StudentEmail,
            Status = s.Status,
            QueuePosition = s.QueuePosition,
            CreatedAtEat = TimeZoneHelper.FormatEastAfrica(s.CreatedAtUtc),
            ReadyAtEat = TimeZoneHelper.FormatEastAfrica(s.ReadyAtUtc),
            ExpiresAtEat = TimeZoneHelper.FormatEastAfrica(s.ExpiresAtUtc),
            FulfilledAtEat = TimeZoneHelper.FormatEastAfrica(s.FulfilledAtUtc),
            FulfilledBorrowRequestId = s.FulfilledBorrowRequestId,
            CancelledAtEat = TimeZoneHelper.FormatEastAfrica(s.CancelledAtUtc),
            ExpiredAtEat = TimeZoneHelper.FormatEastAfrica(s.ExpiredAtUtc)
        };
    }
}
