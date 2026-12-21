using System.ComponentModel;
using System.Text.RegularExpressions;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Read-only student AI assistant backed by Microsoft.Extensions.AI (IChatClient).
/// Only exposes catalog search over available non-archived books and configured library policies.
/// </summary>
public sealed partial class LibraryAssistantService : ILibraryAssistantService
{
    private const int MaxHistoryTurns = 6;

    private readonly IChatClient? _chatClient;
    private readonly IBookService _bookService;
    private readonly IAiRateLimiter _rateLimiter;
    private readonly AiAssistantSettings _aiSettings;
    private readonly FineSettings _fineSettings;
    private readonly ILogger<LibraryAssistantService> _logger;

    public LibraryAssistantService(
        IBookService bookService,
        IAiRateLimiter rateLimiter,
        IOptions<AiAssistantSettings> aiSettings,
        IOptions<FineSettings> fineSettings,
        ILogger<LibraryAssistantService> logger,
        IChatClient? chatClient = null)
    {
        _bookService = bookService;
        _rateLimiter = rateLimiter;
        _aiSettings = aiSettings.Value;
        _fineSettings = fineSettings.Value;
        _logger = logger;
        _chatClient = chatClient;
    }

    public bool IsAvailable
        => _aiSettings.Enabled
            && !string.Equals(_aiSettings.Provider, "Disabled", StringComparison.OrdinalIgnoreCase)
            && _chatClient is not null;

    public AssistantPageViewModel GetPageModel()
    {
        return new AssistantPageViewModel
        {
            IsConfigured = IsAvailable,
            ProviderName = _aiSettings.Provider,
            ModelName = _aiSettings.Model,
            MaxMessageLength = _aiSettings.MaxMessageLength,
            MaxRequestsPerMinute = _aiSettings.MaxRequestsPerMinute,
            LoanDurationDays = IBorrowService.LoanDurationDays,
            MaxActiveOrPendingRequests = IBorrowService.MaxActiveOrPendingRequests,
            DailyFineRateKes = _fineSettings.DailyRateKes,
            Currency = _fineSettings.Currency
        };
    }

    public async Task<AssistantReplyViewModel> AskAsync(
        string studentUserId,
        AssistantAskRequestViewModel request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var trimmedMessage = (request.Message ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedMessage))
        {
            return new AssistantReplyViewModel
            {
                Succeeded = false,
                ErrorMessage = "Please enter a question about available books or library rules."
            };
        }

        if (trimmedMessage.Length > _aiSettings.MaxMessageLength)
        {
            return new AssistantReplyViewModel
            {
                Succeeded = false,
                ErrorMessage = $"Please shorten your message to {_aiSettings.MaxMessageLength} characters or fewer (currently {trimmedMessage.Length})."
            };
        }

        if (!IsAvailable)
        {
            return new AssistantReplyViewModel
            {
                Succeeded = false,
                IsUnavailable = true,
                ErrorMessage = "The AI library assistant is currently turned off or not configured. You can still search the catalog, view your books, and check library rules normally."
            };
        }

        var (allowed, remaining) = _rateLimiter.TryConsume(studentUserId, _aiSettings.MaxRequestsPerMinute);
        if (!allowed)
        {
            return new AssistantReplyViewModel
            {
                Succeeded = false,
                IsRateLimited = true,
                RemainingRequestsThisMinute = 0,
                ErrorMessage = $"You have reached the limit of {_aiSettings.MaxRequestsPerMinute} messages per minute. Please wait a moment before asking again."
            };
        }

        var foundBooks = new Dictionary<string, AssistantBookRecommendationViewModel>(StringComparer.Ordinal);

        [Description("Searches currently available, non-archived books in the library database by title, author, ISBN, or category. Returns only books actually stored in the catalog.")]
        async Task<IReadOnlyList<AssistantBookRecommendationViewModel>> SearchAvailableBooksAsync(
            [Description("Optional keyword from the book title, author name, ISBN, or topic.")] string? query = null,
            [Description("Optional category filter (e.g., Computer Science, Software Engineering).")] string? category = null)
        {
            var page = await _bookService.SearchBooksAsync(
                query: string.IsNullOrWhiteSpace(query) ? null : query.Trim(),
                category: string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
                onlyAvailable: true,
                includeArchived: false,
                sortBy: BookSortOption.TitleAsc,
                page: 1,
                pageSize: 6,
                cancellationToken: cancellationToken);

            var results = page.Items.Select(book => new AssistantBookRecommendationViewModel
            {
                Id = book.Id,
                Title = book.Title,
                Author = book.Author,
                Category = book.Category,
                Isbn = book.Isbn,
                AvailableCopies = book.AvailableCopies,
                TotalCopies = book.TotalCopies,
                ShelfLocation = book.ShelfLocation
            }).ToList();

            foreach (var item in results)
            {
                foundBooks[item.Id] = item;
            }

            return results;
        }

