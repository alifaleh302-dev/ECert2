using ECert.Models;
using Microsoft.Extensions.Logging;

namespace ECert.Services;

/// <summary>
/// Sends the student a security notice about a sensitive profile change. WhatsApp is always queued
/// through <see cref="NotificationService"/>; email is delivered only to a verified address. A
/// failing channel is logged and swallowed so a notification never breaks the action that triggered it.
/// </summary>
public class StudentSecurityNotificationService
{
    private readonly NotificationService _notifications;
    private readonly IStudentMessageSender _studentMessages;
    private readonly ILogger<StudentSecurityNotificationService> _logger;

    public StudentSecurityNotificationService(
        NotificationService notifications,
        IStudentMessageSender studentMessages,
        ILogger<StudentSecurityNotificationService> logger)
    {
        _notifications = notifications;
        _studentMessages = studentMessages;
        _logger = logger;
    }

    public async Task NotifyAsync(Student student, string type, string message, CancellationToken ct = default)
    {
        if (student is null) return;

        try
        {
            await _notifications.SendAsync(
                student.FullName, student.Phone, student.Email, type, message, "WhatsApp", "Student", student.StudentId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to queue a {Type} notification for student {StudentId}.", type, student.StudentId);
        }

        if (student.EmailVerifiedAt is null || string.IsNullOrWhiteSpace(student.Email)) return;

        try
        {
            var result = await _studentMessages.SendTextAsync(student.Email!, message, "Email", ct);
            if (!result.Ok)
                _logger.LogWarning("Failed to email a {Type} notification to student {StudentId}: {Error}",
                    type, student.StudentId, result.Error);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to email a {Type} notification to student {StudentId}.", type, student.StudentId);
        }
    }
}
