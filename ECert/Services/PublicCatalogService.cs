using System.Globalization;
using System.Text;
using ECert.Data;
using ECert.Models;
using ECert.Models.ApiModels;
using ECert.Models.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

public enum PublicCertificateLookupStatus
{
    Ok,
    NotFound,
    SignatureRequired
}

public sealed record PublicCertificateLookupResult(
    PublicCertificateLookupStatus Status, PublicCertificateDto? Certificate = null);

/// <summary>
/// Read-only queries behind <c>/api/v1/public</c>. Every method maps EF entities to the explicit
/// DTOs in <see cref="PublicHomeDto"/> and friends, so internal columns never reach an anonymous
/// caller, and it mirrors the queries the public MVC pages already run so the mobile app sees the
/// same content.
/// </summary>
public class PublicCatalogService
{
    private const int HomeCourseCount = 6;
    private const int HomeNewsCount = 3;
    private const int HomeInstructorCount = 4;
    private const int MaxPageSize = 100;

    private readonly ECertDbContext _db;
    private readonly BatchCapacityService _capacity;
    private readonly CertificateSecurityService _certificateSecurity;

    public PublicCatalogService(
        ECertDbContext db, BatchCapacityService capacity, CertificateSecurityService certificateSecurity)
    {
        _db = db;
        _capacity = capacity;
        _certificateSecurity = certificateSecurity;
    }

    public async Task<PublicHomeDto> GetHomeAsync(CancellationToken ct = default)
    {
        var slides = await _db.HeroSlides.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SortOrder)
            .ToListAsync(ct);

        var animatedTexts = await _db.HeroAnimatedTexts.AsNoTracking()
            .Where(t => t.IsActive)
            .OrderBy(t => t.SortOrder)
            .Select(t => t.Text)
            .ToListAsync(ct);

        var sections = await _db.HomepageSections.AsNoTracking()
            .Where(s => s.IsVisible)
            .OrderBy(s => s.SortOrder)
            .ToListAsync(ct);

