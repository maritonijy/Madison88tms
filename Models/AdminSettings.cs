using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SupervisorValidation.Models;

public sealed class AdminSettingsDocument
{
    public string CompanyName { get; set; } = "Madison88";
    public List<string> AcceptedEmailDomains { get; set; } = [];
    public string TimeZone { get; set; } = "Asia/Manila";
    public string DateTimeFormat { get; set; } = "MMM d, yyyy, hh:mm tt";
    public int DefaultPageSize { get; set; } = 5;
    public bool RevokeInactiveAccess { get; set; } = true;
    public bool RequireTemporaryPasswordChange { get; set; } = true;
    public int SessionTimeoutMinutes { get; set; } = 60;
    public Dictionary<string, List<string>> DepartmentPositions { get; set; } = [];
    public List<string> Frequencies { get; set; } = [];
    public List<AdminChoiceOption> WaitingCauses { get; set; } = [];
    public List<string> WorkModes { get; set; } = [];
    public List<string> BasisOptions { get; set; } = [];
    public List<string> EmployeeQuestions { get; set; } = [];
    public List<string> ValidationQuestions { get; set; } = [];
    public List<AdminCustomFieldDefinition> EmployeeCustomFields { get; set; } = [];
    public List<AdminCustomFieldDefinition> ValidationCustomFields { get; set; } = [];

    public static AdminSettingsDocument CreateDefault() => new()
    {
        DepartmentPositions = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Accounting"] = ["Accounting Associate", "Senior Accounting Supervisor", "Lead Sr. Accounting Supervisor"],
            ["Costing"] = ["Costing Supervisor", "Supply Chain Assistant", "Asia Merchandising Manager"],
            ["Human Resources & Administration"] = ["HR Business Partner and Manager", "HR and Admin Specialist", "HR and Admin Coordinator", "HR & Admin Associate"],
            ["Information Technology"] = ["System Administrator", "Associate Software Engineer", "IT Systems Manager"],
            ["Logistics"] = ["Global Logistics Specialist", "Logistics Coordinator", "Supply Chain Coordinator", "Logistics Supervisor", "Associate Logistics Manager"],
            ["Planning"] = ["Planning Manager", "Associate Operations Manager & Lead Process Improvement", "Production Planning Supervisor", "Supply Chain Coordinator", "Production Planner I", "Supply Chain Assistant", "Planning Associate"],
            ["Purchasing"] = ["Supply Chain Coordinator", "Global Purchasing Specialist", "Purchasing Assistant", "Supply Chain Assistant", "Supply Chain / HR & Admin Assistant", "Purchasing Coordinator", "Associate Purchasing Manager"]
        },
        AcceptedEmailDomains = ["@madison88.com", ".madison88@outlook.com"],
        Frequencies = ["Daily", "Weekly", "Monthly", "Quarterly", "Per season (FS)", "Per season (SS)", "Semi-annual", "Annually"],
        WaitingCauses = [
            new("A", "Approval"),
            new("B", "Missing / Awaiting Information"),
            new("C", "System Issue or Response"),
            new("D", "External Party (Customer / Vendor)"),
            new("E", "Other (Specify)"),
            new("N", "None")
        ],
        WorkModes = ["Manual", "System-assisted", "Both"],
        BasisOptions = ["System Report", "Observed", "Estimate"],
        EmployeeQuestions = EmployeeFormDataViewModel.Questions.ToList(),
        ValidationQuestions = ValidationFormViewModel.Questions.ToList()
    };
}

public sealed class AdminChoiceOption(string value, string label)
{
    public string Value { get; set; } = value;
    public string Label { get; set; } = label;
}

public sealed class AdminCustomFieldDefinition
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Section { get; set; } = "A";
    public string FieldType { get; set; } = "text";
    public bool Required { get; set; }
    public List<string> Options { get; set; } = [];
    [JsonIgnore]
    public string OptionsText { get; set; } = string.Empty;
}

public sealed class AdminCustomFieldRowViewModel
{
    public AdminCustomFieldDefinition Field { get; init; } = new();
    public string Prefix { get; init; } = string.Empty;
    public int Index { get; init; }
}

