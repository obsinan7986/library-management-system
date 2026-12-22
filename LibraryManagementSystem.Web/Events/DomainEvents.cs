namespace LibraryManagementSystem.Web.Events;

public sealed record StudentRegistered(
    string UserId,
    string FullName,
    string Email,
    string Department) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record BookAdded(
    string BookId,
    string Title,
    string Author,
    string Isbn,
    int TotalCopies,
    string AddedByUserId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record BookRequested(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record RequestApproved(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    string ApprovedByUserId,
    DateTime DueDateUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record RequestRejected(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    string RejectedByUserId,
    string? Reason) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record DueDateExtended(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    string ExtendedByUserId,
    DateTime PreviousDueDateUtc,
    DateTime NewDueDateUtc,
    int ExtensionDays,
    string Reason) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record ReturnRequested(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    DateTime RequestedAtUtc,
    DateTime? DueDateUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record BookReturned(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    DateTime ReturnedAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record BookOverdue(
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    DateTime DueDateUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record FineCreated(
    string FineId,
    string BorrowRequestId,
    string UserId,
    string StudentName,
    decimal Amount,
    string Reason) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record DigitalFileUploaded(
    string BookId,
    string BookTitle,
    string ResourceId,
    string Title,
    string SafeFileName,
    string Extension,
    long FileSizeBytes,
    bool IsReplacement,
    string UploadedByUserId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record DigitalFileDownloaded(
    string BookId,
    string BookTitle,
    string ResourceId,
    string Title,
    string SafeFileName,
    string DownloadedByUserId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record DigitalResourceFirstOpened(
    string BookId,
    string BookTitle,
    string ResourceId,
    string Title,
    string BorrowRequestId,
    string OpenedByUserId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record DigitalLinkAdded(
    string BookId,
    string BookTitle,
    string ResourceId,
    string Title,
    string Url,
    string AddedByUserId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record DigitalResourceRemoved(
    string BookId,
    string BookTitle,
    string ResourceId,
    string Title,
    Models.DigitalResourceKind Kind,
    string RemovedByUserId) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record ReservationCreated(
    string ReservationId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    int QueuePosition) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record ReservationReady(
    string ReservationId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    DateTime ReadyAtUtc,
    DateTime ExpiresAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record ReservationFulfilled(
    string ReservationId,
    string BorrowRequestId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    DateTime FulfilledAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record ReservationCancelled(
    string ReservationId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    Models.ReservationStatus PreviousStatus,
    DateTime CancelledAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record ReservationExpired(
    string ReservationId,
    string BookId,
    string BookTitle,
    string UserId,
    string StudentName,
    DateTime ExpiredAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}

public sealed record PaymentCompleted(
    string PurchaseId,
    string Reference,
    string BookId,
    string BookTitle,
    string ResourceId,
    string ResourceTitle,
    string UserId,
    string BuyerName,
    decimal AmountKes,
    string Currency,
    string Provider,
    DateTime CompletedAtUtc) : IDomainEvent
{
    public Guid EventId { get; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; } = DateTime.UtcNow;
}
