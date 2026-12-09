using System.Net;
using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using Microsoft.AspNetCore.RateLimiting;
using SupervisorValidation.Models;
using SupervisorValidation.Services;

namespace SupervisorValidation.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;
    private readonly IValidationSubmissionService _submissions;
    private readonly ISupabaseAuthService _auth;
    private readonly IAuditLogService _audit;

    public HomeController(
        ILogger<HomeController> logger,
        IValidationSubmissionService submissions,
        ISupabaseAuthService auth,
        IAuditLogService audit)
    {
        _logger = logger;
        _submissions = submissions;
        _auth = auth;
        _audit = audit;
    }

    [AllowAnonymous]
    [HttpGet("/")]
    public IActionResult Root() => RedirectToRoute("LoginPage");

    [Authorize(Policy = "SupervisorOnly")]
    [HttpGet("/madison88-tms-supervisorform", Name = "SupervisorFormPage")]
    [HttpGet("/madison88-tms-managerform", Name = "ManagerFormPage")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken, [FromQuery] bool newForm = false)
    {
        var model = new ValidationFormViewModel();
        if (!newForm && GetIdentity(out var userId, out var accessToken))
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
        ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        var accountType = User.FindFirstValue("account_type");
        ViewData["AccountType"] = accountType;
        ViewData["FormRouteName"] = accountType == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
        return View(model);
    }

    [Authorize(Policy = "EmployeeOnly")]
    [HttpGet("/madison88-tms-employeeform", Name = "EmployeeFormPage")]
    public async Task<IActionResult> Employee(CancellationToken cancellationToken, [FromQuery] bool newForm = false)
    {
        ViewData["EmployeeUserId"] = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        ViewData["EmployeeAccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
        ViewData["EmployeeProfileDepartment"] = User.FindFirstValue("profile_department") ?? string.Empty;
        var draft = JsonSerializer.SerializeToElement<object?>(null);
        if (!newForm && GetIdentity(out var userId, out var accessToken))
        {
            try
            {
                draft = await _submissions.GetDraftDataAsync(userId, accessToken, cancellationToken) ?? draft;
            }
            catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
            {
                _logger.LogWarning(exception, "Could not load the signed-in employee's workday draft.");
                ViewData["EmployeeDraftError"] = "Your saved draft could not be loaded. You can keep editing and it will be saved again.";
            }
        }
        ViewData["EmployeeDraft"] = draft;
        await AuditAsync("Employee Forms", "Opened employee form", "Form");
        return View();
    }

    [Authorize]
    [HttpGet("/madison88-tms-myforms", Name = "MyFormsPage")]
    public async Task<IActionResult> MyForms(CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        ViewData["AccountType"] = User.FindFirstValue("account_type") ?? "Account";
        ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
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
                    FormDataJson = record.FormData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : record.FormData.GetRawText()
                }));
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
        await AuditAsync("Employee Forms", "Viewed my forms", "Form", null, $"{records.Count} form record(s) listed.");
        return View(records);
    }

    [Authorize(Policy = "EmployeeFormsAccess")]
    [HttpGet("/madison88-tms-employeeforms", Name = "EmployeeFormsPage")]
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
            await AuditAsync("Employee Forms", "Viewed department employee forms", "Department", department,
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
    [HttpGet("/madison88-tms-employeeforms-pdf", Name = "EmployeeFormsPdfPage")]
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
            await AuditAsync("Employee Forms", "Opened department PDF report", "Department", department,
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
    [HttpGet("/madison88-tms-employeeforms-excel", Name = "EmployeeFormsExcelPage")]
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

            await AuditAsync("Exports", "Exported department employee forms to Excel", "Department", department,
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

    [HttpPost("/madison88-tms-exportforms-excel", Name = "FormsExcelExport")]
    [Authorize]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> ExportFormsExcel([FromBody] FormExcelExportRequest? request)
    {
        if (!IsEmployeeAccount() && !IsSupervisorAccount()) return Forbid();
        if (request?.Rows is not { Count: >= 1 and <= 10_000 } rows
            || rows.Any(row => row is null || row.Count is < 1 or > 250 || row.Any(cell => cell is { Length: > 32_767 }))
            || rows.Sum(row => (long)row.Count) > 500_000
            || rows.Sum(row => row.Sum(cell => (long)(cell?.Length ?? 0))) > 5_000_000)
            return BadRequest(new { message = "The Excel export contains too much data to process." });

        await AuditAsync("Exports", "Exported my forms to Excel", "Form", null, $"{rows.Count} row(s) exported.");
        var bytes = ExcelWorkbookBuilder.CreateWorkbook([new ExcelWorksheetExport("My Forms", rows)]);
        var fileName = $"MyForms_{DateTimeOffset.UtcNow:yyyyMMdd}.xlsx";
        return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
    }

    [Authorize]
    [HttpGet("/madison88-tms-formdetails/{id:guid}", Name = "FormDetailsPage")]
    public async Task<IActionResult> FormDetails(Guid id, CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        await AuditAsync("Employee Forms", "Opened form details", "Form", id.ToString(), "Requested a completed form.");
        try
        {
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
    [HttpGet("/madison88-tms-editform/{id:guid}", Name = "EditFormPage")]
    public async Task<IActionResult> EditForm(Guid id, CancellationToken cancellationToken)
    {
        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();
        await AuditAsync("Employee Forms", "Opened form for editing", "Form", id.ToString(), "Requested an editable form.");
        try
        {
            if (IsEmployeeAccount())
            {
                var record = await _submissions.GetEmployeeSubmissionAsync(userId, id, accessToken, cancellationToken);
                if (record is null) return NotFound();
                ViewData["EmployeeDraft"] = record.FormData;
                ViewData["EmployeeSubmissionId"] = record.Id;
                ViewData["EmployeeAccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
                ViewData["EmployeeProfileDepartment"] = User.FindFirstValue("profile_department") ?? string.Empty;
                return View("Employee");
            }
            if (IsSupervisorAccount())
            {
                var record = await _submissions.GetSupervisorSubmissionAsync(userId, id, accessToken, cancellationToken);
                if (record is null) return NotFound();
                var model = record.FormData.Deserialize<ValidationFormViewModel>() ?? new ValidationFormViewModel();
                model.SubmissionId = record.Id;
                model.Department = GetAssignedFormDepartment();
                ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
                ViewData["AccountType"] = User.FindFirstValue("account_type");
                ViewData["FormRouteName"] = User.FindFirstValue("account_type") == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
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

    [HttpPost("/madison88-tms-deleteform/{id:guid}", Name = "DeleteFormPage")]
    [Authorize]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("form-actions")]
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
            await AuditAsync("Employee Forms", "Deleted form", "Form", id.ToString(), "A completed form was deleted.");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or JsonException)
        {
            _logger.LogError(exception, "Could not delete a completed form.");
            TempData["FormError"] = "The form could not be deleted. Check the database setup and try again.";
        }
        return RedirectToRoute("MyFormsPage");
    }

    [HttpPost("/madison88-tms-employeeform/draft", Name = "EmployeeDraftSave")]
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

        try
        {
            await _submissions.SaveDraftDataAsync(userId, assignedFormData, accessToken, cancellationToken);
            await AuditAsync("Employee Forms", "Saved employee form draft", "Draft", null, "Workday draft saved.");
            return NoContent();
        }
        catch (SupabaseRestException exception)
        {
            _logger.LogError("Supabase rejected employee draft save with HTTP {StatusCode}: {ResponseBody}", (int)exception.SupabaseStatusCode, exception.ResponseBody);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(exception, "Could not save the signed-in employee's workday draft.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpPost("/madison88-tms-employeeform/submit", Name = "EmployeeSubmissionSave")]
    [Authorize(Policy = "EmployeeOnly")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("form-actions")]
    public async Task<IActionResult> SaveEmployeeSubmission([FromBody] JsonElement formData, Guid? id, CancellationToken cancellationToken)
    {
        if (formData.ValueKind != JsonValueKind.Object || !GetIdentity(out var userId, out var accessToken))
            return BadRequest(new { message = "The form data could not be read." });

        var department = GetAssignedFormDepartment();
        if (string.IsNullOrWhiteSpace(department))
            return BadRequest(new { message = "Your account does not have a valid assigned department. Contact an administrator." });
        if (!TrySetEmployeeDepartment(formData, department, out var assignedFormData))
            return BadRequest(new { message = "The form data could not be read." });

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

            if (!id.HasValue)
            {
                try
                {
                    await _submissions.DeleteDraftAsync(userId, accessToken, cancellationToken);
                }
                catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
                {
                    _logger.LogWarning(exception, "The employee form was saved, but its draft could not be removed.");
                }
            }
            await AuditAsync("Employee Forms", id.HasValue ? "Updated employee form" : "Submitted employee form",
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

    [HttpPost("/madison88-tms-supervisorform/draft", Name = "SupervisorDraftSave")]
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
            return NoContent();
        }
        catch (SupabaseRestException exception)
        {
            _logger.LogError("Supabase rejected draft save with HTTP {StatusCode}: {ResponseBody}", (int)exception.SupabaseStatusCode, exception.ResponseBody);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            _logger.LogError(exception, "Could not save the signed-in user's draft to Supabase.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpPost("/madison88-tms-supervisorform")]
    [HttpPost("/madison88-tms-managerform")]
    [Authorize(Policy = "SupervisorOnly")]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("form-actions")]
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

        if (!ModelState.IsValid)
        {
            ViewData["AccountEmail"] = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty;
            ViewData["AccountType"] = User.FindFirstValue("account_type");
            ViewData["FormRouteName"] = User.FindFirstValue("account_type") == "Manager" ? "ManagerFormPage" : "SupervisorFormPage";
            return View("Index", model);
        }

        if (!GetIdentity(out var userId, out var accessToken)) return Challenge();

        var submission = new ValidationSubmission
        {
            Id = isEditSave ? model.SubmissionId!.Value : Guid.NewGuid(),
            UserId = userId,
            SupervisorName = model.SupervisorName,
            Department = department,
            Position = model.Position,
            Headcount = model.Headcount,
            EmployeeCount = model.EmployeeCount,
            StudyDate = model.StudyDate is { } studyDate ? DateOnly.FromDateTime(studyDate) : null,
            FormData = JsonSerializer.SerializeToElement(model)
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
            await AuditAsync("Supervisor Forms", saveMode == "submit" ? "Updated validation form" : "Saved validation form",
                "Form", model.SubmissionId?.ToString(), $"{model.SupervisorName} saved the validation form for {model.Department}.");
            return RedirectToRoute("MyFormsPage");
        }

        if (saveMode == "submit")
        {
            TempData["FormNotice"] = "Your manager/supervisor form was submitted and saved to your account.";
            await AuditAsync("Supervisor Forms", "Submitted validation form",
                "Form", model.SubmissionId?.ToString(), $"{model.SupervisorName} submitted the validation form for {model.Department}.");
            return RedirectToRoute("MyFormsPage");
        }

        var accountRole = ReportAccountRole();
        var html = BuildReport(model, accountRole);
        var fileName = $"TMS_{FileToken(model.Department)}_{FileToken(accountRole)}_{FileToken(Surname(model.SupervisorName))}_{SavedDateToken()}.html";
        Response.Headers.ContentDisposition = $"inline; filename=\"{fileName}\"";
        return Content(html, "text/html; charset=utf-8");
    }

    [HttpGet("/madison88-tms-privacy", Name = "PrivacyPage")]
    public IActionResult Privacy()
    {
        return View();
    }

    private static string BuildReport(ValidationFormViewModel model, string accountRole)
    {
        static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

        var html = new StringBuilder("""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Supervisor Validation Report</title>
              <style>
                @page{size:legal landscape;margin:12mm}
                body{font:15px/1.5 "Segoe UI",Arial,sans-serif;color:#203044;background:#f2f5f9;margin:0;padding:32px}
                main{max-width:1100px;margin:auto;background:#fff;padding:32px;border-radius:14px}
                .brand{display:block;width:min(210px,52vw);height:auto;margin:0 auto 18px}
                h1,h2{color:#163d63}h1{margin:0 0 8px}h2{margin-top:28px;border-bottom:1px solid #dbe4ed;padding-bottom:8px}
                .meta{display:grid;grid-template-columns:repeat(auto-fit,minmax(210px,1fr));gap:12px}
                .meta div,.answer{background:#f5f8fb;border:1px solid #e1e8f0;border-radius:8px;padding:12px}
                .label{display:block;color:#536a82;font-size:12px;font-weight:700;text-transform:uppercase}
                table{border-collapse:collapse;width:100%;font-size:12px}th,td{border:1px solid #dbe4ed;padding:8px;text-align:left;vertical-align:top}
                th{background:#e9f0f7}pre{white-space:pre-wrap;font:inherit;margin:6px 0 0}@media print{body{background:#fff;padding:0}main{padding:0}.print-note{display:none}}
              </style>
            </head>
            <body><main>
            <img class="brand" src="/images/m88_logo.png" alt="Madison88">
            <h1>Time and Motion Study - @(accountRole == "Manager" ? "Manager Validation Form" : "Supervisor Validation Form")</h1>
            <h2>A. Manager/Supervisor Information</h2>
            <div class="meta">
            """);

        void Meta(string label, string? value) =>
            html.Append("<div><span class=\"label\">").Append(E(label)).Append("</span>")
                .Append(E(value)).Append("</div>");

        Meta("Manager/Supervisor", model.SupervisorName);
        Meta("Department / Team", model.Department);
        Meta("Position / Role", model.Position);
        Meta("Team headcount (FTE)", model.Headcount.ToString("0.##"));
        Meta("Employees included", model.EmployeeCount.ToString());
        Meta("Study date", model.StudyDate?.ToString("yyyy-MM-dd"));
        html.Append("</div><h2>B. Role / Process Validation</h2>");
        var averageTaskPercentage = model.Rows.Count == 0 ? 0m : model.Rows.Average(row => row.TaskPercentage);
        var totalVolume = model.Rows.Sum(row => row.VolumePerDay);
        var totalAverageMinutes = model.Rows.Sum(row => row.AverageMinutes);
        var totalTaskDurationMinutes = model.Rows.Sum(row =>
            row.StartTime.HasValue && row.EndTime.HasValue
                ? (row.EndTime.Value.ToTimeSpan() - row.StartTime.Value.ToTimeSpan()).TotalMinutes
                : 0d);
        var totalTaskDurationHours = totalTaskDurationMinutes / 60;
        var averageTeamPercentage = model.Rows.Count == 0 ? 0m : model.Rows.Average(row => row.TeamPercentage);
        var averageReworkPercentage = model.Rows.Count == 0 ? 0m : model.Rows.Average(row => row.ReworkPercentage);
        html.Append("""
            <table><thead><tr><th>Task / Process</th><th>Task Percentage</th><th>Frequency</th>
            <th>Volume</th><th>Average Minutes/Instance</th><th>Start Time</th><th>End Time</th>
            <th>Percentage of Team Performing</th><th>Consistent with Employee Log</th><th>Difference / Remarks</th><th>Main Waiting Cause</th>
            <th>Rework (Approx. % of Transactions)</th><th>Work Mode</th><th>Basis</th></tr></thead><tbody>
            """);

        foreach (var row in model.Rows)
        {
            html.Append("<tr><td>").Append(E(row.Task == "Other task" ? row.OtherTask : row.Task)).Append("</td><td>").Append(E(row.TaskPercentage.ToString("0.##"))).Append("%</td><td>")
                .Append(E(row.Frequency)).Append("</td><td>").Append(E(row.VolumePerDay.ToString())).Append("</td><td>")
                .Append(E(row.AverageMinutes.ToString(CultureInfo.InvariantCulture))).Append("</td><td>")
                .Append(E(row.StartTime?.ToString("hh:mm tt", CultureInfo.InvariantCulture))).Append("</td><td>")
                .Append(E(row.EndTime?.ToString("hh:mm tt", CultureInfo.InvariantCulture))).Append("</td><td>")
                .Append(E(row.TeamPercentage.ToString("0.##"))).Append("%</td><td>").Append(E(row.LogMatch)).Append("</td><td>")
                .Append(E(row.Difference)).Append("</td><td>").Append(E(row.WaitingCause))
                .Append(row.WaitingCause == "Other (Specify)" ? ": " + E(row.OtherCause) : string.Empty)
                .Append("</td><td>").Append(E(row.ReworkPercentage.ToString("0.##"))).Append("%</td><td>")
                .Append(E(row.WorkMode)).Append("</td><td>").Append(E(row.Basis)).Append("</td></tr>");
        }

        html.Append("</tbody><tfoot><tr><th>Totals / Averages</th><td>")
            .Append(E(averageTaskPercentage.ToString("0.##", CultureInfo.InvariantCulture))).Append("%</td><td>—</td><td>")
            .Append(E(totalVolume.ToString(CultureInfo.InvariantCulture))).Append("</td><td>")
            .Append(E(totalAverageMinutes.ToString(CultureInfo.InvariantCulture))).Append(" min (")
            .Append((totalAverageMinutes / 60m).ToString("0.00", CultureInfo.InvariantCulture)).Append(" hours)</td><td colspan=\"2\">")
            .Append(totalTaskDurationHours.ToString("0.00", CultureInfo.InvariantCulture)).Append(" hours</td><td>")
            .Append(E(averageTeamPercentage.ToString("0.##", CultureInfo.InvariantCulture))).Append("%</td><td>—</td><td>—</td><td>—</td><td>")
            .Append(E(averageReworkPercentage.ToString("0.##", CultureInfo.InvariantCulture))).Append("%</td><td colspan=\"2\">—</td></tr></tfoot></table>")
            .Append("<h2>C. End-of-Day Questions</h2>");
        for (var index = 0; index < ValidationFormViewModel.Questions.Length; index++)
        {
            html.Append("<div class=\"answer\"><strong>").Append(index + 1).Append(". ")
                .Append(E(ValidationFormViewModel.Questions[index])).Append("</strong><pre>")
                .Append(E(model.Answers[index].Response)).Append("</pre></div>");
        }

        html.Append("</main><p class=\"print-note\">Choose Save as PDF in the print dialog to save a PDF copy.</p>");
        html.Append("<script>window.addEventListener('load',()=>window.print());</script></body></html>");
        var reportTitle = $"TMS_{FileToken(model.Department)}_{FileToken(accountRole)}_{FileToken(Surname(model.SupervisorName))}_{SavedDateToken()}";
        return html.ToString().Replace("<title>Supervisor Validation Report</title>", $"<title>{E(reportTitle)}</title>", StringComparison.Ordinal);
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
    private string ReportAccountRole() => User.FindFirstValue("account_type") is "Manager" ? "Manager" : "Supervisor";

    private string GetAssignedFormDepartment()
    {
        var profileDepartment = User.FindFirstValue("profile_department");
        if (profileDepartment is not null && ValidationFormViewModel.DepartmentRoles.ContainsKey(profileDepartment))
            return profileDepartment;

        var trustedDepartment = User.FindFirstValue("department");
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

        employeeName = ReadText(fields, "employeeName");
        department = ReadText(fields, "departmentTeam");
        position = ReadText(fields, "positionRole");
        var immediateSupervisor = ReadText(fields, "immediateSupervisor");
        var workingHoursText = ReadText(fields, "totalWorkingHours");
        var dateText = ReadText(fields, "studyDate");
        if (!DateOnly.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate)) return false;
        studyDate = parsedDate;
        if (string.IsNullOrWhiteSpace(employeeName) || string.IsNullOrWhiteSpace(department) || string.IsNullOrWhiteSpace(position)
            || string.IsNullOrWhiteSpace(immediateSupervisor)
            || !int.TryParse(workingHoursText, NumberStyles.None, CultureInfo.InvariantCulture, out var workingHours)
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
