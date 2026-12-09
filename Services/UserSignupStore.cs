using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

/// <summary>
/// Dedicated table that records user‑initiated sign‑ups (not admin‑created).
/// Kept separate so administrator activity does not mix with organic growth.
/// </summary>
public interface IUserSignupStore
{
    bool IsConfigured { get; }
    bool IsAvailable { get; }
    string? ConfigurationWarning { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task RecordSignupAsync(
        string email,
        string role,
        string department,
        string signupSource,
        Guid? userId,
        Guid? invitedByUserId,
        string? notes,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(string Email, string Role, string Department, string SignupSource, DateTimeOffset CreatedAt)>> ListSignupsAsync(
        int limit = 200,
        CancellationToken cancellationToken = default);
}

public sealed class UserSignupStore : IUserSignupStore
{
    private const string TableName = "public.user_signups";
    private static readonly TimeSpan InitializationRetryDelay = TimeSpan.FromMinutes(5);
    private readonly string _connectionString;
    private readonly SupabaseRestStore _rest;
    private readonly bool _useSupabase;
    private readonly ILogger<UserSignupStore> _logger;
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private volatile bool _initialized;
    private DateTime _nextInitializationAttemptUtc = DateTime.MinValue;

    public UserSignupStore(
        IConfiguration configuration,
        IOptions<SupabaseOptions> supabaseOptions,
        IHttpClientFactory httpFactory,
        ILogger<UserSignupStore> logger)
    {
        _logger = logger;
        _rest = new SupabaseRestStore(httpFactory, supabaseOptions);
        var rawConnectionString = configuration["UserSignups:ConnectionString"]?.Trim() is { Length: > 0 } configured
            ? configured
            : configuration.GetConnectionString("DefaultConnection")?.Trim() ?? string.Empty;
        // Keep sign-up records in the configured Supabase project whenever its
        // REST credentials are available; PostgreSQL is only a fallback.
        _connectionString = _rest.IsConfigured ? string.Empty : WithShortTimeouts(rawConnectionString);
        _useSupabase = _rest.IsConfigured;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_connectionString) || _rest.IsConfigured;

    public bool IsAvailable => _initialized;

    public string? ConfigurationWarning => IsConfigured
        ? null
        : "User sign‑up records are not configured. Set Supabase:Url and Supabase:ServiceRoleKey (or a PostgreSQL ConnectionStrings:DefaultConnection).";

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
                if (await _rest.PingAsync("user_signups", cancellationToken))
                {
                    _initialized = true;
                    _logger.LogInformation("User sign‑up table is ready (Supabase).");
                }
                else
                {
                    _nextInitializationAttemptUtc = DateTime.UtcNow.Add(InitializationRetryDelay);
                    _logger.LogWarning(
                        "The user sign‑up table could not be reached through Supabase. Sign‑ups can still be recorded; the record is skipped. Retrying in {Minutes} minutes.",
                        InitializationRetryDelay.TotalMinutes);
                }
                return;
            }

            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            foreach (var statement in new[]
            {
                @"create table if not exists " + TableName + @"
                    (
                        id bigint generated always as identity primary key,
                        created_at timestamptz not null default now(),
                        user_id uuid not null,
                        email text not null,
                        signup_source text not null default 'self-service',
                        onboarding_status text not null default 'pending',
                        role text not null default 'Employee',
                        department text not null default '',
                        invited_by_user_id uuid null,
                        notes text null default null
                    )",
                "create index if not exists ix_user_signups_created_at on " + TableName + " (created_at desc)",
                "create index if not exists ix_user_signups_user_id on " + TableName + " (user_id)",
                "create index if not exists ix_user_signups_email on " + TableName + " (email)",
                "create index if not exists ix_user_signups_source on " + TableName + " (signup_source)"
            })
            {
                await using var command = new NpgsqlCommand(statement, connection) { CommandTimeout = 10 };
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            _initialized = true;
            _logger.LogInformation("User sign‑up table is ready.");
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException)
        {
            _nextInitializationAttemptUtc = DateTime.UtcNow.Add(InitializationRetryDelay);
            _logger.LogWarning(exception,
                "The user sign‑up table could not be initialized. Sign‑ups can still be recorded; the record is skipped. Retrying in {Minutes} minutes.",
                InitializationRetryDelay.TotalMinutes);
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public async Task RecordSignupAsync(
        string email,
        string role,
        string department,
        string signupSource,
        Guid? userId,
        Guid? invitedByUserId,
        string? notes,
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
                    ["user_id"] = userId,
                    ["email"] = email.Trim().ToLowerInvariant(),
                    ["signup_source"] = signupSource,
                    ["onboarding_status"] = "pending",
                    ["role"] = role,
                    ["department"] = department,
                    ["invited_by_user_id"] = invitedByUserId,
                    ["notes"] = notes
                };
                using var restResponse = await _rest.SendAsync(
                    HttpMethod.Post, "user_signups", new[] { payload }, cancellationToken, "return=minimal");
                if (!restResponse.IsSuccessStatusCode)
                    throw new HttpRequestException($"User sign-up insert failed with status {(int)restResponse.StatusCode}.");
                return;
            }

            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(@"
                insert into " + TableName + @"
                    (created_at, user_id, email, signup_source, onboarding_status, role, department, invited_by_user_id, notes)
                values
                    (@created_at, @user_id, @email, @signup_source, @onboarding_status, @role, @department, @invited_by_user_id, @notes);", connection);
            command.Parameters.AddWithValue("@created_at", DateTimeOffset.UtcNow);
            command.Parameters.AddWithValue("@user_id", (object?)userId ?? DBNull.Value);
            command.Parameters.AddWithValue("@email", email.Trim().ToLowerInvariant());
            command.Parameters.AddWithValue("@signup_source", signupSource);
            command.Parameters.AddWithValue("@onboarding_status", "pending");
            command.Parameters.AddWithValue("@role", role);
            command.Parameters.AddWithValue("@department", department);
            command.Parameters.AddWithValue("@invited_by_user_id", (object?)invitedByUserId ?? DBNull.Value);
            command.Parameters.AddWithValue("@notes", (object?)notes ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException or HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(exception, "A user sign‑up record could not be saved.");
        }
    }

    public async Task<IReadOnlyList<(string Email, string Role, string Department, string SignupSource, DateTimeOffset CreatedAt)>> ListSignupsAsync(
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return [];

        await InitializeAsync(cancellationToken);
        if (!_initialized) return [];

        if (_useSupabase)
            return await ListSignupsFromSupabaseAsync(limit, cancellationToken);

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(@"
                select created_at, email, role, department, signup_source
                from " + TableName + @"
                order by created_at desc, id desc
                limit @limit;", connection);
            command.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 2000));

            var rows = new List<(string Email, string Role, string Department, string SignupSource, DateTimeOffset CreatedAt)>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                int emailOrdinal = reader.GetOrdinal("email");
                int roleOrdinal = reader.GetOrdinal("role");
                int departmentOrdinal = reader.GetOrdinal("department");
                int sourceOrdinal = reader.GetOrdinal("signup_source");
                int createdAtOrdinal = reader.GetOrdinal("created_at");

                rows.Add((
                    reader.IsDBNull(emailOrdinal) ? string.Empty : reader.GetString(emailOrdinal),
                    reader.IsDBNull(roleOrdinal) ? string.Empty : reader.GetString(roleOrdinal),
                    reader.IsDBNull(departmentOrdinal) ? string.Empty : reader.GetString(departmentOrdinal),
                    reader.IsDBNull(sourceOrdinal) ? string.Empty : reader.GetString(sourceOrdinal),
                    new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(createdAtOrdinal), DateTimeKind.Utc))
                ));
            }

            return rows;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException)
        {
            _logger.LogWarning(exception, "User sign‑up records could not be read.");
            return [];
        }
    }

    private async Task<IReadOnlyList<(string Email, string Role, string Department, string SignupSource, DateTimeOffset CreatedAt)>>
        ListSignupsFromSupabaseAsync(int limit, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _rest.SendAsync(
                HttpMethod.Get,
                $"user_signups?select=created_at,email,role,department,signup_source&order=created_at.desc,id.desc&limit={Math.Clamp(limit, 1, 2000)}",
                null,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("User sign‑up records could not be read (status {Status}).", (int)response.StatusCode);
                return [];
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

            var rows = new List<(string, string, string, string, DateTimeOffset)>();
            foreach (var row in document.RootElement.EnumerateArray())
            {
                rows.Add((
                    SupabaseRestStore.ReadString(row, "email"),
                    SupabaseRestStore.ReadString(row, "role"),
                    SupabaseRestStore.ReadString(row, "department"),
                    SupabaseRestStore.ReadString(row, "signup_source"),
                    SupabaseRestStore.ReadTimestamp(row, "created_at")));
            }

            return rows;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.LogWarning(exception, "User sign‑up records could not be read.");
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
