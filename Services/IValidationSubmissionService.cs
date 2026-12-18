using System.Text.Json;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public interface IValidationSubmissionService
{
    Task SaveAsync(ValidationSubmission submission, string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ValidationSubmission>> ListSupervisorSubmissionsAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task<ValidationSubmission?> GetSupervisorSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default);
    Task<bool> UpdateSupervisorSubmissionAsync(ValidationSubmission submission, string accessToken, CancellationToken cancellationToken = default);
    Task<bool> DeleteSupervisorSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeSubmission>> ListEmployeeSubmissionsAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeSubmission>> ListEmployeeSubmissionsByDepartmentAsync(string department, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeSubmission>> ListAllEmployeeSubmissionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<EmployeeDraftRecord>> ListAllEmployeeDraftsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ValidationSubmission>> ListAllSupervisorSubmissionsAsync(CancellationToken cancellationToken = default);
    Task<EmployeeSubmission?> GetEmployeeSubmissionForAdminAsync(Guid submissionId, CancellationToken cancellationToken = default);
    Task<EmployeeDraftRecord?> GetEmployeeDraftForAdminAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<ValidationSubmission?> GetSupervisorSubmissionForAdminAsync(Guid submissionId, CancellationToken cancellationToken = default);
    Task<EmployeeSubmission?> GetEmployeeSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default);
    Task<EmployeeSubmission?> GetEmployeeSubmissionByDepartmentAsync(string department, Guid submissionId, CancellationToken cancellationToken = default);
    Task SaveEmployeeSubmissionAsync(EmployeeSubmission submission, string accessToken, CancellationToken cancellationToken = default);
    Task<bool> UpdateEmployeeSubmissionAsync(EmployeeSubmission submission, string accessToken, CancellationToken cancellationToken = default);
    Task<bool> DeleteEmployeeSubmissionAsync(Guid userId, Guid submissionId, string accessToken, CancellationToken cancellationToken = default);
    Task<ValidationFormViewModel?> GetDraftAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task SaveDraftAsync(Guid userId, ValidationFormViewModel model, string accessToken, CancellationToken cancellationToken = default);
    Task<JsonElement?> GetDraftDataAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task<EmployeeDraftRecord?> GetEmployeeDraftRecordAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task<JsonElement?> GetEmployeeDraftDataAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task SaveDraftDataAsync(Guid userId, JsonElement formData, string accessToken, CancellationToken cancellationToken = default);
    Task SaveEmployeeDraftDataAsync(Guid userId, JsonElement formData, string accessToken, CancellationToken cancellationToken = default);
    Task DeleteDraftAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task DeleteEmployeeDraftAsync(Guid userId, string accessToken, CancellationToken cancellationToken = default);
    Task<int> NormalizeExistingTimeValuesAsync(CancellationToken cancellationToken = default);
    Task<int> NormalizeExistingDepartmentValuesAsync(CancellationToken cancellationToken = default);
}
