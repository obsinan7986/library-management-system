using LibraryManagementSystem.Web.ViewModels;

namespace LibraryManagementSystem.Web.Services;

public interface ILibraryAssistantService
{
    bool IsAvailable { get; }

    AssistantPageViewModel GetPageModel();

    Task<AssistantReplyViewModel> AskAsync(
        string studentUserId,
        AssistantAskRequestViewModel request,
        CancellationToken cancellationToken = default);
}
