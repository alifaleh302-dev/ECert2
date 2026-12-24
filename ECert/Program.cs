using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using ECert.Data;
using ECert.Filters;
using ECert.Models;
using ECert.Services;
using ECert.Services.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Context;
using Serilog.Formatting.Compact;
using ILogger = Microsoft.Extensions.Logging.ILogger;

var builder = WebApplication.CreateBuilder(args);

// Structured logs go to stdout only: containers aggregate stdout, so a file sink would just
// duplicate data and risk filling the volume. Production emits compact JSON; Development keeps a
// readable line per event. Levels and noisy-category overrides live in appsettings.json.
builder.Host.UseSerilog((context, services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "ECert");

    if (context.HostingEnvironment.IsDevelopment())
    {
        configuration.WriteTo.Console(outputTemplate:
            "[{Timestamp:HH:mm:ss} {Level:u3}] [{CorrelationId}] {Message:lj} {UserId}{NewLine}{Exception}");
    }
    else
    {
        configuration.WriteTo.Console(new RenderedCompactJsonFormatter());
    }
});

builder.Services.AddSingleton<ITempDataProvider, NoEmptyCookieTempDataProvider>();
builder.Services.AddControllersWithViews(options =>
    {
        options.Filters.AddService<SiteLayoutDataFilter>();
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });

var rawMySqlConn = ResolveMySqlConnectionString(builder.Configuration);
var mysqlConn = NormalizeMySqlConnectionString(rawMySqlConn);

builder.Services.AddSingleton<PublicCacheInvalidationInterceptor>();
builder.Services.AddDbContext<ECertDbContext>((sp, options) =>
    options.UseMySql(mysqlConn, ServerVersion.AutoDetect(mysqlConn))
        .AddInterceptors(
            new AuditChainSaveChangesInterceptor(),
            sp.GetRequiredService<PublicCacheInvalidationInterceptor>()));

// Railway rebuilds containers during each deploy. Persisting Data Protection keys in MySQL
// keeps authentication cookies and antiforgery tokens valid across future deployments.
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<ECertDbContext>()
    .SetApplicationName("ECert");

// Railway terminates TLS at the edge; explicitly configure the redirect target to avoid
// startup warnings when the container itself has no HTTPS listener.
builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);

// The HSTS middleware stays enabled outside Development; pin the policy explicitly so the
// emitted header includes subdomains and is eligible for the preload list.
builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
    options.Preload = true;
});

builder.Services.AddMemoryCache();
builder.Services.AddOutputCache(options =>
{
    options.AddPolicy("public-page", policy => policy
        .AddPolicy<AnonymousPublicOutputCachePolicy>()
        .Expire(TimeSpan.FromMinutes(5)));
});
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
    // Cookies are only marked Secure outside Development so the in-process test client can
    // authenticate over plain HTTP without weakening a deployed host.
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.None
        : CookieSecurePolicy.Always;
});
builder.Services.Configure<CookieTempDataProviderOptions>(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.None
        : CookieSecurePolicy.Always;
});

// Fail fast in Production when the signing secret, public base URL, or host allow-list is unsafe.
// Development and Test keep working without secrets. The validators never log the secret value.
builder.Services.AddOptions<HmacSecretOptions>()
    .Configure(options => options.Secret = builder.Configuration["CERT_HMAC_SECRET"])
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<HmacSecretOptions>, HmacSecretOptionsValidator>();
builder.Services.AddOptions<PublicBaseUrlOptions>()
    .Configure(options => options.PublicBaseUrl =
        builder.Configuration["PUBLIC_BASE_URL"] ?? builder.Configuration["CertificateSecurity:PublicBaseUrl"])
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<PublicBaseUrlOptions>, PublicBaseUrlOptionsValidator>();
builder.Services.AddOptions<AllowedHostsOptions>()
    .Configure(options => options.AllowedHosts = builder.Configuration["AllowedHosts"])
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<AllowedHostsOptions>, AllowedHostsOptionsValidator>();

