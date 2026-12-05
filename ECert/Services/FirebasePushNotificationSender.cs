using ECert.Data;
using ECert.Models;
using ECert.Services.Options;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ECert.Services;

/// <summary>
/// Sends inbox events through Firebase Cloud Messaging. Delivery is best-effort: missing
/// credentials, provider outages and invalid tokens are logged, never thrown back to the caller.
/// </summary>
public sealed class FirebasePushNotificationSender : IPushNotificationSender
{
    private const int MaxTokensPerRequest = 500;
    private const string AndroidChannelId = "ecert_default";
    private const string FirebaseAppName = "ecert-push";

    private static readonly object InitLock = new();
    private static FirebaseMessaging? _messaging;
    private static bool _initAttempted;

    private readonly ECertDbContext _db;
    private readonly FirebasePushOptions _options;
    private readonly ILogger<FirebasePushNotificationSender> _logger;

    public FirebasePushNotificationSender(
        ECertDbContext db,
        IOptions<FirebasePushOptions> options,
        ILogger<FirebasePushNotificationSender> logger)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
    }

    public bool IsConfigured =>
        _options.HasCredentials ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FIREBASE_SERVICE_ACCOUNT_JSON")) ||
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FIREBASE_SERVICE_ACCOUNT_JSON_PATH"));

    public async Task SendAsync(
        int studentId,
        string title,
        string body,
        string? url,
        string notificationType,
        string priority,
        CancellationToken ct = default)
    {
        if (!IsConfigured) return;

        try
        {
            await SendCoreAsync(studentId, title, body, url, notificationType, priority, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Firebase push delivery failed for student {StudentId}.", studentId);
        }
    }

    private async Task SendCoreAsync(
        int studentId,
        string title,
        string body,
        string? url,
        string notificationType,
        string priority,
        CancellationToken ct)
    {
        var messaging = GetMessaging();
        if (messaging is null) return;

        var devices = await _db.StudentPushDevices
            .Where(d => d.StudentId == studentId && d.IsActive)
            .ToListAsync(ct);
        if (devices.Count == 0) return;

        var invalid = new List<StudentPushDevice>();
        foreach (var chunk in devices.Chunk(MaxTokensPerRequest))
        {
            var message = BuildMessage(chunk, title, body, url, notificationType, priority);
            BatchResponse response;
            try
            {
                response = await messaging.SendEachForMulticastAsync(message, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Firebase push delivery failed for student {StudentId}.", studentId);
                continue;
            }

            for (var index = 0; index < response.Responses.Count; index++)
            {
                var failure = response.Responses[index].Exception;
                if (failure is FirebaseMessagingException messagingFailure &&
                    messagingFailure.MessagingErrorCode is MessagingErrorCode.Unregistered
                        or MessagingErrorCode.InvalidArgument
                        or MessagingErrorCode.SenderIdMismatch)
                {
                    invalid.Add(chunk[index]);
                }
            }
        }

        if (invalid.Count > 0)
        {
            foreach (var device in invalid)
                device.IsActive = false;
            await _db.SaveChangesAsync(ct);
        }
    }

    private static MulticastMessage BuildMessage(
        IReadOnlyList<StudentPushDevice> devices,
        string title,
        string body,
        string? url,
        string notificationType,
        string priority) =>
        new()
        {
            Fids = devices.Select(d => d.Token).ToList(),
            Notification = new Notification
            {
                Title = Truncate(title, 200),
                Body = Truncate(body, 1000)
            },
            Data = new Dictionary<string, string>
            {
                ["type"] = notificationType,
                ["url"] = url ?? string.Empty
            },
            Android = new AndroidConfig
            {
                Priority = string.Equals(priority, ContentPriorities.High, StringComparison.OrdinalIgnoreCase)
                    ? Priority.High
                    : Priority.Normal,
                Notification = new AndroidNotification
                {
                    ChannelId = AndroidChannelId,
                    Sound = "default",
                    ClickAction = "FLUTTER_NOTIFICATION_CLICK"
                }
            },
            Apns = new ApnsConfig
            {
                Aps = new Aps
                {
                    Sound = "default",
                    ContentAvailable = true
                },
                Headers = new Dictionary<string, string>
                {
                    ["apns-priority"] = "10"
                }
            }
        };

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private FirebaseMessaging? GetMessaging()
    {
        if (_initAttempted) return _messaging;
        lock (InitLock)
        {
            if (_initAttempted) return _messaging;
            _initAttempted = true;

            try
            {
                var json = ResolveServiceAccountJson();
                if (string.IsNullOrWhiteSpace(json))
                {
                    _logger.LogWarning("Firebase push is configured but the service account JSON is empty.");
                    return null;
                }

                var app = FirebaseApp.Create(new AppOptions
                {
                    Credential = CredentialFactory.FromJson<ServiceAccountCredential>(json).ToGoogleCredential(),
                    ProjectId = FirstNonEmpty(
                        _options.ProjectId,
                        Environment.GetEnvironmentVariable("FIREBASE_PROJECT_ID"),
                        Environment.GetEnvironmentVariable("GOOGLE_CLOUD_PROJECT"))
                }, FirebaseAppName);
                _messaging = FirebaseMessaging.GetMessaging(app);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Firebase push initialization failed; pushes are disabled.");
                _messaging = null;
            }

            return _messaging;
        }
    }

    private string? ResolveServiceAccountJson()
    {
        var inline = FirstNonEmpty(
            _options.ServiceAccountJson,
            Environment.GetEnvironmentVariable("FIREBASE_SERVICE_ACCOUNT_JSON"));
        if (inline is not null) return inline;

        var path = FirstNonEmpty(
            _options.ServiceAccountJsonPath,
            Environment.GetEnvironmentVariable("FIREBASE_SERVICE_ACCOUNT_JSON_PATH"));
        if (path is null) return null;

        if (!Path.IsPathRooted(path))
            path = Path.Combine(AppContext.BaseDirectory, path);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
