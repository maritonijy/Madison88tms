using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

public sealed record ExcelWorksheetExport(string Name, IReadOnlyList<List<string?>> Rows);

/// <summary>
/// Builds dependency-free .xlsx workbooks and the flat employee-response worksheet that the
/// supervisor and administrator exports share.
/// </summary>
public static class ExcelWorkbookBuilder
{
    public static ExcelWorksheetExport BuildEmployeeResponseSheet(
        string sheetName,
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records)
    {
        var activities = records
            .Select(record => DeserializeEmployeeForm(record.FormDataJson))
            .ToArray();
        var answerCount = Math.Max(
            EmployeeFormDataViewModel.Questions.Length,
            activities.Select(form => form.Answers.Count).DefaultIfEmpty().Max());
        var headers = new List<string>
        {
            "Date and Time the Form Was Saved/Completed",
            "Form",
            "Email Account/Registered Account",
            "A - Employee Name",
            "A - Department/Team",
            "A - Position/Role",
            "Response Status",
            "A - Immediate Supervisor",
            "A - Study Date",
            "A - Total Working Hours",
            "B - Core Task",
            "B - Start-End Time",
            "B - Frequency (Periodic Tasks)",
            "B - Volume (No. of Transactions)",
            "B - Duration (Decimal Hours)",
            "B - Waiting/Delay (Decimal Hours)",
            "B - Delay Cause",
            "B - Active Time (Decimal Hours)",
            "B - Average Time/Transaction (Decimal Hours)",
            "B - System/Tools Used",
            "B - Work Mode"
        };
        headers.AddRange(Enumerable.Range(0, answerCount)
            .Select(index => index < EmployeeFormDataViewModel.Questions.Length
                ? $"C - {index + 1}. {EmployeeFormDataViewModel.Questions[index]}"
                : $"C - {index + 1}. Answer {index + 1}"));

        var rows = new List<List<string?>> { headers.Cast<string?>().ToList() };
        for (var recordIndex = 0; recordIndex < records.Count; recordIndex++)
        {
            var record = records[recordIndex];
            var form = activities[recordIndex];
            var fields = form.Fields;
            var answerValues = Enumerable.Range(0, answerCount)
                .Select(index => index < form.Answers.Count ? form.Answers[index] : string.Empty)
                .ToArray();
            var activityRows = form.Activities.Count == 0
                ? new EmployeeActivityViewModel?[] { null }
                : form.Activities.Cast<EmployeeActivityViewModel?>().ToArray();

            foreach (var activity in activityRows)
            {
                var row = new List<string?>
                {
                    record.CreatedAt.ToLocalTime().ToString("yyyy/MM/dd - HH:mm:ss", CultureInfo.InvariantCulture),
                    "Time and Motion Study - Employee Forms",
                    record.Email,
                    string.IsNullOrWhiteSpace(fields.EmployeeName) ? record.EmployeeName : fields.EmployeeName,
                    string.IsNullOrWhiteSpace(fields.DepartmentTeam) ? record.Department : fields.DepartmentTeam,
                    string.IsNullOrWhiteSpace(fields.PositionRole) ? record.Position : fields.PositionRole,
                    "Submitted",
                    fields.ImmediateSupervisor,
                    string.IsNullOrWhiteSpace(fields.StudyDate)
                        ? record.StudyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty
                        : fields.StudyDate,
                    fields.TotalWorkingHours,
                    activity is null ? string.Empty : activity.Task == "Other task" ? activity.OtherTask : activity.Task,
                    activity is null ? string.Empty : $"{ExcelTime(activity.StartTime)} - {ExcelTime(activity.EndTime)}",
                    activity?.Frequency,
                    activity?.Volume,
                    activity is null ? string.Empty : (activity.DurationMinutes / 60m).ToString("0.00", CultureInfo.InvariantCulture),
                    activity is null ? string.Empty : (activity.WaitingMinutes / 60m).ToString("0.00", CultureInfo.InvariantCulture),
                    activity is null
                        ? string.Empty
                        : DisplayEmployeeDelayCause(activity.DelayCause, activity.OtherDelayCause),
                    activity is null ? string.Empty : (activity.ActiveMinutes / 60m).ToString("0.00", CultureInfo.InvariantCulture),
                    activity is null ? string.Empty : (activity.AverageActiveMinutes / 60m).ToString("0.00", CultureInfo.InvariantCulture),
                    activity?.SystemUsed,
                    activity?.WorkMode
                };
                row.AddRange(answerValues);
                rows.Add(row);
            }
        }

        return new ExcelWorksheetExport(sheetName, rows);
    }