builder.Services.AddHttpClient();
builder.Services.AddScoped<AuditLogService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<NotificationRoutingService>();
builder.Services.AddScoped<AutomaticNotificationChannelCatalog>();
builder.Services.AddScoped<ApplicationMessagingPolicy>();
builder.Services.AddScoped<ApplicationMessagingService>();
builder.Services.AddScoped<ApplicationWhatsAppReviewService>();
builder.Services.AddScoped<SiteLayoutDataFilter>();
builder.Services.AddSingleton<CertificateSecurityService>();
builder.Services.AddSingleton<SocialCardService>();
builder.Services.AddSingleton<CertificateQrService>();
builder.Services.AddSingleton<CertificateBarcodeService>();
builder.Services.AddSingleton<VerifyRequestGuardService>();
builder.Services.AddScoped<CertificateSchemaMigrationService>();
builder.Services.AddScoped<AcademicSchemaMigrationService>();
builder.Services.AddScoped<CourseNameSchemaMigrationService>();
builder.Services.AddScoped<CourseSchemaMigrationService>();
builder.Services.AddScoped<BatchPricingSchemaMigrationService>();
builder.Services.AddScoped<CourseInstructorSchemaMigrationService>();
builder.Services.AddScoped<CoursePartnerSchemaMigrationService>();
builder.Services.AddScoped<RegistrationNameSchemaMigrationService>();
builder.Services.AddScoped<RegistrationInvoiceService>();
builder.Services.AddScoped<InvoiceBalanceService>();
builder.Services.AddScoped<RegistrationFeeService>();
builder.Services.AddScoped<CertificateEligibilityService>();
builder.Services.AddScoped<InvoiceSchemaMigrationService>();
builder.Services.AddScoped<FeeExemptionSchemaMigrationService>();
builder.Services.AddScoped<ExemptionApprovalSchemaMigrationService>();
builder.Services.AddScoped<ExemptionService>();
builder.Services.AddScoped<StaffTaskService>();
builder.Services.AddScoped<CourseFeeSchemaMigrationService>();
builder.Services.AddScoped<CertificateDesignService>();
builder.Services.AddScoped<CertificateRenderService>();
builder.Services.AddScoped<CertificatePdfService>();
builder.Services.AddScoped<CertificateQueryService>();
builder.Services.AddScoped<CertificateExportService>();
builder.Services.AddScoped<LegacyCertificateImportService>();
builder.Services.AddScoped<CertificateDesignSchemaMigrationService>();
builder.Services.AddScoped<CertificatePartnerSlotRepairService>();
builder.Services.AddScoped<CashboxSchemaMigrationService>();
builder.Services.AddScoped<FinancialSchemaMigrationService>();
builder.Services.AddScoped<ExpenseInstallmentSchemaMigrationService>();
builder.Services.AddScoped<FinancialLedgerService>();
builder.Services.AddScoped<FinancialService>();
builder.Services.AddScoped<SystemSettingsService>();
builder.Services.AddScoped<CertificateExportSettingsService>();
builder.Services.AddScoped<CertificateExportSettingsSchemaMigrationService>();
builder.Services.AddScoped<PeriodLockService>();
builder.Services.AddScoped<CashReconciliationService>();
builder.Services.AddScoped<ExpenseService>();
builder.Services.AddScoped<InstallmentService>();
builder.Services.AddScoped<FinanceReportService>();
builder.Services.AddScoped<CourseRevenueService>();
builder.Services.AddScoped<CoursesManageQueryService>();
builder.Services.AddScoped<CourseImportService>();
builder.Services.AddScoped<CourseExportService>();
builder.Services.AddScoped<CourseCommandService>();
builder.Services.AddScoped<CurrencyProvider>();
builder.Services.AddScoped<ReceiptVerificationService>();
builder.Services.AddScoped<UserCourseSchemaMigrationService>();
builder.Services.AddScoped<UserCategorySchemaMigrationService>();
builder.Services.AddScoped<InvoiceNumberIndexSchemaMigrationService>();
builder.Services.AddScoped<PerformanceIndexSchemaMigrationService>();
builder.Services.AddScoped<SecuritySchemaMigrationService>();
builder.Services.AddScoped<SecuritySettingsService>();
builder.Services.AddSingleton<LoginThrottleService>();
builder.Services.AddScoped<SecurityAlertService>();
builder.Services.AddSingleton<BackupCryptoService>();
builder.Services.AddScoped<DatabaseBackupService>();
builder.Services.AddScoped<AuditIntegrityService>();
builder.Services.AddScoped<TelegramLinkService>();
builder.Services.AddSingleton<LoginOtpService>();
builder.Services.AddHttpClient<TelegramBotService>();
builder.Services.AddHostedService<EncryptedBackupService>();
builder.Services.AddScoped<WhatsAppSettingsService>();
builder.Services.AddScoped<WhatsAppSettingsSchemaMigrationService>();
builder.Services.AddScoped<OtpPolicySchemaMigrationService>();
builder.Services.AddScoped<OtpPolicyService>();
builder.Services.AddHttpClient<IWahaService, WahaService>(client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<IWhatsAppQueue, WhatsAppQueue>();
builder.Services.AddHostedService<WhatsAppBackgroundService>();
builder.Services.AddScoped<TurnstileService>();
builder.Services.AddScoped<StudentDirectoryService>();
builder.Services.AddScoped<NumberSequenceService>();
builder.Services.AddScoped<StudentEnrollmentStatusService>();
builder.Services.AddScoped<StudentMergeService>();
builder.Services.AddScoped<BatchCapacityService>();
builder.Services.AddScoped<PublicCatalogService>();
builder.Services.AddScoped<BatchReportService>();
builder.Services.AddScoped<ApplicationsQueryService>();
builder.Services.AddScoped<ApplicationsImportService>();
builder.Services.AddScoped<ApplicationsExportService>();
builder.Services.AddScoped<ApplicationsBulkDecisionService>();
builder.Services.AddScoped<EnrollmentWorkflowService>();
builder.Services.AddScoped<EnrollmentSchemaMigrationService>();
builder.Services.AddScoped<GuestApplicationSchemaMigrationService>();
builder.Services.AddScoped<NumberSequenceSchemaMigrationService>();
builder.Services.AddHostedService<SeatHoldSweeperService>();
builder.Services.AddHostedService<RefundExpirySweeperService>();
builder.Services.AddHostedService<TrashCleanupService>();

// Student portal: one-time-code sign-in, its own cookie, and a mobile-ready JSON surface.
builder.Services.AddScoped<StudentPortalSchemaMigrationService>();
builder.Services.AddScoped<StudentPortalService>();
builder.Services.AddScoped<IContentQueryService, ContentQueryService>();
builder.Services.AddScoped<ContentWorkflowService>();
builder.Services.AddScoped<ContentTaxonomyService>();
builder.Services.AddScoped<INotificationInboxService, NotificationInboxService>();
builder.Services.Configure<FirebasePushOptions>(
    builder.Configuration.GetSection(FirebasePushOptions.SectionName));
builder.Services.AddScoped<IPushNotificationSender, FirebasePushNotificationSender>();
builder.Services.AddScoped<ContentNotificationSchemaMigrationService>();
builder.Services.AddScoped<StudentPortalRegistrationService>();
builder.Services.AddScoped<StudentOtpService>();
builder.Services.AddScoped<GuestApplicationOtpService>();
builder.Services.AddScoped<PortalSignupService>();
builder.Services.AddScoped<GuestApplicationAccessTokenService>();
builder.Services.AddScoped<GuestApplicationService>();
builder.Services.AddScoped<ApplicationIdentityService>();
builder.Services.AddScoped<StudentAuthService>();
builder.Services.AddScoped<StudentAccountService>();
builder.Services.AddScoped<StudentAccountInvitationService>();
builder.Services.AddScoped<StudentAccessTokenService>();
builder.Services.AddScoped<StudentLoginService>();
builder.Services.AddScoped<StudentSecurityNotificationService>();
builder.Services.AddScoped<StudentProfileService>();
builder.Services.AddScoped<StudentContactChangeService>();
builder.Services.AddScoped<StudentPasswordChangeService>();
builder.Services.AddScoped<IStudentMessageSender, StudentMessageSender>();
builder.Services.AddHttpClient("resend", client => client.Timeout = TimeSpan.FromSeconds(20));
// The liveness probe keeps its original "database" check. The readiness probe uses the EF
// DbContext check so it verifies the context can actually reach MySQL, not just open a socket.
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database")
    .AddDbContextCheck<ECertDbContext>("mysql", tags: new[] { "ready" });

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Auth/Login";
        options.LogoutPath = "/Auth/Logout";
        options.AccessDeniedPath = "/Home/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.None
            : CookieSecurePolicy.Always;
        options.Events = new CookieAuthenticationEvents
        {
            // Enforce the idle timeout configured in /SecuritySettings. The last-activity stamp
            // travels inside the encrypted ticket, so it cannot be forged from the client.
            OnValidatePrincipal = context =>
            {
                var props = context.Properties;
                var now = DateTimeOffset.UtcNow;
                var timeout = TimeSpan.FromMinutes(SecurityPolicySnapshot.IdleTimeoutMinutes);
                var raw = props.Items.TryGetValue("lastActivity", out var value) ? value : null;

                if (DateTimeOffset.TryParse(raw, out var last) && now - last > timeout)
                {
                    context.RejectPrincipal();
                    return context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
                // Refresh the stamp at most once a minute so the cookie is not rewritten on every hit.
                if (!DateTimeOffset.TryParse(raw, out var previous) || now - previous > TimeSpan.FromMinutes(1))
                {
                    props.Items["lastActivity"] = now.ToString("O");
                    context.ShouldRenew = true;
                }

                return Task.CompletedTask;
            },
            OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.StatusCode = 401;
                    context.Response.ContentType = "application/json";
                    return context.Response.WriteAsync(
                        JsonSerializer.Serialize(new { success = false, message = "يجب تسجيل الدخول أولاً" }));
                }
                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            },
            OnRedirectToAccessDenied = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.StatusCode = 403;
                    context.Response.ContentType = "application/json";
                    return context.Response.WriteAsync(
                        JsonSerializer.Serialize(new { success = false, message = "ليس لديك صلاحية الوصول" }));
                }
                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthentication().AddCookie(StudentAuth.Scheme, options =>
{
    options.Cookie.Name = StudentAuth.CookieName;
    options.LoginPath = StudentAuth.LoginPath;
    options.LogoutPath = "/portal/logout";
    options.AccessDeniedPath = StudentAuth.LoginPath;
    options.ExpireTimeSpan = TimeSpan.FromDays(30);
    options.SlidingExpiration = true;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.None
        : CookieSecurePolicy.Always;
    options.Events = new CookieAuthenticationEvents
    {
        // A portal cookie is valid only while the account still has a password and the password
        // stamp in the ticket matches the database. This rejects pre-password cookies and every
        // session issued before a password reset.
        OnValidatePrincipal = async context =>
        {
            var studentId = context.Principal?.StudentId();
            var stamp = context.Principal?.FindFirstValue(StudentAuth.PasswordStampClaim);
            if (studentId is null || string.IsNullOrEmpty(stamp))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(StudentAuth.Scheme);
                return;
            }

            var db = context.HttpContext.RequestServices.GetRequiredService<ECertDbContext>();
            var student = await db.Students.AsNoTracking()
                .Where(s => s.StudentId == studentId.Value)
                .Select(s => new { s.PasswordHash, s.PasswordUpdatedAt, s.Status, s.MergedIntoStudentId })
                .FirstOrDefaultAsync();

            if (student is null ||
                string.IsNullOrWhiteSpace(student.PasswordHash) ||
                student.MergedIntoStudentId is not null ||
                !string.Equals(student.Status, StudentStatuses.Active, StringComparison.Ordinal) ||
                !string.Equals(stamp, StudentAuth.PasswordStamp(student.PasswordUpdatedAt), StringComparison.Ordinal))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(StudentAuth.Scheme);
            }
        },
        OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return context.Response.WriteAsJsonAsync(new { success = false, message = "يجب تسجيل الدخول أولاً" });
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        },
        OnRedirectToAccessDenied = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return context.Response.WriteAsJsonAsync(new { success = false, message = "ليس لديك صلاحية الوصول" });
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        }
    };
})
.AddScheme<AuthenticationSchemeOptions, StudentBearerAuthenticationHandler>(StudentAuth.BearerScheme, _ => { });

