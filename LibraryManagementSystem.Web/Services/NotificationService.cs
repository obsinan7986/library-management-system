using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Persists deduplicated user notifications, enforces ownership, runs due-soon reminders, and pushes via SignalR safely.
/// </summary>
public sealed class NotificationService : INotificationService
{
    private readonly INotificationRepository _notificationRepository;
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly INotificationRealtimePublisher _realtimePublisher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(
        INotificationRepository notificationRepository,
        IBorrowRequestRepository borrowRequestRepository,
        IBookRepository bookRepository,
        IActivityLogRepository activityLogRepository,
        INotificationRealtimePublisher realtimePublisher,
        TimeProvider timeProvider,
        ILogger<NotificationService> logger)
    {
        _notificationRepository = notificationRepository;
        _borrowRequestRepository = borrowRequestRepository;
        _bookRepository = bookRepository;
        _activityLogRepository = activityLogRepository;
        _realtimePublisher = realtimePublisher;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<Notification?> SendAsync(
        string userId,
        string title,
        string message,
        string type,
        string linkUrl,
        string deduplicationKey,
        DateTime? createdAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        var notification = new Notification
        {
            UserId = userId,
            Title = title.Trim(),
            Message = message.Trim(),
            Type = string.IsNullOrWhiteSpace(type) ? "Info" : type.Trim(),
            LinkUrl = string.IsNullOrWhiteSpace(linkUrl) ? "/" : linkUrl.Trim(),
            DeduplicationKey = deduplicationKey,
            IsRead = false,
            CreatedAtUtc = createdAtUtc ?? _timeProvider.GetUtcNow().UtcDateTime
        };

        var inserted = await _notificationRepository.CreateIfNotExistsAsync(notification, cancellationToken);
        if (inserted is null)
        {
            _logger.LogDebug("Skipped duplicate notification for key {DeduplicationKey}.", deduplicationKey);
            return null;
        }

        try
        {
            var unreadCount = await _notificationRepository.GetUnreadCountByUserIdAsync(userId, cancellationToken);
            await _realtimePublisher.PushNotificationAsync(userId, inserted, unreadCount, cancellationToken);
        }
        catch (Exception ex)
        {
            // Never allow a SignalR failure to roll back or fail a library action.
            _logger.LogError(ex, "SignalR push failed for notification {NotificationId} to user {UserId}.", inserted.Id, userId);
        }

        return inserted;
    }

    public Task<IReadOnlyList<Notification>> GetForUserAsync(
        string userId,
        int limit = 50,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default)
    {
        return _notificationRepository.GetByUserIdAsync(userId, limit, unreadOnly, cancellationToken);
    }

    public Task<long> GetUnreadCountAsync(string userId, CancellationToken cancellationToken = default)
    {
        return _notificationRepository.GetUnreadCountByUserIdAsync(userId, cancellationToken);
    }

    public async Task<Notification?> OpenAndMarkReadAsync(
        string notificationId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var notification = await _notificationRepository.GetByIdAsync(notificationId, cancellationToken);
        if (notification is null || !string.Equals(notification.UserId, userId, StringComparison.Ordinal))
        {
            return null;
        }

        if (!notification.IsRead)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            await _notificationRepository.TryMarkAsReadForUserAsync(notificationId, userId, now, cancellationToken);
            notification.IsRead = true;
            notification.ReadAtUtc = now;
        }

        return notification;
    }

    public Task<bool> MarkAsReadAsync(
        string notificationId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return _notificationRepository.TryMarkAsReadForUserAsync(notificationId, userId, now, cancellationToken);
    }

    public Task<long> MarkAllAsReadAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return _notificationRepository.MarkAllAsReadForUserAsync(userId, now, cancellationToken);
    }

    public async Task<int> ProcessDueSoonRemindersAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var dueBefore = now.AddDays(2);
        var dueSoonLoans = await _borrowRequestRepository.GetUnnotifiedDueSoonAsync(now, dueBefore, cancellationToken);

        var sentCount = 0;
        foreach (var loan in dueSoonLoans)
        {
            var claimed = await _borrowRequestRepository.TryMarkDueSoonNotifiedAsync(loan.Id, now, cancellationToken);
            if (!claimed || !loan.DueDateUtc.HasValue)
            {
                continue;
            }

            var book = await _bookRepository.GetByIdAsync(loan.BookId, cancellationToken);
            var bookTitle = book?.Title ?? "your borrowed book";
            var dueEat = TimeZoneHelper.FormatEastAfrica(loan.DueDateUtc, "MMM dd, yyyy HH:mm");

            var notification = await SendAsync(
                loan.UserId,
                "Book Due in 2 Days",
                $"Reminder: '{bookTitle}' is due on {dueEat}. Please return it on time to avoid KES 20/day late fines.",
                "Warning",
                "/Borrowings/MyBooks",
                $"DueReminder2Days:{loan.Id}:{loan.UserId}:{loan.DueDateUtc.Value:yyyyMMddHHmmss}",
                now,
                cancellationToken);

            if (notification is not null)
            {
                await _activityLogRepository.CreateAsync(new ActivityLog
                {
                    ActorUserId = loan.UserId,
                    Action = "DueSoonReminderSent",
                    EntityType = nameof(BorrowRequest),
                    EntityId = loan.Id,
                    Details = $"Sent 2-day due reminder for '{bookTitle}' (due {dueEat}).",
                    TimestampUtc = now
                }, cancellationToken);

                sentCount++;
            }
        }

        if (sentCount > 0)
        {
            _logger.LogInformation("Sent {Count} due-in-2-days reminder notification(s).", sentCount);
        }

        return sentCount;
    }
}
