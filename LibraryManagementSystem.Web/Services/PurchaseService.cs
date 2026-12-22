using System.Security.Cryptography;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Manages checkout initiation, duplicate-charge prevention, simulated/provider completion,
/// PaymentCompleted event publishing, and user purchase history.
/// </summary>
public sealed class PurchaseService : IPurchaseService
{
    private readonly IPurchaseRepository _purchaseRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IDigitalResourceRepository _digitalResourceRepository;
    private readonly IUserRepository _userRepository;
    private readonly IPaymentProvider _paymentProvider;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<PaymentSettings> _paymentSettings;
    private readonly ILogger<PurchaseService> _logger;

    public PurchaseService(
        IPurchaseRepository purchaseRepository,
        IBookRepository bookRepository,
        IDigitalResourceRepository digitalResourceRepository,
        IUserRepository userRepository,
        IPaymentProvider paymentProvider,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        IOptions<PaymentSettings> paymentSettings,
        ILogger<PurchaseService> logger)
    {
        _purchaseRepository = purchaseRepository;
        _bookRepository = bookRepository;
        _digitalResourceRepository = digitalResourceRepository;
        _userRepository = userRepository;
        _paymentProvider = paymentProvider;
        _eventPublisher = eventPublisher;
        _timeProvider = timeProvider;
        _paymentSettings = paymentSettings;
        _logger = logger;
    }