builder.Services.AddAuthorization();

// Protect anonymous, database-backed endpoints from automated abuse. The partition key is
// the client address resolved by ClientAddressResolver; this is intentionally
// endpoint-specific so normal browsing is not throttled by registration traffic.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("public-registration", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 3,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("public-verification", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("student-otp", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("admin-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("student-email-change", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("portal-registration", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("portal-signup", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("portal-push-devices", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("exemption-request", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("application-messaging", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            $"{ClientAddressResolver.Resolve(context)}|{context.Request.RouteValues["id"]}", _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("public-catalog", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 240,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("guest-application-submit", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("guest-application-otp", context =>
        RateLimitPartition.GetFixedWindowLimiter(ClientAddressResolver.Resolve(context), _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = 8,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[] { "image/svg+xml", "application/json" });
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // The hosting platform terminates TLS at its edge proxy and forwards to the container, so
    // the proxy addresses are not known in advance and cannot be pinned here. Limit the chain
    // to a single hop instead: only the last entry is then trusted, so a caller cannot prepend
    // forged addresses to spoof their origin. ClientAddressResolver reads the rightmost entry
    // for the same reason.
    options.ForwardLimit = 1;
    // Empty trusted-proxy lists are the safe default: forwarded headers are ignored unless a
    // deployment explicitly opts in through configuration. Configure the platform's proxy
    // addresses/networks with ForwardedHeaders:KnownProxies / ForwardedHeaders:KnownNetworks.
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();

    foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
    {
        if (IPAddress.TryParse(proxy?.Trim(), out var address))
            options.KnownProxies.Add(address);
    }

    foreach (var network in builder.Configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
    {
        if (System.Net.IPNetwork.TryParse(network?.Trim(), out var parsed))
            options.KnownIPNetworks.Add(parsed);
    }
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<ECertDbContext>();
        var bootstrapLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseBootstrap");
        // A database whose history was baselined before a migration existed keeps that migration
        // pending even though the idempotent schema services already created its objects. Shape
        // those objects first, then record the migration, so MigrateAsync does not add them twice.
        if (await TableExistsAsync(db, "__EFMigrationsHistory"))
        {
            await scope.ServiceProvider.GetRequiredService<GuestApplicationSchemaMigrationService>().EnsureAsync();
            await RecordPreShapedMigrationsAsync(db, db.GetService<IHistoryRepository>(), bootstrapLogger);
        }

        await EnsureSchemaAsync(db, bootstrapLogger);
        await db.Database.ExecuteSqlRawAsync(@"
            CREATE TABLE IF NOT EXISTS `DataProtectionKeys` (
                `Id` INT NOT NULL AUTO_INCREMENT,
                `FriendlyName` VARCHAR(512) NOT NULL,
                `Xml` LONGTEXT NOT NULL,
                PRIMARY KEY (`Id`)
            ) CHARACTER SET utf8mb4;");
        // Run this before every migration that queries Courses, because the EF model already includes CertificateDesignId.
        var certificateDesignMigration = scope.ServiceProvider.GetRequiredService<CertificateDesignSchemaMigrationService>();
        await certificateDesignMigration.EnsureAsync();
        // Repairs designs saved before partner slots were numbered per element type; the design
        // tables must exist first, so it runs immediately after the migration that creates them.
        var certificatePartnerSlotRepair = scope.ServiceProvider.GetRequiredService<CertificatePartnerSlotRepairService>();
        await certificatePartnerSlotRepair.EnsureAsync();
        // The certificate columns must exist before any migration that loads the Certificate entity
        // (CourseNameSchemaMigrationService selects every mapped column).
        var certificateMigration = scope.ServiceProvider.GetRequiredService<CertificateSchemaMigrationService>();
        await certificateMigration.EnsureAsync();
        // The Courses columns must exist before any migration that loads the Course entity
        // (CourseNameSchemaMigrationService selects every mapped column), and the EF model now
        // maps PartnerName/PartnerLogoUrl too.
        var courseSchemaMigration = scope.ServiceProvider.GetRequiredService<CourseSchemaMigrationService>();
        await courseSchemaMigration.EnsureAsync();
        var courseNameMigration = scope.ServiceProvider.GetRequiredService<CourseNameSchemaMigrationService>();
        await courseNameMigration.EnsureAsync();
        var courseInstructorMigration = scope.ServiceProvider.GetRequiredService<CourseInstructorSchemaMigrationService>();
        await courseInstructorMigration.EnsureAsync();
        var coursePartnerMigration = scope.ServiceProvider.GetRequiredService<CoursePartnerSchemaMigrationService>();
        await coursePartnerMigration.EnsureAsync();
        var registrationNameMigration = scope.ServiceProvider.GetRequiredService<RegistrationNameSchemaMigrationService>();
        await registrationNameMigration.EnsureAsync();
        var invoiceMigration = scope.ServiceProvider.GetRequiredService<InvoiceSchemaMigrationService>();
        await invoiceMigration.EnsureAsync();
        var feeExemptionMigration = scope.ServiceProvider.GetRequiredService<FeeExemptionSchemaMigrationService>();
        await feeExemptionMigration.EnsureAsync();
        // Fee tables and the invoice-line backfill. Must run after the invoice/exemption columns
        // exist (the backfill reads OriginalAmount) and before any query includes the new lines.
        var courseFeeMigration = scope.ServiceProvider.GetRequiredService<CourseFeeSchemaMigrationService>();
        await courseFeeMigration.EnsureAsync();
        var academicMigration = scope.ServiceProvider.GetRequiredService<AcademicSchemaMigrationService>();
        await academicMigration.EnsureAsync();
        var cashboxMigration = scope.ServiceProvider.GetRequiredService<CashboxSchemaMigrationService>();
        await cashboxMigration.EnsureAsync();
        // Creates the custody, refund and financial-audit tables plus Payments.PublicId. Must run
        // before any migration or the seeder that loads those entities (EF selects every column).
        var financialMigration = scope.ServiceProvider.GetRequiredService<FinancialSchemaMigrationService>();
        await financialMigration.EnsureAsync();
        // Expense and installment tables: created here so the seeder and every later query can load
        // those entities (EF selects every mapped column).
        var expenseInstallmentMigration = scope.ServiceProvider.GetRequiredService<ExpenseInstallmentSchemaMigrationService>();
        await expenseInstallmentMigration.EnsureAsync();
        // Must exist before DbSeeder loads Users with their course assignments.
        var userCourseMigration = scope.ServiceProvider.GetRequiredService<UserCourseSchemaMigrationService>();
        await userCourseMigration.EnsureAsync();
        var userCategoryMigration = scope.ServiceProvider.GetRequiredService<UserCategorySchemaMigrationService>();
        await userCategoryMigration.EnsureAsync();
        // Security tables/columns (SecuritySettings, User Telegram fields, audit hash-chain columns
        // and the immutability triggers). Must run before DbSeeder loads Users, which selects the
        // new Telegram columns.
        var securityMigration = scope.ServiceProvider.GetRequiredService<SecuritySchemaMigrationService>();
        await securityMigration.EnsureAsync();
        // Certificate-export settings: created here so the export service and its settings page can
        // load the entity (EF selects every mapped column) and the singleton row is seeded.
        var certificateExportSettingsMigration = scope.ServiceProvider.GetRequiredService<CertificateExportSettingsSchemaMigrationService>();
        await certificateExportSettingsMigration.EnsureAsync();
        // WhatsApp settings row: the notification channel reads it on every send, and the page
        // loads the entity, so the table must exist before the host starts serving.
        var whatsAppSettingsMigration = scope.ServiceProvider.GetRequiredService<WhatsAppSettingsSchemaMigrationService>();
        await whatsAppSettingsMigration.EnsureAsync();
        // OTP policy: the portal sign-in path and its settings page both load this row, and the
        // service caches it at startup so the first request already sees the operator's limits.
        var otpPolicyMigration = scope.ServiceProvider.GetRequiredService<OtpPolicySchemaMigrationService>();
        await otpPolicyMigration.EnsureAsync();
        await scope.ServiceProvider.GetRequiredService<OtpPolicyService>().GetAsync();
        // Students, batches, applications and enrollment columns. Runs after the course and
        // registration migrations because it reads their tables to backfill. The guest identity
        // columns must exist first: that service loads Application rows, which now select them.
        var guestApplicationMigration = scope.ServiceProvider.GetRequiredService<GuestApplicationSchemaMigrationService>();
        await guestApplicationMigration.EnsureAsync();
        var enrollmentSchemaMigration = scope.ServiceProvider.GetRequiredService<EnrollmentSchemaMigrationService>();
        await enrollmentSchemaMigration.EnsureAsync();
        // The batch cap columns and the exemption/staff-task tables must exist before the seeder
        // loads a full CourseBatch entity (EF selects every mapped column). The EF migration is
        // idempotent, so a legacy database that already has the objects is not touched twice.
        var exemptionSchemaMigration = scope.ServiceProvider.GetRequiredService<ExemptionApprovalSchemaMigrationService>();
        await exemptionSchemaMigration.EnsureAsync();
        // A legacy database may have created Applications inside the enrollment migration.
        await guestApplicationMigration.EnsureAsync();
        // Batches now exist, so move pricing, optional fees and instructors onto them and attach
        // the batch foreign keys the early table creation could not add yet.
        var batchPricingMigration = scope.ServiceProvider.GetRequiredService<BatchPricingSchemaMigrationService>();
        await batchPricingMigration.EnsureAsync();
        await courseInstructorMigration.EnsureAsync();
        await courseFeeMigration.EnsureAsync();
        // Shared number counters plus the unique index on Registrations.RequestNumber. Runs after
        // the enrollment migration because the index targets the table it finalises.
        var numberSequenceMigration = scope.ServiceProvider.GetRequiredService<NumberSequenceSchemaMigrationService>();
        await numberSequenceMigration.EnsureAsync();
        // The portal's one-time-code table; created after Students exists because it references it.
        var studentPortalMigration = scope.ServiceProvider.GetRequiredService<StudentPortalSchemaMigrationService>();
        await studentPortalMigration.EnsureAsync();
        DbSeeder.Seed(db, bootstrapLogger, scope.ServiceProvider.GetRequiredService<NumberSequenceService>());
        DbSeeder.SeedHomepageCms(db);
        // Structured content and notification tables, then the one-time mirror of legacy Posts.
        // Runs after seeding so the seeded posts are mirrored too; LegacyPostId keeps it idempotent.
        var contentNotificationMigration = scope.ServiceProvider.GetRequiredService<ContentNotificationSchemaMigrationService>();
        await contentNotificationMigration.EnsureAsync();
        // Unique invoice numbers are a data guarantee, applied after the tables are seeded.
        var invoiceNumberIndexMigration = scope.ServiceProvider.GetRequiredService<InvoiceNumberIndexSchemaMigrationService>();
        await invoiceNumberIndexMigration.EnsureAsync();
        var performanceIndexMigration = scope.ServiceProvider.GetRequiredService<PerformanceIndexSchemaMigrationService>();
        await performanceIndexMigration.EnsureAsync();
        // Existing databases predate EF migrations. After the idempotent upgrades above have
        // brought them to the current schema, record the baseline so later migrations can apply.
        await BaselineMigrationsAsync(db, bootstrapLogger);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("Database initialization failed.");
        Console.Error.WriteLine(ex.ToString());
        throw;
    }
}

