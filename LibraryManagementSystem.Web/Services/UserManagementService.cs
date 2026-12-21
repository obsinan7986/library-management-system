using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using Microsoft.AspNetCore.Identity;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Admin-facing user management operations: search, librarian creation, and account activation/deactivation.
/// </summary>
public sealed class UserManagementService : IUserManagementService
{
    private readonly IUserRepository _userRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly ILogger<UserManagementService> _logger;

    public UserManagementService(
        IUserRepository userRepository,
        IActivityLogRepository activityLogRepository,
        IPasswordHasher<User> passwordHasher,
        ILogger<UserManagementService> logger)
    {
        _userRepository = userRepository;
        _activityLogRepository = activityLogRepository;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    public Task<IReadOnlyList<User>> SearchUsersAsync(
        string? query = null,
        UserRole? role = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        return _userRepository.SearchAsync(query, role, isActive, cancellationToken);
    }

    public async Task<ServiceResult<User>> CreateLibrarianAsync(
        string fullName,
        string email,
        string department,
        string password,
        string actingAdminUserId,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = User.NormalizeEmail(email);

        var existing = await _userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);
        if (existing is not null)
        {
            return ServiceResult<User>.Fail("An account with this email address already exists.");
        }

        var librarian = new User
        {
            FullName = fullName.Trim(),
            Email = normalizedEmail,
            Department = department.Trim(),
            Role = UserRole.Librarian,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };
        librarian.PasswordHash = _passwordHasher.HashPassword(librarian, password);

        try
        {
            await _userRepository.CreateAsync(librarian, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<User>.Fail("An account with this email address already exists.");
        }

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = actingAdminUserId,
            Action = "LibrarianCreated",
            EntityType = nameof(User),
            EntityId = librarian.Id,
            Details = $"Admin created librarian account '{librarian.Email}'."
        }, cancellationToken);

        _logger.LogInformation("Admin {AdminId} created Librarian account {LibrarianId}.", actingAdminUserId, librarian.Id);
        return ServiceResult<User>.Success(librarian);
    }

    public async Task<ServiceResult<User>> SetUserActiveStatusAsync(
        string targetUserId,
        string actingAdminUserId,
        bool isActive,
        CancellationToken cancellationToken = default)
    {
        if (!isActive && string.Equals(targetUserId, actingAdminUserId, StringComparison.Ordinal))
        {
            return ServiceResult<User>.Fail("You cannot deactivate your own administrator account.");
        }

        var user = await _userRepository.GetByIdAsync(targetUserId, cancellationToken);
        if (user is null)
        {
            return ServiceResult<User>.Fail("User account was not found.");
        }

        user.IsActive = isActive;
        await _userRepository.UpdateAsync(user, cancellationToken);

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = actingAdminUserId,
            Action = isActive ? "UserActivated" : "UserDeactivated",
            EntityType = nameof(User),
            EntityId = user.Id,
            Details = $"Admin set active status of '{user.Email}' to {isActive}."
        }, cancellationToken);

        _logger.LogInformation("Admin {AdminId} set IsActive={IsActive} for user {TargetUserId}.", actingAdminUserId, isActive, user.Id);
        return ServiceResult<User>.Success(user);
    }
}
