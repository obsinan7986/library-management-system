using System.ComponentModel.DataAnnotations;
using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class AdminUserListViewModel
{
    public string? Query { get; set; }

    public UserRole? SelectedRole { get; set; }

    public bool? SelectedActiveState { get; set; }

    public string CurrentAdminId { get; set; } = string.Empty;

    public IReadOnlyList<User> Users { get; set; } = Array.Empty<User>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class CreateLibrarianViewModel
{
    [Required(ErrorMessage = "Full name is required.")]
    [StringLength(100, MinimumLength = 2)]
    [Display(Name = "Full Name")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email address is required.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [Display(Name = "Library Email Address")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Department is required.")]
    [StringLength(80, MinimumLength = 2)]
    [Display(Name = "Library Department / Desk")]
    public string Department { get; set; } = "Circulation Desk";

    [Required(ErrorMessage = "Password is required.")]
    [StringLength(100, MinimumLength = 8, ErrorMessage = "Password must be at least 8 characters long.")]
    [DataType(DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = "Please confirm the password.")]
    [DataType(DataType.Password)]
    [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
    [Display(Name = "Confirm Password")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public AlertBannerViewModel? Notice { get; set; }
}
