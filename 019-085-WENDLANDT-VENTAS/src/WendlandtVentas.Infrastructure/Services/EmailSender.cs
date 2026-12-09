using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using System;
using System.IO;
using System.Threading.Tasks;
using WendlandtVentas.Core;
using WendlandtVentas.Core.Interfaces;

public class EmailSender : IEmailSender
{
    private readonly BrandSettings _brandSettings;
    private readonly IOptionsSnapshot<EmailSettings> _emailSettingsSnapshot;
    private readonly ILogger<EmailSender> _logger; // 🔥 Mejor usar ILogger

    public EmailSender(
        IOptionsSnapshot<EmailSettings> emailSettingsSnapshot,
        IOptions<BrandSettings> brandSettings,
        ILogger<EmailSender> logger)
    {
        _emailSettingsSnapshot = emailSettingsSnapshot;
        _brandSettings = brandSettings.Value;
        _logger = logger;
    }

    // 🔥 Un solo método para todo (físico o memoria)
    public async Task<bool> SendEmailAsync(string email,
        string subject,
        string message,
        string file = null,
        byte[] attachmentBytes = null,
        string attachmentName = null,
        string perfil = "Email")
    {
        var settings = _emailSettingsSnapshot.Get(perfil);

        try
        {
            var emailMessage = new MimeMessage();
            emailMessage.From.Add(new MailboxAddress(_brandSettings.Name, settings.From));
            emailMessage.To.Add(new MailboxAddress("", email));
            emailMessage.Subject = subject;

            var bodyBuilder = new BodyBuilder();
            bodyBuilder.HtmlBody = message;

            // Adjuntar archivo físico (si aplica)
            if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
            {
                bodyBuilder.Attachments.Add(file);
            }

            // Adjuntar desde memoria (Excel, PDF, etc.)
            if (attachmentBytes != null && !string.IsNullOrWhiteSpace(attachmentName))
            {
                _logger.LogInformation($"Adjuntando archivo en memoria: {attachmentName} ({attachmentBytes.Length / 1024.0 / 1024.0:F2} MB)");
                bodyBuilder.Attachments.Add(attachmentName, attachmentBytes);
            }

            emailMessage.Body = bodyBuilder.ToMessageBody();

            using var client = new MailKit.Net.Smtp.SmtpClient(new ProtocolLogger(Console.OpenStandardOutput())); // 🔥 Muestra la conversación SMTP

            // Conexión segura para Gmail (Puerto 587)
            await client.ConnectAsync(settings.Server, 465, SecureSocketOptions.SslOnConnect);
            await client.AuthenticateAsync(settings.UserName, settings.Password);
            await client.SendAsync(emailMessage);
            await client.DisconnectAsync(true);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, $"Error enviando correo con MailKit a {email}. Detalle: {ex.Message}");
            return false;
        }
    }
}