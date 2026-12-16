using System.Text.Json;
using System.Text.Json.Serialization;

namespace SupervisorValidation.Models;

public sealed class EmployeeSubmission
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();

    [JsonPropertyName("user_id")]
    public Guid UserId { get; set; }

    [JsonPropertyName("employee_name")]
    public string EmployeeName { get; set; } = string.Empty;

    [JsonPropertyName("department")]
    public string Department { get; set; } = string.Empty;

    [JsonPropertyName("position")]
    public string Position { get; set; } = string.Empty;

    [JsonPropertyName("study_date")]
    public DateOnly? StudyDate { get; set; }

    [JsonPropertyName("form_data")]
    public JsonElement FormData { get; set; }

    [JsonPropertyName("created_at")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [JsonPropertyName("updated_at")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class EmployeeDraftRecord
{
    private DateTime? _createdAt;

    [JsonPropertyName("user_id")]
    public Guid UserId { get; set; }

    [JsonPropertyName("form_data")]
    public JsonElement FormData { get; set; }

    [JsonPropertyName("created_at")]
    public DateTime CreatedAt
    {
        get => _createdAt ?? UpdatedAt;
        set => _createdAt = value;
    }

    [JsonPropertyName("updated_at")]
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
