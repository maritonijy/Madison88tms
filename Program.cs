using SupervisorValidation.Models;
using SupervisorValidation.Services;
using SupervisorValidation.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// The Windows Event Log provider can throw when the local developer account cannot
// write to the .NET Runtime source. Keep startup diagnostics on the console instead
// of allowing a logging warning to terminate dotnet watch.
if (OperatingSystem.IsWindows())
{
    builder.Logging.AddFilter<Microsoft.Extensions.Logging.EventLog.EventLogLoggerProvider>(_ => false);
}

builder.Services.Configure<EmailSettings>(
    builder.Configuration.GetSection("EmailSettings"));

builder.Services.AddScoped<IEmailVerificationService>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var cache = sp.GetRequiredService<IMemoryCache>();
    var emailOptions = sp.GetRequiredService<IOptions<EmailSettings>>();
    var otpOptions = sp.GetRequiredService<IOptions<OtpOptions>>();
    var environment = sp.GetRequiredService<IHostEnvironment>();
    return new EmailVerificationService(cache, emailOptions, otpOptions, config, environment.ContentRootPath);
});

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection")));

// Add services to the container.
builder.Services.AddControllersWithViews();

builder.Services.Configure<SupabaseOptions>(
    builder.Configuration.GetSection("Supabase"));

builder.Services.Configure<OtpOptions>(builder.Configuration.GetSection("Otp"));
builder.Services.AddMemoryCache();
builder.Services.AddRateLimiter(options =>
{
    // Limits repeated dynamic page requests from one client address.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    // Apply this only to explicit account and completed-form actions. Draft autosave
    // is intentionally excluded so normal typing does not consume the form quota.
    options.AddPolicy("form-actions", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 15,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("otp", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("password-recovery-request", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("password-reset", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        var httpContext = context.HttpContext;
        var response = httpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        response.Headers["Retry-After"] = "60";

        var isOtpRequest = httpContext.Request.Path.Equals("/Auth/SendRegistrationCode", StringComparison.OrdinalIgnoreCase);
        var acceptsJson = httpContext.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true
            || httpContext.Request.Headers["Accept"].ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);

        if (isOtpRequest || acceptsJson)
        {
            response.ContentType = "application/json";
            await response.WriteAsJsonAsync(
                new { message = "Too many requests. Please wait a minute and try again.", retryAfterSeconds = 60 },
                cancellationToken);
            return;
        }

        response.ContentType = "text/html; charset=utf-8";
        await response.WriteAsync(
            "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>Too many requests</title><body style=\"font:16px Segoe UI,Arial,sans-serif;max-width:640px;margin:12vh auto;padding:24px;color:#18344d\"><h1>Please wait a moment</h1><p>Too many requests were made from this connection. Wait about a minute, then refresh and try again.</p></body></html>",
            cancellationToken);
    };
});
builder.Services.AddHttpClient(nameof(SupabaseRestStore), client =>
{
    // A failed reporting/audit dependency must not leave the admin page waiting
    // for the default long HttpClient timeout.
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<ISupabaseAuthService, SupabaseAuthService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient<IValidationSubmissionService, SupabaseValidationSubmissionService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddScoped<IAuditLogService, AuditLogService>();
builder.Services.AddScoped<IAdminAccountStore, AdminAccountStore>();
builder.Services.AddScoped<IAccountAccessGuard, AccountAccessGuard>();
builder.Services.AddSingleton<IAdminSettingsStore, AdminSettingsStore>();
builder.Services.AddScoped<IUserSignupStore, UserSignupStore>();
builder.Services.AddHostedService<AdminAccountBootstrapService>();
builder.Services.AddHostedService<AdminSettingsBootstrapService>();
builder.Services.AddAuthentication("SupervisorCookie")
    .AddCookie("SupervisorCookie", options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/access-denied";
        options.Cookie.Name = "SupervisorValidation.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(1);
        // A deactivated account loses access immediately: the cookie is rejected
        // as soon as the account no longer reports as active in Supabase Auth.
        options.Events = new Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var identifier = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (!Guid.TryParse(identifier, out var userId)) return;

                var guard = context.HttpContext.RequestServices.GetRequiredService<IAccountAccessGuard>();
                if (await guard.IsActiveAsync(userId, context.HttpContext.RequestAborted)) return;

                context.RejectPrincipal();
                await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(context.HttpContext, "SupervisorCookie");
            }
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("SupervisorOnly", policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context =>
            context.User.HasClaim("account_type", "Supervisor") || context.User.HasClaim("account_type", "Manager")));
    options.AddPolicy("EmployeeFormsAccess", policy =>
        policy.RequireAuthenticatedUser().RequireAssertion(context => EmployeeFormsAuthorization.CanAccess(context.User)));
    options.AddPolicy("EmployeeOnly", policy =>
        policy.RequireAuthenticatedUser().RequireClaim("account_type", "Employee"));
    options.AddPolicy("AdminOnly", policy =>
        policy.RequireAuthenticatedUser().RequireClaim("account_type", "Admin"));
});

var app = builder.Build();

// Safe startup diagnostic: reports which OTP mail provider is selected and whether its
// credentials were actually loaded, without printing any secret value.
app.Logger.LogInformation(
    "OTP email provider setting: {Provider}; Brevo credentials loaded: {BrevoReady}; EmailSettings mailbox loaded: {MailboxReady}",
    string.IsNullOrWhiteSpace(builder.Configuration["Email:Provider"]) ? "auto" : builder.Configuration["Email:Provider"],
    !string.IsNullOrWhiteSpace(builder.Configuration["Brevo:SmtpEmail"])
        && !string.IsNullOrWhiteSpace(builder.Configuration["Brevo:SmtpPassword"]),
    !string.IsNullOrWhiteSpace(builder.Configuration["EmailSettings:Email"])
        && !string.IsNullOrWhiteSpace(builder.Configuration["EmailSettings:Password"]));
app.Logger.LogInformation(
    "Supabase data source: {SupabaseUrl}; REST credentials loaded: {SupabaseReady}",
    builder.Configuration["Supabase:Url"] ?? "(not configured)",
    !string.IsNullOrWhiteSpace(builder.Configuration["Supabase:AnonKey"])
        && !string.IsNullOrWhiteSpace(builder.Configuration["Supabase:ServiceRoleKey"]));


// Configure the HTTP request pipeline.
// Audit storage is created on demand, but initialize it at startup so configuration
// problems are visible in the host log before users start working.
using (var startupScope = app.Services.CreateScope())
{
    var audit = startupScope.ServiceProvider.GetRequiredService<IAuditLogService>();
    if (audit.ConfigurationWarning is { } auditWarning)
        app.Logger.LogWarning("{AuditWarning}", auditWarning);
    else
        await audit.InitializeAsync();

    var adminAccounts = startupScope.ServiceProvider.GetRequiredService<IAdminAccountStore>();
    if (adminAccounts.ConfigurationWarning is { } adminWarning)
        app.Logger.LogWarning("{AdminTableWarning}", adminWarning);
    else
        await adminAccounts.InitializeAsync();

    var userSignups = startupScope.ServiceProvider.GetRequiredService<IUserSignupStore>();
    if (userSignups.ConfigurationWarning is { } userSignupWarning)
        app.Logger.LogWarning("{UserSignupWarning}", userSignupWarning);
    else
        await userSignups.InitializeAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Auth}/{action=Landing}/{id?}")
    .WithStaticAssets();

app.Run();