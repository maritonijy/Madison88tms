using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public sealed record AuditLogEvent(
    Guid? UserId,
    string Email,
    string AccountType,
    string Department,
    string Category,
    string Action,
    string EntityType = "",
    string? EntityId = null,
    string Details = "",
    bool Succeeded = true);

public sealed record AuditLogEntry(
    long Id,
    DateTimeOffset OccurredAt,
    Guid? UserId,
    string Email,
    string AccountType,
    string Department,
    string Category,
    string Action,
    string EntityType,
    string EntityId,
    string Details,
    string IpAddress,
    string UserAgent,
    bool Succeeded);

public sealed record AuditLogQuery(
    string Email = "",
    string Category = "",
    string Action = "",
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Page = 1,
    int PageSize = 50,
    string AccountType = "",
    string Department = "",
    string Search = "",
    IReadOnlyList<string>? ExcludedEmails = null);

/// <summary>
/// Persists a server-side trail of user actions in the application's PostgreSQL database.
/// Audit storage is best effort: a logging failure never blocks the action being audited.
/// </summary>
public interface IAuditLogService
{
    bool IsConfigured { get; }
    bool IsAvailable { get; }
    string? ConfigurationWarning { get; }
    string? AvailabilityWarning { get; }
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task RecordAsync(AuditLogEvent auditEvent, HttpContext? context, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<AuditLogEntry> Entries, int Total)> SearchAsync(AuditLogQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> ListDistinctAsync(string column, CancellationToken cancellationToken = default);
}

public sealed class AuditLogService : IAuditLogService
{
    private const string TableName = "public.audit_logs";
    private static readonly TimeSpan InitializationRetryDelay = TimeSpan.FromMinutes(5);
    private readonly string _connectionString;
    private readonly SupabaseRestStore _rest;
    private readonly bool _useSupabase;
    private readonly ILogger<AuditLogService> _logger;
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private volatile bool _initialized;
    private DateTime _nextInitializationAttemptUtc = DateTime.MinValue;
    private int _writeFailureLogged;

    public AuditLogService(
        IConfiguration configuration,
        IOptions<SupabaseOptions> supabaseOptions,
        IHttpClientFactory httpFactory,
        ILogger<AuditLogService> logger)
    {
        _logger = logger;
        _rest = new SupabaseRestStore(httpFactory, supabaseOptions);

        // Supabase projects are reachable through PostgREST from hosts that do not
        // have IPv6 or direct PostgreSQL access. Use an explicitly supplied audit
        // connection only when one exists; otherwise prefer the already configured
        // Supabase REST credentials over the generic EF connection string.
        var explicitAuditConnection = configuration["Audit:ConnectionString"]?.Trim();
        // Audit records must follow the configured Supabase project. A direct
        // PostgreSQL connection is retained only as a fallback when Supabase
        // REST is not configured at all.
        var rawConnectionString = _rest.IsConfigured
            ? string.Empty
            : !string.IsNullOrWhiteSpace(explicitAuditConnection)
                ? explicitAuditConnection
                : configuration.GetConnectionString("DefaultConnection")?.Trim() ?? string.Empty;

        _connectionString = WithShortTimeouts(rawConnectionString);
        _useSupabase = string.IsNullOrWhiteSpace(_connectionString) && _rest.IsConfigured;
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
            // Keep the original value when the provider cannot parse it here so the
            // connection attempt reports the real configuration problem.
            return connectionString;
        }
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_connectionString) || _rest.IsConfigured;

    public bool IsAvailable => _initialized;

    public string? ConfigurationWarning => IsConfigured
        ? null
        : "Audit log storage is not configured. Set Supabase:Url and Supabase:ServiceRoleKey (or a PostgreSQL ConnectionStrings:DefaultConnection) so employee, supervisor, manager, and administrator actions can be recorded.";

