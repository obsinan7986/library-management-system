using System.ComponentModel.DataAnnotations;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class AssistantBookRecommendationViewModel
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Isbn { get; set; } = string.Empty;
    public int AvailableCopies { get; set; }
    public int TotalCopies { get; set; }
    public string ShelfLocation { get; set; } = string.Empty;
}

public sealed class AssistantHistoryTurnInput
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}

public sealed class AssistantAskRequestViewModel
{
    [Required(ErrorMessage = "Please enter a question for the library assistant.")]
    public string Message { get; set; } = string.Empty;

    public List<AssistantHistoryTurnInput> History { get; set; } = [];
}

public sealed class AssistantReplyViewModel
{
    public bool Succeeded { get; set; }
    public bool IsUnavailable { get; set; }
    public bool IsRateLimited { get; set; }
    public string Reply { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public int RemainingRequestsThisMinute { get; set; }
    public IReadOnlyList<AssistantBookRecommendationViewModel> RecommendedBooks { get; set; }
        = Array.Empty<AssistantBookRecommendationViewModel>();
}

public sealed class AssistantPageViewModel
{
    public bool IsConfigured { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public int MaxMessageLength { get; set; } = 400;
    public int MaxRequestsPerMinute { get; set; } = 10;
    public int LoanDurationDays { get; set; }
    public int MaxActiveOrPendingRequests { get; set; }
    public decimal DailyFineRateKes { get; set; }
    public string Currency { get; set; } = "KES";
}
