namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Validates (size + magic bytes), stores with random filenames, and cleans up uploaded JPG/PNG book covers.
/// </summary>
public sealed class CoverImageService : ICoverImageService
{
    private const string UploadsRelativePrefix = "/uploads/covers/";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly string _webRootPath;
    private readonly string _uploadsDirectory;
    private readonly ILogger<CoverImageService> _logger;

    public CoverImageService(IWebHostEnvironment environment, ILogger<CoverImageService> logger)
    {
        _webRootPath = string.IsNullOrWhiteSpace(environment.WebRootPath)
            ? Path.Combine(environment.ContentRootPath, "wwwroot")
            : environment.WebRootPath;

        _uploadsDirectory = Path.Combine(_webRootPath, "uploads", "covers");
        _logger = logger;
    }

    public async Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default)
    {
        if (file is null || file.Length == 0)
        {
            return ServiceResult<string>.Fail("Uploaded cover image cannot be empty.");
        }

        if (file.Length > ICoverImageService.MaxFileSizeBytes)
        {
            return ServiceResult<string>.Fail("Cover image must be 2 MB or smaller.");
        }

        await using var stream = file.OpenReadStream();
        var detectedExtension = await DetectImageFormatAsync(stream, cancellationToken);
        if (detectedExtension is null)
        {
            return ServiceResult<string>.Fail("Only valid JPG or PNG image files are allowed.");
        }

        var originalExtension = Path.GetExtension(file.FileName)?.ToLowerInvariant();
        if (!string.IsNullOrEmpty(originalExtension) && !IsExtensionCompatible(originalExtension, detectedExtension))
        {
            return ServiceResult<string>.Fail("The uploaded file extension does not match the image content.");
        }

        Directory.CreateDirectory(_uploadsDirectory);

        var randomFileName = $"{Guid.NewGuid():N}{detectedExtension}";
        var physicalPath = Path.Combine(_uploadsDirectory, randomFileName);

        stream.Position = 0;
        await using (var output = new FileStream(physicalPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await stream.CopyToAsync(output, cancellationToken);
        }

        var webPath = $"{UploadsRelativePrefix}{randomFileName}";
        _logger.LogInformation("Stored uploaded book cover at {WebPath}.", webPath);

        return ServiceResult<string>.Success(webPath);
    }

    public void DeleteCoverIfUploaded(string? coverImagePath)
    {
        if (string.IsNullOrWhiteSpace(coverImagePath) ||
            !coverImagePath.StartsWith(UploadsRelativePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var fileName = Path.GetFileName(coverImagePath);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }

        var fullPath = Path.Combine(_uploadsDirectory, fileName);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    public string ResolveEffectiveCoverPath(string? coverImagePath)
    {
        if (string.IsNullOrWhiteSpace(coverImagePath))
        {
            return ICoverImageService.DefaultCoverPath;
        }

        var normalized = coverImagePath.Trim().Replace('\\', '/');
        if (normalized.StartsWith("~/", StringComparison.Ordinal))
        {
            normalized = normalized[1..];
        }

        if (Uri.TryCreate(normalized, UriKind.Absolute, out var externalUri)
            && (externalUri.Scheme == Uri.UriSchemeHttp || externalUri.Scheme == Uri.UriSchemeHttps))
        {
            return externalUri.AbsoluteUri;
        }

        if (!normalized.StartsWith('/'))
        {
            normalized = "/" + normalized.TrimStart('/');
        }

        var webRootFull = Path.GetFullPath(_webRootPath);
        var relative = normalized.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        var candidateFull = Path.GetFullPath(Path.Combine(webRootFull, relative));

        if (!candidateFull.StartsWith(webRootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || !File.Exists(candidateFull))
        {
            return ICoverImageService.DefaultCoverPath;
        }

        return normalized;
    }

    public static async Task<string?> DetectImageFormatAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[8];
        var bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length), cancellationToken);
        if (bytesRead < 3)
        {
            return null;
        }

        // JPEG starts with FF D8 FF
        if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return ".jpg";
        }

        // PNG starts with 89 50 4E 47 0D 0A 1A 0A
        if (bytesRead >= PngSignature.Length && header.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
        {
            return ".png";
        }

        return null;
    }

    private static bool IsExtensionCompatible(string originalExtension, string detectedExtension)
    {
        if (detectedExtension == ".jpg")
        {
            return originalExtension is ".jpg" or ".jpeg";
        }

        return originalExtension == detectedExtension;
    }
}
