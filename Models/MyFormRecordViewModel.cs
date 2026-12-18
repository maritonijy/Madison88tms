using System.Globalization;
using System.Text.Json.Serialization;

namespace SupervisorValidation.Models;

public sealed class MyFormRecordViewModel
{
    public Guid Id { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public DateOnly? StudyDate { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public string FormDataJson { get; init; } = "{}";
    public bool IsDraft { get; init; }
}

public sealed class FormRecordDetailsViewModel
{
    public Guid Id { get; init; }
    public string Type { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string OwnerName { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public DateOnly? StudyDate { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool IsDraft { get; init; }
    public EmployeeFormDataViewModel? EmployeeForm { get; init; }
    public ValidationFormViewModel? SupervisorForm { get; init; }
}

public sealed class FormExcelExportRequest
{
    public List<List<string?>> Rows { get; init; } = [];
}

public sealed class EmployeeDepartmentFormsViewModel
{
    public string Department { get; init; } = string.Empty;
    public IReadOnlyList<EmployeeDepartmentFormRecordViewModel> Records { get; init; } = [];
    public IReadOnlyList<EmployeeResponseSheetViewModel> EmployeeSheets { get; init; } = [];
}

public sealed class EmployeeResponseSheetViewModel
{
    public Guid UserId { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public string SheetName { get; init; } = string.Empty;
}

public sealed class EmployeeDepartmentFormRecordViewModel
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string EmployeeName { get; init; } = string.Empty;
    public string Department { get; init; } = string.Empty;
    public string Position { get; init; } = string.Empty;
    public DateOnly? StudyDate { get; init; }
    public DateTime CreatedAt { get; init; }
    public string FormDataJson { get; init; } = "{}";
}

public sealed class EmployeeFormDataViewModel
{
    private static string[] _questions =
    [
        "Which activity took the most time today? State the activity and approximate time.",
        "Is there any additional job or task that is not included above? If so, describe it.",
        "What, if anything, caused a delay or waiting time today?",
        "Which activity required rework or correction today? What caused the rework, if known?",
        "Which activities are performed repeatedly or follow the same steps most days?",
        "Which activity required work outside the main system or involved duplicate encoding? Describe briefly.",
        "What change could make the process clearer, faster, or less repetitive?"
    ];

    public static string[] Questions => _questions;

    public static void ApplySettings(AdminSettingsDocument settings)
    {
        var configured = settings.EmployeeQuestions
            .Select(question => question.Trim())
            .Where(question => question.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (configured.Length > 0) _questions = configured;
    }

    [JsonPropertyName("fields")]
    public EmployeeFormFieldsViewModel Fields { get; init; } = new();

    [JsonPropertyName("activities")]
    public List<EmployeeActivityViewModel> Activities { get; init; } = [];

    [JsonPropertyName("answers")]
    public List<string> Answers { get; init; } = [];

    [JsonPropertyName("customFields")]
    public Dictionary<string, string> CustomFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class EmployeeFormFieldsViewModel
{
    [JsonPropertyName("employeeName")]
    public string EmployeeName { get; init; } = string.Empty;

    [JsonPropertyName("employeeFirstName")]
    public string EmployeeFirstName { get; init; } = string.Empty;

    [JsonPropertyName("employeeLastName")]
    public string EmployeeLastName { get; init; } = string.Empty;

    [JsonPropertyName("departmentTeam")]
    public string DepartmentTeam { get; init; } = string.Empty;

    [JsonPropertyName("positionRole")]
    public string PositionRole { get; init; } = string.Empty;

    [JsonPropertyName("immediateSupervisor")]
    public string ImmediateSupervisor { get; init; } = string.Empty;

    [JsonPropertyName("studyDate")]
    public string StudyDate { get; init; } = string.Empty;

    [JsonPropertyName("totalWorkingHours")]
    public string TotalWorkingHours { get; init; } = string.Empty;
}

public sealed class EmployeeActivityViewModel
{
    [JsonPropertyName("task")]
    public string Task { get; init; } = string.Empty;

    [JsonPropertyName("otherTask")]
    public string OtherTask { get; init; } = string.Empty;

    [JsonPropertyName("startTime")]
    public string StartTime { get; init; } = string.Empty;

    [JsonPropertyName("endTime")]
    public string EndTime { get; init; } = string.Empty;

    [JsonPropertyName("frequency")]
    public string Frequency { get; init; } = string.Empty;

    [JsonPropertyName("volume")]
    public string Volume { get; init; } = string.Empty;

    [JsonPropertyName("durationHours")]
    public string DurationHours { get; init; } = string.Empty;

    [JsonPropertyName("waitingHours")]
    public string WaitingHours { get; init; } = string.Empty;

    [JsonPropertyName("delayCause")]
    public string DelayCause { get; init; } = string.Empty;

    [JsonPropertyName("otherDelayCause")]
    public string OtherDelayCause { get; init; } = string.Empty;

    [JsonPropertyName("activeHours")]
    public string ActiveHours { get; init; } = string.Empty;

    [JsonPropertyName("averageActiveHours")]
    public string AverageActiveHours { get; init; } = string.Empty;

    [JsonPropertyName("systemUsed")]
    public string SystemUsed { get; init; } = string.Empty;

    [JsonPropertyName("workMode")]
    public string WorkMode { get; init; } = string.Empty;

    [JsonPropertyName("customFields")]
    public Dictionary<string, string> CustomFields { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public decimal VolumeValue => ParseNumber(Volume);
    public decimal DurationMinutes => ParseNumber(DurationHours) * 60;
    public decimal WaitingMinutes => ParseNumber(WaitingHours) * 60;
    public decimal ActiveMinutes => ParseNumber(ActiveHours) * 60;
    public decimal AverageActiveMinutes => ParseNumber(AverageActiveHours) * 60;

    private static decimal ParseNumber(string value) =>
        decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var result) ? result : 0;
}