    public string? AvailabilityWarning => !IsConfigured || _initialized
        ? null
        : "Audit log storage is configured but could not be reached. Actions still work, but new entries are not being saved; check the database connection from the host.";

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
                if (await _rest.PingAsync("audit_logs", cancellationToken))
                {
                    _initialized = true;
                    _logger.LogInformation("Audit log storage is ready (Supabase).");
                }
                else
                {
                    _nextInitializationAttemptUtc = DateTime.UtcNow.Add(InitializationRetryDelay);
                    _logger.LogWarning(
                        "Audit log storage could not be reached through Supabase. Actions will still run without an audit trail. Retrying in {Minutes} minutes.",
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
                    occurred_at timestamptz not null default now(),
                    user_id uuid null,
                    email text not null default '',
                    account_type text not null default '',
                    department text not null default '',
                    category text not null default '',
                    action text not null default '',
                    entity_type text not null default '',
                    entity_id text not null default '',
                    details text not null default '',
                    ip_address text not null default '',
                    user_agent text not null default '',
                    succeeded boolean not null default true
                )
                """,
                $"create index if not exists ix_audit_logs_occurred_at on {TableName} (occurred_at desc)",
                $"create index if not exists ix_audit_logs_email on {TableName} (email)",
                $"create index if not exists ix_audit_logs_action on {TableName} (action)",
                $"create index if not exists ix_audit_logs_category on {TableName} (category)"
            })
            {
                await using var command = new NpgsqlCommand(statement, connection) { CommandTimeout = 10 };
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            _initialized = true;
            _logger.LogInformation("Audit log storage is ready.");
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException)
        {
            _nextInitializationAttemptUtc = DateTime.UtcNow.Add(InitializationRetryDelay);
            _logger.LogWarning(exception, "Audit log storage could not be initialized. Actions will still run without an audit trail. Retrying in {Minutes} minutes.", InitializationRetryDelay.TotalMinutes);
        }
        finally
        {
            _initializeGate.Release();
        }
    }

    public async Task RecordAsync(AuditLogEvent auditEvent, HttpContext? context, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured
            || AccountPrivacyPolicy.IsIsolatedTestEmail(auditEvent.Email)
            || IsDisplayOnlyAction(auditEvent.Action)) return;

        try
        {
            await InitializeAsync(cancellationToken);
            if (!_initialized) return;

            var ipAddress = context?.Connection.RemoteIpAddress?.ToString() ?? string.Empty;
            var userAgent = context?.Request.Headers.UserAgent.ToString() ?? string.Empty;
            if (userAgent.Length > 500) userAgent = userAgent[..500];
            if (ipAddress.Length > 64) ipAddress = ipAddress[..64];

            if (_useSupabase)
            {
                await RecordToSupabaseAsync(auditEvent, ipAddress, userAgent, cancellationToken);
                return;
            }

            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand($"""
                insert into {TableName}
                    (occurred_at, user_id, email, account_type, department, category, action, entity_type, entity_id, details, ip_address, user_agent, succeeded)
                values
                    (@occurred_at, @user_id, @email, @account_type, @department, @category, @action, @entity_type, @entity_id, @details, @ip_address, @user_agent, @succeeded);
                """, connection);
            command.Parameters.AddWithValue("@occurred_at", DateTimeOffset.UtcNow);
            command.Parameters.AddWithValue("@user_id", (object?)auditEvent.UserId ?? DBNull.Value);
            command.Parameters.AddWithValue("@email", Truncate(auditEvent.Email, 320));
            command.Parameters.AddWithValue("@account_type", Truncate(auditEvent.AccountType, 40));
            command.Parameters.AddWithValue("@department", Truncate(auditEvent.Department, 200));
            command.Parameters.AddWithValue("@category", Truncate(auditEvent.Category, 60));
            command.Parameters.AddWithValue("@action", Truncate(auditEvent.Action, 120));
            command.Parameters.AddWithValue("@entity_type", Truncate(auditEvent.EntityType, 60));
            command.Parameters.AddWithValue("@entity_id", Truncate(auditEvent.EntityId ?? string.Empty, 120));
            command.Parameters.AddWithValue("@details", Truncate(auditEvent.Details, 4000));
            command.Parameters.AddWithValue("@ip_address", ipAddress);
            command.Parameters.AddWithValue("@user_agent", userAgent);
            command.Parameters.AddWithValue("@succeeded", auditEvent.Succeeded);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException or HttpRequestException or JsonException or TaskCanceledException)
        {
            if (Interlocked.Exchange(ref _writeFailureLogged, 1) == 0)
                _logger.LogWarning(exception, "An audit log entry could not be written. Further audit write errors are suppressed until the app restarts.");
        }
    }

    private async Task RecordToSupabaseAsync(
        AuditLogEvent auditEvent,
        string ipAddress,
        string userAgent,
        CancellationToken cancellationToken)
    {
        var payload = new Dictionary<string, object?>
        {
            ["occurred_at"] = SupabaseRestStore.Iso(DateTimeOffset.UtcNow),
            ["user_id"] = auditEvent.UserId,
            ["email"] = Truncate(auditEvent.Email, 320),
            ["account_type"] = Truncate(auditEvent.AccountType, 40),
            ["department"] = Truncate(auditEvent.Department, 200),
            ["category"] = Truncate(auditEvent.Category, 60),
            ["action"] = Truncate(auditEvent.Action, 120),
            ["entity_type"] = Truncate(auditEvent.EntityType, 60),
            ["entity_id"] = Truncate(auditEvent.EntityId ?? string.Empty, 120),
            ["details"] = Truncate(auditEvent.Details, 4000),
            ["ip_address"] = ipAddress,
            ["user_agent"] = userAgent,
            ["succeeded"] = auditEvent.Succeeded
        };

        using var response = await _rest.SendAsync(
            HttpMethod.Post, "audit_logs", new[] { payload }, cancellationToken, "return=minimal");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Audit log insert failed with status {(int)response.StatusCode}.");
    }

    public async Task<(IReadOnlyList<AuditLogEntry> Entries, int Total)> SearchAsync(
        AuditLogQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return ([], 0);

        await InitializeAsync(cancellationToken);
        if (!_initialized) return ([], 0);

        var filters = new List<string>();
        var parameters = new List<NpgsqlParameter>();
        if (!string.IsNullOrWhiteSpace(query.Email))
        {
            filters.Add("email ilike @email");
            parameters.Add(new NpgsqlParameter("@email", $"%{query.Email.Trim()}%"));
        }
        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            AddCategoryFilter(filters, parameters, query.Category.Trim());
        }
        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            filters.Add("action = @action");
            parameters.Add(new NpgsqlParameter("@action", query.Action.Trim()));
        }
        // An empty account type means every role: employees, supervisors, managers, and administrators.
        if (!string.IsNullOrWhiteSpace(query.AccountType))
        {
            filters.Add("account_type = @account_type");
            parameters.Add(new NpgsqlParameter("@account_type", query.AccountType.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(query.Department))
        {
            filters.Add("department = @department");
            parameters.Add(new NpgsqlParameter("@department", query.Department.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            filters.Add("(email ilike @search or category ilike @search or action ilike @search or entity_type ilike @search or details ilike @search)");
            parameters.Add(new NpgsqlParameter("@search", $"%{query.Search.Trim()}%"));
        }
        AddDisplayOnlyActionFilters(filters);
        AddExcludedEmailFilters(filters, parameters, query.ExcludedEmails);
        if (query.FromUtc.HasValue)
        {
            filters.Add("occurred_at >= @from");
            parameters.Add(new NpgsqlParameter("@from", new DateTimeOffset(DateTime.SpecifyKind(query.FromUtc.Value, DateTimeKind.Utc))));
        }
        if (query.ToUtc.HasValue)
        {
            filters.Add("occurred_at < @to");
            parameters.Add(new NpgsqlParameter("@to", new DateTimeOffset(DateTime.SpecifyKind(query.ToUtc.Value, DateTimeKind.Utc))));
        }

        var where = filters.Count == 0 ? string.Empty : " where " + string.Join(" and ", filters);
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 5000);

        if (_useSupabase)
            return await SearchSupabaseAsync(query, page, pageSize, cancellationToken);

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);

            await using var countCommand = new NpgsqlCommand($"select count(*) from {TableName}{where};", connection);
            foreach (var parameter in parameters)
                countCommand.Parameters.Add(new NpgsqlParameter(parameter.ParameterName, parameter.Value));
            var total = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken) ?? 0);

            await using var command = new NpgsqlCommand($"""
                select id, occurred_at, user_id, email, account_type, department, category, action,
                       entity_type, entity_id, details, ip_address, user_agent, succeeded
                from {TableName}{where}
                order by occurred_at desc, id desc
                limit @limit offset @offset;
                """, connection);
            foreach (var parameter in parameters)
                command.Parameters.Add(new NpgsqlParameter(parameter.ParameterName, parameter.Value));
            command.Parameters.Add(new NpgsqlParameter("@limit", pageSize));
            command.Parameters.Add(new NpgsqlParameter("@offset", (page - 1) * pageSize));

            var entries = new List<AuditLogEntry>(pageSize);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                entries.Add(new AuditLogEntry(
                    reader.GetInt64(0),
                    new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc)),
                    reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    reader.GetString(10),
                    reader.GetString(11),
                    reader.GetString(12),
                    reader.GetBoolean(13)));
            }

            return (entries, total);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or ArgumentException)
        {
            _logger.LogWarning(exception, "Audit log entries could not be read.");
            return ([], 0);
        }
    }

    private async Task<(IReadOnlyList<AuditLogEntry> Entries, int Total)> SearchSupabaseAsync(
        AuditLogQuery query,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        try
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(query.Email))
                parts.Add($"email=ilike.*{Uri.EscapeDataString(query.Email.Trim())}*");
            if (!string.IsNullOrWhiteSpace(query.Category))
                parts.Add(BuildSupabaseCategoryFilter(query.Category.Trim()));
            if (!string.IsNullOrWhiteSpace(query.Action))
                parts.Add($"action=eq.{Uri.EscapeDataString(query.Action.Trim())}");
            if (!string.IsNullOrWhiteSpace(query.AccountType))
                parts.Add($"account_type=eq.{Uri.EscapeDataString(query.AccountType.Trim())}");
            if (!string.IsNullOrWhiteSpace(query.Department))
                parts.Add($"department=eq.{Uri.EscapeDataString(query.Department.Trim())}");
            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                var escaped = Uri.EscapeDataString($"*{query.Search.Trim()}*");
                parts.Add($"or=(email.ilike.{escaped},category.ilike.{escaped},action.ilike.{escaped},entity_type.ilike.{escaped},details.ilike.{escaped})");
            }
            parts.Add($"action=not.ilike.{Uri.EscapeDataString("Viewed *")}");
            parts.Add($"action=not.ilike.{Uri.EscapeDataString("Opened *")}");
            foreach (var excludedEmail in query.ExcludedEmails ?? [])
            {
                if (!string.IsNullOrWhiteSpace(excludedEmail))
                    parts.Add($"email=not.eq.{Uri.EscapeDataString(excludedEmail.Trim())}");
            }
            if (query.FromUtc.HasValue)
                parts.Add($"occurred_at=gte.{Uri.EscapeDataString(SupabaseRestStore.Iso(new DateTimeOffset(DateTime.SpecifyKind(query.FromUtc.Value, DateTimeKind.Utc))))}");
            if (query.ToUtc.HasValue)
                parts.Add($"occurred_at=lt.{Uri.EscapeDataString(SupabaseRestStore.Iso(new DateTimeOffset(DateTime.SpecifyKind(query.ToUtc.Value, DateTimeKind.Utc))))}");

            parts.Add("select=id,occurred_at,user_id,email,account_type,department,category,action,entity_type,entity_id,details,ip_address,user_agent,succeeded");
            parts.Add("order=occurred_at.desc,id.desc");
            parts.Add($"limit={pageSize}");
            parts.Add($"offset={(page - 1) * pageSize}");

            using var response = await _rest.SendAsync(
                HttpMethod.Get, $"audit_logs?{string.Join("&", parts)}", null, cancellationToken, "count=exact");
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Audit log entries could not be read (status {Status}).", (int)response.StatusCode);
                return ([], 0);
            }

            var total = ReadTotalFromContentRange(response) ?? 0;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return ([], total);

            var entries = new List<AuditLogEntry>();
            foreach (var row in document.RootElement.EnumerateArray())
            {
                entries.Add(new AuditLogEntry(
                    row.TryGetProperty("id", out var id) && id.TryGetInt64(out var parsedId) ? parsedId : 0,
                    SupabaseRestStore.ReadTimestamp(row, "occurred_at"),
                    SupabaseRestStore.ReadGuid(row, "user_id"),
                    SupabaseRestStore.ReadString(row, "email"),
                    SupabaseRestStore.ReadString(row, "account_type"),
                    SupabaseRestStore.ReadString(row, "department"),
                    SupabaseRestStore.ReadString(row, "category"),
                    SupabaseRestStore.ReadString(row, "action"),
                    SupabaseRestStore.ReadString(row, "entity_type"),
                    SupabaseRestStore.ReadString(row, "entity_id"),
                    SupabaseRestStore.ReadString(row, "details"),
                    SupabaseRestStore.ReadString(row, "ip_address"),
                    SupabaseRestStore.ReadString(row, "user_agent"),
                    SupabaseRestStore.ReadBoolean(row, "succeeded")));
            }

            return (entries, total);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.LogWarning(exception, "Audit log entries could not be read.");
            return ([], 0);
        }
    }

    private static void AddExcludedEmailFilters(
        List<string> filters,
        List<NpgsqlParameter> parameters,
        IReadOnlyList<string>? excludedEmails)
    {
        var index = 0;
        foreach (var excludedEmail in excludedEmails ?? [])
        {
            if (string.IsNullOrWhiteSpace(excludedEmail)) continue;
            var parameterName = $"@excluded_email_{index++}";
            filters.Add($"lower(email) <> lower({parameterName})");
            parameters.Add(new NpgsqlParameter(parameterName, excludedEmail.Trim()));
        }
    }

    private static void AddDisplayOnlyActionFilters(ICollection<string> filters)
    {
        filters.Add("action not ilike 'Viewed %'");
        filters.Add("action not ilike 'Opened %'");
    }

    private static bool IsDisplayOnlyAction(string? action) =>
        action?.StartsWith("Viewed ", StringComparison.OrdinalIgnoreCase) == true
        || action?.StartsWith("Opened ", StringComparison.OrdinalIgnoreCase) == true;

    private static void AddCategoryFilter(
        ICollection<string> filters,
        ICollection<NpgsqlParameter> parameters,
        string category)
    {
        // Category is the original value recorded with the audit event. Keep
        // historical values separate so a selected category cannot return a
        // different category through action-based compatibility matching.
        filters.Add("category = @category");
        parameters.Add(new NpgsqlParameter("@category", category));
    }

    private static string BuildSupabaseCategoryFilter(string category)
    {
        return $"category=eq.{Uri.EscapeDataString(category)}";
    }

    private static int? ReadTotalFromContentRange(HttpResponseMessage response)
    {
        // PostgREST reports the exact row count in the Content-Range header, which
        // HttpClient exposes through the content headers rather than the response headers.
        var length = response.Content.Headers.ContentRange?.Length;
        if (length is > int.MaxValue) return int.MaxValue;
        if (length is not null) return (int)length.Value;

        if (!response.Content.Headers.TryGetValues("Content-Range", out var values)) return null;
        var raw = values.FirstOrDefault();
        var slash = raw?.LastIndexOf('/') ?? -1;
        if (slash < 0) return null;
        return int.TryParse(raw![(slash + 1)..], out var parsed) ? parsed : null;
    }

    public async Task<IReadOnlyList<string>> ListDistinctAsync(string column, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured) return [];
        if (column is not ("action" or "category" or "account_type" or "department")) throw new ArgumentException("Unsupported audit column.", nameof(column));

        await InitializeAsync(cancellationToken);
        if (!_initialized) return [];

        if (_useSupabase)
            return await ListDistinctSupabaseAsync(column, cancellationToken);

        try
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            var actionFilter = column == "action" ? " and action not ilike 'Viewed %' and action not ilike 'Opened %'" : string.Empty;
            await using var command = new NpgsqlCommand($"select distinct {column} from {TableName} where {column} <> ''{actionFilter} order by {column};", connection);
            var values = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                values.Add(reader.GetString(0));
            return values;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            _logger.LogWarning(exception, "Audit log filter values could not be read.");
            return [];
        }
    }

    private async Task<IReadOnlyList<string>> ListDistinctSupabaseAsync(string column, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _rest.SendAsync(
                HttpMethod.Get,
                $"audit_logs?select={column}&{column}=neq.{(column == "action" ? "&action=not.ilike." + Uri.EscapeDataString("Viewed *") + "&action=not.ilike." + Uri.EscapeDataString("Opened *") : string.Empty)}&order={column}.asc&limit=1000",
                null,
                cancellationToken);
            if (!response.IsSuccessStatusCode) return [];

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];

            var values = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in document.RootElement.EnumerateArray())
            {
                var value = SupabaseRestStore.ReadString(row, column);
                if (!string.IsNullOrWhiteSpace(value)) values.Add(value);
            }

            return values.ToList();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            _logger.LogWarning(exception, "Audit log filter values could not be read.");
            return [];
        }
    }

    private static string Truncate(string value, int maxLength) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Length <= maxLength ? value : value[..maxLength];
}
