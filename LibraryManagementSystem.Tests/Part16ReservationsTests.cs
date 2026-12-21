using System.Reflection;
using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;

namespace LibraryManagementSystem.Tests;

public class Part16ReservationsTests
{
    [Fact]
    public async Task CreateReservation_RequiresZeroAvailableCopies_StoresUtcDates_AndPublishesEventsLogAndNotification()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var student = await harness.AddStudentAsync("s1", "Maya Patel", "maya@campus.edu");
        var availableBook = await harness.AddBookAsync("b-avail", "Available Book", totalCopies: 2, availableCopies: 1);
        var zeroBook = await harness.AddBookAsync("b-zero", "Zero Copy Book", totalCopies: 1, availableCopies: 0);

        // Cannot reserve when copies are available.
        var rejected = await harness.ReservationService.CreateReservationAsync(student.Id, availableBook.Id);
        Assert.False(rejected.Succeeded);
        Assert.Contains("available", rejected.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Succeeds when zero copies are available.
        var created = await harness.ReservationService.CreateReservationAsync(student.Id, zeroBook.Id);
        Assert.True(created.Succeeded);
        Assert.Equal(ReservationStatus.Waiting, created.Data!.Status);
        Assert.Equal(DateTimeKind.Utc, created.Data.CreatedAtUtc.Kind);
        Assert.Null(created.Data.ReadyAtUtc);
        Assert.Null(created.Data.ExpiresAtUtc);

        // Event, activity log, and student notification created.
        var evt = Assert.Single(harness.TelemetryEvents, e => e == nameof(ReservationCreated));
        Assert.Equal(nameof(ReservationCreated), evt);

        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Contains(logs, l => l.Action == nameof(ReservationCreated) && l.EntityId == created.Data.Id);

        var notifs = await harness.NotificationService.GetForUserAsync(student.Id);
        var notif = Assert.Single(notifs, n => n.Title == "Book Reservation Confirmed");
        Assert.Equal("/Reservations/MyReservations", notif.LinkUrl);
        Assert.Contains("#1", notif.Message);
    }

    [Fact]
    public async Task CreateReservation_EnforcesNoDuplicateActive_NoBookStudentAlreadyHas_AndMaxThreeActive()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var student = await harness.AddStudentAsync("s1", "Maya Patel", "maya@campus.edu");

        var b1 = await harness.AddBookAsync("b1", "Book 1", 1, 0);
        var b2 = await harness.AddBookAsync("b2", "Book 2", 1, 0);
        var b3 = await harness.AddBookAsync("b3", "Book 3", 1, 0);
        var b4 = await harness.AddBookAsync("b4", "Book 4", 1, 0);
        var bOwned = await harness.AddBookAsync("b-owned", "Owned Book", 1, 0);

