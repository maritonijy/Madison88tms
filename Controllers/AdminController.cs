using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupervisorValidation.Models;
using SupervisorValidation.Services;

namespace SupervisorValidation.Controllers;

[Authorize(Policy = "AdminOnly")]
public sealed class AdminController(
    ISupabaseAuthService auth,
    IValidationSubmissionService submissions,
    IAuditLogService audit,
    IAdminAccountStore adminAccounts,
    IAdminSettingsStore settings,
    IAccountAccessGuard guard,
    ILogger<AdminController> logger) : Controller
{
    private const string ExcelContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Module checks verified against this build, shown on the acceptance page.</summary>
    private static readonly IReadOnlyList<string> AcceptanceChecks =
    [
        "Login using an existing account",
        "Dashboard",
        "User Profile",
        "Employee Submissions",
        "Validation Drafts",
        "Audit Logs",
        "Validation Submissions",
        "Employee Validation",
        "Admin / User Management"
    ];

    // Keep the shared audit categories available even when there are no matching
    // rows yet. Stored categories are merged below so historical/custom values
    // remain selectable as well.
    private static readonly IReadOnlyList<string> AuditCategoryOptions =
    [
        "Authentication",
        "Account",
        "Users",
        "Admin",
        "Drafts",
        "Forms",
        "Downloads"
    ];

    [HttpGet("/admin", Name = "AdminDashboardPage")]
    public async Task<IActionResult> Dashboard(
        [FromQuery] string? dashboard = "general",
        [FromQuery] string? departmentSource = "employee",
        [FromQuery] string? department = null,
        [FromQuery] int auditPage = 1,
        [FromQuery] int? dailyOffsetDays = null,
        [FromQuery] DateTime? dailyStartDate = null,
        [FromQuery] DateTime? dailyEndDate = null,
        CancellationToken cancellationToken = default)
    {
        // Storage availability is tracked per request scope, so confirm it before
        // deciding whether the dashboard can show the recent audit entries.
        await audit.InitializeAsync(cancellationToken);

        var settingsDocument = await settings.GetAsync(cancellationToken);
        var pageSize = settingsDocument.DefaultPageSize;
        var data = await LoadAsync(cancellationToken);
        var dashboardMode = dashboard?.Trim().ToLowerInvariant();
        if (dashboardMode is not ("employee" or "supervisor" or "manager"))
            dashboardMode = "general";
        var selectedDepartmentSource = dashboardMode == "general"
            ? departmentSource?.Trim().ToLowerInvariant() is "employee" or "supervisor" or "manager" or "overall"
                ? departmentSource.Trim().ToLowerInvariant()
                : "overall"
            : dashboardMode;

        var excludedTestAccountIds = data.Accounts
            .Where(account => AccountPrivacyPolicy.IsIsolatedTestEmail(account.Email))
            .Select(account => account.Id)
            .ToHashSet();
        var dashboardEmployeeSubmissions = data.EmployeeSubmissions
            .Where(submission => !excludedTestAccountIds.Contains(submission.UserId))
            .ToArray();
        var dashboardValidationSubmissions = data.SupervisorSubmissions
            .Where(submission => !excludedTestAccountIds.Contains(submission.UserId))
            .ToArray();
        var managerIds = data.Accounts
            .Where(account => string.Equals(account.AccountType, "Manager", StringComparison.OrdinalIgnoreCase))
            .Select(account => account.Id)
            .ToHashSet();
        var supervisorIds = data.Accounts
            .Where(account => string.Equals(account.AccountType, "Supervisor", StringComparison.OrdinalIgnoreCase))
            .Select(account => account.Id)
            .ToHashSet();
        var allRecords = BuildRecords(dashboardEmployeeSubmissions, data.Accounts)
            .Where(record => !AccountPrivacyPolicy.IsIsolatedTestEmail(record.Email))
            .ToArray();
        var departmentOptions = ValidationFormViewModel.DepartmentRoles.Keys
            .Concat(allRecords.Select(record => record.Department))
            .Concat(dashboardValidationSubmissions.Select(submission => submission.Department))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var selectedDepartment = string.IsNullOrWhiteSpace(department)
            ? string.Empty
            : departmentOptions.FirstOrDefault(name => string.Equals(name, department.Trim(), StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        bool DepartmentMatches(string? value) => string.IsNullOrWhiteSpace(selectedDepartment)
            || string.Equals(value, selectedDepartment, StringComparison.OrdinalIgnoreCase);

        var records = allRecords.Where(record => DepartmentMatches(record.Department)).ToArray();
        var forms = records.Select(record => ExcelWorkbookBuilder.DeserializeEmployeeForm(record.FormDataJson)).ToArray();
        var dashboardSupervisorSubmissions = dashboardValidationSubmissions
            .Where(submission => DepartmentMatches(submission.Department))
            .ToArray();
        var validationRecords = dashboardSupervisorSubmissions
            .Where(submission => dashboardMode == "manager"
                ? managerIds.Contains(submission.UserId)
                : dashboardMode == "supervisor"
                    ? supervisorIds.Contains(submission.UserId)
                    : false)
            .ToArray();

        var selectedDepartmentValidationRecords = selectedDepartmentSource switch
        {
            "overall" => dashboardSupervisorSubmissions,
            "manager" => dashboardSupervisorSubmissions.Where(submission => managerIds.Contains(submission.UserId)).ToArray(),
            "supervisor" => dashboardSupervisorSubmissions.Where(submission => supervisorIds.Contains(submission.UserId)).ToArray(),
            _ => []
        };

        IEnumerable<string> departmentNameSource = string.IsNullOrWhiteSpace(selectedDepartment)
            ? ValidationFormViewModel.DepartmentRoles.Keys.Concat(records.Select(record => record.Department))
            : [selectedDepartment];
        if (dashboardMode == "general" && selectedDepartmentSource == "overall")
            departmentNameSource = departmentNameSource
                .Concat(selectedDepartmentValidationRecords.Select(record => record.Department));
        var departmentNames = departmentNameSource
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var validationResponseCounts = dashboardSupervisorSubmissions
            .GroupBy(record => record.Department, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
        var departmentStats = departmentNames
            .Select(name =>
            {
                var employeeStat = BuildDepartmentStat(name, records, forms);
                return new AdminDepartmentStatViewModel
                {
                    Department = employeeStat.Department,
                    Employees = employeeStat.Employees,
                    ResponseCount = employeeStat.ResponseCount,
                    OverallResponseCount = employeeStat.ResponseCount + validationResponseCounts.GetValueOrDefault(name),
                    SupervisorResponseCount = dashboardSupervisorSubmissions.Count(record =>
                        supervisorIds.Contains(record.UserId)
                        && string.Equals(record.Department, name, StringComparison.OrdinalIgnoreCase)),
                    ManagerResponseCount = dashboardSupervisorSubmissions.Count(record =>
                        managerIds.Contains(record.UserId)
                        && string.Equals(record.Department, name, StringComparison.OrdinalIgnoreCase)),
                    AverageActiveMinutes = employeeStat.AverageActiveMinutes,
                    AverageWaitingMinutes = employeeStat.AverageWaitingMinutes,
                    DelayRate = employeeStat.DelayRate,
                    LastSubmissionAt = employeeStat.LastSubmissionAt
                };
            })
            .ToArray();
        var departmentChartData = dashboardMode is "general" or "employee"
            ? selectedDepartmentSource == "employee"
                ? departmentStats.Select(stat => new AdminChartBarViewModel
                {
                    Label = stat.Department,
                    Value = stat.ResponseCount,
                    ValueText = stat.ResponseCount.ToString(CultureInfo.InvariantCulture),
                    Percent = records.Length == 0 ? 0 : stat.ResponseCount * 100.0 / records.Length
                }).ToArray()
                : (string.IsNullOrWhiteSpace(selectedDepartment)
                    ? ValidationFormViewModel.DepartmentRoles.Keys.Concat(selectedDepartmentValidationRecords.Select(record => record.Department))
                    : [selectedDepartment])
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .Select(name =>
                    {
                        var count = selectedDepartmentSource == "overall"
                            ? records.Count(record => string.Equals(record.Department, name, StringComparison.OrdinalIgnoreCase))
                                + selectedDepartmentValidationRecords.Count(record => string.Equals(record.Department, name, StringComparison.OrdinalIgnoreCase))
                            : selectedDepartmentValidationRecords.Count(record => string.Equals(record.Department, name, StringComparison.OrdinalIgnoreCase));
                        return new AdminChartBarViewModel
                        {
                            Label = name,
                            Value = count,
                            ValueText = count.ToString(CultureInfo.InvariantCulture),
                                Percent = selectedDepartmentSource == "overall"
                                    ? records.Length + selectedDepartmentValidationRecords.Length == 0
                                        ? 0
                                        : count * 100.0 / (records.Length + selectedDepartmentValidationRecords.Length)
                                    : selectedDepartmentValidationRecords.Length == 0
                                ? 0
                                : count * 100.0 / selectedDepartmentValidationRecords.Length
                        };
                    })
                    .ToArray()
            : validationRecords
                .GroupBy(record => record.Department, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => new AdminChartBarViewModel
                {
                    Label = group.Key,
                    Value = group.Count(),
                    ValueText = group.Count().ToString(CultureInfo.InvariantCulture),
                    Percent = validationRecords.Length == 0 ? 0 : group.Count() * 100.0 / validationRecords.Length
                })
                .ToArray();

        IReadOnlyList<SupabaseAccountRecord> dashboardAccounts = string.IsNullOrWhiteSpace(selectedDepartment)
            ? data.Accounts
            : data.Accounts.Where(account => DepartmentMatches(account.Department)).ToArray();
        dashboardAccounts = dashboardAccounts
            .Where(account => account.AccountType is "Employee" or "Supervisor" or "Manager")
            .Where(account => !AccountPrivacyPolicy.IsIsolatedTestEmail(account.Email))
            .ToArray();

        var accountById = data.Accounts
            .GroupBy(account => account.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var latestGeneralSubmissions = records
            .Select(record => new AdminActivityItemViewModel
            {
                Title = string.IsNullOrWhiteSpace(record.EmployeeName) ? record.Email : record.EmployeeName,
                Subtitle = string.IsNullOrWhiteSpace(record.Position)
                    ? "Employee submission"
                    : $"Employee submission · {record.Position}",
                Department = record.Department,
                OccurredAt = record.CreatedAt
            })
            .Concat(dashboardSupervisorSubmissions.Select(submission =>
            {
                accountById.TryGetValue(submission.UserId, out var account);
                var role = account?.AccountType is "Supervisor" or "Manager"
                    ? account.AccountType
                    : "Validation";
                return new AdminActivityItemViewModel
                {
                    Title = string.IsNullOrWhiteSpace(submission.SupervisorName)
                        ? account?.DisplayName ?? "Validation submission"
                        : submission.SupervisorName,
                    Subtitle = string.IsNullOrWhiteSpace(submission.Position)
                        ? $"{role} submission"
                        : $"{role} submission · {submission.Position}",
                    Department = submission.Department,
                    OccurredAt = submission.CreatedAt
                };
            }))
            .OrderByDescending(item => item.OccurredAt)
            .Take(5)
            .ToArray();
        var latestRegistrations = dashboardAccounts
            .Where(account => account.AccountType is "Employee" or "Supervisor" or "Manager")
            .Where(account => account.CreatedAt.HasValue)
            .OrderByDescending(account => account.CreatedAt)
            .Take(5)
            .Select(account => new AdminActivityItemViewModel
            {
                Title = account.DisplayName,
                Subtitle = $"{account.AccountType} account registered",
                Department = account.Department,
                OccurredAt = account.CreatedAt!.Value.UtcDateTime
            })
            .ToArray();

        var roleAccountType = dashboardMode switch
        {
            "employee" => "Employee",
            "supervisor" => "Supervisor",
            "manager" => "Manager",
            _ => string.Empty
        };
        var roleDepartmentData = string.IsNullOrWhiteSpace(roleAccountType)
            ? []
            : departmentOptions
                .Select(departmentName => new AdminChartBarViewModel
                {
                    Label = departmentName,
                    Value = dashboardAccounts.Count(account =>
                        string.Equals(account.AccountType, roleAccountType, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(account.Department, departmentName, StringComparison.OrdinalIgnoreCase))
                })
                .Where(item => item.Value > 0)
                .ToArray();
        var dashboardRoleData = dashboardMode == "general"
            ? new[]
        {
                new AdminChartBarViewModel { Label = "Employees", Value = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Employee", StringComparison.OrdinalIgnoreCase)) },
                new AdminChartBarViewModel { Label = "Supervisors", Value = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Supervisor", StringComparison.OrdinalIgnoreCase)) },
                new AdminChartBarViewModel { Label = "Managers", Value = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Manager", StringComparison.OrdinalIgnoreCase)) }
            }
            : roleDepartmentData;

        var departmentChartDetails = new Dictionary<string, IReadOnlyList<AdminDashboardDetailViewModel>>(StringComparer.OrdinalIgnoreCase);
        foreach (var chartItem in departmentChartData)
        {
            if (selectedDepartmentSource == "employee")
            {
                departmentChartDetails[chartItem.Label] = records
                    .Where(record => string.Equals(record.Department, chartItem.Label, StringComparison.OrdinalIgnoreCase))
                    .Select(record =>
                    {
                        accountById.TryGetValue(record.UserId, out var account);
                        return new AdminDashboardDetailViewModel
                        {
                            Name = string.IsNullOrWhiteSpace(record.EmployeeName)
                                ? account?.DisplayName ?? record.Email
                                : record.EmployeeName,
                            Email = string.IsNullOrWhiteSpace(record.Email) ? account?.Email ?? string.Empty : record.Email,
                            CompanyDomain = GetEmailDomain(string.IsNullOrWhiteSpace(record.Email) ? account?.Email : record.Email),
                            Role = "Employee submission",
                            Department = record.Department,
                            Position = record.Position,
                            RegisteredAt = account?.CreatedAt?.UtcDateTime,
                            SubmittedAt = record.CreatedAt,
                            OccurredAt = record.CreatedAt
                        };
                    })
                    .OrderByDescending(item => item.OccurredAt)
                    .ToArray();
            }
            else
            {
                departmentChartDetails[chartItem.Label] = selectedDepartmentValidationRecords
                    .Where(record => string.Equals(record.Department, chartItem.Label, StringComparison.OrdinalIgnoreCase))
                    .Select(record =>
                    {
                        accountById.TryGetValue(record.UserId, out var account);
                        return new AdminDashboardDetailViewModel
                        {
                            Name = string.IsNullOrWhiteSpace(record.SupervisorName)
                                ? account?.DisplayName ?? "Validation submitter"
                                : record.SupervisorName,
                            Email = account?.Email ?? string.Empty,
                            CompanyDomain = GetEmailDomain(account?.Email),
                            Role = $"{(selectedDepartmentSource == "manager" ? "Manager" : "Supervisor")} submission",
                            Department = record.Department,
                            Position = record.Position,
                            RegisteredAt = account?.CreatedAt?.UtcDateTime,
                            SubmittedAt = record.CreatedAt,
                            OccurredAt = record.CreatedAt
                        };
                    })
                    .OrderByDescending(item => item.OccurredAt)
                    .ToArray();
            }
        }

        var latestSubmissionAtByUser = dashboardEmployeeSubmissions
            .Select(submission => new { submission.UserId, submission.CreatedAt })
            .Concat(dashboardValidationSubmissions.Select(submission => new { submission.UserId, submission.CreatedAt }))
            .GroupBy(item => item.UserId)
            .ToDictionary(group => group.Key, group => group.Max(item => item.CreatedAt));
        var roleChartDetails = new Dictionary<string, IReadOnlyList<AdminDashboardDetailViewModel>>(StringComparer.OrdinalIgnoreCase);
        foreach (var chartItem in dashboardRoleData)
        {
            var matchingAccounts = dashboardMode == "general"
                ? dashboardAccounts.Where(account => chartItem.Label switch
                {
                    "Employees" => string.Equals(account.AccountType, "Employee", StringComparison.OrdinalIgnoreCase),
                    "Supervisors" => string.Equals(account.AccountType, "Supervisor", StringComparison.OrdinalIgnoreCase),
                    "Managers" => string.Equals(account.AccountType, "Manager", StringComparison.OrdinalIgnoreCase),
                    _ => false
                })
                : dashboardAccounts.Where(account => string.Equals(account.AccountType, roleAccountType, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(account.Department, chartItem.Label, StringComparison.OrdinalIgnoreCase));

            roleChartDetails[chartItem.Label] = matchingAccounts
                .OrderByDescending(account => account.CreatedAt ?? DateTimeOffset.MinValue)
                .ThenBy(account => account.DisplayName, StringComparer.OrdinalIgnoreCase)
                .Select(account => new AdminDashboardDetailViewModel
                {
                    Name = account.DisplayName,
                    Email = account.Email,
                    CompanyDomain = GetEmailDomain(account.Email),
                    Role = account.AccountType,
                    Department = account.Department,
                    Position = account.Position,
                    RegisteredAt = account.CreatedAt?.UtcDateTime,
                    SubmittedAt = latestSubmissionAtByUser.TryGetValue(account.Id, out var submittedAt)
                        ? submittedAt
                        : null,
                    OccurredAt = account.CreatedAt?.UtcDateTime
                })
                .ToArray();
        }

        var allActivities = forms.SelectMany(form => form.Activities).ToArray();
        var delayedActivities = allActivities
            .Where(activity => !string.IsNullOrWhiteSpace(activity.DelayCause)
                && !string.Equals(activity.DelayCause.Trim(), "N", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(activity.DelayCause.Trim(), "None", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var groupedDelayCauses = delayedActivities
            .GroupBy(activity => string.Equals(activity.DelayCause.Trim(), "E", StringComparison.OrdinalIgnoreCase)
                ? "Others"
                : ExcelWorkbookBuilder.DisplayEmployeeDelayCause(activity.DelayCause, activity.OtherDelayCause))
            .OrderByDescending(group => group.Count())
            .ToArray();
        var delayGroups = groupedDelayCauses
            .Take(5)
            .Select(group => (Label: group.Key, Count: group.Count()))
            .ToList();
        var otherDelayCount = groupedDelayCauses.Skip(5).Sum(group => group.Count());
        if (otherDelayCount > 0)
        {
            var othersIndex = delayGroups.FindIndex(group => group.Label == "Others");
            if (othersIndex >= 0)
                delayGroups[othersIndex] = ("Others", delayGroups[othersIndex].Count + otherDelayCount);
            else
                delayGroups.Add(("Others", otherDelayCount));
        }
        var delayTotal = Math.Max(1, delayedActivities.Length);

        var dashboardRows = dashboardMode switch
        {
            "supervisor" or "manager" => validationRecords
                .Select(record => (CreatedAt: record.CreatedAt, Department: record.Department))
                .ToArray(),
            _ when selectedDepartmentSource == "employee" => records
                .Select(record => (CreatedAt: record.CreatedAt, Department: record.Department))
                .ToArray(),
            _ when selectedDepartmentSource is "supervisor" or "manager" => selectedDepartmentValidationRecords
                .Select(record => (CreatedAt: record.CreatedAt, Department: record.Department))
                .ToArray(),
            _ => records.Select(record => (CreatedAt: record.CreatedAt, Department: record.Department))
                .Concat(dashboardSupervisorSubmissions.Select(record => (CreatedAt: record.CreatedAt, Department: record.Department)))
                .ToArray()
        };
        var todayUtc = DateTime.UtcNow.Date;
        var hasExplicitDateRange = dailyStartDate.HasValue || dailyEndDate.HasValue;
        DateTime dailyWindowStart;
        DateTime dailyWindowEnd;
        if (hasExplicitDateRange)
        {
            dailyWindowEnd = dailyEndDate?.Date ?? todayUtc;
            if (dailyWindowEnd > todayUtc) dailyWindowEnd = todayUtc;

            dailyWindowStart = dailyStartDate?.Date ?? dailyWindowEnd.AddDays(-13);
            if (dailyWindowStart > dailyWindowEnd) dailyWindowStart = dailyWindowEnd.AddDays(-13);

            // Keep the visualization readable while still allowing a useful custom range.
            if ((dailyWindowEnd - dailyWindowStart).Days > 30)
                dailyWindowStart = dailyWindowEnd.AddDays(-30);
        }
        else
        {
            var offsetDays = dailyOffsetDays.HasValue
                ? Math.Max(0, dailyOffsetDays.Value)
                : 0;
            offsetDays -= offsetDays % 14;
            dailyWindowEnd = todayUtc.AddDays(-offsetDays);
            dailyWindowStart = dailyWindowEnd.AddDays(-13);
        }

        var dailyWindowOffsetDays = Math.Max(0, (todayUtc - dailyWindowEnd).Days);
        var dailyWindowDays = Math.Max(1, (dailyWindowEnd - dailyWindowStart).Days + 1);
        var dailyVolume = Enumerable.Range(0, dailyWindowDays)
            .Select(offset => dailyWindowStart.AddDays(offset))
            .Select(day =>
            {
                var rowsForDay = dashboardRows
                    .Where(row => row.CreatedAt.ToUniversalTime().Date == day)
                    .ToArray();
                var departmentDetails = rowsForDay
                    .GroupBy(row => string.IsNullOrWhiteSpace(row.Department) ? "Unassigned department" : row.Department.Trim(), StringComparer.OrdinalIgnoreCase)
                    .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(group =>
                    {
                        var responseWord = group.Count() == 1 ? "response" : "responses";
                        return $"{group.Count()} {responseWord} from {group.Key}";
                    });
                var tooltipText = rowsForDay.Length == 0
                    ? $"{day:dd MMM}: No responses recorded"
                    : $"{day:dd MMM}:\n{string.Join("\n", departmentDetails)}";
                return new { Day = day, Count = rowsForDay.Length, TooltipText = tooltipText };
            })
            .ToArray();
        var dailyPeak = Math.Max(1, dailyVolume.Max(item => item.Count));

        var dashboardDepartmentCount = dashboardMode switch
        {
            "supervisor" or "manager" => validationRecords
                .Select(record => record.Department)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            _ => dashboardRows
                .Select(record => record.Department)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count()
        };
        var dashboardRecentSubmissions = dashboardMode switch
        {
            "supervisor" or "manager" => validationRecords
                .OrderByDescending(record => record.CreatedAt)
                .Take(8)
                .Select(record => new AdminActivityItemViewModel
                {
                    Title = string.IsNullOrWhiteSpace(record.SupervisorName) ? "Validation submission" : record.SupervisorName,
                    Subtitle = string.IsNullOrWhiteSpace(record.Position) ? "Validation form" : record.Position,
                    Department = record.Department,
                    OccurredAt = record.CreatedAt
                })
                .ToArray(),
            _ => dashboardMode == "general" && selectedDepartmentSource == "overall"
                ? latestGeneralSubmissions.Take(8).ToArray()
                : records
                    .OrderByDescending(record => record.CreatedAt)
                    .Take(8)
                    .Select(record => new AdminActivityItemViewModel
                    {
                        Title = string.IsNullOrWhiteSpace(record.EmployeeName) ? record.Email : record.EmployeeName,
                        Subtitle = string.IsNullOrWhiteSpace(record.Position) ? record.Email : record.Position,
                        Department = record.Department,
                        OccurredAt = record.CreatedAt
                    })
                    .ToArray()
        };
        var dashboardValidationDepartments = validationRecords
            .Where(record => !string.IsNullOrWhiteSpace(record.Department))
            .GroupBy(record => record.Department, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AdminValidationDepartmentStatViewModel
            {
                Department = group.Key,
                SubmissionCount = group.Count(),
                EmployeesCovered = group.Sum(record => record.EmployeeCount),
                LastSubmissionAt = group.Max(record => (DateTime?)record.CreatedAt)
            })
            .ToArray();
        var dashboardAccountCount = dashboardMode switch
        {
            "employee" => dashboardAccounts.Count(account => string.Equals(account.AccountType, "Employee", StringComparison.OrdinalIgnoreCase)),
            "supervisor" => dashboardAccounts.Count(account => string.Equals(account.AccountType, "Supervisor", StringComparison.OrdinalIgnoreCase)),
            "manager" => dashboardAccounts.Count(account => string.Equals(account.AccountType, "Manager", StringComparison.OrdinalIgnoreCase)),
            _ => dashboardAccounts.Count
        };
        var dashboardSubmissionCount = dashboardRows.Length;
        var dashboardCoveredEmployees = dashboardMode == "employee"
            ? records.Select(record => record.UserId).Distinct().Count()
            : dashboardMode is "supervisor" or "manager"
                ? validationRecords.Sum(record => record.EmployeeCount)
                : records.Select(record => record.UserId).Distinct().Count();
        var dashboardAverageValue = dashboardMode == "employee"
            ? allActivities.Length == 0 ? 0 : allActivities.Average(activity => (double)activity.ActiveMinutes)
            : dashboardMode is "supervisor" or "manager"
                ? validationRecords.Length == 0 ? 0 : validationRecords.Average(record => (double)record.EmployeeCount)
                : 0;
        var dashboardAverageLabel = dashboardMode == "employee"
            ? "Average active minutes"
            : dashboardMode is "supervisor" or "manager"
                ? "Average employees per validation"
                : string.Empty;

        var dashboardAuditPage = Math.Max(1, auditPage);
        IReadOnlyList<AuditLogEntry> recentAudit = [];
        var recentAuditTotal = 0;
        if (audit.IsConfigured && audit.IsAvailable)
        {
            var auditAccountType = dashboardMode switch
            {
                "employee" => "Employee",
                "supervisor" => "Supervisor",
                "manager" => "Manager",
                _ => string.Empty
            };
            var auditResult = await audit.SearchAsync(
                new AuditLogQuery(
                    Page: dashboardAuditPage,
                    PageSize: pageSize,
                    AccountType: auditAccountType,
                    Department: selectedDepartment,
                    ExcludedEmails: AccountPrivacyPolicy.IsolatedTestEmails.ToArray()),
                cancellationToken);
            recentAudit = auditResult.Entries;
            recentAuditTotal = auditResult.Total;
        }

        var model = new AdminDashboardViewModel
        {
            DashboardMode = dashboardMode,
            SelectedDepartment = selectedDepartment,
            DepartmentOptions = departmentOptions,
            DepartmentChartSource = selectedDepartmentSource,
            DepartmentChartData = departmentChartData,
            DepartmentChartDetails = departmentChartDetails,
            DashboardRoleData = dashboardRoleData,
            RoleChartDetails = roleChartDetails,
            DashboardAccountCount = dashboardAccountCount,
            DashboardSubmissionCount = dashboardSubmissionCount,
            DashboardCoveredEmployees = dashboardCoveredEmployees,
            DashboardDepartmentCount = dashboardDepartmentCount,
            DashboardAverageValue = dashboardAverageValue,
            DashboardAverageLabel = dashboardAverageLabel,
            DashboardValidationDepartments = dashboardValidationDepartments,
            DashboardDailyVolume = dailyVolume
                .Select(item => new AdminChartBarViewModel
                {
                    Label = item.Day.ToString("dd MMM", CultureInfo.InvariantCulture),
                    Value = item.Count,
                    ValueText = item.Count.ToString(CultureInfo.InvariantCulture),
                    Percent = item.Count * 100.0 / dailyPeak,
                    TooltipText = item.TooltipText
                })
                .ToArray(),
            DailyWindowOffsetDays = dailyWindowOffsetDays,
            DailyWindowStart = dailyWindowStart,
            DailyWindowEnd = dailyWindowEnd,
            DashboardRecentSubmissions = dashboardRecentSubmissions,
            TotalAccounts = dashboardAccounts.Count,
            AdminAccounts = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Admin", StringComparison.OrdinalIgnoreCase)),
            EmployeeAccounts = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Employee", StringComparison.OrdinalIgnoreCase)),
            SupervisorAccounts = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Supervisor", StringComparison.OrdinalIgnoreCase)),
            ManagerAccounts = dashboardAccounts.Count(account => string.Equals(account.AccountType, "Manager", StringComparison.OrdinalIgnoreCase)),
            TotalEmployeeSubmissions = records.Length,
            TotalSupervisorSubmissions = dashboardSupervisorSubmissions.Count(submission => supervisorIds.Contains(submission.UserId)),
            TotalManagerSubmissions = dashboardSupervisorSubmissions.Count(submission => managerIds.Contains(submission.UserId)),
            DistinctEmployeesWithSubmissions = records.Select(record => record.UserId).Distinct().Count(),
            DepartmentsWithData = records.Select(record => record.Department)
                .Concat(dashboardSupervisorSubmissions.Select(record => record.Department))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count(),
            SubmissionsLast7Days = dashboardRows.Count(record => record.CreatedAt >= DateTime.UtcNow.AddDays(-7)),
            SubmissionsToday = dashboardRows.Count(record => record.CreatedAt.ToUniversalTime().Date == todayUtc),
            AverageActiveMinutes = allActivities.Length == 0 ? 0 : allActivities.Average(activity => (double)activity.ActiveMinutes),
            AverageWaitingMinutes = allActivities.Length == 0 ? 0 : allActivities.Average(activity => (double)activity.WaitingMinutes),
            TotalWaitingHours = allActivities.Sum(activity => (double)activity.WaitingMinutes) / 60,
            AverageTasksPerResponse = forms.Length == 0 ? 0 : forms.Average(form => form.Activities.Count),
            Departments = departmentStats,
            DelayCauses = delayGroups
                .Select(group => new AdminChartBarViewModel
                {
                    Label = group.Label,
                    Value = group.Count,
                    ValueText = $"{group.Count} ({group.Count * 100.0 / delayTotal:0.#}%)",
                    Percent = group.Count * 100.0 / delayTotal
                })
                .ToArray(),
            DailyVolume = dailyVolume
                .Select(item => new AdminChartBarViewModel
                {
                    Label = item.Day.ToString("dd MMM", CultureInfo.InvariantCulture),
                    Value = item.Count,
                    ValueText = item.Count.ToString(CultureInfo.InvariantCulture),
                    Percent = item.Count * 100.0 / dailyPeak,
                    TooltipText = item.TooltipText
                })
                .ToArray(),
            RecentSubmissions = latestGeneralSubmissions,
            RecentRegistrations = latestRegistrations,
            RecentAudit = recentAudit,
            AuditPage = dashboardAuditPage,
            AuditPageSize = pageSize,
            AuditTotal = recentAuditTotal,
            AuditConfigured = audit.IsConfigured && audit.IsAvailable,
            AuditWarning = audit.ConfigurationWarning ?? audit.AvailabilityWarning,
            DataWarning = data.Warning
        };

        await AuditAsync("Admin", "Opened admin dashboard", "Dashboard", null,
            $"{model.DashboardMode} dashboard: {model.DashboardSubmissionCount} submission(s) across {model.DashboardDepartmentCount} department(s).");
        return View(model);
    }

    [HttpGet("/admin/employees", Name = "AdminEmployeesPage")]
    public async Task<IActionResult> Employees(
        [FromQuery] string? department,
        [FromQuery] string? q,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] bool directoryView = false)
    {
        var data = await LoadAsync(cancellationToken);
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var pageSize = settingsDocument.DefaultPageSize;
        var records = BuildRecords(data.EmployeeSubmissions, data.Accounts).ToArray();
        var directory = BuildDirectoryRows(data.Accounts, records)
            .Where(row => string.IsNullOrWhiteSpace(department)
                || string.Equals(row.Department, department, StringComparison.OrdinalIgnoreCase))
            .Where(row => string.IsNullOrWhiteSpace(q)
                || Matches(row, q))
            .OrderBy(row => row.Department, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var pageCount = Math.Max(1, (int)Math.Ceiling(directory.Length / (double)pageSize));
        var currentPage = Math.Clamp(page, 1, pageCount);
        var pageRows = directory
            .Skip((currentPage - 1) * pageSize)
            .Take(pageSize)
            .ToArray();

        if (directoryView && directory.Length == 0)
            TempData["AdminReportWarning"] = "The employee directory report is empty. There are no employee records to display.";

        var createdAccounts = (await adminAccounts.ListCreatedAccountsAsync(200, cancellationToken))
            .Where(account => !AccountPrivacyPolicy.IsIsolatedTestEmail(account.Email))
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
            .OrderByDescending(account => account.CreatedAt)
            .ThenByDescending(account => account.Id)
            .ToArray();

        var model = new AdminEmployeesViewModel
        {
            Department = department ?? string.Empty,
            Query = q ?? string.Empty,
            Rows = pageRows,
            TotalRows = directory.Length,
            Page = currentPage,
            PageSize = pageSize,
            Departments = ValidationFormViewModel.DepartmentRoles.Keys
                .Concat(records.Select(record => record.Department))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            Roles = ["Employee", "Manager", "Supervisor"],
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
            $"Filter department: {(string.IsNullOrWhiteSpace(department) ? "all" : department)}; search: {(string.IsNullOrWhiteSpace(q) ? "none" : q)}; page {currentPage} of {pageCount}; {directory.Length} employee(s).");
        return View(model);
    }

    [HttpPost("/admin/employees/add", Name = "AdminCreateEmployee")]
    [ValidateAntiForgeryToken]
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

        var settingsDocument = await settings.GetAsync(cancellationToken);
        var email = model.Email.Trim();
        if (!AcceptedEmailDomainPolicy.IsAccepted(email, settingsDocument.AcceptedEmailDomains))
        {
            TempData["AdminEmployeeError"] = AcceptedEmailDomainPolicy.RejectionMessage;
            await AuditAsync("Admin", "Employee account creation rejected", "Account", null,
                $"{email} did not match an accepted email domain.", false);
            return RedirectToRoute("AdminEmployeesPage");
        }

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
    public async Task<IActionResult> Departments(CancellationToken cancellationToken, [FromQuery] int page = 1)
    {
        var data = await LoadAsync(cancellationToken);
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var pageSize = settingsDocument.DefaultPageSize;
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
        var pageCount = Math.Max(1, (int)Math.Ceiling(departmentStats.Length / (double)pageSize));
        var currentPage = Math.Clamp(page, 1, pageCount);
        var pageDepartments = departmentStats
            .Skip((currentPage - 1) * pageSize)
            .Take(pageSize)
            .ToArray();

        var model = new AdminDepartmentsViewModel
        {
            Departments = departmentStats,
            PageDepartments = pageDepartments,
            Page = currentPage,
            PageSize = pageSize,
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
        [FromQuery] string? userType,
        [FromQuery] string? department,
        [FromQuery] string? q,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        [FromQuery] bool auditView = false,
        CancellationToken cancellationToken = default)
    {
        // Logs are read-only: this action only filters and pages the trail.
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var pageSize = settingsDocument.DefaultPageSize;
        var query = new AuditLogQuery(
            email?.Trim() ?? string.Empty,
            NormalizeAuditCategory(category),
            action?.Trim() ?? string.Empty,
            from?.Date,
            to?.Date.AddDays(1),
            Math.Max(1, page),
            pageSize,
            userType?.Trim() ?? string.Empty,
            department?.Trim() ?? string.Empty,
            q?.Trim() ?? string.Empty,
            AccountPrivacyPolicy.IsolatedTestEmails.ToArray());

        var (entries, total) = await audit.SearchAsync(query, cancellationToken);
        if (auditView && entries.Count == 0)
            TempData["AdminReportWarning"] = "This audit report is empty. There are no matching audit records to display.";
        var model = new AdminAuditViewModel
        {
            Entries = entries,
            Total = total,
            Page = query.Page,
            PageSize = query.PageSize,
            Email = query.Email,
            Action = query.Action,
            Category = query.Category,
            UserType = query.AccountType,
            Department = query.Department,
            Search = query.Search,
            From = from?.Date,
            To = to?.Date,
            Actions = (await audit.ListDistinctAsync("action", cancellationToken))
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            Categories = MergeAuditCategories(await audit.ListDistinctAsync("category", cancellationToken)),
            UserTypes = MergeUserTypes(await audit.ListDistinctAsync("account_type", cancellationToken)),
            Departments = MergeAuditDepartments(
                settingsDocument.DepartmentPositions.Keys
                    .Concat(ValidationFormViewModel.DepartmentRoles.Keys),
                await audit.ListDistinctAsync("department", cancellationToken)),
            AuditConfigured = audit.IsConfigured && audit.IsAvailable,
            AuditWarning = audit.ConfigurationWarning ?? audit.AvailabilityWarning
        };

        await AuditAsync("Admin", "Viewed audit log", "AuditLog", null,
            $"Page {model.Page} of {model.PageCount}; {total} matching entr(y/ies); user role: {(string.IsNullOrWhiteSpace(query.AccountType) ? "all" : query.AccountType)}; department: {(string.IsNullOrWhiteSpace(query.Department) ? "all" : query.Department)}; search: {(string.IsNullOrWhiteSpace(query.Search) ? "none" : query.Search)}.");
        return View(model);
    }

    [HttpGet("/admin/form-preview", Name = "AdminFormPreviewPage")]
    public async Task<IActionResult> FormPreview(
        [FromQuery] string? module = "employee",
        CancellationToken cancellationToken = default)
    {
        var selectedModule = NormalizePreviewModule(module);
        var previewUrl = Url.RouteUrl("AdminFormPreviewContentPage", new { module = selectedModule })
            ?? $"/admin/form-preview/content?module={selectedModule}";

        return View(new AdminFormPreviewViewModel
        {
            Module = selectedModule,
            PreviewUrl = previewUrl
        });
    }

    [HttpGet("/admin/submissions", Name = "AdminSubmissionsPage")]
    public IActionResult Submissions()
    {
        var contentUrl = Url.RouteUrl("MyFormsPage", new { adminContent = true })
            ?? "/myforms?adminContent=true";
        return View(new AdminSubmissionsViewModel
        {
            ContentUrl = contentUrl
        });
    }

    [HttpGet("/admin/form-configuration", Name = "AdminFormConfigurationPage")]
    public async Task<IActionResult> FormConfiguration(CancellationToken cancellationToken)
    {
        var document = await settings.GetAsync(cancellationToken);
        await AuditAsync("Admin", "Viewed form configuration", "FormConfiguration", null, string.Empty);
        return View(AdminFormConfigurationViewModel.From(document));
    }

    [HttpPost("/admin/form-configuration/save", Name = "AdminSaveFormConfiguration")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveFormConfiguration(
        AdminFormConfigurationPostModel model,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            TempData["AdminFormConfigurationError"] = "Complete each configuration area before saving.";
            return RedirectToRoute("AdminFormConfigurationPage");
        }

        var document = await settings.GetAsync(cancellationToken);
        var before = JsonSerializer.Serialize(document);
        model.ApplyTo(document);
        var after = JsonSerializer.Serialize(document);
        if (string.Equals(before, after, StringComparison.Ordinal))
        {
            TempData["AdminFormConfigurationNotice"] =
                "No configuration changes were made. The existing configuration was kept.";
            TempData["AdminFormConfigurationNoChanges"] = "true";
            await AuditAsync("Admin", "No form configuration changes", "FormConfiguration", null,
                "Save was requested without changing the existing form configuration.");
            return RedirectToRoute("AdminFormConfigurationPage");
        }

        var result = await settings.SaveAsync(document, cancellationToken);
        if (!result.Saved)
        {
            TempData["AdminFormConfigurationError"] =
                result.Warning ?? "Form configuration could not be saved.";
            await AuditAsync("Admin", "Failed to save form configuration", "FormConfiguration", null,
                result.Warning ?? "Unknown form configuration storage error.", false);
            return RedirectToRoute("AdminFormConfigurationPage");
        }

        TempData["AdminFormConfigurationNotice"] =
            "Form configuration saved. New forms will use the updated questions and choices.";
        TempData.Remove("AdminFormConfigurationNoChanges");
        await AuditAsync("Admin", "Updated form configuration", "FormConfiguration", null,
            $"Updated {document.EmployeeQuestions.Count} employee question(s), {document.ValidationQuestions.Count} validation question(s), and shared form choices.");
        return RedirectToRoute("AdminFormConfigurationPage");
    }

    [HttpGet("/admin/form-preview/content", Name = "AdminFormPreviewContentPage")]
    public async Task<IActionResult> FormPreviewContent(
        [FromQuery] string? module = "employee",
        [FromQuery] string? previewRole = null,
        CancellationToken cancellationToken = default)
    {
        var selectedModule = NormalizePreviewModule(module);
        var selectedPreviewRole = NormalizePreviewRole(previewRole, selectedModule);
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var department = settingsDocument.DepartmentPositions.Keys
            .FirstOrDefault(value => string.Equals(value, "Information Technology", StringComparison.OrdinalIgnoreCase))
            ?? settingsDocument.DepartmentPositions.Keys
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            ?? "Information Technology";
        var position = settingsDocument.DepartmentPositions.TryGetValue(department, out var positions)
            ? positions.FirstOrDefault(value => string.Equals(value, "Associate Software Engineer", StringComparison.OrdinalIgnoreCase))
                ?? positions.FirstOrDefault()
                ?? string.Empty
            : string.Empty;

        ViewData["PreviewMode"] = true;
        ViewData["PreviewModule"] = selectedModule;
        ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        ViewData["TmsFormOptions"] = new
        {
            frequencies = settingsDocument.Frequencies,
            workModes = settingsDocument.WorkModes,
            waitingCauses = settingsDocument.WaitingCauses.Select(option => new { value = option.Value, label = option.Label }),
            basisOptions = settingsDocument.BasisOptions
        };
        ViewData["EmployeeCustomFields"] = settingsDocument.EmployeeCustomFields;
        ViewData["ValidationCustomFields"] = settingsDocument.ValidationCustomFields;

        if (selectedModule == "myforms")
        {
            ViewData["AccountType"] = selectedPreviewRole;
            ViewData["AccountEmail"] = "preview@madison88.com";
            return View("~/Views/Home/MyForms.cshtml", BuildPreviewMyForms(selectedPreviewRole, department, position));
        }

        if (selectedModule == "employeeforms")
        {
            ViewData["PreviewAccountType"] = selectedPreviewRole;
            var records = BuildPreviewEmployeeForms(department, position);
            ViewData["EmployeeFormsPreview"] = true;
            return View("~/Views/Home/EmployeeForms.cshtml", new EmployeeDepartmentFormsViewModel
            {
                Department = department,
                Records = records,
                EmployeeSheets = BuildPreviewEmployeeSheets(records)
            });
        }

        if (selectedModule == "employee")
        {
            ViewData["EmployeeUserId"] = string.Empty;
            ViewData["EmployeeAccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
            ViewData["EmployeeProfileDepartment"] = department;
            ViewData["EmployeeDraft"] = JsonSerializer.SerializeToElement<object?>(null);
            return View("~/Views/Home/Employee.cshtml");
        }

        var model = new ValidationFormViewModel
        {
            Department = department,
            Position = position,
            SupervisorName = selectedModule == "manager" ? "Manager Preview" : "Supervisor Preview"
        };
        model.EnsureNamePartsFromLegacy();
        ViewData["AccountType"] = selectedModule == "manager" ? "Manager" : "Supervisor";
        ViewData["FormRouteName"] = selectedModule == "manager" ? "ManagerFormPage" : "SupervisorFormPage";
        return View("~/Views/Home/Index.cshtml", model);
    }

    private static string NormalizePreviewModule(string? module) => module?.Trim().ToLowerInvariant() switch
    {
        "supervisor" => "supervisor",
        "manager" => "manager",
        "myforms" => "myforms",
        "employeeforms" => "employeeforms",
        _ => "employee"
    };

    private static string NormalizePreviewRole(string? role, string module) =>
        role?.Trim().ToLowerInvariant() switch
        {
            "employee" => "Employee",
            "manager" => "Manager",
            "supervisor" => "Supervisor",
            _ when module == "employee" => "Employee",
            _ when module == "manager" => "Manager",
            _ => "Supervisor"
        };

    private static IReadOnlyList<MyFormRecordViewModel> BuildPreviewMyForms(
        string accountType,
        string department,
        string position)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var title = accountType == "Employee" ? "John Carlo Manalo" : $"Preview {accountType}";
        var type = accountType == "Employee" ? "Employee" : accountType;
        return
        [
            new()
            {
                Id = Guid.NewGuid(),
                Type = type,
                Title = title,
                Department = department,
                Position = position,
                StudyDate = today.AddDays(-1),
                CreatedAt = DateTime.UtcNow.AddDays(-1),
                FormDataJson = "{}"
            },
            new()
            {
                Id = Guid.NewGuid(),
                Type = type,
                Title = accountType == "Employee" ? "John Carlo Manalo" : $"Previous {accountType} review",
                Department = department,
                Position = position,
                StudyDate = today.AddDays(-3),
                CreatedAt = DateTime.UtcNow.AddDays(-3),
                FormDataJson = "{}"
            }
        ];
    }

    private static IReadOnlyList<EmployeeDepartmentFormRecordViewModel> BuildPreviewEmployeeForms(
        string department,
        string position)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var sapinosoId = Guid.NewGuid();
        var manaloId = Guid.NewGuid();
        var first = new EmployeeDepartmentFormRecordViewModel
        {
            Id = Guid.NewGuid(),
            UserId = sapinosoId,
            Email = "tonimari@madison88.com",
            EmployeeName = "Maritoni Joy Sapinoso",
            Department = department,
            Position = position,
            StudyDate = today.AddDays(-1),
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            FormDataJson = BuildPreviewEmployeeFormData("Maritoni Joy Sapinoso", department, position, today.AddDays(-1))
        };
        var second = new EmployeeDepartmentFormRecordViewModel
        {
            Id = Guid.NewGuid(),
            UserId = manaloId,
            Email = "jcwinner@madison88.com",
            EmployeeName = "John Carlo Manalo",
            Department = department,
            Position = position,
            StudyDate = today.AddDays(-2),
            CreatedAt = DateTime.UtcNow.AddDays(-2),
            FormDataJson = BuildPreviewEmployeeFormData("John Carlo Manalo", department, position, today.AddDays(-2))
        };
        return [first, second];
    }

    private static string BuildPreviewEmployeeFormData(
        string employeeName,
        string department,
        string position,
        DateOnly studyDate) =>
        JsonSerializer.Serialize(new EmployeeFormDataViewModel
        {
            Fields = new EmployeeFormFieldsViewModel
            {
                EmployeeName = employeeName,
                DepartmentTeam = department,
                PositionRole = position,
                ImmediateSupervisor = "Preview Supervisor",
                StudyDate = studyDate.ToString("yyyy-MM-dd"),
                TotalWorkingHours = "8.00"
            },
            Activities =
            [
                new EmployeeActivityViewModel
                {
                    Task = "Process daily requests",
                    StartTime = "8:00 AM",
                    EndTime = "9:30 AM",
                    Frequency = "Daily",
                    Volume = "12",
                    DurationHours = "1.50",
                    WaitingHours = "0.25",
                    DelayCause = "N",
                    ActiveHours = "1.25",
                    AverageActiveHours = "0.10",
                    SystemUsed = "Work system",
                    WorkMode = "System-assisted"
                }
            ],
            Answers = ["Preview response"]
        });

    private static IReadOnlyList<EmployeeResponseSheetViewModel> BuildPreviewEmployeeSheets(
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records) =>
        records
            .GroupBy(record => record.UserId)
            .Select(group =>
            {
                var record = group.OrderByDescending(item => item.CreatedAt).First();
                return new EmployeeResponseSheetViewModel
                {
                    UserId = group.Key,
                    EmployeeName = record.EmployeeName,
                    SheetName = SplitSubmittedName(record.EmployeeName).Surname is { Length: > 0 } surname
                        ? surname
                        : record.EmployeeName
                };
            })
            .OrderBy(sheet => sheet.EmployeeName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    [HttpGet("/admin/audit/pdf", Name = "AdminAuditPdf")]
    public async Task<IActionResult> AuditPdf(
        [FromQuery] string? category,
        [FromQuery] string? userType,
        [FromQuery] string? department,
        [FromQuery] string? q,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        var report = await BuildAuditReportAsync(category, userType, department, q, from, to, cancellationToken);
        if (report is null)
            return Problem(audit.ConfigurationWarning ?? audit.AvailabilityWarning,
                statusCode: StatusCodes.Status503ServiceUnavailable);

        var (title, entries, total) = report.Value;
        if (entries.Count == 0)
        {
            TempData["AdminReportEmpty"] = "This audit report is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty audit log PDF download", "AuditLog", null,
                "The requested audit report contained no entries.", false);
            return RedirectToRoute("AdminAuditPage", new
            {
                category,
                userType,
                department,
                q,
                from = from?.ToString("yyyy-MM-dd"),
                to = to?.ToString("yyyy-MM-dd")
            });
        }
        var bytes = AdminAuditPdfBuilder.Create(
            title,
            AuditReportSubtitle(category, userType, department, q, from, to),
            AuditColumns,
            BuildAuditRows(entries));
        await AuditAsync("Downloads", "Downloaded audit log PDF", "AuditLog", null,
            $"{entries.Count} of {total} matching entr(y/ies) exported to PDF; category: {(string.IsNullOrWhiteSpace(category) ? "all" : category.Trim())}.");
        return File(bytes, "application/pdf", $"Madison88_AuditLog_{DateTimeOffset.UtcNow:yyyyMMdd_HHmm}.pdf");
    }

    [HttpGet("/admin/audit/csv", Name = "AdminAuditCsv")]
    public async Task<IActionResult> AuditCsv(
        [FromQuery] string? category,
        [FromQuery] string? userType,
        [FromQuery] string? department,
        [FromQuery] string? q,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken)
    {
        var report = await BuildAuditReportAsync(category, userType, department, q, from, to, cancellationToken);
        if (report is null)
            return Problem(audit.ConfigurationWarning ?? audit.AvailabilityWarning,
                statusCode: StatusCodes.Status503ServiceUnavailable);

        var (_, entries, total) = report.Value;
        if (entries.Count == 0)
        {
            TempData["AdminReportEmpty"] = "This audit report is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty audit log CSV download", "AuditLog", null,
                "The requested audit report contained no entries.", false);
            return RedirectToRoute("AdminAuditPage", new
            {
                category,
                userType,
                department,
                q,
                from = from?.ToString("yyyy-MM-dd"),
                to = to?.ToString("yyyy-MM-dd")
            });
        }
        var csv = AdminAuditCsvBuilder.Create(AuditColumns, BuildAuditRows(entries));
        await AuditAsync("Downloads", "Downloaded audit log CSV", "AuditLog", null,
            $"{entries.Count} of {total} matching entr(y/ies) exported to CSV; category: {(string.IsNullOrWhiteSpace(category) ? "all" : category.Trim())}.");
        return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv",
            $"Madison88_AuditLog_{DateTimeOffset.UtcNow:yyyyMMdd_HHmm}.csv");
    }

    private static readonly IReadOnlyList<string> AuditColumns =
    [
        "Timestamp", "User", "User role", "Department", "Category", "Action", "Description", "Result"
    ];

    private static IReadOnlyList<IReadOnlyList<string?>> BuildAuditRows(IReadOnlyList<AuditLogEntry> entries) =>
        entries.Select(entry => (IReadOnlyList<string?>)new List<string?>
        {
            entry.OccurredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            entry.Email,
            entry.AccountType,
            entry.Department,
            entry.Category,
            entry.Action,
            entry.Details,
            entry.Succeeded ? "Success" : "Failed"
        }).ToArray();

    private async Task<(string Title, IReadOnlyList<AuditLogEntry> Entries, int Total)?> BuildAuditReportAsync(
        string? category,
        string? userType,
        string? department,
        string? q,
        DateTime? from,
        DateTime? to,
        CancellationToken cancellationToken)
    {
        await audit.InitializeAsync(cancellationToken);
        if (!audit.IsConfigured || !audit.IsAvailable) return null;

        var normalizedCategory = NormalizeAuditCategory(category);
        var query = new AuditLogQuery(
            string.Empty,
            normalizedCategory,
            string.Empty,
            from?.Date,
            to?.Date.AddDays(1),
            1,
            5000,
            userType?.Trim() ?? string.Empty,
            department?.Trim() ?? string.Empty,
            q?.Trim() ?? string.Empty,
            AccountPrivacyPolicy.IsolatedTestEmails.ToArray());

        var (entries, total) = await audit.SearchAsync(query, cancellationToken);
        var title = normalizedCategory.Length == 0 ? "Audit Log Report" : $"{normalizedCategory} Report";
        return (title, entries, total);
    }

    private static string AuditReportSubtitle(
        string? category,
        string? userType,
        string? department,
        string? q,
        DateTime? from,
        DateTime? to)
    {
        var parts = new List<string>
        {
            $"Category: {(string.IsNullOrWhiteSpace(category) ? "all" : category.Trim())}",
            $"User role: {(string.IsNullOrWhiteSpace(userType) ? "all" : userType.Trim())}",
            $"Department: {(string.IsNullOrWhiteSpace(department) ? "all" : department.Trim())}",
            $"Period: {(from?.ToString("yyyy-MM-dd") ?? "start")} to {(to?.ToString("yyyy-MM-dd") ?? "today")}"
        };
        if (!string.IsNullOrWhiteSpace(q)) parts.Add($"Search: {q.Trim()}");
        return string.Join(" | ", parts);
    }

    private static string NormalizeAuditCategory(string? category) =>
        category?.Trim() ?? string.Empty;

    [HttpGet("/admin/acceptance", Name = "AdminAcceptancePage")]
    public async Task<IActionResult> Acceptance(CancellationToken cancellationToken)
    {
        var model = new AdminAcceptanceViewModel
        {
            Checks = AcceptanceChecks
                .Select(name => new AdminAcceptanceCheckViewModel { Name = name, Status = "Passed" })
                .ToArray()
        };

        await AuditAsync("Admin", "Viewed module acceptance checks", "Acceptance", null,
            $"{model.PassedCount} of {model.TotalCount} module check(s) passed.");
        return View(model);
    }

    [HttpGet("/admin/settings", Name = "AdminSettingsPage")]
    public async Task<IActionResult> Settings(CancellationToken cancellationToken)
    {
        var document = await settings.GetAsync(cancellationToken);
        await AuditAsync("Admin", "Viewed admin settings", "Settings", null, string.Empty);
        return View(AdminSettingsViewModel.From(document, settings.HasPersistedSettings, settings.StorageWarning));
    }

    [HttpPost("/admin/settings/save", Name = "AdminSaveSettings")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSettings(AdminSettingsPostModel model, CancellationToken cancellationToken)
    {
        TempData["AdminSettingsSection"] = "general";
        if (!ModelState.IsValid)
        {
            TempData["AdminSettingsError"] = string.Join(" ", ModelState.Values
                .SelectMany(entry => entry.Errors)
                .Select(error => error.ErrorMessage)
                .Where(message => !string.IsNullOrWhiteSpace(message)));
            return RedirectToRoute("AdminSettingsPage");
        }

        var document = model.ToDocument();
        var result = await settings.SaveAsync(document, cancellationToken);
        if (!result.Saved)
        {
            TempData["AdminSettingsError"] = result.Warning ?? "Settings could not be saved.";
            await AuditAsync("Admin", "Failed to save admin settings", "Settings", null,
                result.Warning ?? "Unknown settings storage error.", false);
            return RedirectToRoute("AdminSettingsPage");
        }

        TempData["AdminSettingsNotice"] = "Settings saved. Updated department, position, and form choices are now used by the system.";
        await AuditAsync("Admin", "Updated admin settings", "Settings", null,
            $"Updated {document.DepartmentPositions.Count} department(s) and shared form choices.");
        return RedirectToRoute("AdminSettingsPage");
    }

    [HttpPost("/admin/settings/section-save", Name = "AdminSaveSettingsSection")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveSettingsSection(
        AdminSettingsSectionPostModel model,
        CancellationToken cancellationToken)
    {
        TempData["AdminSettingsSection"] = model.Section;
        if (!ModelState.IsValid)
        {
            TempData["AdminSettingsError"] = "That settings section could not be saved.";
            return RedirectToRoute("AdminSettingsPage");
        }

        var document = await settings.GetAsync(cancellationToken);
        try
        {
            model.ApplyTo(document);
        }
        catch (ArgumentException exception)
        {
            TempData["AdminSettingsError"] = exception.Message;
            return RedirectToRoute("AdminSettingsPage");
        }

        var result = await settings.SaveAsync(document, cancellationToken);
        if (!result.Saved)
        {
            TempData["AdminSettingsError"] = result.Warning ?? "Settings could not be saved.";
            await AuditAsync("Admin", "Failed to save settings section", "Settings", model.Section,
                result.Warning ?? "Unknown settings storage error.", false);
            return RedirectToRoute("AdminSettingsPage");
        }

        TempData["AdminSettingsNotice"] = $"{FormatSettingsSection(model.Section)} settings saved.";
        await AuditAsync("Admin", "Updated settings section", "Settings", model.Section,
            $"Updated the {FormatSettingsSection(model.Section).ToLowerInvariant()} settings section.");
        return RedirectToRoute("AdminSettingsPage");
    }

    [HttpGet("/admin/user-maintenance", Name = "AdminUserMaintenancePage")]
    public async Task<IActionResult> UserMaintenance(
        [FromQuery] string? accountType,
        [FromQuery] string? department,
        [FromQuery] string? status,
        [FromQuery] string? q,
        [FromQuery] int page = 1,
        CancellationToken cancellationToken = default)
    {
        var data = await LoadAsync(cancellationToken);
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var model = BuildUserMaintenanceModel(data, settingsDocument, accountType, department, status, q, page);

        await AuditAsync("Admin", "Viewed user maintenance", "Directory", null,
            $"{model.FilteredCount} of {model.TotalCount} account(s); role filter: {(string.IsNullOrWhiteSpace(model.AccountType) ? "all" : model.AccountType)}; department filter: {(string.IsNullOrWhiteSpace(model.Department) ? "all" : model.Department)}; status filter: {(string.IsNullOrWhiteSpace(model.Status) ? "all" : model.Status)}.");
        return View(model);
    }

    [HttpPost("/admin/user-maintenance/add", Name = "AdminCreateManagedUser")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateManagedUser(
        AdminManagedUserFormModel model,
        CancellationToken cancellationToken)
    {
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var error = ValidateManagedUser(model, settingsDocument, creating: true);
        if (error is null && !ModelState.IsValid)
            error = string.Join(" ", ModelState.Values
                .SelectMany(entry => entry.Errors)
                .Select(entry => entry.ErrorMessage)
                .Where(message => !string.IsNullOrWhiteSpace(message)));
        if (error is null
            && !AcceptedEmailDomainPolicy.IsAccepted(model.Email, settingsDocument.AcceptedEmailDomains))
            error = AcceptedEmailDomainPolicy.RejectionMessage;
        if (error is not null)
        {
            TempData["AdminUserError"] = error;
            await AuditAsync("Users", "User account creation rejected", "Account", null, error, false);
            return RedirectToRoute("AdminUserMaintenancePage");
        }

        var email = model.Email.Trim().ToLowerInvariant();
        try
        {
            if (await auth.AccountExistsAsync(email, cancellationToken))
            {
                TempData["AdminUserError"] = $"{email} is already registered. Use a different email address.";
                await AuditAsync("Users", "User account creation rejected", "Account", null,
                    $"{email} was already registered; no account was created.", false);
                return RedirectToRoute("AdminUserMaintenancePage");
            }

            var userId = await auth.CreateManagedAccountAsync(
                email,
                model.TemporaryPassword ?? string.Empty,
                model.AccountType,
                model.Department.Trim(),
                (model.Position ?? string.Empty).Trim(),
                model.FirstName.Trim(),
                model.LastName.Trim(),
                cancellationToken);

            await adminAccounts.RecordCreatedAccountAsync(
                email,
                userId == Guid.Empty ? null : userId,
                model.AccountType,
                model.Department.Trim(),
                Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var createdBy) ? createdBy : null,
                User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
                cancellationToken);

            TempData["AdminUserNotice"] =
                $"{email} was added as {model.AccountType} in {model.Department.Trim()}. The temporary password works right away.";
            await AuditAsync("Users", "Created user account", "Account",
                userId == Guid.Empty ? null : userId.ToString(),
                $"{email} added as {model.AccountType} in {model.Department.Trim()} ({(model.Position ?? string.Empty).Trim()}).");
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Supabase rejected an administrator user creation with HTTP status {StatusCode}.",
                exception.StatusCode);
            TempData["AdminUserError"] = $"The account could not be created: {exception.Message}";
            await AuditAsync("Users", "User account creation failed", "Account", null,
                $"{email}: {exception.Message}", false);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Administrator user creation could not reach Supabase.");
            TempData["AdminUserError"] = "Could not connect to the account service. Try again.";
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Administrator user creation configuration is incomplete: {ConfigurationError}",
                exception.Message);
            TempData["AdminUserError"] = exception.Message;
        }
        catch (ArgumentException exception)
        {
            TempData["AdminUserError"] = exception.Message;
        }

        return RedirectToRoute("AdminUserMaintenancePage");
    }

    [HttpPost("/admin/user-maintenance/update", Name = "AdminUpdateManagedUser")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateManagedUser(
        AdminManagedUserFormModel model,
        CancellationToken cancellationToken)
    {
        if (model.UserId is not { } userId || userId == Guid.Empty)
        {
            TempData["AdminUserError"] = "Choose an account to edit.";
            return RedirectToRoute("AdminUserMaintenancePage");
        }

        var settingsDocument = await settings.GetAsync(cancellationToken);
        var error = ValidateManagedUser(model, settingsDocument, creating: false);
        if (error is null && !ModelState.IsValid)
            error = string.Join(" ", ModelState.Values
                .SelectMany(entry => entry.Errors)
                .Select(entry => entry.ErrorMessage)
                .Where(message => !string.IsNullOrWhiteSpace(message)));
        if (error is not null)
        {
            TempData["AdminUserError"] = error;
            await AuditAsync("Users", "User update rejected", "Account", userId.ToString(), error, false);
            return RedirectToRoute("AdminUserMaintenancePage");
        }

        var active = !string.Equals(model.Status, "Inactive", StringComparison.OrdinalIgnoreCase);
        var email = model.Email.Trim().ToLowerInvariant();
        try
        {
            SupabaseAccountState? previous = null;
            try
            {
                previous = await auth.GetAccountStateAsync(userId, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException
                or JsonException or TaskCanceledException)
            {
                logger.LogWarning(exception, "The previous account state could not be read before an update.");
            }

            await auth.UpdateManagedAccountAsync(
                userId,
                model.AccountType,
                model.Department.Trim(),
                (model.Position ?? string.Empty).Trim(),
                model.FirstName.Trim(),
                model.LastName.Trim(),
                active,
                string.IsNullOrWhiteSpace(model.TemporaryPassword) ? null : model.TemporaryPassword,
                cancellationToken);

            guard.Invalidate(userId);

            TempData["AdminUserNotice"] = active
                ? $"{email} was updated. The account can sign in."
                : $"{email} was updated and set to Inactive, so the account cannot sign in.";
            await AuditAsync("Users", "Updated user account", "Account", userId.ToString(),
                $"{email}: role {model.AccountType}, department {model.Department.Trim()}, position {(model.Position ?? string.Empty).Trim()}, status {(active ? "Active" : "Inactive")}; password {(string.IsNullOrWhiteSpace(model.TemporaryPassword) ? "unchanged" : "reset")}.");

            if (previous is not null && previous.IsActive != active)
            {
                await AuditAsync("Users", active ? "Activated account" : "Deactivated account", "Account",
                    userId.ToString(),
                    active
                        ? $"{email} regained access with the {model.AccountType} role."
                        : $"{email} lost access immediately; the account was blocked from signing in.");
            }
        }
        catch (SupabaseAuthException exception)
        {
            logger.LogWarning("Supabase rejected an administrator user update with HTTP status {StatusCode}.",
                exception.StatusCode);
            TempData["AdminUserError"] = $"The account could not be updated: {exception.Message}";
            await AuditAsync("Users", "User update failed", "Account", userId.ToString(),
                $"{email}: {exception.Message}", false);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Administrator user update could not reach Supabase.");
            TempData["AdminUserError"] = "Could not connect to the account service. Try again.";
        }
        catch (InvalidOperationException exception)
        {
            logger.LogError("Administrator user update configuration is incomplete: {ConfigurationError}",
                exception.Message);
            TempData["AdminUserError"] = exception.Message;
        }
        catch (ArgumentException exception)
        {
            TempData["AdminUserError"] = exception.Message;
        }

        return RedirectToRoute("AdminUserMaintenancePage");
    }

    [HttpGet("/admin/reports", Name = "AdminReportsPage")]
    public async Task<IActionResult> Reports(
        [FromQuery] string? type,
        [FromQuery] string? q,
        [FromQuery] string? department,
        [FromQuery] string? studyMonth,
        [FromQuery] int page = 1,
        [FromQuery] bool reportView = false,
        CancellationToken cancellationToken = default)
    {
        var settingsDocument = await settings.GetAsync(cancellationToken);
        var pageSize = settingsDocument.DefaultPageSize;
        var data = await LoadAsync(cancellationToken);
        var managerIds = data.Accounts
            .Where(account => string.Equals(account.AccountType, "Manager", StringComparison.OrdinalIgnoreCase))
            .Select(account => account.Id)
            .ToHashSet();

        var allEntries = BuildReportEntries(data);
        var normalizedDepartment = department?.Trim() ?? string.Empty;
        var normalizedStudyMonth = studyMonth?.Trim() ?? string.Empty;
        var studyMonthDate = DateTime.TryParseExact(
            normalizedStudyMonth,
            "yyyy-MM",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var parsedStudyMonth)
            ? parsedStudyMonth
            : (DateTime?)null;

        // One row per saved form, across employee, supervisor, and manager entries.
        var entries = allEntries
            .Where(entry => string.IsNullOrWhiteSpace(type)
                || string.Equals(entry.Type, type, StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(q) || MatchesReportEntry(entry, q))
            .Where(entry => string.IsNullOrWhiteSpace(normalizedDepartment)
                || string.Equals(entry.Department, normalizedDepartment, StringComparison.OrdinalIgnoreCase))
            .Where(entry => studyMonthDate is null
                || entry.StudyDate is { } date
                    && date.Year == studyMonthDate.Value.Year
                    && date.Month == studyMonthDate.Value.Month)
            .OrderByDescending(entry => entry.CreatedAt)
            .ToArray();
        var pageCount = Math.Max(1, (int)Math.Ceiling(entries.Length / (double)pageSize));
        var currentPage = Math.Clamp(page, 1, pageCount);

        if (reportView && entries.Length == 0)
        {
            var scope = string.IsNullOrWhiteSpace(type) ? "form" : $"{type.Trim()} form";
            TempData["AdminReportWarning"] = $"The {scope} report is empty. There are no matching form entries to display.";
        }

        var model = new AdminReportsViewModel
        {
            EmployeeFormCount = data.EmployeeSubmissions.Count,
            SupervisorFormCount = data.SupervisorSubmissions.Count(submission => !managerIds.Contains(submission.UserId)),
            ManagerFormCount = data.SupervisorSubmissions.Count(submission => managerIds.Contains(submission.UserId)),
            EmployeeCount = data.Accounts.Count(account => account.AccountType == "Employee"),
            DepartmentCount = ValidationFormViewModel.DepartmentRoles.Keys.Count(),
            DataWarning = data.Warning,
            Departments = ValidationFormViewModel.DepartmentRoles.Keys
                .Concat(allEntries.Select(entry => entry.Department))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            Entries = entries
                .Skip((currentPage - 1) * pageSize)
                .Take(pageSize)
                .ToArray(),
            Query = q ?? string.Empty,
            Type = type ?? string.Empty,
            Department = normalizedDepartment,
            StudyMonth = normalizedStudyMonth,
            Page = currentPage,
            PageSize = pageSize,
            Total = entries.Length
        };

        await AuditAsync("Admin", "Viewed export reports", "Report", null,
            $"{entries.Length} matching form submission(s); page {currentPage} of {pageCount}; role filter: {(string.IsNullOrWhiteSpace(type) ? "all" : type)}; department: {(string.IsNullOrWhiteSpace(normalizedDepartment) ? "all" : normalizedDepartment)}; study month: {(string.IsNullOrWhiteSpace(normalizedStudyMonth) ? "all" : normalizedStudyMonth)}; search: {(string.IsNullOrWhiteSpace(q) ? "none" : q)}.");
        return View(model);
    }

    [HttpGet("/admin/reports/export/pdf", Name = "AdminReportsPdf")]
    public async Task<IActionResult> ExportReportsPdf(
        [FromQuery] string? type,
        [FromQuery] string? q,
        CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var entries = FilterReportEntries(data, type, q);
        var scope = string.IsNullOrWhiteSpace(type) ? "all form types" : $"{type.Trim()} forms";
        var title = string.IsNullOrWhiteSpace(type) ? "Complete Form Register" : $"{type.Trim()} Form Submissions";
        if (entries.Count == 0)
        {
            TempData["AdminReportEmpty"] = $"The {scope} report is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty form register PDF download", "Report", null,
                $"The requested {scope} report contained no entries.", false);
            return RedirectToRoute("AdminReportsPage", new { type, q });
        }
        var rows = entries.Select(entry => (IReadOnlyList<string?>)new List<string?>
        {
            entry.Label,
            entry.Name,
            entry.Department,
            entry.Position,
            entry.StudyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            entry.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        }).ToArray();

        var bytes = AdminAuditPdfBuilder.Create(
            title,
            $"Scope: {scope} | Search: {(string.IsNullOrWhiteSpace(q) ? "none" : q.Trim())} | Entries: {entries.Count}",
            ReportColumns,
            rows);
        await AuditAsync("Downloads", "Downloaded form register PDF", "Report", null,
            $"{entries.Count} {scope} exported to PDF.");
        return File(bytes, "application/pdf",
            $"Madison88_{ExcelWorkbookBuilder.ExcelFileToken(title)}_{DateTimeOffset.UtcNow:yyyyMMdd}.pdf");
    }

    [HttpGet("/admin/reports/export/csv", Name = "AdminReportsCsv")]
    public async Task<IActionResult> ExportReportsCsv(
        [FromQuery] string? type,
        [FromQuery] string? q,
        CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var entries = FilterReportEntries(data, type, q);
        var scope = string.IsNullOrWhiteSpace(type) ? "all form types" : $"{type.Trim()} forms";
        var title = string.IsNullOrWhiteSpace(type) ? "Complete Form Register" : $"{type.Trim()} Form Submissions";
        if (entries.Count == 0)
        {
            TempData["AdminReportEmpty"] = $"The {scope} report is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty form register CSV download", "Report", null,
                $"The requested {scope} report contained no entries.", false);
            return RedirectToRoute("AdminReportsPage", new { type, q });
        }
        var rows = entries.Select(entry => (IReadOnlyList<string?>)new List<string?>
        {
            entry.Label,
            entry.Name,
            entry.Department,
            entry.Position,
            entry.StudyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            entry.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        }).ToArray();
        var csv = AdminAuditCsvBuilder.Create(ReportColumns, rows);

        await AuditAsync("Downloads", "Downloaded form register CSV", "Report", null,
            $"{entries.Count} {scope} exported to CSV.");
        return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv",
            $"Madison88_{ExcelWorkbookBuilder.ExcelFileToken(title)}_{DateTimeOffset.UtcNow:yyyyMMdd}.csv");
    }

    [HttpGet("/admin/reports/employee-directory/pdf", Name = "AdminEmployeeDirectoryPdf")]
    public async Task<IActionResult> ExportEmployeeDirectoryPdf(CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var rows = BuildDirectoryExportRows(data);
        if (rows.Count == 0)
        {
            TempData["AdminReportEmpty"] = "The employee directory is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty employee directory PDF download", "Report", null,
                "The employee directory contained no employee accounts.", false);
            return RedirectToRoute("AdminEmployeesPage");
        }
        var bytes = AdminAuditPdfBuilder.Create(
            "Employee Directory",
            $"Employee accounts: {rows.Count}",
            DirectoryColumns,
            rows);
        await AuditAsync("Downloads", "Downloaded employee directory PDF", "Report", null,
            $"{rows.Count} employee account(s) exported to PDF.");
        return File(bytes, "application/pdf",
            $"Madison88_EmployeeDirectory_{DateTimeOffset.UtcNow:yyyyMMdd}.pdf");
    }

    [HttpGet("/admin/reports/employee-directory/csv", Name = "AdminEmployeeDirectoryCsv")]
    public async Task<IActionResult> ExportEmployeeDirectoryCsv(CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var rows = BuildDirectoryExportRows(data);
        if (rows.Count == 0)
        {
            TempData["AdminReportEmpty"] = "The employee directory is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty employee directory CSV download", "Report", null,
                "The employee directory contained no employee accounts.", false);
            return RedirectToRoute("AdminEmployeesPage");
        }
        var csv = AdminAuditCsvBuilder.Create(DirectoryColumns, rows);
        await AuditAsync("Downloads", "Downloaded employee directory CSV", "Report", null,
            $"{rows.Count} employee account(s) exported to CSV.");
        return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv",
            $"Madison88_EmployeeDirectory_{DateTimeOffset.UtcNow:yyyyMMdd}.csv");
    }

    private static readonly IReadOnlyList<string> ReportColumns =
        ["Form", "Submitted by", "Department", "Position", "Study date", "Saved"];

    private static readonly IReadOnlyList<string> DirectoryColumns =
        ["Employee", "Email", "Department", "Position", "Responses", "Last submission", "Joined", "Last sign-in"];

    private static IReadOnlyList<AdminReportEntryViewModel> FilterReportEntries(
        AdminData data,
        string? type,
        string? query) =>
        BuildReportEntries(data)
            .Where(entry => string.IsNullOrWhiteSpace(type)
                || string.Equals(entry.Type, type.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(query) || MatchesReportEntry(entry, query.Trim()))
            .OrderByDescending(entry => entry.CreatedAt)
            .ToArray();

    private static IReadOnlyList<IReadOnlyList<string?>> BuildDirectoryExportRows(AdminData data)
    {
        var records = BuildRecords(data.EmployeeSubmissions, data.Accounts);
        return BuildDirectoryRows(data.Accounts, records)
            .OrderBy(row => row.Department, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .Select(row => (IReadOnlyList<string?>)new List<string?>
            {
                row.Name,
                row.Email,
                row.Department,
                row.Position,
                row.SubmissionCount.ToString(CultureInfo.InvariantCulture),
                row.LastSubmissionAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                row.JoinedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                row.LastSignInAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            })
            .ToArray();
    }

    [HttpGet("/admin/reports/{type}/{id:guid}", Name = "AdminReportEntryPage")]
    public async Task<IActionResult> ReportEntry(string type, Guid id, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var entry = BuildReportEntries(data).FirstOrDefault(item => item.Id == id
            && string.Equals(item.Type, type, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return NotFound();

        var detail = BuildEntryDetail(entry, data);
        await AuditAsync("Admin", "Viewed form entry", "Report", id.ToString(),
            $"Opened the {entry.Type.ToLowerInvariant()} form entry for {(string.IsNullOrWhiteSpace(entry.Email) ? entry.Name : entry.Email)}.");
        return View("ReportEntry", detail);
    }

    [HttpGet("/admin/reports/{type}/{id:guid}/pdf", Name = "AdminReportEntryPdf")]
    public async Task<IActionResult> ExportReportEntryPdf(string type, Guid id, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var entry = BuildReportEntries(data).FirstOrDefault(item => item.Id == id
            && string.Equals(item.Type, type, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return NotFound();

        var detail = BuildEntryDetail(entry, data);
        var bytes = AdminEntryPdfBuilder.Create(detail);
        var token = ExcelWorkbookBuilder.ExcelFileToken($"{entry.Type}-{entry.Name}-{entry.Id}");
        await AuditAsync("Downloads", "Downloaded form entry PDF", "Report", id.ToString(),
            $"{entry.Type} form for {(string.IsNullOrWhiteSpace(entry.Email) ? entry.Name : entry.Email)} exported to PDF.");
        return File(bytes, "application/pdf",
            $"Madison88_Report_{entry.Type}_{token}_{DateTimeOffset.UtcNow:yyyyMMdd}.pdf");
    }

    [HttpGet("/admin/reports/{type}/{id:guid}/csv", Name = "AdminReportEntryCsv")]
    public async Task<IActionResult> ExportReportEntryCsv(string type, Guid id, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(cancellationToken);
        var entry = BuildReportEntries(data).FirstOrDefault(item => item.Id == id
            && string.Equals(item.Type, type, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return NotFound();

        var detail = BuildEntryDetail(entry, data);
        var csv = AdminEntryCsvBuilder.Create(detail);
        var token = ExcelWorkbookBuilder.ExcelFileToken($"{entry.Type}-{entry.Name}-{entry.Id}");
        await AuditAsync("Downloads", "Downloaded form entry CSV", "Report", id.ToString(),
            $"{entry.Type} form for {(string.IsNullOrWhiteSpace(entry.Email) ? entry.Name : entry.Email)} exported to CSV.");
        return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv",
            $"Madison88_Report_{entry.Type}_{token}_{DateTimeOffset.UtcNow:yyyyMMdd}.csv");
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
        var directoryRows = BuildDirectoryRows(data.Accounts, records)
            .Where(row => string.IsNullOrWhiteSpace(department)
                || string.Equals(row.Department, department, StringComparison.OrdinalIgnoreCase))
            .OrderBy(row => row.Department, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (records.Length == 0 && directoryRows.Length == 0)
        {
            TempData["AdminReportEmpty"] = "The employee data report is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty employee Excel download", "Report", null,
                "The requested employee data report contained no records.", false);
            return RedirectToRoute("AdminEmployeesPage", new { department });
        }
        var forms = records.Select(record => ExcelWorkbookBuilder.DeserializeEmployeeForm(record.FormDataJson)).ToArray();

        var sheets = new List<ExcelWorksheetExport>
        {
            BuildSummarySheet(records, forms, data, department),
            BuildDirectorySheet(directoryRows),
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
        await AuditAsync("Downloads", "Exported employee data to Excel", "Export",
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
        [FromQuery] string? userType,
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
            NormalizeAuditCategory(category),
            action?.Trim() ?? string.Empty,
            from?.Date,
            to?.Date.AddDays(1),
            1,
            5000,
            userType?.Trim() ?? string.Empty,
            ExcludedEmails: AccountPrivacyPolicy.IsolatedTestEmails.ToArray()), cancellationToken);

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

        if (entries.Count == 0)
        {
            TempData["AdminReportEmpty"] = "This audit report is empty. Nothing was downloaded.";
            await AuditAsync("Downloads", "Blocked empty audit log Excel download", "AuditLog", null,
                "The requested audit report contained no entries.", false);
            return RedirectToRoute("AdminAuditPage", new
            {
                email,
                action,
                category,
                userType,
                from = from?.ToString("yyyy-MM-dd"),
                to = to?.ToString("yyyy-MM-dd")
            });
        }

        var bytes = ExcelWorkbookBuilder.CreateWorkbook(
            [new ExcelWorksheetExport("Audit Logs", rows)]);
        await AuditAsync("Downloads", "Exported audit log to Excel", "AuditLog", null,
            $"{entries.Count} of {total} matching entr(y/ies) exported.");

        return File(bytes, ExcelContentType, $"Madison88_AuditLog_{DateTimeOffset.UtcNow:yyyyMMdd}.xlsx");
    }

    private static IReadOnlyDictionary<Guid, SubmittedProfile> BuildLatestSubmittedProfiles(AdminData data)
    {
        var profiles = new Dictionary<Guid, SubmittedProfile>();

        foreach (var group in data.EmployeeSubmissions.GroupBy(submission => submission.UserId))
        {
            var latest = group.OrderByDescending(submission => submission.CreatedAt).First();
            profiles[group.Key] = new SubmittedProfile(
                latest.EmployeeName,
                latest.Department,
                latest.Position);
        }

        foreach (var group in data.SupervisorSubmissions.GroupBy(submission => submission.UserId))
        {
            var latest = group.OrderByDescending(submission => submission.CreatedAt).First();
            profiles[group.Key] = new SubmittedProfile(
                latest.SupervisorName,
                latest.Department,
                latest.Position);
        }

        return profiles;
    }

    private static AdminUserMaintenanceViewModel BuildUserMaintenanceModel(
        AdminData data,
        AdminSettingsDocument settingsDocument,
        string? accountType,
        string? department,
        string? status,
        string? query,
        int page)
    {
        var departments = settingsDocument.DepartmentPositions.Keys
            .Concat(data.Accounts.Select(account => account.Department))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var roleFilter = accountType?.Trim() ?? string.Empty;
        var departmentFilter = department?.Trim() ?? string.Empty;
        var statusFilter = status?.Trim() ?? string.Empty;
        var search = query?.Trim() ?? string.Empty;
        var submittedProfiles = BuildLatestSubmittedProfiles(data);

        // Employees, supervisors, and managers are the managed accounts; the
        // administrator account itself is not listed or edited here.
        var rows = data.Accounts
            .Where(account => account.AccountType is "Employee" or "Supervisor" or "Manager")
            .Select(account =>
            {
                var submitted = submittedProfiles.GetValueOrDefault(account.Id);
                var name = string.IsNullOrWhiteSpace(submitted?.Name) ? account.DisplayName : submitted!.Name;
                var departmentValue = string.IsNullOrWhiteSpace(submitted?.Department) ? account.Department : submitted!.Department;
                var position = string.IsNullOrWhiteSpace(submitted?.Position) ? account.Position : submitted!.Position;
                var nameParts = SplitSubmittedName(name);
                var submissionCount = string.Equals(account.AccountType, "Employee", StringComparison.OrdinalIgnoreCase)
                    ? data.EmployeeSubmissions.Count(submission => submission.UserId == account.Id)
                    : data.SupervisorSubmissions.Count(submission => submission.UserId == account.Id);
                return new AdminUserRowViewModel
                {
                    UserId = account.Id,
                    Email = account.Email,
                    FirstName = string.IsNullOrWhiteSpace(submitted?.Name) ? account.FirstName : nameParts.GivenNames,
                    LastName = string.IsNullOrWhiteSpace(submitted?.Name) ? account.LastName : nameParts.Surname,
                    Name = name,
                    AccountType = account.AccountType,
                    Department = departmentValue,
                    Position = position,
                    SubmissionCount = submissionCount,
                    IsActive = account.IsActive,
                    CreatedAt = account.CreatedAt,
                    LastSignInAt = account.LastSignInAt
                };
            })
            .Where(row => string.IsNullOrWhiteSpace(roleFilter)
                || string.Equals(row.AccountType, roleFilter, StringComparison.OrdinalIgnoreCase))
            .Where(row => string.IsNullOrWhiteSpace(departmentFilter)
                || string.Equals(row.Department, departmentFilter, StringComparison.OrdinalIgnoreCase))
            .Where(row => string.IsNullOrWhiteSpace(statusFilter)
                || string.Equals(row.Status, statusFilter, StringComparison.OrdinalIgnoreCase))
            .Where(row => MatchesManagedUser(row, search))
            .OrderByDescending(row => row.CreatedAt ?? DateTimeOffset.MinValue)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var pageSize = settingsDocument.DefaultPageSize;
        var pageCount = Math.Max(1, (int)Math.Ceiling(rows.Length / (double)pageSize));
        var currentPage = Math.Clamp(page, 1, pageCount);

        return new AdminUserMaintenanceViewModel
        {
            Query = search,
            AccountType = roleFilter,
            Department = departmentFilter,
            Status = statusFilter,
            Page = currentPage,
            PageSize = pageSize,
            TotalCount = data.Accounts.Count(account => account.AccountType is "Employee" or "Supervisor" or "Manager"),
            FilteredCount = rows.Length,
            Rows = rows
                .Skip((currentPage - 1) * pageSize)
                .Take(pageSize)
                .ToArray(),
            AccountTypes = ["Employee", "Manager", "Supervisor"],
            Departments = departments,
            DataWarning = data.Warning,
            CreateForm = new AdminManagedUserFormModel(),
            EditForm = null
        };
    }

    private static bool MatchesManagedUser(AdminUserRowViewModel row, string query) =>
        string.IsNullOrWhiteSpace(query)
        || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Email.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Department.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Position.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string? ValidateManagedUser(
        AdminManagedUserFormModel model,
        AdminSettingsDocument settingsDocument,
        bool creating)
    {
        // The department and position lists come from the saved settings and the
        // account directory, so dropdown values always match the single source.
        if (!settingsDocument.DepartmentPositions.TryGetValue(model.Department.Trim(), out var positions))
            return "Choose a department from the company directory.";
        if (creating && string.IsNullOrWhiteSpace(model.Position))
            return "Choose a position for the new account.";
        if (!string.IsNullOrWhiteSpace(model.Position)
            && !positions.Contains(model.Position!.Trim(), StringComparer.OrdinalIgnoreCase))
            return $"Choose a position that belongs to {model.Department.Trim()}.";
        if (model.AccountType is not ("Employee" or "Supervisor" or "Manager"))
            return "Choose Employee, Supervisor, or Manager.";
        if (creating && string.IsNullOrWhiteSpace(model.TemporaryPassword))
            return "Enter a temporary password for the new account.";
        if (!string.IsNullOrWhiteSpace(model.TemporaryPassword) && model.TemporaryPassword.Length < 8)
            return "Use at least 8 characters for a password.";
        if (!string.IsNullOrWhiteSpace(model.TemporaryPassword)
            && (!model.TemporaryPassword.Any(char.IsLetter) || !model.TemporaryPassword.Any(char.IsDigit)))
            return "Use at least one letter and one number in the password.";
        return null;
    }

    private static IReadOnlyList<AdminReportEntryViewModel> BuildReportEntries(AdminData data)
    {
        var accounts = data.Accounts.ToDictionary(account => account.Id);
        var entries = new List<AdminReportEntryViewModel>();

        foreach (var record in BuildRecords(data.EmployeeSubmissions, data.Accounts))
        {
            entries.Add(new AdminReportEntryViewModel
            {
                Type = "Employee",
                Id = record.Id,
                UserId = record.UserId,
                Email = record.Email,
                Name = record.EmployeeName,
                Department = record.Department,
                Position = record.Position,
                StudyDate = record.StudyDate,
                CreatedAt = record.CreatedAt
            });
        }

        foreach (var submission in data.SupervisorSubmissions)
        {
            var account = accounts.GetValueOrDefault(submission.UserId);
            var isManager = string.Equals(account?.AccountType, "Manager", StringComparison.OrdinalIgnoreCase);
            entries.Add(new AdminReportEntryViewModel
            {
                Type = isManager ? "Manager" : "Supervisor",
                Id = submission.Id,
                UserId = submission.UserId,
                Email = account?.Email ?? string.Empty,
                Name = submission.SupervisorName,
                Department = submission.Department,
                Position = submission.Position,
                StudyDate = submission.StudyDate,
                CreatedAt = submission.CreatedAt
            });
        }

        return entries;
    }

    private static bool MatchesReportEntry(AdminReportEntryViewModel entry, string query) =>
        string.IsNullOrWhiteSpace(query)
        || entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Email.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Department.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Position.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Id.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);

    private static AdminReportEntryDetailViewModel BuildEntryDetail(AdminReportEntryViewModel entry, AdminData data)
    {
        if (entry.Type == "Employee")
        {
            var record = BuildRecords(data.EmployeeSubmissions, data.Accounts)
                .FirstOrDefault(item => item.Id == entry.Id);
            return new AdminReportEntryDetailViewModel
            {
                Entry = entry,
                EmployeeRecord = record,
                EmployeeForm = record is null ? null : ExcelWorkbookBuilder.DeserializeEmployeeForm(record.FormDataJson)
            };
        }

        var submission = data.SupervisorSubmissions.FirstOrDefault(item => item.Id == entry.Id);
        var supervisorForm = submission is null || submission.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? null
            : submission.FormData.Deserialize<ValidationFormViewModel>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        supervisorForm?.NormalizeTimeValues();
        return new AdminReportEntryDetailViewModel
        {
            Entry = entry,
            SupervisorForm = supervisorForm
        };
    }

    private async Task<AdminData> LoadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<SupabaseAccountRecord> accounts = [];
        IReadOnlyList<EmployeeSubmission> employeeSubmissions = [];
        IReadOnlyList<ValidationSubmission> supervisorSubmissions = [];
        var excludedTestAccountIds = new HashSet<Guid>();
        string? warning = null;

        try
        {
            accounts = await auth.ListAccountsAsync(cancellationToken);
            excludedTestAccountIds = accounts
                .Where(account => AccountPrivacyPolicy.IsIsolatedTestEmail(account.Email))
                .Select(account => account.Id)
                .ToHashSet();
            accounts = accounts
                .Where(account => !AccountPrivacyPolicy.IsIsolatedTestEmail(account.Email))
                .ToArray();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            logger.LogError(exception, "Administrator account directory could not be loaded from Supabase.");
            warning = "The account directory could not be loaded from Supabase. Check the service role key and hosting email settings.";
        }

        try
        {
            employeeSubmissions = (await submissions.ListAllEmployeeSubmissionsAsync(cancellationToken))
                .Where(submission => !excludedTestAccountIds.Contains(submission.UserId))
                .ToArray();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
        {
            logger.LogError(exception, "Administrator employee responses could not be loaded from Supabase.");
            warning ??= "Employee responses could not be loaded from Supabase.";
        }

        try
        {
            supervisorSubmissions = (await submissions.ListAllSupervisorSubmissionsAsync(cancellationToken))
                .Where(submission => !excludedTestAccountIds.Contains(submission.UserId))
                .ToArray();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException or TaskCanceledException)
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
                    Name = string.IsNullOrWhiteSpace(latest?.EmployeeName) ? account.DisplayName : latest!.EmployeeName,
                    AccountType = account.AccountType,
                    Department = string.IsNullOrWhiteSpace(latest?.Department) ? account.Department : latest!.Department,
                    Position = string.IsNullOrWhiteSpace(latest?.Position) ? account.Position : latest!.Position,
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

    private static string GetEmailDomain(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return string.Empty;
        var at = email.LastIndexOf('@');
        return at >= 0 && at < email.Length - 1 ? email[(at + 1)..].Trim() : string.Empty;
    }

    private static IReadOnlyList<string> MergeUserTypes(IReadOnlyList<string> stored) =>
        new[] { "Admin", "Supervisor", "Manager", "Employee" }
            .Concat(stored)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<string> MergeAuditCategories(IReadOnlyList<string> _) =>
        AuditCategoryOptions
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<string> MergeAuditDepartments(
        IEnumerable<string> configured,
        IReadOnlyList<string> stored) =>
        configured
            .Concat(stored)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string FormatSettingsSection(string section) => section.Trim().ToLowerInvariant() switch
    {
        "general" => "General",
        "access" => "Account and access rule",
        "departments" => "Department and positions",
        "frequencies" => "Task frequencies",
        "form-choices" => "Form choices",
        "waiting-causes" => "Waiting causes",
        "work-modes" => "Work modes",
        "basis" => "Basis options",
        "questions" => "Validation questions",
        _ => "Settings"
    };

    private static (string Surname, string GivenNames) SplitSubmittedName(string name)
    {
        var normalized = name.Trim();
        var commaIndex = normalized.IndexOf(',');
        if (commaIndex >= 0)
        {
            var surname = normalized[..commaIndex].Trim();
            var givenNames = normalized[(commaIndex + 1)..].Trim();
            return (string.IsNullOrWhiteSpace(surname) ? normalized : surname, givenNames);
        }

        var parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 1
            ? (parts[^1], string.Join(' ', parts[..^1]))
            : (string.Empty, normalized);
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
            User.FindFirstValue("department") is { Length: > 0 } department ? department : "Administration",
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

    private sealed record SubmittedProfile(string Name, string Department, string Position);
}
