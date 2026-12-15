using System.Text.Json;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public interface IAdminSettingsStore
{
    bool IsAvailable { get; }
    bool HasPersistedSettings { get; }
    string? StorageWarning { get; }
    Task<AdminSettingsDocument> GetAsync(CancellationToken cancellationToken = default);
    Task<(bool Saved, string? Warning)> SaveAsync(AdminSettingsDocument settings, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists administrator-controlled configuration in the application data folder.
/// The settings document is deliberately separate from secrets and authentication data.
/// </summary>
public sealed class AdminSettingsStore(IHostEnvironment environment, ILogger<AdminSettingsStore> logger) : IAdminSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _filePath = Path.Combine(environment.ContentRootPath, "App_Data", "admin-settings.json");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AdminSettingsDocument? _cached;
    private string? _storageWarning;
    private bool _hasPersistedSettings;

    public bool IsAvailable => _cached is not null;
    public bool HasPersistedSettings => _hasPersistedSettings;
    public string? StorageWarning => _storageWarning;

    public async Task<AdminSettingsDocument> GetAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_cached is not null) return _cached;

            var settings = AdminSettingsDocument.CreateDefault();
            try
            {
                if (File.Exists(_filePath))
                {
                    await using var stream = File.OpenRead(_filePath);
                    settings = await JsonSerializer.DeserializeAsync<AdminSettingsDocument>(stream, JsonOptions, cancellationToken)
                        ?? settings;
                    _hasPersistedSettings = true;
                }
                _storageWarning = null;
            }
            catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
            {
                _storageWarning = "Saved settings could not be read. The built-in defaults are being used until the file is repaired.";
                logger.LogWarning(exception, "Administrator settings could not be loaded from {Path}.", _filePath);
            }

            settings = Normalize(settings);
            ValidationFormViewModel.ApplySettings(settings);
            EmployeeFormDataViewModel.ApplySettings(settings);
            _cached = settings;
            return settings;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(bool Saved, string? Warning)> SaveAsync(
        AdminSettingsDocument settings,
        CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(settings);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (string.IsNullOrWhiteSpace(directory))
                return (false, "The settings storage path is invalid.");

            Directory.CreateDirectory(directory);
            var temporaryPath = _filePath + ".tmp";
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(stream, normalized, JsonOptions, cancellationToken);
            }

            File.Move(temporaryPath, _filePath, true);
            _cached = normalized;
            _hasPersistedSettings = true;
            _storageWarning = null;
            ValidationFormViewModel.ApplySettings(normalized);
            EmployeeFormDataViewModel.ApplySettings(normalized);
            return (true, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _storageWarning = "Settings could not be saved. Check that the application data folder is writable.";
            logger.LogError(exception, "Administrator settings could not be saved to {Path}.", _filePath);
            return (false, _storageWarning);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static AdminSettingsDocument Normalize(AdminSettingsDocument settings)
    {
        var defaults = AdminSettingsDocument.CreateDefault();
        settings.CompanyName = string.IsNullOrWhiteSpace(settings.CompanyName) ? defaults.CompanyName : settings.CompanyName.Trim();
        settings.TimeZone = string.IsNullOrWhiteSpace(settings.TimeZone) ? defaults.TimeZone : settings.TimeZone.Trim();
        settings.DateTimeFormat = string.IsNullOrWhiteSpace(settings.DateTimeFormat) ? defaults.DateTimeFormat : settings.DateTimeFormat.Trim();
        settings.DefaultPageSize = Math.Clamp(settings.DefaultPageSize, 1, 100);
        settings.SessionTimeoutMinutes = Math.Clamp(settings.SessionTimeoutMinutes, 5, 1440);
        settings.AcceptedEmailDomains = NormalizeList(settings.AcceptedEmailDomains, defaults.AcceptedEmailDomains);
        settings.DepartmentPositions = NormalizeMap(settings.DepartmentPositions, defaults.DepartmentPositions);
        settings.Frequencies = NormalizeList(settings.Frequencies, defaults.Frequencies);
        settings.WaitingCauses = NormalizeChoiceList(settings.WaitingCauses, defaults.WaitingCauses);
        settings.WorkModes = NormalizeList(settings.WorkModes, defaults.WorkModes);
        settings.BasisOptions = NormalizeList(settings.BasisOptions, defaults.BasisOptions);
        settings.EmployeeQuestions = NormalizeList(settings.EmployeeQuestions, defaults.EmployeeQuestions);
        settings.ValidationQuestions = NormalizeList(settings.ValidationQuestions, defaults.ValidationQuestions);
        settings.EmployeeCustomFields = NormalizeCustomFields(settings.EmployeeCustomFields);
        settings.ValidationCustomFields = NormalizeCustomFields(settings.ValidationCustomFields);
        return settings;
    }

    private static List<AdminCustomFieldDefinition> NormalizeCustomFields(
        IEnumerable<AdminCustomFieldDefinition>? fields) =>
        fields?
            .Where(field => !string.IsNullOrWhiteSpace(field.Key) && !string.IsNullOrWhiteSpace(field.Label))
            .Select(field => new AdminCustomFieldDefinition
            {
                Key = NormalizeKey(field.Key),
                Label = field.Label.Trim(),
                Section = NormalizeSection(field.Section),
                FieldType = NormalizeFieldType(field.FieldType),
                Required = field.Required,
                Options = (string.IsNullOrWhiteSpace(field.OptionsText)
                        ? (IEnumerable<string>)(field.Options ?? [])
                        : field.OptionsText.Split([",", "\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
                    .Select(option => option.Trim())
                    .Where(option => option.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()
            })
            .Where(field => field.Key.Length > 0)
            .GroupBy(field => field.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList() ?? [];

    private static string NormalizeKey(string value) =>
        new string(value.Trim().ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) ? character : '_')
            .ToArray()).Trim('_');

    private static string NormalizeFieldType(string? value) =>
        value?.Trim().ToLowerInvariant() is "dropdown" or "number" or "date" or "time"
            ? value.Trim().ToLowerInvariant()
            : "text";

    private static string NormalizeSection(string? value) =>
        value?.Trim().ToUpperInvariant() is "B" or "C" ? value.Trim().ToUpperInvariant() : "A";

    private static List<AdminChoiceOption> NormalizeChoiceList(
        IEnumerable<AdminChoiceOption>? value,
        IEnumerable<AdminChoiceOption> fallback) =>
        (value ?? [])
            .Where(option => option is not null
                && !string.IsNullOrWhiteSpace(option.Value)
                && !string.IsNullOrWhiteSpace(option.Label))
            .Select(option => new AdminChoiceOption(option.Value.Trim(), option.Label.Trim()))
            .GroupBy(option => option.Value, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList() is { Count: > 0 } list
            ? list
            : fallback.Select(option => new AdminChoiceOption(option.Value, option.Label)).ToList();

    private static Dictionary<string, List<string>> NormalizeMap(
        Dictionary<string, List<string>>? value,
        Dictionary<string, List<string>> fallback)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in value ?? [])
        {
            var key = entry.Key.Trim();
            var items = NormalizeList(entry.Value, []);
            if (key.Length > 0 && items.Count > 0) result[key] = items;
        }
        return result.Count > 0 ? result : fallback;
    }

    private static List<string> NormalizeList(IEnumerable<string>? value, IEnumerable<string> fallback) =>
        (value ?? [])
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() is { Count: > 0 } list
                ? list
                : fallback.ToList();
}

public sealed class AdminSettingsBootstrapService(IAdminSettingsStore settings) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken) =>
        await settings.GetAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