app.UseForwardedHeaders();

const string CorrelationIdHeader = "X-Correlation-ID";
var correlationIdPattern = new Regex("^[A-Za-z0-9._-]{1,64}$", RegexOptions.Compiled);

// Correlation ids must be assigned before request logging so every line for the request carries
// the same id. A client-supplied value is accepted only when it is short and URL-safe; anything
// else is replaced so a caller cannot forge log entries or inject control characters.
app.Use(async (context, next) =>
{
    var correlationId = ResolveCorrelationId(context);
    context.TraceIdentifier = correlationId;
    context.Response.Headers[CorrelationIdHeader] = correlationId;

    using (LogContext.PushProperty("CorrelationId", correlationId))
    {
        await next();
    }
});

// Request logging records method, path, status and elapsed only. Query strings, bodies, cookies,
// Authorization headers, phone numbers and emails are never read, so they cannot leak. The
// enrichment adds the correlation id and, when the request ended authenticated, the user id.
app.UseWhen(
    context => !ShouldSkipRequestLogging(context.Request.Path),
    branch => branch.UseSerilogRequestLogging(options =>
    {
        options.MessageTemplate =
            "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("CorrelationId", httpContext.TraceIdentifier);
            if (httpContext.User?.Identity?.IsAuthenticated == true)
            {
                var userId = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!string.IsNullOrEmpty(userId))
                    diagnosticContext.Set("UserId", userId);
            }
        };
    }));

