using ECert.Services;

namespace ECert.Tests.Infrastructure;

public sealed record CapturedStudentMessage(string Channel, string Destination, string Code);

/// <summary>
/// Stands in for Resend and WAHA so tests can read the code the portal actually generated, while
/// every other part of the sign-in path (hashing, expiry, throttling, cookie) stays real.
/// </summary>
public sealed class CapturingStudentMessageSender : IStudentMessageSender
{
    private readonly List<CapturedStudentMessage> _sent = new();

    public IReadOnlyList<CapturedStudentMessage> Sent
    {
        get
        {
            lock (_sent) return _sent.ToList();
        }
    }

    public Task<DeliveryResult> SendEmailCodeAsync(string email, string code, CancellationToken ct = default)
    {
        lock (_sent) _sent.Add(new CapturedStudentMessage("Email", email, code));
        return Task.FromResult(new DeliveryResult(true));
    }

    public Task<DeliveryResult> SendWhatsAppCodeAsync(string phone, string code, CancellationToken ct = default)
    {
        lock (_sent) _sent.Add(new CapturedStudentMessage("WhatsApp", phone, code));
        return Task.FromResult(new DeliveryResult(true));
    }

    public Task<DeliveryResult> SendTextAsync(string destination, string text, string channel,
        CancellationToken ct = default)
    {
        lock (_sent) _sent.Add(new CapturedStudentMessage(channel, destination, text));
        return Task.FromResult(new DeliveryResult(true));
    }

    public string? LastCodeFor(string destination)
    {
        lock (_sent)
        {
            return _sent.LastOrDefault(m =>
                string.Equals(m.Destination, destination, StringComparison.OrdinalIgnoreCase))?.Code;
        }
    }

    public int CountFor(string destination)
    {
        lock (_sent)
        {
            return _sent.Count(m =>
                string.Equals(m.Destination, destination, StringComparison.OrdinalIgnoreCase));
        }
    }
}
