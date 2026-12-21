using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Tests;

public class Part11AiAssistantTests
{
    [Fact]
    public async Task AskAsync_SendsRealLibraryRules_RedactsEmails_AndCallsReadOnlyBookSearchTool()
    {
        var bookInDb = new Book
        {
            Id = "bk-db-1",
            Title = "Designing Data-Intensive Applications",
            Author = "Martin Kleppmann",
            Isbn = "978-1449373320",
            Category = "Distributed Systems",
            TotalCopies = 5,
            AvailableCopies = 3,
            ShelfLocation = "CS-A1"
        };

        var bookService = new FakeReadOnlyBookService([bookInDb]);
        var fakeChat = new FakeChatClient(async (messages, options, ct) =>
        {
            // Simulate model invoking the read-only catalog search tool provided in ChatOptions.Tools
            var searchTool = options?.Tools?.OfType<AIFunction>().FirstOrDefault(t => t.Name == "search_available_books");
            Assert.NotNull(searchTool);

            var toolArgs = new AIFunctionArguments(new Dictionary<string, object?> { ["query"] = "Data" });
            await searchTool.InvokeAsync(toolArgs, ct);

            return new ChatResponse(new ChatMessage(
                ChatRole.Assistant,
                "Designing Data-Intensive Applications is available (3 of 5 copies). Loan limit is 3 books for 14 days (KES 20/day late fine)."));
        });

        var service = CreateAssistantService(fakeChat, bookService);

        var reply = await service.AskAsync("stu-1", new AssistantAskRequestViewModel
        {
            Message = "Find Data books; my email is student@university.ac.ke"
        });

        Assert.True(reply.Succeeded);
        Assert.False(reply.IsUnavailable);
        Assert.Single(reply.RecommendedBooks);
        Assert.Equal(bookInDb.Id, reply.RecommendedBooks[0].Id);
        Assert.Equal(bookInDb.Title, reply.RecommendedBooks[0].Title);

        // Verified SearchBooksAsync was strictly called with available + non-archived filters, and zero writes occurred
        Assert.True(bookService.LastOnlyAvailable);
        Assert.False(bookService.LastIncludeArchived);
        Assert.False(bookService.AnyWriteCalled);

        // Verified rules are present in the system prompt and no raw email/password reached the AI client
        Assert.NotNull(fakeChat.CapturedMessages);
        var combinedPrompt = string.Join("\n", fakeChat.CapturedMessages.Select(m => m.Text));
        Assert.Contains("14 days", combinedPrompt);
        Assert.Contains("3 books", combinedPrompt);
        Assert.Contains("KES 20", combinedPrompt);
        Assert.DoesNotContain("student@university.ac.ke", combinedPrompt);
        Assert.Contains("[redacted-email]", combinedPrompt);
    }