// Security headers apply in every environment so the development host mirrors production and the
// integration suite can assert them. CSP keeps the CDN/Cloudflare allowances the UI needs and adds
// the Google Fonts origins used by site.css. The deprecated X-XSS-Protection auditor is disabled.
app.Use(async (context, next) =>
{
    // A fresh nonce per response lets Razor views mark their inline scripts while keeping
    // 'unsafe-inline' out of script-src. The value is read by views from HttpContext.Items.
    // URL-safe Base64 keeps the nonce free of characters that Razor would HTML-encode.
    var cspNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
        .Replace('+', '-')
        .Replace('/', '_');
    context.Items["CspNonce"] = cspNonce;

    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Content-Security-Policy"] =
        "default-src 'self'; img-src 'self' data: blob: https:; " +
        // style-src keeps 'unsafe-inline' because the UI sets inline style attributes and <style>
        // blocks, and style attributes cannot carry a nonce. Moving styles to classes is a follow-up.
        "style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net https://fonts.googleapis.com; " +
        $"script-src 'self' 'nonce-{cspNonce}' https://cdn.jsdelivr.net https://challenges.cloudflare.com; " +
        "font-src 'self' https://cdn.jsdelivr.net https://fonts.gstatic.com; " +
        "connect-src 'self' https:; frame-src https://challenges.cloudflare.com; " +
        "frame-ancestors 'none'; base-uri 'self'; form-action 'self';";
    headers["X-XSS-Protection"] = "0";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    // Expense capture needs the camera; microphone and geolocation stay off everywhere.
    headers["Permissions-Policy"] = "camera=(self), microphone=(), geolocation=()";
    headers["Cross-Origin-Opener-Policy"] = "same-origin";
    headers["Cross-Origin-Resource-Policy"] = "same-site";
    headers["X-Permitted-Cross-Domain-Policies"] = "none";

    if (!app.Environment.IsDevelopment())
    {
        headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains; preload";
    }

    await next();
});

