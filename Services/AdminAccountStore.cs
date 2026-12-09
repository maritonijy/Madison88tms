using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public sealed record AdminCreatedAccount(
    long Id,
    string Email,
    Guid? UserId,
    string Role,
    string Department,
    string CreatedBy,
    DateTimeOffset CreatedAt);

/// <summary>
/// Dedicated administrator table that records employee accounts provisioned from the
/// admin workspace. Kept separate from the employee form tables so administrator
/// activity has its own storage.
/// </summary>
public interface IAdminAccountStore
{
    bool IsConfigured { get; }
    bool IsAvailable { get; }
    string? ConfigurationWarning { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task RecordCreatedAccountAsync(
        string email,
        Guid? userId,
        string role,
        string department,
        Guid? createdByUserId,
        string createdByEmail,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AdminCreatedAccount>> ListCreatedAccountsAsync(
        int limit = 200,
        CancellationToken cancellationToken = default);
}

public sealed class AdminAccountStore : IAdminAccountStore
{
    private const string TableName = "public.admin_created_accounts";
    private static readonly TimeSpan InitializationRetryDelay = TimeSpan.FromMinutes(5);
    private readonly string _connectionString;
    private readonly SupabaseRestStore _rest;
    private readonly bool _useSupabase;
    private readonly ILogger<AdminAccountStore> _logger;
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private volatile bool _initialized;
    private DateTime _nextInitializationAttemptUtc = DateTime.MinValue;

    public AdminAccountStore(
        IConfiguration configuration,
        IOptions<SupabaseOptions> supabaseOptions,
        IHttpClientFactory httpFactory,
        ILogger<AdminAccountStore> logger)
    {
        _logger = logger;
        _rest = new SupabaseRestStore(httpFactory, supabaseOptions);
        var rawConnectionString = configuration["Admin:ConnectionString"]?.Trim() is { Length: > 0 } configured
            ? configured
            : configuration.GetConnectionString("DefaultConnection")?.Trim() ?? string.Empty;
        // The configured Supabase project is the system of record. Keep the
        // PostgreSQL connection only as a fallback for environments without
        // Supabase REST credentials, never as a competing data source.
        _connectionString = _rest.IsConfigured ? string.Empty : WithShortTimeouts(rawConnectionString);
        _useSupabase = _rest.IsConfigured;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_connectionString) || _rest.IsConfigured;

    public bool IsAvailable => _initialized;

    public string? ConfigurationWarning => IsConfigured
        ? null
        : "Administrator account records are not configured. Set Supabase:Url and Supabase:ServiceRoleKey (or a PostgreSQL ConnectionStrings:DefaultConnection).";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return;
        if (_initialized) return;
        if (DateTime.UtcNow < _nextInitializationAttemptUtc) return;

        await _initializeGate.WaitAsync(cancellationToken);
        try
        {
            if (_initialized) return;

            if (_useSupabase)
            {
                if (await _rest.PingAsync("admin_created_accounts", cancellationToken))
                {
                    _initialized = true;
                    _logger.LogInformation("Administrator account table is ready (Supabase).");
                }
                else
                {
                    _nextInitializationAttemptUtc = DateTime.UtcNow.Add(InitializationRetryDelay);
                    _logger.LogWarning(
                        "The administrator account table could not be reached through Supabase. Accounts can still be created; the record is skipped. Retrying in {Minutes} minutes.",
                        InitializationRetryDelay.TotalMinutes);
                }
                return;
            }

            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            foreach (var statement in new[]
            {
                $"""
                create table if not exists {TableName} (
                    id bigint generated always as identity primary key,
                    created_at timestamptz not null default now(),
                    email text not null,
                    user_id uuid null,
                    role text not null default '',
                    department text not null default '',
                    created_by_user_id uuid null,
                    created_by_email text not null default ''
                )
                """,
                $"create index if not exists ix_admin_created_accounts_created_at on {TableName} (created_at desc)",
                $"create index if not exists ix_admin_created_accounts_email on {TableName} (email)"
            })
            {
                await using var command = new NpgsqlCommand(statement, connection) { CommandTimeout = 10 };
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            _initialized = true;
            _logger.LogInformation("Administrator account table is ready.");
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException)
        {
            _nextInitializationAttemptUtc = DateTime.UtcNow.Add(InitializationRetryDelay);
            _logger.LogWarning(exception,
                "The administrator account table could not be initialized. Accounts can still be created; the record is skipped. Retrying in {Minutes} minutes.",
                InitializationRetryDelay.TotalMinutes);
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public async Task RecordCreatedAccountAsync(
        string email,
        Guid? userId,
        string role,
        string department,
        Guid? createdByUserId,
        string createdByEmail,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return;

        try
        {
            await InitializeAsync(cancellationToken);
            if (!_initialized) return;

            if (_useSupabase)
            {
                var payload = new Dictionary<string, object?>
                {
                    ["created_at"] = SupabaseRestStore.Iso(DateTimeOffset.UtcNow),
                    ["email"] = email.Trim().ToLowerInvariant(),
                    ["user_id"] = userId,
                    ["role"] = role,
                    ["department"] = department,
                    ["created_by_user_id"] = createdByUserId,
                    ["created_by_email"] = createdByEmail
                };
                using var restResponse = await _rest.SendAsync(
                    HttpMethod.Post, "admin_created_accounts", new[] { payload }, cancellationToken, "return=minimal");
                if (!restResponse.IsSuccessStatusCode)
                    throw new HttpRequestException($"Administrator account insert failed with status {(int)restResponse.StatusCode}.");
                return;
            }

            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"""
                insert into {TableName}
                    (created_at, email, user_id, role, department, created_by_user_id, created_by_email)
                values
                    (@created_at, @email, @user_id, @role, @department, @created_by_user_id, @created_by_email);
                """, connection);
            command.Parameters.AddWithValue("@created_at", DateTimeOffset.UtcNow);
            command.Parameters.AddWithValue("@email", email.Trim().ToLowerInvariant());
            command.Parameters.AddWithValue("@user_id", (object?)userId ?? DBNull.Value);
            command.Parameters.AddWithValue("@role", role);
            command.Parameters.AddWithValue("@department", department);
            command.Parameters.AddWithValue("@created_by_user_id", (object?)createdByUserId ?? DBNull.Value);
            command.Parameters.AddWithValue("@created_by_email", createdByEmail);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException or HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(exception, "An administrator-created account record could not be saved.");
        }
    }

    public async Task<IReadOnlyList<AdminCreatedAccount>> ListCreatedAccountsAsync(
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return [];

        await InitializeAsync(cancellationToken);
        if (!_initialized) return [];

        if (_useSupabase)
            return await ListCreatedAccountsFromSupabaseAsync(limit, cancellationToken);

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"""
                select id, email, user_id, role, department, created_by_email, created_at
                from {TableName}
                order by created_at desc, id desc
                limit @limit;
                """, connection);
            command.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 2000));

            var rows = new List<AdminCreatedAccount>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new AdminCreatedAccount(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc))));
            }

            return rows;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException)
        {
            _logger.LogWarning(exception, "Administrator-created account records could not be read.");
            return [];
        }
    }

    private async Task<IReadOnlyList<AdminCreatedAccount>> ListCreatedAccountsFromSupabaseAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _rest.SendAsync(
                HttpMethod.Get,
                $"admin_created_accounts?select=id,email,user_id,role,department,created_by_email,created_at&order=created_at.desc,id.desc&limit={Math.Clamp(limit, 1, 2000)}",
                null,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Administrator-created account records could not be read (status {Status}).", (int)response.StatusCode);
                return [];
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

            var rows = new List<AdminCreatedAccount>();
            foreach (var row in document.RootElement.EnumerateArray())
            {
                rows.Add(new AdminCreatedAccount(
                    row.TryGetProperty("id", out var id) && id.TryGetInt64(out var parsedId) ? parsedId : 0,
                    SupabaseRestStore.ReadString(row, "email"),
                    SupabaseRestStore.ReadGuid(row, "user_id"),
                    SupabaseRestStore.ReadString(row, "role"),
                    SupabaseRestStore.ReadString(row, "department"),
                    SupabaseRestStore.ReadString(row, "created_by_email"),
                    SupabaseRestStore.ReadTimestamp(row, "created_at")));
            }

            return rows;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.LogWarning(exception, "Administrator-created account records could not be read.");
            return [];
        }
    }

    private static string WithShortTimeouts(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return string.Empty;
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            if (builder.Timeout <= 0 || builder.Timeout > 5) builder.Timeout = 5;
            if (builder.CommandTimeout <= 0 || builder.CommandTimeout > 15) builder.CommandTimeout = 15;
            return builder.ConnectionString;
        }
        catch (ArgumentException)
        {
            return connectionString;
        }
    }
}
