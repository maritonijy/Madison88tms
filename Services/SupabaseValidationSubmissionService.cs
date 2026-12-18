using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public sealed class SupabaseValidationSubmissionService(HttpClient http, IOptions<SupabaseOptions> options) : IValidationSubmissionService
{
    private readonly SupabaseOptions _settings = options.Value;

    public async Task SaveAsync(ValidationSubmission submission, string accessToken, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(_settings.Url, UriKind.Absolute, out var projectUrl) || string.IsNullOrWhiteSpace(_settings.AnonKey))
            throw new InvalidOperationException("Supabase is not configured. Set Supabase:Url and Supabase:AnonKey in user secrets or environment variables.");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(projectUrl, "/rest/v1/validation_submissions"))
        {
            Content = JsonContent.Create(submission)
        };
        request.Headers.Add("apikey", _settings.AnonKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("Prefer", "return=minimal");
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public Task<IReadOnlyList<ValidationSubmission>> ListSupervisorSubmissionsAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default) =>
        ListOwnedAsync<ValidationSubmission>("validation_submissions", userId, accessToken, cancellationToken);

    public Task<ValidationSubmission?> GetSupervisorSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default) =>
        GetOwnedAsync<ValidationSubmission>("validation_submissions", userId, submissionId, accessToken, cancellationToken);

    public async Task<bool> UpdateSupervisorSubmissionAsync(ValidationSubmission submission, string accessToken, CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["employee_submission_id"] = submission.EmployeeSubmissionId,
            ["supervisor_name"] = submission.SupervisorName,
            ["department"] = submission.Department,
            ["position"] = submission.Position,
            ["headcount"] = submission.Headcount,
            ["employee_count"] = submission.EmployeeCount,
            ["study_date"] = submission.StudyDate,
            ["form_data"] = submission.FormData,
            ["updated_at"] = submission.UpdatedAt ?? DateTime.UtcNow,
            ["reviewer_role"] = submission.ReviewerRole,
            ["review_status"] = submission.ReviewStatus
        };
        return await ChangeOwnedAsync(HttpMethod.Patch, "validation_submissions", submission.UserId, submission.Id, payload, accessToken, cancellationToken);
    }

    public Task<bool> DeleteSupervisorSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default) =>
        ChangeOwnedAsync(HttpMethod.Delete, "validation_submissions", userId, submissionId, null, accessToken, cancellationToken);

    public Task<IReadOnlyList<EmployeeSubmission>> ListEmployeeSubmissionsAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default) =>
        ListOwnedAsync<EmployeeSubmission>("employee_submissions", userId, accessToken, cancellationToken);

    public async Task<IReadOnlyList<EmployeeSubmission>> ListEmployeeSubmissionsByDepartmentAsync(string department, CancellationToken cancellationToken = default)
    {
        department = FormDepartmentDataNormalizer.NormalizeLabel(department);
        EnsureDepartmentLookupConfigured(department);
        var projectUrl = GetProjectUrl();
        var records = new List<EmployeeSubmission>();
        const int pageSize = 1000;
        for (var offset = 0; ; offset += pageSize)
        {
            using var request = CreateServiceRoleRequest(
                HttpMethod.Get,
                new Uri(projectUrl, $"/rest/v1/employee_submissions?select=*&department={Uri.EscapeDataString($"eq.{department}")}&order=created_at.desc,id.desc"),
                offset,
                offset + pageSize - 1);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<List<EmployeeSubmission>>(cancellationToken: cancellationToken) ?? [];
            records.AddRange(page);
            if (page.Count < pageSize) return records;
            if (records.Count >= 20_000)
                throw new InvalidOperationException("The department has too many employee forms to load at once.");
        }
    }

    public Task<IReadOnlyList<EmployeeSubmission>> ListAllEmployeeSubmissionsAsync(CancellationToken cancellationToken = default) =>
        ListAllServiceRoleRowsAsync<EmployeeSubmission>("employee_submissions", null, cancellationToken);

    public async Task<IReadOnlyList<EmployeeDraftRecord>> ListAllEmployeeDraftsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await ListAllServiceRoleRowsAsync<EmployeeDraftRecord>(
                "employee_drafts", null, cancellationToken, "updated_at.desc,user_id.desc");
        }
        catch (SupabaseRestException exception) when (IsMissingColumn(exception, "updated_at"))
        {
            // Keep older deployments usable if employee_drafts has only
            // created_at. Current deployments sort by the latest autosave.
            return await ListAllServiceRoleRowsAsync<EmployeeDraftRecord>(
                "employee_drafts", null, cancellationToken, "created_at.desc,user_id.desc");
        }
    }

    public Task<IReadOnlyList<ValidationSubmission>> ListAllSupervisorSubmissionsAsync(CancellationToken cancellationToken = default) =>
        ListAllServiceRoleRowsAsync<ValidationSubmission>("validation_submissions", null, cancellationToken);

    public Task<EmployeeSubmission?> GetEmployeeSubmissionForAdminAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default) =>
        GetByIdServiceRoleAsync<EmployeeSubmission>("employee_submissions", submissionId, cancellationToken);

    public Task<EmployeeDraftRecord?> GetEmployeeDraftForAdminAsync(
        Guid userId,
        CancellationToken cancellationToken = default) =>
        GetByUserIdServiceRoleAsync<EmployeeDraftRecord>("employee_drafts", userId, cancellationToken);

    public Task<ValidationSubmission?> GetSupervisorSubmissionForAdminAsync(
        Guid submissionId,
        CancellationToken cancellationToken = default) =>
        GetByIdServiceRoleAsync<ValidationSubmission>("validation_submissions", submissionId, cancellationToken);

    public async Task<int> NormalizeExistingTimeValuesAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey)) return 0;

        var normalizedCount = 0;
        normalizedCount += await NormalizeFormDataTableAsync("employee_submissions", FormTimeDataNormalizer.TryNormalizeEmployee, cancellationToken);
        normalizedCount += await NormalizeFormDataTableAsync("validation_submissions", FormTimeDataNormalizer.TryNormalizeValidation, cancellationToken);
        normalizedCount += await NormalizeFormDataTableAsync("validation_drafts", FormTimeDataNormalizer.TryNormalizeValidation, cancellationToken);
        normalizedCount += await NormalizeFormDataTableAsync("employee_drafts", FormTimeDataNormalizer.TryNormalizeEmployee, cancellationToken);
        return normalizedCount;
    }

    public async Task<int> NormalizeExistingDepartmentValuesAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey)) return 0;

        var normalizedCount = 0;
        normalizedCount += await NormalizeDepartmentTableAsync("employee_submissions", cancellationToken);
        normalizedCount += await NormalizeDepartmentTableAsync("validation_submissions", cancellationToken);
        normalizedCount += await NormalizeDepartmentTableAsync("validation_drafts", cancellationToken);
        normalizedCount += await NormalizeDepartmentTableAsync("employee_drafts", cancellationToken);
        return normalizedCount;
    }

    public async Task<EmployeeSubmission?> GetEmployeeSubmissionByDepartmentAsync(string department, Guid submissionId, CancellationToken cancellationToken = default)
    {
        department = FormDepartmentDataNormalizer.NormalizeLabel(department);
        EnsureDepartmentLookupConfigured(department);
        var projectUrl = GetProjectUrl();
        using var request = CreateServiceRoleRequest(
            HttpMethod.Get,
            new Uri(projectUrl, $"/rest/v1/employee_submissions?select=*&id=eq.{submissionId}&department={Uri.EscapeDataString($"eq.{department}")}&limit=1"));
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var records = await response.Content.ReadFromJsonAsync<List<EmployeeSubmission>>(cancellationToken: cancellationToken);
        return records?.FirstOrDefault();
    }

    public Task<EmployeeSubmission?> GetEmployeeSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default) =>
        GetOwnedAsync<EmployeeSubmission>("employee_submissions", userId, submissionId, accessToken, cancellationToken);

    public async Task SaveEmployeeSubmissionAsync(EmployeeSubmission submission, string accessToken, CancellationToken cancellationToken = default)
    {
        var projectUrl = GetProjectUrl();
        using var request = CreateRequest(HttpMethod.Post, new Uri(projectUrl, "/rest/v1/employee_submissions"), accessToken);
        request.Content = JsonContent.Create(submission);
        request.Headers.Add("Prefer", "return=minimal");
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<bool> UpdateEmployeeSubmissionAsync(EmployeeSubmission submission, string accessToken, CancellationToken cancellationToken = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["employee_name"] = submission.EmployeeName,
            ["department"] = submission.Department,
            ["position"] = submission.Position,
            ["study_date"] = submission.StudyDate,
            ["form_data"] = submission.FormData,
            ["updated_at"] = DateTimeOffset.UtcNow
        };
        return await ChangeOwnedAsync(HttpMethod.Patch, "employee_submissions", submission.UserId, submission.Id, payload, accessToken, cancellationToken);
    }

    public Task<bool> DeleteEmployeeSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default) =>
        ChangeOwnedAsync(HttpMethod.Delete, "employee_submissions", userId, submissionId, null, accessToken, cancellationToken);

    private async Task<IReadOnlyList<T>> ListOwnedAsync<T>(string table, Guid userId, string accessToken, CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        using var request = CreateRequest(HttpMethod.Get,
            new Uri(projectUrl, $"/rest/v1/{table}?select=*&user_id=eq.{userId}&order=created_at.desc,id.desc"), accessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<T>>(cancellationToken: cancellationToken) ?? [];
    }

    private async Task<T?> GetOwnedAsync<T>(string table, Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken) where T : class
    {
        var projectUrl = GetProjectUrl();
        using var request = CreateRequest(HttpMethod.Get,
            new Uri(projectUrl, $"/rest/v1/{table}?select=*&id=eq.{submissionId}&user_id=eq.{userId}&limit=1"), accessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var records = await response.Content.ReadFromJsonAsync<List<T>>(cancellationToken: cancellationToken);
        return records?.FirstOrDefault();
    }

    private async Task<T?> GetByIdServiceRoleAsync<T>(
        string table,
        Guid submissionId,
        CancellationToken cancellationToken) where T : class
    {
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey))
            throw new InvalidOperationException("Administrator form access requires Supabase:ServiceRoleKey in server-side configuration.");

        var projectUrl = GetProjectUrl();
        using var request = CreateServiceRoleRequest(
            HttpMethod.Get,
            new Uri(projectUrl, $"/rest/v1/{table}?select=*&id=eq.{submissionId}&limit=1"));
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var records = await response.Content.ReadFromJsonAsync<List<T>>(cancellationToken: cancellationToken);
        return records?.FirstOrDefault();
    }

    private async Task<T?> GetByUserIdServiceRoleAsync<T>(
        string table,
        Guid userId,
        CancellationToken cancellationToken) where T : class
    {
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey))
            throw new InvalidOperationException("Administrator form access requires Supabase:ServiceRoleKey in server-side configuration.");

        var projectUrl = GetProjectUrl();
        using var request = CreateServiceRoleRequest(
            HttpMethod.Get,
            new Uri(projectUrl, $"/rest/v1/{table}?select=*&user_id=eq.{userId}&limit=1"));
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var records = await response.Content.ReadFromJsonAsync<List<T>>(cancellationToken: cancellationToken);
        return records?.FirstOrDefault();
    }

    private async Task<bool> ChangeOwnedAsync(HttpMethod method, string table, Guid userId, Guid submissionId, object? payload, string accessToken, CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        using var request = CreateRequest(method,
            new Uri(projectUrl, $"/rest/v1/{table}?id=eq.{submissionId}&user_id=eq.{userId}"), accessToken);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        request.Headers.Add("Prefer", "return=representation");
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(body)) return false;
        using var document = JsonDocument.Parse(body);
        return document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() > 0;
    }

    public async Task<ValidationFormViewModel?> GetDraftAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default)
    {
        var formData = await GetDraftDataAsync(userId, accessToken, cancellationToken);
        var model = formData?.Deserialize<ValidationFormViewModel>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        model?.NormalizeTimeValues();
        return model;
    }

    public async Task<JsonElement?> GetDraftDataAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default)
    {
        return await GetDraftDataFromTableAsync("validation_drafts", userId, accessToken, cancellationToken);
    }

    public async Task<EmployeeDraftRecord?> GetEmployeeDraftRecordAsync(
        Guid userId,
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var employeeDraft = await GetDraftRecordFromTableAsync("employee_drafts", userId, accessToken, cancellationToken);
            if (employeeDraft is not null) return employeeDraft;
        }
        catch (SupabaseRestException exception) when (exception.SupabaseStatusCode == HttpStatusCode.NotFound)
        {
            // Older deployments may not have run employee_drafts.sql yet.
        }

        return await GetDraftRecordFromTableAsync("validation_drafts", userId, accessToken, cancellationToken);
    }

    public async Task<JsonElement?> GetEmployeeDraftDataAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            var employeeDraft = await GetDraftDataFromTableAsync("employee_drafts", userId, accessToken, cancellationToken);
            if (employeeDraft is not null) return employeeDraft;
        }
        catch (SupabaseRestException exception) when (exception.SupabaseStatusCode == HttpStatusCode.NotFound)
        {
            // Older deployments may not have run employee_drafts.sql yet. The
            // legacy fallback keeps existing drafts available until migration.
        }

        return await GetDraftDataFromTableAsync("validation_drafts", userId, accessToken, cancellationToken);
    }

    public async Task SaveDraftAsync(Guid userId, ValidationFormViewModel model, string accessToken, CancellationToken cancellationToken = default)
    {
        model.NormalizeTimeValues();
        await SaveDraftDataAsync(userId, JsonSerializer.SerializeToElement(model, new JsonSerializerOptions(JsonSerializerDefaults.Web)), accessToken, cancellationToken);
    }

    public async Task SaveDraftDataAsync(Guid userId, JsonElement formData, string accessToken, CancellationToken cancellationToken = default)
    {
        await SaveDraftDataAsync(userId, formData, accessToken, "validation_drafts", includeEmployeeSubmissionId: true, cancellationToken: cancellationToken);
    }

    public async Task SaveEmployeeDraftDataAsync(Guid userId, JsonElement formData, string accessToken, CancellationToken cancellationToken = default)
    {
        await SaveDraftDataAsync(userId, formData, accessToken, "employee_drafts", includeEmployeeSubmissionId: false, cancellationToken: cancellationToken);
    }

    private async Task SaveDraftDataAsync(
        Guid userId,
        JsonElement formData,
        string accessToken,
        string table,
        bool includeEmployeeSubmissionId,
        CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        Guid? employeeSubmissionId = null;
        if (formData.ValueKind == JsonValueKind.Object
            && formData.TryGetProperty("employee_submission_id", out var sourceId)
            && sourceId.ValueKind == JsonValueKind.String
            && Guid.TryParse(sourceId.GetString(), out var parsedSourceId))
        {
            employeeSubmissionId = parsedSourceId;
        }

        using var request = CreateRequest(HttpMethod.Post,
            new Uri(projectUrl, $"/rest/v1/{table}?on_conflict=user_id"), accessToken);
        var payload = new Dictionary<string, object?>
        {
            ["user_id"] = userId,
            ["form_data"] = formData,
            ["updated_at"] = DateTimeOffset.UtcNow
        };
        if (includeEmployeeSubmissionId)
            payload["employee_submission_id"] = employeeSubmissionId;
        request.Content = JsonContent.Create(payload);
        request.Headers.Add("Prefer", "resolution=merge-duplicates,return=minimal");
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteDraftAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default)
    {
        await DeleteDraftFromTableAsync("validation_drafts", userId, accessToken, cancellationToken);
    }

    public async Task DeleteEmployeeDraftAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            await DeleteDraftFromTableAsync("employee_drafts", userId, accessToken, cancellationToken);
        }
        catch (SupabaseRestException exception) when (exception.SupabaseStatusCode == HttpStatusCode.NotFound)
        {
            // Older deployments use the legacy table until the migration is run.
        }

        // Remove a legacy employee draft after a successful submission so it is
        // not restored by the compatibility fallback on a later visit.
        await DeleteDraftFromTableAsync("validation_drafts", userId, accessToken, cancellationToken);
    }

    private async Task<JsonElement?> GetDraftDataFromTableAsync(
        string table,
        Guid userId,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        using var request = CreateRequest(HttpMethod.Get,
            new Uri(projectUrl, $"/rest/v1/{table}?select=form_data&user_id=eq.{userId}"), accessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        if (document.RootElement.GetArrayLength() == 0) return null;
        return document.RootElement[0].GetProperty("form_data").Clone();
    }

    private async Task<EmployeeDraftRecord?> GetDraftRecordFromTableAsync(
        string table,
        Guid userId,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        try
        {
            using var request = CreateRequest(HttpMethod.Get,
                new Uri(projectUrl, $"/rest/v1/{table}?select=form_data,created_at,updated_at&user_id=eq.{userId}"), accessToken);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            return await ReadDraftRecordAsync(response, cancellationToken);
        }
        catch (SupabaseRestException exception) when (
            IsMissingColumn(exception, "created_at")
            || IsMissingColumn(exception, "updated_at"))
        {
            // Preserve the actual draft data on older deployments even when
            // timestamp columns have not been added yet.
            using var request = CreateRequest(HttpMethod.Get,
                new Uri(projectUrl, $"/rest/v1/{table}?select=form_data&user_id=eq.{userId}"), accessToken);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            if (document.RootElement.GetArrayLength() == 0) return null;
            var now = DateTime.UtcNow;
            return new EmployeeDraftRecord
            {
                FormData = document.RootElement[0].GetProperty("form_data").Clone(),
                CreatedAt = now,
                UpdatedAt = now
            };
        }
    }

    private static async Task<EmployeeDraftRecord?> ReadDraftRecordAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(cancellationToken),
            cancellationToken: cancellationToken);
        if (document.RootElement.GetArrayLength() == 0) return null;
        return document.RootElement[0].Deserialize<EmployeeDraftRecord>();
    }

    private async Task DeleteDraftFromTableAsync(
        string table,
        Guid userId,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        using var request = CreateRequest(HttpMethod.Delete,
            new Uri(projectUrl, $"/rest/v1/{table}?user_id=eq.{userId}"), accessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task<IReadOnlyList<T>> ListAllServiceRoleRowsAsync<T>(
        string table,
        string? department,
        CancellationToken cancellationToken,
        string orderBy = "created_at.desc,id.desc")
    {
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey))
            throw new InvalidOperationException("Administrator reporting requires Supabase:ServiceRoleKey in server-side configuration.");

        var projectUrl = GetProjectUrl();
        var records = new List<T>();
        const int pageSize = 1000;
        var departmentFilter = string.IsNullOrWhiteSpace(department)
            ? string.Empty
            : $"&department={Uri.EscapeDataString($"eq.{department}")}";
        for (var offset = 0; ; offset += pageSize)
        {
            using var request = CreateServiceRoleRequest(
                HttpMethod.Get,
                new Uri(projectUrl, $"/rest/v1/{table}?select=*{departmentFilter}&order={orderBy}"),
                offset,
                offset + pageSize - 1);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<List<T>>(cancellationToken: cancellationToken) ?? [];
            records.AddRange(page);
            if (page.Count < pageSize) return records;
            if (records.Count >= 20_000)
                throw new InvalidOperationException("Too many records to load at once. Filter the export by department.");
        }
    }

    private async Task<int> NormalizeFormDataTableAsync(
        string table,
        FormDataNormalizer normalize,
        CancellationToken cancellationToken)
    {
        var rows = await ListRawFormDataRowsAsync(table, cancellationToken);
        var normalizedCount = 0;
        foreach (var row in rows)
        {
            if (!normalize(row.FormData, out var normalized)) continue;
            var keyName = IsDraftTable(table) ? "user_id" : "id";
            var key = IsDraftTable(table) ? row.UserId : row.Id;
            if (key is null) continue;

            var projectUrl = GetProjectUrl();
            using var request = CreateServiceRoleRequest(
                HttpMethod.Patch,
                new Uri(projectUrl, $"/rest/v1/{table}?{keyName}=eq.{key}"));
            var payload = new Dictionary<string, object?> { ["form_data"] = normalized };
            if (table != "validation_submissions") payload["updated_at"] = DateTimeOffset.UtcNow;
            request.Content = JsonContent.Create(payload);
            request.Headers.Add("Prefer", "return=minimal");
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            normalizedCount++;
        }
        return normalizedCount;
    }

    private async Task<int> NormalizeDepartmentTableAsync(
        string table,
        CancellationToken cancellationToken)
    {
        var rows = await ListRawDepartmentRowsAsync(table, cancellationToken);
        var normalizedCount = 0;
        foreach (var row in rows)
        {
            var departmentChanged = string.Equals(row.Department, "Logistic", StringComparison.OrdinalIgnoreCase);
            var formDataChanged = FormDepartmentDataNormalizer.TryNormalize(row.FormData, out var normalizedFormData);
            if (!departmentChanged && !formDataChanged) continue;

            var keyName = IsDraftTable(table) ? "user_id" : "id";
            var key = IsDraftTable(table) ? row.UserId : row.Id;
            if (key is null) continue;

            var payload = new Dictionary<string, object?>();
            if (departmentChanged) payload["department"] = "Logistics";
            if (formDataChanged) payload["form_data"] = normalizedFormData;
            if (table != "validation_submissions") payload["updated_at"] = DateTimeOffset.UtcNow;

            var projectUrl = GetProjectUrl();
            using var request = CreateServiceRoleRequest(
                HttpMethod.Patch,
                new Uri(projectUrl, $"/rest/v1/{table}?{keyName}=eq.{key}"));
            request.Content = JsonContent.Create(payload);
            request.Headers.Add("Prefer", "return=minimal");
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            normalizedCount++;
        }

        return normalizedCount;
    }

    private async Task<IReadOnlyList<StoredFormDataRow>> ListRawFormDataRowsAsync(
        string table,
        CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        var records = new List<StoredFormDataRow>();
        const int pageSize = 1000;
        for (var offset = 0; ; offset += pageSize)
        {
            var select = IsDraftTable(table) ? "user_id,form_data" : "id,user_id,form_data";
            using var request = CreateServiceRoleRequest(
                HttpMethod.Get,
                new Uri(projectUrl, $"/rest/v1/{table}?select={select}"),
                offset,
                offset + pageSize - 1);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<List<StoredFormDataRow>>(cancellationToken: cancellationToken) ?? [];
            records.AddRange(page);
            if (page.Count < pageSize) return records;
        }
    }

    private async Task<IReadOnlyList<StoredDepartmentDataRow>> ListRawDepartmentRowsAsync(
        string table,
        CancellationToken cancellationToken)
    {
        var projectUrl = GetProjectUrl();
        var records = new List<StoredDepartmentDataRow>();
        const int pageSize = 1000;
        for (var offset = 0; ; offset += pageSize)
        {
            var select = IsDraftTable(table)
                ? "user_id,form_data"
                : "id,user_id,department,form_data";
            using var request = CreateServiceRoleRequest(
                HttpMethod.Get,
                new Uri(projectUrl, $"/rest/v1/{table}?select={select}"),
                offset,
                offset + pageSize - 1);
            using var response = await http.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var page = await response.Content.ReadFromJsonAsync<List<StoredDepartmentDataRow>>(cancellationToken: cancellationToken) ?? [];
            records.AddRange(page);
            if (page.Count < pageSize) return records;
        }
    }

    private sealed class StoredFormDataRow
    {
        [JsonPropertyName("id")]
        public Guid? Id { get; init; }

        [JsonPropertyName("user_id")]
        public Guid? UserId { get; init; }

        [JsonPropertyName("form_data")]
        public JsonElement FormData { get; init; }
    }

    private sealed class StoredDepartmentDataRow
    {
        [JsonPropertyName("id")]
        public Guid? Id { get; init; }

        [JsonPropertyName("user_id")]
        public Guid? UserId { get; init; }

        [JsonPropertyName("department")]
        public string? Department { get; init; }

        [JsonPropertyName("form_data")]
        public JsonElement FormData { get; init; }
    }

    private delegate bool FormDataNormalizer(JsonElement source, out JsonElement normalized);

    private static bool IsDraftTable(string table) =>
        table is "validation_drafts" or "employee_drafts";

    private static bool IsMissingColumn(SupabaseRestException exception, string column)
    {
        if (exception.SupabaseStatusCode != HttpStatusCode.BadRequest)
            return false;

        var body = exception.ResponseBody ?? string.Empty;
        return body.Contains(column, StringComparison.OrdinalIgnoreCase)
            && (body.Contains("column", StringComparison.OrdinalIgnoreCase)
                || body.Contains("schema cache", StringComparison.OrdinalIgnoreCase));
    }

    private Uri GetProjectUrl()
    {
        if (!Uri.TryCreate(_settings.Url, UriKind.Absolute, out var projectUrl) || string.IsNullOrWhiteSpace(_settings.AnonKey))
            throw new InvalidOperationException("Supabase is not configured. Set Supabase:Url and Supabase:AnonKey in user secrets or environment variables.");
        return projectUrl;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string accessToken)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("apikey", _settings.AnonKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return request;
    }

    private HttpRequestMessage CreateServiceRoleRequest(HttpMethod method, Uri uri, int? rangeStart = null, int? rangeEnd = null)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("apikey", _settings.ServiceRoleKey);
        if (!_settings.ServiceRoleKey.StartsWith("sb_", StringComparison.OrdinalIgnoreCase))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ServiceRoleKey);
        if (rangeStart.HasValue && rangeEnd.HasValue)
        {
            // PostgREST uses the non-byte "items" range unit. Add the raw range without
            // .NET's standard Range parser, which only accepts values such as "bytes=0-999".
            request.Headers.TryAddWithoutValidation("Range-Unit", "items");
            request.Headers.TryAddWithoutValidation("Range", $"{rangeStart}-{rangeEnd}");
        }
        return request;
    }

    private void EnsureDepartmentLookupConfigured(string department)
    {
        if (string.IsNullOrWhiteSpace(department))
            throw new InvalidOperationException("An assigned department is required for employee form access.");
        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey))
            throw new InvalidOperationException("Department-scoped employee form access requires Supabase:ServiceRoleKey in server-side configuration.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new SupabaseRestException(response.StatusCode, responseBody);
    }
}

public sealed class SupabaseRestException(HttpStatusCode statusCode, string responseBody)
    : HttpRequestException($"Supabase REST request failed with HTTP {(int)statusCode} ({statusCode}).", null, statusCode)
{
    public HttpStatusCode SupabaseStatusCode { get; } = statusCode;
    public string ResponseBody { get; } = responseBody;
}
