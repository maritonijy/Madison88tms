namespace SupervisorValidation.Models;

/// <summary>Counts and entry list shown on the administrator Reports page.</summary>
public sealed class AdminReportsViewModel
{
    public int EmployeeFormCount { get; init; }
    public int SupervisorFormCount { get; init; }
    public int ManagerFormCount { get; init; }
    public int EmployeeCount { get; init; }
    public int DepartmentCount { get; init; }
    public string? DataWarning { get; init; }

    public int FormCount => EmployeeFormCount + SupervisorFormCount + ManagerFormCount;

    public IReadOnlyList<AdminReportEntryViewModel> Entries { get; init; } = [];
    public string Query { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string StudyMonth { get; init; } = string.Empty;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public int Total { get; init; }
    public IReadOnlyList<string> Types { get; init; } = ["Employee", "Supervisor", "Manager"];
    public IReadOnlyList<string> Departments { get; init; } = [];
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));
}

/// <summary>A prepared report table rendered by the printable PDF view.</summary>
public sealed class AdminReportPrintViewModel
{
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<string> Columns { get; init; } = [];
    public IReadOnlyList<IReadOnlyList<string?>> Rows { get; init; } = [];
    public DateTimeOffset GeneratedAt { get; init; } = DateTimeOffset.UtcNow;
}
