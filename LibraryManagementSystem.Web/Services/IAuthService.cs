using System.Security.Claims;
using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public interface IAuthService
{
    Task<ServiceResult<User>> RegisterStudentAsync(
        string fullName,
        string email,
        string department,
        string password,
        CancellationToken cancellationToken = default);

    Task<AuthResult> AuthenticateAsync(
        string email,
        string password,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> ChangePasswordAsync(
        string userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<User>> UpdateProfileAsync(
        string userId,
        string fullName,
        string department,
        CancellationToken cancellationToken = default);

    Task<User?> GetUserByIdAsync(string userId, CancellationToken cancellationToken = default);
}

public sealed record ServiceResult(bool Succeeded, string? ErrorMessage = null)
{
    public static ServiceResult Success() => new(true);
    public static ServiceResult Fail(string errorMessage) => new(false, errorMessage);
}

public sealed record ServiceResult<T>(bool Succeeded, T? Data = default, string? ErrorMessage = null)
{
    public static ServiceResult<T> Success(T data) => new(true, data);
    public static ServiceResult<T> Fail(string errorMessage) => new(false, default, errorMessage);
}

public sealed record AuthResult(
    bool Succeeded,
    User? User = null,
    ClaimsPrincipal? Principal = null,
    string? ErrorMessage = null,
    bool IsLockedOut = false,
    bool IsDeactivated = false)
{
    public static AuthResult Success(User user, ClaimsPrincipal principal)
        => new(true, user, principal);

    public static AuthResult Fail(string message)
        => new(false, ErrorMessage: message);

    public static AuthResult LockedOut(string message)
        => new(false, ErrorMessage: message, IsLockedOut: true);

    public static AuthResult Deactivated(string message)
        => new(false, ErrorMessage: message, IsDeactivated: true);
}