    public static EmployeeFormDataViewModel DeserializeEmployeeForm(string formDataJson) =>
        JsonSerializer.Deserialize<EmployeeFormDataViewModel>(formDataJson, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new EmployeeFormDataViewModel();

    public static string DisplayEmployeeDelayCause(string cause, string otherCause)
    {
        var normalizedCause = (cause ?? string.Empty).Trim();
        var display = normalizedCause.ToUpperInvariant() switch
        {
            "A" => "Approval",
            "B" => "Missing / awaiting information",
            "C" => "System issue or response",
            "D" => "External party (customer / vendor)",
            "E" => "Other (specify)",
            "N" => "None",
            _ => normalizedCause
        };
        return string.IsNullOrWhiteSpace(otherCause) ? display : $"{display}: {otherCause}";
    }

    public static byte[] CreateWorkbook(IReadOnlyList<ExcelWorksheetExport> sheets)
    {
        if (sheets.Count == 0)
            throw new InvalidOperationException("An Excel workbook must contain at least one worksheet.");

        var sheetNames = MakeExcelSheetNamesUnique(sheets.Select(sheet => sheet.Name));
        var worksheets = sheets.Select((sheet, index) => CreateWorksheetXml(sheet.Rows, index + 1)).ToArray();
        var contentTypeSheets = string.Concat(Enumerable.Range(1, sheets.Count)
            .Select(index => $"<Override PartName=\"/xl/worksheets/sheet{index}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"));
        var workbookSheets = string.Concat(sheetNames.Select((name, index) =>
            $"<sheet name=\"{EscapeXml(name)}\" sheetId=\"{index + 1}\" r:id=\"rId{index + 1}\"/>"));
        var worksheetRelationships = string.Concat(Enumerable.Range(1, sheets.Count)
            .Select(index => $"<Relationship Id=\"rId{index}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{index}.xml\"/>"));
        var stylesRelationshipId = $"rId{sheets.Count + 1}";
        var contentTypes = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              {{contentTypeSheets}}
              <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
            </Types>
            """;
        const string packageRelationships = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """;
        var workbook = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>{{workbookSheets}}</sheets>
            </workbook>
            """;
        var workbookRelationships = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              {{worksheetRelationships}}
              <Relationship Id="{{stylesRelationshipId}}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
            </Relationships>
            """;
        const string styles = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Calibri"/></font></fonts>
              <fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF153B5B"/><bgColor indexed="64"/></patternFill></fill></fills>
              <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
              <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
              <cellXfs count="3">
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
                <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf>
                <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="center" vertical="center" wrapText="1"/></xf>
              </cellXfs>
              <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """;

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddExcelEntry(archive, "[Content_Types].xml", contentTypes);
            AddExcelEntry(archive, "_rels/.rels", packageRelationships);
            AddExcelEntry(archive, "xl/workbook.xml", workbook);
            AddExcelEntry(archive, "xl/_rels/workbook.xml.rels", workbookRelationships);
            AddExcelEntry(archive, "xl/styles.xml", styles);
            for (var index = 0; index < worksheets.Length; index++)
                AddExcelEntry(archive, $"xl/worksheets/sheet{index + 1}.xml", worksheets[index]);
        }
        return stream.ToArray();
    }

    public static string ExcelFileToken(string value) =>
        string.Concat(value.Select(character => char.IsLetterOrDigit(character) ? character : '_')).Trim('_');

    private static string CreateWorksheetXml(IReadOnlyList<List<string?>> rows, int sheetIndex)
    {
        if (rows.Count == 0)
            throw new InvalidOperationException("Each Excel worksheet must include a header row.");
        var maxColumns = rows.Max(row => row.Count);
        var sheetData = new StringBuilder();
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            sheetData.Append("<row r=\"").Append(rowIndex + 1).Append('"');
            if (rowIndex == 0) sheetData.Append(" ht=\"36\" customHeight=\"1\"");
            sheetData.Append('>');
            for (var columnIndex = 0; columnIndex < rows[rowIndex].Count; columnIndex++)
            {
                var cellReference = $"{ExcelColumnName(columnIndex + 1)}{rowIndex + 1}";
                var styleIndex = rowIndex == 0 ? 2 : 1;
                sheetData.Append("<c r=\"").Append(cellReference).Append("\" s=\"").Append(styleIndex)
                    .Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                    .Append(EscapeXml(rows[rowIndex][columnIndex] ?? string.Empty))
                    .Append("</t></is></c>");
            }
            sheetData.Append("</row>");
        }

        var lastColumn = ExcelColumnName(maxColumns);
        return $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <dimension ref="A1:{{lastColumn}}{{rows.Count}}"/>
              <sheetViews><sheetView workbookViewId="0" tabSelected="{{(sheetIndex == 1 ? 1 : 0)}}"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>
              <sheetFormatPr defaultRowHeight="30"/>
              <cols><col min="1" max="{{maxColumns}}" width="30" customWidth="1"/></cols>
              <sheetData>{{sheetData}}</sheetData>
              <autoFilter ref="A1:{{lastColumn}}{{rows.Count}}"/>
            </worksheet>
            """;
    }

    private static List<string> MakeExcelSheetNamesUnique(IEnumerable<string> names)
    {
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var name in names)
        {
            var baseName = new string(name
                .Where(character => character is not '[' and not ']' and not ':' and not '*' and not '?' and not '/' and not '\\')
                .ToArray()).Trim('\'');
            if (string.IsNullOrWhiteSpace(baseName))
                baseName = "Responses";
            baseName = baseName[..Math.Min(baseName.Length, 31)];
            var uniqueName = baseName;
            for (var suffix = 2; !assigned.Add(uniqueName); suffix++)
            {
                var suffixText = $"_{suffix}";
                uniqueName = $"{baseName[..Math.Min(baseName.Length, 31 - suffixText.Length)]}{suffixText}";
            }
            result.Add(uniqueName);
        }
        return result;
    }

    private static void AddExcelEntry(ZipArchive archive, string path, string content)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string EscapeXml(string value)
    {
        var safeValue = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
            if (rune.Value is 0x9 or 0xA or 0xD or >= 0x20 and <= 0xD7FF or >= 0xE000 and <= 0xFFFD or >= 0x10000 and <= 0x10FFFF)
                safeValue.Append(rune);
        return System.Security.SecurityElement.Escape(safeValue.ToString()) ?? string.Empty;
    }

    private static string ExcelColumnName(int columnNumber)
    {
        var name = new StringBuilder();
        while (columnNumber > 0)
        {
            columnNumber--;
            name.Insert(0, (char)('A' + columnNumber % 26));
            columnNumber /= 26;
        }
        return name.ToString();
    }

    private static string ExcelTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        if (DateTime.TryParseExact(value, ["HH:mm", "HH:mm:ss", "h:mm tt", "hh:mm tt"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
            return time.ToString("h:mm tt", CultureInfo.InvariantCulture);
        return value;
    }
}
