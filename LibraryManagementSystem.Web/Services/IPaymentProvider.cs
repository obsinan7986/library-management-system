namespace LibraryManagementSystem.Web.Services;

public sealed record PaymentCheckoutRequest(
    string PurchaseId,
    string Reference,
    string BookId,
    string ResourceId,
    string ResourceTitle,
    decimal AmountKes,
    string Currency);

public sealed record PaymentInitiationResult(
    bool Succeeded,
    string? RedirectAction = null,
    string? RedirectController = null,
    object? RouteValues = null,
    string? ProviderName = null,
    string? ErrorMessage = null);

/// <summary>
/// Abstraction for payment gateways used by Paid digital downloads.
/// Implementations can be swapped via PaymentSettings:Provider configuration.
/// </summary>
public interface IPaymentProvider
{
    string ProviderName { get; }

    Task<PaymentInitiationResult> InitiateCheckoutAsync(
        PaymentCheckoutRequest request,
        CancellationToken cancellationToken = default);
}
