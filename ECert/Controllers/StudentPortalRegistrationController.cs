using ECert.Models.ViewModels;
using ECert.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ECert.Controllers;

/// <summary>
/// Registration for a signed-in student, kept inside the portal PWA. The student never edits their
/// stored identity here: the form shows it read-only and only asks for values the profile is
/// missing, which are saved to the same <c>Student</c> row before the application is submitted.
/// </summary>
[Route("portal/registration")]
[Authorize(AuthenticationSchemes = StudentAuth.Scheme)]
public class StudentPortalRegistrationController : Controller
{
    private readonly StudentPortalRegistrationService _registration;

    public StudentPortalRegistrationController(StudentPortalRegistrationService registration)
    {
        _registration = registration;
    }

    [HttpGet("{courseId:int}")]
    public async Task<IActionResult> Index(int courseId, CancellationToken ct)
    {
        SetNoStoreHeaders();

        var studentId = User.StudentId();
        if (studentId is null) return Challenge(StudentAuth.Scheme);

        var model = await _registration.BuildFormAsync(studentId.Value, courseId, ct: ct);
        return model is null ? NotFound() : View(model);
    }

    [HttpPost("{courseId:int}")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("portal-registration")]
    public async Task<IActionResult> Submit(
        int courseId, PortalRegistrationSubmitModel model, CancellationToken ct)
    {
        SetNoStoreHeaders();

        var studentId = User.StudentId();
        if (studentId is null) return Challenge(StudentAuth.Scheme);

        model.CourseId = courseId;

        var preparation = await _registration.PrepareAsync(studentId.Value, courseId, model, ct);
        if (preparation.NotFound) return NotFound();

        if (preparation.Errors.Count > 0)
        {
            foreach (var error in preparation.Errors)
                ModelState.AddModelError(error.Field, error.Message);

            var invalid = await _registration.BuildFormAsync(studentId.Value, courseId, model, ct);
            return invalid is null ? NotFound() : View(nameof(Index), invalid);
        }

        var isConfirmed = string.Equals(model.Step, "Submit", StringComparison.OrdinalIgnoreCase)
                          && model.Confirmed;
        if (!isConfirmed)
        {
            var review = await _registration.BuildFormAsync(studentId.Value, courseId, model, ct);
            if (review is null) return NotFound();

            review.IsReview = true;
            return View("Review", review);
        }

        try
        {
            var application = await _registration.CommitAsync(preparation, studentId.Value, ct);
            return RedirectToAction(nameof(Success), new { applicationId = application.ApplicationId });
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            var invalid = await _registration.BuildFormAsync(studentId.Value, courseId, model, ct);
            return invalid is null ? NotFound() : View(nameof(Index), invalid);
        }
    }

    [HttpGet("success/{applicationId:int}")]
    public async Task<IActionResult> Success(int applicationId, CancellationToken ct)
    {
        SetNoStoreHeaders();

        var studentId = User.StudentId();
        if (studentId is null) return Challenge(StudentAuth.Scheme);

        var model = await _registration.GetSuccessAsync(studentId.Value, applicationId, ct);
        return model is null ? NotFound() : View(model);
    }

    private void SetNoStoreHeaders()
    {
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        Response.Headers.Pragma = "no-cache";
    }
}
