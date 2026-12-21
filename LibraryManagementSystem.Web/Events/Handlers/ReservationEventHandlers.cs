using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.Events.Handlers;

public sealed class ReservationCreatedActivityLogHandler : IEventHandler<ReservationCreated>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public ReservationCreatedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(ReservationCreated domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(ReservationCreated),
            EntityType = nameof(Reservation),
            EntityId = domainEvent.ReservationId,
            Details = $"Student '{domainEvent.StudentName}' reserved '{domainEvent.BookTitle}' at queue position #{domainEvent.QueuePosition}.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class ReservationCreatedNotificationHandler : IEventHandler<ReservationCreated>
{
    private readonly INotificationService _notificationService;

    public ReservationCreatedNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(ReservationCreated domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Book Reservation Confirmed",
            $"You reserved '{domainEvent.BookTitle}'. Your current position in the queue is #{domainEvent.QueuePosition}.",
            "Info",
            "/Reservations/MyReservations",
            $"ReservationCreated:{domainEvent.ReservationId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class ReservationReadyActivityLogHandler : IEventHandler<ReservationReady>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public ReservationReadyActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(ReservationReady domainEvent, CancellationToken cancellationToken = default)
    {
        var expiresEat = TimeZoneHelper.FormatEastAfrica(domainEvent.ExpiresAtUtc, "yyyy-MM-dd HH:mm");
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(ReservationReady),
            EntityType = nameof(Reservation),
            EntityId = domainEvent.ReservationId,
            Details = $"Copy of '{domainEvent.BookTitle}' is held for '{domainEvent.StudentName}' until {expiresEat}.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class ReservationReadyNotificationHandler : IEventHandler<ReservationReady>
{
    private readonly INotificationService _notificationService;

    public ReservationReadyNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(ReservationReady domainEvent, CancellationToken cancellationToken = default)
    {
        var expiresEat = TimeZoneHelper.FormatEastAfrica(domainEvent.ExpiresAtUtc, "MMM dd, yyyy HH:mm");
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Reserved Book Ready to Borrow",
            $"A copy of '{domainEvent.BookTitle}' is now held for you! Borrow it before {expiresEat} or your hold will expire.",
            "Success",
            "/Reservations/MyReservations",
            $"ReservationReady:{domainEvent.ReservationId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class ReservationFulfilledActivityLogHandler : IEventHandler<ReservationFulfilled>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public ReservationFulfilledActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(ReservationFulfilled domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(ReservationFulfilled),
            EntityType = nameof(Reservation),
            EntityId = domainEvent.ReservationId,
            Details = $"Student '{domainEvent.StudentName}' fulfilled reservation for '{domainEvent.BookTitle}' via borrow request '{domainEvent.BorrowRequestId}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class ReservationFulfilledNotificationHandler : IEventHandler<ReservationFulfilled>
{
    private readonly INotificationService _notificationService;

    public ReservationFulfilledNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(ReservationFulfilled domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Reservation Fulfilled",
            $"Your reservation for '{domainEvent.BookTitle}' has been converted into a borrow request awaiting librarian approval.",
            "Success",
            "/Borrowings/MyBooks",
            $"ReservationFulfilled:{domainEvent.ReservationId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class ReservationCancelledActivityLogHandler : IEventHandler<ReservationCancelled>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public ReservationCancelledActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(ReservationCancelled domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(ReservationCancelled),
            EntityType = nameof(Reservation),
            EntityId = domainEvent.ReservationId,
            Details = $"Student '{domainEvent.StudentName}' cancelled {domainEvent.PreviousStatus} reservation for '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class ReservationCancelledNotificationHandler : IEventHandler<ReservationCancelled>
{
    private readonly INotificationService _notificationService;

    public ReservationCancelledNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(ReservationCancelled domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Reservation Cancelled",
            $"Your reservation for '{domainEvent.BookTitle}' has been cancelled.",
            "Info",
            "/Reservations/MyReservations",
            $"ReservationCancelled:{domainEvent.ReservationId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}

public sealed class ReservationExpiredActivityLogHandler : IEventHandler<ReservationExpired>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public ReservationExpiredActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(ReservationExpired domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(ReservationExpired),
            EntityType = nameof(Reservation),
            EntityId = domainEvent.ReservationId,
            Details = $"Hold expired for '{domainEvent.BookTitle}' reserved by '{domainEvent.StudentName}'. Copy passed to next student or released.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class ReservationExpiredNotificationHandler : IEventHandler<ReservationExpired>
{
    private readonly INotificationService _notificationService;

    public ReservationExpiredNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(ReservationExpired domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Reservation Hold Expired",
            $"Your hold period for '{domainEvent.BookTitle}' has expired, and the copy has moved to the next student or back to general availability.",
            "Warning",
            "/Reservations/MyReservations",
            $"ReservationExpired:{domainEvent.ReservationId}:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}
