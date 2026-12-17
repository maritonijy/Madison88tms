using System.Text.Json;
using SupervisorValidation.Models;
using SupervisorValidation.Services;
using SupervisorValidation.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Keep the local development cookie and anti-forgery keys in a project-owned
// directory. This avoids unreadable DPAPI keys when dotnet watch is restarted
// under a different process identity, which otherwise makes every protected
// form POST fail with HTTP 400.
var dataProtectionPath = builder.Configuration["DataProtection:KeysPath"];
if (string.IsNullOrWhiteSpace(dataProtectionPath) && builder.Environment.IsDevelopment())
    dataProtectionPath = Path.Combine(builder.Environment.ContentRootPath, ".data-protection-keys");
if (!string.IsNullOrWhiteSpace(dataProtectionPath))
{
    Directory.CreateDirectory(dataProtectionPath);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath))
        .SetApplicationName("Madison88tms");
}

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
        // Keep the authentication ticket valid for the lifetime of the browser
        // session. The cookie is intentionally non-persistent, so closing the
        // browser still signs the user out without an idle/session timeout.
        // A deactivated account loses access immediately: the cookie is rejected
        // as soon as the account no longer reports as active in Supabase Auth.
        options.Events = new Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationEvents
        {
            OnSigningIn = context =>
            {
                context.Properties.ExpiresUtc = DateTimeOffset.MaxValue;
                return Task.CompletedTask;
            },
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

    var auth = startupScope.ServiceProvider.GetRequiredService<ISupabaseAuthService>();
    try
    {
        var normalizedAccountCount = await auth.NormalizeLegacyDepartmentAssignmentsAsync();
        app.Logger.LogInformation("Legacy account departments normalized: {NormalizedCount} account(s).", normalizedAccountCount);
    }
    catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
    {
        app.Logger.LogWarning(exception, "Legacy account departments could not be normalized at startup. Account roles and permissions were not changed.");
    }

    var submissions = startupScope.ServiceProvider.GetRequiredService<IValidationSubmissionService>();
    try
    {
        var normalizedCount = await submissions.NormalizeExistingTimeValuesAsync();
        app.Logger.LogInformation("Existing form time data normalized: {NormalizedCount} record(s).", normalizedCount);

        var normalizedDepartmentCount = await submissions.NormalizeExistingDepartmentValuesAsync();
        app.Logger.LogInformation("Existing form department data normalized: {NormalizedCount} record(s).", normalizedDepartmentCount);
    }
    catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
    {
        app.Logger.LogWarning(exception, "Existing form data could not be normalized at startup. New and displayed values remain protected by the form conversion logic.");
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Auth}/{action=Landing}/{id?}")
    .WithStaticAssets();

app.Run();