public sealed class AdminSettingsViewModel
{
    public string CompanyName { get; init; } = string.Empty;
    public string AcceptedEmailDomainsText { get; init; } = string.Empty;
    public string TimeZone { get; init; } = string.Empty;
    public string DateTimeFormat { get; init; } = string.Empty;
    public int DefaultPageSize { get; init; } = 5;
    public bool RevokeInactiveAccess { get; init; }
    public bool RequireTemporaryPasswordChange { get; init; }
    public int SessionTimeoutMinutes { get; init; } = 60;
    public string DepartmentPositionsText { get; init; } = string.Empty;
    public string FrequenciesText { get; init; } = string.Empty;
    public string WaitingCausesText { get; init; } = string.Empty;
    public string WorkModesText { get; init; } = string.Empty;
    public string BasisOptionsText { get; init; } = string.Empty;
    public string EmployeeQuestionsText { get; init; } = string.Empty;
    public string ValidationQuestionsText { get; init; } = string.Empty;
    public List<AdminCustomFieldDefinition> EmployeeCustomFields { get; init; } = [];
    public List<AdminCustomFieldDefinition> ValidationCustomFields { get; init; } = [];
    public bool IsStored { get; init; }
    public string? StorageWarning { get; init; }

    public static AdminSettingsViewModel From(AdminSettingsDocument settings, bool isStored, string? warning) => new()
    {
        CompanyName = settings.CompanyName,
        AcceptedEmailDomainsText = string.Join(Environment.NewLine, settings.AcceptedEmailDomains),
        TimeZone = settings.TimeZone,
        DateTimeFormat = settings.DateTimeFormat,
        DefaultPageSize = settings.DefaultPageSize,
        RevokeInactiveAccess = settings.RevokeInactiveAccess,
        RequireTemporaryPasswordChange = settings.RequireTemporaryPasswordChange,
        SessionTimeoutMinutes = settings.SessionTimeoutMinutes,
        DepartmentPositionsText = string.Join(Environment.NewLine,
            settings.DepartmentPositions.Select(entry => $"{entry.Key} | {string.Join(" | ", entry.Value)}")),
        FrequenciesText = string.Join(Environment.NewLine, settings.Frequencies),
        WaitingCausesText = string.Join(Environment.NewLine,
            settings.WaitingCauses.Select(option => $"{option.Value} | {option.Label}")),
        WorkModesText = string.Join(Environment.NewLine, settings.WorkModes),
        BasisOptionsText = string.Join(Environment.NewLine, settings.BasisOptions),
        EmployeeQuestionsText = string.Join(Environment.NewLine, settings.EmployeeQuestions),
        ValidationQuestionsText = string.Join(Environment.NewLine, settings.ValidationQuestions),
        EmployeeCustomFields = settings.EmployeeCustomFields,
        ValidationCustomFields = settings.ValidationCustomFields,
        IsStored = isStored,
        StorageWarning = warning
    };
}

public sealed class AdminSettingsPostModel
{
    [Required, StringLength(120)]
    public string CompanyName { get; set; } = string.Empty;

    [Required]
    public string AcceptedEmailDomainsText { get; set; } = string.Empty;

    [Required, StringLength(80)]
    public string TimeZone { get; set; } = "Asia/Manila";

    [Required, StringLength(80)]
    public string DateTimeFormat { get; set; } = "MMM d, yyyy, hh:mm tt";

    [Range(1, 100)]
    public int DefaultPageSize { get; set; } = 5;

    public bool RevokeInactiveAccess { get; set; } = true;
    public bool RequireTemporaryPasswordChange { get; set; } = true;

    [Range(5, 1440)]
    public int SessionTimeoutMinutes { get; set; } = 60;

    [Required]
    public string DepartmentPositionsText { get; set; } = string.Empty;

    [Required]
    public string FrequenciesText { get; set; } = string.Empty;

    [Required]
    public string WaitingCausesText { get; set; } = string.Empty;