    [Fact]
    public async Task AskAsync_RejectsOverlongMessage_WithoutCallingAiClient()
    {
        var fakeChat = new FakeChatClient((_, _, _) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Should not run"))));
        var service = CreateAssistantService(
            fakeChat,
            new FakeReadOnlyBookService([]),
            new AiAssistantSettings { Enabled = true, Provider = "Gemini", MaxMessageLength = 50, MaxRequestsPerMinute = 5 });

        var reply = await service.AskAsync("stu-1", new AssistantAskRequestViewModel
        {
            Message = new string('a', 51)
        });

        Assert.False(reply.Succeeded);
        Assert.Contains("50", reply.ErrorMessage);
        Assert.Equal(0, fakeChat.CallCount);
    }

    [Fact]
    public async Task AskAsync_EnforcesPerStudentRequestsPerMinute_AndResetsAfterOneMinute()
    {
        var timeProvider = new MutableTimeProvider(new DateTime(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc));
        var fakeChat = new FakeChatClient((_, _, _) => Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "OK"))));
        var service = CreateAssistantService(
            fakeChat,
            new FakeReadOnlyBookService([]),
            new AiAssistantSettings { Enabled = true, Provider = "Gemini", MaxMessageLength = 400, MaxRequestsPerMinute = 2 },
            timeProvider);

        var first = await service.AskAsync("stu-1", new AssistantAskRequestViewModel { Message = "Hello 1" });
        var second = await service.AskAsync("stu-1", new AssistantAskRequestViewModel { Message = "Hello 2" });
        var third = await service.AskAsync("stu-1", new AssistantAskRequestViewModel { Message = "Hello 3" });
        var otherStudent = await service.AskAsync("stu-2", new AssistantAskRequestViewModel { Message = "Hello other" });

        Assert.True(first.Succeeded);
        Assert.Equal(1, first.RemainingRequestsThisMinute);
        Assert.True(second.Succeeded);
        Assert.Equal(0, second.RemainingRequestsThisMinute);

        Assert.False(third.Succeeded);
        Assert.True(third.IsRateLimited);
        Assert.True(otherStudent.Succeeded);
        Assert.Equal(3, fakeChat.CallCount);

        // Advance clock past the 60-second sliding window
        timeProvider.Advance(TimeSpan.FromSeconds(61));
        var afterCooldown = await service.AskAsync("stu-1", new AssistantAskRequestViewModel { Message = "Hello again" });

        Assert.True(afterCooldown.Succeeded);
        Assert.Equal(4, fakeChat.CallCount);
    }

    [Fact]
    public async Task AskAsync_ReturnsFriendlyMessage_WhenAiIsOffOrProviderThrows()
    {
        var disabledService = CreateAssistantService(
            chatClient: null,
            new FakeReadOnlyBookService([]),
            new AiAssistantSettings { Enabled = true, Provider = "Gemini" });

        Assert.False(disabledService.IsAvailable);
        var offlineReply = await disabledService.AskAsync("stu-1", new AssistantAskRequestViewModel { Message = "Hi" });
        Assert.False(offlineReply.Succeeded);
        Assert.True(offlineReply.IsUnavailable);
        Assert.False(string.IsNullOrWhiteSpace(offlineReply.ErrorMessage));

        var failingClient = new FakeChatClient((_, _, _) => throw new HttpRequestException("Upstream Gemini error 503"));
        var failingService = CreateAssistantService(failingClient, new FakeReadOnlyBookService([]));

        var errorReply = await failingService.AskAsync("stu-1", new AssistantAskRequestViewModel { Message = "Hi" });
        Assert.False(errorReply.Succeeded);
        Assert.True(errorReply.IsUnavailable);
        Assert.Contains("temporarily unavailable", errorReply.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AssistantController_RequiresStudentRole_AndAntiForgeryOnAsk()
    {
        var authorizeAttr = typeof(AssistantController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .OfType<AuthorizeAttribute>()
            .FirstOrDefault();

        Assert.NotNull(authorizeAttr);
        Assert.Equal(nameof(UserRole.Student), authorizeAttr.Roles);

        var askMethod = typeof(AssistantController).GetMethod(nameof(AssistantController.Ask));
        Assert.NotNull(askMethod);
        Assert.NotNull(askMethod.GetCustomAttributes(typeof(HttpPostAttribute), inherit: true).FirstOrDefault());
        Assert.NotNull(askMethod.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), inherit: true).FirstOrDefault());

        var controller = new AssistantController(CreateAssistantService(null, new FakeReadOnlyBookService([])))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "stu-1"), new Claim(ClaimTypes.Role, nameof(UserRole.Student))],
                        "TestAuth"))
                }
            }
        };

        var viewResult = Assert.IsType<ViewResult>(controller.Index());
        Assert.IsType<AssistantPageViewModel>(viewResult.Model);
    }

    private static LibraryAssistantService CreateAssistantService(
        IChatClient? chatClient,
        IBookService bookService,
        AiAssistantSettings? settings = null,
        TimeProvider? timeProvider = null)
    {
        var tp = timeProvider ?? new MutableTimeProvider(new DateTime(2026, 12, 16, 16, 0, 0, DateTimeKind.Utc));
        return new LibraryAssistantService(
            bookService,
            new SlidingWindowAiRateLimiter(tp),
            Options.Create(settings ?? new AiAssistantSettings { Enabled = true, Provider = "Gemini", Model = "gemini-3.5-flash-lite" }),
            Options.Create(new FineSettings { DailyRateKes = 20m, Currency = "KES" }),
            NullLogger<LibraryAssistantService>.Instance,
            chatClient);
    }

    private sealed class MutableTimeProvider(DateTime initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = new(DateTime.SpecifyKind(initialUtc, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class FakeChatClient(Func<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken, Task<ChatResponse>> handler) : IChatClient
    {
        public int CallCount { get; private set; }
        public IReadOnlyList<ChatMessage>? CapturedMessages { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            CapturedMessages = messages.ToList();
            return handler(CapturedMessages, options, cancellationToken);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class FakeReadOnlyBookService(IReadOnlyList<Book> books) : IBookService
    {
        public bool? LastOnlyAvailable { get; private set; }
        public bool? LastIncludeArchived { get; private set; }
        public bool AnyWriteCalled { get; private set; }

        public Task<PagedResult<Book>> SearchBooksAsync(
            string? query,
            string? category,
            bool? onlyAvailable,
            bool includeArchived,
            BookSortOption sortBy,
            int page,
            int pageSize = 9,
            CancellationToken cancellationToken = default)
        {
            LastOnlyAvailable = onlyAvailable;
            LastIncludeArchived = includeArchived;

            var matched = books.Where(b =>
                (!onlyAvailable.GetValueOrDefault() || b.AvailableCopies > 0)
                && (includeArchived || !b.IsArchived)
                && (string.IsNullOrWhiteSpace(query)
                    || b.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || b.Author.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || b.Category.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .Take(pageSize)
                .ToList();

            return Task.FromResult(new PagedResult<Book>(matched, matched.Count, page, pageSize));
        }

        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(books.FirstOrDefault(b => b.Id == id));

        public Task<ServiceResult<Book>> CreateBookAsync(BookUpsertInput input, string actingUserId, CancellationToken cancellationToken = default)
        {
            AnyWriteCalled = true;
            throw new InvalidOperationException("Assistant must never create books.");
        }

        public Task<ServiceResult<Book>> UpdateBookAsync(string id, BookUpsertInput input, string actingUserId, CancellationToken cancellationToken = default)
        {
            AnyWriteCalled = true;
            throw new InvalidOperationException("Assistant must never update books.");
        }

        public Task<ServiceResult<Book>> ArchiveBookAsync(string id, string actingUserId, CancellationToken cancellationToken = default)
        {
            AnyWriteCalled = true;
            throw new InvalidOperationException("Assistant must never archive books.");
        }

        public Task<ServiceResult<Book>> RestoreBookAsync(string id, string actingUserId, CancellationToken cancellationToken = default)
        {
            AnyWriteCalled = true;
            throw new InvalidOperationException("Assistant must never restore books.");
        }
    }
}
