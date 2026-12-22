namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Development/testing payment provider that redirects to a simulated success/failure page.
/// Never collects real money, card numbers, or phone details.
/// </summary>
public sealed class FakePaymentProvider : IPaymentProvider
{
    public string ProviderName => "Fake";

    public Task<PaymentInitiationResult> InitiateCheckoutAsync(
        PaymentCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult(new PaymentInitiationResult(
            Succeeded: true,
            RedirectAction: "Simulate",
            RedirectController: "Purchases",
            RouteValues: new { id = request.PurchaseId },
            ProviderName: ProviderName));
    }
}
