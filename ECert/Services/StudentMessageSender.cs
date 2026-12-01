using System.Net.Http.Headers;
using System.Net.Http.Json;
using ECert.Models;
using Microsoft.Extensions.Logging;

namespace ECert.Services;

public sealed record DeliveryResult(bool Ok, string? Error = null);

/// <summary>
/// Delivers portal login codes. Email goes through Resend, WhatsApp through the same WAHA session
/// the centre already uses for receipts. Both return a failure instead of throwing, so a broken
/// channel never leaks a stack trace to an anonymous visitor.
/// </summary>
public interface IStudentMessageSender
{
    Task<DeliveryResult> SendEmailCodeAsync(string email, string code, CancellationToken ct = default);
    Task<DeliveryResult> SendWhatsAppCodeAsync(string phone, string code, CancellationToken ct = default);
}

public sealed class StudentMessageSender : IStudentMessageSender
{
    private const string ResendEndpoint = "https://api.resend.com/emails";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IWahaService _waha;
    private readonly WhatsAppSettingsService _whatsAppSettings;
    private readonly IConfiguration _configuration;
    private readonly ILogger<StudentMessageSender> _logger;

    public StudentMessageSender(
        IHttpClientFactory httpClientFactory,
        IWahaService waha,
        WhatsAppSettingsService whatsAppSettings,
        IConfiguration configuration,
        ILogger<StudentMessageSender> logger)
    {
        _httpClientFactory = httpClientFactory;
        _waha = waha;
        _whatsAppSettings = whatsAppSettings;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<DeliveryResult> SendEmailCodeAsync(string email, string code, CancellationToken ct = default)
    {
        var apiKey = FirstNonEmpty(_configuration["Resend:ApiKey"], Environment.GetEnvironmentVariable("RESEND_API_KEY"));
        var fromEmail = FirstNonEmpty(_configuration["Resend:FromEmail"], Environment.GetEnvironmentVariable("RESEND_FROM_EMAIL"));
        var fromName = FirstNonEmpty(_configuration["Resend:FromName"], Environment.GetEnvironmentVariable("RESEND_FROM_NAME")) ?? "بوابة الطالب";

        if (apiKey is null || fromEmail is null)
        {
            _logger.LogWarning("Resend is not configured; set Resend:ApiKey and Resend:FromEmail (or RESEND_API_KEY / RESEND_FROM_EMAIL).");
            return new DeliveryResult(false, "قناة البريد غير مفعّلة.");
        }

        var client = _httpClientFactory.CreateClient("resend");
        using var request = new HttpRequestMessage(HttpMethod.Post, ResendEndpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(new
        {
            from = $"{fromName} <{fromEmail}>",
            to = new[] { email },
            subject = "رمز الدخول إلى بوابة الطالب",
            html = BuildEmailHtml(code),
            text = BuildPlainText(code)
        });

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return new DeliveryResult(true);

            var body = await response.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("Resend rejected the login code with {Status}: {Body}", (int)response.StatusCode, body);
            return new DeliveryResult(false, "تعذر إرسال البريد الآن.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Resend request failed.");
            return new DeliveryResult(false, "تعذر إرسال البريد الآن.");
        }
    }

    public async Task<DeliveryResult> SendWhatsAppCodeAsync(string phone, string code, CancellationToken ct = default)
    {
        var connection = await _whatsAppSettings.ResolveAsync(ct);
        if (!connection.CanSend)
        {
            _logger.LogWarning("WhatsApp channel is disabled or missing credentials; cannot deliver a portal code.");
            return new DeliveryResult(false, "قناة واتساب غير مفعّلة.");
        }

        var result = await _waha.SendTextAsync(connection, phone, BuildPlainText(code), ct);
        if (result.Ok) return new DeliveryResult(true);

        _logger.LogWarning("WAHA rejected the login code: {Error}", result.Error);
        return new DeliveryResult(false, "تعذر إرسال رسالة واتساب الآن.");
    }

    private static string BuildPlainText(string code) =>
        $"رمز الدخول إلى بوابة الطالب: {code}\nصالح لمدة 5 دقائق. لا تشاركه مع أحد.";

    private static string BuildEmailHtml(string code) => $"""
        <div dir="rtl" style="background:#f6f3ec;padding:32px 16px;font-family:'Segoe UI',Tahoma,Arial,sans-serif">
          <div style="max-width:520px;margin:0 auto;background:#ffffff;border-radius:20px;padding:32px;border:1px solid #e4e0d5">
            <div style="width:44px;height:44px;border-radius:14px;background:#0f766e;color:#ffffff;display:flex;align-items:center;justify-content:center;font-weight:700;font-size:18px">EC</div>
            <h2 style="color:#0b2b26;margin:20px 0 8px;font-size:20px">رمز الدخول إلى بوابة الطالب</h2>
            <p style="color:#5b6b68;margin:0 0 24px;font-size:14px">استخدم الرمز التالي لإكمال تسجيل الدخول. لا تشاركه مع أي شخص.</p>
            <div style="letter-spacing:10px;font-size:32px;font-weight:700;color:#0f766e;background:#f0f7f5;border-radius:14px;padding:16px;text-align:center;direction:ltr">{code}</div>
            <p style="color:#5b6b68;margin:24px 0 0;font-size:13px">الرمز صالح لمدة 5 دقائق فقط. إذا لم تطلب هذا الرمز فتجاهل الرسالة.</p>
          </div>
        </div>
        """;

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
