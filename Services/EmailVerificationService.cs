using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public sealed class EmailVerificationService(
    IMemoryCache cache,
    IOptions<EmailSettings> emailOptions,
    IOptions<OtpOptions> otpOptions)
    : IEmailVerificationService
{
    private readonly EmailSettings _email = emailOptions.Value;
    private readonly OtpOptions _otp = otpOptions.Value;

    // Supabase SMTP settings (overrides app settings if configured)
    private readonly string? _supabaseSmptHost;
    private readonly int? _supabaseSmptPort;
    private readonly string? _supabaseSmptEmail;
    private readonly string? _supabaseSmptPassword;

    // Brevo SMTP settings (overrides app settings if configured)
    private readonly string? _brevoSmptHost;
    private readonly int? _brevoSmptPort;
    private readonly string? _brevoSmptEmail;
    private readonly string? _brevoSmptLogin;
    private readonly string? _brevoSmptPassword;

    // Which SMTP provider to send through.
    // "Microsoft365" uses the EmailSettings mailbox; "Brevo" and "Supabase" use their own
    // credentials. Empty means automatic: Brevo, then Supabase, then EmailSettings.
    private readonly string _provider = string.Empty;

    private readonly string? _contentRootPath;

    private static readonly object CacheLock = new();

    public EmailVerificationService(
        IMemoryCache cache,
        IOptions<EmailSettings> emailOptions,
        IOptions<OtpOptions> otpOptions,
        IConfiguration configuration,
        string? contentRootPath = null)
        : this(cache, emailOptions, otpOptions)
    {
        _contentRootPath = contentRootPath;

        // Try to load Supabase SMTP settings first; fall back to appsettings.json
        _supabaseSmptHost = configuration["Supabase:SmtpHost"]
            ?? configuration["EmailSettings:Host"];

        _supabaseSmptPort = !string.IsNullOrWhiteSpace(configuration["Supabase:SmtpHost"])
            ? int.TryParse(configuration["Supabase:SmtpPort"], out var port) ? port : (int?)null
            : null;

        _supabaseSmptEmail = configuration["Supabase:SmtpEmail"]
            ?? configuration["EmailSettings:Email"];

        _supabaseSmptPassword = configuration["Supabase:SmtpPassword"];

        // Brevo SMTP settings. The relay host and port have safe defaults, but Brevo is only
        // selected when its own credentials are present, so a leftover Gmail mailbox can never
        // be authenticated against the Brevo relay.
        _brevoSmptHost = configuration["Brevo:SmtpHost"];

        _brevoSmptPort = int.TryParse(configuration["Brevo:SmtpPort"], out var brevoPort)
            ? brevoPort
            : (int?)null;

        _brevoSmptEmail = configuration["Brevo:SmtpEmail"];

        // Brevo authenticates with the SMTP login, which differs from the From address.
        _brevoSmptLogin = configuration["Brevo:SmtpLogin"] ?? _brevoSmptEmail;

        _brevoSmptPassword = configuration["Brevo:SmtpPassword"];

        _provider = (configuration["Email:Provider"] ?? string.Empty).Trim();
    }

    private bool UsesMicrosoft365 =>
        _provider.Equals("Microsoft365", StringComparison.OrdinalIgnoreCase)
        || _provider.Equals("Office365", StringComparison.OrdinalIgnoreCase)
        || _provider.Equals("M365", StringComparison.OrdinalIgnoreCase);

    private bool BrevoRequested =>
        _provider.Equals("Brevo", StringComparison.OrdinalIgnoreCase);

    private bool BrevoConfigured =>
        !string.IsNullOrWhiteSpace(_brevoSmptEmail)
        && !string.IsNullOrWhiteSpace(_brevoSmptPassword);

    // Brevo is used when it is requested explicitly, or automatically once its credentials exist.
    private bool UsesBrevo =>
        BrevoRequested || (string.IsNullOrWhiteSpace(_provider) && BrevoConfigured);

    public async Task SendCodeAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        await SendCodeAsync(email, "registration", cancellationToken);
    }

    public async Task SendPasswordResetCodeAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        await SendCodeAsync(email, "password-recovery", cancellationToken);
    }

    private async Task SendCodeAsync(
        string email,
        string purpose,
        CancellationToken cancellationToken)
    {
        EnsureOtpConfigured();

        var normalizedEmail = email.Trim().ToLowerInvariant();

        var cooldown = TimeSpan.FromSeconds(_otp.ResendCooldownSeconds);
        var cooldownKey = $"otp-cooldown:{purpose}:{normalizedEmail}";
        var codeKey = GetCodeKey(purpose, normalizedEmail);

        lock (CacheLock)
        {
            if (cache.TryGetValue(cooldownKey, out _))
                throw new OtpRateLimitException("Please wait before requesting another code.", _otp.ResendCooldownSeconds);

            cache.Set(cooldownKey, true, cooldown);
            cache.Remove(codeKey);
            if (purpose == "password-recovery")
                ClearPasswordResetTicketForEmail(normalizedEmail);
        }

        var code = RandomNumberGenerator
            .GetInt32(0, 1_000_000)
            .ToString("D6");

        var isPasswordReset = purpose == "password-recovery";
        var subject = isPasswordReset
            ? "Madison88 - Time & Motion Study Password Reset OTP"
            : "Madison88 - Time & Motion Study OTP";
        var htmlBody = BuildOtpEmailHtml(code, isPasswordReset);
        var textBody = BuildOtpEmailText(code, isPasswordReset);

        try
        {
            await SendMessageAsync(
                normalizedEmail,
                subject,
                htmlBody,
                textBody,
                cancellationToken);
        }
        catch
        {
            lock (CacheLock)
            {
                cache.Remove(cooldownKey);
            }
            throw;
        }

        var state = new OtpState(HashCode(purpose, normalizedEmail, code));

        lock (CacheLock)
        {
            cache.Set(codeKey, state, TimeSpan.FromMinutes(_otp.CodeLifetimeMinutes));
        }
    }

    public Task<OtpVerificationResult> VerifyCodeAsync(
        string email,
        string code,
        CancellationToken cancellationToken = default)
    {
        return VerifyCodeAsync(email, code, "registration", cancellationToken);
    }

    public async Task<(OtpVerificationResult Result, string? ResetTicket)> VerifyPasswordResetCodeAsync(
        string email,
        string code,
        CancellationToken cancellationToken = default)
    {
        var result = await VerifyCodeAsync(email, code, "password-recovery", cancellationToken);
        if (result != OtpVerificationResult.Verified)
            return (result, null);

        var normalizedEmail = email.Trim().ToLowerInvariant();
        var ticket = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        lock (CacheLock)
        {
            ClearPasswordResetTicketForEmail(normalizedEmail);
            cache.Set(GetTicketKey(ticket), new PasswordResetTicketState(normalizedEmail), TimeSpan.FromMinutes(_otp.CodeLifetimeMinutes));
            cache.Set(GetEmailTicketKey(normalizedEmail), ticket, TimeSpan.FromMinutes(_otp.CodeLifetimeMinutes));
        }
        return (OtpVerificationResult.Verified, ticket);
    }

    private Task<OtpVerificationResult> VerifyCodeAsync(
        string email,
        string code,
        string purpose,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOtpConfigured();
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var key = GetCodeKey(purpose, normalizedEmail);

        lock (CacheLock)
        {
            if (!cache.TryGetValue(key, out OtpState? state) || state is null)
            {
                return Task.FromResult(OtpVerificationResult.NotFoundOrExpired);
            }

            state.Attempts++;

            var suppliedHash = Convert.FromHexString(
                HashCode(purpose, normalizedEmail, code));

            var expectedHash = Convert.FromHexString(state.Hash);

            if (CryptographicOperations.FixedTimeEquals(
                suppliedHash,
                expectedHash))
            {
                cache.Remove(key);

                return Task.FromResult(
                    OtpVerificationResult.Verified);
            }

            if (state.Attempts >= _otp.MaximumAttempts)
            {
                cache.Remove(key);
                return Task.FromResult(
                    OtpVerificationResult.AttemptsExceeded);
            }

            return Task.FromResult(
                OtpVerificationResult.Invalid);
        }
    }

    public bool HasValidPasswordResetTicket(string? resetTicket)
    {
        if (!IsValidTicketFormat(resetTicket)) return false;
        lock (CacheLock)
            return cache.TryGetValue(GetTicketKey(resetTicket!), out PasswordResetTicketState? ticket)
                && ticket is not null
                && !string.IsNullOrWhiteSpace(ticket.RecoveryAccessToken);
    }

    public bool SetPasswordResetAccessToken(string resetTicket, string accessToken)
    {
        if (!IsValidTicketFormat(resetTicket) || string.IsNullOrWhiteSpace(accessToken))
            return false;
        lock (CacheLock)
        {
            var ticketKey = GetTicketKey(resetTicket!);
            if (!cache.TryGetValue(ticketKey, out PasswordResetTicketState? ticket) || ticket is null)
                return false;
            if (!cache.TryGetValue(GetEmailTicketKey(ticket.Email), out string? currentTicket)
                || !string.Equals(currentTicket, resetTicket, StringComparison.Ordinal))
                return false;

            ticket.RecoveryAccessToken = accessToken;
            return true;
        }
    }

    public string? ConsumePasswordResetAccessToken(string? resetTicket)
    {
        if (!IsValidTicketFormat(resetTicket)) return null;
        lock (CacheLock)
        {
            var ticketKey = GetTicketKey(resetTicket!);
            if (!cache.TryGetValue(ticketKey, out PasswordResetTicketState? ticket)
                || ticket is null
                || string.IsNullOrWhiteSpace(ticket.RecoveryAccessToken))
                return null;

            cache.Remove(ticketKey);
            var emailTicketKey = GetEmailTicketKey(ticket.Email);
            if (cache.TryGetValue(emailTicketKey, out string? currentTicket)
                && string.Equals(currentTicket, resetTicket, StringComparison.Ordinal))
                cache.Remove(emailTicketKey);
            return ticket.RecoveryAccessToken;
        }
    }

    public void RemovePasswordResetTicket(string? resetTicket)
    {
        if (!IsValidTicketFormat(resetTicket)) return;
        lock (CacheLock)
        {
            var ticketKey = GetTicketKey(resetTicket!);
            if (!cache.TryGetValue(ticketKey, out PasswordResetTicketState? ticket) || ticket is null)
                return;

            cache.Remove(ticketKey);
            var emailTicketKey = GetEmailTicketKey(ticket.Email);
            if (cache.TryGetValue(emailTicketKey, out string? currentTicket)
                && string.Equals(currentTicket, resetTicket, StringComparison.Ordinal))
                cache.Remove(emailTicketKey);
        }
    }

    private void ClearPasswordResetTicketForEmail(string normalizedEmail)
    {
        var emailTicketKey = GetEmailTicketKey(normalizedEmail);
        if (cache.TryGetValue(emailTicketKey, out string? existingTicket) && !string.IsNullOrWhiteSpace(existingTicket))
            cache.Remove(GetTicketKey(existingTicket));
        cache.Remove(emailTicketKey);
    }

    private string GetCodeKey(string purpose, string normalizedEmail) => $"otp-code:{purpose}:{normalizedEmail}";
    private string GetTicketKey(string ticket) => $"password-reset-ticket:{ticket}";
    private string GetEmailTicketKey(string normalizedEmail) => $"password-reset-email-ticket:{normalizedEmail}";

    private static bool IsValidTicketFormat(string? ticket) =>
        ticket is { Length: 43 } && ticket.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private void EnsureOtpConfigured()
    {
        if (BrevoRequested && !BrevoConfigured)
            throw new InvalidOperationException(
                "Email:Provider is set to Brevo, but Brevo:SmtpEmail and Brevo:SmtpPassword are missing. " +
                "Add the Brevo__SmtpEmail, Brevo__SmtpPassword, Brevo__SmtpLogin, Brevo__SmtpHost and Brevo__SmtpPort " +
                "environment variables on the server, then restart the application.");

        bool hasBrevoSmtp = UsesBrevo && BrevoConfigured;
        bool hasSupabaseSmtp = !string.IsNullOrWhiteSpace(_supabaseSmptHost) && !string.IsNullOrWhiteSpace(_supabaseSmptEmail);
        bool hasAppSmtp = !string.IsNullOrWhiteSpace(_email.Email) && !string.IsNullOrWhiteSpace(_email.Password);

        if (UsesMicrosoft365 && !hasAppSmtp)
            throw new InvalidOperationException(
                "Email:Provider is Microsoft365, but EmailSettings:Email and EmailSettings:Password are not configured. " +
                "Set the mailbox address and password in environment variables or User Secrets.");

        if (!UsesMicrosoft365 && !hasBrevoSmtp && !hasSupabaseSmtp && !hasAppSmtp)
            throw new InvalidOperationException(
                "Neither Brevo SMTP nor Supabase SMTP nor EmailSettings are configured. Configure one of them in environment variables or User Secrets.");

        if (!hasSupabaseSmtp && _otp.SigningKey is { Length: < 32 })
            throw new InvalidOperationException("Otp:SigningKey must contain at least 32 bytes; configure it in User Secrets or environment variables.");

        if (_otp.CodeLifetimeMinutes != 5)
            throw new InvalidOperationException("Otp:CodeLifetimeMinutes must be exactly 5 minutes.");

        if (_otp.MaximumAttempts is < 1 or > 10)
            throw new InvalidOperationException("Otp:MaximumAttempts must be between 1 and 10.");

        if (_otp.ResendCooldownSeconds is < 30 or > 3600)
            throw new InvalidOperationException("Otp:ResendCooldownSeconds must be between 30 and 3600.");
    }

    private async Task SendMessageAsync(
        string email,
        string subject,
        string htmlBody,
        string textBody,
        CancellationToken cancellationToken)
    {
        // Microsoft 365 signs DKIM for the domain it hosts, so it is selected explicitly
        // via Email:Provider. Otherwise Brevo takes priority, then Supabase, then EmailSettings.
        string smtpHost, smtpUser, fromAddress, smtpPass;
        int smtpPort;

        if (UsesMicrosoft365)
        {
            smtpHost = _email.Host;
            smtpPort = _email.Port;
            smtpUser = _email.Email;
            fromAddress = _email.Email;
            smtpPass = _email.Password;
        }
        else
        {
            var useBrevo = UsesBrevo && BrevoConfigured;

            smtpHost = useBrevo
                ? (_brevoSmptHost ?? "smtp-relay.brevo.com")
                : !string.IsNullOrWhiteSpace(_supabaseSmptHost) ? _supabaseSmptHost
                : _email.Host;
            smtpPort = useBrevo
                ? (_brevoSmptPort ?? 587)
                : _supabaseSmptPort ?? _email.Port;
            smtpUser = useBrevo
                ? (_brevoSmptLogin ?? _brevoSmptEmail!)
                : !string.IsNullOrWhiteSpace(_supabaseSmptEmail) ? _supabaseSmptEmail
                : _email.Email;
            fromAddress = useBrevo
                ? _brevoSmptEmail!
                : !string.IsNullOrWhiteSpace(_supabaseSmptEmail) ? _supabaseSmptEmail
                : _email.Email;
            smtpPass = useBrevo
                ? _brevoSmptPassword!
                : !string.IsNullOrWhiteSpace(_supabaseSmptPassword) ? _supabaseSmptPassword
                : _email.Password;
        }

        using var smtp = new SmtpClient(smtpHost, smtpPort)
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(smtpUser, smtpPass)
        };

        using var message = new MailMessage();

        message.From = new MailAddress(fromAddress, "Madison88 Time & Motion Study");
        message.To.Add(email);
        message.Subject = subject;
        message.SubjectEncoding = Encoding.UTF8;
        message.BodyEncoding = Encoding.UTF8;
        message.Body = textBody;
        message.IsBodyHtml = false;

        var htmlView = AlternateView.CreateAlternateViewFromString(htmlBody, Encoding.UTF8, "text/html");
        var whiteLogoPath = ResolveLogoPath("m88logo.png");
        if (whiteLogoPath is not null)
        {
            var whiteLogo = new LinkedResource(whiteLogoPath, "image/png")
            {
                ContentId = "madison88-logo-white",
                ContentLink = new Uri("cid:madison88-logo-white"),
                TransferEncoding = TransferEncoding.Base64
            };
            whiteLogo.ContentType.Name = "m88logo.png";
            htmlView.LinkedResources.Add(whiteLogo);
        }
        message.AlternateViews.Add(htmlView);

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await smtp.SendMailAsync(message, cancellationToken);
        }
        catch (SmtpException exception)
        {
            throw new EmailDeliveryException(
                "The verification email could not be delivered. Check the SMTP settings and try again.",
                exception.StatusCode.ToString(),
                exception);
        }
    }

    private string? ResolveLogoPath(string fileName)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_contentRootPath))
            candidates.Add(Path.Combine(_contentRootPath, "wwwroot", "images", fileName));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "wwwroot", "images", fileName));
        candidates.Add(Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "wwwroot", "images", fileName)));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private string BuildOtpEmailText(string code, bool isPasswordReset)
    {
        var heading = isPasswordReset ? "Password reset code" : "Email verification code";
        var action = isPasswordReset
            ? "reset your password"
            : "complete your registration";

        return $"""
            Madison88 Time & Motion Study System
            {heading}

            Your one-time code is: {code}

            Enter this code to {action}. The code is valid for {_otp.CodeLifetimeMinutes} minutes only and can be used once.

            Security reminder: Never share this code with anyone. Madison88 staff will never ask you for it.
            If you did not request this code, you can safely ignore this email.

            This email was automatically generated by the Madison88 Time & Motion Study System. Please do not reply.
            """;
    }

    private string BuildOtpEmailHtml(string code, bool isPasswordReset)
    {
        var heading = isPasswordReset ? "Reset your password" : "Verify your email address";
        var intro = isPasswordReset
            ? "We received a request to reset the password for your Madison88 Time &amp; Motion Study System account. Use the verification code below to continue."
            : "Thank you for registering with the Madison88 Time &amp; Motion Study System. Use the verification code below to confirm your email address and complete your registration.";
        var action = isPasswordReset ? "reset your password" : "complete your registration";
        var preheader = isPasswordReset
            ? $"Your password reset code is {code}. It is valid for {_otp.CodeLifetimeMinutes} minutes."
            : $"Your verification code is {code}. It is valid for {_otp.CodeLifetimeMinutes} minutes.";
        var year = DateTime.UtcNow.Year;

        return $$"""
            <!DOCTYPE html>
            <html lang="en" xmlns="http://www.w3.org/1999/xhtml">
            <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            <meta http-equiv="X-UA-Compatible" content="IE=edge" />
            <meta name="x-apple-disable-message-reformatting" />
            <meta name="color-scheme" content="dark" />
            <meta name="supported-color-schemes" content="dark" />
            <title>Madison88 - Time &amp; Motion Study OTP</title>
            <!--[if mso]>
            <style type="text/css">
            body, table, td, p, div, a { font-family: Arial, Helvetica, sans-serif !important; }
            .otp-code { font-family: Arial, Helvetica, sans-serif !important; }
            </style>
            <![endif]-->
            <style type="text/css">
            body { margin: 0; padding: 0; width: 100% !important; -webkit-text-size-adjust: 100%; -ms-text-size-adjust: 100%; -webkit-color-adjust: exact; color-adjust: exact; background-color: #3c434a !important; color: #f2f4f6 !important; }
            table { border-collapse: collapse; mso-table-lspace: 0pt; mso-table-rspace: 0pt; }
            img { -ms-interpolation-mode: bicubic; border: 0; outline: none; text-decoration: none; }
            .email-logo { display: block; width: 210px; max-width: 100%; height: auto; border: 0; }
            .email-bg { background-color: #3c434a !important; }
            .email-card { background-color: #272727 !important; border-color: #3a4b5b !important; }
            .email-heading { color: #f2f4f6 !important; }
            .email-copy { color: #f0f2f4 !important; }
            .email-muted { color: #b8c4ce !important; }
            .email-code-panel { background-color: #333f4a !important; border-color: #7c8fa0 !important; }
            .email-code-label, .email-code-validity { color: #d6e4f2 !important; }
            .email-code, .email-code-validity strong { color: #c4dcff !important; }
            .email-reminder { background-color: #5b5545 !important; border-left-color: #f0a900 !important; color: #f7dfae !important; }
            .email-reminder strong { color: #ffd36f !important; }
            .email-footer { background-color: #30383f !important; border-top-color: #52606b !important; }
            .email-footer-copy { color: #c2ccd5 !important; }
            .email-footer-copyright { color: #aab6c0 !important; }
            @media only screen and (max-width: 620px) {
              .wrap { padding: 16px 10px !important; }
              .card-body { padding: 24px 20px 4px 20px !important; }
              .card-foot { padding: 0 20px 24px 20px !important; }
              .foot-cell { padding: 16px 20px !important; }
              .email-logo { width: 190px !important; }
              .otp-code { font-size: 32px !important; letter-spacing: 7px !important; }
              .otp-cell { padding: 20px 12px 16px 12px !important; }
              .heading { font-size: 20px !important; }
            }
            </style>
            </head>
            <body class="body" style="margin:0;padding:0;background-color:#3c434a;color:#f2f4f6;-webkit-color-adjust:exact;color-adjust:exact;">
            <div style="display:none;font-size:1px;line-height:1px;max-height:0;max-width:0;opacity:0;overflow:hidden;mso-hide:all;">{{preheader}}</div>
            <table role="presentation" border="0" cellpadding="0" cellspacing="0" width="100%" class="email-bg" bgcolor="#3c434a" style="background-color:#3c434a;">
            <tr>
            <td class="wrap" align="center" style="padding:10px 10px;">
            <table role="presentation" border="0" cellpadding="0" cellspacing="0" width="100%" class="email-card" bgcolor="#272727" style="max-width:480px;width:100%;background-color:#272727;border:1px solid #3a4b5b;border-radius:8px;overflow:hidden;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;">
            <tr><td bgcolor="#0b4f8a" style="height:3px;background-color:#0b4f8a;font-size:0;line-height:0;">&nbsp;</td></tr>
            <tr>
            <td align="center" style="padding:28px 24px 12px 24px;">
            <!--[if mso]>
            <table role="presentation" border="0" cellpadding="0" cellspacing="0" width="230" style="width:230px;max-width:100%;">
            <tr>
            <td align="center" style="border:2px solid #f2f4f6;border-radius:18px;padding:5px 10px 2px 10px;">
            <div style="font-family:'Segoe UI Light','Segoe UI',Arial,Helvetica,sans-serif;font-size:31px;line-height:1;letter-spacing:-2px;font-weight:300;color:#f2f4f6;white-space:nowrap;text-align:left;">madison<span style="font-family:'Segoe UI',Arial,Helvetica,sans-serif;font-size:48px;line-height:.75;font-weight:700;letter-spacing:-3px;">88</span></div>
            <div style="border-top:1px solid #f2f4f6;margin-top:2px;padding-top:2px;font-family:'Segoe UI',Arial,Helvetica,sans-serif;font-size:8px;line-height:1.3;letter-spacing:1px;text-transform:uppercase;color:#f2f4f6;white-space:nowrap;text-align:right;">Business Solutions Asia, Inc.</div>
            </td>
            </tr>
            </table>
            <![endif]-->
            <!--[if !mso]><!-- -->
            <img src="cid:madison88-logo-white" alt="Madison88 Business Solutions Asia, Inc." class="email-logo" width="210" style="display:block;width:210px;max-width:100%;height:auto;border:0;" />
            <!--<![endif]-->
            </td>
            </tr>
            <tr>
            <td align="center" style="padding:0 24px 4px 24px;">
            <div class="email-muted" style="font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:11px;line-height:1.4;letter-spacing:1.8px;text-transform:uppercase;color:#b8c4ce;font-weight:600;">Time &amp; Motion Study System</div>
            </td>
            </tr>
            <tr>
            <td class="card-body" style="padding:26px 32px 4px 32px;">
            <h1 class="heading email-heading" style="margin:0 0 12px 0;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:22px;line-height:1.3;color:#f2f4f6;font-weight:600;">{{heading}}</h1>
            <p class="email-copy" style="margin:0 0 22px 0;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:15px;line-height:1.6;color:#f0f2f4;">{{intro}}</p>
            <table role="presentation" border="0" cellpadding="0" cellspacing="0" width="100%" class="email-code-panel" bgcolor="#333f4a" style="background-color:#333f4a;border:1px solid #7c8fa0;border-radius:8px;">
            <tr>
            <td class="otp-cell" align="center" style="padding:22px 16px 18px 16px;">
            <div class="email-code-label" style="font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:11px;line-height:1.4;letter-spacing:1.4px;text-transform:uppercase;color:#d6e4f2;font-weight:600;padding-bottom:12px;">Your verification code</div>
            <div class="otp-code email-code" style="font-family:'Courier New',Consolas,monospace;font-size:38px;line-height:1.1;font-weight:700;letter-spacing:10px;color:#c4dcff;">{{code}}</div>
            <div class="email-code-validity" style="font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:13px;line-height:1.5;color:#d6e4f2;padding-top:14px;">This code is valid for <strong style="color:#c4dcff;">{{_otp.CodeLifetimeMinutes}} minutes</strong> only</div>
            </td>
            </tr>
            </table>
            <p class="email-copy" style="margin:22px 0 0 0;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:14px;line-height:1.6;color:#f0f2f4;">Enter this code in the Madison88 Time &amp; Motion Study System to {{action}}. The code can be used only once.</p>
            <table role="presentation" border="0" cellpadding="0" cellspacing="0" width="100%" class="email-reminder" bgcolor="#5b5545" style="margin-top:20px;background-color:#5b5545;border-left:4px solid #f0a900;border-radius:6px;">
            <tr>
            <td class="email-reminder" bgcolor="#5b5545" style="padding:14px 16px;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:13px;line-height:1.6;color:#f7dfae;background-color:#5b5545;">
            <strong style="color:#ffd36f;">Security reminder:</strong> Never share this code with anyone. Madison88 staff will never ask you for it. If you did not request this code, you can safely ignore this email &mdash; no changes will be made to your account.
            </td>
            </tr>
            </table>
            </td>
            </tr>
            <tr>
            <td class="card-foot" style="padding:0 32px 26px 32px;"></td>
            </tr>
            <tr>
            <td class="foot-cell email-footer" bgcolor="#30383f" style="background-color:#30383f;border-top:1px solid #52606b;padding:18px 32px;">
            <p class="email-footer-copy" style="margin:0 0 5px 0;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:12px;line-height:1.5;color:#c2ccd5;">This email was automatically generated by the Madison88 Time &amp; Motion Study System. Please do not reply to this message.</p>
            <p class="email-footer-copyright" style="margin:0;font-family:'Segoe UI',Roboto,Helvetica,Arial,sans-serif;font-size:12px;line-height:1.5;color:#aab6c0;">&copy; {{year}} Madison88 Business Solutions Asia, Inc.</p>
            </td>
            </tr>
            </table>
            </td>
            </tr>
            </table>
            </body>
            </html>
            """;
    }

    private string HashCode(
        string purpose,
        string email,
        string code)
    {
        var key = Encoding.UTF8.GetBytes(_otp.SigningKey);
        var value = Encoding.UTF8.GetBytes($"{purpose}:{email}:{code}");

        return Convert.ToHexString(
            HMACSHA256.HashData(key, value));
    }

    private sealed class OtpState(string hash)
    {
        public string Hash { get; } = hash;
        public int Attempts { get; set; }
    }

    private sealed class PasswordResetTicketState(string email)
    {
        public string Email { get; } = email;
        public string? RecoveryAccessToken { get; set; }
    }
} 
