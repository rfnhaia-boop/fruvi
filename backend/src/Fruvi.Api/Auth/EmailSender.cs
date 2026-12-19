using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Fruvi.Api.Emails;

namespace Fruvi.Api.Auth;

public interface IEmailSender
{
    /// <summary>Envia e-mail transacional. Falha de envio nunca vaza para o cliente (so vai para o log).</summary>
    Task<bool> SendAsync(string to, string subject, string textBody, CancellationToken ct, string? htmlBody = null);
    bool IsConfigured { get; }
}

/// <summary>
/// SMTP via Email:Smtp:Host/Port/User/Password/From (+ Email:Smtp:Ssl, padrao true).
/// Sem SMTP configurado: em Development o corpo vai para o log (para testar o link); em producao so avisa.
/// </summary>
/// <summary>Links de senha e de aprovação valem como senha: o token nunca vai para o log.</summary>
public static partial class LogRedaction
{
    [System.Text.RegularExpressions.GeneratedRegex(@"(?<=[#?&](reset|token|t)=)[^\s""'<>&]+")]
    private static partial System.Text.RegularExpressions.Regex Token();

    public static string Secrets(string text) => Token().Replace(text ?? string.Empty, "[oculto]");
}

public sealed class SmtpEmailSender(IConfiguration config, IHostEnvironment env, ILogger<SmtpEmailSender> log) : IEmailSender
{
    private readonly string? _host = config["Email:Smtp:Host"]?.Trim();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_host) && !string.IsNullOrWhiteSpace(config["Email:Smtp:From"]);

    public async Task<bool> SendAsync(string to, string subject, string textBody, CancellationToken ct, string? htmlBody = null)
    {
        if (!IsConfigured)
        {
            if (env.IsDevelopment()) log.LogWarning("[email-dev] Para {To} | {Subject}\n{Body}", to, subject, LogRedaction.Secrets(textBody));
            else log.LogWarning("E-mail nao enviado: Email:Smtp nao esta configurado.");
            return false;
        }
        try
        {
            var port = int.TryParse(config["Email:Smtp:Port"], out var p) ? p : 587;
            using var client = new SmtpClient(_host, port)
            {
                EnableSsl = !string.Equals(config["Email:Smtp:Ssl"], "false", StringComparison.OrdinalIgnoreCase),
                Timeout = 15_000
            };
            if (!string.IsNullOrWhiteSpace(config["Email:Smtp:User"]))
                client.Credentials = new NetworkCredential(config["Email:Smtp:User"], config["Email:Smtp:Password"]);
            using var msg = new MailMessage(config["Email:Smtp:From"]!, to, subject, textBody)
            {
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8,
                BodyTransferEncoding = TransferEncoding.QuotedPrintable
            };
            // Sem Message-ID e com o texto em base64 os filtros de spam desconfiam; o .NET não faz isso sozinho.
            msg.Headers.Add("Message-ID", $"<{Guid.NewGuid():N}@{msg.From!.Host}>");
            msg.ReplyToList.Add(msg.From);
            if (htmlBody is not null)
            {
                var (html, images) = InlineImages.Embed(htmlBody, config["App:PublicBaseUrl"], Path.Combine(env.ContentRootPath, "wwwroot"));
                var view = AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, MediaTypeNames.Text.Html);
                view.TransferEncoding = TransferEncoding.QuotedPrintable;
                foreach (var image in images)
                    view.LinkedResources.Add(new LinkedResource(image.Path, image.MediaType)
                    {
                        ContentId = image.ContentId,
                        TransferEncoding = TransferEncoding.Base64
                    });
                msg.AlternateViews.Add(view);
            }
            await client.SendMailAsync(msg, ct);
            return true;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Falha ao enviar e-mail transacional.");
            return false;
        }
    }
}
