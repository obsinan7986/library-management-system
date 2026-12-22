using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.Events.Handlers;

public sealed class PaymentCompletedActivityLogHandler : IEventHandler<PaymentCompleted>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public PaymentCompletedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(PaymentCompleted domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UserId,
            Action = nameof(PaymentCompleted),
            EntityType = nameof(Purchase),
            EntityId = domainEvent.PurchaseId,
            Details = $"{domainEvent.BuyerName} completed payment {domainEvent.Currency} {domainEvent.AmountKes:N2} (Ref: {domainEvent.Reference}) for '{domainEvent.ResourceTitle}' on '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.CompletedAtUtc
        }, cancellationToken);
    }
}

public sealed class PaymentCompletedNotificationHandler : IEventHandler<PaymentCompleted>
{
    private readonly INotificationService _notificationService;

    public PaymentCompletedNotificationHandler(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public Task HandleAsync(PaymentCompleted domainEvent, CancellationToken cancellationToken = default)
    {
        return _notificationService.SendAsync(
            domainEvent.UserId,
            "Download Unlocked",
            $"Payment of {domainEvent.Currency} {domainEvent.AmountKes:N2} succeeded (Ref: {domainEvent.Reference}). You can now download '{domainEvent.ResourceTitle}' anytime.",
            "Success",
            "/Purchases/MyPurchases",
            $"PaymentCompleted:{domainEvent.PurchaseId}:{domainEvent.UserId}",
            domainEvent.CompletedAtUtc,
            cancellationToken);
    }
}
