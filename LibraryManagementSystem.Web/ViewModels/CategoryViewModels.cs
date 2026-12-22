using System.ComponentModel.DataAnnotations;
using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class CategoryCardViewModel
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public int BookCount { get; set; }

    public int AvailableCopies { get; set; }
}

public sealed class CategoryBrowseViewModel
{
    public string? Search { get; set; }

    public bool CanManageCategories { get; set; }

    public IReadOnlyList<CategoryCardViewModel> Categories { get; set; } = Array.Empty<CategoryCardViewModel>();
}

public sealed class CategoryCreateInputModel
{
    [Required(ErrorMessage = "Category name is required.")]
    [StringLength(80, MinimumLength = 2, ErrorMessage = "Category name must be between 2 and 80 characters.")]
    [Display(Name = "Category Name")]
    public string Name { get; set; } = string.Empty;

    [StringLength(300, ErrorMessage = "Description cannot exceed 300 characters.")]
    [Display(Name = "Description (Optional)")]
    public string? Description { get; set; }
}

public sealed class CategoryRenameInputModel
{
    [Required]
    public string Id { get; set; } = string.Empty;

    [Required(ErrorMessage = "Category name is required.")]
    [StringLength(80, MinimumLength = 2, ErrorMessage = "Category name must be between 2 and 80 characters.")]
    public string NewName { get; set; } = string.Empty;

    [StringLength(300, ErrorMessage = "Description cannot exceed 300 characters.")]
    public string? Description { get; set; }
}

public sealed class CategoryManageViewModel
{
    public CategoryCreateInputModel NewCategory { get; set; } = new();

    public IReadOnlyList<CategorySummary> Categories { get; set; } = Array.Empty<CategorySummary>();

    public AlertBannerViewModel? Notice { get; set; }
}
