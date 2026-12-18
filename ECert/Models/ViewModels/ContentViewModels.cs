using System.ComponentModel.DataAnnotations;

namespace ECert.Models.ViewModels;

public sealed record LookupOption(int Id, string Label);

/// <summary>Admin content workspace listing, including the filter state and lookups.</summary>
public class ContentIndexViewModel
{
    public IReadOnlyList<ContentItem> Items { get; set; } = Array.Empty<ContentItem>();
    public IReadOnlyList<ContentCategory> Categories { get; set; } = Array.Empty<ContentCategory>();

    public string? Search { get; set; }
    public string? Type { get; set; }
    public string? Status { get; set; }
    public string? AudienceType { get; set; }
    public int? CategoryId { get; set; }
    public bool? IsPinned { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public bool CanManage { get; set; }
}

/// <summary>Create/edit form for an editorial item.</summary>
public class ContentEditViewModel
{
    public int Id { get; set; }

    [Required(ErrorMessage = "نوع المحتوى مطلوب")]
    public string Type { get; set; } = ContentTypes.Announcement;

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

    [Display(Name = "الفئة")]
    public int? CategoryId { get; set; }

    [Display(Name = "الوسوم")]
    public List<int> TagIds { get; set; } = new();

    [Display(Name = "وسوم جديدة")]
    public string? NewTags { get; set; }

    [Required]
    [Display(Name = "الجمهور")]
    public string AudienceType { get; set; } = ContentAudienceTypes.All;

    [Display(Name = "فئة الجمهور")]
    public int? AudienceCategoryId { get; set; }

    [Display(Name = "دورة الجمهور")]
    public int? AudienceCourseId { get; set; }

    [Display(Name = "دفعة الجمهور")]
    public int? AudienceBatchId { get; set; }

    [Display(Name = "الأولوية")]
    public string Priority { get; set; } = ContentPriorities.Normal;

    [Display(Name = "مثبت")]
    public bool IsPinned { get; set; }

    [Display(Name = "تاريخ النشر")]
    public DateTime? PublishAt { get; set; }

    [Display(Name = "تاريخ الانتهاء")]
    public DateTime? ExpireAt { get; set; }

    /// <summary>Current lifecycle status; null on the create form.</summary>
    public string? Status { get; set; }

    public IReadOnlyList<LookupOption> CategoryOptions { get; set; } = Array.Empty<LookupOption>();
    public IReadOnlyList<LookupOption> TagOptions { get; set; } = Array.Empty<LookupOption>();
    public IReadOnlyList<LookupOption> CourseOptions { get; set; } = Array.Empty<LookupOption>();
    public IReadOnlyList<LookupOption> BatchOptions { get; set; } = Array.Empty<LookupOption>();
}

public class ContentCategoryFormViewModel
{
    public int Id { get; set; }

    [Required(ErrorMessage = "اسم الفئة مطلوب")]
    [StringLength(120)]
    [Display(Name = "اسم الفئة")]
    public string Name { get; set; } = string.Empty;

    [StringLength(200)]
    [RegularExpression("^[a-zA-Z0-9][a-zA-Z0-9-]*$",
        ErrorMessage = "الرابط المختصر يقبل الأحرف اللاتينية والأرقام والشرطة فقط")]
    [Display(Name = "الرابط المختصر")]
    public string? Slug { get; set; }

    [Display(Name = "الترتيب")]
    public int SortOrder { get; set; }

    [Display(Name = "نشطة")]
    public bool IsActive { get; set; } = true;
}

public class ContentCategoriesViewModel
{
    public IReadOnlyList<ContentCategory> Categories { get; set; } = Array.Empty<ContentCategory>();
    public bool CanManage { get; set; }
}

/// <summary>Public news/announcement listing with its active filters.</summary>
public class PublicContentListViewModel
{
    public IReadOnlyList<ContentItem> Items { get; set; } = Array.Empty<ContentItem>();
    public string? Type { get; set; }
    public string? Search { get; set; }
}
