using System.Reflection;
using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Tests;

public class Part4AuthAndUserManagementTests
{
    [Fact]
    public async Task RegisterStudent_AlwaysAssignsStudentRole_HashesPassword_AndRejectsDuplicateEmail()
    {
        var (authService, userRepo) = CreateAuthSystem();

        var first = await authService.RegisterStudentAsync(
            "Maya Patel",
            "  Maya.Patel@Campus.EDU ",
            "Computer Science",
            "StrongPass!123");

        Assert.True(first.Succeeded);
        Assert.NotNull(first.Data);
        Assert.Equal(UserRole.Student, first.Data!.Role);
        Assert.Equal("maya.patel@campus.edu", first.Data.Email);
        Assert.NotEqual("StrongPass!123", first.Data.PasswordHash);

        var duplicate = await authService.RegisterStudentAsync(
            "Another User",
            "maya.patel@campus.edu",
            "Math",
            "AnotherPass!123");

        Assert.False(duplicate.Succeeded);
        Assert.Equal(1, await userRepo.CountAsync());
    }

    [Fact]
    public async Task Authenticate_UsesSameGenericMessage_ForUnknownEmailAndWrongPassword()
    {
        var (authService, _) = CreateAuthSystem();
        await authService.RegisterStudentAsync("Maya Patel", "maya@campus.edu", "CS", "StrongPass!123");

        var unknownEmail = await authService.AuthenticateAsync("missing@campus.edu", "AnyPass!123");
        var wrongPassword = await authService.AuthenticateAsync("maya@campus.edu", "WrongPass!123");

        Assert.False(unknownEmail.Succeeded);
        Assert.False(wrongPassword.Succeeded);
        Assert.Equal(AuthService.InvalidCredentialsMessage, unknownEmail.ErrorMessage);
        Assert.Equal(AuthService.InvalidCredentialsMessage, wrongPassword.ErrorMessage);
    }

    [Fact]
    public async Task Authenticate_LocksAccountAfterFiveFailedAttempts_AndUnlocksAfterCooldown()
    {
        var (authService, userRepo) = CreateAuthSystem();
        await authService.RegisterStudentAsync("Daniel Kim", "daniel@campus.edu", "SE", "CorrectPass!123");

        var t0 = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

        for (var i = 1; i <= 4; i++)
        {
            var attempt = await authService.AuthenticateAsync("daniel@campus.edu", "BadPass", t0.AddSeconds(i));
            Assert.False(attempt.Succeeded);
            Assert.False(attempt.IsLockedOut);
            Assert.Equal(AuthService.InvalidCredentialsMessage, attempt.ErrorMessage);
        }

        // 5th failed attempt triggers temporary lockout.
        var fifth = await authService.AuthenticateAsync("daniel@campus.edu", "BadPass", t0.AddSeconds(5));
        Assert.False(fifth.Succeeded);
        Assert.True(fifth.IsLockedOut);

        // Even the correct password is blocked while locked out.
        var duringLock = await authService.AuthenticateAsync("daniel@campus.edu", "CorrectPass!123", t0.AddMinutes(5));
        Assert.False(duringLock.Succeeded);
        Assert.True(duringLock.IsLockedOut);

        // After 15 minutes pass, valid credentials succeed and reset failed attempt counter.
        var afterLock = await authService.AuthenticateAsync("daniel@campus.edu", "CorrectPass!123", t0.AddMinutes(16));
        Assert.True(afterLock.Succeeded);
        Assert.NotNull(afterLock.Principal);

        var updatedUser = await userRepo.GetByEmailAsync("daniel@campus.edu");
        Assert.NotNull(updatedUser);
        Assert.Equal(0, updatedUser!.FailedLoginAttempts);
        Assert.Null(updatedUser.LockoutEndUtc);
    }

    [Fact]
    public async Task Authenticate_RejectsDeactivatedUser()
    {
        var (authService, userRepo) = CreateAuthSystem();
        var reg = await authService.RegisterStudentAsync("Sofia Alvarez", "sofia@campus.edu", "IS", "StrongPass!123");
        reg.Data!.IsActive = false;
        await userRepo.UpdateAsync(reg.Data);

        var result = await authService.AuthenticateAsync("sofia@campus.edu", "StrongPass!123");

        Assert.False(result.Succeeded);
        Assert.True(result.IsDeactivated);
    }

    [Fact]
    public async Task UserManagement_AllowsCreatingLibrarian_AndBlocksAdminSelfDeactivation()
    {
        var (_, userRepo) = CreateAuthSystem();
        var admin = new User
        {
            FullName = "Marcus Reid",
            Email = "admin@library.local",
            Role = UserRole.Admin,
            Department = "Systems",
            IsActive = true
        };
        await userRepo.CreateAsync(admin);

        var service = new UserManagementService(
            userRepo,
            new InMemoryActivityLogRepository(),
            new PasswordHasher<User>(),
            NullLogger<UserManagementService>.Instance);

        var librarianResult = await service.CreateLibrarianAsync(
            "Elena Vance",
            "elena@library.local",
            "Circulation",
            "LibPass!123",
            admin.Id);

        Assert.True(librarianResult.Succeeded);
        Assert.Equal(UserRole.Librarian, librarianResult.Data!.Role);

        var selfDeactivate = await service.SetUserActiveStatusAsync(admin.Id, admin.Id, isActive: false);
        Assert.False(selfDeactivate.Succeeded);
        Assert.True((await userRepo.GetByIdAsync(admin.Id))!.IsActive);

        var deactivateLibrarian = await service.SetUserActiveStatusAsync(librarianResult.Data.Id, admin.Id, isActive: false);
        Assert.True(deactivateLibrarian.Succeeded);
        Assert.False((await userRepo.GetByIdAsync(librarianResult.Data.Id))!.IsActive);
    }

