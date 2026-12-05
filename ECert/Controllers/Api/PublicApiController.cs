using ECert.Models.ApiModels;
using ECert.Services;
using ECert.Services.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ECert.Controllers.Api;

/// <summary>
/// Anonymous JSON API for the mobile app. It returns the same content as the public MVC pages but
/// only through explicit DTOs; no EF entity is ever serialized.
/// </summary>
[ApiController]
[Route("api/v1/public")]
[AllowAnonymous]
[EnableRateLimiting("public-catalog")]
public class PublicApiController : ControllerBase
{
    private readonly PublicCatalogService _catalog;
    private readonly IOptions<PublicBaseUrlOptions> _publicBaseUrl;

    public PublicApiController(PublicCatalogService catalog, IOptions<PublicBaseUrlOptions> publicBaseUrl)
    {
        _catalog = catalog;
        _publicBaseUrl = publicBaseUrl;
    }

    [HttpGet("home")]
    public async Task<IActionResult> Home(CancellationToken ct) =>
        Ok(ApiResponse<PublicHomeDto>.Ok(await _catalog.GetHomeAsync(ct)));

    [HttpGet("categories")]
    public async Task<IActionResult> Categories(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<PublicCategoryDto>>.Ok(await _catalog.GetCategoriesAsync(ct)));

    [HttpGet("courses")]
    public async Task<IActionResult> Courses(
        [FromQuery] string? search,
        [FromQuery] int? categoryId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default) =>
        Ok(ApiResponse<PublicPagedResult<PublicCourseCardDto>>.Ok(
            await _catalog.GetCoursesAsync(search, categoryId, page, pageSize, ct)));

    [HttpGet("courses/{id:int}")]
    public async Task<IActionResult> Course(int id, CancellationToken ct)
    {
        var course = await _catalog.GetCourseAsync(id, ct);
        return course is null
            ? NotFound(ApiResponse.Fail("الدورة غير موجودة"))
            : Ok(ApiResponse<PublicCourseDetailDto>.Ok(course));
    }

    [HttpGet("posts")]
    public async Task<IActionResult> Posts(
        [FromQuery] string? type,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default) =>
        Ok(ApiResponse<PublicPagedResult<PublicPostCardDto>>.Ok(
            await _catalog.GetPostsAsync(type, search, page, pageSize, ct)));

    [HttpGet("posts/{slug}")]
    public async Task<IActionResult> Post(string slug, CancellationToken ct)
    {
        var post = await _catalog.GetPostAsync(slug, ct);
        return post is null
            ? NotFound(ApiResponse.Fail("المقال غير موجود"))
            : Ok(ApiResponse<PublicPostDetailDto>.Ok(post));
    }

    /// <summary>
    /// Public certificate summary. The signed link produced by the QR/verification flow carries
    /// <c>sig</c>; a request without it is rejected rather than exposing the record by its id.
    /// </summary>
    [HttpGet("certificates/{publicId}")]
    public async Task<IActionResult> Certificate(
        string publicId, [FromQuery] string? sig, CancellationToken ct)
    {
        var baseUrl = StructuredData.ResolveBaseUrl(
            _publicBaseUrl.Value.PublicBaseUrl, Request.Scheme, Request.Host.ToString());

        var result = await _catalog.GetCertificateAsync(publicId, sig, baseUrl, ct);
        return result.Status switch
        {
            PublicCertificateLookupStatus.Ok =>
                Ok(ApiResponse<PublicCertificateDto>.Ok(result.Certificate!, "تم العثور على شهادة.")),
            PublicCertificateLookupStatus.SignatureRequired => BadRequest(ApiResponse.Fail(
                "يتطلب التحقق رابطاً موقّعاً. امسح رمز QR الموجود على الشهادة أو استخدم رابط التحقق الكامل.")),
            _ => NotFound(ApiResponse.Fail("رقم الشهادة غير صحيح أو غير موجود."))
        };
    }
}
