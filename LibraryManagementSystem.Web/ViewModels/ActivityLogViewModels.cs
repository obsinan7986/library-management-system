using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class ActivityLogListViewModel
{
    public string? SelectedAction { get; set; }

    public string? SelectedEntityType { get; set; }

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 15;

    public int TotalPages { get; set; } = 1;

    public long TotalCount { get; set; }

    public bool HasPreviousPage => Page > 1;

    public bool HasNextPage => Page < TotalPages;

    public IReadOnlyList<string> Actions { get; set; } = Array.Empty<string>();

    public IReadOnlyList<string> EntityTypes { get; set; } = Array.Empty<string>();

    public IReadOnlyList<ActivityLog> Logs { get; set; } = Array.Empty<ActivityLog>();

    public long SessionEventsPublished { get; set; }

    public long SessionHandlerFailures { get; set; }

    public DomainEventSnapshot? LastPublishedEvent { get; set; }
}
