using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SupervisorValidation.Services;

/// <summary>
/// Normalizes persisted form time values without changing the legacy minute field
/// used by the validation model and existing dashboard calculations.
/// </summary>
public static class FormTimeDataNormalizer
{
    public const int CurrentVersion = 2;

    public static bool TryNormalizeEmployee(JsonElement formData, out JsonElement normalized)
    {
        normalized = formData;
        if (formData.ValueKind != JsonValueKind.Object || JsonNode.Parse(formData.GetRawText()) is not JsonObject root)
            return false;
        if (ReadVersion(root) >= CurrentVersion) return false;

        if (Find(root, "activities") is JsonArray activities)
        {
            foreach (var activity in activities.OfType<JsonObject>())
            {
                foreach (var property in new[] { "durationHours", "waitingHours", "activeHours", "averageActiveHours" })
                    NormalizeDecimalString(activity, property);
            }
        }

        NormalizeDecimalString(root, "totalWorkingHours");
        SetVersion(root);
        normalized = JsonSerializer.SerializeToElement(root);
        return true;
    }

    public static bool TryNormalizeValidation(JsonElement formData, out JsonElement normalized)
    {
        normalized = formData;
        if (formData.ValueKind != JsonValueKind.Object || JsonNode.Parse(formData.GetRawText()) is not JsonObject root)
            return false;
        if (ReadVersion(root) >= CurrentVersion) return false;

        if (Find(root, "Rows") is JsonArray rows)
        {
            foreach (var row in rows.OfType<JsonObject>())
            {
                if (!TryFindProperty(row, "AverageMinutes", out var minutesName, out var minutesNode)
                    || !TryReadDecimal(minutesNode, out var minutes)) continue;
                var hoursName = minutesName.Replace("Minutes", "Hours", StringComparison.OrdinalIgnoreCase);
                row[hoursName] = Math.Round(minutes / 60m, 2, MidpointRounding.AwayFromZero);
                row[minutesName] = Math.Round(minutes, 2, MidpointRounding.AwayFromZero);
            }
        }

        SetVersion(root);
        normalized = JsonSerializer.SerializeToElement(root);
        return true;
    }

    private static void NormalizeDecimalString(JsonObject parent, string name)
    {
        if (!TryFindProperty(parent, name, out var propertyName, out var propertyValue)
            || !TryReadDecimal(propertyValue, out var value)) return;
        parent[propertyName] = Math.Round(Math.Max(0, value), 2, MidpointRounding.AwayFromZero)
            .ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static JsonNode? Find(JsonObject parent, string name) =>
        TryFindProperty(parent, name, out _, out var value) ? value : null;

    private static bool TryFindProperty(JsonObject parent, string name, out string propertyName, out JsonNode? value)
    {
        foreach (var property in parent)
        {
            if (!string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
            propertyName = property.Key;
            value = property.Value;
            return true;
        }

        propertyName = string.Empty;
        value = null;
        return false;
    }

    private static bool TryReadDecimal(JsonNode? node, out decimal value)
    {
        value = 0;
        if (node is null) return false;
        if (node is JsonValue jsonValue)
        {
            if (jsonValue.TryGetValue<decimal>(out value)) return true;
            if (jsonValue.TryGetValue<double>(out var doubleValue))
            {
                value = (decimal)doubleValue;
                return true;
            }
            if (jsonValue.TryGetValue<string>(out var text))
                return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }
        return false;
    }

    private static int ReadVersion(JsonObject root)
    {
        return TryFindProperty(root, "TimeFormatVersion", out _, out var value)
            && TryReadDecimal(value, out var version)
                ? (int)version
                : 0;
    }

    private static void SetVersion(JsonObject root)
    {
        var propertyName = root.Any(property => property.Key.Any(char.IsUpper))
            ? "TimeFormatVersion"
            : "timeFormatVersion";
        root[propertyName] = CurrentVersion;
    }
}
