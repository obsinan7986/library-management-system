using System.Security.Claims;
using System.Text.Json;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Tests;

public class SidebarRedesignTests
{
    [Fact]
    public void SidebarMenuCatalog_GroupsPerRole_PreservePermissionsAndExpectedGroups()
    {
        var studentPrincipal = CreatePrincipal("u1", "Obsa Tesfaye", UserRole.Student);
        var librarianPrincipal = CreatePrincipal("u2", "Amina Yusuf", UserRole.Librarian);
        var adminPrincipal = CreatePrincipal("u3", "Daniel K.", UserRole.Admin);
        var guestPrincipal = new ClaimsPrincipal(new ClaimsIdentity());

        var badges = new SidebarBadgeCounts(3, 2, 1);

        var studentGroups = SidebarMenuCatalog.BuildGroups(studentPrincipal, "Home", "Index", badges);
        Assert.Equal(["Explore", "My Library", "Tools", "Account"], studentGroups.Select(g => g.Label).ToArray());
        Assert.Equal(
            ["My Books", "My Reservations", "Borrowing History", "My Purchases"],
            studentGroups.Single(g => g.Label == "My Library").Items.Select(i => i.Label).ToArray());
        Assert.Equal(
            ["AI Assistant", "Notifications"],
            studentGroups.Single(g => g.Label == "Tools").Items.Select(i => i.Label).ToArray());
        Assert.DoesNotContain(studentGroups.SelectMany(g => g.Items), i => i.Href == "/health" || i.Controller == "Users");

        var librarianGroups = SidebarMenuCatalog.BuildGroups(librarianPrincipal, "Home", "Index", badges);
        Assert.Equal(["Explore", "Circulation", "Catalogue", "Reports", "Account"], librarianGroups.Select(g => g.Label).ToArray());
        Assert.DoesNotContain(librarianGroups.SelectMany(g => g.Items), i => i.Controller == "Users" || i.Controller == "ActivityLogs" || i.Href == "/health");

        var adminGroups = SidebarMenuCatalog.BuildGroups(adminPrincipal, "Home", "Index", badges);
        Assert.Equal(["Explore", "Circulation", "Catalogue", "Reports", "Administration", "Account"], adminGroups.Select(g => g.Label).ToArray());
        Assert.Contains(adminGroups.SelectMany(g => g.Items), i => i.Href == "/health");
        Assert.Contains(adminGroups.SelectMany(g => g.Items), i => i.Controller == "Users" && i.Action == "CreateLibrarian");

        var guestGroups = SidebarMenuCatalog.BuildGroups(guestPrincipal, "Home", "Index", new SidebarBadgeCounts(0, 0, 0));
        Assert.Equal(["Explore", "Account", "System"], guestGroups.Select(g => g.Label).ToArray());
    }

    [Fact]
    public void SidebarMenuCatalog_ActiveItemOpensCollapsedParentGroup_AndAssignsBadges()
    {
        var student = CreatePrincipal("u1", "Obsa Tesfaye", UserRole.Student);
        var badges = new SidebarBadgeCounts(UnreadNotifications: 5, ReadyReservations: 2, OverdueBooks: 1);

        var groups = SidebarMenuCatalog.BuildGroups(student, "Account", "ChangePassword", badges);

        var accountGroup = groups.Single(g => g.Label == "Account");
        Assert.False(accountGroup.DefaultExpanded);
        Assert.True(accountGroup.ContainsActive);
        Assert.True(accountGroup.IsExpanded);
        Assert.True(accountGroup.Items.Single(i => i.Action == "ChangePassword").IsActive);

        var myBooks = groups.SelectMany(g => g.Items).Single(i => i.Action == "MyBooks");
        Assert.Equal("overdue-books", myBooks.BadgeKey);
        Assert.Equal(1, myBooks.BadgeCount);

        var myReservations = groups.SelectMany(g => g.Items).Single(i => i.Action == "MyReservations");
        Assert.Equal("ready-reservations", myReservations.BadgeKey);
        Assert.Equal(2, myReservations.BadgeCount);

        var notifications = groups.SelectMany(g => g.Items).Single(i => i.Controller == "Notifications");
        Assert.Equal("notifications", notifications.BadgeKey);
        Assert.Equal(5, notifications.BadgeCount);
    }

