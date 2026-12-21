using System.Security.Claims;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Handles student registration, cookie credential verification, lockout enforcement, and profile/password updates.
/// </summary>
public sealed class AuthService : IAuthService
{
    public const int MaxFailedLoginAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public const string InvalidCredentialsMessage = "Invalid email or password.";

    private readonly IUserRepository _userRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly IPasswordHasher<User> _passwordHasher;
    private readonly IEventPublisher _eventPublisher;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        IUserRepository userRepository,
        IActivityLogRepository activityLogRepository,
        IPasswordHasher<User> passwordHasher,
        IEventPublisher eventPublisher,
        ILogger<AuthService> logger)
    {
        _userRepository = userRepository;
        _activityLogRepository = activityLogRepository;
        _passwordHasher = passwordHasher;
        _eventPublisher = eventPublisher;
        _logger = logger;
    }

    public async Task<ServiceResult<User>> RegisterStudentAsync(
        string fullName,
        string email,
        string department,
        string password,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = User.NormalizeEmail(email);

        var existing = await _userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);
        if (existing is not null)
        {
            return ServiceResult<User>.Fail("An account with this email address already exists.");
        }

        // Always enforce Student role server-side during self-registration.
        var user = new User
        {
            FullName = fullName.Trim(),
            Email = normalizedEmail,
            Department = department.Trim(),
            Role = UserRole.Student,
            IsActive = true,
            FailedLoginAttempts = 0,
            LockoutEndUtc = null,
            CreatedAtUtc = DateTime.UtcNow
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, password);

        try
        {
            await _userRepository.CreateAsync(user, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<User>.Fail("An account with this email address already exists.");
        }

        await _eventPublisher.PublishAsync(
            new StudentRegistered(user.Id, user.FullName, user.Email, user.Department),
            cancellationToken);

        _logger.LogInformation("Registered new Student account {UserId}.", user.Id);
        return ServiceResult<User>.Success(user);
    }

    public async Task<AuthResult> AuthenticateAsync(
        string email,
        string password,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return AuthResult.Fail(InvalidCredentialsMessage);
        }

        var now = utcNow ?? DateTime.UtcNow;
        var normalizedEmail = User.NormalizeEmail(email);
        var user = await _userRepository.GetByEmailAsync(normalizedEmail, cancellationToken);

        if (user is null)
        {
            return AuthResult.Fail(InvalidCredentialsMessage);
        }

        if (user.IsLockedOut(now))
        {
            var remainingMinutes = Math.Max(1, (int)Math.Ceiling((user.LockoutEndUtc!.Value - now).TotalMinutes));
            return AuthResult.LockedOut(
                $"Your account is temporarily locked due to multiple failed login attempts. Try again in {remainingMinutes} minute(s).");
        }

        var verification = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verification == PasswordVerificationResult.Failed)
        {
            // Clear an expired lockout counter before counting new failures.
            if (user.LockoutEndUtc.HasValue && now >= user.LockoutEndUtc.Value)
            {
                user.FailedLoginAttempts = 0;
                user.LockoutEndUtc = null;
            }

            user.FailedLoginAttempts++;

            if (user.FailedLoginAttempts >= MaxFailedLoginAttempts)
            {
                user.LockoutEndUtc = now.Add(LockoutDuration);
                await _userRepository.UpdateAsync(user, cancellationToken);

                _logger.LogWarning("Locked account {UserId} for {Minutes} minutes after {Attempts} failed attempts.",
                    user.Id, LockoutDuration.TotalMinutes, user.FailedLoginAttempts);

                return AuthResult.LockedOut(
                    $"Your account has been temporarily locked after {MaxFailedLoginAttempts} failed login attempts. Try again in {(int)LockoutDuration.TotalMinutes} minutes.");
            }

            await _userRepository.UpdateAsync(user, cancellationToken);
            return AuthResult.Fail(InvalidCredentialsMessage);
        }

        if (!user.IsActive)
        {
            _logger.LogWarning("Blocked sign-in for deactivated user {UserId}.", user.Id);
            return AuthResult.Deactivated("Your account has been deactivated. Please contact an administrator.");
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = _passwordHasher.HashPassword(user, password);
        }

        if (user.FailedLoginAttempts > 0 || user.LockoutEndUtc.HasValue || verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.FailedLoginAttempts = 0;
            user.LockoutEndUtc = null;
            await _userRepository.UpdateAsync(user, cancellationToken);
        }

        var principal = CreatePrincipal(user);

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = user.Id,
            Action = "UserLoggedIn",
            EntityType = nameof(User),
            EntityId = user.Id,
            Details = $"{user.Role} '{user.Email}' signed in."
        }, cancellationToken);

        return AuthResult.Success(user, principal);
    }

    public async Task<ServiceResult> ChangePasswordAsync(
        string userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            return ServiceResult.Fail("Your account is unavailable.");
        }

        var verify = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword);
        if (verify == PasswordVerificationResult.Failed)
        {
            return ServiceResult.Fail("Current password is incorrect.");
        }

        user.PasswordHash = _passwordHasher.HashPassword(user, newPassword);
        await _userRepository.UpdateAsync(user, cancellationToken);

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = user.Id,
            Action = "PasswordChanged",
            EntityType = nameof(User),
            EntityId = user.Id,
            Details = $"User '{user.Email}' changed their password."
        }, cancellationToken);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult<User>> UpdateProfileAsync(
        string userId,
        string fullName,
        string department,
        CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null || !user.IsActive)
        {
            return ServiceResult<User>.Fail("Your account is unavailable.");
        }

        user.FullName = fullName.Trim();
        user.Department = department.Trim();
        await _userRepository.UpdateAsync(user, cancellationToken);

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = user.Id,
            Action = "ProfileUpdated",
            EntityType = nameof(User),
            EntityId = user.Id,
            Details = $"User '{user.Email}' updated their profile."
        }, cancellationToken);

        return ServiceResult<User>.Success(user);
    }

    public Task<User?> GetUserByIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return _userRepository.GetByIdAsync(userId, cancellationToken);
    }

    public static ClaimsPrincipal CreatePrincipal(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("Department", user.Department)
        };

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }
}
