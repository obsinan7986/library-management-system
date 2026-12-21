using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace LibraryManagementSystem.Web.Controllers;

public class AccountController : Controller
{
    private readonly IAuthService _authService;

    public AccountController(IAuthService authService)
    {
        _authService = authService;
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToCurrentRoleDashboard();
        }

        var model = new LoginViewModel
        {
            ReturnUrl = returnUrl,
            PreviewNotice = TempData["AuthNotice"] is string message
                ? new AlertBannerViewModel
                {
                    Tone = "success",
                    Title = "Account Ready",
                    Message = message
                }
                : null
        };

        return View(model);
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("auth-post")]
    public async Task<IActionResult> Login(LoginViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await _authService.AuthenticateAsync(
            model.Email,
            model.Password,
            cancellationToken: cancellationToken);

        if (!result.Succeeded || result.Principal is null || result.User is null)
        {
            model.PreviewNotice = new AlertBannerViewModel
            {
                Tone = result.IsLockedOut ? "warning" : "danger",
                Title = result.IsLockedOut ? "Account Temporarily Locked" : "Sign-In Failed",
                Message = result.ErrorMessage ?? AuthService.InvalidCredentialsMessage
            };
            model.Password = string.Empty;
            return View(model);
        }

        var authProperties = new AuthenticationProperties
        {
            IsPersistent = model.RememberMe,
            AllowRefresh = true
        };

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            result.Principal,
            authProperties);

        if (!string.IsNullOrWhiteSpace(model.ReturnUrl) && Url.IsLocalUrl(model.ReturnUrl))
        {
            return Redirect(model.ReturnUrl);
        }

        return RedirectToRoleDashboard(result.User.Role);
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult Register()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToCurrentRoleDashboard();
        }

        return View(new RegisterViewModel());
    }

    [HttpPost]
    [AllowAnonymous]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("auth-post")]
    public async Task<IActionResult> Register(RegisterViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await _authService.RegisterStudentAsync(
            model.FullName,
            model.Email,
            model.Department,
            model.Password,
            cancellationToken);

        if (!result.Succeeded)
        {
            model.PreviewNotice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Registration Failed",
                Message = result.ErrorMessage ?? "Unable to create your account."
            };
            model.Password = string.Empty;
            model.ConfirmPassword = string.Empty;
            return View(model);
        }

        TempData["AuthNotice"] = "Your student account has been created. Please sign in.";
        return RedirectToAction(nameof(Login));
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return RedirectToAction("Index", "Home");
    }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> Profile(CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var user = await _authService.GetUserByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        return View(new ProfileViewModel
        {
            FullName = user.FullName,
            Email = user.Email,
            Role = user.Role.ToString(),
            Department = user.Department,
            IsActive = user.IsActive,
            CreatedAtUtc = user.CreatedAtUtc
        });
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Profile(ProfileViewModel model, CancellationToken cancellationToken)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var existingUser = await _authService.GetUserByIdAsync(userId, cancellationToken);
        if (existingUser is null)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return RedirectToAction(nameof(Login));
        }

        model.Email = existingUser.Email;
        model.Role = existingUser.Role.ToString();
        model.IsActive = existingUser.IsActive;
        model.CreatedAtUtc = existingUser.CreatedAtUtc;

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var result = await _authService.UpdateProfileAsync(
            userId,
            model.FullName,
            model.Department,
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            model.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Update Failed",
                Message = result.ErrorMessage ?? "Could not update your profile."
            };
            return View(model);
        }

        // Refresh the authentication cookie so the updated display name appears immediately.
        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            AuthService.CreatePrincipal(result.Data));

        model.FullName = result.Data.FullName;
        model.Department = result.Data.Department;
        model.Notice = new AlertBannerViewModel
        {
            Tone = "success",
            Title = "Profile Saved",
            Message = "Your profile details have been updated."
        };

        return View(model);
    }

    [HttpGet]
    [Authorize]
    public IActionResult ChangePassword()
    {
        return View(new ChangePasswordViewModel());
    }

    [HttpPost]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(ChangePasswordViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var result = await _authService.ChangePasswordAsync(
            userId,
            model.CurrentPassword,
            model.NewPassword,
            cancellationToken);

        if (!result.Succeeded)
        {
            model.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Password Update Failed",
                Message = result.ErrorMessage ?? "Unable to change your password."
            };
            return View(model);
        }

        return View(new ChangePasswordViewModel
        {
            Notice = new AlertBannerViewModel
            {
                Tone = "success",
                Title = "Password Changed",
                Message = "Your password has been updated securely."
            }
        });
    }

    [HttpGet]
    [AllowAnonymous]
    public IActionResult AccessDenied()
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return View();
    }

    private IActionResult RedirectToCurrentRoleDashboard()
    {
        if (User.IsInRole(nameof(UserRole.Admin)))
        {
            return RedirectToAction("Admin", "Dashboard");
        }

        if (User.IsInRole(nameof(UserRole.Librarian)))
        {
            return RedirectToAction("Librarian", "Dashboard");
        }

        if (User.IsInRole(nameof(UserRole.Student)))
        {
            return RedirectToAction("Student", "Dashboard");
        }

        return RedirectToAction("Index", "Home");
    }

    private IActionResult RedirectToRoleDashboard(UserRole role)
    {
        return role switch
        {
            UserRole.Admin => RedirectToAction("Admin", "Dashboard"),
            UserRole.Librarian => RedirectToAction("Librarian", "Dashboard"),
            _ => RedirectToAction("Student", "Dashboard")
        };
    }
}
