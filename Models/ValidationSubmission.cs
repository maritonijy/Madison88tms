using System.Text.Json;
using System.Text.Json.Serialization;

namespace SupervisorValidation.Models;

public sealed class ValidationSubmission
{
    [JsonPropertyName("id")]
    public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("user_id")]
    public Guid UserId { get; set; }
    [JsonPropertyName("employee_submission_id")]
    public Guid? EmployeeSubmissionId { get; set; }
    [JsonPropertyName("supervisor_name")]
    public string SupervisorName { get; set; } = string.Empty;
    [JsonPropertyName("department")]
    public string Department { get; set; } = string.Empty;
    [JsonPropertyName("position")]
    public string Position { get; set; } = string.Empty;
    [JsonPropertyName("headcount")]
    public decimal Headcount { get; set; }
    [JsonPropertyName("employee_count")]
    public int EmployeeCount { get; set; }
    [JsonPropertyName("study_date")]
    public DateOnly? StudyDate { get; set; }
    [JsonPropertyName("form_data")]
    public JsonElement FormData { get; set; }
    [JsonPropertyName("created_at")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [JsonPropertyName("updated_at")]
    public DateTime? UpdatedAt { get; set; }
    [JsonPropertyName("reviewer_role")]
    public string? ReviewerRole { get; set; }
    [JsonPropertyName("review_status")]
    public string? ReviewStatus { get; set; }
}