    [Fact]
    public async Task SidebarBadgeService_ScopesCountsToStudentVsStaff_AndExcludesExpiredHolds()
    {
        var now = new DateTimeOffset(2026, 12, 22, 14, 0, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(now);
        var notifStub = new StubNotificationService(new Dictionary<string, long>
        {
            ["student-1"] = 4,
            ["librarian-1"] = 9
        });

        var reservations = new List<Reservation>
        {
            // Active Ready for student-1
            new() { UserId = "student-1", BookId = "b1", Status = ReservationStatus.Ready, ExpiresAtUtc = now.UtcDateTime.AddHours(12) },
            // Expired Ready for student-1 (should not count)
            new() { UserId = "student-1", BookId = "b2", Status = ReservationStatus.Ready, ExpiresAtUtc = now.UtcDateTime.AddMinutes(-5) },
            // Waiting for student-1 (should not count as Ready)
            new() { UserId = "student-1", BookId = "b3", Status = ReservationStatus.Waiting },
            // Ready for another student
            new() { UserId = "student-2", BookId = "b4", Status = ReservationStatus.Ready, ExpiresAtUtc = now.UtcDateTime.AddHours(24) }
        };

        var borrows = new List<BorrowRequest>
        {
            // Overdue for student-1
            new() { UserId = "student-1", BookId = "b1", Status = BorrowRequestStatus.Approved, DueDateUtc = now.UtcDateTime.AddDays(-1) },
            // Not overdue for student-1
            new() { UserId = "student-1", BookId = "b2", Status = BorrowRequestStatus.Approved, DueDateUtc = now.UtcDateTime.AddDays(3) },
            // Returned (not overdue)
            new() { UserId = "student-1", BookId = "b3", Status = BorrowRequestStatus.Returned, DueDateUtc = now.UtcDateTime.AddDays(-5) },
            // Overdue for another student
            new() { UserId = "student-2", BookId = "b4", Status = BorrowRequestStatus.Approved, DueDateUtc = now.UtcDateTime.AddDays(-2) }
        };

        var service = new SidebarBadgeService(
            notifStub,
            new StubReservationRepository(reservations),
            new StubBorrowRequestRepository(borrows),
            clock);

        var studentBadges = await service.GetBadgesAsync(CreatePrincipal("student-1", "Student One", UserRole.Student));
        Assert.Equal(4, studentBadges.UnreadNotifications);
        Assert.Equal(1, studentBadges.ReadyReservations);
        Assert.Equal(1, studentBadges.OverdueBooks);

        var staffBadges = await service.GetBadgesAsync(CreatePrincipal("librarian-1", "Lib One", UserRole.Librarian));
        Assert.Equal(9, staffBadges.UnreadNotifications);
        Assert.Equal(2, staffBadges.ReadyReservations);
        Assert.Equal(2, staffBadges.OverdueBooks);
    }

    [Fact]
    public async Task NotificationsController_SidebarBadges_ReturnsLiveCountsJson()
    {
        var notifStub = new StubNotificationService(new Dictionary<string, long> { ["u1"] = 7 });
        var badgeStub = new StubSidebarBadgeService(new SidebarBadgeCounts(7, 3, 2));
        var controller = new NotificationsController(notifStub, badgeStub)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = CreatePrincipal("u1", "Student One", UserRole.Student)
                }
            }
        };

        var result = await controller.SidebarBadges();
        var jsonResult = Assert.IsType<JsonResult>(result);
        var doc = JsonSerializer.SerializeToDocument(jsonResult.Value);
        Assert.Equal(7, doc.RootElement.GetProperty("unreadNotifications").GetInt64());
        Assert.Equal(3, doc.RootElement.GetProperty("readyReservations").GetInt64());
        Assert.Equal(2, doc.RootElement.GetProperty("overdueBooks").GetInt64());
    }

    [Fact]
    public void SidebarPartialsCssAndJs_IncludeOutlineIconsAccessibilityCollapseAndSignalRSync()
    {
        var root = FindSolutionRoot();
        var iconView = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "Views", "Shared", "_SidebarIcon.cshtml"));
        var groupView = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "Views", "Shared", "_SidebarGroup.cshtml"));
        var sidebarDefault = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "Views", "Shared", "Components", "Sidebar", "Default.cshtml"));
        var layout = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "Views", "Shared", "_Layout.cshtml"));
        var siteCss = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "wwwroot", "css", "site.css"));
        var siteJs = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "wwwroot", "js", "site.js"));

        // Consistent outline SVG icons
        Assert.Contains("viewBox=\"0 0 24 24\"", iconView);
        Assert.Contains("fill=\"none\"", iconView);
        Assert.Contains("stroke=\"currentColor\"", iconView);

        // Collapsible groups + active pill/badges
        Assert.Contains("data-sidebar-group-toggle", groupView);
        Assert.Contains("data-sidebar-badge", groupView);
        Assert.Contains("data-sidebar-tooltip", groupView);

        // Brand header, user card at bottom, offcanvas close & desktop collapse button
        Assert.Contains("lms-sidebar-header", sidebarDefault);
        Assert.Contains("lms-sidebar-footer", sidebarDefault);
        Assert.Contains("lms-sidebar-user-card", sidebarDefault);
        Assert.Contains("data-sidebar-collapse", sidebarDefault);
        Assert.Contains("data-bs-dismiss=\"offcanvas\"", sidebarDefault);

        // Skip link target focusable in layout
        Assert.Contains("class=\"skip-link\"", layout);
        Assert.Contains("id=\"main-content\"", layout);
        Assert.Contains("tabindex=\"-1\"", layout);

        // Collapsed icon rail, custom scrollbar & accent bar in CSS
        Assert.Contains(".lms-shell.lms-sidebar-collapsed .lms-sidebar.offcanvas-lg", siteCss);
        Assert.Contains("width: 76px;", siteCss);
        Assert.Contains(".lms-nav-link.active::before", siteCss);
        Assert.Contains("scrollbar-width: thin;", siteCss);

        // Keyboard nav, persisted state & SignalR refresh in JS
        Assert.Contains("initSidebarGroupsAndKeyboardNav", siteJs);
        Assert.Contains("refreshSidebarBadgesFromServer", siteJs);
        Assert.Contains("/Notifications/SidebarBadges", siteJs);
        Assert.Contains("ArrowDown", siteJs);
        Assert.Contains("ArrowRight", siteJs);
    }

    private static ClaimsPrincipal CreatePrincipal(string id, string name, UserRole role)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, id),
            new Claim(ClaimTypes.Name, name),
            new Claim(ClaimTypes.Role, role.ToString())
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies"));
    }

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LibraryManagementSystem.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate LibraryManagementSystem.slnx.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StubSidebarBadgeService(SidebarBadgeCounts counts) : ISidebarBadgeService
    {
        public Task<SidebarBadgeCounts> GetBadgesAsync(ClaimsPrincipal? principal, CancellationToken cancellationToken = default)
            => Task.FromResult(counts);
    }

    private sealed class StubNotificationService(Dictionary<string, long> unreadCounts) : INotificationService
    {
        public Task<long> GetUnreadCountAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(unreadCounts.GetValueOrDefault(userId, 0));

        public Task<Notification?> SendAsync(string userId, string title, string message, string type, string linkUrl, string deduplicationKey, DateTime? createdAtUtc = null, CancellationToken cancellationToken = default)
            => Task.FromResult<Notification?>(null);

        public Task<IReadOnlyList<Notification>> GetForUserAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Notification>>([]);

        public Task<Notification?> OpenAndMarkReadAsync(string notificationId, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<Notification?>(null);

        public Task<bool> MarkAsReadAsync(string notificationId, string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task<long> MarkAllAsReadAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult(0L);

        public Task<int> ProcessDueSoonRemindersAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private sealed class StubReservationRepository(List<Reservation> items) : IReservationRepository
    {
        public Task<IReadOnlyList<Reservation>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Reservation>>(items.Where(r => r.UserId == userId).ToList());

        public Task<IReadOnlyList<Reservation>> GetAllActiveAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Reservation>>(items.Where(r => r.IsActive).ToList());

        public Task<Reservation?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Reservation>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Reservation>> GetActiveByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Reservation>> GetExpiredReadyAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Reservation?> GetActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasActiveForBookAsync(string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<long> CountActiveByUserAsync(string userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<long> CountWaitingByBookAsync(string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Reservation> CreateAsync(Reservation reservation, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Reservation?> TryPromoteOldestWaitingToReadyAsync(string bookId, DateTime readyAtUtc, DateTime expiresAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryFulfillReadyAsync(string reservationId, string studentUserId, DateTime fulfilledAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> SetFulfilledBorrowRequestIdAsync(string reservationId, string borrowRequestId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryRevertFulfilledToReadyAsync(string reservationId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Reservation?> TryCancelActiveAndReturnPreviousAsync(string reservationId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryExpireReadyAsync(string reservationId, DateTime expiredAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class StubBorrowRequestRepository(List<BorrowRequest> items) : IBorrowRequestRepository
    {
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BorrowRequest>>(items.Where(r => r.UserId == userId).ToList());

        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default)
        {
            var cutoff = asOfUtc ?? DateTime.UtcNow;
            return Task.FromResult<IReadOnlyList<BorrowRequest>>(items.Where(r => r.IsOverdueAt(cutoff)).ToList());
        }

        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
