using System.Net;
using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using SupervisorValidation.Models;
using SupervisorValidation.Services;

namespace SupervisorValidation.Controllers;

public class HomeController : Controller
{
    private static readonly object DraftAuditGate = new();
    private static readonly Dictionary<Guid, DateTimeOffset> LastDraftAuditAt = [];
    private static readonly TimeSpan DraftAuditIdleWindow = TimeSpan.FromMinutes(1);

    private readonly ILogger<HomeController> _logger;
    private readonly IValidationSubmissionService _submissions;
    private readonly ISupabaseAuthService _auth;
    private readonly IAuditLogService _audit;
    private readonly IAdminSettingsStore _settings;

    public HomeController(
        ILogger<HomeController> logger,
        IValidationSubmissionService submissions,
        ISupabaseAuthService auth,
        IAuditLogService audit,
        IAdminSettingsStore settings)
    {
        _logger = logger;
        _submissions = submissions;
        _auth = auth;
        _audit = audit;
        _settings = settings;
    }

    [AllowAnonymous]
    [HttpGet("/")]
    public IActionResult Root() => RedirectToRoute("LoginPage");

    [Authorize(Policy = "SupervisorOnly")]
    [HttpGet("/supervisorform", Name = "SupervisorFormPage")]
    [HttpGet("/managerform", Name = "ManagerFormPage")]
    public async Task<IActionResult> Index(
        CancellationToken cancellationToken,
        [FromQuery] bool newForm = false,
        [FromQuery] Guid? employeeSubmissionId = null)
    {
        var settings = await _settings.GetAsync(cancellationToken);
        var model = new ValidationFormViewModel();
        if (employeeSubmissionId is { } selectedEmployeeSubmissionId && IsSupervisorAccount())
        {
            var assignedDepartment = GetAssignedFormDepartment();
            if (string.IsNullOrWhiteSpace(assignedDepartment))
                return Forbid();

            try
            {
                var employeeRecord = await _submissions.GetEmployeeSubmissionByDepartmentAsync(
                    assignedDepartment,
                    selectedEmployeeSubmissionId,
                    cancellationToken);
                if (employeeRecord is null
                    || (!IsCurrentIsolatedTestAccount()
                        && await IsIsolatedTestOwnerAsync(employeeRecord.UserId, cancellationToken)))
                    return NotFound();

                model = await BuildValidationModelFromEmployeeAsync(employeeRecord, assignedDepartment, cancellationToken);
                model.EmployeeSubmissionId = selectedEmployeeSubmissionId;
                ViewData["PrefilledEmployeeName"] = employeeRecord.EmployeeName;
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogError(exception, "Could not load employee submission {EmployeeSubmissionId} for validation.", selectedEmployeeSubmissionId);
                ViewData["ValidationPrefillError"] = "The employee submission could not be loaded for validation. You can start a blank validation form instead.";
                model.Department = assignedDepartment;
            }
        }
        else if (!newForm && GetIdentity(out var userId, out var accessToken))
        {
            try
            {
                model = await _submissions.GetDraftAsync(userId, accessToken, cancellationToken) ?? model;
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogWarning(exception, "Could not load the signed-in user's draft from Supabase.");
                ViewData["DraftError"] = "Your saved draft could not be loaded. You can continue editing and it will be saved again.";
            }
        }
        model.Department = GetAssignedFormDepartment();
        model.EnsureNamePartsFromLegacy();
        ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        var accountType = User.FindFirstValue("account_type");
        ViewData["AccountType"] = accountType;
        ViewData["FormRouteName"] = accountType == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
        ViewData["TmsFormOptions"] = new
        {
            frequencies = settings.Frequencies,
            workModes = settings.WorkModes,
            waitingCauses = settings.WaitingCauses.Select(option => new { value = option.Value, label = option.Label }),
            basisOptions = settings.BasisOptions
        };
        ViewData["ValidationCustomFields"] = settings.ValidationCustomFields;
        return View(model);
    }

