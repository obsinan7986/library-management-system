using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace LibraryManagementSystem.Web.Hubs;

/// <summary>
/// SignalR hub delivering real-time in-app notifications per authenticated user (ClaimTypes.NameIdentifier).
/// </summary>
[Authorize]
public sealed class NotificationHub : Hub
{
}