        [Description("Returns the official read-only library borrowing rules, loan period, borrow limit, and overdue fine rate.")]
        LibraryPolicySnapshot GetLibraryRules() => new(
            LoanDurationDays: IBorrowService.LoanDurationDays,
            MaxActiveOrPendingBooksPerStudent: IBorrowService.MaxActiveOrPendingRequests,
            OverdueFinePerLateDay: _fineSettings.DailyRateKes,
            Currency: _fineSettings.Currency,
            TimeZone: "East Africa Time (EAT, UTC+03:00)");

        var messages = BuildMessages(trimmedMessage, request.History);
        var options = new ChatOptions
        {
            Temperature = 0.2f,
            MaxOutputTokens = 550,
            Tools =
            [
                AIFunctionFactory.Create(SearchAvailableBooksAsync, name: "search_available_books"),
                AIFunctionFactory.Create(GetLibraryRules, name: "get_library_rules")
            ]
        };

        try
        {
            var response = await _chatClient!.GetResponseAsync(messages, options, cancellationToken);
            var replyText = response.Text?.Trim();

            if (string.IsNullOrWhiteSpace(replyText))
            {
                return new AssistantReplyViewModel
                {
                    Succeeded = false,
                    IsUnavailable = true,
                    RemainingRequestsThisMinute = remaining,
                    ErrorMessage = "The AI assistant returned an empty response. Please try rephrasing your question or browse the Book Catalog directly."
                };
            }

            return new AssistantReplyViewModel
            {
                Succeeded = true,
                Reply = replyText,
                RemainingRequestsThisMinute = remaining,
                RecommendedBooks = foundBooks.Values.Take(6).ToList()
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI library assistant request failed for provider {Provider}.", _aiSettings.Provider);

            return new AssistantReplyViewModel
            {
                Succeeded = false,
                IsUnavailable = true,
                RemainingRequestsThisMinute = remaining,
                ErrorMessage = "The AI library assistant is temporarily unavailable. Please try again shortly or use the Book Catalog to search available titles."
            };
        }
    }

    private List<ChatMessage> BuildMessages(string userMessage, IReadOnlyList<AssistantHistoryTurnInput>? history)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, BuildSystemPrompt())
        };

        if (history is { Count: > 0 })
        {
            foreach (var turn in history.TakeLast(MaxHistoryTurns))
            {
                if (string.IsNullOrWhiteSpace(turn.Content))
                {
                    continue;
                }

                var role = string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? ChatRole.Assistant
                    : string.Equals(turn.Role, "user", StringComparison.OrdinalIgnoreCase)
                        ? ChatRole.User
                        : (ChatRole?)null;

                if (role is null)
                {
                    continue;
                }

                var safeContent = SanitizeForPrompt(turn.Content, _aiSettings.MaxMessageLength * 2);
                messages.Add(new ChatMessage(role.Value, safeContent));
            }
        }

        messages.Add(new ChatMessage(ChatRole.User, SanitizeForPrompt(userMessage, _aiSettings.MaxMessageLength)));
        return messages;
    }

    private string BuildSystemPrompt()
    {
        return $"""
            You are the read-only City Central Library Assistant for students.

            Official library rules:
            - Loan period: {IBorrowService.LoanDurationDays} days from approval.
            - Maximum simultaneous pending or approved books per student: {IBorrowService.MaxActiveOrPendingRequests} books.
            - Late return fine: {_fineSettings.Currency} {_fineSettings.DailyRateKes:0.##} per late calendar day in East Africa Time (EAT, UTC+03:00).
            - Students cannot place new requests if they have an overdue loan, an unpaid fine, or a deactivated account, or duplicate requests for the same book.

            Strict rules you must always follow:
            1. Whenever a student asks for book recommendations, topics, authors, or availability, call the `search_available_books` tool first.
            2. ONLY recommend books returned by `search_available_books` from the library database. Never invent, guess, or suggest books from outside the tool results.
            3. If `search_available_books` returns no matching available books, state clearly that no matching available books were found in the catalog right now.
            4. You are strictly read-only: you CANNOT submit borrow requests, approve/reject requests, cancel requests, process returns, pay fines, or modify accounts or books. Tell the student how to do it in the app (e.g. open the Book Details page or My Books).
            5. Never ask for or expose passwords, email addresses, phone numbers, or other users' personal data.
            6. Keep answers concise, accurate, and friendly.
            """;
    }

    /// <summary>
    /// Strips email-like patterns so user-typed emails in prompts/history are not forwarded to the external AI provider.
    /// </summary>
    private static string SanitizeForPrompt(string text, int maxLength)
    {
        var redacted = EmailRegex().Replace(text.Trim(), "[redacted-email]");
        return redacted.Length <= maxLength ? redacted : redacted[..maxLength];
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    private sealed record LibraryPolicySnapshot(
        int LoanDurationDays,
        int MaxActiveOrPendingBooksPerStudent,
        decimal OverdueFinePerLateDay,
        string Currency,
        string TimeZone);
}
