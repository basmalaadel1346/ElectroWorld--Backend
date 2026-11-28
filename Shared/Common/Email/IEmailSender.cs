namespace Shared.Common.Email;

// Module-agnostic email sender contract — any module (e.g., Content, Progress)
// can inject this to dispatch notifications, weekly parent reports, or alerts.
public interface IEmailSender
{
    Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default);
}
