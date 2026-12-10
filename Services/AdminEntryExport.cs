using System.Globalization;
using System.Text;
using SupervisorValidation.Models;

namespace SupervisorValidation.Services;

/// <summary>Creates the per-entry PDF downloaded from the administrator Reports page.</summary>
public static class AdminEntryPdfBuilder
{
    private const float PageWidth = 612f;
    private const float PageHeight = 1008f;
    private const float Margin = 36f;
    private const float FooterY = 28f;

    public static byte[] Create(AdminReportEntryDetailViewModel detail)
    {
        // Employee entries reuse the employee form print layout so the admin
        // download matches the form the employee submitted.
        if (detail.Entry.Type == "Employee" && detail.EmployeeRecord is { } record)
            return EmployeeFormsPdfBuilder.Create([record], record.Department);

        var document = new SimplePdfDocument(PageWidth, PageHeight);
        var writer = new EntryWriter(document, detail.Entry);
        var form = detail.SupervisorForm;

        writer.Header();
        writer.Section("A. Submission details");
        writer.Field("Registered account", detail.Entry.Email);
        writer.Field("Submitted by", detail.Entry.Name);
        writer.Field("Department / Team", detail.Entry.Department);
        writer.Field("Position / Role", detail.Entry.Position);
        writer.Field("Study date", detail.Entry.StudyDate?.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture) ?? "—");
        writer.Field("Saved / Submitted", detail.Entry.CreatedAt.ToLocalTime().ToString("yyyy/MM/dd - HH:mm:ss", CultureInfo.InvariantCulture));

        if (form is null)
        {
            writer.Section("B. Form content");
            writer.Paragraph("The saved form data could not be read for this entry.", 9f, false);
            document.AddFooters(FooterY);
            return document.Build();
        }

        writer.Field("Headcount", form.Headcount.ToString("0.##", CultureInfo.InvariantCulture));
        writer.Field("Employees covered", form.EmployeeCount.ToString(CultureInfo.InvariantCulture));

        writer.Section("B. Task rows");
        if (form.Rows.Count == 0)
        {
            writer.Paragraph("No task rows were recorded.", 9f, false);
        }
        else
        {
            for (var index = 0; index < form.Rows.Count; index++)
            {
                var row = form.Rows[index];
                var taskDisplay = string.Equals(row.Task, "Other task", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(row.OtherTask)
                        ? row.OtherTask
                        : row.Task;
                writer.Paragraph($"Task {index + 1}: {Display(taskDisplay)}", 9.5f, true);
                writer.Field("Task percentage", $"{row.TaskPercentage:0.#}%");
                writer.Field("Frequency / Volume", $"{Display(row.Frequency)} / {row.VolumePerDay.ToString(CultureInfo.InvariantCulture)}");
                writer.Field("Average decimal hours", row.AverageDecimalHours.ToString("0.00", CultureInfo.InvariantCulture));
                writer.Field("Time", $"{TimeDisplay(row.StartTime)} - {TimeDisplay(row.EndTime)}");
                writer.Field("Team percentage", $"{row.TeamPercentage:0.#}%");
                writer.Field("Log match", Display(row.LogMatch));
                writer.Field("Difference", Display(row.Difference));
                writer.Field("Waiting cause", Display(row.WaitingCause) +
                    (string.IsNullOrWhiteSpace(row.OtherCause) ? string.Empty : $": {row.OtherCause}"));
                writer.Field("Rework percentage", $"{row.ReworkPercentage:0.#}%");
                writer.Field("Work mode / basis", $"{Display(row.WorkMode)} / {Display(row.Basis)}");
                writer.Space(4);
            }
        }

        writer.Section("C. Validation questions");
        for (var index = 0; index < ValidationFormViewModel.Questions.Length; index++)
        {
            writer.Paragraph($"{index + 1}. {ValidationFormViewModel.Questions[index]}", 8.5f, true);
            writer.Paragraph(Display(index < form.Answers.Count ? form.Answers[index].Response : null), 8.5f, false);
            writer.Space(4);
        }

        document.AddFooters(FooterY);
        return document.Build();
    }