        var statCards = await _db.StatCards.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SortOrder)
            .ToListAsync(ct);

        var socialLinks = await _db.SocialLinks.AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.SortOrder)
            .ToListAsync(ct);

        var contact = await _db.ContactInfos.AsNoTracking().FirstOrDefaultAsync(ct);
        var theme = await _db.ThemeSettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ThemeSetting();
        var settings = await _db.SiteSettings.AsNoTracking().ToListAsync(ct);

        var categories = await _db.Categories.AsNoTracking()
            .Where(c => c.IsActive)
            .Include(c => c.Courses.Where(co => co.Status == CourseStatuses.Published ||
                                                co.Status == CourseStatuses.OpenForRegistration))
            .OrderBy(c => c.CategoryId)
            .ToListAsync(ct);

        var courses = await HomeCoursesQuery().ToListAsync(ct);
        await _capacity.LoadCountersAsync(courses.SelectMany(c => c.Batches).ToList(), ct);

        var news = await _db.Posts.AsNoTracking()
            .Where(p => p.Status == "Published" && p.PostType == "News")
            .OrderByDescending(p => p.PublishedAt)
            .ThenByDescending(p => p.PostId)
            .Take(HomeNewsCount)
            .ToListAsync(ct);

        var instructors = await _db.Instructors.AsNoTracking()
            .Where(i => i.IsActive)
            .OrderBy(i => i.InstructorId)
            .Take(HomeInstructorCount)
            .ToListAsync(ct);

        var statsCourses = await _db.Courses.CountAsync(
            c => c.Status != CourseStatuses.Archived && c.Status != CourseStatuses.Draft, ct);
        var statsInstructors = await _db.Instructors.CountAsync(i => i.IsActive, ct);
        var statsTrainees = await _db.Registrations.CountAsync(ct);
        var statsCertificates = await _db.Certificates.CountAsync(ct);

        string Setting(string key) => settings.FirstOrDefault(s => s.Key == key)?.Value ?? string.Empty;

        var siteName = Setting("SiteName");
        if (string.IsNullOrWhiteSpace(siteName)) siteName = "مركز التدريب المهني";

        return new PublicHomeDto
        {
            Site = new PublicSiteDto
            {
                Name = siteName,
                Tagline = NullIfEmpty(Setting("MetaDescription")),
                LogoUrl = NullIfEmpty(Setting("LogoUrl")),
                Phone = contact is null ? null
                    : contact.ShowPhone && !string.IsNullOrWhiteSpace(contact.Phone) ? contact.Phone
                    : contact.ShowMobile && !string.IsNullOrWhiteSpace(contact.Mobile) ? contact.Mobile
                    : null,
                Email = contact?.ShowEmail == true ? NullIfEmpty(contact.Email) : null,
                Address = contact?.ShowAddress == true ? NullIfEmpty(contact.Address) : null,
                WorkingHours = contact?.ShowWorkingHours == true ? NullIfEmpty(contact.WorkingHours) : null
            },
            Theme = new PublicThemeDto
            {
                PrimaryColor = theme.PrimaryColor,
                SecondaryColor = theme.SecondaryColor,
                ButtonColor = theme.ButtonColor,
                NavbarColor = theme.NavbarColor,
                FooterColor = theme.FooterColor
            },
            Hero = new PublicHeroDto
            {
                Slides = slides.Select(s => new PublicHeroSlideDto
                {
                    Title = s.Title,
                    Description = s.Description,
                    ImageUrl = s.ImageUrl,
                    Button1Text = s.Button1Text,
                    Button1Url = s.Button1Url,
                    Button2Text = s.Button2Text,
                    Button2Url = s.Button2Url
                }).ToList(),
                AnimatedTexts = animatedTexts
            },
            Stats = new PublicStatsDto
            {
                Courses = statsCourses,
                Instructors = statsInstructors,
                Trainees = statsTrainees,
                Certificates = statsCertificates,
                Cards = statCards.Select(c => new PublicStatCardDto
                {
                    Label = c.Label,
                    IconClass = c.IconClass,
                    Color = c.Color,
                    Value = StatValue(c, statsCourses, statsInstructors, statsTrainees, statsCertificates)
                }).ToList()
            },
            Sections = sections.Select(s => new PublicSectionDto
            {
                Key = s.SectionKey,
                Name = s.SectionName,
                SortOrder = s.SortOrder
            }).ToList(),
            SocialLinks = socialLinks
                .Where(s => !string.IsNullOrWhiteSpace(s.Url))
                .Select(s => new PublicSocialLinkDto
                {
                    Platform = s.PlatformName,
                    IconClass = s.IconClass,
                    Url = s.Url
                }).ToList(),
            Categories = categories.Select(MapCategory).ToList(),
            FeaturedCourses = courses.Select(MapCourseCard).ToList(),
            LatestNews = news.Select(MapPostCard).ToList(),
            Instructors = instructors.Select(i => new PublicInstructorDto
            {
                Id = i.InstructorId,
                Name = i.FullName,
                Title = i.Specialization,
                ImageUrl = i.PhotoUrl
            }).ToList()
        };
    }

    public async Task<IReadOnlyList<PublicCategoryDto>> GetCategoriesAsync(CancellationToken ct = default)
    {
        var categories = await _db.Categories.AsNoTracking()
            .Where(c => c.IsActive)
            .Include(c => c.Courses.Where(co => co.Status != CourseStatuses.Draft &&
                                                co.Status != CourseStatuses.Archived))
            .OrderBy(c => c.CategoryId)
            .ToListAsync(ct);

        return categories.Select(MapCategory).ToList();
    }

    public async Task<PublicPagedResult<PublicCourseCardDto>> GetCoursesAsync(
        string? search, int? categoryId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.Courses.AsNoTracking()
            .Where(c => c.Status != CourseStatuses.Draft && c.Status != CourseStatuses.Archived)
            .Include(c => c.Category)
            .Include(c => c.Instructor)
            .Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(c => c.Batches)
            .AsSplitQuery();

        if (categoryId is int id)
            query = query.Where(c => c.CategoryId == id);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(c =>
                c.CourseName.Contains(term) ||
                (c.CourseNameArabic != null && c.CourseNameArabic.Contains(term)) ||
                (c.CourseNameEnglish != null && c.CourseNameEnglish.Contains(term)));
        }

        var ordered = query
            .OrderByDescending(c => c.IsFeatured)
            .ThenByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.CourseId);

        var result = await ordered.ToPagedResultAsync(page, Math.Clamp(pageSize, 1, MaxPageSize), ct);
        await _capacity.LoadCountersAsync(result.Items.SelectMany(c => c.Batches).ToList(), ct);

        return new PublicPagedResult<PublicCourseCardDto>
        {
            Items = result.Items.Select(MapCourseCard).ToList(),
            Page = result.Page,
            PageSize = result.PageSize,
            TotalCount = result.TotalCount
        };
    }

    public async Task<PublicCourseDetailDto?> GetCourseAsync(int courseId, CancellationToken ct = default)
    {
        var course = await _db.Courses.AsNoTracking()
            .Include(c => c.Category)
            .Include(c => c.Instructor)
            .Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(c => c.Batches)
            .Include(c => c.Partners)
            .Include(c => c.Fees)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.CourseId == courseId, ct);

        if (course is null || !course.IsPubliclyVisible) return null;

        var publicBatches = course.Batches
            .Where(b => b.Status == BatchStatuses.Open || b.Status == BatchStatuses.Published)
            .OrderBy(b => b.StartDate ?? DateTime.MaxValue)
            .ThenBy(b => b.BatchId)
            .ToList();
        await _capacity.LoadCountersAsync(publicBatches, ct);

        var card = MapCourseCard(course);
        var fee = course.CertificateFee;

        return new PublicCourseDetailDto
        {
            Id = card.Id,
            Title = card.Title,
            TitleEnglish = card.TitleEnglish,
            Summary = card.Summary,
            ImageUrl = card.ImageUrl,
            CategoryId = card.CategoryId,
            CategoryName = card.CategoryName,
            Price = card.Price,
            FinalPrice = card.FinalPrice,
            IsFree = card.IsFree,
            Status = card.Status,
            NextStartDate = card.NextStartDate,
            DurationText = card.DurationText,
            Location = card.Location,
            InstructorNames = card.InstructorNames,
            IsFeatured = card.IsFeatured,
            SeatsAvailable = card.SeatsAvailable,
            HasAcceptingBatch = card.HasAcceptingBatch,
            Description = course.FullDescription,
            Objectives = course.Objectives,
            Content = course.Content,
            Partners = course.Partners
                .OrderBy(p => p.SortOrder)
                .ThenBy(p => p.CoursePartnerId)
                .Select(p => new PublicCoursePartnerDto { Name = p.Name, LogoUrl = p.LogoUrl })
                .ToList(),
            CertificateFee = fee is null ? null : new PublicCertificateFeeDto
            {
                Name = fee.Name,
                Amount = fee.Amount,
                Description = fee.Description
            },
            Batches = publicBatches.Select(b => MapBatch(course, b)).ToList()
        };
    }

    public async Task<PublicPagedResult<PublicPostCardDto>> GetPostsAsync(
        string? type, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var query = _db.Posts.AsNoTracking()
            .Where(p => p.Status == "Published" && (p.PublishedAt == null || p.PublishedAt <= now));

        var normalizedType = type?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedType))
        {
            query = string.Equals(normalizedType, ContentTypes.News, StringComparison.OrdinalIgnoreCase)
                ? query.Where(p => p.PostType == "News")
                : query.Where(p => p.PostType != "News");
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(p => p.Title.Contains(term) || p.Content.Contains(term));
        }

        var ordered = query
            .OrderByDescending(p => p.PublishedAt ?? p.CreatedAt)
            .ThenByDescending(p => p.PostId);

        var result = await ordered.ToPagedResultAsync(page, Math.Clamp(pageSize, 1, MaxPageSize), ct);

        return new PublicPagedResult<PublicPostCardDto>
        {
            Items = result.Items.Select(MapPostCard).ToList(),
            Page = result.Page,
            PageSize = result.PageSize,
            TotalCount = result.TotalCount
        };
    }

    public async Task<PublicPostDetailDto?> GetPostAsync(string slug, CancellationToken ct = default)
    {
        var postId = ParsePostId(slug);
        if (postId is null) return null;

        var now = DateTime.Now;
        var post = await _db.Posts.AsNoTracking()
            .FirstOrDefaultAsync(p => p.PostId == postId.Value &&
                                      p.Status == "Published" &&
                                      (p.PublishedAt == null || p.PublishedAt <= now), ct);
        if (post is null) return null;

        var card = MapPostCard(post);
        return new PublicPostDetailDto
        {
            Id = card.Id,
            Title = card.Title,
            Summary = card.Summary,
            ImageUrl = card.ImageUrl,
            Type = card.Type,
            Author = card.Author,
            PublishedAt = card.PublishedAt,
            Slug = card.Slug,
            Content = post.Content
        };
    }

    /// <summary>
    /// Public certificate summary. The existing public verification flow only trusts a signed link,
    /// so a request without a valid <c>sig</c> is refused instead of exposing the record by its id.
    /// </summary>
    public async Task<PublicCertificateLookupResult> GetCertificateAsync(
        string publicId, string? signature, string baseUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(publicId))
            return new PublicCertificateLookupResult(PublicCertificateLookupStatus.NotFound);

        if (string.IsNullOrWhiteSpace(signature))
            return new PublicCertificateLookupResult(PublicCertificateLookupStatus.SignatureRequired);

        if (!_certificateSecurity.VerifySignature(publicId, signature))
            return new PublicCertificateLookupResult(PublicCertificateLookupStatus.NotFound);

        var normalized = publicId.Trim();
        var certificate = await _db.Certificates.AsNoTracking()
            .FirstOrDefaultAsync(c => c.PublicId == normalized, ct);
        if (certificate is null)
            return new PublicCertificateLookupResult(PublicCertificateLookupStatus.NotFound);

        return new PublicCertificateLookupResult(PublicCertificateLookupStatus.Ok, new PublicCertificateDto
        {
            Valid = string.Equals(certificate.Status, "Valid", StringComparison.OrdinalIgnoreCase),
            PublicId = certificate.PublicId,
            StudentName = certificate.TraineeNameArabic ?? certificate.TraineeName,
            CourseName = certificate.CourseNameArabic ?? certificate.CourseName,
            IssuedAt = FormatDate(certificate.IssueDate),
            Status = certificate.Status,
            VerificationUrl = _certificateSecurity.BuildVerificationUrl(certificate.PublicId, baseUrl)
        });
    }

    private IQueryable<Course> HomeCoursesQuery() =>
        _db.Courses.AsNoTracking()
            .Where(c => c.Status == CourseStatuses.Published ||
                        c.Status == CourseStatuses.OpenForRegistration)
            .Include(c => c.Category)
            .Include(c => c.Instructor)
            .Include(c => c.CourseInstructors).ThenInclude(ci => ci.Instructor)
            .Include(c => c.Batches)
            .AsSplitQuery()
            .OrderByDescending(c => c.IsFeatured)
            .ThenByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.CourseId)
            .Take(HomeCourseCount);

    private static PublicCategoryDto MapCategory(Category category) => new()
    {
        Id = category.CategoryId,
        Name = category.CategoryName,
        Description = category.Description,
        IconUrl = category.IconUrl,
        CourseCount = category.Courses.Count
    };

    private static PublicCourseCardDto MapCourseCard(Course course) => new()
    {
        Id = course.CourseId,
        Title = course.CourseNameArabic ?? course.CourseName,
        TitleEnglish = course.CourseNameEnglish,
        Summary = course.ShortDescription,
        ImageUrl = course.ImageUrl,
        CategoryId = course.CategoryId,
        CategoryName = course.Category?.CategoryName,
        Price = course.Price,
        FinalPrice = course.FinalPrice,
        IsFree = course.IsFree,
        Status = course.Status,
        NextStartDate = FormatDate(course.NextBatchStartDate),
        DurationText = course.DurationText,
        Location = course.Location,
        InstructorNames = course.AssignedInstructors.Select(i => i.FullName).ToList(),
        IsFeatured = course.IsFeatured,
        SeatsAvailable = course.AcceptingBatches.Where(b => b.Capacity > 0).Sum(b => b.RemainingSeats),
        HasAcceptingBatch = course.HasAcceptingBatch
    };

    private static PublicCourseBatchDto MapBatch(Course course, CourseBatch batch) => new()
    {
        Id = batch.BatchId,
        Code = batch.BatchCode,
        Name = batch.Name,
        StartDate = FormatDate(batch.StartDate),
        EndDate = FormatDate(batch.EndDate),
        Schedule = batch.Schedule,
        DeliveryMode = batch.DeliveryMode,
        DeliveryModeLabel = batch.DeliveryModeLabel,
        Location = batch.Location,
        Capacity = batch.Capacity,
        RemainingSeats = batch.RemainingSeats,
        Price = batch.PriceOverride ?? course.FinalPrice,
        IsAcceptingApplications = batch.IsAcceptingApplications,
        IsFull = batch.IsFull
    };

    private static PublicPostCardDto MapPostCard(Post post) => new()
    {
        Id = post.PostId,
        Title = post.Title,
        Summary = post.Content.Length > 300 ? post.Content[..300] : post.Content,
        ImageUrl = post.ImageUrl,
        Type = post.PostType,
        Author = post.Author,
        PublishedAt = post.PublishedAt ?? post.CreatedAt,
        Slug = PostSlug(post)
    };

    private static int StatValue(
        StatCard card, int courses, int instructors, int trainees, int certificates) =>
        card.IsDynamic
            ? card.DynamicSource switch
            {
                "Courses" => courses,
                "Instructors" => instructors,
                "Trainees" => trainees,
                "Certificates" => certificates,
                _ => card.StaticValue
            }
            : card.StaticValue;

    private static string? FormatDate(DateTime? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string PostSlug(Post post)
    {
        var slug = Slugify(post.Title);
        return slug.Length == 0 ? post.PostId.ToString(CultureInfo.InvariantCulture)
            : $"{slug}-{post.PostId.ToString(CultureInfo.InvariantCulture)}";
    }

    private static int? ParsePostId(string slug)
    {
        var trimmed = slug?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return null;

        var separator = trimmed.LastIndexOf('-');
        var candidate = separator >= 0 ? trimmed[(separator + 1)..] : trimmed;
        return int.TryParse(candidate, out var id) && id > 0 ? id : null;
    }

    private static string Slugify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var builder = new StringBuilder(value.Length);
        var pendingSeparator = false;
        foreach (var character in value.Trim())
        {
            if (char.IsLetterOrDigit(character))
            {
                if (pendingSeparator && builder.Length > 0) builder.Append('-');
                pendingSeparator = false;
                builder.Append(char.ToLowerInvariant(character));
            }
            else
            {
                pendingSeparator = true;
            }
        }

        return builder.ToString();
    }
}