    [Fact]
    public async Task AccountController_LoginRedirectsEachRoleToItsDashboard()
    {
        var (authService, userRepo) = CreateAuthSystem();
        var hasher = new PasswordHasher<User>();

        var admin = new User { FullName = "Admin", Email = "admin@library.local", Role = UserRole.Admin, IsActive = true };
        admin.PasswordHash = hasher.HashPassword(admin, "Pass!1234");
        await userRepo.CreateAsync(admin);

        var librarian = new User { FullName = "Librarian", Email = "lib@library.local", Role = UserRole.Librarian, IsActive = true };
        librarian.PasswordHash = hasher.HashPassword(librarian, "Pass!1234");
        await userRepo.CreateAsync(librarian);

        await authService.RegisterStudentAsync("Student", "stud@library.local", "CS", "Pass!1234");

        var controller = CreateAccountControllerWithHttpContext(authService);

        var adminRedirect = Assert.IsType<RedirectToActionResult>(
            await controller.Login(new LoginViewModel { Email = "admin@library.local", Password = "Pass!1234" }, CancellationToken.None));
        Assert.Equal("Admin", adminRedirect.ActionName);
        Assert.Equal("Dashboard", adminRedirect.ControllerName);

        var librarianRedirect = Assert.IsType<RedirectToActionResult>(
            await controller.Login(new LoginViewModel { Email = "lib@library.local", Password = "Pass!1234" }, CancellationToken.None));
        Assert.Equal("Librarian", librarianRedirect.ActionName);
        Assert.Equal("Dashboard", librarianRedirect.ControllerName);

        var studentRedirect = Assert.IsType<RedirectToActionResult>(
            await controller.Login(new LoginViewModel { Email = "stud@library.local", Password = "Pass!1234" }, CancellationToken.None));
        Assert.Equal("Student", studentRedirect.ActionName);
        Assert.Equal("Dashboard", studentRedirect.ControllerName);
    }

    [Fact]
    public void ProtectedControllers_HaveExpectedAuthorizeRolesAttributes()
    {
        var usersAuth = typeof(UsersController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(usersAuth);
        Assert.Equal(nameof(UserRole.Admin), usersAuth!.Roles);

        var studentAuth = typeof(DashboardController).GetMethod(nameof(DashboardController.Student))!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal(nameof(UserRole.Student), studentAuth?.Roles);

        var librarianAuth = typeof(DashboardController).GetMethod(nameof(DashboardController.Librarian))!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal(nameof(UserRole.Librarian), librarianAuth?.Roles);

        var adminAuth = typeof(DashboardController).GetMethod(nameof(DashboardController.Admin))!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal(nameof(UserRole.Admin), adminAuth?.Roles);
    }

    private static (AuthService AuthService, InMemoryUserRepository UserRepo) CreateAuthSystem()
    {
        var userRepo = new InMemoryUserRepository();
        var activityRepo = new InMemoryActivityLogRepository();
        var authService = new AuthService(
            userRepo,
            activityRepo,
            new PasswordHasher<User>(),
            new NoOpEventPublisher(),
            NullLogger<AuthService>.Instance);

        return (authService, userRepo);
    }

    private sealed class NoOpEventPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent => Task.CompletedTask;
    }

    private static AccountController CreateAccountControllerWithHttpContext(IAuthService authService)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuthenticationService, NoOpAuthenticationService>();
        services.AddSingleton<ITempDataDictionaryFactory, NoOpTempDataFactory>();
        services.AddSingleton<IUrlHelperFactory, UrlHelperFactory>();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider()
        };

        return new AccountController(authService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext,
                RouteData = new RouteData()
            },
            TempData = new TempDataDictionary(httpContext, new NoOpTempDataProvider())
        };
    }

    private sealed class NoOpAuthenticationService : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Task.FromResult(AuthenticateResult.NoResult());
        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }

    private sealed class NoOpTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class NoOpTempDataFactory : ITempDataDictionaryFactory
    {
        public ITempDataDictionary GetTempData(HttpContext context) => new TempDataDictionary(context, new NoOpTempDataProvider());
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly List<User> _items = [];

        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(u => u.Id == id));

        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
        {
            var normalized = User.NormalizeEmail(email);
            return Task.FromResult(_items.FirstOrDefault(u => u.Email == normalized));
        }

        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.ToList());

        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.Where(u => u.Role == role).ToList());

        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default)
        {
            IEnumerable<User> results = _items;
            if (!string.IsNullOrWhiteSpace(query))
            {
                results = results.Where(u => u.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) || u.Email.Contains(query, StringComparison.OrdinalIgnoreCase));
            }
            if (role.HasValue) results = results.Where(u => u.Role == role.Value);
            if (isActive.HasValue) results = results.Where(u => u.IsActive == isActive.Value);
            return Task.FromResult<IReadOnlyList<User>>(results.ToList());
        }

        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default)
        {
            user.Email = User.NormalizeEmail(user.Email);
            _items.Add(user);
            return Task.FromResult(user);
        }

        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default)
        {
            var idx = _items.FindIndex(u => u.Id == user.Id);
            if (idx < 0) return Task.FromResult(false);
            _items[idx] = user;
            return Task.FromResult(true);
        }

        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<ActivityLog?>(null);
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<ActivityLog>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) => Task.FromResult(log);
    }
}
