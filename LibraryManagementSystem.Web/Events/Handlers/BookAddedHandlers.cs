using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.Events.Handlers;

public sealed class BookAddedActivityLogHandler : IEventHandler<BookAdded>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public BookAddedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(BookAdded domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.AddedByUserId,
            Action = nameof(BookAdded),
            EntityType = nameof(Book),
            EntityId = domainEvent.BookId,
            Details = $"Added book '{domainEvent.Title}' by {domainEvent.Author} (ISBN {domainEvent.Isbn}, {domainEvent.TotalCopies} copies).",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class BookAddedStaffNotificationHandler : IEventHandler<BookAdded>
{
    private readonly IUserRepository _userRepository;
    private readonly INotificationService _notificationService;

    public BookAddedStaffNotificationHandler(
        IUserRepository userRepository,
        INotificationService notificationService)
    {
        _userRepository = userRepository;
        _notificationService = notificationService;
    }

    public async Task HandleAsync(BookAdded domainEvent, CancellationToken cancellationToken = default)
    {
        var librarians = await _userRepository.GetByRoleAsync(UserRole.Librarian, cancellationToken);
        var admins = await _userRepository.GetByRoleAsync(UserRole.Admin, cancellationToken);

        var recipients = librarians
            .Concat(admins)
            .Where(u => u.IsActive)
            .DistinctBy(u => u.Id);

        foreach (var staff in recipients)
        {
            await _notificationService.SendAsync(
                staff.Id,
                "New Book Added to Catalog",
                $"'{domainEvent.Title}' ({domainEvent.TotalCopies} copies) was added to the library catalog.",
                "Info",
                $"/Books/Details/{domainEvent.BookId}",
                $"BookAdded:{domainEvent.BookId}:{staff.Id}",
                domainEvent.OccurredAtUtc,
                cancellationToken);
        }
    }
}
