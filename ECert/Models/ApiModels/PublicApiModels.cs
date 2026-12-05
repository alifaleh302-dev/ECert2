namespace ECert.Models.ApiModels;

/// <summary>
/// Explicit read models for the public v1 API. They are deliberately separate from the EF entities
/// so no internal or audit column can leak, and they are the only shapes the mobile client depends on.
/// </summary>
public sealed class PublicHomeDto
{
    public PublicSiteDto Site { get; init; } = new();
    public PublicThemeDto Theme { get; init; } = new();
    public PublicHeroDto Hero { get; init; } = new();
    public PublicStatsDto Stats { get; init; } = new();
    public IReadOnlyList<PublicSectionDto> Sections { get; init; } = Array.Empty<PublicSectionDto>();
    public IReadOnlyList<PublicSocialLinkDto> SocialLinks { get; init; } = Array.Empty<PublicSocialLinkDto>();
    public IReadOnlyList<PublicCategoryDto> Categories { get; init; } = Array.Empty<PublicCategoryDto>();
    public IReadOnlyList<PublicCourseCardDto> FeaturedCourses { get; init; } = Array.Empty<PublicCourseCardDto>();
    public IReadOnlyList<PublicPostCardDto> LatestNews { get; init; } = Array.Empty<PublicPostCardDto>();
    public IReadOnlyList<PublicInstructorDto> Instructors { get; init; } = Array.Empty<PublicInstructorDto>();
}

public sealed class PublicSiteDto
{
    public string Name { get; init; } = string.Empty;
    public string? Tagline { get; init; }
    public string? LogoUrl { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public string? Address { get; init; }
    public string? WorkingHours { get; init; }
}

public sealed class PublicThemeDto
{
    public string PrimaryColor { get; init; } = string.Empty;
    public string SecondaryColor { get; init; } = string.Empty;
    public string ButtonColor { get; init; } = string.Empty;
    public string NavbarColor { get; init; } = string.Empty;
    public string FooterColor { get; init; } = string.Empty;
}

public sealed class PublicHeroDto
{
    public IReadOnlyList<PublicHeroSlideDto> Slides { get; init; } = Array.Empty<PublicHeroSlideDto>();
    public IReadOnlyList<string> AnimatedTexts { get; init; } = Array.Empty<string>();
}

public sealed class PublicHeroSlideDto
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? ImageUrl { get; init; }
    public string? Button1Text { get; init; }
    public string? Button1Url { get; init; }
    public string? Button2Text { get; init; }
    public string? Button2Url { get; init; }
}

public sealed class PublicStatsDto
{
    public int Courses { get; init; }
    public int Instructors { get; init; }
    public int Trainees { get; init; }
    public int Certificates { get; init; }
    public IReadOnlyList<PublicStatCardDto> Cards { get; init; } = Array.Empty<PublicStatCardDto>();
}

public sealed class PublicStatCardDto
{
    public string Label { get; init; } = string.Empty;
    public string IconClass { get; init; } = string.Empty;
    public string Color { get; init; } = string.Empty;
    public int Value { get; init; }
}

public sealed class PublicSectionDto
{
    public string Key { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public int SortOrder { get; init; }
}

public sealed class PublicSocialLinkDto
{
    public string Platform { get; init; } = string.Empty;
    public string IconClass { get; init; } = string.Empty;
    public string? Url { get; init; }
}

public sealed class PublicCategoryDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string? IconUrl { get; init; }
    public int CourseCount { get; init; }
}

public sealed class PublicInstructorDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? ImageUrl { get; init; }
}

public class PublicCourseCardDto
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? TitleEnglish { get; init; }
    public string? Summary { get; init; }
    public string? ImageUrl { get; init; }
    public int CategoryId { get; init; }
    public string? CategoryName { get; init; }
    public decimal Price { get; init; }
    public decimal FinalPrice { get; init; }
    public bool IsFree { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? NextStartDate { get; init; }
    public string? DurationText { get; init; }
    public string? Location { get; init; }
    public IReadOnlyList<string> InstructorNames { get; init; } = Array.Empty<string>();
    public bool IsFeatured { get; init; }
    public int SeatsAvailable { get; init; }
    public bool HasAcceptingBatch { get; init; }
}

public sealed class PublicCourseDetailDto : PublicCourseCardDto
{
    public string? Description { get; init; }
    public string? Objectives { get; init; }
    public string? Content { get; init; }
    public IReadOnlyList<PublicCoursePartnerDto> Partners { get; init; } = Array.Empty<PublicCoursePartnerDto>();
    public PublicCertificateFeeDto? CertificateFee { get; init; }
    public IReadOnlyList<PublicCourseBatchDto> Batches { get; init; } = Array.Empty<PublicCourseBatchDto>();
}

public sealed class PublicCoursePartnerDto
{
    public string Name { get; init; } = string.Empty;
    public string? LogoUrl { get; init; }
}

public sealed class PublicCertificateFeeDto
{
    public string Name { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string? Description { get; init; }
}

public sealed class PublicCourseBatchDto
{
    public int Id { get; init; }
    public string Code { get; init; } = string.Empty;
    public string? Name { get; init; }
    public string? StartDate { get; init; }
    public string? EndDate { get; init; }
    public string? Schedule { get; init; }
    public string DeliveryMode { get; init; } = string.Empty;
    public string DeliveryModeLabel { get; init; } = string.Empty;
    public string? Location { get; init; }
    public int Capacity { get; init; }
    public int RemainingSeats { get; init; }
    public decimal Price { get; init; }
    public bool IsAcceptingApplications { get; init; }
    public bool IsFull { get; init; }
}

public class PublicPostCardDto
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Summary { get; init; }
    public string? ImageUrl { get; init; }
    public string Type { get; init; } = string.Empty;
    public string? Author { get; init; }
    public DateTime? PublishedAt { get; init; }
    public string Slug { get; init; } = string.Empty;
}

public sealed class PublicPostDetailDto : PublicPostCardDto
{
    public string? Content { get; init; }
}

public sealed class PublicPagedResult<T>
{
    public IReadOnlyList<T> Items { get; init; } = Array.Empty<T>();
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalCount { get; init; }
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public sealed class PublicCertificateDto
{
    public bool Valid { get; init; }
    public string? PublicId { get; init; }
    public string? StudentName { get; init; }
    public string? CourseName { get; init; }
    public string? IssuedAt { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? VerificationUrl { get; init; }
}
