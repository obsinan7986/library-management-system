using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public sealed record CheckoutOutcome(
    Purchase Purchase,
    PaymentInitiationResult Initiation);

public sealed record PurchaseSummary(
    string Id,
    string UserId,
    string BuyerName,
    string BuyerEmail,
    string BookId,
    string BookTitle,
    string ResourceId,
    string ResourceTitle,
    DigitalResourceKind ResourceKind,
    string ExtensionLabel,
    bool IsPdf,
    string? ExternalUrl,
    decimal AmountKes,
    string Currency,
    PurchaseStatus Status,
    string Reference,
    string Provider,
    string? FailureReason,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc);

public interface IPurchaseService
{
    Task<ServiceResult<CheckoutOutcome>> StartCheckoutAsync(
        string userId,
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Purchase>> GetPendingCheckoutForUserAsync(
        string purchaseId,
        string userId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<Purchase>> CompletePaymentAsync(
        string purchaseId,
        string userId,
        bool paymentSucceeded,
        string? failureReason = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PurchaseSummary>> GetUserPurchasesAsync(
        string userId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlySet<string>> GetPurchasedResourceIdsForUserAsync(
        string userId,
        CancellationToken cancellationToken = default);

    Task<bool> HasPaidPurchaseAsync(
        string userId,
        string resourceId,
        CancellationToken cancellationToken = default);
}