    [Authorize(Policy = "EmployeeOnly")]
    [HttpGet("/employeeform", Name = "EmployeeFormPage")]
    public async Task<IActionResult> Employee(CancellationToken cancellationToken, [FromQuery] bool newForm = false)
    {
        var settings = await _settings.GetAsync(cancellationToken);
        ViewData["EmployeeUserId"] = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        ViewData["EmployeeAccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        ViewData["EmployeeProfileDepartment"] = FormDepartmentDataNormalizer.NormalizeLabel(
            User.FindFirstValue("profile_department"));
        var draft = JsonSerializer.SerializeToElement<object?>(null);
        var previousSectionA = JsonSerializer.SerializeToElement<object?>(null);
        if (GetIdentity(out var userId, out var accessToken))
        {
            if (!newForm)
            {
                try
                {
                    draft = await _submissions.GetEmployeeDraftDataAsync(userId, accessToken, cancellationToken) ?? draft;
                }
                catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
                {
                    _logger.LogWarning(exception, "Could not load the signed-in employee's workday draft.");
                    ViewData["EmployeeDraftError"] = "Your saved draft could not be loaded. You can keep editing and it will be saved again.";
                }
            }

            var draftIsEmpty = draft.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                || (draft.ValueKind == JsonValueKind.Object && !draft.EnumerateObject().Any());
            if (newForm || draftIsEmpty)
            {
                try
                {
                    var previousSubmission = (await _submissions.ListEmployeeSubmissionsAsync(
                            userId, accessToken, cancellationToken))
                        .OrderByDescending(record => record.CreatedAt)
                        .ThenByDescending(record => record.Id)
                        .FirstOrDefault();
                    if (previousSubmission is not null)
                    {
                        previousSectionA = BuildEmployeeSectionAPrefill(previousSubmission, settings.EmployeeCustomFields);
                        ViewData["EmployeePreviousSectionANotice"] = "Section A was prefilled from your latest submitted form. Study Date and Total Working Hours were left blank.";
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
                {
                    _logger.LogWarning(exception, "Could not load the signed-in employee's previous submission for Section A prefill.");
                }
            }
        }
        ViewData["EmployeeDraft"] = draft;
        ViewData["EmployeePreviousSectionA"] = previousSectionA;
        ViewData["TmsFormOptions"] = new
        {
            frequencies = settings.Frequencies,
            workModes = settings.WorkModes,
            waitingCauses = settings.WaitingCauses.Select(option => new { value = option.Value, label = option.Label }),
            basisOptions = settings.BasisOptions
        };
        ViewData["EmployeeCustomFields"] = settings.EmployeeCustomFields;
            await AuditAsync("Forms", "Opened employee form", "Form");
        return View();
    }

    [Authorize]
    [HttpGet("/myforms", Name = "MyFormsPage")]
    public async Task<IActionResult> MyForms(
        [FromQuery] bool adminContent = false,
        CancellationToken cancellationToken = default)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        if (adminContent && !IsAdminAccount()) return Forbid();
        ViewData["AccountType"] = User.FindFirstValue("account_type") ?? "Account";
        ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        ViewData["PreviewMode"] = adminContent;
        var records = new List<MyFormRecordViewModel>();
        try
        {
            if (IsEmployeeAccount())
            {
                records.AddRange((await _submissions.ListEmployeeSubmissionsAsync(userId, accessToken, cancellationToken)).Select(record => new MyFormRecordViewModel
                {
                    Id = record.Id,
                    Type = "Employee",
                    Title = record.EmployeeName,
                    Department = record.Department,
                    Position = record.Position,
                    StudyDate = record.StudyDate,
                    CreatedAt = record.CreatedAt,
                    UpdatedAt = record.UpdatedAt,
                    FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : record.FormData.GetRawText()
                }));
                try
                {
                    var employeeDraft = await _submissions.GetEmployeeDraftRecordAsync(userId, accessToken, cancellationToken);
                    if (employeeDraft is not null)
                    {
                        var form = DeserializeEmployeeForm(employeeDraft.FormData);
                        var accountName = User.FindFirstValue(ClaimTypes.Email) ?? "Employee Draft";
                        records.Add(new MyFormRecordViewModel
                        {
                            Id = userId,
                            Type = "Employee",
                            Title = EmployeeDisplayName(form, accountName),
                            Department = string.IsNullOrWhiteSpace(form.Fields.DepartmentTeam) ? "Unassigned" : form.Fields.DepartmentTeam,
                            Position = string.IsNullOrWhiteSpace(form.Fields.PositionRole) ? "Unassigned" : form.Fields.PositionRole,
                            StudyDate = ParseStudyDate(form.Fields.StudyDate),
                            CreatedAt = employeeDraft.CreatedAt,
                            UpdatedAt = employeeDraft.UpdatedAt,
                            FormDataJson = employeeDraft.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : employeeDraft.FormData.GetRawText(),
                            IsDraft = true
                        });
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
                {
                    _logger.LogWarning(exception, "Could not load the signed-in employee's draft for My Forms.");
                }
            }
            else if (IsSupervisorAccount())
            {
                records.AddRange((await _submissions.ListSupervisorSubmissionsAsync(userId, accessToken, cancellationToken)).Select(record => new MyFormRecordViewModel
                {
                    Id = record.Id,
                    Type = "Supervisor",
                    Title = record.SupervisorName,
                    Department = record.Department,
                    Position = record.Position,
                    StudyDate = record.StudyDate,
                    CreatedAt = record.CreatedAt,
                    UpdatedAt = record.UpdatedAt,
                    FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : record.FormData.GetRawText()
                }));
            }
            else if (IsAdminAccount())
            {
                var accounts = await _auth.ListAccountsAsync(cancellationToken);
                var isolatedOwnerIds = accounts
                    .Where(account => AccountPrivacyPolicy.IsIsolatedTestEmail(account.Email))
                    .Select(account => account.Id)
                    .ToHashSet();
                var accountTypes = accounts.ToDictionary(
                    account => account.Id,
                    account => account.AccountType,
                    EqualityComparer<Guid>.Default);

                records.AddRange((await _submissions.ListAllEmployeeSubmissionsAsync(cancellationToken))
                    .Where(record => !isolatedOwnerIds.Contains(record.UserId))
                    .Select(record => new MyFormRecordViewModel
                    {
                        Id = record.Id,
                        Type = "Employee",
                        Title = record.EmployeeName,
                        Department = record.Department,
                        Position = record.Position,
                        StudyDate = record.StudyDate,
                        CreatedAt = record.CreatedAt,
                        UpdatedAt = record.UpdatedAt,
                        FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : record.FormData.GetRawText()
                    }));
                records.AddRange((await _submissions.ListAllEmployeeDraftsAsync(cancellationToken))
                    .Where(record => !isolatedOwnerIds.Contains(record.UserId))
                    .Select(record =>
                    {
                        var form = DeserializeEmployeeForm(record.FormData);
                        var account = accounts.FirstOrDefault(account => account.Id == record.UserId);
                        return new MyFormRecordViewModel
                        {
                            Id = record.UserId,
                            Type = "Employee",
                            Title = EmployeeDisplayName(form, account?.DisplayName ?? "Employee Draft"),
                            Department = string.IsNullOrWhiteSpace(form.Fields.DepartmentTeam) ? account?.Department ?? "Unassigned" : form.Fields.DepartmentTeam,
                            Position = string.IsNullOrWhiteSpace(form.Fields.PositionRole) ? account?.Position ?? "Unassigned" : form.Fields.PositionRole,
                            StudyDate = ParseStudyDate(form.Fields.StudyDate),
                            CreatedAt = record.CreatedAt,
                            UpdatedAt = record.UpdatedAt,
                            FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : record.FormData.GetRawText(),
                            IsDraft = true
                        };
                    }));
                records.AddRange((await _submissions.ListAllSupervisorSubmissionsAsync(cancellationToken))
                    .Where(record => !isolatedOwnerIds.Contains(record.UserId))
                    .Select(record => new MyFormRecordViewModel
                    {
                        Id = record.Id,
                        Type = accountTypes.TryGetValue(record.UserId, out var accountType)
                            && string.Equals(accountType, "Manager", StringComparison.OrdinalIgnoreCase)
                                ? "Manager"
                                : "Supervisor",
                        Title = record.SupervisorName,
                        Department = record.Department,
                        Position = record.Position,
                        StudyDate = record.StudyDate,
                        CreatedAt = record.CreatedAt,
                        UpdatedAt = record.UpdatedAt,
                        FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : record.FormData.GetRawText()
                    }));
            }
            else
            {
                return Forbid();
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not load the signed-in user's completed forms.");
            ViewData["LoadError"] = "Your saved forms could not be loaded. Check the database setup and try again.";
        }
            records = records
                .OrderByDescending(record => record.CreatedAt)
                .ThenByDescending(record => record.Id)
                .ToList();
            await AuditAsync("Forms", "Viewed my forms", "Form", null, $"{records.Count} form record(s) listed.");
        return View(records);
    }

    [Authorize(Policy = "EmployeeFormsAccess")]
    [HttpGet("/employeeforms", Name = "EmployeeFormsPage")]
    public async Task<IActionResult> EmployeeForms(CancellationToken cancellationToken)
    {
        var department = EmployeeFormsAuthorization.GetDepartment(User) ?? string.Empty;
        var records = new List<EmployeeDepartmentFormRecordViewModel>();
        if (string.IsNullOrWhiteSpace(department))
        {
            return Forbid();
        }

        try
        {
            var submissions = await ListEmployeeSubmissionsForDepartmentAsync(department, cancellationToken);
            var emails = await _auth.GetEmailsByUserIdsAsync(submissions.Select(record => record.UserId).Distinct().ToArray(), cancellationToken);
            records.AddRange(submissions.Select(record => ToDepartmentFormRecord(record, emails)));
            records = records.OrderByDescending(record => record.CreatedAt).ToList();
            await AuditAsync("Forms", "Viewed department employee forms", "Department", department,
                $"{records.Count} response(s) reviewed.", department);
            return View(new EmployeeDepartmentFormsViewModel
            {
                Department = department,
                Records = records,
                EmployeeSheets = BuildEmployeeResponseSheets(records)
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not load employee forms for the signed-in supervisor's assigned department.");
            ViewData["EmployeeFormsError"] = "Employee forms for this department could not be loaded. Check the database and server configuration, then try again.";
        }
        return View(new EmployeeDepartmentFormsViewModel
        {
            Department = department,
            Records = records,
            EmployeeSheets = BuildEmployeeResponseSheets(records)
        });
    }

    [Authorize(Policy = "EmployeeFormsAccess")]
    [HttpGet("/employeeforms-pdf", Name = "EmployeeFormsPdfPage")]
    public async Task<IActionResult> EmployeeFormsPdf(CancellationToken cancellationToken)
    {
        var department = EmployeeFormsAuthorization.GetDepartment(User) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(department))
            return Forbid();
        try
        {
            var submissions = await ListEmployeeSubmissionsForDepartmentAsync(department, cancellationToken);
            var emails = await _auth.GetEmailsByUserIdsAsync(submissions.Select(record => record.UserId).Distinct().ToArray(), cancellationToken);
            var records = submissions.Select(record => ToDepartmentFormRecord(record, emails)).ToArray();
            await AuditAsync("Downloads", "Opened department PDF report", "Department", department,
                $"{records.Length} response(s) included.", department);
            return View(new EmployeeDepartmentFormsViewModel { Department = department, Records = records });
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not load employee forms for the department PDF view.");
            return Problem("Employee forms for this department could not be loaded. Try again.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [Authorize(Policy = "EmployeeFormsAccess")]
    [HttpGet("/employeeforms-pdf/download", Name = "EmployeeFormsPdfDownload")]
    public async Task<IActionResult> EmployeeFormsPdfDownload(CancellationToken cancellationToken)
    {
        var department = EmployeeFormsAuthorization.GetDepartment(User) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(department))
            return Forbid();

        try
        {
            var submissions = await ListEmployeeSubmissionsForDepartmentAsync(department, cancellationToken);
            var emails = await _auth.GetEmailsByUserIdsAsync(
                submissions.Select(record => record.UserId).Distinct().ToArray(),
                cancellationToken);
            var records = submissions
                .Select(record => ToDepartmentFormRecord(record, emails))
                .OrderByDescending(record => record.CreatedAt)
                .ToArray();
            var bytes = EmployeeFormsPdfBuilder.Create(records, department);

            await AuditAsync("Downloads", "Downloaded department employee forms as PDF", "Department", department,
                $"{records.Length} response(s) exported as legal landscape PDF.", department);
            return File(
                bytes,
                "application/pdf",
                $"EmployeeForms_{ExcelWorkbookBuilder.ExcelFileToken(department)}_{DateTimeOffset.UtcNow:yyyyMMdd}.pdf");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not generate the department employee forms PDF.");
            return Problem("Employee forms could not be exported as PDF. Try again.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [Authorize(Policy = "EmployeeFormsAccess")]
    [HttpGet("/employeeforms-excel", Name = "EmployeeFormsExcelPage")]
    public async Task<IActionResult> EmployeeFormsExcel(CancellationToken cancellationToken)
    {
        var department = EmployeeFormsAuthorization.GetDepartment(User) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(department))
            return Forbid();

        try
        {
            var submissions = await ListEmployeeSubmissionsForDepartmentAsync(department, cancellationToken);
            var emails = await _auth.GetEmailsByUserIdsAsync(
                submissions.Select(record => record.UserId).Distinct().ToArray(),
                cancellationToken);
            var records = submissions
                .Select(record => ToDepartmentFormRecord(record, emails))
                .OrderByDescending(record => record.CreatedAt)
                .ToArray();
            var sheets = new List<ExcelWorksheetExport>
            {
                ExcelWorkbookBuilder.BuildEmployeeResponseSheet("All Responses", records)
            };
            var employeeSheets = BuildEmployeeResponseSheets(records);
            foreach (var employeeSheet in employeeSheets)
            {
                var employeeRecords = records
                    .Where(record => record.UserId == employeeSheet.UserId)
                    .ToArray();
                sheets.Add(ExcelWorkbookBuilder.BuildEmployeeResponseSheet(employeeSheet.SheetName, employeeRecords));
            }

            await AuditAsync("Downloads", "Exported department employee forms to Excel", "Department", department,
                $"{records.Length} response(s) exported.", department);
            return File(
                ExcelWorkbookBuilder.CreateWorkbook(sheets),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"EmployeeResponses_{ExcelWorkbookBuilder.ExcelFileToken(department)}_{DateTimeOffset.UtcNow:yyyyMMdd}.xlsx");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not export employee responses for the signed-in supervisor's assigned department.");
            return Problem("Employee responses for this department could not be exported. Try again.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpPost("/exportforms-excel", Name = "FormsExcelExport")]
    [Authorize]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> ExportFormsExcel([FromBody] FormExcelExportRequest? request)
    {
        if (!IsEmployeeAccount() && !IsSupervisorAccount() && !IsAdminAccount()) return Forbid();
        if (request?.Rows is not { Count: >= 1 and <= 10_000 } rows
            || rows.Any(row => row is null || row.Count is < 1 or > 250 || row.Any(cell => cell is { Length: > 32_767 }))
            || rows.Sum(row => (long)row.Count) > 500_000
            || rows.Sum(row => row.Sum(cell => (long)(cell?.Length ?? 0))) > 5_000_000)
            return BadRequest(new { message = "The Excel export contains too much data to process." });

        await AuditAsync("Downloads", "Exported my forms to Excel", "Form", null, $"{rows.Count} row(s) exported.");
        var bytes = ExcelWorkbookBuilder.CreateWorkbook([new ExcelWorksheetExport("My Forms", rows)]);
        var fileName = $"MyForms_{DateTimeOffset.UtcNow:yyyyMMdd}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    [Authorize]
    [HttpGet("/formdetails/{id:guid}", Name = "FormDetailsPage")]
    public async Task<IActionResult> FormDetails(
        Guid id,
        [FromQuery] string? kind,
        CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        await AuditAsync("Forms", "Opened form details", "Form", id.ToString(), "Requested a completed form.");
        try
        {
            if (IsAdminAccount())
            {
                var requestedKind = kind?.Trim().ToLowerInvariant();
                if (requestedKind == "employee-draft")
                {
                    var accounts = await _auth.ListAccountsAsync(cancellationToken);
                    var account = accounts.FirstOrDefault(candidate => candidate.Id == id);
                    if (account is not null && await IsIsolatedTestOwnerAsync(account.Id, cancellationToken))
                        return NotFound();

                    var draft = await _submissions.GetEmployeeDraftForAdminAsync(id, cancellationToken);
                    if (draft is null) return NotFound();
                    var form = DeserializeEmployeeForm(draft.FormData);
                    var employeeName = EmployeeDisplayName(form, account?.DisplayName ?? "Employee Draft");
                    return View("FormDetails", new FormRecordDetailsViewModel
                    {
                        Id = draft.UserId,
                        Type = "Employee",
                        Title = $"Employee Draft - {employeeName}",
                        OwnerName = employeeName,
                        Department = string.IsNullOrWhiteSpace(form.Fields.DepartmentTeam) ? account?.Department ?? "Unassigned" : form.Fields.DepartmentTeam,
                        Position = string.IsNullOrWhiteSpace(form.Fields.PositionRole) ? account?.Position ?? "Unassigned" : form.Fields.PositionRole,
                        StudyDate = ParseStudyDate(form.Fields.StudyDate),
                        CreatedAt = draft.UpdatedAt,
                        IsDraft = true,
                        EmployeeForm = form
                    });
                }
                if (requestedKind is null or "" or "employee")
                {
                    var employeeRecord = await _submissions.GetEmployeeSubmissionForAdminAsync(id, cancellationToken);
                    if (employeeRecord is not null
                        && !await IsIsolatedTestOwnerAsync(employeeRecord.UserId, cancellationToken))
                    {
                        return View("FormDetails", new FormRecordDetailsViewModel
                        {
                            Id = employeeRecord.Id,
                            Type = "Employee",
                            Title = "Time and Motion Study - Employee Forms",
                            OwnerName = employeeRecord.EmployeeName,
                            Department = employeeRecord.Department,
                            Position = employeeRecord.Position,
                            StudyDate = employeeRecord.StudyDate,
                            CreatedAt = employeeRecord.CreatedAt,
                            EmployeeForm = employeeRecord.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                                ? new EmployeeFormDataViewModel()
                                : employeeRecord.FormData.Deserialize<EmployeeFormDataViewModel>(
                                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                                    ?? new EmployeeFormDataViewModel()
                        });
                    }
                }

                if (requestedKind is null or "" or "supervisor" or "manager" or "validation")
                {
                    var validationRecord = await _submissions.GetSupervisorSubmissionForAdminAsync(id, cancellationToken);
                    if (validationRecord is not null
                        && !await IsIsolatedTestOwnerAsync(validationRecord.UserId, cancellationToken))
                    {
                        var validationType = string.Equals(requestedKind, "manager", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(validationRecord.ReviewerRole, "Manager", StringComparison.OrdinalIgnoreCase)
                                ? "Manager"
                                : "Supervisor";
                        return View("FormDetails", new FormRecordDetailsViewModel
                        {
                            Id = validationRecord.Id,
                            Type = validationType,
                            Title = validationType == "Manager"
                                ? "Time and Motion Study - Manager Validation Form"
                                : "Time and Motion Study - Supervisor Validation Form",
                            OwnerName = validationRecord.SupervisorName,
                            Department = validationRecord.Department,
                            Position = validationRecord.Position,
                            StudyDate = validationRecord.StudyDate,
                            CreatedAt = validationRecord.CreatedAt,
                            SupervisorForm = validationRecord.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                                ? new ValidationFormViewModel()
                                : validationRecord.FormData.Deserialize<ValidationFormViewModel>(
                                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                                    ?? new ValidationFormViewModel()
                        });
                    }
                }

                return NotFound();
            }

            if (IsEmployeeAccount())
            {
                var record = await _submissions.GetEmployeeSubmissionAsync(userId, id, accessToken, cancellationToken);
                if (record is null) return NotFound();
                return View("FormDetails", new FormRecordDetailsViewModel
                {
                    Id = record.Id, Type = "Employee", Title = "Time and Motion Study - Employee Forms", OwnerName = record.EmployeeName,
                    Department = record.Department, Position = record.Position, StudyDate = record.StudyDate,
                    CreatedAt = record.CreatedAt,
                    EmployeeForm = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                        ? new EmployeeFormDataViewModel()
                        : record.FormData.Deserialize<EmployeeFormDataViewModel>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                            ?? new EmployeeFormDataViewModel()
                });
            }
            if (IsSupervisorAccount())
            {
                var record = await _submissions.GetSupervisorSubmissionAsync(userId, id, accessToken, cancellationToken);
                if (record is not null)
                {
                    return View("FormDetails", new FormRecordDetailsViewModel
                    {
                        Id = record.Id, Type = "Supervisor", Title = User.FindFirstValue("account_type") == "Manager"
                            ? "Time and Motion Study - Manager Validation Form"
                            : "Time and Motion Study - Supervisor Validation Form", OwnerName = record.SupervisorName,
                        Department = record.Department, Position = record.Position, StudyDate = record.StudyDate,
                        CreatedAt = record.CreatedAt,
                        SupervisorForm = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                            ? new ValidationFormViewModel()
                            : record.FormData.Deserialize<ValidationFormViewModel>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                                ?? new ValidationFormViewModel()
                    });
                }

                var department = EmployeeFormsAuthorization.GetDepartment(User);
                if (!string.IsNullOrWhiteSpace(department))
                {
                    var employeeRecord = await _submissions.GetEmployeeSubmissionByDepartmentAsync(department, id, cancellationToken);
                    if (employeeRecord is not null
                        && (IsCurrentIsolatedTestAccount()
                            || !await IsIsolatedTestOwnerAsync(employeeRecord.UserId, cancellationToken))
                        && string.Equals(employeeRecord.Department, department, StringComparison.Ordinal))
                    {
                        return View("FormDetails", new FormRecordDetailsViewModel
                        {
                            Id = employeeRecord.Id, Type = "Employee", Title = "Time and Motion Study - Employee Forms", OwnerName = employeeRecord.EmployeeName,
                            Department = employeeRecord.Department, Position = employeeRecord.Position, StudyDate = employeeRecord.StudyDate,
                            CreatedAt = employeeRecord.CreatedAt,
                            EmployeeForm = employeeRecord.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                                ? new EmployeeFormDataViewModel()
                                : employeeRecord.FormData.Deserialize<EmployeeFormDataViewModel>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                                    ?? new EmployeeFormDataViewModel()
                        });
                    }
                }
                return NotFound();
            }
            return Forbid();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not load a completed form record.");
            return Problem("The form could not be loaded. Try again.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [Authorize]
    [HttpGet("/editform/{id:guid}", Name = "EditFormPage")]
    public async Task<IActionResult> EditForm(Guid id, CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
            await AuditAsync("Forms", "Opened form for editing", "Form", id.ToString(), "Requested an editable form.");
        try
        {
            if (IsEmployeeAccount())
            {
                var settings = await _settings.GetAsync(cancellationToken);
                var record = await _submissions.GetEmployeeSubmissionAsync(userId, id, accessToken, cancellationToken);
                if (record is null) return NotFound();
                ViewData["EmployeeDraft"] = record.FormData;
                ViewData["EmployeeSubmissionId"] = record.Id;
                ViewData["EmployeeAccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
                ViewData["EmployeeProfileDepartment"] = FormDepartmentDataNormalizer.NormalizeLabel(
                    User.FindFirstValue("profile_department"));
                ViewData["TmsFormOptions"] = new
                {
                    frequencies = settings.Frequencies,
                    workModes = settings.WorkModes,
                    waitingCauses = settings.WaitingCauses.Select(option => new { value = option.Value, label = option.Label }),
                    basisOptions = settings.BasisOptions
                };
                ViewData["EmployeeCustomFields"] = settings.EmployeeCustomFields;
                return View("Employee");
            }
            if (IsSupervisorAccount())
            {
                var record = await _submissions.GetSupervisorSubmissionAsync(userId, id, accessToken, cancellationToken);
                if (record is null) return NotFound();
                var model = record.FormData.Deserialize<ValidationFormViewModel>() ?? new ValidationFormViewModel();
                model.NormalizeTimeValues();
                var settings = await _settings.GetAsync(cancellationToken);
                model.SubmissionId = record.Id;
                model.Department = GetAssignedFormDepartment();
                model.EnsureNamePartsFromLegacy();
                ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
                ViewData["AccountType"] = User.FindFirstValue("account_type");
                ViewData["FormRouteName"] = User.FindFirstValue("account_type") == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
                ViewData["TmsFormOptions"] = new
                {
                    frequencies = settings.Frequencies,
                    workModes = settings.WorkModes,
                    waitingCauses = settings.WaitingCauses.Select(option => new { value = option.Value, label = option.Label }),
                    basisOptions = settings.BasisOptions
                };
                ViewData["ValidationCustomFields"] = settings.ValidationCustomFields;
                return View("Index", model);
            }
            return Forbid();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not load a completed form for editing.");
            return Problem("The form could not be loaded for editing. Try again.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpPost("/deleteform/{id:guid}", Name = "DeleteFormPage")]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteForm(Guid id, CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        try
        {
            var deleted = IsEmployeeAccount()
                ? await _submissions.DeleteEmployeeSubmissionAsync(userId, id, accessToken, cancellationToken)
                : IsSupervisorAccount() && await _submissions.DeleteSupervisorSubmissionAsync(userId, id, accessToken, cancellationToken);
            if (!deleted) return NotFound();
            TempData["FormNotice"] = "Your form was deleted successfully.";
            await AuditAsync("Forms", "Deleted form", "Form", id.ToString(), "A completed form was deleted.");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not delete a completed form.");
            TempData["FormError"] = "The form could not be deleted. Check the database setup and try again.";
        }
        return RedirectToRoute("MyFormsPage");
    }

    [HttpPost("/employeeform/draft", Name = "EmployeeDraftSave")]
    [Authorize(Policy = "EmployeeOnly")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveEmployeeDraft([FromBody] JsonElement formData, CancellationToken cancellationToken)
    {
        if (formData.ValueKind != JsonValueKind.Object || !GetIdentity(out var userId, out var accessToken))
            return BadRequest();

        var department = GetAssignedFormDepartment();
        if (string.IsNullOrWhiteSpace(department))
            return BadRequest(new { message = "Your account does not have a valid assigned department. Contact an administrator." });
        if (!TrySetEmployeeDepartment(formData, department, out var assignedFormData))
            return BadRequest(new { message = "The form data could not be read." });
        if (FormTimeDataNormalizer.TryNormalizeEmployee(assignedFormData, out var normalizedDraft))
            assignedFormData = normalizedDraft;

        try
        {
            await _submissions.SaveEmployeeDraftDataAsync(userId, assignedFormData, accessToken, cancellationToken);
            if (ShouldRecordDraftAudit(userId))
                await AuditAsync("Drafts", "Saved employee form draft", "Draft", null, "Workday draft saved after one minute of inactivity.");
            return NoContent();
        }
        catch (SupabaseRestException exception)
        {
            _logger.LogError("Supabase rejected employee draft save with HTTP {StatusCode}: {ResponseBody}", (int)exception.SupabaseStatusCode, exception.ResponseBody);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "The draft could not be saved. Run the latest database setup scripts in Supabase, then try again."
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(exception, "Could not save the signed-in employee's workday draft.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "The draft could not be saved. Check the Supabase configuration and database setup, then try again."
            });
        }
    }

    [HttpPost("/employeeform/submit", Name = "EmployeeSubmissionSave")]
    [Authorize(Policy = "EmployeeOnly")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveEmployeeSubmission([FromBody] JsonElement formData, Guid? id, CancellationToken cancellationToken)
    {
        if (formData.ValueKind != JsonValueKind.Object || !GetIdentity(out var userId, out var accessToken))
            return BadRequest(new { message = "The form data could not be read." });

        var department = GetAssignedFormDepartment();
        if (string.IsNullOrWhiteSpace(department))
            return BadRequest(new { message = "Your account does not have a valid assigned department. Contact an administrator." });
        if (!TrySetEmployeeDepartment(formData, department, out var assignedFormData))
            return BadRequest(new { message = "The form data could not be read." });
        if (FormTimeDataNormalizer.TryNormalizeEmployee(assignedFormData, out var normalizedSubmission))
            assignedFormData = normalizedSubmission;

        if (!TryGetEmployeeSummary(assignedFormData, out var employeeName, out _, out var position, out var studyDate))
            return BadRequest(new { message = "Please complete all required fields before saving." });

        try
        {
            var submission = new EmployeeSubmission
            {
                Id = id ?? Guid.NewGuid(),
                UserId = userId,
                EmployeeName = employeeName,
                Department = department,
                Position = position,
                StudyDate = studyDate,
                FormData = assignedFormData,
                UpdatedAt = DateTime.UtcNow
            };

            if (id.HasValue)
            {
                var updated = await _submissions.UpdateEmployeeSubmissionAsync(submission, accessToken, cancellationToken);
                if (!updated) return NotFound(new { message = "The form was not found in your account." });
                TempData["FormNotice"] = "Your employee form was updated.";
            }
            else
            {
                await _submissions.SaveEmployeeSubmissionAsync(submission, accessToken, cancellationToken);
                TempData["FormNotice"] = "Your form was submitted and saved to your account.";
            }

            var nameParts = SplitEmployeeName(employeeName);
            try
            {
                await _auth.SyncEmployeeProfileAsync(
                    userId,
                    department,
                    position,
                    nameParts.GivenNames,
                    nameParts.Surname,
                    cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogWarning(exception, "Employee form {SubmissionId} was saved, but the registered account profile could not be synchronized.", submission.Id);
            }

            if (!id.HasValue)
            {
                try
                {
                    await _submissions.DeleteEmployeeDraftAsync(userId, accessToken, cancellationToken);
                }
                catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
                {
                    _logger.LogWarning(exception, "The employee form was saved, but its draft could not be removed.");
                }
            }
            await AuditAsync("Forms", id.HasValue ? "Updated employee form" : "Submitted employee form",
                "Form", submission.Id.ToString(), $"{employeeName} ({position}) submitted for {department}.");
            return Json(new { id = submission.Id });
        }
        catch (SupabaseRestException exception)
        {
            _logger.LogError("Supabase rejected the employee form with HTTP {StatusCode}: {ResponseBody}", (int)exception.SupabaseStatusCode, exception.ResponseBody);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "The form could not be saved. Apply the completed forms database setup and try again." });
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(exception, "Could not save the signed-in employee's completed form.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = "The form could not be saved. Check the database setup and try again." });
        }
    }

    [HttpPost("/supervisorform/draft", Name = "SupervisorDraftSave")]
    [Authorize(Policy = "SupervisorOnly")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveDraft(ValidationFormViewModel model, CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        var department = GetAssignedFormDepartment();
        if (string.IsNullOrWhiteSpace(department))
        {
            _logger.LogWarning("A supervisor draft could not be saved because the account has no valid assigned department.");
            return BadRequest("Your account does not have a valid assigned department. Contact an administrator.");
        }
        model.Department = department;
        try
        {
            await _submissions.SaveDraftAsync(userId, model, accessToken, cancellationToken);
            if (ShouldRecordDraftAudit(userId))
                await AuditAsync("Drafts", $"Saved {ReportAccountRole().ToLowerInvariant()} form draft", "Draft", null, "Validation draft saved after one minute of inactivity.");
            return NoContent();
        }
        catch (SupabaseRestException exception)
        {
            _logger.LogError("Supabase rejected draft save with HTTP {StatusCode}: {ResponseBody}", (int)exception.SupabaseStatusCode, exception.ResponseBody);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Draft storage is unavailable. Verify that validation_drafts.sql has been applied and that Supabase credentials are configured."
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(exception, "Could not save the signed-in user's draft to Supabase.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Draft storage is unavailable. Check the Supabase configuration and database setup."
            });
        }
    }

    [HttpPost("/supervisorform")]
    [HttpPost("/managerform")]
    [Authorize(Policy = "SupervisorOnly")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(ValidationFormViewModel model, string saveMode = "saveAs", CancellationToken cancellationToken = default)
    {
        if (saveMode is not ("save" or "saveAs" or "submit")) return BadRequest();
        var isEditSave = saveMode == "save" || saveMode == "submit" && model.SubmissionId.HasValue;
        if (isEditSave && !model.SubmissionId.HasValue) return BadRequest();

        var department = GetAssignedFormDepartment();
        if (string.IsNullOrWhiteSpace(department))
        {
            ModelState.AddModelError(nameof(model.Department), "Your account does not have a valid assigned department. Contact an administrator.");
        }
        else
        {
            model.Department = department;
            ModelState.Remove(nameof(model.Department));
        }

        if (model.EmployeeSubmissionId is { } employeeSubmissionId
            && !string.IsNullOrWhiteSpace(department))
        {
            try
            {
                var linkedEmployeeSubmission = await _submissions.GetEmployeeSubmissionByDepartmentAsync(
                    department,
                    employeeSubmissionId,
                    cancellationToken);
                if (linkedEmployeeSubmission is null)
                {
                    ModelState.AddModelError(nameof(model.EmployeeSubmissionId),
                        "The linked employee submission is not available for this department.");
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogError(exception,
                    "Could not verify linked employee submission {EmployeeSubmissionId} before saving validation.",
                    employeeSubmissionId);
                ModelState.AddModelError(nameof(model.EmployeeSubmissionId),
                    "The linked employee submission could not be verified. Try again.");
            }
        }

        model.EnsureNamePartsFromLegacy();
        model.CombineNameParts();
        ModelState.Remove(nameof(model.SupervisorName));

        if (!ModelState.IsValid)
        {
            ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
            ViewData["AccountType"] = User.FindFirstValue("account_type");
            ViewData["FormRouteName"] = User.FindFirstValue("account_type") == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
            return View("Index", model);
        }

        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();

        model.NormalizeTimeValues();

        var submission = new ValidationSubmission
        {
            Id = isEditSave ? model.SubmissionId!.Value : Guid.NewGuid(),
            UserId = userId,
            EmployeeSubmissionId = model.EmployeeSubmissionId,
            SupervisorName = model.SupervisorName,
            Department = department,
            Position = model.Position,
            Headcount = model.Headcount,
            EmployeeCount = model.EmployeeCount,
            StudyDate = model.StudyDate is { } studyDate ? DateOnly.FromDateTime(studyDate) : null,
            FormData = JsonSerializer.SerializeToElement(model),
            UpdatedAt = DateTime.UtcNow,
            ReviewerRole = ReportAccountRole(),
            ReviewStatus = "Submitted"
        };
        try
        {
            if (isEditSave)
            {
                if (!await _submissions.UpdateSupervisorSubmissionAsync(submission, accessToken, cancellationToken)) return NotFound();
            }
            else
            {
                await _submissions.SaveAsync(submission, accessToken, cancellationToken);
            }
        }
        catch (SupabaseRestException exception)
        {
            _logger.LogError("Supabase rejected validation submission with HTTP {StatusCode}: {ResponseBody}", (int)exception.SupabaseStatusCode, exception.ResponseBody);
            ModelState.AddModelError(string.Empty, $"Supabase rejected the submission (HTTP {(int)exception.SupabaseStatusCode}). Check the database table and row-level security setup.");
            ViewData["AccountType"] = User.FindFirstValue("account_type");
            ViewData["FormRouteName"] = User.FindFirstValue("account_type") == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
            return View("Index", model);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(exception, "Could not save the validation submission to Supabase.");
            ModelState.AddModelError(string.Empty, "The form could not be saved to the database. Check your Supabase setup and try again.");
            ViewData["AccountType"] = User.FindFirstValue("account_type");
            ViewData["FormRouteName"] = User.FindFirstValue("account_type") == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
            return View("Index", model);
        }

        var nameParts = SplitEmployeeName(model.SupervisorName);
        try
        {
            await _auth.SyncEmployeeProfileAsync(
                userId,
                department,
                model.Position,
                nameParts.GivenNames,
                nameParts.Surname,
                cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogWarning(exception, "Validation submission {SubmissionId} was saved, but the registered account profile could not be synchronized.", submission.Id);
        }

        if (!isEditSave && !model.SubmissionId.HasValue)
        {
            try
            {
                await _submissions.DeleteDraftAsync(userId, accessToken, cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
            {
                _logger.LogWarning(exception, "The submission was saved, but its draft could not be removed.");
            }
        }

        if (isEditSave)
        {
            TempData["FormNotice"] = saveMode == "submit"
                ? "Your manager/supervisor form was submitted and saved to your account."
                : "Your manager/supervisor form was updated.";
            await AuditAsync("Forms", saveMode == "submit" ? "Updated validation form" : "Saved validation form",
                "Form", model.SubmissionId?.ToString(), $"{model.SupervisorName} saved the validation form for {model.Department}.");
            return RedirectToRoute("MyFormsPage");
        }

        if (saveMode == "submit")
        {
            TempData["FormNotice"] = "Your manager/supervisor form was submitted and saved to your account.";
            await AuditAsync("Forms", "Submitted validation form",
                "Form", model.SubmissionId?.ToString(), $"{model.SupervisorName} submitted the validation form for {model.Department}.");
            return RedirectToRoute("MyFormsPage");
        }

        var accountRole = ReportAccountRole();
        var html = BuildReport(model, accountRole);
        var fileName = $"TMS_{FileToken(model.Department)}_{FileToken(accountRole)}_{FileToken(Surname(model.SupervisorName))}_{SavedDateToken()}.html";
        Response.Headers.ContentDisposition = $"inline; filename=\"{fileName}\"";
        return Content(html, "text/html; charset=utf-8");
    }

    [HttpGet("/privacy", Name = "PrivacyPage")]
    public IActionResult Privacy()
    {
        return View();
    }

    private async Task<ValidationFormViewModel> BuildValidationModelFromEmployeeAsync(
        EmployeeSubmission employeeRecord,
        string assignedDepartment,
        CancellationToken cancellationToken)
    {
        var employeeForm = employeeRecord.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? new EmployeeFormDataViewModel()
            : employeeRecord.FormData.Deserialize<EmployeeFormDataViewModel>(
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new EmployeeFormDataViewModel();

        var position = employeeForm.Fields.PositionRole.Trim();
        if (!ValidationFormViewModel.DepartmentRoles.TryGetValue(assignedDepartment, out var validPositions)
            || !validPositions.Contains(position, StringComparer.Ordinal))
        {
            position = employeeRecord.Position.Trim();
        }
        if (ValidationFormViewModel.DepartmentRoles.TryGetValue(assignedDepartment, out validPositions)
            && !validPositions.Contains(position, StringComparer.Ordinal))
        {
            position = validPositions.FirstOrDefault() ?? string.Empty;
        }

        var reviewerFirstName = string.Empty;
        var reviewerLastName = string.Empty;
        if (GetIdentity(out var reviewerId, out _))
        {
            try
            {
                var account = await _auth.GetAccountStateAsync(reviewerId, cancellationToken);
                reviewerFirstName = account?.FirstName.Trim() ?? string.Empty;
                reviewerLastName = account?.LastName.Trim() ?? string.Empty;
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogDebug(exception, "Could not load reviewer profile while pre-filling employee validation.");
            }
        }

        var studyDate = employeeRecord.StudyDate?.ToDateTime(TimeOnly.MinValue);
        if (studyDate is null
            && DateOnly.TryParse(employeeForm.Fields.StudyDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedStudyDate))
        {
            studyDate = parsedStudyDate.ToDateTime(TimeOnly.MinValue);
        }

        var rows = employeeForm.Activities
            .Select(activity => MapEmployeeActivityToValidationRow(activity))
            .ToList();
        if (rows.Count == 0)
            rows.Add(new ValidationTaskRow());

        return new ValidationFormViewModel
        {
            SupervisorFirstName = reviewerFirstName,
            SupervisorLastName = reviewerLastName,
            SupervisorName = string.Join(' ', new[] { reviewerFirstName, reviewerLastName }
                .Where(value => !string.IsNullOrWhiteSpace(value))),
            Department = assignedDepartment,
            Position = position,
            Headcount = 1,
            EmployeeCount = 1,
            StudyDate = studyDate,
            Rows = rows,
            Answers = Enumerable.Range(0, ValidationFormViewModel.Questions.Length)
                .Select(_ => new ValidationAnswer())
                .ToList()
        };
    }

    private static ValidationTaskRow MapEmployeeActivityToValidationRow(EmployeeActivityViewModel activity)
    {
        var task = string.IsNullOrWhiteSpace(activity.Task) ? "Other task" : activity.Task.Trim();
        var volume = activity.VolumeValue > 0
            ? Math.Max(1, decimal.ToInt32(Math.Round(activity.VolumeValue, MidpointRounding.AwayFromZero)))
            : 1;

        return new ValidationTaskRow
        {
            Task = task,
            OtherTask = string.Equals(task, "Other task", StringComparison.OrdinalIgnoreCase)
                ? activity.OtherTask.Trim()
                : null,
            Frequency = FindConfiguredOption(activity.Frequency, ValidationFormViewModel.Frequencies),
            VolumePerDay = volume,
            // Time values must be entered by the reviewer. Do not copy or
            // synthesize duration, average, start, or end times from the
            // employee activity log.
            AverageMinutes = 0,
            AverageHours = 0,
            StartTime = null,
            EndTime = null,
            // These fields are deliberately left blank/zero for the reviewer to validate.
            TaskPercentage = 0,
            TeamPercentage = 0,
            LogMatch = string.Empty,
            Difference = string.Empty,
            WaitingCause = FindWaitingCause(activity.DelayCause),
            OtherCause = string.Equals(activity.DelayCause, "E", StringComparison.OrdinalIgnoreCase)
                ? activity.OtherDelayCause.Trim()
                : null,
            ReworkPercentage = 0,
            WorkMode = FindConfiguredOption(activity.WorkMode, ValidationFormViewModel.WorkModes),
            Basis = string.Empty
        };
    }

    private static string FindConfiguredOption(string value, IReadOnlyList<string> options)
    {
        var match = options.FirstOrDefault(option => string.Equals(option, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? options.FirstOrDefault() ?? string.Empty;
    }

    private static string FindWaitingCause(string value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        var match = ValidationFormViewModel.WaitingCauseOptions.FirstOrDefault(option =>
            string.Equals(option.Value, normalized, StringComparison.OrdinalIgnoreCase)
            || string.Equals(option.Label, normalized, StringComparison.OrdinalIgnoreCase));
        return match?.Value ?? ValidationFormViewModel.WaitingCauseOptions.FirstOrDefault()?.Value ?? string.Empty;
    }

    private static string BuildReport(ValidationFormViewModel model, string accountRole)
    {
        static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
        static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value!;
        static string Format(IFormattable value) => value.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;

        var roleLabel = accountRole == "Manager" ? "Manager" : "Supervisor";
        var generatedAt = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8))
            .ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture);
        var averageTaskPercentage = model.Rows.Count == 0 ? 0m : model.Rows.Average(row => row.TaskPercentage);
        var totalVolume = model.Rows.Sum(row => row.VolumePerDay);
        var totalAverageHours = model.Rows.Sum(row => row.AverageDecimalHours);
        var totalTaskDurationHours = model.Rows.Sum(row =>
            row.StartTime.HasValue && row.EndTime.HasValue
                ? (row.EndTime.Value.ToTimeSpan() - row.StartTime.Value.ToTimeSpan()).TotalHours
                : 0d);
        var averageTeamPercentage = model.Rows.Count == 0 ? 0m : model.Rows.Average(row => row.TeamPercentage);
        var averageReworkPercentage = model.Rows.Count == 0 ? 0m : model.Rows.Average(row => row.ReworkPercentage);

        var fields = new StringBuilder();
        void Field(string label, string? value) =>
            fields.Append("<div class=\"field\"><label>").Append(E(label)).Append("</label><p class=\"field-value\">")
                .Append(E(Display(value))).Append("</p></div>");
        Field("Manager/supervisor name", model.SupervisorName);
        Field("Department / team", model.Department);
        Field("Position / role", model.Position);
        Field("Team headcount (FTE)", Format(model.Headcount));
        Field("Employees included", model.EmployeeCount.ToString(CultureInfo.InvariantCulture));
        Field("Study date / period", model.StudyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        var rows = new StringBuilder();
        if (model.Rows.Count == 0)
        {
            rows.Append("<tr><td colspan=\"14\">No task rows were entered in this form.</td></tr>");
        }
        foreach (var row in model.Rows)
        {
            var taskDisplay = string.Equals(row.Task, "Other task", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(row.OtherTask)
                    ? row.OtherTask
                    : row.Task;
            rows.Append("<tr><td>").Append(E(Display(taskDisplay))).Append("</td><td>")
                .Append(E(Format(row.TaskPercentage))).Append("%</td><td>")
                .Append(E(Display(row.Frequency))).Append("</td><td>")
                .Append(E(Format(row.VolumePerDay))).Append("</td><td>")
                .Append(E(Format(row.AverageDecimalHours))).Append(" hours</td><td>")
                .Append(E(row.StartTime?.ToString("hh:mm tt", CultureInfo.InvariantCulture) ?? "—")).Append("</td><td>")
                .Append(E(row.EndTime?.ToString("hh:mm tt", CultureInfo.InvariantCulture) ?? "—")).Append("</td><td>")
                .Append(E(Format(row.TeamPercentage))).Append("%</td><td>")
                .Append(E(Display(row.LogMatch))).Append("</td><td>")
                .Append(E(Display(row.Difference))).Append("</td><td>")
                .Append(E(Display(row.WaitingCause)))
                .Append(row.WaitingCause == "Other (Specify)" ? ": " + E(row.OtherCause) : string.Empty)
                .Append("</td><td>").Append(E(Format(row.ReworkPercentage))).Append("%</td><td>")
                .Append(E(Display(row.WorkMode))).Append("</td><td>")
                .Append(E(Display(row.Basis))).Append("</td></tr>");
        }

        var questions = new StringBuilder();
        for (var index = 0; index < ValidationFormViewModel.Questions.Length; index++)
        {
            var response = index < model.Answers.Count ? model.Answers[index].Response : null;
            questions.Append("<div class=\"question-item\"><span class=\"question-number\">").Append(index + 1)
                .Append("</span><div class=\"question-content\"><label>")
                .Append(E(ValidationFormViewModel.Questions[index]))
                .Append("</label><p class=\"field-value field-value-multiline\">")
                .Append(E(Display(response))).Append("</p></div></div>");
        }

        var html = new StringBuilder("""
            <!doctype html>
            <html lang="en" data-theme="light">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>[[title]]</title>
              <link rel="stylesheet" href="/css/site.css">
              <link rel="stylesheet" href="/css/employee-form.css">
              <link rel="stylesheet" href="/css/role-theme.css">
            </head>
            <body>
            <main class="page-shell supervisor-print">
            <header class="hero panel">
              <div class="hero-mark" aria-hidden="true">SV</div>
              <div class="hero-copy">
                <p class="eyebrow">WORKFORCE REVIEW · VALIDATION</p>
                <h1>[[heading]]</h1>
                <p class="hero-description">Completed validation record · [[generated]]</p>
              </div>
              <div class="hero-side">
                <div class="m88-page-brand"><img class="m88-logo m88-logo-light" src="/images/m88_logo.png" alt="Madison88"></div>
              </div>
            </header>
            <section class="panel section-panel">
              <div class="section-heading"><span class="section-number">A</span><div><p class="eyebrow">REVIEW OWNER</p><h2>[[role]] Information</h2></div></div>
              <div class="field-grid">[[fields]]</div>
            </section>
            <section class="panel section-panel">
              <div class="section-heading"><span class="section-number">B</span><div><p class="eyebrow">ACTIVITY LOG REVIEW</p><h2>Role / process validation</h2></div></div>
              <div class="table-frame">
                <table class="task-table form-detail-table">
                  <thead><tr>
                    <th scope="col">Task / Process</th><th scope="col">Task Percentage</th><th scope="col">Frequency</th>
                    <th scope="col">Volume</th><th scope="col">Average Decimal Hours/Instance</th><th scope="col">Start Time</th>
                    <th scope="col">End Time</th><th scope="col">Percentage of Team Performing</th>
                    <th scope="col">Consistent with Employee Log</th><th scope="col">Difference / Remarks</th>
                    <th scope="col">Main Waiting Cause</th><th scope="col">Rework (Approx. % of Transactions)</th>
                    <th scope="col">Work Mode</th><th scope="col">Basis</th>
                  </tr></thead>
                  <tbody>[[rows]]</tbody>
                  <tfoot><tr>
                    <th scope="row">Totals / Averages</th><td>[[avgTask]]%</td><td>—</td><td>[[totalVolume]]</td>
                    <td>[[avgMinutes]] hours</td><td colspan="2">[[totalHours]] hours</td><td>[[avgTeam]]%</td>
                    <td>—</td><td>—</td><td>—</td><td>[[avgRework]]%</td><td colspan="2">—</td>
                  </tr></tfoot>
                </table>
              </div>
            </section>
            <section class="panel section-panel">
              <div class="section-heading"><span class="section-number section-c-number">C</span><div><p class="eyebrow">OBSERVATIONS</p><h2>Neutral validation questions</h2></div></div>
              <div class="question-list">[[questions]]</div>
            </section>
            <p class="print-note">Choose “Save as PDF” in the print dialog and turn off “Headers and footers”.</p>
            </main>
            <script>window.addEventListener('load',()=>window.print());</script>
            </body>
            </html>
            """);

        var reportTitle = $"TMS_{FileToken(model.Department)}_{FileToken(accountRole)}_{FileToken(Surname(model.SupervisorName))}_{SavedDateToken()}";
        return html.ToString()
            .Replace("[[title]]", E(reportTitle), StringComparison.Ordinal)
            .Replace("[[heading]]", E($"Time and Motion Study - {roleLabel} Validation Form"), StringComparison.Ordinal)
            .Replace("[[generated]]", E(generatedAt), StringComparison.Ordinal)
            .Replace("[[role]]", E(roleLabel), StringComparison.Ordinal)
            .Replace("[[fields]]", fields.ToString(), StringComparison.Ordinal)
            .Replace("[[rows]]", rows.ToString(), StringComparison.Ordinal)
            .Replace("[[avgTask]]", E(Format(averageTaskPercentage)), StringComparison.Ordinal)
            .Replace("[[totalVolume]]", E(Format(totalVolume)), StringComparison.Ordinal)
            .Replace("[[avgMinutes]]", E(Format(totalAverageHours)), StringComparison.Ordinal)
            .Replace("[[totalHours]]", E(totalTaskDurationHours.ToString("0.00", CultureInfo.InvariantCulture)), StringComparison.Ordinal)
            .Replace("[[avgTeam]]", E(Format(averageTeamPercentage)), StringComparison.Ordinal)
            .Replace("[[avgRework]]", E(Format(averageReworkPercentage)), StringComparison.Ordinal)
            .Replace("[[questions]]", questions.ToString(), StringComparison.Ordinal);
    }

    private static string FileToken(string value)
    {
        var token = System.Text.RegularExpressions.Regex.Replace(value.Trim(), "[^a-zA-Z0-9]+", "_").Trim('_');
        return string.IsNullOrWhiteSpace(token) ? "Unknown" : token;
    }

    private static string Surname(string value)
    {
        var surname = value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        return string.IsNullOrWhiteSpace(surname)
            ? "Unknown"
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(surname.ToLowerInvariant());
    }

    private static string SavedDateToken() => DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private bool ShouldRecordDraftAudit(Guid userId)
    {
        if (!Request.Headers.TryGetValue("X-Draft-Audit", out var header)
            || !string.Equals(header.ToString(), "idle", StringComparison.OrdinalIgnoreCase))
            return false;

        var now = DateTimeOffset.UtcNow;
        lock (DraftAuditGate)
        {
            if (LastDraftAuditAt.TryGetValue(userId, out var lastAudit)
                && now - lastAudit < DraftAuditIdleWindow)
                return false;

            LastDraftAuditAt[userId] = now;
            return true;
        }
    }

    private Task AuditAsync(
        string category,
        string action,
        string entityType = "",
        string? entityId = null,
        string details = "",
        string? department = null,
        bool succeeded = true)
    {
        Guid? userId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsedUserId)
            ? parsedUserId
            : null;
        var auditDepartment = department
            ?? User.FindFirstValue("department")
            ?? User.FindFirstValue("profile_department")
            ?? string.Empty;
        return _audit.RecordAsync(new AuditLogEvent(
            userId,
            User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
            User.FindFirstValue("account_type") ?? string.Empty,
            auditDepartment,
            category,
            action,
            entityType,
            entityId,
            details,
            succeeded), HttpContext);
    }

    private bool GetIdentity(out Guid userId, out string accessToken)
    {
        accessToken = User.FindFirstValue("supabase_access_token") ?? string.Empty;
        return Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId) && !string.IsNullOrWhiteSpace(accessToken);
    }

    private bool IsEmployeeAccount() => User.FindFirstValue("account_type") == "Employee";

    private bool IsSupervisorAccount() => User.FindFirstValue("account_type") is "Supervisor" or "Manager";
    private bool IsAdminAccount() => User.FindFirstValue("account_type") == "Admin";
    private string ReportAccountRole() => User.FindFirstValue("account_type") is "Manager" ? "Manager" : "Supervisor";
    private bool IsCurrentIsolatedTestAccount() =>
        AccountPrivacyPolicy.IsIsolatedTestEmail(User.FindFirstValue(ClaimTypes.Email));

    private async Task<bool> IsIsolatedTestOwnerAsync(Guid userId, CancellationToken cancellationToken)
    {
        var emails = await _auth.GetEmailsByUserIdsAsync([userId], cancellationToken);
        return emails.TryGetValue(userId, out var email)
            && AccountPrivacyPolicy.IsIsolatedTestEmail(email);
    }

    private string GetAssignedFormDepartment()
    {
        var profileDepartment = FormDepartmentDataNormalizer.NormalizeLabel(
            User.FindFirstValue("profile_department"));
        if (profileDepartment is not null && ValidationFormViewModel.DepartmentRoles.ContainsKey(profileDepartment))
            return profileDepartment;

        var trustedDepartment = FormDepartmentDataNormalizer.NormalizeLabel(
            User.FindFirstValue("department"));
        return trustedDepartment is not null && ValidationFormViewModel.DepartmentRoles.ContainsKey(trustedDepartment)
            ? trustedDepartment
            : string.Empty;
    }

    private async Task<IReadOnlyList<EmployeeSubmission>> ListEmployeeSubmissionsForDepartmentAsync(
        string department,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(department))
            throw new InvalidOperationException("An assigned department is required to read employee responses.");

        var submissions = await _submissions.ListEmployeeSubmissionsByDepartmentAsync(department, cancellationToken);
        if (!IsCurrentIsolatedTestAccount())
        {
            var emails = await _auth.GetEmailsByUserIdsAsync(
                submissions.Select(record => record.UserId).Distinct().ToArray(),
                cancellationToken);
            var isolatedOwnerIds = emails
                .Where(entry => AccountPrivacyPolicy.IsIsolatedTestEmail(entry.Value))
                .Select(entry => entry.Key)
                .ToHashSet();
            submissions = submissions
                .Where(record => !isolatedOwnerIds.Contains(record.UserId))
                .ToArray();
        }
        return submissions
            .Where(record => string.Equals(record.Department, department, StringComparison.Ordinal))
            .ToArray();
    }

    private static bool TrySetEmployeeDepartment(JsonElement formData, string department, out JsonElement assignedFormData)
    {
        assignedFormData = default;
        if (JsonNode.Parse(formData.GetRawText()) is not JsonObject root
            || root["fields"] is not JsonObject fields)
            return false;

        fields["departmentTeam"] = department;
        using var document = JsonDocument.Parse(root.ToJsonString());
        assignedFormData = document.RootElement.Clone();
        return true;
    }

    private static EmployeeFormDataViewModel DeserializeEmployeeForm(JsonElement formData) =>
        formData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? new EmployeeFormDataViewModel()
            : formData.Deserialize<EmployeeFormDataViewModel>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new EmployeeFormDataViewModel();

    private static string EmployeeDisplayName(EmployeeFormDataViewModel form, string fallback)
    {
        var name = string.IsNullOrWhiteSpace(form.Fields.EmployeeName)
            ? string.Join(' ', new[] { form.Fields.EmployeeFirstName, form.Fields.EmployeeLastName }
                .Where(value => !string.IsNullOrWhiteSpace(value)))
            : form.Fields.EmployeeName;
        return string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
    }

    private static DateOnly? ParseStudyDate(string value) =>
        DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static EmployeeDepartmentFormRecordViewModel ToDepartmentFormRecord(
        EmployeeSubmission record,
        IReadOnlyDictionary<Guid, string> emails) =>
        new()
        {
            Id = record.Id,
            UserId = record.UserId,
            Email = emails.GetValueOrDefault(record.UserId, string.Empty),
            EmployeeName = record.EmployeeName,
            Department = record.Department,
            Position = record.Position,
            StudyDate = record.StudyDate,
            CreatedAt = record.CreatedAt,
            FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? "{}"
                : record.FormData.GetRawText()
        };

    private static IReadOnlyList<EmployeeResponseSheetViewModel> BuildEmployeeResponseSheets(
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records)
    {
        var employees = records
            .GroupBy(record => record.UserId)
            .Select(group =>
            {
                var name = group.OrderByDescending(record => record.CreatedAt)
                    .Select(record => (record.EmployeeName ?? string.Empty).Trim())
                    .FirstOrDefault(employeeName => !string.IsNullOrWhiteSpace(employeeName));
                name = string.IsNullOrWhiteSpace(name)
                    ? group.Select(record => (record.Email ?? string.Empty).Trim()).FirstOrDefault(email => !string.IsNullOrWhiteSpace(email))
                        ?? $"Employee {group.Key.ToString("N")[..8]}"
                    : name;
                var nameParts = SplitEmployeeName(name);
                return new EmployeeNameParts(group.Key, name, nameParts.Surname, nameParts.GivenNames);
            })
            .OrderBy(employee => employee.Surname, StringComparer.OrdinalIgnoreCase)
            .ThenBy(employee => employee.GivenNames, StringComparer.OrdinalIgnoreCase)
            .ThenBy(employee => employee.UserId)
            .ToArray();

        var assignedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "All Responses" };
        var sheets = new List<EmployeeResponseSheetViewModel>(employees.Length);
        foreach (var surnameGroup in employees.GroupBy(employee => employee.Surname, StringComparer.OrdinalIgnoreCase))
        {
            var sameSurname = surnameGroup.ToArray();
            foreach (var employee in sameSurname)
            {
                var firstInitial = GetInitials(employee.GivenNames, 1);
                var requestedName = sameSurname.Length == 1
                    ? employee.Surname
                    : $"{employee.Surname}_{firstInitial}";
                if (sameSurname.Length > 1)
                {
                    var sameInitial = sameSurname
                        .Where(other => GetInitials(other.GivenNames, 1).Equals(firstInitial, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (sameInitial.Length > 1)
                    {
                        var initials = GetInitials(employee.GivenNames, int.MaxValue);
                        requestedName = $"{employee.Surname}_{initials}";
                        if (sameInitial.Count(other => GetInitials(other.GivenNames, int.MaxValue).Equals(initials, StringComparison.OrdinalIgnoreCase)) > 1)
                            requestedName = $"{requestedName}_{employee.UserId.ToString("N")[..6]}";
                    }
                }

                var sheetName = SanitizeEmployeeSheetName(requestedName);
                if (!assignedNames.Add(sheetName))
                {
                    var baseName = sheetName;
                    var userId = employee.UserId.ToString("N");
                    for (var identifierLength = 6; ; identifierLength = Math.Min(identifierLength + 2, userId.Length))
                    {
                        var suffix = $"_{userId[..identifierLength]}";
                        sheetName = $"{baseName[..Math.Min(baseName.Length, 31 - suffix.Length)]}{suffix}";
                        if (assignedNames.Add(sheetName))
                            break;
                        if (identifierLength == userId.Length)
                            throw new InvalidOperationException("Employee response sheet names could not be made unique.");
                    }
                }
                sheets.Add(new EmployeeResponseSheetViewModel
                {
                    UserId = employee.UserId,
                    EmployeeName = employee.Name,
                    SheetName = sheetName
                });
            }
        }

        return sheets;
    }

    private static string SanitizeEmployeeSheetName(string name)
    {
        var safeName = new string(name
            .Where(character => character is not '[' and not ']' and not ':' and not '*' and not '?' and not '/' and not '\\')
            .ToArray()).Trim('\'');
        return string.IsNullOrWhiteSpace(safeName)
            ? "Employee"
            : safeName[..Math.Min(safeName.Length, 31)];
    }

    private static JsonElement BuildEmployeeSectionAPrefill(
        EmployeeSubmission submission,
        IReadOnlyList<AdminCustomFieldDefinition> customFieldDefinitions)
    {
        EmployeeFormDataViewModel form;
        try
        {
            form = submission.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                ? new EmployeeFormDataViewModel()
                : submission.FormData.Deserialize<EmployeeFormDataViewModel>(
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? new EmployeeFormDataViewModel();
        }
        catch (JsonException)
        {
            form = new EmployeeFormDataViewModel();
        }
        var employeeName = string.IsNullOrWhiteSpace(form.Fields.EmployeeName)
            ? submission.EmployeeName
            : form.Fields.EmployeeName;
        var nameParts = SplitEmployeeName(employeeName);
        var sectionACustomFields = customFieldDefinitions
            .Where(field => string.Equals(field.Section, "A", StringComparison.OrdinalIgnoreCase))
            .Where(field => form.CustomFields.ContainsKey(field.Key))
            .ToDictionary(field => field.Key, field => form.CustomFields[field.Key], StringComparer.OrdinalIgnoreCase);

        return JsonSerializer.SerializeToElement(new
        {
            fields = new
            {
                employeeName,
                employeeFirstName = string.IsNullOrWhiteSpace(form.Fields.EmployeeFirstName)
                    ? nameParts.GivenNames
                    : form.Fields.EmployeeFirstName,
                employeeLastName = string.IsNullOrWhiteSpace(form.Fields.EmployeeLastName)
                    ? nameParts.Surname
                    : form.Fields.EmployeeLastName,
                departmentTeam = submission.Department,
                positionRole = string.IsNullOrWhiteSpace(form.Fields.PositionRole)
                    ? submission.Position
                    : form.Fields.PositionRole,
                immediateSupervisor = form.Fields.ImmediateSupervisor,
                studyDate = string.Empty,
                totalWorkingHours = string.Empty
            },
            customFields = sectionACustomFields
        });
    }

    private static (string Surname, string GivenNames) SplitEmployeeName(string name)
    {
        var commaIndex = name.IndexOf(',');
        if (commaIndex >= 0)
        {
            var surname = name[..commaIndex].Trim();
            var givenNames = name[(commaIndex + 1)..].Trim();
            return (string.IsNullOrWhiteSpace(surname) ? name.Trim() : surname, givenNames);
        }

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 1
            ? (parts[^1], string.Join(' ', parts[..^1]))
            : (name.Trim(), string.Empty);
    }

    private static string GetInitials(string givenNames, int count)
    {
        var initials = string.Concat(givenNames
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => char.ToUpperInvariant(part[0])));
        return initials.Length == 0 ? "?" : initials[..Math.Min(count, initials.Length)];
    }

    private sealed record EmployeeNameParts(Guid UserId, string Name, string Surname, string GivenNames);

    private static bool TryGetEmployeeSummary(JsonElement formData, out string employeeName, out string department, out string position, out DateOnly? studyDate)
    {
        employeeName = string.Empty;
        department = string.Empty;
        position = string.Empty;
        studyDate = null;
        if (!formData.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object) return false;

        static string ReadText(JsonElement source, string name) =>
            source.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
                ? property.GetString()?.Trim() ?? string.Empty
                : string.Empty;

        var firstName = ReadText(fields, "employeeFirstName");
        var lastName = ReadText(fields, "employeeLastName");
        employeeName = ReadText(fields, "employeeName");
        if (string.IsNullOrWhiteSpace(employeeName))
            employeeName = string.Join(' ', new[] { firstName, lastName }.Where(value => value.Length > 0));
        department = ReadText(fields, "departmentTeam");
        position = ReadText(fields, "positionRole");
        var immediateSupervisor = ReadText(fields, "immediateSupervisor");
        var workingHoursText = ReadText(fields, "totalWorkingHours");
        var dateText = ReadText(fields, "studyDate");
        if (!DateOnly.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate)) return false;
        studyDate = parsedDate;
        if (string.IsNullOrWhiteSpace(employeeName) || string.IsNullOrWhiteSpace(department) || string.IsNullOrWhiteSpace(position)
            || string.IsNullOrWhiteSpace(immediateSupervisor)
            || !decimal.TryParse(workingHoursText, NumberStyles.Number, CultureInfo.InvariantCulture, out var workingHours)
            || workingHours is < 8 or > 12) return false;
        if (!ValidationFormViewModel.DepartmentRoles.TryGetValue(department, out var validPositions) || !validPositions.Contains(position, StringComparer.Ordinal)) return false;
        if (!formData.TryGetProperty("activities", out var activities) || activities.ValueKind != JsonValueKind.Array || activities.GetArrayLength() == 0) return false;
        foreach (var activity in activities.EnumerateArray())
        {
            if (activity.ValueKind != JsonValueKind.Object) return false;
            foreach (var required in new[] { "task", "startTime", "endTime", "frequency", "volume", "waitingHours", "delayCause", "systemUsed", "workMode" })
                if (string.IsNullOrWhiteSpace(ReadText(activity, required))) return false;
            if (!TimeOnly.TryParse(ReadText(activity, "startTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || !TimeOnly.TryParse(ReadText(activity, "endTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || !decimal.TryParse(ReadText(activity, "volume"), NumberStyles.Number, CultureInfo.InvariantCulture, out var volume) || volume < 0
                || !decimal.TryParse(ReadText(activity, "waitingHours"), NumberStyles.Number, CultureInfo.InvariantCulture, out var waitingHoursValue) || waitingHoursValue < 0)
                return false;
            if (ReadText(activity, "task") == "Other task" && string.IsNullOrWhiteSpace(ReadText(activity, "otherTask"))) return false;
        }
        if (!formData.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Array || answers.GetArrayLength() != 7) return false;
        return answers.EnumerateArray().All(answer => answer.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(answer.GetString()));
    }
}