    private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string TimeDisplay(TimeOnly? value) =>
        value?.ToString("h:mm tt", CultureInfo.InvariantCulture) ?? "—";

    private sealed class EntryWriter(SimplePdfDocument document, AdminReportEntryViewModel entry)
    {
        private readonly SimplePdfDocument _document = document;
        private readonly AdminReportEntryViewModel _entry = entry;
        private SimplePdfPage _page = null!;
        private float _y;

        public void Header()
        {
            _page = _document.AddPage();
            _page.Text("Madison88 | Time and Motion Study", Margin, PageHeight - Margin, 15, true);
            _page.Text($"{_entry.Type} validation form", Margin, PageHeight - Margin - 20, 10, false);
            _page.Line(Margin, PageHeight - Margin - 29, PageWidth - Margin, PageHeight - Margin - 29);
            _y = PageHeight - Margin - 54;
        }

        public void Section(string title)
        {
            Ensure(30);
            _page.Text(title, Margin, _y, 11, true);
            _y -= 16;
            _page.Line(Margin, _y + 4, PageWidth - Margin, _y + 4);
            _y -= 8;
        }

        public void Field(string label, string value)
        {
            Ensure(19);
            _page.Text(label + ":", Margin, _y, 8.5f, true);
            var wrapped = Wrap(value, 68);
            _page.Text(wrapped[0], Margin + 150, _y, 8.5f, false);
            _y -= 12;
            foreach (var line in wrapped.Skip(1))
            {
                Ensure(14);
                _page.Text(line, Margin + 150, _y, 8.5f, false);
                _y -= 12;
            }
        }

        public void Paragraph(string value, float size, bool bold)
        {
            foreach (var line in Wrap(value, bold ? 96 : 104))
            {
                Ensure(size + 6);
                _page.Text(line, Margin, _y, size, bold);
                _y -= size + 4;
            }
        }

