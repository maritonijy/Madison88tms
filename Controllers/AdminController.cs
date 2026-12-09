using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using SupervisorValidation.Models;
using SupervisorValidation.Services;

namespace SupervisorValidation.Controllers;

[Authorize(Policy = "AdminOnly")]
public sealed class AdminController(
    ISupabaseAuthService auth,
    IValidationSubmissionService submissions,
    IAuditLogService audit,
    IAdminAccountStore adminAccounts,
    ILogger<AdminController> logger) : Controller
{
    private const int AuditPageSize = 5;
    private const int DashboardAuditPageSize = 5;
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    [HttpGet("/admin", Name = "AdminDashboardPage")]
    public async Task<IActionResult> Dashboard(
        [FromQuery] int auditPage = 1,
        CancellationToken cancellationToken = default)
    {
        // Storage availability is tracked per request scope, so confirm it before
        // deciding whether the dashboard can show the recent audit entries.
        await audit.InitializeAsync(cancellationToken);

        var data = await LoadAsync(cancellationToken);
        var records = BuildRecords(data.EmployeeSubmissions, data.Accounts).ToArray();
        var forms = records.Select(record => ExcelWorkbookBuilder.DeserializeEmployeeForm(record.FormDataJson)).ToArray();

        var departmentNames = ValidationFormViewModel.DepartmentRoles.Keys
            .Concat(records.Select(record => record.Department))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var departmentStats = departmentNames
            .Select(name => BuildDepartmentStat(name, records, forms))
            .ToArray();

        var allActivities = forms.SelectMany(form => form.Activities).ToArray();
        var delayedActivities = allActivities
            .Where(activity => !string.IsNullOrWhiteSpace(activity.DelayCause) && activity.DelayCause != "N")
            .ToArray();
        var delayGroups = delayedActivities
            .GroupBy(activity => ExcelWorkbookBuilder.DisplayEmployeeDelayCause(activity.DelayCause, activity.OtherDelayCause))
            .OrderByDescending(group => group.Count())
            .Take(6)
            .ToArray();
        var delayTotal = Math.Max(1, delayedActivities.Length);

        var todayUtc = DateTime.UtcNow.Date;
        var dailyVolume = Enumerable.Range(0, 14)
            .Select(offset => todayUtc.AddDays(offset - 13))
            .Select(day =>
            {
                var count = records.Count(record => record.CreatedAt.ToUniversalTime().Date == day);
                return new { Day = day, Count = count };
            })
            .ToArray();
        var dailyPeak = Math.Max(1, dailyVolume.Max(item => item.Count));

        var dashboardAuditPage = Math.Max(1, auditPage);
        IReadOnlyList<AuditLogEntry> recentAudit = [];
        var recentAuditTotal = 0;
        if (audit.IsConfigured && audit.IsAvailable)
        {
            var auditResult = await audit.SearchAsync(
                new AuditLogQuery(Page: dashboardAuditPage, PageSize: DashboardAuditPageSize),
                cancellationToken);
            recentAudit = auditResult.Entries;
            recentAuditTotal = auditResult.Total;
        }

        var model = new AdminDashboardViewModel
        {
            TotalAccounts = data.Accounts.Count,
            EmployeeAccounts = data.Accounts.Count(account => account.AccountType == "Employee"),
            SupervisorAccounts = data.Accounts.Count(account => account.AccountType == "Supervisor"),
            ManagerAccounts = data.Accounts.Count(account => account.AccountType == "Manager"),
            TotalEmployeeSubmissions = records.Length,
            TotalSupervisorSubmissions = data.SupervisorSubmissions.Count,
            DistinctEmployeesWithSubmissions = records.Select(record => record.UserId).Distinct().Count(),
            DepartmentsWithData = records.Select(record => record.Department)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            SubmissionsLast7Days = records.Count(record => record.CreatedAt >= DateTime.UtcNow.AddDays(-7)),
            SubmissionsToday = records.Count(record => record.CreatedAt.ToUniversalTime().Date == todayUtc),
            AverageActiveMinutes = allActivities.Length == 0 ? 0 : allActivities.Average(activity => (double)activity.ActiveMinutes),
            AverageWaitingMinutes = allActivities.Length == 0 ? 0 : allActivities.Average(activity => (double)activity.WaitingMinutes),
            TotalWaitingHours = allActivities.Sum(activity => (double)activity.WaitingMinutes) / 60,
            AverageTasksPerResponse = forms.Length == 0 ? 0 : forms.Average(form => form.Activities.Count),
            Departments = departmentStats,
            DelayCauses = delayGroups
                .Select(group => new AdminChartBarViewModel
                {
                    Label = group.Key,
                    Value = group.Count(),
                    ValueText = $"{group.Count()} ({group.Count() * 100.0 / delayTotal:0.#}%)",
                    Percent = group.Count() * 100.0 / delayTotal
                })
                .ToArray(),
            DailyVolume = dailyVolume
                .Select(item => new AdminChartBarViewModel
                {
                    Label = item.Day.ToString("dd MMM", CultureInfo.InvariantCulture),
                    Value = item.Count,
                    ValueText = item.Count.ToString(CultureInfo.InvariantCulture),
                    Percent = item.Count * 100.0 / dailyPeak
                })
                .ToArray(),
            RecentSubmissions = records
                .OrderByDescending(record => record.CreatedAt)
                .Take(8)
                .Select(record => new AdminActivityItemViewModel
                {
                    Title = string.IsNullOrWhiteSpace(record.EmployeeName) ? record.Email : record.EmployeeName,
                    Subtitle = string.IsNullOrWhiteSpace(record.Position) ? record.Email : record.Position,
                    Department = record.Department,
                    OccurredAt = record.CreatedAt
                })
                .ToArray(),
            RecentAudit = recentAudit,
            AuditPage = dashboardAuditPage,
            AuditPageSize = DashboardAuditPageSize,
            AuditTotal = recentAuditTotal,
            AuditConfigured = audit.IsConfigured && audit.IsAvailable,
            AuditWarning = audit.ConfigurationWarning ?? audit.AvailabilityWarning,
            DataWarning = data.Warning
        };

        await AuditAsync("Admin", "Opened admin dashboard", "Dashboard", null,
            $"{model.TotalEmployeeSubmissions} employee response(s) across {model.DepartmentsWithData} department(s).");
        return View(model);
    }

    [HttpGet("/admin/employees", Name = "AdminEmployeesPage")]
    public async Task<IActionResult> Employees(
        [FromQuery] string? department,
        [FromQuery] string? q,
        CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var records = BuildRecords(data.EmployeeSubmissions, data.Accounts).ToArray();
        var directory = BuildDirectoryRows(data.Accounts, records)
            .Where(row => string.IsNullOrWhiteSpace(department)
                || string.Equals(row.Department, department, StringComparison.OrdinalIgnoreCase))
            .Where(row => string.IsNullOrWhiteSpace(q)
                || Matches(row, q))
            .OrderBy(row => row.Department, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var createdAccounts = (await adminAccounts.ListCreatedAccountsAsync(200, cancellationToken))
            .Select(account => new AdminCreatedAccountRowViewModel
            {
                Id = account.Id,
                Email = account.Email,
                UserId = account.UserId,
                Role = account.Role,
                Department = account.Department,
                CreatedBy = account.CreatedBy,
                CreatedAt = account.CreatedAt
            })
            .ToArray();

        var model = new AdminEmployeesViewModel
        {
            Department = department ?? string.Empty,
            Query = q ?? string.Empty,
            Rows = directory,
            Departments = ValidationFormViewModel.DepartmentRoles.Keys
                .Concat(records.Select(record => record.Department))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            Roles = ["Employee", "Supervisor", "Manager"],
            CreatedAccounts = createdAccounts,
            TotalSubmissions = records.Length,
            LoadedSubmissions = records.Count(record => string.IsNullOrWhiteSpace(department)
                || string.Equals(record.Department, department, StringComparison.OrdinalIgnoreCase)),
            DataWarning = data.Warning,
            CreatedAccountsWarning = adminAccounts.ConfigurationWarning
                ?? (adminAccounts.IsAvailable ? null
                    : "Administrator account records are stored in a dedicated table that could not be reached. Accounts can still be created; only the record is skipped.")
        };

        await AuditAsync("Admin", "Viewed employee directory", "Directory", null,
            $"Filter department: {(string.IsNullOrWhiteSpace(department) ? "all" : department)}; search: {(string.IsNullOrWhiteSpace(q) ? "none" : q)}; {directory.Length} employee(s).");
        return View(model);
    }

    [HttpPost("/admin/employees/add", Name = "AdminCreateEmployee")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("form-actions")]
    public async Task<IActionResult> CreateEmployee(
        AdminCreateEmployeeViewModel model,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            TempData["AdminEmployeeError"] = string.Join(" ", ModelState.Values
                .SelectMany(entry => entry.Errors)
                .Select(error => error.ErrorMessage)
                .Where(message => !string.IsNullOrWhiteSpace(message)));
            return RedirectToRoute("AdminEmployeesPage");
        }

        var email = model.Email.Trim();
        try
        {
            if (await auth.AccountExistsAsync(email, cancellationToken))
            {
                TempData["AdminEmployeeError"] = $"{email} is already registered. Use a different email address.";
                await AuditAsync("Admin", "Employee account creation rejected", "Account", null,
                    $"{email} was already registered; no account was created.", false);
                return RedirectToRoute("AdminEmployeesPage");
            }

            var userId = await auth.CreateAccountAsync(
                email, model.Password, model.Role, model.Department, cancellationToken);

            Guid? createdByUserId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed)
                ? parsed
                : null;
            await adminAccounts.RecordCreatedAccountAsync(
                email,
                userId == Guid.Empty ? null : userId,
                model.Role,
                model.Department,
                createdByUserId,
                User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
                cancellationToken);

            TempData["AdminEmployeeNotice"] =
                $"An account for {email} was created with the {model.Role} role in {model.Department}. The employee can sign in now with the password you set.";
            await AuditAsync("Admin", "Created employee account", "Account",
                userId == Guid.Empty ? null : userId.ToString(),
                $"{email} created with role {model.Role} in {model.Department}.");
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Supabase rejected an administrator account creation with HTTP status {StatusCode}.", exception.StatusCode);
            TempData["AdminEmployeeError"] = $"The account could not be created: {exception.Message}";
            await AuditAsync("Admin", "Employee account creation failed", "Account", null,
                $"{email}: {exception.Message}", false);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Administrator account creation could not reach Supabase.");
            TempData["AdminEmployeeError"] = "Could not connect to the account service. Try again.";
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Administrator account creation configuration is incomplete: {ConfigurationError}", exception.Message);
            TempData["AdminEmployeeError"] = exception.Message;
        }
        catch (ArgumentException exception)
        {
            TempData["AdminEmployeeError"] = exception.Message;
        }

        return RedirectToRoute("AdminEmployeesPage");
    }

    [HttpGet("/admin/departments", Name = "AdminDepartmentsPage")]
    public async Task<IActionResult> Departments(CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var records = BuildRecords(data.EmployeeSubmissions, data.Accounts).ToArray();
        var forms = records.Select(record => ExcelWorkbookBuilder.DeserializeEmployeeForm(record.FormDataJson)).ToArray();
        var departmentNames = ValidationFormViewModel.DepartmentRoles.Keys
            .Concat(records.Select(record => record.Department))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var model = new AdminDepartmentsViewModel
        {
            Departments = departmentNames
                .Select(name => BuildDepartmentStat(name, records, forms))
                .ToArray(),
            TotalResponses = records.Length,
            DataWarning = data.Warning
        };

        await AuditAsync("Admin", "Viewed department statistics", "Department", null,
            $"{model.Departments.Count} department(s) reviewed.");
        return View(model);
    }

    [HttpGet("/admin/audit", Name = "AdminAuditPage")]
    public async Task<IActionResult> Audit(
        [FromQuery] string? email,
        [FromQuery] string? action,
        [FromQuery] string? category,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        CancellationToken cancellationToken = default)
    {
        var query = new AuditLogQuery(
            email?.Trim() ?? string.Empty,
            category?.Trim() ?? string.Empty,
            action?.Trim() ?? string.Empty,
            from?.Date,
            to?.Date.AddDays(1),
            Math.Max(1, page),
            AuditPageSize);

        var (entries, total) = await audit.SearchAsync(query, cancellationToken);
        var model = new AdminAuditViewModel
        {
            Entries = entries,
            Total = total,
            Page = query.Page,
            PageSize = AuditPageSize,
            Email = query.Email,
            Action = query.Action,
            Category = query.Category,
            From = from?.Date,
            To = to?.Date,
            Actions = await audit.ListDistinctAsync("action", cancellationToken),
            Categories = await audit.ListDistinctAsync("category", cancellationToken),
            AuditConfigured = audit.IsConfigured && audit.IsAvailable,
            AuditWarning = audit.ConfigurationWarning ?? audit.AvailabilityWarning
        };

        await AuditAsync("Admin", "Viewed audit log", "AuditLog", null,
            $"Page {model.Page} of {model.PageCount}; {total} matching entr(y/ies).");
        return View(model);
    }

    [HttpGet("/admin/export/employees", Name = "AdminExportEmployees")]
    public async Task<IActionResult> ExportEmployees(
        [FromQuery] string? department,
        CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var records = BuildRecords(data.EmployeeSubmissions, data.Accounts)
            .Where(record => string.IsNullOrWhiteSpace(department)
                || string.Equals(record.Department, department, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(record => record.CreatedAt)
            .ToArray();
        var forms = records.Select(record => ExcelWorkbookBuilder.DeserializeEmployeeForm(record.FormDataJson)).ToArray();

        var sheets = new List<ExcelWorksheetExport>
        {
            BuildSummarySheet(records, forms, data, department),
            BuildDirectorySheet(BuildDirectoryRows(data.Accounts, records)
                .OrderBy(row => row.Department, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray()),
            ExcelWorkbookBuilder.BuildEmployeeResponseSheet("All Responses", records)
        };

        if (string.IsNullOrWhiteSpace(department))
        {
            foreach (var group in records
                .GroupBy(record => record.Department, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(group.Key)) continue;
                sheets.Add(ExcelWorkbookBuilder.BuildEmployeeResponseSheet(
                    SanitizeSheetName(group.Key),
                    group.OrderByDescending(record => record.CreatedAt).ToArray()));
            }
        }

        var bytes = ExcelWorkbookBuilder.CreateWorkbook(sheets);
        var token = string.IsNullOrWhiteSpace(department)
            ? "AllEmployees"
            : ExcelWorkbookBuilder.ExcelFileToken(department);
        await AuditAsync("Exports", "Exported employee data to Excel", "Export",
            string.IsNullOrWhiteSpace(department) ? "all" : department,
            $"{(string.IsNullOrWhiteSpace(department) ? "All departments" : department)}: {records.Length} response(s), {sheets.Count} worksheet(s).");

        return File(bytes, ExcelContentType, $"Madison88_EmployeeData_{token}_{DateTimeOffset.UtcNow:yyyyMMdd}.xlsx");
    }

    [HttpGet("/admin/export/department/{department}", Name = "AdminExportDepartment")]
    public Task<IActionResult> ExportDepartment([FromRoute] string department, CancellationToken cancellationToken) =>
        ExportEmployees(department, cancellationToken);

    [HttpGet("/admin/export/audit", Name = "AdminExportAudit")]
    public async Task<IActionResult> ExportAudit(
        [FromQuery] string? email,
        [FromQuery] string? action,
        [FromQuery] string? category,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        await audit.InitializeAsync(cancellationToken);
        if (!audit.IsConfigured || !audit.IsAvailable)
            return Problem(
                audit.ConfigurationWarning ?? audit.AvailabilityWarning,
                statusCode: StatusCodes.Status503ServiceUnavailable);

        var (entries, total) = await audit.SearchAsync(new AuditLogQuery(
            email?.Trim() ?? string.Empty,
            category?.Trim() ?? string.Empty,
            action?.Trim() ?? string.Empty,
            from?.Date,
            to?.Date.AddDays(1),
            1,
            5000), cancellationToken);

        var rows = new List<List<string?>>
        {
            new()
            {
                "Date and Time (Local)", "Email", "Account Type", "Department", "Category", "Action",
                "Entity Type", "Entity ID", "Details", "IP Address", "User Agent", "Result"
            }
        };
        rows.AddRange(entries.Select(entry => new List<string?>
        {
            entry.OccurredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            entry.Email,
            entry.AccountType,
            entry.Department,
            entry.Category,
            entry.Action,
            entry.EntityType,
            entry.EntityId,
            entry.Details,
            entry.IpAddress,
            entry.UserAgent,
            entry.Succeeded ? "Success" : "Failed"
        }));

        var bytes = ExcelWorkbookBuilder.CreateWorkbook(
            [new ExcelWorksheetExport("Audit Log", rows)]);
        await AuditAsync("Exports", "Exported audit log to Excel", "AuditLog", null,
            $"{entries.Count} of {total} matching entr(y/ies) exported.");

        return File(bytes, ExcelContentType, $"Madison88_AuditLog_{DateTimeOffset.UtcNow:yyyyMMdd}.xlsx");
    }

    private async Task<AdminData> LoadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SupabaseAccountRecord> accounts = [];
        IReadOnlyList<EmployeeSubmission> employeeSubmissions = [];
        IReadOnlyList<ValidationSubmission> supervisorSubmissions = [];
        string? warning = null;

        try
        {
            accounts = await auth.ListAccountsAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            logger.LogError(exception, "Administrator account directory could not be loaded from Supabase.");
            warning = "The account directory could not be loaded from Supabase. Check the service role key and hosting email settings.";
        }

        try
        {
            employeeSubmissions = await submissions.ListAllEmployeeSubmissionsAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            logger.LogError(exception, "Administrator employee responses could not be loaded from Supabase.");
            warning ??= "Employee responses could not be loaded from Supabase.";
        }

        try
        {
            supervisorSubmissions = await submissions.ListAllSupervisorSubmissionsAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            logger.LogWarning(exception, "Administrator supervisor responses could not be loaded from Supabase.");
        }

        return new AdminData(accounts, employeeSubmissions, supervisorSubmissions, warning);
    }

    private static IReadOnlyList<EmployeeDepartmentFormRecordViewModel> BuildRecords(
        IReadOnlyList<EmployeeSubmission> submissions,
        IReadOnlyList<SupabaseAccountRecord> accounts)
    {
        var emails = accounts.ToDictionary(account => account.Id, account => account.Email);
        return submissions
            .Select(submission => new EmployeeDepartmentFormRecordViewModel
            {
                Id = submission.Id,
                UserId = submission.UserId,
                Email = emails.GetValueOrDefault(submission.UserId, string.Empty),
                EmployeeName = submission.EmployeeName,
                Department = submission.Department,
                Position = submission.Position,
                StudyDate = submission.StudyDate,
                CreatedAt = submission.CreatedAt,
                FormDataJson = submission.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    ? "{}"
                    : submission.FormData.GetRawText()
            })
            .ToArray();
    }

    private static IReadOnlyList<AdminAccountRowViewModel> BuildDirectoryRows(
        IReadOnlyList<SupabaseAccountRecord> accounts,
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records)
    {
        var byUser = records
            .GroupBy(record => record.UserId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(record => record.CreatedAt).ToArray());

        return accounts
            .Where(account => account.AccountType == "Employee")
            .Select(account =>
            {
                var userRecords = byUser.GetValueOrDefault(account.Id, []);
                var latest = userRecords.FirstOrDefault();
                return new AdminAccountRowViewModel
                {
                    UserId = account.Id,
                    Email = account.Email,
                    Name = string.IsNullOrWhiteSpace(latest?.EmployeeName) ? "(no form submitted yet)" : latest!.EmployeeName,
                    AccountType = account.AccountType,
                    Department = string.IsNullOrWhiteSpace(latest?.Department) ? account.Department : latest!.Department,
                    Position = latest?.Position ?? string.Empty,
                    SubmissionCount = userRecords.Length,
                    LastSubmissionAt = latest?.CreatedAt,
                    JoinedAt = account.CreatedAt,
                    LastSignInAt = account.LastSignInAt
                };
            })
            .ToArray();
    }

    private static bool Matches(AdminAccountRowViewModel row, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var term = query.Trim();
        return row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.Email.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.Department.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.Position.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private static AdminDepartmentStatViewModel BuildDepartmentStat(
        string department,
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records,
        IReadOnlyList<EmployeeFormDataViewModel> forms)
    {
        var indexes = records
            .Select((record, index) => (record, index))
            .Where(item => string.Equals(item.record.Department, department, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var activities = indexes.SelectMany(item => forms[item.index].Activities).ToArray();
        var delayed = activities.Count(activity =>
            !string.IsNullOrWhiteSpace(activity.DelayCause) && activity.DelayCause != "N");
        return new AdminDepartmentStatViewModel
        {
            Department = department,
            Employees = indexes.Select(item => item.record.UserId).Distinct().Count(),
            ResponseCount = indexes.Length,
            AverageActiveMinutes = activities.Length == 0 ? 0 : activities.Average(activity => (double)activity.ActiveMinutes),
            AverageWaitingMinutes = activities.Length == 0 ? 0 : activities.Average(activity => (double)activity.WaitingMinutes),
            DelayRate = activities.Length == 0 ? 0 : delayed * 100.0 / activities.Length,
            LastSubmissionAt = indexes.Length == 0
                ? null
                : indexes.Max(item => item.record.CreatedAt)
        };
    }

    private static ExcelWorksheetExport BuildSummarySheet(
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records,
        IReadOnlyList<EmployeeFormDataViewModel> forms,
        AdminData data,
        string? departmentFilter)
    {
        var rows = new List<List<string?>>
        {
            new() { "Madison88 - Time and Motion Study - Data Export" },
            new() { "Generated", DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) },
            new() { "Scope", string.IsNullOrWhiteSpace(departmentFilter) ? "All departments" : departmentFilter },
            new() { "Employee responses", records.Count.ToString(CultureInfo.InvariantCulture) },
            new() { "Distinct employees with responses", records.Select(record => record.UserId).Distinct().Count().ToString(CultureInfo.InvariantCulture) },
            new() { "Registered employee accounts", data.Accounts.Count(account => account.AccountType == "Employee").ToString(CultureInfo.InvariantCulture) },
            new() { "Departments with responses", records.Select(record => record.Department).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString(CultureInfo.InvariantCulture) },
            new(),
            new() { "Department", "Employees", "Responses", "Avg active minutes", "Avg waiting minutes", "Delay rate (%)", "Last submission" }
        };

        var departmentNames = ValidationFormViewModel.DepartmentRoles.Keys
            .Concat(records.Select(record => record.Department))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);
        foreach (var department in departmentNames)
        {
            var stat = BuildDepartmentStat(department, records, forms);
            rows.Add(new List<string?>
            {
                stat.Department,
                stat.Employees.ToString(CultureInfo.InvariantCulture),
                stat.ResponseCount.ToString(CultureInfo.InvariantCulture),
                stat.AverageActiveMinutes.ToString("0.##", CultureInfo.InvariantCulture),
                stat.AverageWaitingMinutes.ToString("0.##", CultureInfo.InvariantCulture),
                stat.DelayRate.ToString("0.#", CultureInfo.InvariantCulture),
                stat.LastSubmissionAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty
            });
        }

        return new ExcelWorksheetExport("Summary", rows);
    }

    private static ExcelWorksheetExport BuildDirectorySheet(IReadOnlyList<AdminAccountRowViewModel> rows)
    {
        var sheetRows = new List<List<string?>>
        {
            new()
            {
                "Employee Name", "Email", "Department", "Position", "Responses",
                "Last Submission", "Registered On", "Last Sign-in"
            }
        };
        sheetRows.AddRange(rows.Select(row => new List<string?>
        {
            row.Name,
            row.Email,
            row.Department,
            row.Position,
            row.SubmissionCount.ToString(CultureInfo.InvariantCulture),
            row.LastSubmissionAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty,
            row.JoinedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty,
            row.LastSignInAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty
        }));
        return new ExcelWorksheetExport("Employee Directory", sheetRows);
    }

    private static string SanitizeSheetName(string name)
    {
        var safeName = new string(name
            .Where(character => character is not '[' and not ']' and not ':' and not '*' and not '?' and not '/' and not '\\')
            .ToArray()).Trim('\'');
        return string.IsNullOrWhiteSpace(safeName) ? "Department" : safeName;
    }

    private Task AuditAsync(
        string category,
        string action,
        string entityType,
        string? entityId,
        string details,
        bool succeeded = true)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed)
            ? parsed
            : null;
        return audit.RecordAsync(new AuditLogEvent(
            userId,
            User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
            User.FindFirstValue("account_type") ?? "Admin",
            string.Empty,
            category,
            action,
            entityType,
            entityId,
            details,
            succeeded), HttpContext);
    }

    private sealed record AdminData(
        IReadOnlyList<SupabaseAccountRecord> Accounts,
        IReadOnlyList<EmployeeSubmission> EmployeeSubmissions,
        IReadOnlyList<ValidationSubmission> SupervisorSubmissions,
        string? Warning);
}
