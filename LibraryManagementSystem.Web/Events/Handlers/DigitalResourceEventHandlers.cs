using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;

namespace LibraryManagementSystem.Web.Events.Handlers;

public sealed class DigitalFileUploadedActivityLogHandler : IEventHandler<DigitalFileUploaded>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public DigitalFileUploadedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(DigitalFileUploaded domainEvent, CancellationToken cancellationToken = default)
    {
        var verb = domainEvent.IsReplacement ? "Replaced" : "Uploaded";
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.UploadedByUserId,
            Action = domainEvent.IsReplacement ? "DigitalFileReplaced" : nameof(DigitalFileUploaded),
            EntityType = nameof(Book),
            EntityId = domainEvent.BookId,
            Details = $"{verb} digital file '{domainEvent.Title}' ({domainEvent.SafeFileName}, {domainEvent.FileSizeBytes} bytes) for '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class DigitalFileDownloadedActivityLogHandler : IEventHandler<DigitalFileDownloaded>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public DigitalFileDownloadedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(DigitalFileDownloaded domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.DownloadedByUserId,
            Action = nameof(DigitalFileDownloaded),
            EntityType = nameof(Book),
            EntityId = domainEvent.BookId,
            Details = $"Downloaded digital file '{domainEvent.Title}' ({domainEvent.SafeFileName}) from '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class DigitalResourceFirstOpenedActivityLogHandler : IEventHandler<DigitalResourceFirstOpened>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public DigitalResourceFirstOpenedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(DigitalResourceFirstOpened domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.OpenedByUserId,
            Action = nameof(DigitalResourceFirstOpened),
            EntityType = nameof(Book),
            EntityId = domainEvent.BookId,
            Details = $"First opened digital resource '{domainEvent.Title}' for '{domainEvent.BookTitle}' during loan '{domainEvent.BorrowRequestId}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class DigitalLinkAddedActivityLogHandler : IEventHandler<DigitalLinkAdded>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public DigitalLinkAddedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(DigitalLinkAdded domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.AddedByUserId,
            Action = nameof(DigitalLinkAdded),
            EntityType = nameof(Book),
            EntityId = domainEvent.BookId,
            Details = $"Added online link '{domainEvent.Title}' ({domainEvent.Url}) to '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}

public sealed class DigitalResourceRemovedActivityLogHandler : IEventHandler<DigitalResourceRemoved>
{
    private readonly IActivityLogRepository _activityLogRepository;

    public DigitalResourceRemovedActivityLogHandler(IActivityLogRepository activityLogRepository)
    {
        _activityLogRepository = activityLogRepository;
    }

    public Task HandleAsync(DigitalResourceRemoved domainEvent, CancellationToken cancellationToken = default)
    {
        return _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = domainEvent.RemovedByUserId,
            Action = nameof(DigitalResourceRemoved),
            EntityType = nameof(Book),
            EntityId = domainEvent.BookId,
            Details = $"Removed {domainEvent.Kind.ToString().ToLowerInvariant()} resource '{domainEvent.Title}' from '{domainEvent.BookTitle}'.",
            TimestampUtc = domainEvent.OccurredAtUtc
        }, cancellationToken);
    }
}
