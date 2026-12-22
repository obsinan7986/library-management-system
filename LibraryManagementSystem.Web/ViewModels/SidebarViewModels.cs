using System.Security.Claims;
using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed record SidebarBadgeCounts(
    long UnreadNotifications,
    long ReadyReservations,
    long OverdueBooks);

public sealed class SidebarMenuItemDefinition
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string IconName { get; init; }
    public string? Controller { get; init; }
    public string? Action { get; init; }
    public string? Href { get; init; }
    public bool OpenInNewTab { get; init; }
    public bool MatchControllerOnly { get; init; }
    public IReadOnlyList<string> AdditionalActiveActions { get; init; } = [];
    public string? BadgeKey { get; init; }
    public string BadgeTone { get; init; } = "primary";
    public string BadgeAriaSuffix { get; init; } = string.Empty;
}

public sealed class SidebarMenuGroupDefinition
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required string IconName { get; init; }
    public bool DefaultExpanded { get; init; }
    public required IReadOnlyList<SidebarMenuItemDefinition> Items { get; init; }
}

public sealed class SidebarMenuItemViewModel
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string IconName { get; init; }
    public string? Controller { get; init; }
    public string? Action { get; init; }
    public string? Href { get; init; }
    public bool OpenInNewTab { get; init; }
    public bool IsActive { get; init; }
    public string? BadgeKey { get; init; }
    public string BadgeTone { get; init; } = "primary";
    public string BadgeAriaSuffix { get; init; } = string.Empty;
    public long BadgeCount { get; init; }
}

public sealed class SidebarGroupViewModel
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required string IconName { get; init; }
    public bool DefaultExpanded { get; init; }
    public bool ContainsActive { get; init; }
    public bool IsExpanded { get; init; }
    public long GroupBadgeCount { get; init; }
    public string GroupBadgeTone { get; init; } = "primary";
    public required IReadOnlyList<SidebarMenuItemViewModel> Items { get; init; }
}

public sealed class SidebarViewModel
{
    public bool IsAuthenticated { get; init; }
    public string RoleKey { get; init; } = "guest";
    public string DisplayName { get; init; } = "Library Visitor";
    public string Initials { get; init; } = "U";
    public string RoleLabel { get; init; } = "Guest";
    public SidebarBadgeCounts Badges { get; init; } = new(0, 0, 0);
    public IReadOnlyList<SidebarGroupViewModel> Groups { get; init; } = [];
}

