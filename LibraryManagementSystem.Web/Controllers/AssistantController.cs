using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Read-only student AI assistant backed by Microsoft.Extensions.AI (IChatClient).
/// </summary>
[Authorize(Roles = nameof(UserRole.Student))]
public class AssistantController : Controller
{
    private readonly ILibraryAssistantService _assistantService;

    public AssistantController(ILibraryAssistantService assistantService)
    {
        _assistantService = assistantService;
    }

    [HttpGet]
    public IActionResult Index()
    {
        var model = _assistantService.GetPageModel();
        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Ask(
        [FromBody] AssistantAskRequestViewModel? request,
        CancellationToken cancellationToken = default)
    {
        var studentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(studentUserId))
        {
            return Unauthorized();
        }

        if (request is null)
        {
            return BadRequest(new AssistantReplyViewModel
            {
                Succeeded = false,
                ErrorMessage = "Invalid chat request."
            });
        }

        var result = await _assistantService.AskAsync(studentUserId, request, cancellationToken);
        return Json(result);
    }
}
