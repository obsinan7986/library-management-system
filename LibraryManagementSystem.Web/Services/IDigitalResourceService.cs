using LibraryManagementSystem.Web.Models;
using Microsoft.AspNetCore.Http;

namespace LibraryManagementSystem.Web.Services;

public sealed record DigitalResourceDownload(
    Stream Content,
    string ContentType,
    string SafeFileName,
    bool IsPdf = false);

public sealed record DigitalResourceAccessDecision(
    bool Allowed,
    bool IsAccessEnded,
    bool ShouldOpenInlinePdf,
    string? ErrorMessage,
    DigitalResource? Resource = null,
    Book? Book = null,
    BorrowRequest? ActiveLoan = null,
    bool RequiresPayment = false);

public interface IDigitalResourceService
{
    public const long MaxFileSizeBytes = 20L * 1024L * 1024L;

    Task<IReadOnlyList<DigitalResource>> GetForBookAsync(
        string bookId,
        CancellationToken cancellationToken = default);

    Task<DigitalResourceAccessDecision> AuthorizeOpenAsync(
        string bookId,
        string resourceId,
        bool isStaff,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<DigitalResourceAccessDecision> PrepareViewerAsync(
        string bookId,
        string resourceId,
        bool isStaff,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<DigitalResourceDownload>> OpenFileContentAsync(
        string bookId,
        string resourceId,
        bool isStaff,
        string actingUserId,
        bool inlinePdfOnly = false,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<DigitalResource>> AddFileAsync(
        string bookId,
        string? title,
        IFormFile? file,
        bool rightsConfirmed,
        string actingUserId,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<DigitalResource>> ReplaceFileAsync(
        string bookId,
        string resourceId,
        IFormFile? file,
        bool rightsConfirmed,
        string actingUserId,
        DigitalResourceAccessType? accessType = null,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<DigitalResource>> AddLinkAsync(
        string bookId,
        string? title,
        string? url,
        string actingUserId,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<bool>> RemoveResourceAsync(
        string bookId,
        string resourceId,
        string actingUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<bool>> ValidateNewFileAsync(
        string? title,
        IFormFile? file,
        bool rightsConfirmed,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        CancellationToken cancellationToken = default) => Task.FromResult(ServiceResult<bool>.Success(true));

    ServiceResult<bool> ValidateNewLink(
        string? title,
        string? url,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null) => ServiceResult<bool>.Success(true);

    Task<ServiceResult<DigitalResourceDownload>> PrepareDownloadAsync(
        string bookId,
        string resourceId,
        bool canViewArchived,
        string actingUserId,
        CancellationToken cancellationToken = default);
}
