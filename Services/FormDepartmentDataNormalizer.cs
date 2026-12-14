using System.Text.Json;
using System.Text.Json.Nodes;

namespace SupervisorValidation.Services;

/// <summary>Renames the legacy department value inside persisted form JSON only.</summary>
public static class FormDepartmentDataNormalizer
{
    public static string NormalizeLabel(string? department) =>
        string.Equals(department?.Trim(), "Logistic", StringComparison.OrdinalIgnoreCase)
            ? "Logistics"
            : department?.Trim() ?? string.Empty;

    public static bool TryNormalize(JsonElement formData, out JsonElement normalized)
    {
        normalized = formData;
        if (formData.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            || JsonNode.Parse(formData.GetRawText()) is not JsonNode root)
            return false;

        if (!ReplaceLegacyDepartment(root)) return false;

        normalized = JsonSerializer.SerializeToElement(root);
        return true;
    }

    private static bool ReplaceLegacyDepartment(JsonNode node)
    {
        var changed = false;
        if (node is JsonObject obj)
        {
            foreach (var property in obj.ToList())
            {
                if (property.Value is JsonValue value
                    && value.TryGetValue<string>(out var text)
                    && string.Equals(text, "Logistic", StringComparison.OrdinalIgnoreCase))
                {
                    obj[property.Key] = "Logistics";
                    changed = true;
                }
                else if (property.Value is not null)
                {
                    changed |= ReplaceLegacyDepartment(property.Value);
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var child in array)
            {
                if (child is not null) changed |= ReplaceLegacyDepartment(child);
            }
        }

        return changed;
    }
}