    [Required]
    public string WorkModesText { get; set; } = string.Empty;

    [Required]
    public string BasisOptionsText { get; set; } = string.Empty;
    public string EmployeeQuestionsText { get; set; } = string.Empty;
    public string ValidationQuestionsText { get; set; } = string.Empty;

    public AdminSettingsDocument ToDocument()
    {
        var settings = new AdminSettingsDocument
        {
            CompanyName = CompanyName.Trim(),
            AcceptedEmailDomains = ParseLines(AcceptedEmailDomainsText),
            TimeZone = TimeZone.Trim(),
            DateTimeFormat = DateTimeFormat.Trim(),
            DefaultPageSize = Math.Clamp(DefaultPageSize, 1, 100),
            RevokeInactiveAccess = RevokeInactiveAccess,
            RequireTemporaryPasswordChange = RequireTemporaryPasswordChange,
            SessionTimeoutMinutes = Math.Clamp(SessionTimeoutMinutes, 5, 1440),
            DepartmentPositions = ParseDepartmentPositions(DepartmentPositionsText),
            Frequencies = ParseLines(FrequenciesText),
            WaitingCauses = ParseChoiceOptions(WaitingCausesText),
            WorkModes = ParseLines(WorkModesText),
            BasisOptions = ParseLines(BasisOptionsText),
            EmployeeQuestions = ParseLines(EmployeeQuestionsText),
            ValidationQuestions = ParseLines(ValidationQuestionsText)
        };

        return settings;
    }

    internal static List<string> ParseLines(string value) => value
        .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
        .Select(item => item.Trim())
        .Where(item => item.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    internal static Dictionary<string, List<string>> ParseDepartmentPositions(string value)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in value.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var department = parts[0].Trim();
            var positions = parts.Skip(1).Where(position => position.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (department.Length > 0 && positions.Count > 0) result[department] = positions;
        }
        return result;
    }

    internal static List<AdminChoiceOption> ParseChoiceOptions(string value) => value
        .Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split('|', 2, StringSplitOptions.TrimEntries))
        .Where(parts => parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0)
        .GroupBy(parts => parts[0], StringComparer.OrdinalIgnoreCase)
        .Select(group => new AdminChoiceOption(group.Key, group.First()[1]))
        .ToList();
}

public sealed class AdminSettingsSectionPostModel
{
    [Required]
    public string Section { get; set; } = string.Empty;

    public string CompanyName { get; set; } = string.Empty;
    public string AcceptedEmailDomainsText { get; set; } = string.Empty;
    public string TimeZone { get; set; } = string.Empty;
    public string DateTimeFormat { get; set; } = string.Empty;
    public int DefaultPageSize { get; set; }
    public int SessionTimeoutMinutes { get; set; }
    public bool RevokeInactiveAccess { get; set; }
    public bool RequireTemporaryPasswordChange { get; set; }
    public string DepartmentPositionsText { get; set; } = string.Empty;
    public string FrequenciesText { get; set; } = string.Empty;
    public string WaitingCausesText { get; set; } = string.Empty;
    public string WorkModesText { get; set; } = string.Empty;
    public string BasisOptionsText { get; set; } = string.Empty;

    public void ApplyTo(AdminSettingsDocument settings)
    {
        switch (Section.Trim().ToLowerInvariant())
        {
            case "general":
                settings.CompanyName = CompanyName.Trim();
                settings.AcceptedEmailDomains = AdminSettingsPostModel.ParseLines(AcceptedEmailDomainsText);
                settings.TimeZone = TimeZone.Trim();
                settings.DateTimeFormat = DateTimeFormat.Trim();
                settings.DefaultPageSize = Math.Clamp(DefaultPageSize, 1, 100);
                settings.SessionTimeoutMinutes = Math.Clamp(SessionTimeoutMinutes, 5, 1440);
                break;
            case "access":
                settings.RevokeInactiveAccess = RevokeInactiveAccess;
                settings.RequireTemporaryPasswordChange = RequireTemporaryPasswordChange;
                break;
            case "departments":
                settings.DepartmentPositions = AdminSettingsPostModel.ParseDepartmentPositions(DepartmentPositionsText);
                break;
            case "frequencies":
                settings.Frequencies = AdminSettingsPostModel.ParseLines(FrequenciesText);
                break;
            case "form-choices":
                settings.WaitingCauses = AdminSettingsPostModel.ParseChoiceOptions(WaitingCausesText);
                settings.BasisOptions = AdminSettingsPostModel.ParseLines(BasisOptionsText);
                break;
            case "work-modes":
                settings.WorkModes = AdminSettingsPostModel.ParseLines(WorkModesText);
                break;
            default:
                throw new ArgumentException("The selected settings section is not supported.", nameof(Section));
        }
    }
}