// API exceptions must never fall through to the HTML error or developer page. This middleware runs
// before the environment-specific exception handler so /api failures become RFC 7807 problem+json.
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api"))
    {
        await next();
        return;
    }

    try
    {
        await next();
    }
    catch (Exception ex)
    {
        if (context.Response.HasStarted)
            throw;

        var logger = context.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("ApiExceptionHandler");
        logger.LogError(ex, "Unhandled exception for API request {Path}.", context.Request.Path);

        await WriteApiProblemAsync(context, StatusCodes.Status500InternalServerError,
            "Internal Server Error", "An unexpected error occurred while processing the request.");
    }
});

// Unknown /api routes and other empty-bodied failures return problem+json instead of an empty body.
// Responses that already carry a JSON body (the 401/403 contract) are left untouched.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments("/api"),
    branch => branch.UseStatusCodePages(async statusContext =>
    {
        var http = statusContext.HttpContext;
        if (http.Response.HasStarted || http.Response.ContentType is not null)
            return;

        var status = http.Response.StatusCode;
        var title = status switch
        {
            StatusCodes.Status404NotFound => "Not Found",
            StatusCodes.Status405MethodNotAllowed => "Method Not Allowed",
            _ => "Request Failed"
        };

        await WriteApiProblemAsync(http, status, title,
            "The requested API resource could not be processed.");
    }));

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();

    // The platform health probe calls /health over plain HTTP inside the container, so that
    // path must not be redirected to HTTPS.
    app.UseWhen(
        context => !context.Request.Path.StartsWithSegments("/health"),
        branch => branch.UseHttpsRedirection());
}

app.UseResponseCompression();

var staticContentTypes = new FileExtensionContentTypeProvider();
staticContentTypes.Mappings[".webmanifest"] = "application/manifest+json";

app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = staticContentTypes,
    OnPrepareResponse = ctx =>
    {
        var path = ctx.File.PhysicalPath ?? string.Empty;
        if (path.EndsWith("sw.js", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers[HeaderNames.CacheControl] = "no-cache, no-store, must-revalidate";
            ctx.Context.Response.Headers["Service-Worker-Allowed"] = "/";
        }
        else if (path.EndsWith(".webmanifest", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith("assetlinks.json", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
        }
        else if (path.EndsWith(".js") || path.EndsWith(".css") || path.EndsWith(".woff2"))
            ctx.Context.Response.Headers[HeaderNames.CacheControl] = "public,max-age=604800";
        else if (path.EndsWith(".jpg") || path.EndsWith(".png") || path.EndsWith(".webp") || path.EndsWith(".svg") || path.EndsWith(".ico"))
            ctx.Context.Response.Headers[HeaderNames.CacheControl] = "public,max-age=2592000";
    }
});

// The old registrations workspace was folded into applications. Keep old bookmarks working.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/Registrations", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.Redirect("/Applications" + context.Request.QueryString, permanent: true);
        return;
    }

    await next();
});

app.UseRouting();

// Public pages that opt into output caching contain no nonced inline scripts. Drop the per-request
// nonce from their CSP header so a cached header never reuses one nonce across visitors.
app.Use(async (context, next) =>
{
    if (context.GetEndpoint()?.Metadata.GetMetadata<OutputCacheAttribute>() is not null &&
        !AnonymousPublicOutputCachePolicy.HasIdentity(context.Request))
    {
        var csp = context.Response.Headers.ContentSecurityPolicy.ToString();
        if (!string.IsNullOrEmpty(csp))
            context.Response.Headers.ContentSecurityPolicy =
                Regex.Replace(csp, " 'nonce-[^']+'", "");
    }

    await next();
});

// Must run after UseRouting: the [EnableRateLimiting] policies are endpoint metadata, and
// endpoint-scoped policies are only applied once routing has selected an endpoint.
app.UseRateLimiter();

app.UseAuthentication();

// CSRF defense-in-depth for cookie-authenticated JSON writes. Mobile clients that authenticate
// with a Bearer token, the login/token surface, and endpoints that already validate the antiforgery
// header are exempt; everything else must prove same-origin via Origin or Referer. Runs after
// UseRouting so the action's antiforgery attribute is visible as metadata.
app.Use(async (context, next) =>
{
    var request = context.Request;
    var isWrite = HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method) ||
                  HttpMethods.IsPatch(request.Method) || HttpMethods.IsDelete(request.Method);

    if (isWrite &&
        request.Path.StartsWithSegments("/api") &&
        !request.Path.StartsWithSegments("/api/auth") &&
        !request.Path.StartsWithSegments("/api/portal/auth") &&
        !request.Headers.ContainsKey("Authorization") &&
        context.GetEndpoint()?.Metadata.GetMetadata<ValidateAntiforgeryHeaderAttribute>() is null)
    {
        // UseAuthentication only runs the default (staff) scheme; authenticate the portal cookie
        // explicitly so an unmatched /api/portal path is still recognized as a cookie session.
        var staff = await context.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        var student = await context.AuthenticateAsync(StudentAuth.Scheme);
        var cookieSession = staff.Succeeded ||
                            (student.Succeeded && student.Principal?.StudentId() is not null);
        if (cookieSession)
        {
            var source = request.Headers.Origin.FirstOrDefault() ?? request.Headers.Referer.FirstOrDefault();
            if (!IsSameOrigin(request, source))
            {
                await WriteApiProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden",
                    "A same-origin Origin or Referer header is required for this request.");
                return;
            }
        }
    }

    await next();
});

// Accounts seeded with a bootstrap password must replace it before using the application.
app.Use(async (context, next) =>
{
    var user = context.User;
    if (user?.Identity?.IsAuthenticated == true &&
        user.HasClaim("MustChangePassword", "true") &&
        !IsPasswordChangeExempt(context.Request.Path))
    {
        context.Response.Redirect("/Auth/ChangePassword");
        return;
    }

    await next();
});

