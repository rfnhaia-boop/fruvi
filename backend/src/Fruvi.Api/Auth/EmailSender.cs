using System.Net;
using System.Net.Mail;

namespace Fruvi.Api.Auth;

public interface IEmailSender
{
    /// <summary>Envia e-mail transacional. Falha de envio nunca vaza para o cliente (so vai para o log).</summary>
    Task<bool> SendAsync(string to, string subject, string textBody, CancellationToken ct);
    bool IsConfigured { get; }
}

/// <summary>
/// SMTP via Email:Smtp:Host/Port/User/Password/From (+ Email:Smtp:Ssl, padrao true).
/// Sem SMTP configurado: em Development o corpo vai para o log (para testar o link); em producao so avisa.
/// </summary>
public sealed class SmtpEmailSender(IConfiguration config, IHostEnvironment env, ILogger<SmtpEmailSender> log) : IEmailSender
{
    private readonly string? _host = config["Email:Smtp:Host"]?.Trim();
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_host) && !string.IsNullOrWhiteSpace(config["Email:Smtp:From"]);

    public async Task<bool> SendAsync(string to, string subject, string textBody, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            if (env.IsDevelopment()) log.LogWarning("[email-dev] Para {To} | {Subject}\n{Body}", to, subject, textBody);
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
            using var msg = new MailMessage(config["Email:Smtp:From"]!, to, subject, textBody);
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
