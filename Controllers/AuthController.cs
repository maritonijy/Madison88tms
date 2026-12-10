using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SupervisorValidation.Models;
using SupervisorValidation.Services;

namespace SupervisorValidation.Controllers;

[AllowAnonymous]
public sealed class AuthController(
    ISupabaseAuthService auth,
    IEmailVerificationService emailVerification,
    IAuditLogService auditLog,
    IUserSignupStore userSignupStore,
    IAdminSettingsStore adminSettings,
    IOptions<OtpOptions> otpOptions,
    ILogger<AuthController> logger) : Controller
{
    private const string PasswordResetTicketCookie = "Madison88.PasswordResetTicket";
    private readonly OtpOptions _otp = otpOptions.Value;

    [HttpGet("/access-denied", Name = "AccessDeniedPage")]
    public IActionResult AccessDenied()
    {
        ViewData["HasEmployeeFormsRole"] = User.HasClaim("account_type", "Supervisor")
            || User.HasClaim("account_type", "Manager");
        ViewData["HasEmployeeFormsDepartment"] = EmployeeFormsAuthorization.GetDepartment(User) is not null;
        return View();
    }

    [HttpGet("/login", Name = "LoginPage")]
    public IActionResult Landing([FromQuery] string? returnUrl) => View(new LoginViewModel { ReturnUrl = returnUrl });

    [HttpPost("/login")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Landing(LoginViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return View(model);

        SupabaseAccountRecord? account;
        try
        {
            account = (await auth.ListAccountsAsync(cancellationToken))
                .FirstOrDefault(candidate => string.Equals(candidate.Email, model.Email.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Supabase account lookup failed with HTTP status {StatusCode}.", exception.StatusCode);
            ModelState.AddModelError(string.Empty, "Could not connect to the authentication service. Please try again.");
            return View(model);
        }
        catch (HttpRequestException)
        {
            logger.LogWarning("Login account lookup could not reach Supabase.");
            ModelState.AddModelError(string.Empty, "Could not connect to the authentication service. Please try again.");
            return View(model);
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Login account lookup configuration is incomplete or invalid: {ConfigurationError}", exception.Message);
            ModelState.AddModelError(string.Empty, "Login is temporarily unavailable. Please try again later.");
            return View(model);
        }

        if (account is null)
        {
            await auditLog.RecordAsync(new AuditLogEvent(null, model.Email, string.Empty, string.Empty,
                "Authentication", "Sign-in", "Account", null, "Sign-in rejected: account not registered.", false), HttpContext);
            ModelState.AddModelError(string.Empty, "Account not registered in this form yet");
            return View(model);
        }

        if (!account.IsActive)
        {
            await auditLog.RecordAsync(new AuditLogEvent(account.Id, account.Email, account.AccountType, account.Department,
                "Authentication", "Sign-in", "Account", account.Id.ToString(), "Sign-in rejected: account is inactive.", false), HttpContext);
            ModelState.AddModelError(string.Empty, "Account inactive. Contact your administrator to restore access.");
            return View(model);
        }

        try
        {
            var session = await auth.SignInWithPasswordAsync(model.Email, model.Password, cancellationToken);
            if (session.AccountType is not ("Employee" or "Supervisor" or "Manager" or "Admin"))
            {
                logger.LogWarning("Sign-in was denied because the account has no recognized trusted account type.");
                await auditLog.RecordAsync(new AuditLogEvent(session.UserId, session.Email, session.AccountType, session.Department,
                    "Authentication", "Sign-in", "Account", session.UserId.ToString(), "Sign-in rejected: account type is not authorized.", false), HttpContext);
                ModelState.AddModelError(string.Empty, "This account is not configured for access. Contact an administrator.");
                return View(model);
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, session.UserId.ToString()),
                new(ClaimTypes.Email, session.Email),
                new("supabase_access_token", session.AccessToken),
                new("account_type", session.AccountType)
            };
            if (!string.IsNullOrWhiteSpace(session.Department))
                claims.Add(new Claim("department", session.Department));
            if (!string.IsNullOrWhiteSpace(session.ProfileDepartment))
                claims.Add(new Claim("profile_department", session.ProfileDepartment));
            await HttpContext.SignInAsync("SupervisorCookie", new ClaimsPrincipal(new ClaimsIdentity(claims, "SupervisorCookie")));
            await auditLog.RecordAsync(new AuditLogEvent(session.UserId, session.Email, session.AccountType, session.Department,
                "Authentication", "Sign-in", "Account", session.UserId.ToString(), "Signed in successfully.", true), HttpContext);
            if (IsAllowedReturnUrl(model.ReturnUrl, session.AccountType))
                return LocalRedirect(model.ReturnUrl!);
            return session.AccountType switch
            {
                "Employee" => RedirectToRoute("EmployeeFormPage"),
                "Manager" => RedirectToRoute("ManagerFormPage"),
                "Supervisor" => RedirectToRoute("SupervisorFormPage"),
                "Admin" => RedirectToRoute("AdminDashboardPage"),
                _ => Forbid()
            };
        }
        catch (SupabaseAuthException exception) when (IsInactiveLoginError(exception))
        {
            await auditLog.RecordAsync(new AuditLogEvent(account.Id, account.Email, account.AccountType, account.Department,
                "Authentication", "Sign-in", "Account", account.Id.ToString(), "Sign-in rejected: account is inactive.", false), HttpContext);
            ModelState.AddModelError(string.Empty, "Account inactive. Contact your administrator to restore access.");
            return View(model);
        }
        catch (SupabaseAuthException exception) when (exception.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized)
        {
            await auditLog.RecordAsync(new AuditLogEvent(null, model.Email, string.Empty, string.Empty,
                "Authentication", "Sign-in", "Account", null, "Sign-in rejected: incorrect email or password.", false), HttpContext);
            ModelState.AddModelError(string.Empty, "The email or password is incorrect.");
            return View(model);
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Supabase rejected login with HTTP status {StatusCode}.", exception.StatusCode);
            ModelState.AddModelError(string.Empty, "Could not connect to the authentication service. Please try again.");
            return View(model);
        }
        catch (HttpRequestException)
        {
            logger.LogWarning("Login request could not be completed by the Supabase authentication service.");
            ModelState.AddModelError(string.Empty, "Could not connect to the authentication service. Please try again.");
            return View(model);
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Login configuration is incomplete or invalid: {ConfigurationError}", exception.Message);
            ModelState.AddModelError(string.Empty, "Login is temporarily unavailable. Please try again later.");
            return View(model);
        }
    }

    [HttpGet("/forgotpassword", Name = "ForgotPasswordPage")]
    public IActionResult ForgotPassword() => View(new ForgotPasswordViewModel());

    [HttpPost("/forgotpassword", Name = "PasswordResetOtpRequest")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendPasswordResetOtp([FromForm] RegistrationCodeRequest model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { message = "Enter a valid email address." });

        try
        {
            var accountExists = await auth.AccountExistsAsync(model.Email, cancellationToken);
            if (!accountExists)
            {
                await auditLog.RecordAsync(new AuditLogEvent(null, model.Email, string.Empty, string.Empty,
                    "Authentication", "Password reset rejected", "Account", null,
                    "Password reset rejected: account not registered.", false), HttpContext);
                return NotFound(new { message = "Account not registered. No email was sent." });
            }

            await emailVerification.SendPasswordResetCodeAsync(model.Email, cancellationToken);
            await auditLog.RecordAsync(new AuditLogEvent(null, model.Email, string.Empty, string.Empty,
                "Account", "Password reset requested", "Account", null, "A password reset code was requested.", true), HttpContext);
            logger.LogInformation("Password reset OTP request processed.");
            return Ok(new
            {
                message = "Email sent. Check your inbox for your password reset code.",
                retryAfterSeconds = _otp.ResendCooldownSeconds
            });
        }
        catch (OtpRateLimitException exception)
        {
            logger.LogInformation("Password reset OTP request was rate limited.");
            return Ok(new
            {
                message = "Email sent. Check your inbox for your password reset code.",
                retryAfterSeconds = exception.RetryAfterSeconds
            });
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Supabase password recovery lookup failed with HTTP status {StatusCode}.", exception.StatusCode);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Password recovery is temporarily unavailable. Please try again later." });
        }
        catch (EmailDeliveryException exception)
        {
            logger.LogError(exception, "SMTP delivery of a password reset OTP failed.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = exception.Message, smtpStatus = exception.SmtpStatusCode });
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Password reset OTP request could not reach Supabase.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Password recovery is temporarily unavailable. Please try again later." });
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Password recovery configuration is incomplete or invalid: {ConfigurationError}", exception.Message);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Password recovery is temporarily unavailable. Please try again later." });
        }
    }

    [HttpPost("/forgotpassword/verify", Name = "PasswordResetOtpVerify")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> VerifyPasswordResetOtp([FromForm] PasswordResetOtpVerificationViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { message = "Enter a valid email address and six-digit OTP code." });

        string? resetTicket = null;
        try
        {
            var verification = await emailVerification.VerifyPasswordResetCodeAsync(model.Email, model.Code, cancellationToken);
            if (verification.Result != OtpVerificationResult.Verified || verification.ResetTicket is null)
            {
                logger.LogInformation("Password reset OTP verification failed with result {VerificationResult}.", verification.Result);
                return BadRequest(new { message = "The OTP is invalid or expired. Check the code or request a new OTP." });
            }

            resetTicket = verification.ResetTicket;
            var accessToken = await auth.GeneratePasswordRecoveryAccessTokenAsync(model.Email, cancellationToken);
            if (!emailVerification.SetPasswordResetAccessToken(resetTicket, accessToken))
                throw new InvalidOperationException("The verified password reset session expired before it could be completed.");

            Response.Cookies.Append(PasswordResetTicketCookie, resetTicket, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                IsEssential = true,
                MaxAge = TimeSpan.FromMinutes(_otp.CodeLifetimeMinutes),
                Path = "/"
            });
            logger.LogInformation("Password reset OTP was verified successfully.");
            return Ok(new { redirectUrl = Url.Action(nameof(ResetPassword), "Auth") });
        }
        catch (SupabaseAuthException exception)
        {
            emailVerification.RemovePasswordResetTicket(resetTicket);
            logger.LogWarning("Supabase could not start the verified password recovery session; HTTP status {StatusCode}.", exception.StatusCode);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Password recovery is temporarily unavailable. Please try again later." });
        }
        catch (HttpRequestException exception)
        {
            emailVerification.RemovePasswordResetTicket(resetTicket);
            logger.LogWarning(exception, "Password recovery verification could not reach Supabase.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Password recovery is temporarily unavailable. Please try again later." });
        }
        catch (InvalidOperationException exception)
        {
            emailVerification.RemovePasswordResetTicket(resetTicket);
            logger.LogError("Password recovery configuration is incomplete or invalid: {ConfigurationError}", exception.Message);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Password recovery is temporarily unavailable. Please try again later." });
        }
    }

    [HttpGet("/resetpassword", Name = "ResetPasswordPage")]
    public IActionResult ResetPassword()
    {
        SetPasswordResetSecurityHeaders();
        var ticketIsValid = emailVerification.HasValidPasswordResetTicket(Request.Cookies[PasswordResetTicketCookie]);
        ViewData["ResetTicketValid"] = ticketIsValid;
        if (!ticketIsValid)
            ViewData["ResetMessage"] = "Your verification has expired or is invalid. Request a new OTP to continue.";
        return View(new ResetPasswordViewModel());
    }

    [HttpPost("/resetpassword")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(ResetPasswordViewModel model, CancellationToken cancellationToken)
    {
        SetPasswordResetSecurityHeaders();
        var resetTicket = Request.Cookies[PasswordResetTicketCookie];
        var ticketIsValid = emailVerification.HasValidPasswordResetTicket(resetTicket);
        ViewData["ResetTicketValid"] = ticketIsValid;
        logger.LogInformation("Password reset submission received; recovery ticket valid: {TicketValid}.", ticketIsValid);
        if (!ticketIsValid)
            ViewData["ResetMessage"] = "Your verification has expired or is invalid. Request a new OTP to continue.";

        if (!ModelState.IsValid) return View(model);
        if (!ticketIsValid) return View(model);

        try
        {
            var recoveryAccessToken = emailVerification.ConsumePasswordResetAccessToken(resetTicket);
            if (string.IsNullOrWhiteSpace(recoveryAccessToken))
            {
                Response.Cookies.Delete(PasswordResetTicketCookie, new CookieOptions { Path = "/" });
                ViewData["ResetTicketValid"] = false;
                ViewData["ResetMessage"] = "Your verification has expired or was already used. Request a new OTP to continue.";
                return View(model);
            }
            await auth.ResetPasswordWithAccessTokenAsync(recoveryAccessToken, model.Password, cancellationToken);
            Response.Cookies.Delete(PasswordResetTicketCookie, new CookieOptions { Path = "/" });
            await auditLog.RecordAsync(new AuditLogEvent(null, string.Empty, string.Empty, string.Empty,
                "Account", "Password reset completed", "Account", null, "A verified password reset was completed.", true), HttpContext);
            logger.LogInformation("Password reset completed successfully.");
            TempData["AuthSuccess"] = "Your password has been changed. You can now log in.";
            return RedirectToRoute("LoginPage");
        }
        catch (SupabasePasswordVerificationException exception)
        {
            logger.LogWarning(exception, "Supabase accepted a password update, but sign-in with the new password could not be verified.");
            Response.Cookies.Delete(PasswordResetTicketCookie, new CookieOptions { Path = "/" });
            ViewData["ResetTicketValid"] = false;
            ViewData["ResetMessage"] = "Supabase accepted the password update, but we could not verify it. Try signing in with your new password; if it does not work, request a new OTP.";
            return View(model);
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogInformation("Supabase rejected a password reset with HTTP status {StatusCode}.", exception.StatusCode);
            Response.Cookies.Delete(PasswordResetTicketCookie, new CookieOptions { Path = "/" });
            ViewData["ResetTicketValid"] = false;
            ViewData["ResetMessage"] = "The password could not be changed. Request a new OTP and try again.";
            return View(model);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Password reset request could not reach Supabase.");
            Response.Cookies.Delete(PasswordResetTicketCookie, new CookieOptions { Path = "/" });
            ViewData["ResetTicketValid"] = false;
            ViewData["ResetMessage"] = "The password could not be changed. Request a new OTP and try again.";
            return View(model);
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Password reset configuration is incomplete or invalid: {ConfigurationError}", exception.Message);
            Response.Cookies.Delete(PasswordResetTicketCookie, new CookieOptions { Path = "/" });
            ViewData["ResetTicketValid"] = false;
            ViewData["ResetMessage"] = "Password recovery is temporarily unavailable. Request a new OTP and try again.";
            return View(model);
        }
    }

    [HttpGet("/registration", Name = "RegistrationPage")]
    public IActionResult Register() => View(new RegistrationViewModel());

    [HttpPost("/registration/check-email", Name = "RegistrationEmailCheck")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckRegistrationEmail([FromForm] RegistrationCodeRequest model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { message = "Enter a valid email address." });

        if (!await IsAcceptedEmailAsync(model.Email, cancellationToken))
            return BadRequest(new { message = AcceptedEmailMessage });

        try
        {
            var exists = await auth.AccountExistsAsync(model.Email, cancellationToken);
            return Ok(new
            {
                exists,
                message = exists ? "An account with this email is already registered." : string.Empty
            });
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Registration email lookup failed with HTTP status {StatusCode}.", exception.StatusCode);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Could not check this email right now. Please try again." });
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Could not check this email right now. Please try again." });
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Registration email lookup configuration is incomplete or invalid: {ConfigurationError}", exception.Message);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "Email validation is temporarily unavailable." });
        }
    }

    [HttpPost("/registration/send-code", Name = "RegistrationCodeSend")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendRegistrationCode([FromForm] RegistrationCodeRequest model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { message = "Enter a valid email address before requesting a code." });

        if (!await IsAcceptedEmailAsync(model.Email, cancellationToken))
            return BadRequest(new { message = AcceptedEmailMessage });

        try
        {
            if (await auth.AccountExistsAsync(model.Email, cancellationToken))
                return Conflict(new { message = "An account with this email is already registered." });

            await emailVerification.SendCodeAsync(model.Email, cancellationToken);
            return Ok(new { message = "A verification code has been sent to your email address.", retryAfterSeconds = 60 });
        }
        catch (OtpRateLimitException exception)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { message = exception.Message, retryAfterSeconds = exception.RetryAfterSeconds });
        }
        catch (InvalidOperationException exception)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = exception.Message });
        }
        catch (EmailDeliveryException exception)
        {
            logger.LogError(exception, "SMTP delivery of a registration verification code failed.");
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = exception.Message, smtpStatus = exception.SmtpStatusCode.ToString() });
        }
        catch (HttpRequestException)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new { message = "The verification email could not be delivered. Please try again later." });
        }
    }

    [HttpPost("/registration")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegistrationViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid) return View(model);

        if (!await IsAcceptedEmailAsync(model.Email, cancellationToken))
        {
            ModelState.AddModelError(nameof(model.Email), AcceptedEmailMessage);
            return View(model);
        }

        try
        {
            if (await auth.AccountExistsAsync(model.Email, cancellationToken))
            {
                ModelState.AddModelError(nameof(model.Email), "An account with this email is already registered.");
                return View(model);
            }

            var result = await emailVerification.VerifyCodeAsync(model.Email, model.Code, cancellationToken);
            if (result != OtpVerificationResult.Verified)
            {
                var message = result switch
                {
                    OtpVerificationResult.AttemptsExceeded => "Too many incorrect attempts. Request a new verification code.",
                    OtpVerificationResult.NotFoundOrExpired => "The verification code is missing or expired. Request a new code.",
                    _ => "The verification code is incorrect. Check the code and try again."
                };
                ModelState.AddModelError(nameof(model.Code), message);
                return View(model);
            }

            var userId = await auth.CreateAccountAsync(model.Email, model.Password, model.Role, model.Department, cancellationToken);
            await userSignupStore.RecordSignupAsync(
                model.Email,
                model.Role,
                model.Department,
                "self-service",
                userId,
                null,
                null,
                cancellationToken);
            await auditLog.RecordAsync(new AuditLogEvent(null, model.Email, model.Role, model.Department,
                "Account", "Registration completed", "Account", null, "A new account was registered with a verified email.", true), HttpContext);
            TempData["AuthSuccess"] = "Your account has been created. You can now log in.";
            return RedirectToRoute("LoginPage");
        }
        catch (SupabaseAuthException exception)
        {
            ModelState.AddModelError(string.Empty, $"The account could not be created: {exception.Message}");
            return View(model);
        }
        catch (HttpRequestException)
        {
            ModelState.AddModelError(string.Empty, "Could not connect to the account service. Request a new code and try again.");
            return View(model);
        }
        catch (InvalidOperationException exception)
        {
            ModelState.AddModelError(string.Empty, exception.Message);
            return View(model);
        }
    }

    [HttpPost("/logout", Name = "LogoutPage")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await auditLog.RecordAsync(new AuditLogEvent(
            Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : null,
            User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
            User.FindFirstValue("account_type") ?? string.Empty,
            User.FindFirstValue("department") ?? User.FindFirstValue("profile_department") ?? string.Empty,
            "Authentication", "Sign-out", "Account", null, "Signed out.", true), HttpContext);
        await HttpContext.SignOutAsync("SupervisorCookie");
        return RedirectToRoute("LoginPage");
    }

    private void SetPasswordResetSecurityHeaders()
    {
        Response.Headers["Cache-Control"] = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private const string AcceptedEmailMessage =
        "This email domain is not accepted. Use your company email address or contact your administrator.";

    private async Task<bool> IsAcceptedEmailAsync(string email, CancellationToken cancellationToken)
    {
        var configuredPatterns = (await adminSettings.GetAsync(cancellationToken)).AcceptedEmailDomains;
        var normalizedEmail = email.Trim();
        return configuredPatterns.Any(pattern => MatchesAcceptedEmailPattern(normalizedEmail, pattern));
    }

    private static bool MatchesAcceptedEmailPattern(string email, string pattern)
    {
        var normalizedEmail = email.Trim();
        var normalizedPattern = pattern.Trim();
        if (normalizedEmail.Length == 0 || normalizedPattern.Length == 0) return false;

        if (normalizedPattern.StartsWith('@') || normalizedPattern.StartsWith('.'))
            return normalizedEmail.EndsWith(normalizedPattern, StringComparison.OrdinalIgnoreCase);

        if (normalizedPattern.Contains('@'))
            return normalizedEmail.Equals(normalizedPattern, StringComparison.OrdinalIgnoreCase);

        return normalizedEmail.EndsWith($"@{normalizedPattern}", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInactiveLoginError(SupabaseAuthException exception) =>
        exception.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Unauthorized
        && (exception.Message.Contains("banned", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("inactive", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase));

    private bool IsAllowedReturnUrl(string? returnUrl, string accountType)    {        if (string.IsNullOrWhiteSpace(returnUrl) || !Url.IsLocalUrl(returnUrl))            return false;        var path = returnUrl.Split('?', '#')[0];        return accountType switch        {            "Employee" => path.Equals("/employeeform", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/myforms", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/formdetails", StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith("/editform/", StringComparison.OrdinalIgnoreCase),
            "Supervisor" or "Manager" => path.Equals("/supervisorform", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/managerform", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/myforms", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/employeeforms", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/employeeforms-pdf", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/employeeforms-excel", StringComparison.OrdinalIgnoreCase)
                        || path.Equals("/formdetails", StringComparison.OrdinalIgnoreCase)
                        || path.StartsWith("/editform/", StringComparison.OrdinalIgnoreCase),
            "Admin" => path.Equals("/admin", StringComparison.OrdinalIgnoreCase),
            _ => false        };    }
}

public sealed class RegistrationCodeRequest
{
    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.EmailAddress]
    [System.ComponentModel.DataAnnotations.StringLength(254)]
    public string Email { get; set; } = string.Empty;
}