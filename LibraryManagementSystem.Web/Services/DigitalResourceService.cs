using System.IO.Compression;
using System.Text;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using Microsoft.AspNetCore.Http;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Manages GridFS digital files (PDF, PPT, PPTX up to 20 MB) and HTTP/HTTPS external links attached to books.
/// </summary>
public sealed class DigitalResourceService : IDigitalResourceService
{
    private static readonly byte[] PdfSignature = [0x25, 0x50, 0x44, 0x46, 0x2D]; // %PDF-
    private static readonly byte[] Ole2Signature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]; // .ppt OLE2
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04]; // .pptx OOXML ZIP

    private readonly IBookRepository _bookRepository;
    private readonly IDigitalResourceRepository _resourceRepository;
    private readonly IDigitalFileStorage _fileStorage;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<DigitalResourceService> _logger;

    public DigitalResourceService(
        IBookRepository bookRepository,
        IDigitalResourceRepository resourceRepository,
        IDigitalFileStorage fileStorage,
        IEventPublisher eventPublisher,
        ILogger<DigitalResourceService> logger)
    {
        _bookRepository = bookRepository;
        _resourceRepository = resourceRepository;
        _fileStorage = fileStorage;
        _eventPublisher = eventPublisher;
        _logger = logger;
    }

    public Task<IReadOnlyList<DigitalResource>> GetForBookAsync(
        string bookId,
        CancellationToken cancellationToken = default)
    {
        return _resourceRepository.GetByBookIdAsync(bookId, cancellationToken);
    }

    public async Task<ServiceResult<DigitalResource>> AddFileAsync(
        string bookId,
        string? title,
        IFormFile? file,
        bool rightsConfirmed,
        string actingUserId,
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

        await using var uploadStream = validated.Data.Stream;
        var gridFsFileId = await _fileStorage.UploadAsync(
            validated.Data.SafeFileName,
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
            SafeFileName = validated.Data.SafeFileName,
            DetectedExtension = validated.Data.Extension,
            ContentType = validated.Data.ContentType,
            FileSizeBytes = validated.Data.SizeBytes,
            RightsConfirmed = true,
            RightsConfirmedByUserId = actingUserId,
            RightsConfirmedAtUtc = now,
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

        var validated = await ValidateAndInspectFileAsync(file, cancellationToken);
        if (!validated.Succeeded || validated.Data is null)
        {
            return ServiceResult<DigitalResource>.Fail(validated.ErrorMessage ?? "Invalid digital file.");
        }

        var oldGridFsId = existing.GridFsFileId;
        await using var uploadStream = validated.Data.Stream;
        var newGridFsFileId = await _fileStorage.UploadAsync(
            validated.Data.SafeFileName,
            uploadStream,
            book.Id,
            validated.Data.ContentType,
            actingUserId,
            cancellationToken);

        var now = DateTime.UtcNow;
        existing.GridFsFileId = newGridFsFileId;
        existing.SafeFileName = validated.Data.SafeFileName;
        existing.DetectedExtension = validated.Data.Extension;
        existing.ContentType = validated.Data.ContentType;
        existing.FileSizeBytes = validated.Data.SizeBytes;
        existing.RightsConfirmed = true;
        existing.RightsConfirmedByUserId = actingUserId;
        existing.RightsConfirmedAtUtc = now;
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

        var now = DateTime.UtcNow;
        var resource = new DigitalResource
        {
            BookId = book.Id,
            Kind = DigitalResourceKind.Link,
            Title = cleanTitle,
            Url = validatedUri.AbsoluteUri,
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

    public async Task<ServiceResult<DigitalResourceDownload>> PrepareDownloadAsync(
        string bookId,
        string resourceId,
        bool canViewArchived,
        string actingUserId,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null || (book.IsArchived && !canViewArchived))
        {
            return ServiceResult<DigitalResourceDownload>.Fail("Book was not found.");
        }

        var resource = await _resourceRepository.GetByIdAsync(resourceId, cancellationToken);
        if (resource is null
            || !string.Equals(resource.BookId, book.Id, StringComparison.Ordinal)
            || resource.Kind != DigitalResourceKind.File
            || string.IsNullOrWhiteSpace(resource.GridFsFileId))
        {
            return ServiceResult<DigitalResourceDownload>.Fail("Requested digital file was not found.");
        }

        var stream = await _fileStorage.OpenDownloadStreamAsync(resource.GridFsFileId, cancellationToken);
        if (stream is null)
        {
            return ServiceResult<DigitalResourceDownload>.Fail("The stored file could not be found in GridFS.");
        }

        var ext = resource.DetectedExtension ?? ".pdf";
        var safeFileName = SanitizeFileName(resource.SafeFileName ?? resource.Title, ext);
        var contentType = ResolveContentType(ext);

        await _eventPublisher.PublishAsync(
            new DigitalFileDownloaded(book.Id, book.Title, resource.Id, resource.Title, safeFileName, actingUserId),
            cancellationToken);

        return ServiceResult<DigitalResourceDownload>.Success(
            new DigitalResourceDownload(stream, contentType, safeFileName));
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
        if (declaredExt is not (".pdf" or ".ppt" or ".pptx"))
        {
            return ServiceResult<ValidatedDigitalFile>.Fail("Only PDF, PPT, and PPTX files are allowed.");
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
            ".ppt" => HasPrefix(bufferStream, Ole2Signature),
            ".pptx" => IsValidPptxArchive(bufferStream),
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

    private static bool IsValidPptxArchive(Stream stream)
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
            var hasPptFolder = archive.Entries.Any(e =>
                e.FullName.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase));

            return hasContentTypes && hasPptFolder;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static string ResolveContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".ppt" => "application/vnd.ms-powerpoint",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream"
    };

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
