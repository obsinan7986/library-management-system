using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.Events.Handlers;

public sealed class StudentRegisteredActivityLogHandler : IEventHandler<StudentRegistered>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public StudentRegisteredActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(StudentRegistered domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(StudentRegistered),
            EntityType = nameof(User),
            EntityId = domainEvent.UserId,
            Details = $"Registered new student '{domainEvent.FullName}' ({domainEvent.Email}, {domainEvent.Department}).",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class StudentRegisteredWelcomeNotificationHandler : IEventHandler<StudentRegistered>
{
    private readonly INotificationService _notificationService;

    public StudentRegisteredWelcomeNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(StudentRegistered domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Welcome to City Central Library",
            $"Hi {domainEvent.FullName}, your student account is ready. Browse the catalog to explore available books.",
            "Success",
            "/Books",
            $"StudentRegistered:{domainEvent.UserId}",
            domainEvent.OccurredAtUtc,
            cancellationToken);
    }
}
