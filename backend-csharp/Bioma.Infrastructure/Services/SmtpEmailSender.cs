using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Bioma.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Envoi d'e-mails transactionnels via SMTP (avec journalisation locale en développement si SMTP n'est pas configuré).
/// </summary>
public sealed class SmtpEmailSender : IEmailSender
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<SmtpEmailSender> _logger;

    public SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    private string? SmtpHost => _configuration["Email:SmtpHost"]?.Trim();
    private int SmtpPort => int.TryParse(_configuration["Email:SmtpPort"], out var port) && port > 0 ? port : 587;
    private string? SmtpUsername => _configuration["Email:Username"]?.Trim();
    private string? SmtpPassword => _configuration["Email:Password"];
    private string FromAddress => string.IsNullOrWhiteSpace(_configuration["Email:FromAddress"])
        ? (SmtpUsername ?? "no-reply@bioma.fr")
        : _configuration["Email:FromAddress"]!.Trim();
    private string FromName => string.IsNullOrWhiteSpace(_configuration["Email:FromName"])
        ? "Bioma"
        : _configuration["Email:FromName"]!.Trim();
    private bool EnableSsl => !bool.TryParse(_configuration["Email:EnableSsl"], out var ssl) || ssl;
    private bool IsDevelopment =>
        string.Equals(_configuration["ASPNETCORE_ENVIRONMENT"], "Development", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(SmtpHost);

    public async Task<bool> SendPasswordResetEmailAsync(
        string toEmail,
        string username,
        string verificationCode,
        string resetUrl,
        int expiresInMinutes,
        CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            if (IsDevelopment)
            {
                _logger.LogInformation(
                    "[Bioma][DEV EMAIL] Réinitialisation mot de passe pour {Email} ({Username}) | Code : {Code} | Lien : {ResetUrl} (expire dans {Minutes} min)",
                    toEmail, username, verificationCode, resetUrl, expiresInMinutes);
                return true;
            }

            _logger.LogError(
                "[Bioma][EMAIL] Configuration SMTP absente (Email:SmtpHost). Impossible d'envoyer l'e-mail de réinitialisation.");
            return false;
        }

        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(FromAddress, FromName, Encoding.UTF8),
                Subject = "Bioma — Réinitialisation de votre mot de passe",
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8
            };
            message.To.Add(new MailAddress(toEmail));

            string safeUsername = WebUtility.HtmlEncode(username);
            string safeCode = WebUtility.HtmlEncode(verificationCode);
            string safeUrl = WebUtility.HtmlEncode(resetUrl);

            string plainText =
                $"Bonjour {username},\n\n" +
                $"Vous avez demandé la réinitialisation du mot de passe de votre compte Bioma.\n\n" +
                $"Votre code de validation (valable {expiresInMinutes} minutes) : {verificationCode}\n\n" +
                $"Vous pouvez également cliquer directement sur le lien ci-dessous :\n" +
                $"{resetUrl}\n\n" +
                $"Si vous n'êtes pas à l'origine de cette demande, vous pouvez ignorer cet e-mail en toute sécurité.\n\n" +
                $"L'équipe Bioma";

            string htmlBody = $"""
                <!DOCTYPE html>
                <html lang="fr">
                <body style="margin:0;padding:24px;background-color:#11241B;font-family:Arial,Helvetica,sans-serif;color:#F5F1E6;">
                  <table role="presentation" width="100%" cellspacing="0" cellpadding="0" style="max-width:520px;margin:0 auto;background-color:#1B3729;border:1px solid #355946;border-radius:12px;">
                    <tr>
                      <td style="padding:28px 28px 16px;text-align:center;border-bottom:1px solid #2D4E3D;">
                        <div style="font-family:Georgia,serif;font-size:26px;font-weight:700;color:#EAE1CA;letter-spacing:-0.5px;">bioma</div>
                      </td>
                    </tr>
                    <tr>
                      <td style="padding:24px 28px;">
                        <h1 style="margin:0 0 12px;font-family:Georgia,serif;font-size:20px;color:#F5F1E6;">Réinitialisation de votre mot de passe</h1>
                        <p style="margin:0 0 16px;font-size:14px;line-height:1.6;color:#C4D4C9;">
                          Bonjour <strong style="color:#F5F1E6;">{safeUsername}</strong>,<br/>
                          Utilisez le code de validation ci-dessous ou cliquez sur le bouton pour définir un nouveau mot de passe.
                        </p>
                        <div style="margin:20px 0;padding:16px;background-color:#11241B;border:1px solid #DEB861;border-radius:10px;text-align:center;">
                          <div style="font-size:11px;text-transform:uppercase;letter-spacing:1.5px;color:#C4D4C9;margin-bottom:6px;">Code de validation</div>
                          <div style="font-size:30px;font-weight:700;letter-spacing:8px;color:#EAE1CA;font-family:'Courier New',monospace;">{safeCode}</div>
                        </div>
                        <div style="text-align:center;margin:22px 0;">
                          <a href="{safeUrl}" style="display:inline-block;padding:12px 24px;background-color:#EAE1CA;color:#15291E;font-weight:700;font-size:14px;text-decoration:none;border-radius:8px;">
                            Réinitialiser mon mot de passe
                          </a>
                        </div>
                        <p style="margin:18px 0 0;font-size:12px;line-height:1.5;color:#8FA898;">
                          Ce code et ce lien expirent dans <strong>{expiresInMinutes} minutes</strong> et ne peuvent être utilisés qu'une seule fois.<br/>
                          Si vous n'êtes pas à l'origine de cette demande, ignorez simplement cet e-mail.
                        </p>
                      </td>
                    </tr>
                  </table>
                </body>
                </html>
                """;

            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(plainText, Encoding.UTF8, MediaTypeNames.Text.Plain));
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(htmlBody, Encoding.UTF8, MediaTypeNames.Text.Html));

            using var smtp = new SmtpClient(SmtpHost, SmtpPort)
            {
                EnableSsl = EnableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = 15_000
            };

            if (!string.IsNullOrWhiteSpace(SmtpUsername))
            {
                smtp.UseDefaultCredentials = false;
                smtp.Credentials = new NetworkCredential(SmtpUsername, SmtpPassword ?? string.Empty);
            }

            await smtp.SendMailAsync(message, ct);
            _logger.LogInformation("[Bioma][EMAIL] E-mail de réinitialisation envoyé à {Email}.", toEmail);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Bioma][EMAIL] Échec de l'envoi SMTP vers {Email}.", toEmail);
            return false;
        }
    }
}