        public void Space(float height) => _y -= height;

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

/// <summary>Creates the per-entry CSV downloaded from the administrator Reports page.</summary>
public static class AdminEntryCsvBuilder
{
    public static string Create(AdminReportEntryDetailViewModel detail)
    {
        var lines = new List<string>
        {
            "Section,Field,Value",
            Csv("Entry", "Type", detail.Entry.Type),
            Csv("Entry", "Form id", detail.Entry.Id.ToString()),
            Csv("Entry", "Registered account", detail.Entry.Email),
            Csv("Entry", "Submitted by", detail.Entry.Name),
            Csv("Entry", "Department / team", detail.Entry.Department),
            Csv("Entry", "Position / role", detail.Entry.Position),
            Csv("Entry", "Study date", detail.Entry.StudyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty),
            Csv("Entry", "Saved / submitted", detail.Entry.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
        };

        if (detail.Entry.Type == "Employee" && detail.EmployeeForm is { } form)
        {
            lines.Add(Csv("Employee", "Employee name", form.Fields.EmployeeName));
            lines.Add(Csv("Employee", "Department / team", form.Fields.DepartmentTeam));
            lines.Add(Csv("Employee", "Position / role", form.Fields.PositionRole));
            lines.Add(Csv("Employee", "Immediate supervisor", form.Fields.ImmediateSupervisor));
            lines.Add(Csv("Employee", "Study date", form.Fields.StudyDate));
            lines.Add(Csv("Employee", "Total working hours", form.Fields.TotalWorkingHours));
            if (form.Activities.Count == 0)
                lines.Add(Csv("Employee", "Activity log", "No activity rows were recorded."));
            for (var index = 0; index < form.Activities.Count; index++)
            {
                var activity = form.Activities[index];
                var prefix = $"Activity {index + 1}";
                lines.Add(Csv("Employee", prefix + " task", activity.Task == "Other task" ? activity.OtherTask : activity.Task));
                lines.Add(Csv("Employee", prefix + " time", $"{activity.StartTime} - {activity.EndTime}"));
                lines.Add(Csv("Employee", prefix + " frequency / volume", $"{activity.Frequency} / {activity.Volume}"));
                lines.Add(Csv("Employee", prefix + " duration hours", activity.DurationHours));
                lines.Add(Csv("Employee", prefix + " waiting hours", activity.WaitingHours));
                lines.Add(Csv("Employee", prefix + " delay cause",
                    activity.DelayCause + (string.IsNullOrWhiteSpace(activity.OtherDelayCause) ? string.Empty : ": " + activity.OtherDelayCause)));
                lines.Add(Csv("Employee", prefix + " active hours", activity.ActiveHours));
                lines.Add(Csv("Employee", prefix + " average active hours", activity.AverageActiveHours));
                lines.Add(Csv("Employee", prefix + " system used", activity.SystemUsed));
                lines.Add(Csv("Employee", prefix + " work mode", activity.WorkMode));
            }
            for (var index = 0; index < EmployeeFormDataViewModel.Questions.Length; index++)
            {
                lines.Add(Csv("Employee", $"Question {index + 1}", EmployeeFormDataViewModel.Questions[index]));
                lines.Add(Csv("Employee", $"Answer {index + 1}", index < form.Answers.Count ? form.Answers[index] : string.Empty));
            }
            return string.Join(Environment.NewLine, lines);
        }

        var validationForm = detail.SupervisorForm;
        if (validationForm is null)
        {
            lines.Add(Csv("Validation", "Form content", "The saved form data could not be read."));
            return string.Join(Environment.NewLine, lines);
        }

        lines.Add(Csv("Validation", "Headcount", validationForm.Headcount.ToString("0.##", CultureInfo.InvariantCulture)));
        lines.Add(Csv("Validation", "Employees covered", validationForm.EmployeeCount.ToString(CultureInfo.InvariantCulture)));
        for (var index = 0; index < validationForm.Rows.Count; index++)
        {
            var row = validationForm.Rows[index];
            var prefix = $"Task {index + 1}";
            var taskDisplay = string.Equals(row.Task, "Other task", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(row.OtherTask)
                    ? row.OtherTask
                    : row.Task;
            lines.Add(Csv("Validation", prefix + " task", taskDisplay));
            lines.Add(Csv("Validation", prefix + " task percentage", row.TaskPercentage.ToString("0.##", CultureInfo.InvariantCulture)));
            lines.Add(Csv("Validation", prefix + " frequency", row.Frequency));
            lines.Add(Csv("Validation", prefix + " volume per day", row.VolumePerDay.ToString(CultureInfo.InvariantCulture)));
            lines.Add(Csv("Validation", prefix + " average decimal hours", row.AverageDecimalHours.ToString("0.00", CultureInfo.InvariantCulture)));
            lines.Add(Csv("Validation", prefix + " start time", row.StartTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty));
            lines.Add(Csv("Validation", prefix + " end time", row.EndTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty));
            lines.Add(Csv("Validation", prefix + " team percentage", row.TeamPercentage.ToString("0.##", CultureInfo.InvariantCulture)));
            lines.Add(Csv("Validation", prefix + " log match", row.LogMatch));
            lines.Add(Csv("Validation", prefix + " difference", row.Difference));
            lines.Add(Csv("Validation", prefix + " waiting cause", row.WaitingCause));
            lines.Add(Csv("Validation", prefix + " other cause", row.OtherCause ?? string.Empty));
            lines.Add(Csv("Validation", prefix + " rework percentage", row.ReworkPercentage.ToString("0.##", CultureInfo.InvariantCulture)));
            lines.Add(Csv("Validation", prefix + " work mode", row.WorkMode));
            lines.Add(Csv("Validation", prefix + " basis", row.Basis));
        }
        for (var index = 0; index < ValidationFormViewModel.Questions.Length; index++)
        {
            lines.Add(Csv("Validation", $"Question {index + 1}", ValidationFormViewModel.Questions[index]));
            lines.Add(Csv("Validation", $"Answer {index + 1}", index < validationForm.Answers.Count ? validationForm.Answers[index].Response : string.Empty));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string Csv(string section, string field, string? value) =>
        $"{CsvCell(section)},{CsvCell(field)},{CsvCell(value)}";

    private static string CsvCell(string? value)
    {
        var text = value ?? string.Empty;
        return text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}
