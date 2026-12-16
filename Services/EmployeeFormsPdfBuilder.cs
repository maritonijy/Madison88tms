using System.Globalization;
using System.Text;
using System.Text.Json;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

/// <summary>
/// Creates a direct-download PDF for employee forms. It intentionally avoids the browser
/// print pipeline so browser headers and footers are never added to the exported file.
/// </summary>
public static class EmployeeFormsPdfBuilder
{
    private const float PageWidth = 1008f; // 14 in legal landscape
    private const float PageHeight = 612f; // 8.5 in legal landscape
    private const float Margin = 36f;
    private const float FooterY = 22f;

    public static byte[] Create(
        IReadOnlyList<EmployeeDepartmentFormRecordViewModel> records,
        string department)
    {
        var document = new SimplePdfDocument(PageWidth, PageHeight);
        var writer = new ReportWriter(document, department);

        if (records.Count == 0)
        {
            writer.WriteNoRecords();
        }

        foreach (var record in records)
        {
            var form = JsonSerializer.Deserialize<EmployeeFormDataViewModel>(
                record.FormDataJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            writer.WriteRecord(record, form);
        }

        document.AddFooters(FooterY);
        return document.Build();
    }

    private sealed class ReportWriter(SimplePdfDocument document, string department)
    {
        private readonly SimplePdfDocument _document = document;
        private readonly string _department = department;
        private SimplePdfPage _page = null!;
        private float _y;

        public void WriteNoRecords()
        {
            Header();
            Paragraph("No employee forms are available for this department.", 12, true);
        }

        public void WriteRecord(EmployeeDepartmentFormRecordViewModel record, EmployeeFormDataViewModel form)
        {
            Header();
            var firstName = form.Fields.EmployeeFirstName;
            var lastName = form.Fields.EmployeeLastName;
            if (string.IsNullOrWhiteSpace(firstName) && string.IsNullOrWhiteSpace(lastName)
                && !string.IsNullOrWhiteSpace(record.EmployeeName))
            {
                var legacyNameParts = record.EmployeeName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                firstName = legacyNameParts.FirstOrDefault() ?? string.Empty;
                lastName = legacyNameParts.Length > 1 ? string.Join(' ', legacyNameParts.Skip(1)) : string.Empty;
            }
            Section("A. Employee Information");
            Field("First Name", Display(firstName));
            Field("Last Name", Display(lastName));
            Field("Department / Team", Display(record.Department));
            Field("Position / Role", Display(record.Position));
            Field("Immediate Supervisor", Display(form.Fields.ImmediateSupervisor));
            Field("Study Date", record.StudyDate?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "—");
            Field("Total Working Hours", Display(form.Fields.TotalWorkingHours));

            Section("B. Activity Log");
            if (form.Activities.Count == 0)
            {
                Paragraph("No activity rows were recorded.", 9, false);
            }
            else
            {
                for (var index = 0; index < form.Activities.Count; index++)
                {
                    var activity = form.Activities[index];
                    Ensure(82);
                    Paragraph($"Activity {index + 1}: {Display(activity.Task == "Other task" ? activity.OtherTask : activity.Task)}", 9.5f, true);
                    Field("Time", $"{TimeDisplay(activity.StartTime)} - {TimeDisplay(activity.EndTime)}");
                    Field("Frequency / Volume", $"{Display(activity.Frequency)} / {Display(activity.Volume)}");
                    Field("Duration / Waiting", $"{DecimalHours(activity.DurationMinutes)} / {DecimalHours(activity.WaitingMinutes)}");
                    Field("Delay Cause", DelayCauseDisplay(activity.DelayCause) +
                        (string.IsNullOrWhiteSpace(activity.OtherDelayCause) ? string.Empty : $": {activity.OtherDelayCause}"));
                    Field("Active / Average", $"{DecimalHours(activity.ActiveMinutes)} / {DecimalHours(activity.AverageActiveMinutes)}");
                    Field("System / Tools", Display(activity.SystemUsed));
                    Field("Work Mode", Display(activity.WorkMode));
                    _y -= 4;
                }
            }

            var totalVolume = form.Activities.Sum(activity => activity.VolumeValue);
            var totalDuration = form.Activities.Sum(activity => activity.DurationMinutes);
            var totalWaiting = form.Activities.Sum(activity => activity.WaitingMinutes);
            var totalActive = form.Activities.Sum(activity => activity.ActiveMinutes);
            Ensure(24);
            Paragraph(
                $"Totals — Volume: {totalVolume.ToString("0.##", CultureInfo.InvariantCulture)} | " +
                $"Duration: {DecimalHours(totalDuration)} | Waiting: {DecimalHours(totalWaiting)} | " +
                $"Active: {DecimalHours(totalActive)} | Avg / Transaction: {DecimalHours(totalVolume == 0 ? 0 : totalActive / totalVolume)}",
                8.5f,
                true);

            Section("C. End-of-Day Questions");
            for (var index = 0; index < EmployeeFormDataViewModel.Questions.Length; index++)
            {
                Paragraph($"{index + 1}. {EmployeeFormDataViewModel.Questions[index]}", 8.5f, true);
                Paragraph(Display(index < form.Answers.Count ? form.Answers[index] : null), 8.5f, false);
                _y -= 4;
            }

            _y -= 12;
        }

        private void Header()
        {
            _page = _document.AddPage();
            _page.Text("Madison88 | Time and Motion Study", Margin, PageHeight - Margin, 15, true);
            _page.Text($"Employee Forms — {Display(_department)}", Margin, PageHeight - Margin - 20, 9, false);
            _page.Line(Margin, PageHeight - Margin - 29, PageWidth - Margin, PageHeight - Margin - 29);
            _y = PageHeight - Margin - 52;
        }

        private void Section(string title)
        {
            Ensure(30);
            _page.Text(title, Margin, _y, 11, true);
            _y -= 16;
            _page.Line(Margin, _y + 4, PageWidth - Margin, _y + 4);
            _y -= 8;
        }

        private void Field(string label, string value)
        {
            Ensure(19);
            _page.Text(label + ":", Margin, _y, 8.5f, true);
            var wrapped = Wrap(value, 130);
            _page.Text(wrapped[0], Margin + 126, _y, 8.5f, false);
            _y -= 12;
            foreach (var line in wrapped.Skip(1))
            {
                Ensure(14);
                _page.Text(line, Margin + 126, _y, 8.5f, false);
                _y -= 12;
            }
        }

        public void Paragraph(string value, float size, bool bold)
        {
            foreach (var line in Wrap(value, bold ? 150 : 170))
            {
                Ensure(size + 6);
                _page.Text(line, Margin, _y, size, bold);
                _y -= size + 4;
            }
        }

        private void Ensure(float requiredHeight)
        {
            if (_y - requiredHeight >= FooterY + 18) return;
            Header();
        }

        private static IReadOnlyList<string> Wrap(string? value, int maxCharacters)
        {
            var text = Display(value);
            if (text.Length <= maxCharacters) return [text];
            var lines = new List<string>();
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var line = new StringBuilder();
            foreach (var word in words)
            {
                if (line.Length > 0 && line.Length + word.Length + 1 > maxCharacters)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            if (line.Length > 0) lines.Add(line.ToString());
            return lines.Count == 0 ? ["—"] : lines;
        }

        private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

        private static string DecimalHours(decimal minutes) => $"{minutes / 60m:0.00} hours";

        private static string TimeDisplay(string? value) =>
            TimeOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time.ToString("h:mm tt", CultureInfo.InvariantCulture)
                : Display(value);

        private static string DelayCauseDisplay(string value) => value switch
        {
            "A" => "Approval",
            "B" => "Missing / awaiting information",
            "C" => "System issue or response",
            "D" => "External party (customer / vendor)",
            "E" => "Other (specify)",
            "N" => "None",
            _ => Display(value)
        };
    }

    private sealed class SimplePdfDocument(float width, float height)
    {
        private readonly List<SimplePdfPage> _pages = [];

        public SimplePdfPage AddPage()
        {
            var page = new SimplePdfPage();
            _pages.Add(page);
            return page;
        }

        public void AddFooters(float y)
        {
            for (var index = 0; index < _pages.Count; index++)
                _pages[index].Text($"Page {index + 1} of {_pages.Count}", width - 110, y, 8, false);
        }

        public byte[] Build()
        {
            var objects = new List<string>
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
                "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>"
            };
            var pageObjectIds = new List<int>();
            foreach (var page in _pages)
            {
                var content = page.Content;
                var contentBytes = Encoding.ASCII.GetBytes(content);
                var contentId = objects.Count + 1;
                objects.Add($"<< /Length {contentBytes.Length} >>\nstream\n{content}\nendstream");
                var pageId = objects.Count + 1;
                objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width:0} {height:0}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentId} 0 R >>");
                pageObjectIds.Add(pageId);
            }
            objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', pageObjectIds.Select(id => $"{id} 0 R"))}] /Count {pageObjectIds.Count} >>";

            var output = new StringBuilder("%PDF-1.4\n");
            var offsets = new List<int> { 0 };
            foreach (var (value, index) in objects.Select((value, index) => (value, index)))
            {
                offsets.Add(Encoding.ASCII.GetByteCount(output.ToString()));
                output.Append(index + 1).Append(" 0 obj\n").Append(value).Append("\nendobj\n");
            }
            var xrefOffset = Encoding.ASCII.GetByteCount(output.ToString());
            output.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
            foreach (var offset in offsets.Skip(1)) output.Append(offset.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            output.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xrefOffset).Append("\n%%EOF");
            return Encoding.ASCII.GetBytes(output.ToString());
        }
    }

    private sealed class SimplePdfPage
    {
        private readonly StringBuilder _content = new();
        public string Content => _content.ToString();

        public void Text(string value, float x, float y, float size, bool bold)
        {
            var safe = value.Normalize(NormalizationForm.FormKC)
                .Select(character => character is >= ' ' and <= '~' ? character : '?')
                .ToArray();
            var escaped = new string(safe).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            _content.Append("BT /F").Append(bold ? '2' : '1').Append(' ').Append(size.ToString("0.##", CultureInfo.InvariantCulture))
                .Append(" Tf 1 0 0 1 ").Append(x.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
                .Append(y.ToString("0.##", CultureInfo.InvariantCulture)).Append(" Tm (").Append(escaped).Append(") Tj ET\n");
        }

        public void Line(float x1, float y1, float x2, float y2)
        {
            _content.Append("0.75 w ").Append(x1.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
                .Append(y1.ToString("0.##", CultureInfo.InvariantCulture)).Append(" m ")
                .Append(x2.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
                .Append(y2.ToString("0.##", CultureInfo.InvariantCulture)).Append(" l S\n");
        }
    }
}
