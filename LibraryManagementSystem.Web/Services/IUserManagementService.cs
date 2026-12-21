using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public interface IUserManagementService
{
    Task<IReadOnlyList<User>> SearchUsersAsync(
        string? query = null,
        UserRole? role = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<User>> CreateLibrarianAsync(
        string fullName,
        string email,
        string department,
        string password,
        string actingAdminUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<User>> SetUserActiveStatusAsync(
        string targetUserId,
        string actingAdminUserId,
        bool isActive,
        CancellationToken cancellationToken = default);
}
