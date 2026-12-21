namespace LibraryManagementSystem.Web.ViewModels;

public sealed class BorrowRecordViewModel
{
    public string Id { get; set; } = string.Empty;

    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string BookAuthor { get; set; } = string.Empty;

    public string BorrowerName { get; set; } = string.Empty;

    public string BorrowerRole { get; set; } = "Student";

    public DateOnly RequestedDate { get; set; }

    public DateOnly? DueDate { get; set; }

    public BorrowStatus Status { get; set; }
}

public sealed class BorrowTableViewModel
{
    public string Title { get; set; } = string.Empty;

    public string Subtitle { get; set; } = string.Empty;

    public bool ShowBorrowerColumn { get; set; }

    public bool ShowActionButtons { get; set; }

    public IReadOnlyList<BorrowRecordViewModel> Records { get; set; } = Array.Empty<BorrowRecordViewModel>();
}
