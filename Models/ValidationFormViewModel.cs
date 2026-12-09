using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace SupervisorValidation.Models;

public sealed class ValidationFormViewModel : IValidatableObject
{
    [JsonIgnore]
    public Guid? SubmissionId { get; set; }

    public static readonly IReadOnlyDictionary<string, string[]> DepartmentRoles =
        new Dictionary<string, string[]>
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
            ["Logistic"] =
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

    public static readonly string[] Questions =
    [
        "Does the activity log reasonably reflect the work performed for the role? If not, identify the specific difference and the reason.",
        "Are there recurring tasks or activities not captured in the employee log? If yes, list them.",
        "Which tasks commonly experience backlog, overtime, waiting, or rework? State the task and the observable reason, if known.",
        "Is current capacity generally sufficient for the observed workload? Explain using volume, time, backlog, seasonality, or other observable factors.",
        "Which process characteristics may support simplification, standardization, system improvement, or automation? (Do not assume automation is appropriate.)",
        "What constraints should be considered before changing the process? (e.g., approvals, controls, compliance, customer requirements, data quality, system limitations.)"
    ];

    private static readonly string[] Frequencies = [
        "Daily",
        "Weekly",
        "Monthly",
        "Quarterly",
        "Per Season(FS)",
        "Per Season(SS)",
        "Semi-Annual",
        "Annually"
    ];
    private static readonly string[] WaitingCauses =
    [
        "Approval",
        "Missing / Awaiting Information",
        "System Issue or Response",
        "External Party (Customer / Vendor)",
        "Other (Specify)",
        "None"
    ];
    private static readonly string[] WorkModes = ["Manual", "System-assisted", "Both"];
    private static readonly string[] BasisOptions = ["System Report", "Observed", "Estimate"];

    [Required]
    [StringLength(120)]
    [RegularExpression(@"^[A-Z][A-Za-z]*(?:[ .'-][A-Z][A-Za-z]*)*$",
        ErrorMessage = "Use Title Case and letters only.")]
    public string SupervisorName { get; set; } = string.Empty;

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

            if (row.Task == "Other task" && string.IsNullOrWhiteSpace(row.OtherTask))
            {
                yield return new ValidationResult("Specify the other task.", [prefix + nameof(row.OtherTask)]);
            }

            if (!Frequencies.Contains(row.Frequency))
            {
                yield return new ValidationResult("Select a valid task frequency.", [prefix + nameof(row.Frequency)]);
            }

            if (!WaitingCauses.Contains(row.WaitingCause))
            {
                yield return new ValidationResult("Select a valid waiting cause.", [prefix + nameof(row.WaitingCause)]);
            }

            if (row.WaitingCause == "Other (Specify)" && string.IsNullOrWhiteSpace(row.OtherCause))
            {
                yield return new ValidationResult("Specify the other waiting cause.", [prefix + nameof(row.OtherCause)]);
            }

            if (!new[] { "Yes", "No" }.Contains(row.LogMatch))
            {
                yield return new ValidationResult("Select Yes or No.", [prefix + nameof(row.LogMatch)]);
            }

            if (!WorkModes.Contains(row.WorkMode))
            {
                yield return new ValidationResult("Select a valid work mode.", [prefix + nameof(row.WorkMode)]);
            }

            if (!BasisOptions.Contains(row.Basis))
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
    public string OtherTask { get; set; } = string.Empty;

    [Required]
    [Range(typeof(decimal), "1", "100")]
    public decimal TaskPercentage { get; set; }

    [Required]
    public string Frequency { get; set; } = string.Empty;

    [Required]
    [Range(1, int.MaxValue)]
    public int VolumePerDay { get; set; }

    [Required]
    [Range(1, int.MaxValue)]
    public int AverageMinutes { get; set; }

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
}

public sealed class ValidationAnswer
{
    [Required(ErrorMessage = "Enter a response. Use N/A if the question does not apply.")]
    [StringLength(3000)]
    public string Response { get; set; } = string.Empty;
}
