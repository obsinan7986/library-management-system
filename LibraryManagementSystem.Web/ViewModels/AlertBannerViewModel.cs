namespace LibraryManagementSystem.Web.ViewModels;

public sealed class AlertBannerViewModel
{
    public string Tone { get; set; } = "info";

    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public bool Dismissible { get; set; } = true;
}
