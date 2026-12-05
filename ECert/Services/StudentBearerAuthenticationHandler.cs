using System.Text.Encodings.Web;
using ECert.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Services;

/// <summary>
/// Authenticates the mobile client's <c>Authorization: Bearer</c> access token. The token only
/// proves which student it was issued to; the handler re-reads the live account on every request so
/// a disabled, merged or password-reset student is rejected even while the token is still inside
/// its 30-minute window.
/// </summary>
public sealed class StudentBearerAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private const string BearerPrefix = "Bearer ";

    private readonly StudentAccessTokenService _tokens;
    private readonly ECertDbContext _db;

    public StudentBearerAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        StudentAccessTokenService tokens,
        ECertDbContext db)
        : base(options, logger, encoder)
    {
        _tokens = tokens;
        _db = db;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var ticket = _tokens.Read(header[BearerPrefix.Length..].Trim());
        if (ticket is null)
            return AuthenticateResult.Fail("Invalid student access token.");

        var student = await _db.Students.AsNoTracking()
            .FirstOrDefaultAsync(s => s.StudentId == ticket.StudentId);

        if (!StudentAuthService.IsEligible(student) ||
            string.IsNullOrWhiteSpace(student!.PasswordHash) ||
            !string.Equals(StudentAuth.PasswordStamp(student), ticket.PasswordStamp, StringComparison.Ordinal))
            return AuthenticateResult.Fail("The student account is no longer eligible.");

        var principal = StudentAuth.BuildPrincipal(student);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // The portal cookie scheme may already have written its JSON 401 for the same request.
        if (Response.HasStarted) return Task.CompletedTask;

        if (!Request.Path.StartsWithSegments("/api"))
            return base.HandleChallengeAsync(properties);

        Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Response.WriteAsJsonAsync(new { success = false, message = "يجب تسجيل الدخول أولاً" });
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        if (Response.HasStarted) return Task.CompletedTask;

        if (!Request.Path.StartsWithSegments("/api"))
            return base.HandleForbiddenAsync(properties);

        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Response.WriteAsJsonAsync(new { success = false, message = "ليس لديك صلاحية الوصول" });
    }
}