/// <summary>
/// Central role-based sidebar menu definitions so every role's navigation groups, routes,
/// icons, and live badge mappings live in one place.
/// </summary>
public static class SidebarMenuCatalog
{
    private static readonly IReadOnlyList<SidebarMenuGroupDefinition> GuestGroups =
    [
        new SidebarMenuGroupDefinition
        {
            Key = "guest-explore",
            Label = "Explore",
            IconName = "compass",
            DefaultExpanded = true,
            Items =
            [
                Item("guest-home", "Home", "home", "Home", "Index"),
                Item("guest-categories", "Browse by Category", "grid", "Categories", "Browse")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "guest-account",
            Label = "Account",
            IconName = "user",
            DefaultExpanded = true,
            Items =
            [
                Item("guest-login", "Login", "log-in", "Account", "Login"),
                Item("guest-register", "Student Register", "user-plus", "Account", "Register")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "guest-system",
            Label = "System",
            IconName = "activity",
            DefaultExpanded = false,
            Items =
            [
                ExternalItem("guest-health", "Health Check (/health)", "activity", "/health")
            ]
        }
    ];

    private static readonly IReadOnlyList<SidebarMenuGroupDefinition> StudentGroups =
    [
        new SidebarMenuGroupDefinition
        {
            Key = "student-explore",
            Label = "Explore",
            IconName = "compass",
            DefaultExpanded = true,
            Items =
            [
                Item("student-home", "Home", "home", "Home", "Index"),
                Item("student-dashboard", "Student Dashboard", "layout-dashboard", "Dashboard", "Student"),
                Item("student-catalog", "Book Catalog", "books", "Books", "Index", additionalActiveActions: ["Details"]),
                Item("student-categories", "Browse by Category", "grid", "Categories", "Browse")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "student-library",
            Label = "My Library",
            IconName = "book-open",
            DefaultExpanded = true,
            Items =
            [
                Item("student-my-books", "My Books", "book", "Borrowings", "MyBooks",
                    badgeKey: "overdue-books", badgeTone: "danger", badgeAriaSuffix: "overdue"),
                Item("student-reservations", "My Reservations", "bookmark", "Reservations", "MyReservations",
                    badgeKey: "ready-reservations", badgeTone: "success", badgeAriaSuffix: "ready"),
                Item("student-history", "Borrowing History", "history", "History", "Index"),
                Item("student-purchases", "My Purchases", "shopping-bag", "Purchases", "MyPurchases",
                    matchControllerOnly: true)
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "student-tools",
            Label = "Tools",
            IconName = "sparkles",
            DefaultExpanded = true,
            Items =
            [
                Item("student-assistant", "AI Assistant", "message-square", "Assistant", "Index"),
                Item("student-notifications", "Notifications", "bell", "Notifications", "Index",
                    matchControllerOnly: true,
                    badgeKey: "notifications", badgeTone: "primary", badgeAriaSuffix: "unread")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "student-account",
            Label = "Account",
            IconName = "user",
            DefaultExpanded = false,
            Items =
            [
                Item("student-profile", "My Profile", "user-circle", "Account", "Profile"),
                Item("student-password", "Change Password", "lock", "Account", "ChangePassword")
            ]
        }
    ];

    private static readonly IReadOnlyList<SidebarMenuGroupDefinition> LibrarianGroups =
    [
        new SidebarMenuGroupDefinition
        {
            Key = "librarian-explore",
            Label = "Explore",
            IconName = "compass",
            DefaultExpanded = true,
            Items =
            [
                Item("librarian-home", "Home", "home", "Home", "Index"),
                Item("librarian-dashboard", "Librarian Dashboard", "layout-dashboard", "Dashboard", "Librarian")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "librarian-circulation",
            Label = "Circulation",
            IconName = "repeat",
            DefaultExpanded = true,
            Items =
            [
                Item("librarian-pending", "Pending Requests", "clock", "Borrowings", "Pending"),
                Item("librarian-active-loans", "Active Loans & Returns", "clipboard-list", "Borrowings", "ActiveLoans",
                    badgeKey: "overdue-books", badgeTone: "danger", badgeAriaSuffix: "overdue"),
                Item("librarian-return-requests", "Return Requests", "corner-down-left", "Borrowings", "ReturnRequests"),
                Item("librarian-queues", "Reservation Queues", "layers", "Reservations", "Queues",
                    matchControllerOnly: true,
                    badgeKey: "ready-reservations", badgeTone: "success", badgeAriaSuffix: "ready"),
                Item("librarian-fines", "Fines", "credit-card", "Fines", "Index",
                    matchControllerOnly: true)
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "librarian-catalogue",
            Label = "Catalogue",
            IconName = "books",
            DefaultExpanded = true,
            Items =
            [
                Item("librarian-catalog", "Book Catalog", "books", "Books", "Index", additionalActiveActions: ["Details", "Edit"]),
                Item("librarian-add-book", "Add Book", "plus-square", "Books", "Create"),
                Item("librarian-browse-categories", "Browse by Category", "grid", "Categories", "Browse"),
                Item("librarian-manage-categories", "Manage Categories", "tag", "Categories", "Manage")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "librarian-reports",
            Label = "Reports",
            IconName = "bar-chart",
            DefaultExpanded = false,
            Items =
            [
                Item("librarian-history", "Borrowing History", "history", "History", "Index"),
                Item("librarian-reports-exports", "Reports & Exports", "bar-chart", "Reports", "Index")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "librarian-account",
            Label = "Account",
            IconName = "user",
            DefaultExpanded = false,
            Items =
            [
                Item("librarian-notifications", "Notifications", "bell", "Notifications", "Index",
                    matchControllerOnly: true,
                    badgeKey: "notifications", badgeTone: "primary", badgeAriaSuffix: "unread"),
                Item("librarian-purchases", "My Purchases", "shopping-bag", "Purchases", "MyPurchases",
                    matchControllerOnly: true),
                Item("librarian-profile", "My Profile", "user-circle", "Account", "Profile"),
                Item("librarian-password", "Change Password", "lock", "Account", "ChangePassword")
            ]
        }
    ];

    private static readonly IReadOnlyList<SidebarMenuGroupDefinition> AdminGroups =
    [
        new SidebarMenuGroupDefinition
        {
            Key = "admin-explore",
            Label = "Explore",
            IconName = "compass",
            DefaultExpanded = true,
            Items =
            [
                Item("admin-home", "Home", "home", "Home", "Index"),
                Item("admin-dashboard", "Admin Dashboard", "layout-dashboard", "Dashboard", "Admin")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "admin-circulation",
            Label = "Circulation",
            IconName = "repeat",
            DefaultExpanded = true,
            Items =
            [
                Item("admin-pending", "Pending Requests", "clock", "Borrowings", "Pending"),
                Item("admin-active-loans", "Active Loans & Returns", "clipboard-list", "Borrowings", "ActiveLoans",
                    badgeKey: "overdue-books", badgeTone: "danger", badgeAriaSuffix: "overdue"),
                Item("admin-return-requests", "Return Requests", "corner-down-left", "Borrowings", "ReturnRequests"),
                Item("admin-queues", "Reservation Queues", "layers", "Reservations", "Queues",
                    matchControllerOnly: true,
                    badgeKey: "ready-reservations", badgeTone: "success", badgeAriaSuffix: "ready"),
                Item("admin-fines", "Fines", "credit-card", "Fines", "Index",
                    matchControllerOnly: true)
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "admin-catalogue",
            Label = "Catalogue",
            IconName = "books",
            DefaultExpanded = false,
            Items =
            [
                Item("admin-catalog", "Book Catalog", "books", "Books", "Index", additionalActiveActions: ["Details", "Edit"]),
                Item("admin-add-book", "Add Book", "plus-square", "Books", "Create"),
                Item("admin-browse-categories", "Browse by Category", "grid", "Categories", "Browse"),
                Item("admin-manage-categories", "Manage Categories", "tag", "Categories", "Manage")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "admin-reports",
            Label = "Reports",
            IconName = "bar-chart",
            DefaultExpanded = false,
            Items =
            [
                Item("admin-history", "Borrowing History", "history", "History", "Index"),
                Item("admin-reports-exports", "Reports & Exports", "bar-chart", "Reports", "Index")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "admin-administration",
            Label = "Administration",
            IconName = "shield",
            DefaultExpanded = true,
            Items =
            [
                Item("admin-users", "Manage Users", "users", "Users", "Index", additionalActiveActions: ["Details"]),
                Item("admin-create-librarian", "Create Librarian", "user-plus", "Users", "CreateLibrarian"),
                Item("admin-activity-log", "Activity Log", "file-text", "ActivityLogs", "Index"),
                ExternalItem("admin-health", "Health Check (/health)", "activity", "/health")
            ]
        },
        new SidebarMenuGroupDefinition
        {
            Key = "admin-account",
            Label = "Account",
            IconName = "user",
            DefaultExpanded = false,
            Items =
            [
                Item("admin-notifications", "Notifications", "bell", "Notifications", "Index",
                    matchControllerOnly: true,
                    badgeKey: "notifications", badgeTone: "primary", badgeAriaSuffix: "unread"),
                Item("admin-purchases", "My Purchases", "shopping-bag", "Purchases", "MyPurchases",
                    matchControllerOnly: true),
                Item("admin-profile", "My Profile", "user-circle", "Account", "Profile"),
                Item("admin-password", "Change Password", "lock", "Account", "ChangePassword")
            ]
        }
    ];

    public static IReadOnlyList<SidebarMenuGroupDefinition> GetGroupsForPrincipal(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return GuestGroups;
        }

        if (principal.IsInRole(nameof(UserRole.Admin)))
        {
            return AdminGroups;
        }

        if (principal.IsInRole(nameof(UserRole.Librarian)))
        {
            return LibrarianGroups;
        }

        if (principal.IsInRole(nameof(UserRole.Student)))
        {
            return StudentGroups;
        }

        return GuestGroups;
    }

    public static IReadOnlyList<SidebarMenuGroupDefinition> GetGroupsForRole(UserRole? role)
        => role switch
        {
            UserRole.Admin => AdminGroups,
            UserRole.Librarian => LibrarianGroups,
            UserRole.Student => StudentGroups,
            _ => GuestGroups
        };

    public static IReadOnlyList<SidebarGroupViewModel> BuildGroups(
        ClaimsPrincipal? principal,
        string? currentController,
        string? currentAction,
        SidebarBadgeCounts badges)
    {
        var definitions = GetGroupsForPrincipal(principal);
        var result = new List<SidebarGroupViewModel>(definitions.Count);

        foreach (var group in definitions)
        {
            var items = new List<SidebarMenuItemViewModel>(group.Items.Count);
            var containsActive = false;
            long groupBadgeCount = 0;
            var groupBadgeTone = "primary";

            foreach (var def in group.Items)
            {
                var isActive = IsItemActive(def, currentController, currentAction);
                if (isActive)
                {
                    containsActive = true;
                }

                var badgeCount = ResolveBadgeCount(def.BadgeKey, badges);
                if (badgeCount > 0)
                {
                    groupBadgeCount += badgeCount;
                    if (string.Equals(def.BadgeTone, "danger", StringComparison.Ordinal))
                    {
                        groupBadgeTone = "danger";
                    }
                    else if (!string.Equals(groupBadgeTone, "danger", StringComparison.Ordinal)
                             && string.Equals(def.BadgeTone, "success", StringComparison.Ordinal))
                    {
                        groupBadgeTone = "success";
                    }
                }

                items.Add(new SidebarMenuItemViewModel
                {
                    Id = def.Id,
                    Label = def.Label,
                    IconName = def.IconName,
                    Controller = def.Controller,
                    Action = def.Action,
                    Href = def.Href,
                    OpenInNewTab = def.OpenInNewTab,
                    IsActive = isActive,
                    BadgeKey = def.BadgeKey,
                    BadgeTone = def.BadgeTone,
                    BadgeAriaSuffix = def.BadgeAriaSuffix,
                    BadgeCount = badgeCount
                });
            }

            result.Add(new SidebarGroupViewModel
            {
                Key = group.Key,
                Label = group.Label,
                IconName = group.IconName,
                DefaultExpanded = group.DefaultExpanded,
                ContainsActive = containsActive,
                IsExpanded = group.DefaultExpanded || containsActive,
                GroupBadgeCount = groupBadgeCount,
                GroupBadgeTone = groupBadgeTone,
                Items = items
            });
        }

        return result;
    }

    public static string ResolveRoleKey(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return "guest";
        }

        if (principal.IsInRole(nameof(UserRole.Admin)))
        {
            return "admin";
        }

        if (principal.IsInRole(nameof(UserRole.Librarian)))
        {
            return "librarian";
        }

        if (principal.IsInRole(nameof(UserRole.Student)))
        {
            return "student";
        }

        return "user";
    }

    private static bool IsItemActive(
        SidebarMenuItemDefinition item,
        string? currentController,
        string? currentAction)
    {
        if (string.IsNullOrWhiteSpace(item.Controller) || string.IsNullOrWhiteSpace(currentController))
        {
            return false;
        }

        if (!string.Equals(item.Controller, currentController, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (item.MatchControllerOnly || string.IsNullOrWhiteSpace(item.Action))
        {
            return true;
        }

        if (string.Equals(item.Action, currentAction, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return item.AdditionalActiveActions.Any(
            a => string.Equals(a, currentAction, StringComparison.OrdinalIgnoreCase));
    }

    private static long ResolveBadgeCount(string? badgeKey, SidebarBadgeCounts badges)
        => badgeKey switch
        {
            "notifications" => badges.UnreadNotifications,
            "ready-reservations" => badges.ReadyReservations,
            "overdue-books" => badges.OverdueBooks,
            _ => 0
        };

    private static SidebarMenuItemDefinition Item(
        string id,
        string label,
        string iconName,
        string controller,
        string action,
        bool matchControllerOnly = false,
        IReadOnlyList<string>? additionalActiveActions = null,
        string? badgeKey = null,
        string badgeTone = "primary",
        string badgeAriaSuffix = "")
        => new()
        {
            Id = id,
            Label = label,
            IconName = iconName,
            Controller = controller,
            Action = action,
            MatchControllerOnly = matchControllerOnly,
            AdditionalActiveActions = additionalActiveActions ?? [],
            BadgeKey = badgeKey,
            BadgeTone = badgeTone,
            BadgeAriaSuffix = badgeAriaSuffix
        };

    private static SidebarMenuItemDefinition ExternalItem(
        string id,
        string label,
        string iconName,
        string href)
        => new()
        {
            Id = id,
            Label = label,
            IconName = iconName,
            Href = href,
            OpenInNewTab = true
        };
}
