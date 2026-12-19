using System.ComponentModel.DataAnnotations;

namespace ECert.Models.ViewModels;

/// <summary>Admin content workspace listing, including the filter state and lookups.</summary>
public class ContentIndexViewModel
{
    public IReadOnlyList<ContentItem> Items { get; set; } = Array.Empty<ContentItem>();

    public string? Search { get; set; }
    public string? Status { get; set; }
    public bool? IsPinned { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public bool CanManage { get; set; }
}

/// <summary>Create/edit form for an editorial item.</summary>
public class ContentEditViewModel
{
    public int Id { get; set; }

    [Required(ErrorMessage = "العنوان مطلوب")]
    [StringLength(300)]
    [Display(Name = "العنوان")]
    public string Title { get; set; } = string.Empty;

    [StringLength(200)]
    [RegularExpression("^[a-zA-Z0-9][a-zA-Z0-9-]*$",
        ErrorMessage = "الرابط المختصر يقبل الأحرف اللاتينية والأرقام والشرطة فقط")]
    [Display(Name = "الرابط المختصر")]
    public string? Slug { get; set; }

    [StringLength(1000)]
    [Display(Name = "الملخص")]
    public string? Summary { get; set; }

    [Required(ErrorMessage = "نص المحتوى مطلوب")]
    [Display(Name = "النص")]
    public string? Body { get; set; }

    public string? BodyMarkup { get; set; }

    public bool MediaComposer { get; set; }
    public bool RemoveCover { get; set; }

    [StringLength(500)]
    [Display(Name = "صورة الغلاف")]
    public string? CoverImageUrl { get; set; }


    [Display(Name = "الوسوم")]
    public List<int> TagIds { get; set; } = new();

    [Display(Name = "وسوم جديدة")]
    public string? NewTags { get; set; }

    [Display(Name = "مثبت")]
    public bool IsPinned { get; set; }

    [Display(Name = "تاريخ النشر")]
    public DateTime? PublishAt { get; set; }

    [Display(Name = "تاريخ الانتهاء")]
    public DateTime? ExpireAt { get; set; }

    /// <summary>Current lifecycle status; null on the create form.</summary>
    public string? Status { get; set; }

}

/// <summary>Public news/announcement listing with its active filters.</summary>
public class PublicContentListViewModel
{
    public IReadOnlyList<ContentItem> Items { get; set; } = Array.Empty<ContentItem>();
    public string? Search { get; set; }
}