app.UseAuthorization();

// Cached responses are produced only for anonymous public pages (see the policy). Running this
// after authorization keeps rate limiting and the auth middleware in front of every request.
app.UseOutputCache();

// API documentation is Development-only: exposing the full surface in Production would leak
// internal routes and is unnecessary for the deployed app.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi("/openapi/v1.json");
    app.MapScalarApiReference("/scalar");
}

// The admin PWA starts at /Admin. Keep that URL stable and send anonymous visitors
// through the normal login flow instead of exposing a 404.
app.MapGet("/Admin", (HttpContext context) =>
    Results.Redirect(context.User.Identity?.IsAuthenticated == true
        ? "/Dashboard"
        : "/Auth/Login"));

// Serve the Digital Asset Links template even if the static-file middleware skips dot-directories.
app.MapGet("/.well-known/assetlinks.json", async (HttpContext context) =>
{
    var path = Path.Combine(app.Environment.WebRootPath ?? "wwwroot", ".well-known", "assetlinks.json");
    if (!File.Exists(path))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.ContentType = "application/json";
    context.Response.Headers[HeaderNames.CacheControl] = "no-cache";
    await context.Response.SendFileAsync(path);
});

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

// Liveness keeps its original check set and response shape; readiness is a separate probe so an
// orchestrator can stop routing traffic without restarting a healthy process.
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = registration => !registration.Tags.Contains("ready"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString() })
        });
    }
});

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString() }),
            traceId = context.TraceIdentifier
        });
    }
});

app.Run();

static bool IsPasswordChangeExempt(PathString path) =>
    path.StartsWithSegments("/Auth/ChangePassword")
    || path.StartsWithSegments("/Auth/Logout")
    || path.StartsWithSegments("/api/auth")
    || path.StartsWithSegments("/health")
    || path.StartsWithSegments("/css")
    || path.StartsWithSegments("/js")
    || path.StartsWithSegments("/lib")
    || path.StartsWithSegments("/images")
    || path.StartsWithSegments("/favicon");

// Prefers a client correlation id, then the ambient trace id, then a fresh GUID. Only the first
// matching header is used; an invalid value never propagates to logs or the response header.
string ResolveCorrelationId(HttpContext context)
{
    foreach (var name in new[] { CorrelationIdHeader, "X-Request-ID" })
    {
        if (context.Request.Headers.TryGetValue(name, out var values))
        {
            var candidate = values.ToString();
            if (correlationIdPattern.IsMatch(candidate))
                return candidate;
        }
    }

    return Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
}

static bool ShouldSkipRequestLogging(PathString path) =>
    path.StartsWithSegments("/health")
    || path.StartsWithSegments("/favicon")
    || Path.HasExtension(path.Value ?? string.Empty);

// Writes an RFC 7807 problem+json body. Used by the API exception and status-code middleware so
// /api failures never leak the HTML error page.
static Task WriteApiProblemAsync(HttpContext context, int status, string title, string detail)
{
    context.Response.StatusCode = status;
    context.Response.ContentType = "application/problem+json; charset=utf-8";
    context.Response.ContentLength = null;

    var payload = JsonSerializer.Serialize(new
    {
        type = $"https://httpstatuses.io/{status}",
        title,
        status,
        detail,
        instance = context.Request.Path.Value,
        traceId = context.TraceIdentifier
    });

    return context.Response.WriteAsync(payload);
}

// True when the Origin/Referer value names the same scheme, host and port as the current request.
static bool IsSameOrigin(HttpRequest request, string? source)
{
    if (string.IsNullOrWhiteSpace(source) || !Uri.TryCreate(source, UriKind.Absolute, out var uri))
        return false;

    var expectedPort = request.Host.Port ?? (request.IsHttps ? 443 : 80);
    return string.Equals(uri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
        && uri.Port == expectedPort;
}

// A fresh database is created by the EF Core baseline migration. Databases created before
// migrations existed are left to the idempotent *SchemaMigrationService upgrades below, then
// baselined at the end of startup.
static async Task EnsureSchemaAsync(ECertDbContext db, ILogger logger)
{
    const int maxAttempts = 5;

    for (var attempt = 1; ; attempt++)
    {
        try
        {
            if (await TableExistsAsync(db, "__EFMigrationsHistory") ||
                !await TableExistsAsync(db, "Users"))
            {
                await db.Database.MigrateAsync();
            }

            return;
        }
        catch (Exception ex) when (attempt < maxAttempts)
        {
            logger.LogWarning(ex, "Schema migration attempt {Attempt}/{MaxAttempts} failed; retrying.", attempt, maxAttempts);
            await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
        }
    }
}

// Legacy databases have no migration history. They are already at the current schema after the
// idempotent upgrades above, so insert the baseline row instead of replaying InitialCreate.
static async Task BaselineMigrationsAsync(ECertDbContext db, ILogger logger)
{
    if (await TableExistsAsync(db, "__EFMigrationsHistory"))
        return;

    if (!await TableExistsAsync(db, "Users"))
        return;

    var initialMigration = db.Database.GetMigrations().FirstOrDefault();
    if (initialMigration is null)
        return;

    var history = db.GetService<IHistoryRepository>();
    await db.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());
    var insert = history.GetInsertScript(new HistoryRow(initialMigration, ProductInfo.GetVersion()));
    await db.Database.ExecuteSqlRawAsync(
        insert.Replace("INSERT INTO", "INSERT IGNORE INTO", StringComparison.Ordinal));

    // The idempotent schema services already created these migrations' shape on legacy databases.
    // Record them so MigrateAsync does not try to add the columns a second time.
    await RecordPreShapedMigrationsAsync(db, history, logger);

    logger.LogInformation("Baselined EF Core migrations at {Migration}.", initialMigration);
    await db.Database.MigrateAsync();
}