public sealed class AdminFormConfigurationViewModel
{
    public string DepartmentPositionsText { get; init; } = string.Empty;
    public string EmployeeQuestionsText { get; init; } = string.Empty;
    public string ValidationQuestionsText { get; init; } = string.Empty;
    public string FrequenciesText { get; init; } = string.Empty;
    public string WaitingCausesText { get; init; } = string.Empty;
    public string WorkModesText { get; init; } = string.Empty;
    public string BasisOptionsText { get; init; } = string.Empty;
    public List<AdminCustomFieldDefinition> EmployeeCustomFields { get; init; } = [];
    public List<AdminCustomFieldDefinition> ValidationCustomFields { get; init; } = [];
    public string? Notice { get; init; }
    public string? Error { get; init; }

    public static AdminFormConfigurationViewModel From(
        AdminSettingsDocument settings,
        string? notice = null,
        string? error = null) => new()
    {
        DepartmentPositionsText = string.Join(Environment.NewLine,
            settings.DepartmentPositions.Select(entry => $"{entry.Key} | {string.Join(" | ", entry.Value)}")),
        EmployeeQuestionsText = string.Join(Environment.NewLine, settings.EmployeeQuestions),
        ValidationQuestionsText = string.Join(Environment.NewLine, settings.ValidationQuestions),
        FrequenciesText = string.Join(Environment.NewLine, settings.Frequencies),
        WaitingCausesText = string.Join(Environment.NewLine,
            settings.WaitingCauses.Select(option => $"{option.Value} | {option.Label}")),
        WorkModesText = string.Join(Environment.NewLine, settings.WorkModes),
        BasisOptionsText = string.Join(Environment.NewLine, settings.BasisOptions),
        EmployeeCustomFields = settings.EmployeeCustomFields,
        ValidationCustomFields = settings.ValidationCustomFields,
        Notice = notice,
        Error = error
    };
}

public sealed class AdminFormConfigurationPostModel
{
    [Required] public string DepartmentPositionsText { get; set; } = string.Empty;
    [Required] public string EmployeeQuestionsText { get; set; } = string.Empty;
    [Required] public string ValidationQuestionsText { get; set; } = string.Empty;
    [Required] public string FrequenciesText { get; set; } = string.Empty;
    [Required] public string WaitingCausesText { get; set; } = string.Empty;
    [Required] public string WorkModesText { get; set; } = string.Empty;
    [Required] public string BasisOptionsText { get; set; } = string.Empty;

    public void ApplyTo(AdminSettingsDocument settings)
    {
        settings.DepartmentPositions = AdminSettingsPostModel.ParseDepartmentPositions(DepartmentPositionsText);
        settings.EmployeeQuestions = AdminSettingsPostModel.ParseLines(EmployeeQuestionsText);
        settings.ValidationQuestions = AdminSettingsPostModel.ParseLines(ValidationQuestionsText);
        settings.Frequencies = AdminSettingsPostModel.ParseLines(FrequenciesText);
        settings.WaitingCauses = AdminSettingsPostModel.ParseChoiceOptions(WaitingCausesText);
        settings.WorkModes = AdminSettingsPostModel.ParseLines(WorkModesText);
        settings.BasisOptions = AdminSettingsPostModel.ParseLines(BasisOptionsText);
    }
}
