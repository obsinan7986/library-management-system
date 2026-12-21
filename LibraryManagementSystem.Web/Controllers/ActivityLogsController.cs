using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Admin-only paged view of audit ActivityLog entries and live in-process event telemetry.
/// </summary>
[Authorize(Roles = nameof(UserRole.Admin))]
public class ActivityLogsController : Controller
{
    private const int DefaultPageSize = 15;

    private readonly IActivityLogRepository _activityLogRepository;
    private readonly DomainEventTelemetry _telemetry;

    public ActivityLogsController(
        IActivityLogRepository activityLogRepository,
        DomainEventTelemetry telemetry)
    {
        _activityLogRepository = activityLogRepository;
        _telemetry = telemetry;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? action = null,
        string? entityType = null,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        var paged = await _activityLogRepository.GetPagedAsync(
            action,
            entityType,
            page,
            DefaultPageSize,
            cancellationToken);

        var actions = await _activityLogRepository.GetDistinctActionsAsync(cancellationToken);
        var entityTypes = await _activityLogRepository.GetDistinctEntityTypesAsync(cancellationToken);

        var model = new ActivityLogListViewModel
        {
            SelectedAction = action,
            SelectedEntityType = entityType,
            Page = paged.Page,
            PageSize = paged.PageSize,
            TotalPages = paged.TotalPages,
            TotalCount = paged.TotalCount,
            Actions = actions,
            EntityTypes = entityTypes,
            Logs = paged.Items,
            SessionEventsPublished = _telemetry.TotalEventsPublished,
            SessionHandlerFailures = _telemetry.TotalHandlerFailures,
            LastPublishedEvent = _telemetry.LastEvent
        };

        return View(model);
    }
}