        // Student already has an approved loan for bOwned.
        await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            BookId = bOwned.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = start.UtcDateTime.AddDays(-1),
            DueDateUtc = start.UtcDateTime.AddDays(13)
        });
        var alreadyHas = await harness.ReservationService.CreateReservationAsync(student.Id, bOwned.Id);
        Assert.False(alreadyHas.Succeeded);

        // Student also cannot reserve a book with a Pending borrow request.
        var bPending = await harness.AddBookAsync("b-pend", "Pending Book", 1, 0);
        await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            BookId = bPending.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Pending,
            RequestDateUtc = start.UtcDateTime
        });
        Assert.False((await harness.ReservationService.CreateReservationAsync(student.Id, bPending.Id)).Succeeded);

        // First reservation succeeds; duplicate active for b1 fails.
        var r1 = await harness.ReservationService.CreateReservationAsync(student.Id, b1.Id);
        Assert.True(r1.Succeeded);
        Assert.False((await harness.ReservationService.CreateReservationAsync(student.Id, b1.Id)).Succeeded);

        // 2nd and 3rd succeed; 4th fails (max 3 active reservations).
        Assert.True((await harness.ReservationService.CreateReservationAsync(student.Id, b2.Id)).Succeeded);
        Assert.True((await harness.ReservationService.CreateReservationAsync(student.Id, b3.Id)).Succeeded);
        var fourth = await harness.ReservationService.CreateReservationAsync(student.Id, b4.Id);
        Assert.False(fourth.Succeeded);
        Assert.Contains("3", fourth.ErrorMessage!);

        // Cancelling r1 frees a slot and lets the student reserve b4 or re-reserve b1.
        Assert.True((await harness.ReservationService.CancelReservationAsync(r1.Data!.Id, student.Id)).Succeeded);
        Assert.True((await harness.ReservationService.CreateReservationAsync(student.Id, b4.Id)).Succeeded);
    }

    [Fact]
    public async Task CreateReservation_BlocksDeactivatedStudent_OverdueLoan_AndUnpaidFine()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var book = await harness.AddBookAsync("b1", "DDD", 1, 0);

        // Deactivated student
        var inactive = await harness.AddStudentAsync("s-inactive", "Inactive", "inactive@campus.edu", isActive: false);
        Assert.False((await harness.ReservationService.CreateReservationAsync(inactive.Id, book.Id)).Succeeded);

        // Overdue loan student
        var overdue = await harness.AddStudentAsync("s-overdue", "Overdue", "overdue@campus.edu");
        await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            BookId = ObjectId.GenerateNewId().ToString(),
            UserId = overdue.Id,
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = start.UtcDateTime.AddDays(-20),
            DueDateUtc = start.UtcDateTime.AddDays(-6)
        });
        Assert.False((await harness.ReservationService.CreateReservationAsync(overdue.Id, book.Id)).Succeeded);

        // Unpaid fine student
        var fined = await harness.AddStudentAsync("s-fined", "Fined", "fined@campus.edu");
        var fine = await harness.FineRepo.CreateAsync(new Fine
        {
            BorrowRequestId = ObjectId.GenerateNewId().ToString(),
            UserId = fined.Id,
            Amount = 40m,
            Reason = "Late return",
            IsPaid = false,
            IsWaived = false
        });
        Assert.False((await harness.ReservationService.CreateReservationAsync(fined.Id, book.Id)).Succeeded);

        // Settling fine unblocks reserving.
        Assert.True((await harness.ReturnAndFineService.MarkFinePaidAsync(fine.Id, "lib-1")).Succeeded);
        Assert.True((await harness.ReservationService.CreateReservationAsync(fined.Id, book.Id)).Succeeded);
    }

    [Fact]
    public async Task QueueOrder_IsFifo_AndReturnPromotesFirstWaitingWith48HourHold_BlockingOutsiderBorrow()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var holder = await harness.AddStudentAsync("s0", "Holder", "holder@campus.edu");
        var s1 = await harness.AddStudentAsync("s1", "First Student", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second Student", "second@campus.edu");
        var outsider = await harness.AddStudentAsync("s3", "Outsider", "outsider@campus.edu");
        var book = await harness.AddBookAsync("b1", "OSTEP", totalCopies: 1, availableCopies: 0);

        var loan = await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            BookId = book.Id,
            UserId = holder.Id,
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = start.UtcDateTime.AddDays(-5),
            DueDateUtc = start.UtcDateTime.AddDays(9)
        });

        var r1 = (await harness.ReservationService.CreateReservationAsync(s1.Id, book.Id, start.UtcDateTime)).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, book.Id, start.UtcDateTime.AddMinutes(1))).Data!;

        var state1 = await harness.ReservationService.GetStudentBookReservationStateAsync(s1.Id, book.Id);
        var state2 = await harness.ReservationService.GetStudentBookReservationStateAsync(s2.Id, book.Id);
        Assert.Equal(1, state1.QueuePosition);
        Assert.Equal(2, state2.QueuePosition);
        Assert.Equal(2, state1.WaitingCount);

        // Holder returns the book -> r1 becomes Ready with 48-hour hold, HeldCopies = 1, AvailableCopies = 0.
        var returnTime = start.AddHours(2);
        harness.Clock.Set(returnTime);
        var ret = await harness.ReturnAndFineService.ReturnBookAsync(loan.Id, "lib-1");
        Assert.True(ret.Succeeded);

        var storedR1 = await harness.ReservationRepo.GetByIdAsync(r1.Id);
        var storedR2 = await harness.ReservationRepo.GetByIdAsync(r2.Id);
        var storedBook = await harness.BookRepo.GetByIdAsync(book.Id);

        Assert.Equal(ReservationStatus.Ready, storedR1!.Status);
        Assert.Equal(returnTime.UtcDateTime, storedR1.ReadyAtUtc);
        Assert.Equal(returnTime.UtcDateTime.AddHours(48), storedR1.ExpiresAtUtc);
        Assert.Equal(DateTimeKind.Utc, storedR1.ReadyAtUtc!.Value.Kind);
        Assert.Equal(DateTimeKind.Utc, storedR1.ExpiresAtUtc!.Value.Kind);

        Assert.Equal(ReservationStatus.Waiting, storedR2!.Status);
        Assert.Equal(1, (await harness.ReservationService.GetStudentBookReservationStateAsync(s2.Id, book.Id)).QueuePosition);

        Assert.Equal(0, storedBook!.AvailableCopies);
        Assert.Equal(1, storedBook.HeldCopies);

        // Outsider cannot borrow the held copy.
        var outsiderBorrow = await harness.BorrowService.RequestBorrowAsync(outsider.Id, book.Id);
        Assert.False(outsiderBorrow.Succeeded);

        // Direct atomic decrement also fails because AvailableCopies is 0.
        Assert.False(await harness.BookRepo.TryDecrementAvailableCopiesAsync(book.Id));

        // Ready notification & activity log recorded for s1.
        var s1Notifs = await harness.NotificationService.GetForUserAsync(s1.Id);
        Assert.Contains(s1Notifs, n => n.Title == "Reserved Book Ready to Borrow");
        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Contains(logs, l => l.Action == nameof(ReservationReady) && l.EntityId == r1.Id);
    }

    [Fact]
    public async Task AddingCopies_PromotesWaitingReservationsInFifoOrder_AndReleasesSurplusToAvailable()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var s1 = await harness.AddStudentAsync("s1", "First", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second", "second@campus.edu");
        var book = await harness.AddBookAsync("b1", "Clean Code", totalCopies: 1, availableCopies: 0);

        var r1 = (await harness.ReservationService.CreateReservationAsync(s1.Id, book.Id, start.UtcDateTime)).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, book.Id, start.UtcDateTime.AddMinutes(5))).Data!;

        // Librarian increases TotalCopies from 1 to 4 (3 added copies, 2 waiting students -> 2 Ready, 1 Available).
        var updated = await harness.BookService.UpdateBookAsync(
            book.Id,
            new BookUpsertInput(book.Title, book.Author, book.Isbn, book.Category, book.Summary, book.PublishedYear, book.ShelfLocation, 4),
            "lib-1");

        Assert.True(updated.Succeeded);
        Assert.Equal(4, updated.Data!.TotalCopies);
        Assert.Equal(2, updated.Data.HeldCopies);
        Assert.Equal(1, updated.Data.AvailableCopies);

        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r1.Id))!.Status);
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r2.Id))!.Status);
    }

    [Fact]
    public async Task FulfillReadyReservation_CreatesNormalBorrowRequest_KeepsHeldCopyUntilApproval_AndHandlesRejectOrCancel()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var s1 = await harness.AddStudentAsync("s1", "First", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second", "second@campus.edu");
        var book = await harness.AddBookAsync("b1", "DDIA", totalCopies: 1, availableCopies: 0);

        var r1 = (await harness.ReservationService.CreateReservationAsync(s1.Id, book.Id, start.UtcDateTime)).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, book.Id, start.UtcDateTime.AddMinutes(1))).Data!;
        await harness.ReservationService.TryAllocateReturnedCopyAsync(book.Id, start.UtcDateTime.AddHours(1));

        harness.Clock.Set(start.AddHours(2));

        // Fulfill r1 -> creates Pending BorrowRequest linked to r1, marks r1 Fulfilled, keeps copy held!
        var fulfill = await harness.ReservationService.FulfillReservationAsync(r1.Id, s1.Id);
        Assert.True(fulfill.Succeeded);
        var borrowReq = fulfill.Data!;
        Assert.Equal(BorrowRequestStatus.Pending, borrowReq.Status);
        Assert.Equal(r1.Id, borrowReq.ReservationId);

        var storedR1 = await harness.ReservationRepo.GetByIdAsync(r1.Id);
        Assert.Equal(ReservationStatus.Fulfilled, storedR1!.Status);
        Assert.Equal(borrowReq.Id, storedR1.FulfilledBorrowRequestId);

        var bookAfterFulfill = await harness.BookRepo.GetByIdAsync(book.Id);
        Assert.Equal(0, bookAfterFulfill!.AvailableCopies);
        Assert.Equal(1, bookAfterFulfill.HeldCopies);

        // Regular borrow attempt while Pending also fails.
        Assert.False((await harness.BorrowService.RequestBorrowAsync(s2.Id, book.Id)).Succeeded);

        // Events & notifications published for fulfillment.
        Assert.Contains(harness.TelemetryEvents, e => e == nameof(ReservationFulfilled));
        Assert.Contains(harness.TelemetryEvents, e => e == nameof(BookRequested));
        Assert.Contains(await harness.NotificationService.GetForUserAsync(s1.Id), n => n.Title == "Reservation Fulfilled");

        // Librarian approves fulfillment borrow request -> consumes HeldCopy (Held: 1 -> 0, Avail: 0).
        var approved = await harness.BorrowService.ApproveRequestAsync(borrowReq.Id, "lib-1");
        Assert.True(approved.Succeeded);
        var bookAfterApprove = await harness.BookRepo.GetByIdAsync(book.Id);
        Assert.Equal(0, bookAfterApprove!.HeldCopies);
        Assert.Equal(0, bookAfterApprove.AvailableCopies);

        // Return again -> promotes s2 to Ready; s2 fulfills then librarian rejects -> copy released to Available (no waiting left).
        await harness.ReturnAndFineService.ReturnBookAsync(borrowReq.Id, "lib-1");
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r2.Id))!.Status);

        var fulfill2 = await harness.ReservationService.FulfillReservationAsync(r2.Id, s2.Id);
        Assert.True(fulfill2.Succeeded);
        var rejected = await harness.BorrowService.RejectRequestAsync(fulfill2.Data!.Id, "lib-1", "Student withdrew.");
        Assert.True(rejected.Succeeded);

        var bookFinal = await harness.BookRepo.GetByIdAsync(book.Id);
        Assert.Equal(0, bookFinal!.HeldCopies);
        Assert.Equal(1, bookFinal.AvailableCopies);
    }

    [Fact]
    public async Task FulfillReadyReservation_BlocksIfStudentHasUnpaidFine_OrHoldExpired()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var s1 = await harness.AddStudentAsync("s1", "First", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second", "second@campus.edu");
        var book = await harness.AddBookAsync("b1", "Algorithms", totalCopies: 1, availableCopies: 0);

        var r1 = (await harness.ReservationService.CreateReservationAsync(s1.Id, book.Id, start.UtcDateTime)).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, book.Id, start.UtcDateTime.AddMinutes(1))).Data!;
        await harness.ReservationService.TryAllocateReturnedCopyAsync(book.Id, start.UtcDateTime);

        // Unpaid fine blocks fulfillment while keeping r1 Ready.
        var fine = await harness.FineRepo.CreateAsync(new Fine
        {
            BorrowRequestId = ObjectId.GenerateNewId().ToString(),
            UserId = s1.Id,
            Amount = 20m,
            IsPaid = false
        });
        Assert.False((await harness.ReservationService.FulfillReservationAsync(r1.Id, s1.Id)).Succeeded);
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r1.Id))!.Status);

        // Pay fine, then advance past 48h hold expiry -> fulfill fails and expires r1, moving r2 to Ready.
        await harness.ReturnAndFineService.MarkFinePaidAsync(fine.Id, "lib-1");
        harness.Clock.Advance(TimeSpan.FromHours(48));

        var expiredAttempt = await harness.ReservationService.FulfillReservationAsync(r1.Id, s1.Id);
        Assert.False(expiredAttempt.Succeeded);
        Assert.Equal(ReservationStatus.Expired, (await harness.ReservationRepo.GetByIdAsync(r1.Id))!.Status);
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r2.Id))!.Status);
    }

    [Fact]
    public async Task ProcessExpiredReservations_ExpiresReadyOnceOnly_MovesNextUp_AndReleasesWhenQueueEmpty()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var s1 = await harness.AddStudentAsync("s1", "First", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second", "second@campus.edu");
        var book = await harness.AddBookAsync("b1", "SIC", totalCopies: 1, availableCopies: 0);

        var r1 = (await harness.ReservationService.CreateReservationAsync(s1.Id, book.Id, start.UtcDateTime)).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, book.Id, start.UtcDateTime.AddMinutes(1))).Data!;
        await harness.ReservationService.TryAllocateReturnedCopyAsync(book.Id, start.UtcDateTime);

        // Before 48 hours -> nothing expires.
        harness.Clock.Advance(TimeSpan.FromHours(47));
        Assert.Equal(0, await harness.ReservationService.ProcessExpiredReservationsAsync());

        // At 48 hours -> r1 expires, r2 becomes Ready with fresh 48-hour hold.
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, await harness.ReservationService.ProcessExpiredReservationsAsync());
        Assert.Equal(ReservationStatus.Expired, (await harness.ReservationRepo.GetByIdAsync(r1.Id))!.Status);
        var readyR2 = await harness.ReservationRepo.GetByIdAsync(r2.Id);
        Assert.Equal(ReservationStatus.Ready, readyR2!.Status);
        Assert.Equal(harness.Clock.GetUtcNow().UtcDateTime.AddHours(48), readyR2.ExpiresAtUtc);

        // Repeated run does NOT re-expire r1 or emit duplicate notifications.
        Assert.Equal(0, await harness.ReservationService.ProcessExpiredReservationsAsync());
        Assert.Equal(1, harness.TelemetryEvents.Count(e => e == nameof(ReservationExpired)));
        Assert.Single(await harness.NotificationService.GetForUserAsync(s1.Id), n => n.Title == "Reservation Hold Expired");

        // Advance another 48 hours -> r2 expires, no waiting left -> Held=0, Available=1.
        harness.Clock.Advance(TimeSpan.FromHours(48));
        Assert.Equal(1, await harness.ReservationService.ProcessExpiredReservationsAsync());
        var finalBook = await harness.BookRepo.GetByIdAsync(book.Id);
        Assert.Equal(0, finalBook!.HeldCopies);
        Assert.Equal(1, finalBook.AvailableCopies);
    }

    [Fact]
    public async Task CancelReservation_WaitingKeepsCopies_ReadyPassesToNextOrReleases_AndIdempotent()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var s1 = await harness.AddStudentAsync("s1", "First", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second", "second@campus.edu");
        var s3 = await harness.AddStudentAsync("s3", "Third", "third@campus.edu");
        var book = await harness.AddBookAsync("b1", "Refactoring", totalCopies: 1, availableCopies: 0);

        var r1 = (await harness.ReservationService.CreateReservationAsync(s1.Id, book.Id, start.UtcDateTime)).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, book.Id, start.UtcDateTime.AddMinutes(1))).Data!;
        var r3 = (await harness.ReservationService.CreateReservationAsync(s3.Id, book.Id, start.UtcDateTime.AddMinutes(2))).Data!;
        await harness.ReservationService.TryAllocateReturnedCopyAsync(book.Id, start.UtcDateTime);

        // Cancel Waiting r2 -> copies unchanged, r3 moves up to #1 waiting.
        Assert.True((await harness.ReservationService.CancelReservationAsync(r2.Id, s2.Id)).Succeeded);
        Assert.Equal(ReservationStatus.Cancelled, (await harness.ReservationRepo.GetByIdAsync(r2.Id))!.Status);
        Assert.Equal(1, (await harness.BookRepo.GetByIdAsync(book.Id))!.HeldCopies);
        Assert.Equal(0, (await harness.BookRepo.GetByIdAsync(book.Id))!.AvailableCopies);
        Assert.Equal(1, (await harness.ReservationService.GetStudentBookReservationStateAsync(s3.Id, book.Id)).QueuePosition);

        // IDOR check: s2 cannot cancel s1's reservation.
        Assert.False((await harness.ReservationService.CancelReservationAsync(r1.Id, s2.Id)).Succeeded);

        // Cancel Ready r1 -> held copy passes straight to r3 (Held stays 1, Avail stays 0).
        Assert.True((await harness.ReservationService.CancelReservationAsync(r1.Id, s1.Id)).Succeeded);
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r3.Id))!.Status);
        Assert.Equal(1, (await harness.BookRepo.GetByIdAsync(book.Id))!.HeldCopies);
        Assert.Equal(0, (await harness.BookRepo.GetByIdAsync(book.Id))!.AvailableCopies);

        // Second cancel on r1 fails.
        Assert.False((await harness.ReservationService.CancelReservationAsync(r1.Id, s1.Id)).Succeeded);

        // Cancel Ready r3 with empty queue -> releases Held back to Available.
        Assert.True((await harness.ReservationService.CancelReservationAsync(r3.Id, s3.Id)).Succeeded);
        Assert.Equal(0, (await harness.BookRepo.GetByIdAsync(book.Id))!.HeldCopies);
        Assert.Equal(1, (await harness.BookRepo.GetByIdAsync(book.Id))!.AvailableCopies);
    }

    [Fact]
    public async Task LastCopyCase_AndConcurrency_PreventDoubleProcessingAndDuplicateCopyAssignment()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start, holdHours: 48);

        var s1 = await harness.AddStudentAsync("s1", "First", "first@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Second", "second@campus.edu");

        // A. Concurrent duplicate reservation clicks for the same student & book -> only 1 succeeds.
        var bookSingle = await harness.AddBookAsync("b-single", "Last Copy", totalCopies: 1, availableCopies: 0);
        var dupResults = await Task.WhenAll(
            harness.ReservationService.CreateReservationAsync(s1.Id, bookSingle.Id, start.UtcDateTime),
            harness.ReservationService.CreateReservationAsync(s1.Id, bookSingle.Id, start.UtcDateTime));
        Assert.Equal(1, dupResults.Count(r => r.Succeeded));
        var r1 = dupResults.Single(r => r.Succeeded).Data!;
        var r2 = (await harness.ReservationService.CreateReservationAsync(s2.Id, bookSingle.Id, start.UtcDateTime.AddSeconds(1))).Data!;

        // B. Two concurrent returns for a 2-copy book with only 1 waiting student -> exactly 1 held, 1 available.
        var bookTwo = await harness.AddBookAsync("b-two", "Two Copy", totalCopies: 2, availableCopies: 0);
        var loanA = await harness.BorrowRepo.CreateAsync(new BorrowRequest { BookId = bookTwo.Id, UserId = s1.Id, Status = BorrowRequestStatus.Approved, BorrowDateUtc = start.UtcDateTime.AddDays(-2), DueDateUtc = start.UtcDateTime.AddDays(12) });
        var loanB = await harness.BorrowRepo.CreateAsync(new BorrowRequest { BookId = bookTwo.Id, UserId = s2.Id, Status = BorrowRequestStatus.Approved, BorrowDateUtc = start.UtcDateTime.AddDays(-2), DueDateUtc = start.UtcDateTime.AddDays(12) });
        var s3 = await harness.AddStudentAsync("s3", "Third", "third@campus.edu");
        var rWait = (await harness.ReservationService.CreateReservationAsync(s3.Id, bookTwo.Id, start.UtcDateTime)).Data!;
        var retResults = await Task.WhenAll(
            harness.ReturnAndFineService.ReturnBookAsync(loanA.Id, "lib-1"),
            harness.ReturnAndFineService.ReturnBookAsync(loanB.Id, "lib-2"));
        Assert.All(retResults, r => Assert.True(r.Succeeded));
        var twoAfter = await harness.BookRepo.GetByIdAsync(bookTwo.Id);
        Assert.Equal(1, twoAfter!.HeldCopies);
        Assert.Equal(1, twoAfter.AvailableCopies);
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(rWait.Id))!.Status);

        // C. Concurrent double-fulfill on same Ready reservation -> only 1 borrow request created.
        await harness.ReservationService.TryAllocateReturnedCopyAsync(bookSingle.Id, start.UtcDateTime);
        var fulfillRace = await Task.WhenAll(
            harness.ReservationService.FulfillReservationAsync(r1.Id, s1.Id, start.UtcDateTime.AddMinutes(10)),
            harness.ReservationService.FulfillReservationAsync(r1.Id, s1.Id, start.UtcDateTime.AddMinutes(10)));
        Assert.Equal(1, fulfillRace.Count(r => r.Succeeded));
        Assert.Single(await harness.BorrowRepo.GetByBookIdAsync(bookSingle.Id));

        // D. Concurrent double-expiry on r2 -> processed once only.
        await harness.ReservationService.CancelReservationAsync(r1.Id, s1.Id);
        var reqFulfilled = fulfillRace.Single(r => r.Succeeded).Data!;
        await harness.BorrowService.CancelRequestAsync(reqFulfilled.Id, s1.Id);
        Assert.Equal(ReservationStatus.Ready, (await harness.ReservationRepo.GetByIdAsync(r2.Id))!.Status);

        harness.Clock.Advance(TimeSpan.FromHours(49));
        var expiryRace = await Task.WhenAll(
            harness.ReservationService.ProcessExpiredReservationsAsync(),
            harness.ReservationService.ProcessExpiredReservationsAsync());
        // Both overdue holds (rWait on bookTwo and r2 on bookSingle) expire exactly once across concurrent sweeps.
        Assert.Equal(2, expiryRace.Sum());
        Assert.Equal(2, harness.TelemetryEvents.Count(e => e == nameof(ReservationExpired)));
        var singleFinal = await harness.BookRepo.GetByIdAsync(bookSingle.Id);
        Assert.Equal(0, singleFinal!.HeldCopies);
        Assert.Equal(1, singleFinal.AvailableCopies);
        var twoFinal = await harness.BookRepo.GetByIdAsync(bookTwo.Id);
        Assert.Equal(0, twoFinal!.HeldCopies);
        Assert.Equal(2, twoFinal.AvailableCopies);
    }

    [Fact]
    public async Task ArchiveBook_BlocksWhenActiveReservationsExist_AndAllowsAfterCancelled()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);

        var student = await harness.AddStudentAsync("s1", "Maya", "maya@campus.edu");
        var book = await harness.AddBookAsync("b1", "Archived Test", totalCopies: 1, availableCopies: 0);
        var res = (await harness.ReservationService.CreateReservationAsync(student.Id, book.Id)).Data!;

        // Return copy so it becomes Held for the Ready reservation.
        await harness.ReservationService.TryAllocateReturnedCopyAsync(book.Id, start.UtcDateTime);
        Assert.False((await harness.BookService.ArchiveBookAsync(book.Id, "lib-1")).Succeeded);

        // Cancel reservation so Held=0 and Available=1 and no active reservations exist.
        Assert.True((await harness.ReservationService.CancelReservationAsync(res.Id, student.Id)).Succeeded);
        var archived = await harness.BookService.ArchiveBookAsync(book.Id, "lib-1");
        Assert.True(archived.Succeeded);
        Assert.True(archived.Data!.IsArchived);
    }

    [Fact]
    public async Task HomeController_ShowsReserveWhenNoCopiesAvailable_AndFulfillWhenReady()
    {
        var start = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);

        var student = await harness.AddStudentAsync("s1", "Maya", "maya@campus.edu");
        var zeroBook = await harness.AddBookAsync("b-zero", "Zero Copy Book", totalCopies: 1, availableCopies: 0);
        var readyBook = await harness.AddBookAsync("b-ready", "Ready Book", totalCopies: 1, availableCopies: 0);
        var rReady = (await harness.ReservationService.CreateReservationAsync(student.Id, readyBook.Id)).Data!;
        await harness.ReservationService.TryAllocateReturnedCopyAsync(readyBook.Id, start.UtcDateTime);

        var controller = new HomeController(
            NullLogger<HomeController>.Instance,
            harness.BookRepo,
            harness.BorrowRepo,
            harness.UserRepo,
            harness.FineRepo,
            harness.Clock,
            coverImageService: null,
            reservationRepository: harness.ReservationRepo)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, student.Id), new Claim(ClaimTypes.Role, nameof(UserRole.Student))],
                        "TestAuth"))
                }
            }
        };

        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        var zeroCard = Assert.Single(model.FeaturedBooks, b => b.Id == zeroBook.Id);
        Assert.False(zeroCard.CanBorrowDirectly);
        Assert.True(zeroCard.CanReserveDirectly);

        var readyCard = Assert.Single(model.FeaturedBooks, b => b.Id == readyBook.Id);
        Assert.False(readyCard.CanBorrowDirectly);
        Assert.False(readyCard.CanReserveDirectly);
        Assert.Equal(ReservationStatus.Ready, readyCard.ActiveReservationStatus);
        Assert.Equal(rReady.Id, readyCard.ActiveReservationId);
    }

    [Fact]
    public void ReservationsController_AndIndexes_EnforceRolesAntiforgeryAndUniqueActivePartialIndex()
    {
        foreach (var studentMethod in new[]
                 {
                     nameof(ReservationsController.MyReservations),
                     nameof(ReservationsController.Create),
                     nameof(ReservationsController.Cancel),
                     nameof(ReservationsController.Fulfill)
                 })
        {
            var method = typeof(ReservationsController).GetMethod(studentMethod)!;
            Assert.Equal(nameof(UserRole.Student), method.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
            if (method.GetCustomAttribute<HttpPostAttribute>() is not null)
            {
                Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
            }
        }

        var staffRoles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}";
        foreach (var staffMethod in new[] { nameof(ReservationsController.Queues), nameof(ReservationsController.Queue) })
        {
            var method = typeof(ReservationsController).GetMethod(staffMethod)!;
            Assert.Equal(staffRoles, method.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        }

        var indexes = MongoDbIndexInitializer.BuildReservationIndexes();
        var uniqueActive = Assert.Single(indexes, i => i.Options?.Name == "ux_reservations_active_user_book");
        Assert.True(uniqueActive.Options?.Unique);
    }

    private static TestHarness CreateHarness(DateTimeOffset start, int holdHours = 48, int maxActive = 3)
    {
        var clock = new MutableTimeProvider(start);
        var bookRepo = new ConcurrentBookRepository();
        var userRepo = new InMemoryUserRepository();
        var borrowRepo = new ConcurrentBorrowRequestRepository();
        var reservationRepo = new ConcurrentReservationRepository();
        var fineRepo = new InMemoryFineRepository();
        var notifRepo = new InMemoryNotificationRepository();
        var activityRepo = new InMemoryActivityLogRepository();
        var telemetry = new DomainEventTelemetry();
        var recordedEvents = new List<string>();
        telemetry.EventPublished += (_, args) =>
        {
            lock (recordedEvents) { recordedEvents.Add(args.Snapshot.EventName); }
        };

        var notifService = new NotificationService(
            notifRepo,
            borrowRepo,
            bookRepo,
            activityRepo,
            new NoOpRealtimePublisher(),
            clock,
            NullLogger<NotificationService>.Instance);

        var services = new ServiceCollection();
        services.AddSingleton<IActivityLogRepository>(activityRepo);
        services.AddSingleton<IUserRepository>(userRepo);
        services.AddSingleton<INotificationService>(notifService);
        services.AddScoped<IEventHandler<BookRequested>, BookRequestedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookRequested>, BookRequestedLibrarianNotificationHandler>();
        services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedActivityLogHandler>();
        services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedNotificationHandler>();
        services.AddScoped<IEventHandler<RequestRejected>, RequestRejectedActivityLogHandler>();
        services.AddScoped<IEventHandler<RequestRejected>, RequestRejectedNotificationHandler>();
        services.AddScoped<IEventHandler<BookReturned>, BookReturnedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookReturned>, BookReturnedNotificationHandler>();
        services.AddScoped<IEventHandler<ReservationCreated>, ReservationCreatedActivityLogHandler>();
        services.AddScoped<IEventHandler<ReservationCreated>, ReservationCreatedNotificationHandler>();
        services.AddScoped<IEventHandler<ReservationReady>, ReservationReadyActivityLogHandler>();
        services.AddScoped<IEventHandler<ReservationReady>, ReservationReadyNotificationHandler>();
        services.AddScoped<IEventHandler<ReservationFulfilled>, ReservationFulfilledActivityLogHandler>();
        services.AddScoped<IEventHandler<ReservationFulfilled>, ReservationFulfilledNotificationHandler>();
        services.AddScoped<IEventHandler<ReservationCancelled>, ReservationCancelledActivityLogHandler>();
        services.AddScoped<IEventHandler<ReservationCancelled>, ReservationCancelledNotificationHandler>();
        services.AddScoped<IEventHandler<ReservationExpired>, ReservationExpiredActivityLogHandler>();
        services.AddScoped<IEventHandler<ReservationExpired>, ReservationExpiredNotificationHandler>();
        var provider = services.BuildServiceProvider();

        var publisher = new InProcessEventPublisher(provider, telemetry, NullLogger<InProcessEventPublisher>.Instance);
        var resSettings = Options.Create(new ReservationSettings { HoldDurationHours = holdHours, MaxActiveReservations = maxActive });
        var fineSettings = Options.Create(new FineSettings { DailyRateKes = 20m, Currency = "KES" });

        var reservationService = new ReservationService(
            reservationRepo,
            bookRepo,
            borrowRepo,
            userRepo,
            fineRepo,
            publisher,
            resSettings,
            clock,
            NullLogger<ReservationService>.Instance);

        var borrowService = new BorrowService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            activityRepo,
            publisher,
            NullLogger<BorrowService>.Instance,
            clock,
            fineSettings,
            reservationRepo,
            reservationService);

        var returnAndFineService = new ReturnAndFineService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            activityRepo,
            publisher,
            clock,
            fineSettings,
            NullLogger<ReturnAndFineService>.Instance,
            reservationService);

        var bookService = new BookService(
            bookRepo,
            borrowRepo,
            activityRepo,
            publisher,
            NullLogger<BookService>.Instance,
            reservationRepo,
            reservationService,
            clock);

        return new TestHarness(clock, bookRepo, userRepo, borrowRepo, reservationRepo, fineRepo, activityRepo, notifService, reservationService, borrowService, returnAndFineService, bookService, recordedEvents);
    }

    private sealed class TestHarness(
        MutableTimeProvider clock,
        ConcurrentBookRepository bookRepo,
        InMemoryUserRepository userRepo,
        ConcurrentBorrowRequestRepository borrowRepo,
        ConcurrentReservationRepository reservationRepo,
        InMemoryFineRepository fineRepo,
        InMemoryActivityLogRepository activityLogs,
        NotificationService notificationService,
        ReservationService reservationService,
        BorrowService borrowService,
        ReturnAndFineService returnAndFineService,
        BookService bookService,
        List<string> telemetryEvents)
    {
        public MutableTimeProvider Clock { get; } = clock;
        public ConcurrentBookRepository BookRepo { get; } = bookRepo;
        public InMemoryUserRepository UserRepo { get; } = userRepo;
        public ConcurrentBorrowRequestRepository BorrowRepo { get; } = borrowRepo;
        public ConcurrentReservationRepository ReservationRepo { get; } = reservationRepo;
        public InMemoryFineRepository FineRepo { get; } = fineRepo;
        public InMemoryActivityLogRepository ActivityLogs { get; } = activityLogs;
        public NotificationService NotificationService { get; } = notificationService;
        public ReservationService ReservationService { get; } = reservationService;
        public BorrowService BorrowService { get; } = borrowService;
        public ReturnAndFineService ReturnAndFineService { get; } = returnAndFineService;
        public BookService BookService { get; } = bookService;
        public List<string> TelemetryEvents { get; } = telemetryEvents;

        public Task<User> AddStudentAsync(string id, string name, string email, bool isActive = true)
            => UserRepo.CreateAsync(new User { Id = ObjectId.GenerateNewId().ToString(), FullName = name, Email = email, Role = UserRole.Student, IsActive = isActive });

        public Task<Book> AddBookAsync(string suffix, string title, int totalCopies, int availableCopies)
        {
            var book = new Book
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Title = title,
                Author = "Author",
                Isbn = $"978-{Guid.NewGuid():N}"[..13],
                Category = "CS",
                Summary = $"Summary for {title} ({suffix}).",
                PublishedYear = 2024,
                ShelfLocation = "Floor 1 · A1"
            };
            book.SetCopies(totalCopies, availableCopies);
            return BookRepo.CreateAsync(book);
        }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public void Set(DateTimeOffset value) => _now = value.ToUniversalTime();
    }

    private sealed class NoOpRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ConcurrentBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.TryGetValue(id, out var b) ? Clone(b) : null); }
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) { lock (_gate) { var b = _items.Values.FirstOrDefault(x => x.Isbn == Book.NormalizeIsbn(isbn)); return Task.FromResult(b is null ? null : Clone(b)); } }
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<Book>>(_items.Values.Select(Clone).ToList()); }
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { lock (_gate) { _items[book.Id] = Clone(book); return Task.FromResult(Clone(book)); } }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) { lock (_gate) { if (!_items.ContainsKey(book.Id)) return Task.FromResult(false); _items[book.Id] = Clone(book); return Task.FromResult(true); } }

        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.IsArchived || b.AvailableCopies <= 0) return Task.FromResult(false);
                b.DecrementAvailableCopies();
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies + b.HeldCopies >= b.TotalCopies) return Task.FromResult(false);
                b.IncrementAvailableCopies();
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryHoldAvailableCopyAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.IsArchived || b.AvailableCopies <= 0) return Task.FromResult(false);
                b.HoldAvailableCopy();
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryIncrementHeldCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies + b.HeldCopies >= b.TotalCopies) return Task.FromResult(false);
                b.IncrementHeldCopies();
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryReleaseHeldCopyToAvailableAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.HeldCopies <= 0) return Task.FromResult(false);
                b.ReleaseHeldCopyToAvailable();
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryConsumeHeldCopyAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.IsArchived || b.HeldCopies <= 0) return Task.FromResult(false);
                b.ConsumeHeldCopy();
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryUpdateBookWithCopyDeltaAsync(Book book, int expectedTotalCopies, int copyDelta, bool holdAddedCopies, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(book.Id, out var existing) || existing.TotalCopies != expectedTotalCopies)
                {
                    return Task.FromResult(false);
                }

                if (copyDelta < 0 && existing.AvailableCopies < -copyDelta)
                {
                    return Task.FromResult(false);
                }

                existing.Title = book.Title;
                existing.Author = book.Author;
                existing.Isbn = Book.NormalizeIsbn(book.Isbn);
                existing.Category = book.Category;
                existing.Summary = book.Summary;
                existing.PublishedYear = book.PublishedYear;
                existing.ShelfLocation = book.ShelfLocation;
                if (!string.IsNullOrWhiteSpace(book.CoverImagePath))
                {
                    existing.CoverImagePath = book.CoverImagePath;
                }

                if (copyDelta > 0 && holdAddedCopies)
                {
                    existing.TotalCopies += copyDelta;
                    existing.HeldCopies += copyDelta;
                }
                else if (copyDelta != 0)
                {
                    existing.TotalCopies += copyDelta;
                    existing.AvailableCopies += copyDelta;
                }

                return Task.FromResult(true);
            }
        }

        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Remove(id)); }
        public Task<long> CountAsync(CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult((long)_items.Count); }

        private static Book Clone(Book b) => new()
        {
            Id = b.Id, Title = b.Title, Author = b.Author, Isbn = b.Isbn, Category = b.Category,
            PublishedYear = b.PublishedYear, ShelfLocation = b.ShelfLocation, Summary = b.Summary,
            TotalCopies = b.TotalCopies, AvailableCopies = b.AvailableCopies, HeldCopies = b.HeldCopies,
            CoverImagePath = b.CoverImagePath, IsArchived = b.IsArchived, ArchivedAtUtc = b.ArchivedAtUtc, CreatedAtUtc = b.CreatedAtUtc
        };
    }

    private sealed class ConcurrentReservationRepository : IReservationRepository
    {
        private readonly Dictionary<string, Reservation> _items = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public Task<Reservation?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.TryGetValue(id, out var r) ? Clone(r) : null); }
        public Task<IReadOnlyList<Reservation>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Reservation>>(_items.Values.Where(r => r.UserId == userId).OrderByDescending(r => r.CreatedAtUtc).Select(Clone).ToList());
        }
        public Task<IReadOnlyList<Reservation>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Reservation>>(_items.Values.Where(r => r.BookId == bookId).OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id, StringComparer.Ordinal).Select(Clone).ToList());
        }
        public Task<IReadOnlyList<Reservation>> GetActiveByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Reservation>>(_items.Values.Where(r => r.BookId == bookId && r.IsActive).OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id, StringComparer.Ordinal).Select(Clone).ToList());
        }
        public Task<IReadOnlyList<Reservation>> GetAllActiveAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Reservation>>(_items.Values.Where(r => r.IsActive).OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id, StringComparer.Ordinal).Select(Clone).ToList());
        }
        public Task<IReadOnlyList<Reservation>> GetExpiredReadyAsync(DateTime asOfUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Reservation>>(_items.Values.Where(r => r.IsExpiredAt(asOfUtc)).OrderBy(r => r.ExpiresAtUtc).Select(Clone).ToList());
        }
        public Task<Reservation?> GetActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate) { var r = _items.Values.FirstOrDefault(x => x.UserId == userId && x.BookId == bookId && x.IsActive); return Task.FromResult(r is null ? null : Clone(r)); }
        }
        public Task<bool> HasActiveForBookAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult(_items.Values.Any(r => r.BookId == bookId && r.IsActive));
        }
        public Task<bool> HasActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.BookId == bookId && r.IsActive));
        }
        public Task<long> CountActiveByUserAsync(string userId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult((long)_items.Values.Count(r => r.UserId == userId && r.IsActive));
        }
        public Task<long> CountWaitingByBookAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult((long)_items.Values.Count(r => r.BookId == bookId && r.Status == ReservationStatus.Waiting));
        }
        public Task<Reservation> CreateAsync(Reservation reservation, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_items.Values.Any(r => r.UserId == reservation.UserId && r.BookId == reservation.BookId && r.IsActive))
                {
                    // Simulate ux_reservations_active_user_book duplicate-key conflict.
                    var writeErrorCtor = typeof(WriteError).GetConstructor(
                        BindingFlags.Instance | BindingFlags.NonPublic,
                        null,
                        [typeof(ServerErrorCategory), typeof(int), typeof(string), typeof(BsonDocument)],
                        null)!;
                    var writeError = (WriteError)writeErrorCtor.Invoke([ServerErrorCategory.DuplicateKey, 11000, "dup key", new BsonDocument()]);
                    throw new MongoWriteException(new ConnectionId(new ServerId(new ClusterId(), new System.Net.DnsEndPoint("localhost", 27017))), writeError, null, null);
                }
                _items[reservation.Id] = Clone(reservation);
                return Task.FromResult(Clone(reservation));
            }
        }
        public Task<Reservation?> TryPromoteOldestWaitingToReadyAsync(string bookId, DateTime readyAtUtc, DateTime expiresAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                var next = _items.Values
                    .Where(r => r.BookId == bookId && r.Status == ReservationStatus.Waiting)
                    .OrderBy(r => r.CreatedAtUtc)
                    .ThenBy(r => r.Id, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (next is null) return Task.FromResult<Reservation?>(null);
                next.Status = ReservationStatus.Ready;
                next.ReadyAtUtc = readyAtUtc;
                next.ExpiresAtUtc = expiresAtUtc;
                return Task.FromResult<Reservation?>(Clone(next));
            }
        }
        public Task<bool> TryFulfillReadyAsync(string reservationId, string studentUserId, DateTime fulfilledAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(reservationId, out var r) || r.UserId != studentUserId || r.Status != ReservationStatus.Ready || (r.ExpiresAtUtc.HasValue && fulfilledAtUtc >= r.ExpiresAtUtc.Value))
                    return Task.FromResult(false);
                r.Status = ReservationStatus.Fulfilled;
                r.FulfilledAtUtc = fulfilledAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> SetFulfilledBorrowRequestIdAsync(string reservationId, string borrowRequestId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(reservationId, out var r) || r.Status != ReservationStatus.Fulfilled) return Task.FromResult(false);
                r.FulfilledBorrowRequestId = borrowRequestId;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryRevertFulfilledToReadyAsync(string reservationId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(reservationId, out var r) || r.Status != ReservationStatus.Fulfilled || r.FulfilledBorrowRequestId is not null) return Task.FromResult(false);
                r.Status = ReservationStatus.Ready;
                r.FulfilledAtUtc = null;
                return Task.FromResult(true);
            }
        }
        public Task<Reservation?> TryCancelActiveAndReturnPreviousAsync(string reservationId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(reservationId, out var r) || r.UserId != studentUserId || !r.IsActive) return Task.FromResult<Reservation?>(null);
                var prev = Clone(r);
                r.Status = ReservationStatus.Cancelled;
                r.CancelledAtUtc = cancelledAtUtc;
                return Task.FromResult<Reservation?>(prev);
            }
        }
        public Task<bool> TryExpireReadyAsync(string reservationId, DateTime expiredAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(reservationId, out var r) || !r.IsExpiredAt(expiredAtUtc)) return Task.FromResult(false);
                r.Status = ReservationStatus.Expired;
                r.ExpiredAtUtc = expiredAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Remove(id)); }

        private static Reservation Clone(Reservation r) => new()
        {
            Id = r.Id, BookId = r.BookId, UserId = r.UserId, Status = r.Status,
            CreatedAtUtc = r.CreatedAtUtc, ReadyAtUtc = r.ReadyAtUtc, ExpiresAtUtc = r.ExpiresAtUtc,
            FulfilledAtUtc = r.FulfilledAtUtc, FulfilledBorrowRequestId = r.FulfilledBorrowRequestId,
            CancelledAtUtc = r.CancelledAtUtc, ExpiredAtUtc = r.ExpiredAtUtc
        };
    }

    private sealed class ConcurrentBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.GetValueOrDefault(id)); }
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.UserId == userId).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.BookId == bookId).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.Status == status).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) { var c = asOfUtc ?? DateTime.UtcNow; lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.IsOverdueAt(c)).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.Any(r => r.BookId == bookId && r.Status == BorrowRequestStatus.Approved)); }
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult((long)_items.Values.Count(r => r.UserId == userId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved)); }
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.BookId == bookId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved)); }
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.IsOverdueAt(asOfUtc))); }
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { lock (_gate) { _items[request.Id] = request; return Task.FromResult(request); } }
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { lock (_gate) { _items[request.Id] = request; return Task.FromResult(true); } }
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Approved; r.BorrowDateUtc = borrowDateUtc; r.DueDateUtc = dueDateUtc; r.ReviewedByUserId = reviewerUserId; r.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Rejected; r.RejectionReason = reason; r.ReviewedByUserId = reviewerUserId; r.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.UserId != studentUserId || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Cancelled; r.CancelledAtUtc = cancelledAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Returned; r.ReturnDateUtc = returnDateUtc; r.ReturnedByUserId = librarianUserId;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Remove(id)); }
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _items = new(StringComparer.Ordinal);
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(u => u.Email == User.NormalizeEmail(email)));
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_items.Values.ToList());
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_items.Values.Where(u => u.Role == role).ToList());
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _items[user.Id] = user; return Task.FromResult(user); }
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) { _items[user.Id] = user; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryFineRepository : IFineRepository
    {
        private readonly Dictionary<string, Fine> _items = new(StringComparer.Ordinal);
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.ToList());
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId).ToList());
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId && !f.IsSettled).ToList());
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(f => f.BorrowRequestId == borrowRequestId));
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.Any(f => f.UserId == userId && !f.IsSettled));
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default) { _items[fine.Id] = fine; return Task.FromResult(fine); }
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) { _items[fine.Id] = fine; return Task.FromResult(true); }
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(fineId, out var f) || f.IsSettled) return Task.FromResult(false);
            f.IsPaid = true; f.PaidByUserId = librarianUserId; f.PaidAtUtc = paidAtUtc;
            return Task.FromResult(true);
        }
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        private readonly List<Notification> _items = [];
        private readonly Lock _gate = new();
        public Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.FirstOrDefault(n => n.Id == id)); }
        public Task<IReadOnlyList<Notification>> GetByUserIdAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Notification>>(_items.Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead)).Take(limit).ToList());
        }
        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult((long)_items.Count(n => n.UserId == userId && !n.IsRead)); }
        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default) { lock (_gate) { _items.Add(notification); return Task.FromResult(notification); } }
        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!string.IsNullOrWhiteSpace(notification.DeduplicationKey) && _items.Any(n => n.DeduplicationKey == notification.DeduplicationKey))
                    return Task.FromResult<Notification?>(null);
                _items.Add(notification);
                return Task.FromResult<Notification?>(notification);
            }
        }
        public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkAsReadForUserAsync(string id, string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> MarkAllAsReadForUserAsync(string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(0L);
    }

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        private readonly List<ActivityLog> _logs = [];
        private readonly Lock _gate = new();
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_logs.FirstOrDefault(l => l.Id == id)); }
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<ActivityLog>>(_logs.TakeLast(limit).ToList()); }
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(new PagedResult<ActivityLog>(_logs.ToList(), _logs.Count, page, pageSize)); }
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) { lock (_gate) { _logs.Add(log); return Task.FromResult(log); } }
    }
}
