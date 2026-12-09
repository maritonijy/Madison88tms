using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

/// <summary>
/// Thin PostgREST helper used by the administrator tables as the configured Supabase
/// project's system of record. Requests carry the service role key so server-side code
/// can read and write these tables regardless of row level security.
/// </summary>
public sealed class SupabaseRestStore(IHttpClientFactory httpFactory, IOptions<SupabaseOptions> options)
{
    private readonly SupabaseOptions _settings = options.Value;

    public bool IsConfigured =>
        Uri.TryCreate(_settings.Url, UriKind.Absolute, out _)
        && !string.IsNullOrWhiteSpace(_settings.ServiceRoleKey);

    public async Task<bool> PingAsync(string table, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return false;

        try
        {
            using var response = await SendAsync(HttpMethod.Get, $"{table}?select=id&limit=1", null, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string tableAndQuery,
        object? payload,
        CancellationToken cancellationToken,
        string? prefer = null)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(_settings.Url), $"/rest/v1/{tableAndQuery}"));
        request.Headers.Add("apikey", _settings.ServiceRoleKey);
        if (!_settings.ServiceRoleKey.StartsWith("sb_", StringComparison.OrdinalIgnoreCase))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ServiceRoleKey);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        if (!string.IsNullOrWhiteSpace(prefer)) request.Headers.TryAddWithoutValidation("Prefer", prefer);

        return httpFactory.CreateClient(nameof(SupabaseRestStore)).SendAsync(request, cancellationToken);
    }

    public static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

    public static DateTimeOffset ReadTimestamp(JsonElement row, string propertyName) =>
        row.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetDateTimeOffset()
            : DateTimeOffset.UtcNow;

    public static string ReadString(JsonElement row, string propertyName) =>
        row.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    public static Guid? ReadGuid(JsonElement row, string propertyName) =>
        row.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var parsed)
            ? parsed
            : null;

    public static bool ReadBoolean(JsonElement row, string propertyName) =>
        row.TryGetProperty(propertyName, out var value)
        && (value.ValueKind == JsonValueKind.True
            || (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed) && parsed));
}
