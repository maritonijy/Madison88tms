using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public sealed class SupabaseAuthService(HttpClient http, IOptions<SupabaseOptions> options) : ISupabaseAuthService
{
    private readonly SupabaseOptions _settings = options.Value;

    public async Task<bool> AccountExistsAsync(string email, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        const int pageSize = 1000;
        var requestedEmail = email.Trim();

        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(new Uri(_settings.Url.TrimEnd('/') + "/"), $"auth/v1/admin/users?page={page}&per_page={pageSize}"));
            AddHeaders(request, _settings.ServiceRoleKey);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);

            var users = json.RootElement.ValueKind == JsonValueKind.Array
                ? json.RootElement
                : json.RootElement.TryGetProperty("users", out var userList) && userList.ValueKind == JsonValueKind.Array
                    ? userList
                    : throw new InvalidOperationException("Supabase returned an unexpected user-list response.");

            foreach (var user in users.EnumerateArray())
            {
                if (user.TryGetProperty("email", out var accountEmail)
                    && string.Equals(accountEmail.GetString(), requestedEmail, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (users.GetArrayLength() < pageSize)
                return false;
        }
    }

    public async Task<IReadOnlyList<SupabaseAccountRecord>> ListAccountsAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        const int pageSize = 1000;
        var accounts = new List<SupabaseAccountRecord>();

        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(new Uri(_settings.Url.TrimEnd('/') + "/"), $"auth/v1/admin/users?page={page}&per_page={pageSize}"));
            AddHeaders(request, _settings.ServiceRoleKey);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            var users = json.RootElement.ValueKind == JsonValueKind.Array
                ? json.RootElement
                : json.RootElement.TryGetProperty("users", out var userList) && userList.ValueKind == JsonValueKind.Array
                    ? userList
                    : throw new InvalidOperationException("Supabase returned an unexpected user-list response.");

            foreach (var user in users.EnumerateArray())
            {
                if (!user.TryGetProperty("id", out var idValue)
                    || !Guid.TryParse(idValue.GetString(), out var userId)
                    || !user.TryGetProperty("email", out var emailValue)
                    || string.IsNullOrWhiteSpace(emailValue.GetString()))
                    continue;

                var appMetadata = user.TryGetProperty("app_metadata", out var appMetadataValue)
                    && appMetadataValue.ValueKind == JsonValueKind.Object
                        ? appMetadataValue
                        : default;
                var userMetadata = user.TryGetProperty("user_metadata", out var userMetadataValue)
                    && userMetadataValue.ValueKind == JsonValueKind.Object
                        ? userMetadataValue
                        : default;
                var accountType = appMetadata.ValueKind == JsonValueKind.Object
                    && appMetadata.TryGetProperty("account_type", out var accountTypeValue)
                    && accountTypeValue.ValueKind == JsonValueKind.String
                        ? accountTypeValue.GetString()!.Trim()
                        : string.Empty;
                var department = appMetadata.ValueKind == JsonValueKind.Object
                    && appMetadata.TryGetProperty("department", out var trustedDepartmentValue)
                    && trustedDepartmentValue.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(trustedDepartmentValue.GetString())
                        ? trustedDepartmentValue.GetString()!.Trim()
                        : userMetadata.ValueKind == JsonValueKind.Object
                            && userMetadata.TryGetProperty("department", out var profileDepartmentValue)
                            && profileDepartmentValue.ValueKind == JsonValueKind.String
                                ? profileDepartmentValue.GetString()!.Trim()
                                : string.Empty;

                var bannedUntil = ReadTimestamp(user, "banned_until");
                accounts.Add(new SupabaseAccountRecord
                {
                    Id = userId,
                    Email = emailValue.GetString()!.Trim(),
                    AccountType = accountType,
                    Department = department,
                    FirstName = ReadMetadataString(userMetadata, "first_name"),
                    LastName = ReadMetadataString(userMetadata, "last_name"),
                    Position = ReadMetadataString(userMetadata, "position"),
                    IsActive = bannedUntil is null || bannedUntil <= DateTimeOffset.UtcNow,
                    CreatedAt = ReadTimestamp(user, "created_at"),
                    LastSignInAt = ReadTimestamp(user, "last_sign_in_at")
                });
            }

            if (users.GetArrayLength() < pageSize)
                return accounts;
            if (accounts.Count >= 50_000)
                throw new InvalidOperationException("The account directory contains too many users to load at once.");
        }
    }

    public async Task<int> NormalizeLegacyDepartmentAssignmentsAsync(CancellationToken cancellationToken = default)
    {
        var accounts = await ListAccountsAsync(cancellationToken);
        var normalizedCount = 0;
        foreach (var account in accounts)
        {
            if (!string.Equals(account.Department, "Logistic", StringComparison.OrdinalIgnoreCase)
                || account.AccountType is not ("Employee" or "Supervisor" or "Manager"))
                continue;

            // Preserve the account role, active/inactive state, profile details,
            // and password; only the legacy department label is changed.
            await UpdateManagedAccountAsync(
                account.Id,
                account.AccountType,
                "Logistics",
                account.Position,
                account.FirstName,
                account.LastName,
                account.IsActive,
                password: null,
                cancellationToken: cancellationToken);
            normalizedCount++;
        }

        return normalizedCount;
    }

    public async Task<string> EnsureAdministratorAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        var normalizedEmail = email.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Admin:Email and Admin:Password must both be set to create the administrator account.");

        var existing = (await ListAccountsAsync(cancellationToken))
            .FirstOrDefault(account => string.Equals(account.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            using var createRequest = CreateRequest(HttpMethod.Post, "/auth/v1/admin/users", new
            {
                email = normalizedEmail,
                password,
                email_confirm = true,
                app_metadata = new { account_type = "Admin" }
            }, _settings.ServiceRoleKey);
            using var createResponse = await http.SendAsync(createRequest, cancellationToken);
            await EnsureSuccessAsync(createResponse, cancellationToken);
            return "created";
        }

        if (string.Equals(existing.AccountType, "Admin", StringComparison.Ordinal))
            return "unchanged";

        // Promote the existing account to the bootstrap administrator and set the configured
        // password so the documented administrator credentials work immediately.
        using var promoteRequest = CreateRequest(
            HttpMethod.Put,
            $"/auth/v1/admin/users/{existing.Id}",
            new { password, app_metadata = new { account_type = "Admin" } },
            _settings.ServiceRoleKey);
        using var promoteResponse = await http.SendAsync(promoteRequest, cancellationToken);
        await EnsureSuccessAsync(promoteResponse, cancellationToken);
        return "promoted";
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetEmailsByUserIdsAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        var emails = new Dictionary<Guid, string>();
        var remainingIds = userIds.ToHashSet();
        if (remainingIds.Count == 0) return emails;

        const int pageSize = 1000;
        for (var page = 1; ; page++)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(new Uri(_settings.Url.TrimEnd('/') + "/"), $"auth/v1/admin/users?page={page}&per_page={pageSize}"));
            AddHeaders(request, _settings.ServiceRoleKey);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            using var json = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            var users = json.RootElement.ValueKind == JsonValueKind.Array
                ? json.RootElement
                : json.RootElement.TryGetProperty("users", out var userList) && userList.ValueKind == JsonValueKind.Array
                    ? userList
                    : throw new InvalidOperationException("Supabase returned an unexpected user-list response.");
            foreach (var user in users.EnumerateArray())
            {
                if (!user.TryGetProperty("id", out var userIdValue)
                    || !Guid.TryParse(userIdValue.GetString(), out var userId)
                    || !remainingIds.Contains(userId)
                    || !user.TryGetProperty("email", out var emailValue)
                    || string.IsNullOrWhiteSpace(emailValue.GetString()))
                    continue;
                emails[userId] = emailValue.GetString()!;
                remainingIds.Remove(userId);
            }

            if (remainingIds.Count == 0) return emails;
            if (users.GetArrayLength() < pageSize)
                throw new InvalidOperationException("Supabase could not resolve the registered email for every employee form owner.");
        }
    }

    public async Task<Guid> CreateAccountAsync(string email, string password, string role, string department, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();

        if (role is not ("Employee" or "Supervisor" or "Manager"))
            throw new ArgumentException("Choose Employee, Supervisor, or Manager.", nameof(role));
        if (!ValidationFormViewModel.DepartmentRoles.ContainsKey(department))
            throw new ArgumentException("Choose a valid department.", nameof(department));

        using var request = CreateRequest(HttpMethod.Post, "/auth/v1/admin/users", new
        {
            email,
            password,
            email_confirm = true,
            // Department used for authorization is written to app_metadata by the server.
            // Keep user_metadata.department for the employee/supervisor form profile.
            app_metadata = new { account_type = role, department },
            user_metadata = new { department }
        }, _settings.ServiceRoleKey);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        return json.RootElement.TryGetProperty("id", out var idValue)
            && Guid.TryParse(idValue.GetString(), out var createdUserId)
                ? createdUserId
                : Guid.Empty;
    }

    public async Task<Guid> CreateManagedAccountAsync(
        string email,
        string password,
        string role,
        string department,
        string position,
        string firstName,
        string lastName,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();

        if (role is not ("Employee" or "Supervisor" or "Manager"))
            throw new ArgumentException("Choose Employee, Supervisor, or Manager.", nameof(role));
        if (!ValidationFormViewModel.DepartmentRoles.ContainsKey(department))
            throw new ArgumentException("Choose a valid department.", nameof(department));

        using var request = CreateRequest(HttpMethod.Post, "/auth/v1/admin/users", new
        {
            email = email.Trim(),
            password,
            email_confirm = true,
            app_metadata = new { account_type = role, department },
            user_metadata = new
            {
                first_name = firstName.Trim(),
                last_name = lastName.Trim(),
                department,
                position = position.Trim()
            }
        }, _settings.ServiceRoleKey);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        return json.RootElement.TryGetProperty("id", out var idValue)
            && Guid.TryParse(idValue.GetString(), out var createdUserId)
                ? createdUserId
                : Guid.Empty;
    }

    public async Task UpdateManagedAccountAsync(
        Guid userId,
        string role,
        string department,
        string position,
        string firstName,
        string lastName,
        bool isActive,
        string? password,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();

        if (userId == Guid.Empty)
            throw new ArgumentException("Choose a valid account.", nameof(userId));
        if (role is not ("Employee" or "Supervisor" or "Manager"))
            throw new ArgumentException("Choose Employee, Supervisor, or Manager.", nameof(role));

        // Access is stored in Supabase Auth: the app_metadata blocks a disabled
        // account from signing in, and user_metadata keeps the profile fields used
        // by the employee and validation forms.
        var payload = new Dictionary<string, object?>
        {
            ["app_metadata"] = new { account_type = role, department },
            ["user_metadata"] = new
            {
                first_name = firstName.Trim(),
                last_name = lastName.Trim(),
                department,
                position = position.Trim()
            },
            ["ban_duration"] = isActive ? "none" : "876000h"
        };
        if (!string.IsNullOrWhiteSpace(password)) payload["password"] = password;

        using var request = CreateRequest(
            HttpMethod.Put, $"/auth/v1/admin/users/{userId}", payload, _settings.ServiceRoleKey);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task SyncEmployeeProfileAsync(
        Guid userId,
        string department,
        string position,
        string firstName,
        string lastName,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        if (userId == Guid.Empty) throw new ArgumentException("A valid employee account is required.", nameof(userId));

        using var request = CreateRequest(
            HttpMethod.Put,
            $"/auth/v1/admin/users/{userId}",
            new
            {
                user_metadata = new
                {
                    first_name = firstName.Trim(),
                    last_name = lastName.Trim(),
                    department = department.Trim(),
                    position = position.Trim()
                }
            },
            _settings.ServiceRoleKey);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<SupabaseAccountState?> GetAccountStateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        if (userId == Guid.Empty) return null;

        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            new Uri(new Uri(_settings.Url.TrimEnd('/') + "/"), $"auth/v1/admin/users/{userId}"));
        AddHeaders(request, _settings.ServiceRoleKey);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, cancellationToken);

        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        var user = json.RootElement;

        var appMetadata = user.TryGetProperty("app_metadata", out var appMetadataValue)
            && appMetadataValue.ValueKind == JsonValueKind.Object ? appMetadataValue : default;
        var userMetadata = user.TryGetProperty("user_metadata", out var userMetadataValue)
            && userMetadataValue.ValueKind == JsonValueKind.Object ? userMetadataValue : default;
        var bannedUntil = ReadTimestamp(user, "banned_until");
        return new SupabaseAccountState(
            userId,
            user.TryGetProperty("email", out var emailValue) ? emailValue.GetString() ?? string.Empty : string.Empty,
            ReadMetadataString(appMetadata, "account_type"),
            ReadMetadataString(appMetadata, "department"),
            ReadMetadataString(userMetadata, "first_name"),
            ReadMetadataString(userMetadata, "last_name"),
            ReadMetadataString(userMetadata, "position"),
            bannedUntil is null || bannedUntil <= DateTimeOffset.UtcNow);
    }

    private static string ReadMetadataString(JsonElement metadata, string name) =>
        metadata.ValueKind == JsonValueKind.Object
        && metadata.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    public async Task<SupabaseUserSession> SignInWithPasswordAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        using var response = await Request(HttpMethod.Post, "/auth/v1/token?grant_type=password", new { email, password }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var root = json.RootElement;
        var user = root.GetProperty("user");
        var accountType = user.TryGetProperty("app_metadata", out var appMetadata)
            && appMetadata.TryGetProperty("account_type", out var accountTypeValue)
            && accountTypeValue.ValueKind == JsonValueKind.String
            && accountTypeValue.GetString() is "Employee" or "Supervisor" or "Manager" or "Admin"
                ? accountTypeValue.GetString()!
                : string.Empty;
        var profileDepartment = user.TryGetProperty("user_metadata", out var userMetadata)
            && userMetadata.ValueKind == JsonValueKind.Object
            && userMetadata.TryGetProperty("department", out var profileDepartmentValue)
            && profileDepartmentValue.ValueKind == JsonValueKind.String
            && profileDepartmentValue.GetString() is { } selectedDepartment
            && !string.IsNullOrWhiteSpace(selectedDepartment)
                ? selectedDepartment.Trim()
                : string.Empty;
        var trustedDepartment = appMetadata.ValueKind == JsonValueKind.Object
            && appMetadata.TryGetProperty("department", out var departmentValue)
            && departmentValue.ValueKind == JsonValueKind.String
            && departmentValue.GetString() is { } configuredDepartment
            && !string.IsNullOrWhiteSpace(configuredDepartment)
                ? configuredDepartment.Trim()
                : string.Empty;
        // Older supervisor/manager accounts stored their registration department only in
        // user_metadata. Prefer the server-managed app_metadata assignment, then fall back
        // to the validated department on the authenticated account for these legacy users.
        var department = trustedDepartment.Length > 0
            ? trustedDepartment
            : accountType is "Supervisor" or "Manager" ? profileDepartment : string.Empty;
        return new SupabaseUserSession(
            user.GetProperty("id").GetGuid(),
            user.GetProperty("email").GetString() ?? email,
            root.GetProperty("access_token").GetString() ?? throw new InvalidOperationException("Supabase did not return an access token."),
            accountType,
            department,
            profileDepartment);
    }

    public async Task<string> GeneratePasswordRecoveryAccessTokenAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        EnsureServiceRoleConfigured();
        using var generateRequest = CreateRequest(
            HttpMethod.Post,
            "/auth/v1/admin/generate_link",
            new { type = "recovery", email = email.Trim() },
            _settings.ServiceRoleKey);
        using var generateResponse = await http.SendAsync(generateRequest, cancellationToken);
        await EnsureSuccessAsync(generateResponse, cancellationToken);
        using var generatedJson = await JsonDocument.ParseAsync(
            await generateResponse.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);

        var generated = generatedJson.RootElement;
        var tokenHash = generated.TryGetProperty("hashed_token", out var topLevelHash)
            ? topLevelHash.GetString()
            : generated.TryGetProperty("properties", out var properties)
                && properties.TryGetProperty("hashed_token", out var propertyHash)
                    ? propertyHash.GetString()
                    : null;
        if (string.IsNullOrWhiteSpace(tokenHash))
            throw new InvalidOperationException("Supabase did not return a recovery token hash.");

        using var verifyResponse = await Request(
            HttpMethod.Post,
            "/auth/v1/verify",
            new { token_hash = tokenHash, type = "recovery" },
            cancellationToken);
        await EnsureSuccessAsync(verifyResponse, cancellationToken);
        using var verifiedJson = await JsonDocument.ParseAsync(
            await verifyResponse.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        if (!verifiedJson.RootElement.TryGetProperty("access_token", out var accessToken)
            || accessToken.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(accessToken.GetString()))
            throw new InvalidOperationException("Supabase did not return a recovery access token.");

        return accessToken.GetString()!;
    }

    public async Task ResetPasswordWithAccessTokenAsync(string accessToken, string password, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        if (string.IsNullOrWhiteSpace(accessToken) || accessToken.Length > 4096)
            throw new ArgumentException("A valid recovery access token is required.", nameof(accessToken));

        await UpdatePasswordAsync(accessToken, password, cancellationToken);
    }

    private async Task UpdatePasswordAsync(string accessToken, string password, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Put, "/auth/v1/user", new { password }, _settings.AnonKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);

        using var json = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        var root = json.RootElement;
        if (!root.TryGetProperty("id", out var idValue)
            || idValue.ValueKind != JsonValueKind.String
            || !Guid.TryParse(idValue.GetString(), out var updatedUserId)
            || !root.TryGetProperty("email", out var emailValue)
            || emailValue.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(emailValue.GetString()))
        {
            throw new SupabasePasswordVerificationException("Supabase did not return the updated user's identity.");
        }

        SupabaseUserSession verifiedSession;
        try
        {
            verifiedSession = await SignInWithPasswordAsync(emailValue.GetString()!, password, cancellationToken);
        }
        catch (SupabaseAuthException exception)
        {
            throw new SupabasePasswordVerificationException(
                "Supabase accepted the password update, but sign-in with the new password failed.",
                exception);
        }

        if (verifiedSession.UserId != updatedUserId)
            throw new SupabasePasswordVerificationException(
                "The updated password was verified for a different Supabase user.");
    }

    private async Task<HttpResponseMessage> Request(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var request = CreateRequest(method, path, body, _settings.AnonKey);
        return await http.SendAsync(request, cancellationToken);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path, object body, string apiKey)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(_settings.Url.TrimEnd('/') + "/"), path.TrimStart('/')))
        {
            Content = JsonContent.Create(body)
        };
        AddHeaders(request, apiKey);
        return request;
    }

    private static void AddHeaders(HttpRequestMessage request, string apiKey)
    {
        request.Headers.Add("apikey", apiKey);
        // New Supabase publishable/secret keys are opaque sb_* API keys, not JWTs.
        // Sending them as Bearer credentials can make the gateway reject the request
        // as an invalid JWT. Keep the Bearer header only for legacy JWT keys.
        if (!apiKey.StartsWith("sb_", StringComparison.OrdinalIgnoreCase))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    private void EnsureServiceRoleConfigured()
    {
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey))
            throw new InvalidOperationException("Supabase account lookup is not configured. Set Supabase:ServiceRoleKey in user secrets or environment variables.");
    }

    private void EnsureConfigured()
    {
        if (!Uri.TryCreate(_settings.Url, UriKind.Absolute, out _) || string.IsNullOrWhiteSpace(_settings.AnonKey))
            throw new InvalidOperationException("Supabase is not configured. Set Supabase:Url and Supabase:AnonKey in user secrets or environment variables.");

        if (string.Equals(new Uri(_settings.Url).Host, "supabase.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Supabase:Url must be the project's API URL (https://<project-ref>.supabase.co), not the Supabase dashboard URL.");
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement user, string propertyName) =>
        user.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp)
            ? timestamp
            : null;

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var message = "Supabase rejected the request.";
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            foreach (var name in new[] { "message", "msg", "error_description", "error" })
            {
                if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    message = value.GetString()!;
                    break;
                }
            }
        }
        catch (JsonException)
        {
            // Keep the generic message if the provider did not return JSON.
        }

        throw new SupabaseAuthException(message, response.StatusCode);
    }
}