/// <summary>
/// Records migrations whose objects the idempotent schema services already created. Without the
/// history row MigrateAsync re-runs the migration and fails with "Duplicate column name".
/// </summary>
static async Task RecordPreShapedMigrationsAsync(ECertDbContext db, IHistoryRepository history, ILogger logger)
{
    var preShaped = new (string Suffix, bool Shaped)[]
    {
        ("_GuestApplicationIdentity", await TableExistsAsync(db, "ApplicationPhoneVerifications")),
        ("_AddApplicationSoftDelete",
            await ColumnExistsAsync(db, "Applications", "DeletedAt") &&
            await ColumnExistsAsync(db, "Applications", "DeletedBy") &&
            await ColumnExistsAsync(db, "Applications", "DeleteReason")),
        ("_AddOtpPolicy", await TableExistsAsync(db, "OtpPolicy"))
    };

    foreach (var (suffix, shaped) in preShaped)
    {
        if (!shaped) continue;
        var migration = db.Database.GetMigrations()
            .FirstOrDefault(m => m.EndsWith(suffix, StringComparison.Ordinal));
        if (migration is null) continue;
        var insert = history.GetInsertScript(new HistoryRow(migration, ProductInfo.GetVersion()));
        await db.Database.ExecuteSqlRawAsync(
            insert.Replace("INSERT INTO", "INSERT IGNORE INTO", StringComparison.Ordinal));
        logger.LogInformation("Ensured pre-shaped migration {Migration} is recorded.", migration);
    }
}

static async Task<bool> TableExistsAsync(ECertDbContext db, string tableName)
{
    var connection = db.Database.GetDbConnection();
    var shouldClose = connection.State != System.Data.ConnectionState.Open;
    try
    {
        if (shouldClose) await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM INFORMATION_SCHEMA.TABLES
            WHERE TABLE_SCHEMA = DATABASE()
              AND TABLE_NAME = @tableName;
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@tableName";
        parameter.Value = tableName;
        command.Parameters.Add(parameter);

        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }
    finally
    {
        if (shouldClose && connection.State == System.Data.ConnectionState.Open)
            await connection.CloseAsync();
    }
}

static async Task<bool> ColumnExistsAsync(ECertDbContext db, string tableName, string columnName)
{
    var connection = db.Database.GetDbConnection();
    var shouldClose = connection.State != System.Data.ConnectionState.Open;
    try
    {
        if (shouldClose) await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE()
              AND TABLE_NAME = @tableName
              AND COLUMN_NAME = @columnName;
            """;
        var tableParameter = command.CreateParameter();
        tableParameter.ParameterName = "@tableName";
        tableParameter.Value = tableName;
        command.Parameters.Add(tableParameter);
        var columnParameter = command.CreateParameter();
        columnParameter.ParameterName = "@columnName";
        columnParameter.Value = columnName;
        command.Parameters.Add(columnParameter);

        return Convert.ToInt32(await command.ExecuteScalarAsync()) > 0;
    }
    finally
    {
        if (shouldClose && connection.State == System.Data.ConnectionState.Open)
            await connection.CloseAsync();
    }
}

static string ResolveMySqlConnectionString(IConfiguration configuration)
{
    var candidates = new[]
    {
        configuration.GetConnectionString("MySqlConnection"),
        configuration["ConnectionStrings:MySqlConnection"],
        configuration["ConnectionStrings__MySqlConnection"],
        configuration["MySqlConnection"],
        configuration["DATABASE_URL"]
    };

    var value = candidates.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    if (string.IsNullOrWhiteSpace(value))
    {
        throw new InvalidOperationException(
            "MySQL connection string is missing. Supported keys: " +
            "ConnectionStrings:MySqlConnection, ConnectionStrings__MySqlConnection, MySqlConnection, DATABASE_URL.");
    }

    return value.Trim();
}

static string NormalizeMySqlConnectionString(string value)
{
    if (value.Contains("Server=", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("Host=", StringComparison.OrdinalIgnoreCase))
    {
        return value;
    }

    if (value.StartsWith("mysql://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("mariadb://", StringComparison.OrdinalIgnoreCase))
    {
        return ConvertMySqlUrlToAdoNet(value);
    }

    throw new InvalidOperationException(
        "Unsupported MySQL connection string format. Use ADO.NET format or a mysql:// URL.");
}

static string ConvertMySqlUrlToAdoNet(string url)
{
    var uri = new Uri(url);
    var database = uri.AbsolutePath.Trim('/');
    if (string.IsNullOrWhiteSpace(database))
        throw new InvalidOperationException("MySQL URL must include a database name.");

    var userInfo = uri.UserInfo.Split(':', 2);
    var user = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : string.Empty;
    var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : string.Empty;

    if (string.IsNullOrWhiteSpace(user))
        throw new InvalidOperationException("MySQL URL must include a username.");

    var options = ParseQueryString(uri.Query);
    var sslMode = options.TryGetValue("sslmode", out var ssl)
        ? MapSslMode(ssl)
        : options.TryGetValue("ssl-mode", out var sslDash)
            ? MapSslMode(sslDash)
            : "Preferred";

    var parts = new List<string>
    {
        $"Server={uri.Host}",
        $"Port={(uri.IsDefaultPort ? 3306 : uri.Port)}",
        $"Database={database}",
        $"User ID={user}",
        $"Password={password}",
        $"SslMode={sslMode}",
        "AllowPublicKeyRetrieval=True"
    };

    if (options.TryGetValue("charset", out var charset) && !string.IsNullOrWhiteSpace(charset))
        parts.Add($"Character Set={charset}");

    return string.Join(';', parts) + ";";
}

static Dictionary<string, string> ParseQueryString(string query)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    if (string.IsNullOrWhiteSpace(query))
        return result;

    var trimmed = query.TrimStart('?');
    foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
        var pieces = pair.Split('=', 2);
        var key = Uri.UnescapeDataString(pieces[0]);
        var value = pieces.Length > 1 ? Uri.UnescapeDataString(pieces[1]) : string.Empty;
        result[key] = value;
    }

    return result;
}

static string MapSslMode(string value)
{
    return value.Trim().ToLowerInvariant() switch
    {
        "required" => "Required",
        "require" => "Required",
        "preferred" => "Preferred",
        "verifyca" => "VerifyCA",
        "verifyfull" => "VerifyFull",
        "disabled" => "None",
        "disable" => "None",
        "none" => "None",
        _ => "Preferred"
    };
}

// Exposed so the integration test project can boot the real application via WebApplicationFactory.
public partial class Program { }
