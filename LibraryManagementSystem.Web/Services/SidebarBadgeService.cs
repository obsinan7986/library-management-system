using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.ViewModels;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Computes role-scoped live badge counts (unread notifications, Ready reservations, overdue books)
/// for both initial sidebar rendering and real-time SignalR refreshes.
/// </summary>
public sealed class SidebarBadgeService : ISidebarBadgeService
{
    private readonly INotificationService _notificationService;
    private readonly IReservationRepository _reservationRepository;
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SidebarBadgeService>? _logger;

    public SidebarBadgeService(
        INotificationService notificationService,
        IReservationRepository reservationRepository,
        IBorrowRequestRepository borrowRequestRepository,
        TimeProvider? timeProvider = null,
        ILogger<SidebarBadgeService>? logger = null)
    {
        _notificationService = notificationService;
        _reservationRepository = reservationRepository;
        _borrowRequestRepository = borrowRequestRepository;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public async Task<SidebarBadgeCounts> GetBadgesAsync(
        ClaimsPrincipal? principal,
        CancellationToken cancellationToken = default)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return new SidebarBadgeCounts(0, 0, 0);
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new SidebarBadgeCounts(0, 0, 0);
        }

        var isStaff = principal.IsInRole(nameof(UserRole.Librarian)) || principal.IsInRole(nameof(UserRole.Admin));
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        try
        {
            var unreadTask = _notificationService.GetUnreadCountAsync(userId, cancellationToken);
            var readyTask = GetReadyReservationsCountAsync(userId, isStaff, utcNow, cancellationToken);
            var overdueTask = GetOverdueBooksCountAsync(userId, isStaff, utcNow, cancellationToken);

            await Task.WhenAll(unreadTask, readyTask, overdueTask);

            return new SidebarBadgeCounts(
                UnreadNotifications: unreadTask.Result,
                ReadyReservations: readyTask.Result,
                OverdueBooks: overdueTask.Result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new SidebarBadgeCounts(0, 0, 0);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Unable to load sidebar badge counts for user {UserId}; falling back to zero.", userId);
            return new SidebarBadgeCounts(0, 0, 0);
        }
    }

    private async Task<long> GetReadyReservationsCountAsync(
        string userId,
        bool isStaff,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var reservations = isStaff
            ? await _reservationRepository.GetAllActiveAsync(cancellationToken)
            : await _reservationRepository.GetByUserIdAsync(userId, cancellationToken);

        return reservations.Count(r => r.Status == ReservationStatus.Ready && !r.IsExpiredAt(utcNow));
    }

    private async Task<long> GetOverdueBooksCountAsync(
        string userId,
        bool isStaff,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        if (isStaff)
        {
            var overdue = await _borrowRequestRepository.GetOverdueAsync(utcNow, cancellationToken);
            return overdue.Count;
        }

        var studentRequests = await _borrowRequestRepository.GetByUserIdAsync(userId, cancellationToken);
        return studentRequests.Count(r => r.IsOverdueAt(utcNow));
    }
}
