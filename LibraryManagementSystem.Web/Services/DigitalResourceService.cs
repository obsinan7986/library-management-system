using System.IO.Compression;
using System.Text;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using Microsoft.AspNetCore.Http;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Manages GridFS digital files (PDF, DOC, DOCX, PPT, PPTX up to 20 MB), access tiers, and HTTP/HTTPS external links attached to books.
/// </summary>
public sealed class DigitalResourceService : IDigitalResourceService
{
    private static readonly byte[] PdfSignature = [0x25, 0x50, 0x44, 0x46, 0x2D]; // %PDF-
    private static readonly byte[] Ole2Signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]; // .doc / .ppt OLE2
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04]; // .docx / .pptx OOXML ZIP

    private readonly IBookRepository _bookRepository;
    private readonly IDigitalResourceRepository _resourceRepository;
    private readonly IDigitalFileStorage _fileStorage;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<DigitalResourceService> _logger;
    private readonly IBorrowRequestRepository? _borrowRequestRepository;
    private readonly IPurchaseRepository? _purchaseRepository;
    private readonly TimeProvider _timeProvider;

    public DigitalResourceService(
        IBookRepository bookRepository,
        IDigitalResourceRepository resourceRepository,
        IDigitalFileStorage fileStorage,
        IEventPublisher eventPublisher,
        ILogger<DigitalResourceService> logger,
        IBorrowRequestRepository? borrowRequestRepository = null,
        TimeProvider? timeProvider = null,
        IPurchaseRepository? purchaseRepository = null)
    {
        _bookRepository = bookRepository;
        _resourceRepository = resourceRepository;
        _fileStorage = fileStorage;
        _eventPublisher = eventPublisher;
        _logger = logger;
        _borrowRequestRepository = borrowRequestRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _purchaseRepository = purchaseRepository;
    }

    public Task<IReadOnlyList<DigitalResource>> GetForBookAsync(
        string bookId,
        CancellationToken cancellationToken = default)
    {
        return _resourceRepository.GetByBookIdAsync(bookId, cancellationToken);
    }

    public async Task<ServiceResult<bool>> ValidateNewFileAsync(
        string? title,
        IFormFile? file,
        bool rightsConfirmed,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default)
    {
        if (!rightsConfirmed)
        {
            return ServiceResult<bool>.Fail("You must confirm that the library has the right to share this file.");
        }

        var accessError = ValidateAccessPricing(accessType, priceKes, out _);
        if (accessError is not null)
        {
            return ServiceResult<bool>.Fail(accessError);
        }

        var validated = await ValidateAndInspectFileAsync(file, cancellationToken);
        if (!validated.Succeeded || validated.Data is null)
        {
            return ServiceResult<bool>.Fail(validated.ErrorMessage ?? "Invalid digital file.");
        }

        await using var uploadStream = validated.Data.Stream;
        var cleanTitle = NormalizeTitle(title, Path.GetFileNameWithoutExtension(validated.Data.SafeFileName));
        if (cleanTitle.Length < 2 || cleanTitle.Length > 150)
        {
            return ServiceResult<bool>.Fail("Resource title must be between 2 and 150 characters.");
        }

        return ServiceResult<bool>.Success(true);
    }

    public ServiceResult<bool> ValidateNewLink(
        string? title,
        string? url,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null)
    {
        var cleanTitle = (title ?? string.Empty).Trim();
        if (cleanTitle.Length < 2 || cleanTitle.Length > 150)
        {
            return ServiceResult<bool>.Fail("Link title must be between 2 and 150 characters.");
        }

        var cleanUrl = (url ?? string.Empty).Trim();
        if (!TryValidateHttpUrl(cleanUrl, out _))
        {
            return ServiceResult<bool>.Fail("Only valid http:// or https:// online links are allowed.");
        }

        var accessError = ValidateAccessPricing(accessType, priceKes, out _);
        if (accessError is not null)
        {
            return ServiceResult<bool>.Fail(accessError);
        }

        return ServiceResult<bool>.Success(true);
    }

    public async Task<ServiceResult<DigitalResource>> AddFileAsync(
        string bookId,
        string? title,
        IFormFile? file,
        bool rightsConfirmed,
        string actingUserId,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null)
        {
            return ServiceResult<DigitalResource>.Fail("Book was not found.");
        }

        if (!rightsConfirmed)
        {
            return ServiceResult<DigitalResource>.Fail(
                "You must confirm that the library has the right to share this file.");
        }

        var accessError = ValidateAccessPricing(accessType, priceKes, out var normalizedPrice);
        if (accessError is not null)
        {
            return ServiceResult<DigitalResource>.Fail(accessError);
        }

        var validated = await ValidateAndInspectFileAsync(file, cancellationToken);
        if (!validated.Succeeded || validated.Data is null)
        {
            return ServiceResult<DigitalResource>.Fail(validated.ErrorMessage ?? "Invalid digital file.");
        }

        var cleanTitle = NormalizeTitle(title, Path.GetFileNameWithoutExtension(validated.Data.SafeFileName));
        if (cleanTitle.Length < 2 || cleanTitle.Length > 150)
        {
            await validated.Data.Stream.DisposeAsync();
            return ServiceResult<DigitalResource>.Fail("Resource title must be between 2 and 150 characters.");
        }

        var storedFileName = GenerateRandomStoredFileName(validated.Data.Extension);

        await using var uploadStream = validated.Data.Stream;
        var gridFsFileId = await _fileStorage.UploadAsync(
            storedFileName,
            uploadStream,
            book.Id,
            validated.Data.ContentType,
            actingUserId,
            cancellationToken);

        var now = DateTime.UtcNow;
        var resource = new DigitalResource
        {
            BookId = book.Id,
            Kind = DigitalResourceKind.File,
            Title = cleanTitle,
            GridFsFileId = gridFsFileId,
            StoredFileName = storedFileName,
            SafeFileName = validated.Data.SafeFileName,
            DetectedExtension = validated.Data.Extension,
            ContentType = validated.Data.ContentType,
            FileSizeBytes = validated.Data.SizeBytes,
            RightsConfirmed = true,
            RightsConfirmedByUserId = actingUserId,
            RightsConfirmedAtUtc = now,
            AccessType = accessType,
            PriceKes = normalizedPrice,
            UploadedByUserId = actingUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        try
        {
            await _resourceRepository.CreateAsync(resource, cancellationToken);
        }
        catch
        {
            await _fileStorage.DeleteAsync(gridFsFileId, cancellationToken);
            throw;
        }

        await _eventPublisher.PublishAsync(
            new DigitalFileUploaded(
                book.Id,
                book.Title,
                resource.Id,
                resource.Title,
                resource.SafeFileName!,
                resource.DetectedExtension!,
                resource.FileSizeBytes,
                IsReplacement: false,
                actingUserId),
            cancellationToken);

        _logger.LogInformation(
            "User {UserId} uploaded digital file {ResourceId} ({Extension}) for book {BookId}.",
            actingUserId,
            resource.Id,
            resource.DetectedExtension,
            book.Id);

        return ServiceResult<DigitalResource>.Success(resource);
    }

    public async Task<ServiceResult<DigitalResource>> ReplaceFileAsync(
        string bookId,
        string resourceId,
        IFormFile? file,
        bool rightsConfirmed,
        string actingUserId,
        DigitalResourceAccessType? accessType = null,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null)
        {
            return ServiceResult<DigitalResource>.Fail("Book was not found.");
        }

        var existing = await _resourceRepository.GetByIdAsync(resourceId, cancellationToken);
        if (existing is null || !string.Equals(existing.BookId, book.Id, StringComparison.Ordinal) || existing.Kind != DigitalResourceKind.File)
        {
            return ServiceResult<DigitalResource>.Fail("Digital file resource was not found for this book.");
        }

        if (!rightsConfirmed)
        {
            return ServiceResult<DigitalResource>.Fail(
                "You must confirm that the library has the right to share this replacement file.");
        }

        var effectiveAccessType = accessType ?? existing.AccessType;
        var effectiveInputPrice = accessType.HasValue ? priceKes : existing.PriceKes;
        var accessError = ValidateAccessPricing(effectiveAccessType, effectiveInputPrice, out var normalizedPrice);
        if (accessError is not null)
        {
            return ServiceResult<DigitalResource>.Fail(accessError);
        }

        var validated = await ValidateAndInspectFileAsync(file, cancellationToken);
        if (!validated.Succeeded || validated.Data is null)
        {
            return ServiceResult<DigitalResource>.Fail(validated.ErrorMessage ?? "Invalid digital file.");
        }

        var oldGridFsId = existing.GridFsFileId;
        var storedFileName = GenerateRandomStoredFileName(validated.Data.Extension);

        await using var uploadStream = validated.Data.Stream;
        var newGridFsFileId = await _fileStorage.UploadAsync(
            storedFileName,
            uploadStream,
            book.Id,
            validated.Data.ContentType,
            actingUserId,
            cancellationToken);

        var now = DateTime.UtcNow;
        existing.GridFsFileId = newGridFsFileId;
        existing.StoredFileName = storedFileName;
        existing.SafeFileName = validated.Data.SafeFileName;
        existing.DetectedExtension = validated.Data.Extension;
        existing.ContentType = validated.Data.ContentType;
        existing.FileSizeBytes = validated.Data.SizeBytes;
        existing.RightsConfirmed = true;
        existing.RightsConfirmedByUserId = actingUserId;
        existing.RightsConfirmedAtUtc = now;
        existing.AccessType = effectiveAccessType;
        existing.PriceKes = normalizedPrice;
        existing.UpdatedAtUtc = now;

        var updated = await _resourceRepository.UpdateAsync(existing, cancellationToken);
        if (!updated)
        {
            await _fileStorage.DeleteAsync(newGridFsFileId, cancellationToken);
            return ServiceResult<DigitalResource>.Fail("Could not update the digital resource record.");
        }

        if (!string.IsNullOrWhiteSpace(oldGridFsId))
        {
            await _fileStorage.DeleteAsync(oldGridFsId, cancellationToken);
        }

        await _eventPublisher.PublishAsync(
            new DigitalFileUploaded(
                book.Id,
                book.Title,
                existing.Id,
                existing.Title,
                existing.SafeFileName!,
                existing.DetectedExtension!,
                existing.FileSizeBytes,
                IsReplacement: true,
                actingUserId),
            cancellationToken);

        return ServiceResult<DigitalResource>.Success(existing);
    }

    public async Task<ServiceResult<DigitalResource>> AddLinkAsync(
        string bookId,
        string? title,
        string? url,
        string actingUserId,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null)
        {
            return ServiceResult<DigitalResource>.Fail("Book was not found.");
        }

        var cleanTitle = (title ?? string.Empty).Trim();
        if (cleanTitle.Length < 2 || cleanTitle.Length > 150)
        {
            return ServiceResult<DigitalResource>.Fail("Link title must be between 2 and 150 characters.");
        }

        var cleanUrl = (url ?? string.Empty).Trim();
        if (!TryValidateHttpUrl(cleanUrl, out var validatedUri))
        {
            return ServiceResult<DigitalResource>.Fail("Only valid http:// or https:// online links are allowed.");
        }

        var accessError = ValidateAccessPricing(accessType, priceKes, out var normalizedPrice);
        if (accessError is not null)
        {
            return ServiceResult<DigitalResource>.Fail(accessError);
        }

        var now = DateTime.UtcNow;
        var resource = new DigitalResource
        {
            BookId = book.Id,
            Kind = DigitalResourceKind.Link,
            Title = cleanTitle,
            Url = validatedUri.AbsoluteUri,
            AccessType = accessType,
            PriceKes = normalizedPrice,
            UploadedByUserId = actingUserId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await _resourceRepository.CreateAsync(resource, cancellationToken);

        await _eventPublisher.PublishAsync(
            new DigitalLinkAdded(book.Id, book.Title, resource.Id, resource.Title, resource.Url, actingUserId),
            cancellationToken);

        return ServiceResult<DigitalResource>.Success(resource);
    }

    public async Task<ServiceResult<bool>> RemoveResourceAsync(
        string bookId,
        string resourceId,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null)
        {
            return ServiceResult<bool>.Fail("Book was not found.");
        }

        var existing = await _resourceRepository.GetByIdAsync(resourceId, cancellationToken);
        if (existing is null || !string.Equals(existing.BookId, book.Id, StringComparison.Ordinal))
        {
            return ServiceResult<bool>.Fail("Digital resource was not found for this book.");
        }

        var deleted = await _resourceRepository.DeleteAsync(existing.Id, cancellationToken);
        if (!deleted)
        {
            return ServiceResult<bool>.Fail("Unable to remove digital resource.");
        }

        if (existing.Kind == DigitalResourceKind.File && !string.IsNullOrWhiteSpace(existing.GridFsFileId))
        {
            await _fileStorage.DeleteAsync(existing.GridFsFileId, cancellationToken);
        }

        await _eventPublisher.PublishAsync(
            new DigitalResourceRemoved(book.Id, book.Title, existing.Id, existing.Title, existing.Kind, actingUserId),
            cancellationToken);

        return ServiceResult<bool>.Success(true);
    }

    public async Task<DigitalResourceAccessDecision> AuthorizeOpenAsync(
        string bookId,
        string resourceId,
        bool isStaff,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(actingUserId))
        {
            return new DigitalResourceAccessDecision(
                Allowed: false,
                IsAccessEnded: false,
                ShouldOpenInlinePdf: false,
                ErrorMessage: "Please sign in to open digital resources.");
        }

        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null || (book.IsArchived && !isStaff))
        {
            return new DigitalResourceAccessDecision(
                Allowed: false,
                IsAccessEnded: false,
                ShouldOpenInlinePdf: false,
                ErrorMessage: "Book was not found.");
        }

        var resource = await _resourceRepository.GetByIdAsync(resourceId, cancellationToken);
        if (resource is null || !string.Equals(resource.BookId, book.Id, StringComparison.Ordinal))
        {
            return new DigitalResourceAccessDecision(
                Allowed: false,
                IsAccessEnded: false,
                ShouldOpenInlinePdf: false,
                ErrorMessage: "Requested digital resource was not found.");
        }

        var isInlinePdf = resource.Kind == DigitalResourceKind.File
            && string.Equals(resource.DetectedExtension, ".pdf", StringComparison.OrdinalIgnoreCase);

        if (isStaff)
        {
            return new DigitalResourceAccessDecision(
                Allowed: true,
                IsAccessEnded: false,
                ShouldOpenInlinePdf: isInlinePdf,
                ErrorMessage: null,
                Resource: resource,
                Book: book);
        }

        BorrowRequest? activeLoan = null;
        if (resource.AccessType == DigitalResourceAccessType.BorrowToRead && _borrowRequestRepository is not null)
        {
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            var userRequests = await _borrowRequestRepository.GetByUserIdAsync(actingUserId, cancellationToken);
            var bookLoans = userRequests
                .Where(r => string.Equals(r.BookId, book.Id, StringComparison.Ordinal))
                .ToList();

            activeLoan = bookLoans.FirstOrDefault(r =>
                r.Status == BorrowRequestStatus.Approved
                && r.ReturnDateUtc is null
                && r.DueDateUtc.HasValue
                && utcNow <= r.DueDateUtc.Value);

            if (activeLoan is null)
            {
                var hadCompletedOrExpiredLoan = bookLoans.Any(r =>
                    r.Status == BorrowRequestStatus.Returned
                    || (r.Status == BorrowRequestStatus.Approved
                        && (r.ReturnDateUtc is not null || (r.DueDateUtc.HasValue && utcNow > r.DueDateUtc.Value))));

                var message = hadCompletedOrExpiredLoan
                    ? "Your reading access has ended because this book was returned or its due date has passed. Borrow the book again to continue reading."
                    : "This Borrow-to-Read resource requires an active, approved loan of this book before its due date.";

                return new DigitalResourceAccessDecision(
                    Allowed: false,
                    IsAccessEnded: hadCompletedOrExpiredLoan,
                    ShouldOpenInlinePdf: isInlinePdf,
                    ErrorMessage: message,
                    Resource: resource,
                    Book: book);
            }
        }
        else if (resource.AccessType == DigitalResourceAccessType.Paid)
        {
            var isPaid = _purchaseRepository is not null
                && await _purchaseRepository.HasPaidPurchaseAsync(actingUserId, resource.Id, cancellationToken);

            if (!isPaid)
            {
                var priceLabel = resource.PriceKes.HasValue
                    ? $"KES {resource.PriceKes.Value:N2}"
                    : "payment";
                return new DigitalResourceAccessDecision(
                    Allowed: false,
                    IsAccessEnded: false,
                    ShouldOpenInlinePdf: isInlinePdf,
                    ErrorMessage: $"Purchase required ({priceLabel}) to download this resource.",
                    Resource: resource,
                    Book: book,
                    RequiresPayment: true);
            }
        }

        return new DigitalResourceAccessDecision(
            Allowed: true,
            IsAccessEnded: false,
            ShouldOpenInlinePdf: isInlinePdf,
            ErrorMessage: null,
            Resource: resource,
            Book: book,
            ActiveLoan: activeLoan);
    }

    public async Task<DigitalResourceAccessDecision> PrepareViewerAsync(
        string bookId,
        string resourceId,
        bool isStaff,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var decision = await AuthorizeOpenAsync(bookId, resourceId, isStaff, actingUserId, cancellationToken);
        if (!decision.Allowed || decision.Resource is null || decision.Book is null)
        {
            return decision;
        }

        if (decision.Resource.Kind != DigitalResourceKind.File
            || !string.Equals(decision.Resource.DetectedExtension, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return new DigitalResourceAccessDecision(
                Allowed: false,
                IsAccessEnded: false,
                ShouldOpenInlinePdf: false,
                ErrorMessage: "The inline reader supports PDF documents only.",
                Resource: decision.Resource,
                Book: decision.Book,
                ActiveLoan: decision.ActiveLoan);
        }

        if (decision.ActiveLoan is not null)
        {
            await TryPublishFirstOpenAsync(decision.ActiveLoan, decision.Book, decision.Resource, actingUserId, cancellationToken);
        }

        return decision;
    }

    public async Task<ServiceResult<DigitalResourceDownload>> OpenFileContentAsync(
        string bookId,
        string resourceId,
        bool isStaff,
        string actingUserId,
        bool inlinePdfOnly = false,
        CancellationToken cancellationToken = default)
    {
        var decision = await AuthorizeOpenAsync(bookId, resourceId, isStaff, actingUserId, cancellationToken);
        if (!decision.Allowed || decision.Resource is null || decision.Book is null)
        {
            return ServiceResult<DigitalResourceDownload>.Fail(decision.ErrorMessage ?? "Access denied.");
        }

        var book = decision.Book;
        var resource = decision.Resource;
        if (resource.Kind != DigitalResourceKind.File || string.IsNullOrWhiteSpace(resource.GridFsFileId))
        {
            return ServiceResult<DigitalResourceDownload>.Fail("Requested digital file was not found.");
        }

        var ext = resource.DetectedExtension ?? ".pdf";
        var isPdf = string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase);
        if (inlinePdfOnly && !isPdf)
        {
            return ServiceResult<DigitalResourceDownload>.Fail("Inline reader supports PDF documents only.");
        }

        var stream = await _fileStorage.OpenDownloadStreamAsync(resource.GridFsFileId, cancellationToken);
        if (stream is null)
        {
            return ServiceResult<DigitalResourceDownload>.Fail("The stored file could not be found in GridFS.");
        }

        if (decision.ActiveLoan is not null)
        {
            await TryPublishFirstOpenAsync(decision.ActiveLoan, book, resource, actingUserId, cancellationToken);
        }

        var safeFileName = SanitizeFileName(resource.SafeFileName ?? resource.Title, ext);
        var contentType = ResolveContentType(ext);

        await _eventPublisher.PublishAsync(
            new DigitalFileDownloaded(book.Id, book.Title, resource.Id, resource.Title, safeFileName, actingUserId),
            cancellationToken);

        return ServiceResult<DigitalResourceDownload>.Success(
            new DigitalResourceDownload(stream, contentType, safeFileName, isPdf));
    }

    public Task<ServiceResult<DigitalResourceDownload>> PrepareDownloadAsync(
        string bookId,
        string resourceId,
        bool canViewArchived,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        return OpenFileContentAsync(
            bookId,
            resourceId,
            isStaff: canViewArchived,
            actingUserId: actingUserId,
            inlinePdfOnly: false,
            cancellationToken: cancellationToken);
    }

    private async Task TryPublishFirstOpenAsync(
        BorrowRequest activeLoan,
        Book book,
        DigitalResource resource,
        string actingUserId,
        CancellationToken cancellationToken)
    {
        if (_borrowRequestRepository is null)
        {
            return;
        }

        var isFirstOpen = await _borrowRequestRepository.TryRecordResourceFirstOpenAsync(
            activeLoan.Id,
            resource.Id,
            cancellationToken);

        if (isFirstOpen)
        {
            await _eventPublisher.PublishAsync(
                new DigitalResourceFirstOpened(
                    book.Id,
                    book.Title,
                    resource.Id,
                    resource.Title,
                    activeLoan.Id,
                    actingUserId),
                cancellationToken);
        }
    }

    public static bool TryValidateHttpUrl(string? url, out Uri validatedUri)
    {
        validatedUri = null!;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (trimmed.Length > 1000)
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        validatedUri = uri;
        return true;
    }

    public static string SanitizeFileName(string? originalFileName, string requiredExtension)
    {
        var ext = requiredExtension.StartsWith('.') ? requiredExtension.ToLowerInvariant() : $".{requiredExtension.ToLowerInvariant()}";
        var normalizedInput = (originalFileName ?? string.Empty).Replace('\\', '/');
        var lastSegment = normalizedInput.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        var baseName = Path.GetFileNameWithoutExtension(lastSegment);

        var sb = new StringBuilder(64);
        var previousWasDash = false;

        foreach (var ch in baseName)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(ch);
                previousWasDash = false;
            }
            else if (ch is '-' or '_' or ' ')
            {
                if (!previousWasDash && sb.Length > 0)
                {
                    sb.Append('-');
                    previousWasDash = true;
                }
            }
        }

        var cleaned = sb.ToString().Trim('-', '_');
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = "book-resource";
        }
        else if (cleaned.Length > 72)
        {
            cleaned = cleaned[..72].TrimEnd('-');
        }

        return $"{cleaned}{ext}";
    }

    private static async Task<ServiceResult<ValidatedDigitalFile>> ValidateAndInspectFileAsync(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length <= 0)
        {
            return ServiceResult<ValidatedDigitalFile>.Fail("Please select a non-empty file to upload.");
        }

        if (file.Length > IDigitalResourceService.MaxFileSizeBytes)
        {
            return ServiceResult<ValidatedDigitalFile>.Fail("Digital file must be 20 MB or smaller.");
        }

        var declaredExt = Path.GetExtension(file.FileName)?.ToLowerInvariant();
        if (declaredExt is not (".pdf" or ".doc" or ".docx" or ".ppt" or ".pptx"))
        {
            return ServiceResult<ValidatedDigitalFile>.Fail("Only PDF, DOC, DOCX, PPT, and PPTX files are allowed.");
        }

        var bufferStream = new MemoryStream();
        await using (var incoming = file.OpenReadStream())
        {
            var chunk = new byte[81920];
            int bytesRead;
            while ((bytesRead = await incoming.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (bufferStream.Length + bytesRead > IDigitalResourceService.MaxFileSizeBytes)
                {
                    await bufferStream.DisposeAsync();
                    return ServiceResult<ValidatedDigitalFile>.Fail("Digital file must be 20 MB or smaller.");
                }

                await bufferStream.WriteAsync(chunk.AsMemory(0, bytesRead), cancellationToken);
            }
        }

        if (bufferStream.Length <= 0)
        {
            await bufferStream.DisposeAsync();
            return ServiceResult<ValidatedDigitalFile>.Fail("Uploaded file cannot be empty.");
        }

        if (bufferStream.Length > IDigitalResourceService.MaxFileSizeBytes)
        {
            await bufferStream.DisposeAsync();
            return ServiceResult<ValidatedDigitalFile>.Fail("Digital file must be 20 MB or smaller.");
        }

        bufferStream.Position = 0;
        var matchesContent = declaredExt switch
        {
            ".pdf" => HasPrefix(bufferStream, PdfSignature),
            ".doc" => HasPrefix(bufferStream, Ole2Signature),
            ".docx" => IsValidOpenXmlArchive(bufferStream, "word/"),
            ".ppt" => HasPrefix(bufferStream, Ole2Signature),
            ".pptx" => IsValidOpenXmlArchive(bufferStream, "ppt/"),
            _ => false
        };

        if (!matchesContent)
        {
            await bufferStream.DisposeAsync();
            return ServiceResult<ValidatedDigitalFile>.Fail(
                $"File content does not match a valid {declaredExt.TrimStart('.').ToUpperInvariant()} document.");
        }

        bufferStream.Position = 0;
        var safeFileName = SanitizeFileName(file.FileName, declaredExt);
        var contentType = ResolveContentType(declaredExt);

        return ServiceResult<ValidatedDigitalFile>.Success(
            new ValidatedDigitalFile(bufferStream, safeFileName, declaredExt, contentType, bufferStream.Length));
    }

    private static bool HasPrefix(Stream stream, byte[] signature)
    {
        if (stream.Length < signature.Length)
        {
            return false;
        }

        stream.Position = 0;
        var header = new byte[signature.Length];
        var totalRead = 0;
        while (totalRead < signature.Length)
        {
            var read = stream.Read(header, totalRead, signature.Length - totalRead);
            if (read == 0)
            {
                return false;
            }
            totalRead += read;
        }

        return header.AsSpan().SequenceEqual(signature);
    }

    private static bool IsValidOpenXmlArchive(Stream stream, string requiredFolderPrefix)
    {
        if (!HasPrefix(stream, ZipSignature))
        {
            return false;
        }

        try
        {
            stream.Position = 0;
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var hasContentTypes = archive.Entries.Any(e =>
                string.Equals(e.FullName, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase));
            var hasRequiredFolder = archive.Entries.Any(e =>
                e.FullName.StartsWith(requiredFolderPrefix, StringComparison.OrdinalIgnoreCase));

            return hasContentTypes && hasRequiredFolder;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static string ResolveContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream"
    };

    private static string GenerateRandomStoredFileName(string normalizedExtension)
    {
        var ext = normalizedExtension.StartsWith('.') ? normalizedExtension.ToLowerInvariant() : $".{normalizedExtension.ToLowerInvariant()}";
        return $"{Guid.NewGuid():N}{ext}";
    }

    private static string? ValidateAccessPricing(
        DigitalResourceAccessType accessType,
        decimal? priceKes,
        out decimal? normalizedPrice)
    {
        normalizedPrice = null;

        if (!Enum.IsDefined(accessType))
        {
            return "Select a valid resource access type.";
        }

        if (accessType == DigitalResourceAccessType.Paid)
        {
            if (!priceKes.HasValue || priceKes.Value <= 0m)
            {
                return "Enter a price in KES greater than 0 for Paid resources.";
            }

            if (priceKes.Value > 100_000m)
            {
                return "Price in KES cannot exceed 100,000.";
            }

            normalizedPrice = decimal.Round(priceKes.Value, 2, MidpointRounding.AwayFromZero);
        }

        return null;
    }

    private static string NormalizeTitle(string? title, string fallbackBaseName)
    {
        var candidate = string.IsNullOrWhiteSpace(title) ? fallbackBaseName : title.Trim();
        return string.IsNullOrWhiteSpace(candidate) ? "Digital Resource" : candidate;
    }

    private sealed record ValidatedDigitalFile(
        MemoryStream Stream,
        string SafeFileName,
        string Extension,
        string ContentType,
        long SizeBytes);
}
