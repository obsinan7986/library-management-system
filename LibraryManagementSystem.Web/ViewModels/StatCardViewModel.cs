namespace LibraryManagementSystem.Web.ViewModels;

public sealed class StatCardViewModel
{
    public string Title { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public string Subtitle { get; set; } = string.Empty;

    public string Tone { get; set; } = "primary";

    public string IconName { get; set; } = "book";
}