    public async Task<ServiceResult<CheckoutOutcome>> StartCheckoutAsync(
        string userId,
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ServiceResult<CheckoutOutcome>.Fail("Please sign in to purchase digital downloads.");
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            return ServiceResult<CheckoutOutcome>.Fail("Your account is deactivated and cannot make purchases.");
        }

        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null || book.IsArchived)
        {
            return ServiceResult<CheckoutOutcome>.Fail("The requested book was not found.");
        }

        var resource = await _digitalResourceRepository.GetByIdAsync(resourceId, cancellationToken);
        if (resource is null || !string.Equals(resource.BookId, book.Id, StringComparison.Ordinal))
        {
            return ServiceResult<CheckoutOutcome>.Fail("The requested digital resource was not found.");
        }

        if (resource.AccessType != DigitalResourceAccessType.Paid || !resource.PriceKes.HasValue || resource.PriceKes.Value <= 0)
        {
            return ServiceResult<CheckoutOutcome>.Fail("This digital resource does not require payment.");
        }

        if (await _purchaseRepository.HasPaidPurchaseAsync(userId, resource.Id, cancellationToken))
        {
            return ServiceResult<CheckoutOutcome>.Fail(
                "You have already purchased this resource and can download it anytime.");
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var amount = decimal.Round(resource.PriceKes.Value, 2, MidpointRounding.AwayFromZero);
        var currency = string.IsNullOrWhiteSpace(_paymentSettings.Value.Currency) ? "KES" : _paymentSettings.Value.Currency;

        // Reuse an active Pending purchase with matching price to prevent double-click clutter.
        var existingPending = await _purchaseRepository.GetLatestPendingAsync(userId, resource.Id, cancellationToken);
        Purchase purchase;
        if (existingPending is not null
            && existingPending.AmountKes == amount
            && string.Equals(existingPending.Provider, _paymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            purchase = existingPending;
        }
        else
        {
            purchase = new Purchase
            {
                UserId = userId,
                BookId = book.Id,
                ResourceId = resource.Id,
                ResourceTitle = resource.Title,
                BookTitle = book.Title,
                AmountKes = amount,
                Currency = currency,
                Status = PurchaseStatus.Pending,
                Reference = GenerateReference(utcNow),
                Provider = _paymentProvider.ProviderName,
                CreatedAtUtc = utcNow
            };

            await _purchaseRepository.CreateAsync(purchase, cancellationToken);
        }

        var initiation = await _paymentProvider.InitiateCheckoutAsync(
            new PaymentCheckoutRequest(
                purchase.Id,
                purchase.Reference,
                book.Id,
                resource.Id,
                resource.Title,
                purchase.AmountKes,
                purchase.Currency),
            cancellationToken);

        if (!initiation.Succeeded)
        {
            await _purchaseRepository.TryMarkFailedAsync(
                purchase.Id,
                userId,
                initiation.ErrorMessage ?? "Payment initiation failed.",
                utcNow,
                cancellationToken);
            return ServiceResult<CheckoutOutcome>.Fail(initiation.ErrorMessage ?? "Unable to start checkout.");
        }

        return ServiceResult<CheckoutOutcome>.Success(new CheckoutOutcome(purchase, initiation));
    }

    public async Task<ServiceResult<Purchase>> GetPendingCheckoutForUserAsync(
        string purchaseId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var purchase = await _purchaseRepository.GetByIdAsync(purchaseId, cancellationToken);
        if (purchase is null || !string.Equals(purchase.UserId, userId, StringComparison.Ordinal))
        {
            return ServiceResult<Purchase>.Fail("Checkout session was not found.");
        }

        if (purchase.Status == PurchaseStatus.Paid)
        {
            return ServiceResult<Purchase>.Fail("This purchase has already been paid.");
        }

        if (purchase.Status == PurchaseStatus.Failed)
        {
            return ServiceResult<Purchase>.Fail("This payment attempt has already failed. Please start a new checkout from the book page.");
        }

        return ServiceResult<Purchase>.Success(purchase);
    }

    public async Task<ServiceResult<Purchase>> CompletePaymentAsync(
        string purchaseId,
        string userId,
        bool paymentSucceeded,
        string? failureReason = null,
        CancellationToken cancellationToken = default)
    {
        var purchase = await _purchaseRepository.GetByIdAsync(purchaseId, cancellationToken);
        if (purchase is null || !string.Equals(purchase.UserId, userId, StringComparison.Ordinal))
        {
            return ServiceResult<Purchase>.Fail("Purchase record was not found.");
        }

        if (purchase.Status == PurchaseStatus.Paid)
        {
            return ServiceResult<Purchase>.Fail("This purchase has already been completed. No duplicate charge occurred.");
        }

        if (purchase.Status != PurchaseStatus.Pending)
        {
            return ServiceResult<Purchase>.Fail("Only pending payment attempts can be completed.");
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        if (!paymentSucceeded)
        {
            var reason = string.IsNullOrWhiteSpace(failureReason)
                ? "Simulated payment declined."
                : failureReason.Trim();

            var markedFailed = await _purchaseRepository.TryMarkFailedAsync(
                purchase.Id,
                userId,
                reason,
                utcNow,
                cancellationToken);

            if (!markedFailed)
            {
                return ServiceResult<Purchase>.Fail("This payment attempt has already been processed.");
            }

            purchase.Status = PurchaseStatus.Failed;
            purchase.FailureReason = reason;
            purchase.CompletedAtUtc = utcNow;

            _logger.LogInformation("Payment {Reference} for user {UserId} marked Failed ({Reason}).", purchase.Reference, userId, reason);
            return ServiceResult<Purchase>.Success(purchase);
        }

        if (await _purchaseRepository.HasPaidPurchaseAsync(userId, purchase.ResourceId, cancellationToken))
        {
            await _purchaseRepository.TryMarkFailedAsync(
                purchase.Id,
                userId,
                "Cancelled duplicate charge because this resource is already paid.",
                utcNow,
                cancellationToken);

            return ServiceResult<Purchase>.Fail("You have already purchased this resource. No duplicate charge was made.");
        }

        bool markedPaid;
        try
        {
            markedPaid = await _purchaseRepository.TryMarkPaidAsync(
                purchase.Id,
                userId,
                utcNow,
                cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            await _purchaseRepository.TryMarkFailedAsync(
                purchase.Id,
                userId,
                "Duplicate paid purchase prevented by database constraint.",
                utcNow,
                cancellationToken);

            return ServiceResult<Purchase>.Fail("You have already purchased this resource. No duplicate charge was made.");
        }

        if (!markedPaid)
        {
            return ServiceResult<Purchase>.Fail("This payment attempt has already been processed.");
        }

        purchase.Status = PurchaseStatus.Paid;
        purchase.FailureReason = null;
        purchase.CompletedAtUtc = utcNow;

        var book = await _bookRepository.GetByIdAsync(purchase.BookId, cancellationToken);
        var resource = await _digitalResourceRepository.GetByIdAsync(purchase.ResourceId, cancellationToken);
        var buyer = await _userRepository.GetByIdAsync(purchase.UserId, cancellationToken);

        var bookTitle = !string.IsNullOrWhiteSpace(purchase.BookTitle) ? purchase.BookTitle : (book?.Title ?? "Library Book");
        var resourceTitle = !string.IsNullOrWhiteSpace(purchase.ResourceTitle) ? purchase.ResourceTitle : (resource?.Title ?? "Digital Resource");
        var buyerName = buyer?.FullName ?? "Library Member";

        await _eventPublisher.PublishAsync(
            new PaymentCompleted(
                purchase.Id,
                purchase.Reference,
                purchase.BookId,
                bookTitle,
                purchase.ResourceId,
                resourceTitle,
                purchase.UserId,
                buyerName,
                purchase.AmountKes,
                purchase.Currency,
                purchase.Provider,
                utcNow),
            cancellationToken);

        _logger.LogInformation(
            "PaymentCompleted for purchase {PurchaseId} (Ref {Reference}, User {UserId}, Amount {Currency} {Amount}).",
            purchase.Id,
            purchase.Reference,
            purchase.UserId,
            purchase.Currency,
            purchase.AmountKes);

        return ServiceResult<Purchase>.Success(purchase);
    }

    public async Task<IReadOnlyList<PurchaseSummary>> GetUserPurchasesAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var purchases = await _purchaseRepository.GetByUserIdAsync(userId, cancellationToken);
        if (purchases.Count == 0)
        {
            return Array.Empty<PurchaseSummary>();
        }

        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        var bookCache = new Dictionary<string, Book?>(StringComparer.Ordinal);
        var resourceCache = new Dictionary<string, DigitalResource?>(StringComparer.Ordinal);
        var results = new List<PurchaseSummary>(purchases.Count);

        foreach (var p in purchases)
        {
            if (!bookCache.TryGetValue(p.BookId, out var book))
            {
                book = await _bookRepository.GetByIdAsync(p.BookId, cancellationToken);
                bookCache[p.BookId] = book;
            }

            if (!resourceCache.TryGetValue(p.ResourceId, out var res))
            {
                res = await _digitalResourceRepository.GetByIdAsync(p.ResourceId, cancellationToken);
                resourceCache[p.ResourceId] = res;
            }

            var kind = res?.Kind ?? DigitalResourceKind.File;
            var ext = kind == DigitalResourceKind.Link
                ? "LINK"
                : string.IsNullOrWhiteSpace(res?.DetectedExtension)
                    ? "FILE"
                    : res.DetectedExtension.TrimStart('.').ToUpperInvariant();
            var isPdf = kind == DigitalResourceKind.File && string.Equals(ext, "PDF", StringComparison.OrdinalIgnoreCase);

            results.Add(new PurchaseSummary(
                p.Id,
                p.UserId,
                user?.FullName ?? "Account User",
                user?.Email ?? string.Empty,
                p.BookId,
                !string.IsNullOrWhiteSpace(book?.Title) ? book.Title : p.BookTitle,
                p.ResourceId,
                !string.IsNullOrWhiteSpace(res?.Title) ? res.Title : p.ResourceTitle,
                kind,
                ext,
                isPdf,
                res?.Url,
                p.AmountKes,
                p.Currency,
                p.Status,
                p.Reference,
                p.Provider,
                p.FailureReason,
                p.CreatedAtUtc,
                p.CompletedAtUtc));
        }

        return results;
    }

    public async Task<IReadOnlySet<string>> GetPurchasedResourceIdsForUserAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var paid = await _purchaseRepository.GetPaidByUserIdAsync(userId, cancellationToken);
        return paid.Select(p => p.ResourceId).ToHashSet(StringComparer.Ordinal);
    }

    public Task<bool> HasPaidPurchaseAsync(
        string userId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        return _purchaseRepository.HasPaidPurchaseAsync(userId, resourceId, cancellationToken);
    }

    private static string GenerateReference(DateTime utcNow)
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        var suffix = Convert.ToHexString(bytes);
        return $"PAY-{utcNow:yyyyMMdd}-{suffix}";
    }
}
