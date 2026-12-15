using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace SupervisorValidation.Models;

public sealed class ValidationFormViewModel : IValidatableObject
{
    [JsonIgnore]
    public Guid? SubmissionId { get; set; }

    [JsonPropertyName("employee_submission_id")]
    public Guid? EmployeeSubmissionId { get; set; }

    [JsonPropertyName("custom_fields")]
    public Dictionary<string, string> CustomFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string[]> _departmentRoles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Accounting"] =
            [
                "Accounting Associate",
                "Senior Accounting Supervisor",
                "Lead Sr. Accounting Supervisor"
            ],
            ["Costing"] =
            [
                "Costing Supervisor",
                "Supply Chain Assistant",
                "Asia Merchandising Manager"
            ],
            ["Human Resources & Administration"] =
            [
                "HR Business Partner and Manager",
                "HR and Admin Specialist",
                "HR and Admin Coordinator",
                "HR & Admin Associate"
            ],
            ["Information Technology"] =
            [
                "System Administrator",
                "Associate Software Engineer",
                "IT Systems Manager"
            ],
            ["Logistics"] =
            [
                "Global Logistics Specialist",
                "Logistics Coordinator",
                "Supply Chain Coordinator",
                "Logistics Supervisor",
                "Associate Logistics Manager"
            ],
            ["Planning"] =
            [
                "Planning Manager",
                "Associate Operations Manager & Lead Process Improvement",
                "Production Planning Supervisor",
                "Supply Chain Coordinator",
                "Production Planner I",
                "Supply Chain Assistant",
                "Planning Associate"
            ],
            ["Purchasing"] =
            [
                "Supply Chain Coordinator",
                "Global Purchasing Specialist",
                "Purchasing Assistant",
                "Supply Chain Assistant",
                "Supply Chain / HR & Admin Assistant",
                "Purchasing Coordinator",
                "Associate Purchasing Manager"
            ]
        };

    public static IReadOnlyDictionary<string, string[]> DepartmentRoles => _departmentRoles;

    private static string[] _questions =
    [
        "Does the activity log reasonably reflect the work performed for the role? If not, identify the specific difference and the reason.",
        "Are there recurring tasks or activities not captured in the employee log? If yes, list them.",
        "Which tasks commonly experience backlog, overtime, waiting, or rework? State the task and the observable reason, if known.",
        "Is current capacity generally sufficient for the observed workload? Explain using volume, time, backlog, seasonality, or other observable factors.",
        "Which process characteristics may support simplification, standardization, system improvement, or automation? (Do not assume automation is appropriate.)",
        "What constraints should be considered before changing the process? (e.g., approvals, controls, compliance, customer requirements, data quality, system limitations.)"
    ];

    private static string[] _frequencies =
    [
        "Daily",
        "Weekly",
        "Monthly",
        "Quarterly",
        "Per season (FS)",
        "Per season (SS)",
        "Semi-annual",
        "Annually"
    ];
    private static AdminChoiceOption[] _waitingCauseOptions =
    [
        new("A", "Approval"),
        new("B", "Missing / Awaiting Information"),
        new("C", "System Issue or Response"),
        new("D", "External Party (Customer / Vendor)"),
        new("E", "Other (Specify)"),
        new("N", "None")
    ];
    private static string[] _workModes = ["Manual", "System-assisted", "Both"];
    private static string[] _basisOptions = ["System Report", "Observed", "Estimate"];

    public static string[] Questions => _questions;
    public static string[] Frequencies => _frequencies;
    public static string[] WaitingCauses => _waitingCauseOptions.Select(option => option.Value).ToArray();
    public static IReadOnlyList<AdminChoiceOption> WaitingCauseOptions => _waitingCauseOptions;
    public static string[] WorkModes => _workModes;
    public static string[] BasisOptions => _basisOptions;

    public static void ApplySettings(AdminSettingsDocument settings)
    {
        _departmentRoles.Clear();
        foreach (var entry in settings.DepartmentPositions)
        {
            var department = entry.Key.Trim();
            var positions = entry.Value
                .Select(position => position.Trim())
                .Where(position => position.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (department.Length > 0 && positions.Length > 0)
                _departmentRoles[department] = positions;
        }

        _frequencies = NormalizeOptions(settings.Frequencies, _frequencies);
        _waitingCauseOptions = NormalizeChoiceOptions(settings.WaitingCauses, _waitingCauseOptions);
        _workModes = NormalizeOptions(settings.WorkModes, _workModes);
        _basisOptions = NormalizeOptions(settings.BasisOptions, _basisOptions);
        _questions = NormalizeOptions(settings.ValidationQuestions, _questions);
    }

    private static string[] NormalizeOptions(IEnumerable<string> values, string[] fallback) =>
        values.Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() is { Length: > 0 } normalized
                ? normalized
                : fallback;

    private static AdminChoiceOption[] NormalizeChoiceOptions(
        IEnumerable<AdminChoiceOption> values,
        IEnumerable<AdminChoiceOption> fallback) =>
        values
            .Where(option => !string.IsNullOrWhiteSpace(option.Value) && !string.IsNullOrWhiteSpace(option.Label))
            .Select(option => new AdminChoiceOption(option.Value.Trim(), option.Label.Trim()))
            .GroupBy(option => option.Value, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray() is { Length: > 0 } normalized
                ? normalized
                : fallback.Select(option => new AdminChoiceOption(option.Value, option.Label)).ToArray();

    [StringLength(120)]
    public string SupervisorName { get; set; } = string.Empty;

    [Required]
    [StringLength(60)]
    [RegularExpression(@"^[A-Z][A-Za-z]*(?:[ .'-][A-Z][A-Za-z]*)*$",
        ErrorMessage = "Use Title Case and letters only.")]
    public string SupervisorFirstName { get; set; } = string.Empty;

    [Required]
    [StringLength(60)]
    [RegularExpression(@"^[A-Z][A-Za-z]*(?:[ .'-][A-Z][A-Za-z]*)*$",
        ErrorMessage = "Use Title Case and letters only.")]
    public string SupervisorLastName { get; set; } = string.Empty;

    public void EnsureNamePartsFromLegacy()
    {
        if ((!string.IsNullOrWhiteSpace(SupervisorFirstName) || !string.IsNullOrWhiteSpace(SupervisorLastName))
            || string.IsNullOrWhiteSpace(SupervisorName))
            return;

        var name = SupervisorName.Trim();
        var commaIndex = name.IndexOf(',');
        if (commaIndex >= 0)
        {
            SupervisorLastName = name[..commaIndex].Trim();
            SupervisorFirstName = name[(commaIndex + 1)..].Trim();
            return;
        }

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        SupervisorLastName = parts.Length > 1 ? parts[^1] : string.Empty;
        SupervisorFirstName = parts.Length > 1 ? string.Join(' ', parts[..^1]) : name;
    }

    public void CombineNameParts() => SupervisorName = string.Join(' ',
        new[] { SupervisorFirstName.Trim(), SupervisorLastName.Trim() }
            .Where(value => value.Length > 0));

    [Required(ErrorMessage = "Select a department or team.")]
    public string Department { get; set; } = string.Empty;

    [Required(ErrorMessage = "Select a position or role.")]
    public string Position { get; set; } = string.Empty;

    [Required]
    [Range(typeof(decimal), "0.5", "1000000",
    ErrorMessage = "Headcount must be at least 0.5 FTE.",
    ParseLimitsInInvariantCulture = true)]
    public decimal Headcount { get; set; }

    [Required]
    [Range(1, int.MaxValue, ErrorMessage = "Enter at least one employee.")]
    public int EmployeeCount { get; set; }

    [Required]
    [DataType(DataType.Date)]
    public DateTime? StudyDate { get; set; }

    [MinLength(1, ErrorMessage = "At least one task row is required.")]
    public List<ValidationTaskRow> Rows { get; set; } = [new()];

    [MinLength(6)]
    public List<ValidationAnswer> Answers { get; set; } =
        Enumerable.Range(0, Questions.Length).Select(_ => new ValidationAnswer()).ToList();

    public void NormalizeTimeValues()
    {
        foreach (var row in Rows)
            row.NormalizeTimeValues();
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!DepartmentRoles.ContainsKey(Department))
        {
            yield return new ValidationResult("Select a valid department or team.", [nameof(Department)]);
        }
        else if (!DepartmentRoles[Department].Contains(Position, StringComparer.Ordinal))
        {
            yield return new ValidationResult("Select a valid position or role for the department.", [nameof(Position)]);
        }

        if (Headcount > 0 && Headcount % 0.5m != 0)
        {
            yield return new ValidationResult("Headcount must use 0.5 FTE increments.", [nameof(Headcount)]);
        }

        if (Rows.Count == 0)
        {
            yield return new ValidationResult("At least one task row is required.", [nameof(Rows)]);
        }

        if (Answers.Count != Questions.Length)
        {
            yield return new ValidationResult("Complete all validation questions.", [nameof(Answers)]);
        }

        for (var index = 0; index < Rows.Count; index++)
        {
            var row = Rows[index];
            var prefix = $"{nameof(Rows)}[{index}].";

            if (!Frequencies.Contains(row.Frequency, StringComparer.OrdinalIgnoreCase))
            {
                yield return new ValidationResult("Select a valid task frequency.", [prefix + nameof(row.Frequency)]);
            }

            if (!WaitingCauses.Contains(row.WaitingCause, StringComparer.OrdinalIgnoreCase))
            {
                yield return new ValidationResult("Select a valid waiting cause.", [prefix + nameof(row.WaitingCause)]);
            }

            if (row.WaitingCause == "Other (Specify)" && string.IsNullOrWhiteSpace(row.OtherCause))
            {
                yield return new ValidationResult("Specify the other waiting cause.", [prefix + nameof(row.OtherCause)]);
            }

            if (!new[] { "Yes", "No" }.Contains(row.LogMatch, StringComparer.OrdinalIgnoreCase))
            {
                yield return new ValidationResult("Select Yes or No.", [prefix + nameof(row.LogMatch)]);
            }

            if (!WorkModes.Contains(row.WorkMode, StringComparer.OrdinalIgnoreCase))
            {
                yield return new ValidationResult("Select a valid work mode.", [prefix + nameof(row.WorkMode)]);
            }

            if (string.Equals(row.Task, "Other task", StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(row.OtherTask))
            {
                yield return new ValidationResult("Describe the other task.", [prefix + nameof(row.OtherTask)]);
            }

            if (!BasisOptions.Contains(row.Basis, StringComparer.OrdinalIgnoreCase))
            {
                yield return new ValidationResult("Select a valid basis.", [prefix + nameof(row.Basis)]);
            }

            if (row.StartTime.HasValue && row.EndTime.HasValue && row.EndTime <= row.StartTime)
            {
                yield return new ValidationResult("End time must be later than start time.", [prefix + nameof(row.EndTime)]);
            }
        }
    }
}

public sealed class ValidationTaskRow
{
    [Required]
    [StringLength(1000)]
    public string Task { get; set; } = string.Empty;

    [StringLength(1000)]
    public string? OtherTask { get; set; }

    [Required]
    [Range(typeof(decimal), "1", "100")]
    public decimal TaskPercentage { get; set; }

    [Required]
    public string Frequency { get; set; } = string.Empty;

    [Required]
    [Range(1, int.MaxValue)]
    public int VolumePerDay { get; set; }

    [Required]
    [Range(typeof(decimal), "0.01", "100000", ErrorMessage = "Enter a positive time value.", ParseLimitsInInvariantCulture = true)]
    public decimal AverageMinutes { get; set; }

    public decimal AverageHours { get; set; }

    [JsonIgnore]
    public decimal AverageDecimalHours => AverageHours > 0
        ? AverageHours
        : AverageMinutes / 60m;

    public void NormalizeTimeValues()
    {
        if (AverageHours <= 0 && AverageMinutes > 0)
            AverageHours = AverageMinutes / 60m;
        else if (AverageMinutes <= 0 && AverageHours > 0)
            AverageMinutes = AverageHours * 60m;

        AverageHours = Math.Round(Math.Max(0, AverageHours), 2, MidpointRounding.AwayFromZero);
        AverageMinutes = Math.Round(Math.Max(0, AverageMinutes), 2, MidpointRounding.AwayFromZero);
    }

    [Required]
    public TimeOnly? StartTime { get; set; }

    [Required]
    public TimeOnly? EndTime { get; set; }

    [Required]
    [Range(typeof(decimal), "1", "100")]
    public decimal TeamPercentage { get; set; }

    [Required]
    public string LogMatch { get; set; } = string.Empty;

    [Required]
    [StringLength(1000)]
    public string Difference { get; set; } = string.Empty;

    [Required]
    public string WaitingCause { get; set; } = string.Empty;

    [StringLength(300)]
    public string? OtherCause { get; set; }

    [Required]
    [Range(typeof(decimal), "1", "100")]
    public decimal ReworkPercentage { get; set; }

    [Required]
    public string WorkMode { get; set; } = string.Empty;

    [Required]
    public string Basis { get; set; } = string.Empty;

    [JsonPropertyName("custom_fields")]
    public Dictionary<string, string> CustomFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ValidationAnswer
{
    [Required(ErrorMessage = "Enter a response. Use N/A if the question does not apply.")]
    [StringLength(3000)]
    public string Response { get; set; } = string.Empty;
}
