using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.Events.Handlers;

public sealed class BookRequestedActivityLogHandler : IEventHandler<BookRequested>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public BookRequestedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(BookRequested domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(BookRequested),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"Student '{domainEvent.StudentName}' requested '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class BookRequestedLibrarianNotificationHandler : IEventHandler<BookRequested>
{
    private readonly IUserRepository _userRepository;
    private readonly INotificationService _notificationService;

    public BookRequestedLibrarianNotificationHandler(
        IUserRepository userRepository,
        INotificationService notificationService)
    {
        _userRepository = userRepository;
        _notificationService = notificationService;
    }

    public async Task HandleAsync(BookRequested domainEvent, CancellationToken cancellationToken = default)
    {
        var librarians = await _userRepository.GetByRoleAsync(UserRole.Librarian, cancellationToken);
        foreach (var librarian in librarians.Where(u => u.IsActive))
        {
            await _notificationService.SendAsync(
                librarian.Id,
                "New Borrow Request",
                $"{domainEvent.StudentName} requested to borrow '{domainEvent.BookTitle}'.",
                "Info",
                "/Borrowings/Pending",
                $"BookRequested:{domainEvent.BorrowRequestId}:{librarian.Id}",
                domainEvent.OccurredAtUtc,
                cancellationToken);
        }
    }
}

public sealed class RequestApprovedActivityLogHandler : IEventHandler<RequestApproved>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public RequestApprovedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(RequestApproved domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.ApprovedByUserId,
            Action = nameof(RequestApproved),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"Approved borrow request for '{domainEvent.BookTitle}' by {domainEvent.StudentName} (due {TimeZoneHelper.FormatEastAfrica(domainEvent.DueDateUtc, "yyyy-MM-dd HH:mm")}).",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class RequestApprovedNotificationHandler : IEventHandler<RequestApproved>
{
    private readonly INotificationService _notificationService;

    public RequestApprovedNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(RequestApproved domainEvent, CancellationToken cancellationToken = default)
    {
        var dueEat = TimeZoneHelper.FormatEastAfrica(domainEvent.DueDateUtc, "MMM dd, yyyy HH:mm");
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Borrow Request Approved",
            $"Your request for '{domainEvent.BookTitle}' was approved. Due date: {dueEat}.",
            "Success",
            "/Borrowings/MyBooks",
            $"RequestApproved:{domainEvent.BorrowRequestId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class RequestRejectedActivityLogHandler : IEventHandler<RequestRejected>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public RequestRejectedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(RequestRejected domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.RejectedByUserId,
            Action = nameof(RequestRejected),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"Rejected borrow request for '{domainEvent.BookTitle}' by {domainEvent.StudentName}.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class RequestRejectedNotificationHandler : IEventHandler<RequestRejected>
{
    private readonly INotificationService _notificationService;

    public RequestRejectedNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(RequestRejected domainEvent, CancellationToken cancellationToken = default)
    {
        var reasonText = string.IsNullOrWhiteSpace(domainEvent.Reason) ? string.Empty : $" Reason: {domainEvent.Reason}";
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Borrow Request Rejected",
            $"Your request for '{domainEvent.BookTitle}' could not be approved.{reasonText}",
            "Warning",
            "/Borrowings/MyBooks",
            $"RequestRejected:{domainEvent.BorrowRequestId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class ReturnRequestedActivityLogHandler : IEventHandler<ReturnRequested>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public ReturnRequestedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(ReturnRequested domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(ReturnRequested),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"{domainEvent.StudentName} requested to return '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class ReturnRequestedNotificationHandler : IEventHandler<ReturnRequested>
{
    private readonly IUserRepository _userRepository;
    private readonly INotificationService _notificationService;

    public ReturnRequestedNotificationHandler(
        IUserRepository userRepository,
        INotificationService notificationService)
    {
        _userRepository = userRepository;
        _notificationService = notificationService;
    }

    public async Task HandleAsync(ReturnRequested domainEvent, CancellationToken cancellationToken = default)
    {
        await _notificationService.SendAsync(
            domainEvent.UserId,
            "Return Request Submitted",
            $"Your return request for '{domainEvent.BookTitle}' was submitted. Bring the physical copy to the circulation desk for confirmation.",
            "Info",
            "/Borrowings/MyBooks",
            $"ReturnRequested:{domainEvent.BorrowRequestId}:{domainEvent.UserId}:{domainEvent.RequestedAtUtc.Ticks}",
            domainEvent.OccurredAtUtc,
            cancellationToken);

        var librarians = await _userRepository.GetByRoleAsync(UserRole.Librarian, cancellationToken);
        foreach (var librarian in librarians.Where(u => u.IsActive))
        {
            await _notificationService.SendAsync(
                librarian.Id,
                "Book Return Requested",
                $"{domainEvent.StudentName} requested to return '{domainEvent.BookTitle}'.",
                "Info",
                "/Borrowings/ReturnRequests",
                $"ReturnRequested:{domainEvent.BorrowRequestId}:{librarian.Id}:{domainEvent.RequestedAtUtc.Ticks}",
                domainEvent.OccurredAtUtc,
                cancellationToken);
        }
    }
}

public sealed class BookReturnedActivityLogHandler : IEventHandler<BookReturned>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public BookReturnedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(BookReturned domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(BookReturned),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"Returned '{domainEvent.BookTitle}' from {domainEvent.StudentName}.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class BookReturnedNotificationHandler : IEventHandler<BookReturned>
{
    private readonly INotificationService _notificationService;
    private readonly IUserRepository? _userRepository;

    public BookReturnedNotificationHandler(
        INotificationService notificationService,
        IUserRepository? userRepository = null)
    {
        _notificationService = notificationService;
        _userRepository = userRepository;
    }

    public async Task HandleAsync(BookReturned domainEvent, CancellationToken cancellationToken = default)
    {
        await _notificationService.SendAsync(
            domainEvent.UserId,
            "Book Return Confirmed",
            $"Thank you for returning '{domainEvent.BookTitle}'.",
            "Info",
            "/Borrowings/MyBooks",
            $"BookReturned:{domainEvent.BorrowRequestId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);

        if (_userRepository is not null)
        {
            var librarians = await _userRepository.GetByRoleAsync(UserRole.Librarian, cancellationToken);
            foreach (var librarian in librarians.Where(u => u.IsActive))
            {
                await _notificationService.SendAsync(
                    librarian.Id,
                    "Book Return Completed",
                    $"{domainEvent.StudentName} returned '{domainEvent.BookTitle}'.",
                    "Info",
                    "/History",
                    $"BookReturned:{domainEvent.BorrowRequestId}:{librarian.Id}",
                    domainEvent.OccurredAtUtc,
                    cancellationToken);
            }
        }
    }
}

public sealed class BookOverdueActivityLogHandler : IEventHandler<BookOverdue>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public BookOverdueActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(BookOverdue domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(BookOverdue),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"Loan '{domainEvent.BookTitle}' for {domainEvent.StudentName} is overdue (was due {TimeZoneHelper.FormatEastAfrica(domainEvent.DueDateUtc, "yyyy-MM-dd HH:mm")}).",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class BookOverdueNotificationHandler : IEventHandler<BookOverdue>
{
    private readonly INotificationService _notificationService;

    public BookOverdueNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(BookOverdue domainEvent, CancellationToken cancellationToken = default)
    {
        var dueEat = TimeZoneHelper.FormatEastAfrica(domainEvent.DueDateUtc, "MMM dd, yyyy HH:mm");
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Overdue Book Notice",
            $"'{domainEvent.BookTitle}' was due on {dueEat}. Please return it promptly.",
            "Danger",
            "/Borrowings/MyBooks",
            $"BookOverdue:{domainEvent.BorrowRequestId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class FineCreatedActivityLogHandler : IEventHandler<FineCreated>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public FineCreatedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(FineCreated domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(FineCreated),
            EntityType = nameof(Fine),
            EntityId = domainEvent.FineId,
            Details = $"Issued fine of KES {domainEvent.Amount:N2} to {domainEvent.StudentName}: {domainEvent.Reason}",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class FineCreatedNotificationHandler : IEventHandler<FineCreated>
{
    private readonly INotificationService _notificationService;

    public FineCreatedNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(FineCreated domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Library Fine Issued",
            $"A fine of KES {domainEvent.Amount:N2} was issued: {domainEvent.Reason}",
            "Warning",
            "/Borrowings/MyBooks",
            $"FineCreated:{domainEvent.FineId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class DueDateExtendedActivityLogHandler : IEventHandler<DueDateExtended>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public DueDateExtendedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(DueDateExtended domainEvent, CancellationToken cancellationToken = default)
    {
        var newDueEat = TimeZoneHelper.FormatEastAfrica(domainEvent.NewDueDateUtc, "yyyy-MM-dd HH:mm");
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.ExtendedByUserId,
            Action = nameof(DueDateExtended),
            EntityType = nameof(BorrowRequest),
            EntityId = domainEvent.BorrowRequestId,
            Details = $"Extended due date for '{domainEvent.BookTitle}' ({domainEvent.StudentName}) by {domainEvent.ExtensionDays} day(s) to {newDueEat}. Reason: {domainEvent.Reason}",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class DueDateExtendedNotificationHandler : IEventHandler<DueDateExtended>
{
    private readonly INotificationService _notificationService;

    public DueDateExtendedNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(DueDateExtended domainEvent, CancellationToken cancellationToken = default)
    {
        var newDueEat = TimeZoneHelper.FormatEastAfrica(domainEvent.NewDueDateUtc, "MMM dd, yyyy HH:mm");
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Loan Due Date Extended",
            $"Your loan for '{domainEvent.BookTitle}' was extended by {domainEvent.ExtensionDays} day(s). New due date: {newDueEat}. Reason: {domainEvent.Reason}",
            "Info",
            "/Borrowings/MyBooks",
            $"DueDateExtended:{domainEvent.BorrowRequestId}:{domainEvent.UserId}:{domainEvent.NewDueDateUtc:yyyyMMddHHmmss}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}
