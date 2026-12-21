using Microsoft.AspNetCore.Http;

namespace LibraryManagementSystem.Web.Services;

public interface ICoverImageService
{
    public const string DefaultCoverPath = "/images/default-book-cover.svg";
    public const long MaxFileSizeBytes = 2 * 1024 * 1024;

    Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default);

    void DeleteCoverIfUploaded(string? coverImagePath);

    string ResolveEffectiveCoverPath(string? coverImagePath) =>
        string.IsNullOrWhiteSpace(coverImagePath) ? DefaultCoverPath : coverImagePath.Trim();
}
