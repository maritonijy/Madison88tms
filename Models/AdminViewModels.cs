using SupervisorValidation.Services;

namespace SupervisorValidation.Models;

/// <summary>Account metadata returned by the Supabase admin user API.</summary>
public sealed class SupabaseAccountRecord
{
    public Guid Id { get; init; }
    public string Email { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public bool IsActive { get; init; } = true;
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? LastSignInAt { get; init; }

    public string FullName => string.Join(' ',
        new[] { FirstName, LastName }.Where(value => !string.IsNullOrWhiteSpace(value)));

    /// <summary>Name shown in lists; falls back to the email name when no name is stored.</summary>
    public string DisplayName => FullName.Length > 0
        ? FullName
        : Email.Split('@')[0];
}

public sealed class AdminAccountRowViewModel
{
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public int SubmissionCount { get; init; }
    public DateTime? LastSubmissionAt { get; init; }
    public DateTimeOffset? JoinedAt { get; init; }
    public DateTimeOffset? LastSignInAt { get; init; }
}

public sealed class AdminDashboardViewModel
{
    public string DashboardMode { get; init; } = "general";
    public bool IsGeneralDashboard => DashboardMode == "general";
    public bool IsEmployeeDashboard => DashboardMode == "employee";
    public bool IsValidationDashboard => DashboardMode is "supervisor" or "manager";
    public string DashboardTitle => DashboardMode switch
    {
        "employee" => "Employee Dashboard",
        "supervisor" => "Supervisor Dashboard",
        "manager" => "Manager Dashboard",
        _ => "General Dashboard"
    };
    public string DashboardDescription => DashboardMode switch
    {
        "employee" => "Employee accounts, completed workday forms, and activity trends.",
        "supervisor" => "Supervisor validation activity and employees covered by submitted reviews.",
        "manager" => "Manager validation activity and employees covered by submitted reviews.",
        _ => "Company-wide view of employee responses, supervisor and manager validations, account totals, departments, and system activity."
    };
    public string SelectedDepartment { get; init; } = string.Empty;
    public IReadOnlyList<string> DepartmentOptions { get; init; } = [];
    public string DepartmentChartSource { get; init; } = "overall";
    public string DepartmentChartTitle => DashboardMode switch
    {
        "supervisor" => "Supervisor submissions by department",
        "manager" => "Manager submissions by department",
        _ => DepartmentChartSource switch
        {
            "overall" => "All responses by department",
            "supervisor" => "Supervisor submissions by department",
            "manager" => "Manager submissions by department",
            _ => "Employee responses by department"
        }
    };
    public IReadOnlyList<AdminChartBarViewModel> DepartmentChartData { get; init; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<AdminDashboardDetailViewModel>> DepartmentChartDetails { get; init; } =
        new Dictionary<string, IReadOnlyList<AdminDashboardDetailViewModel>>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<AdminChartBarViewModel> DashboardRoleData { get; init; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<AdminDashboardDetailViewModel>> RoleChartDetails { get; init; } =
        new Dictionary<string, IReadOnlyList<AdminDashboardDetailViewModel>>(StringComparer.OrdinalIgnoreCase);
    public string RoleChartTitle => DashboardMode switch
    {
        "employee" => "Employee accounts by department",
        "supervisor" => "Supervisor accounts by department",
        "manager" => "Manager accounts by department",
        _ => "Accounts by role"
    };
    public int DashboardAccountCount { get; init; }
    public int DashboardSubmissionCount { get; init; }
    public int DashboardCoveredEmployees { get; init; }
    public int DashboardDepartmentCount { get; init; }
    public double DashboardAverageValue { get; init; }
    public string DashboardAverageLabel { get; init; } = string.Empty;
    public IReadOnlyList<AdminValidationDepartmentStatViewModel> DashboardValidationDepartments { get; init; } = [];
    public IReadOnlyList<AdminChartBarViewModel> DashboardDailyVolume { get; init; } = [];
    public int DailyWindowOffsetDays { get; init; }
    public DateTime DailyWindowStart { get; init; }
    public DateTime DailyWindowEnd { get; init; }
    public IReadOnlyList<AdminActivityItemViewModel> DashboardRecentSubmissions { get; init; } = [];
    public int TotalAccounts { get; init; }
    public int AdminAccounts { get; init; }
    public int EmployeeAccounts { get; init; }
    public int SupervisorAccounts { get; init; }
    public int ManagerAccounts { get; init; }
    public int TotalEmployeeSubmissions { get; init; }
    public int TotalSupervisorSubmissions { get; init; }
    public int TotalManagerSubmissions { get; init; }
    public int TotalResponses => TotalEmployeeSubmissions + TotalSupervisorSubmissions + TotalManagerSubmissions;
    public int DistinctEmployeesWithSubmissions { get; init; }
    public int DepartmentsWithData { get; init; }
    public int SubmissionsLast7Days { get; init; }
    public int SubmissionsToday { get; init; }
    public double AverageActiveMinutes { get; init; }
    public double AverageWaitingMinutes { get; init; }
    public double AverageTasksPerResponse { get; init; }
    public double TotalWaitingHours { get; init; }
    public IReadOnlyList<AdminDepartmentStatViewModel> Departments { get; init; } = [];
    public IReadOnlyList<AdminChartBarViewModel> DelayCauses { get; init; } = [];
    public IReadOnlyList<AdminChartBarViewModel> DailyVolume { get; init; } = [];
    public IReadOnlyList<AdminActivityItemViewModel> RecentSubmissions { get; init; } = [];
    public IReadOnlyList<AdminActivityItemViewModel> RecentRegistrations { get; init; } = [];
    public IReadOnlyList<AuditLogEntry> RecentAudit { get; init; } = [];
    public int AuditPage { get; init; } = 1;
    public int AuditPageSize { get; init; } = 5;
    public int AuditTotal { get; init; }
    public int AuditPageCount => AuditPageSize <= 0
        ? 1
        : Math.Max(1, (int)Math.Ceiling(AuditTotal / (double)AuditPageSize));
    public bool AuditConfigured { get; init; }
    public string? AuditWarning { get; init; }
    public string? DataWarning { get; init; }

    public int DashboardAccountPercent => TotalAccounts <= 0
        ? 0
        : (int)Math.Round(DashboardAccountCount * 100.0 / TotalAccounts);
    public int DashboardSubmissionPercent => TotalResponses <= 0
        ? 0
        : (int)Math.Round(DashboardSubmissionCount * 100.0 / TotalResponses);
}

public sealed class AdminFormPreviewViewModel
{
    public string Module { get; init; } = "employee";
    public string PreviewUrl { get; init; } = string.Empty;
}

public sealed class AdminSubmissionsViewModel
{
    public string ContentUrl { get; init; } = string.Empty;
}

public sealed class AdminDashboardDetailViewModel
{
    public string Name { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string CompanyDomain { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public DateTime? RegisteredAt { get; init; }
    public DateTime? SubmittedAt { get; init; }
    public DateTime? OccurredAt { get; init; }
}

public sealed class AdminDepartmentStatViewModel
{
    public string Department { get; init; } = string.Empty;
    public int Employees { get; init; }
    public int ResponseCount { get; init; }
    public int OverallResponseCount { get; init; }
    public int SupervisorResponseCount { get; init; }
    public int ManagerResponseCount { get; init; }
    public double AverageActiveMinutes { get; init; }
    public double AverageWaitingMinutes { get; init; }
    public double DelayRate { get; init; }
    public DateTime? LastSubmissionAt { get; init; }
}

public sealed class AdminValidationDepartmentStatViewModel
{
    public string Department { get; init; } = string.Empty;
    public int SubmissionCount { get; init; }
    public int EmployeesCovered { get; init; }
    public DateTime? LastSubmissionAt { get; init; }
}

public sealed class AdminChartBarViewModel
{
    public string Label { get; init; } = string.Empty;
    public double Value { get; init; }
    public string ValueText { get; init; } = string.Empty;
    public double Percent { get; init; }
    public string TooltipText { get; init; } = string.Empty;
}

public sealed class AdminActivityItemViewModel
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public DateTime OccurredAt { get; init; }
}

/// <summary>One entry of the administrator's module acceptance checklist.</summary>
public sealed class AdminAcceptanceCheckViewModel
{
    public string Name { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public bool Passed => string.Equals(Status, "Passed", StringComparison.OrdinalIgnoreCase);
}

public sealed class AdminAcceptanceViewModel
{
    public IReadOnlyList<AdminAcceptanceCheckViewModel> Checks { get; init; } = [];
    public int TotalCount => Checks.Count;
    public int PassedCount => Checks.Count(check => check.Passed);
    public int FailedCount => TotalCount - PassedCount;
}

public sealed class AdminEmployeesViewModel
{
    public string Department { get; init; } = string.Empty;
    public string Query { get; init; } = string.Empty;
    public IReadOnlyList<AdminAccountRowViewModel> Rows { get; init; } = [];
    public int TotalRows { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(TotalRows / (double)PageSize));
    public IReadOnlyList<string> Departments { get; init; } = [];
    public IReadOnlyList<string> Roles { get; init; } = [];
    public IReadOnlyList<AdminCreatedAccountRowViewModel> CreatedAccounts { get; init; } = [];
    public int TotalSubmissions { get; init; }
    public int LoadedSubmissions { get; init; }
    public string? DataWarning { get; init; }
    public string? CreatedAccountsWarning { get; init; }
}

/// <summary>An employee account created by an administrator from the admin workspace.</summary>
public sealed class AdminCreatedAccountRowViewModel
{
    public long Id { get; init; }
    public string Email { get; init; } = string.Empty;
    public Guid? UserId { get; init; }
    public string Role { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string CreatedBy { get; init; } = string.Empty;
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class AdminCreateEmployeeViewModel : System.ComponentModel.DataAnnotations.IValidatableObject
{
    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.EmailAddress]
    [System.ComponentModel.DataAnnotations.StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    public string Department { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.RegularExpression("^(Employee|Supervisor|Manager)$",
        ErrorMessage = "Choose Employee, Supervisor, or Manager.")]
    public string Role { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.MinLength(8)]
    [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Password)]
    public string Password { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.Compare(nameof(Password),
        ErrorMessage = "The password and confirmation password do not match.")]
    [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Password)]
    public string ConfirmPassword { get; set; } = string.Empty;

    public IEnumerable<System.ComponentModel.DataAnnotations.ValidationResult> Validate(
        System.ComponentModel.DataAnnotations.ValidationContext validationContext)
    {
        if (!ValidationFormViewModel.DepartmentRoles.ContainsKey(Department))
            yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                "Choose a valid department.", [nameof(Department)]);
    }
}

public sealed class AdminDepartmentsViewModel
{
    public IReadOnlyList<AdminDepartmentStatViewModel> Departments { get; init; } = [];
    public IReadOnlyList<AdminDepartmentStatViewModel> PageDepartments { get; init; } = [];
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public int PageCount => PageSize <= 0
        ? 1
        : Math.Max(1, (int)Math.Ceiling(Departments.Count / (double)PageSize));
    public int TotalResponses { get; init; }
    public string? DataWarning { get; init; }
}

public sealed class AdminAuditViewModel
{
    public IReadOnlyList<AuditLogEntry> Entries { get; init; } = [];
    public int Total { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 5;
    public string Email { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string UserType { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Search { get; init; } = string.Empty;
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public IReadOnlyList<string> Actions { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> UserTypes { get; init; } = [];
    public IReadOnlyList<string> Departments { get; init; } = [];
    public bool AuditConfigured { get; init; }
    public string? AuditWarning { get; init; }
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

public sealed class AdminPaginationViewModel
{
    public int Page { get; init; } = 1;
    public int PageCount { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public int Total { get; init; }
    public int ItemCount { get; init; }
    public string SummaryLabel { get; init; } = "items";
    public string RouteName { get; init; } = string.Empty;
    public string PageParameterName { get; init; } = "page";
    public IReadOnlyDictionary<string, object?> RouteValues { get; init; } =
        new Dictionary<string, object?>();

    public int FirstItem => Total == 0 ? 0 : ((Math.Max(1, Page) - 1) * Math.Max(1, PageSize)) + 1;
    public int LastItem => FirstItem == 0 ? 0 : FirstItem + Math.Max(0, ItemCount) - 1;

    public IReadOnlyList<int?> PageNumbers
    {
        get
        {
            var pageCount = Math.Max(1, PageCount);
            if (pageCount <= 7)
                return Enumerable.Range(1, pageCount).Select(page => (int?)page).ToArray();

            var currentPage = Math.Clamp(Page, 1, pageCount);
            var start = Math.Max(2, currentPage - 1);
            var end = Math.Min(pageCount - 1, currentPage + 1);
            if (currentPage <= 4)
            {
                start = 2;
                end = 4;
            }
            else if (currentPage >= pageCount - 3)
            {
                start = pageCount - 3;
                end = pageCount - 1;
            }

            var pages = new List<int?> { 1 };
            if (start > 2) pages.Add(null);
            for (var page = start; page <= end; page++) pages.Add(page);
            if (end < pageCount - 1) pages.Add(null);
            pages.Add(pageCount);
            return pages;
        }
    }
}

/// <summary>Filters and rows of the administrator's User Maintenance page.</summary>
public sealed class AdminUserMaintenanceViewModel
{
    public string Query { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 5;
    public int TotalCount { get; init; }
    public int FilteredCount { get; init; }
    public IReadOnlyList<AdminUserRowViewModel> Rows { get; init; } = [];
    public IReadOnlyList<string> AccountTypes { get; init; } = [];
    public IReadOnlyList<string> Departments { get; init; } = [];
    public IReadOnlyList<string> Statuses { get; init; } = ["Active", "Inactive"];
    public string? DataWarning { get; init; }
    public AdminManagedUserFormModel CreateForm { get; init; } = new();
    public AdminManagedUserFormModel? EditForm { get; init; }
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(FilteredCount / (double)PageSize));
}

public sealed class AdminUserRowViewModel
{
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public string AccountType { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public int SubmissionCount { get; init; }
    public bool IsActive { get; init; } = true;
    public string Status => IsActive ? "Active" : "Inactive";
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? LastSignInAt { get; init; }
}

/// <summary>Add or edit form posted by the administrator for one managed account.</summary>
public sealed class AdminManagedUserFormModel : System.ComponentModel.DataAnnotations.IValidatableObject
{
    public Guid? UserId { get; set; }

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.StringLength(60)]
    public string FirstName { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.StringLength(60)]
    public string LastName { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.EmailAddress]
    [System.ComponentModel.DataAnnotations.StringLength(254)]
    public string Email { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.Required]
    public string Department { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.StringLength(120)]
    public string? Position { get; set; }

    [System.ComponentModel.DataAnnotations.Required]
    [System.ComponentModel.DataAnnotations.RegularExpression("^(Employee|Supervisor|Manager)$",
        ErrorMessage = "Choose Employee, Supervisor, or Manager.")]
    public string AccountType { get; set; } = string.Empty;

    [System.ComponentModel.DataAnnotations.RegularExpression("^(Active|Inactive)$",
        ErrorMessage = "Choose Active or Inactive.")]
    public string Status { get; set; } = "Active";

    [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Password)]
    public string? TemporaryPassword { get; set; }

    [System.ComponentModel.DataAnnotations.DataType(System.ComponentModel.DataAnnotations.DataType.Password)]
    public string? ConfirmTemporaryPassword { get; set; }

    public IEnumerable<System.ComponentModel.DataAnnotations.ValidationResult> Validate(
        System.ComponentModel.DataAnnotations.ValidationContext validationContext)
    {
        var creating = UserId is null || UserId == Guid.Empty;
        if (creating)
        {
            if (string.IsNullOrWhiteSpace(Position))
                yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                    "Choose a position for the new account.", [nameof(Position)]);
            if (string.IsNullOrWhiteSpace(TemporaryPassword))
                yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                    "Enter a temporary password for the new account.", [nameof(TemporaryPassword)]);
            if (string.IsNullOrWhiteSpace(ConfirmTemporaryPassword))
                yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                    "Confirm the temporary password.", [nameof(ConfirmTemporaryPassword)]);
        }
        else if (!string.IsNullOrEmpty(TemporaryPassword) && TemporaryPassword.Length < 8)
        {
            yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                "Use at least 8 characters for a new password.", [nameof(TemporaryPassword)]);
        }

        if (!string.IsNullOrEmpty(TemporaryPassword) && TemporaryPassword != ConfirmTemporaryPassword)
            yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                "The password and confirmation password do not match.",
                [nameof(ConfirmTemporaryPassword)]);

        if (!string.IsNullOrEmpty(TemporaryPassword)
            && (!TemporaryPassword.Any(char.IsLetter) || !TemporaryPassword.Any(char.IsDigit)))
        {
            yield return new System.ComponentModel.DataAnnotations.ValidationResult(
                "Use at least one letter and one number in the password.", [nameof(TemporaryPassword)]);
        }
    }
}

/// <summary>One form entry row on the administrator's Reports page.</summary>
public sealed class AdminReportEntryViewModel
{
    public string Type { get; init; } = string.Empty;
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public DateOnly? StudyDate { get; init; }
    public DateTime CreatedAt { get; init; }
    public string Label => Type switch
    {
        "Employee" => "Employee form",
        _ => $"{Type} validation form"
    };
}

/// <summary>Full details of one form entry opened from the Reports page.</summary>
public sealed class AdminReportEntryDetailViewModel
{
    public AdminReportEntryViewModel Entry { get; init; } = new();
    public EmployeeDepartmentFormRecordViewModel? EmployeeRecord { get; init; }
    public EmployeeFormDataViewModel? EmployeeForm { get; init; }
    public ValidationFormViewModel? SupervisorForm { get; init; }
}
