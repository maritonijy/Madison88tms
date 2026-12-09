using System.Globalization;
using System.Text;

namespace SupervisorValidation.Services;

/// <summary>Creates the tabular audit log PDF downloaded from the report cards.</summary>
public static class AdminAuditPdfBuilder
{
    private const float PageWidth = 1008f;  // 14 in legal landscape
    private const float PageHeight = 612f;  // 8.5 in legal landscape
    private const float Margin = 36f;
    private const float FooterY = 24f;
    private static readonly float[] AuditColumnWidths = [116f, 220f, 70f, 130f, 100f, 110f, 140f, 50f];
    private static readonly int[] AuditCellCharacters = [20, 34, 10, 20, 16, 16, 23, 8];
    private static readonly float[] FormColumnWidths = [130f, 220f, 145f, 145f, 100f, 196f];
    private static readonly int[] FormCellCharacters = [22, 34, 22, 22, 16, 30];

    public static byte[] Create(
        string title,
        string subtitle,
        IReadOnlyList<string> columns,
        IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        var document = new TablePdfDocument();
        var page = document.AddPage();
        var y = PageHeight - Margin;
        var columnWidths = columns.Count <= FormColumnWidths.Length ? FormColumnWidths : AuditColumnWidths;
        var cellCharacters = columns.Count <= FormCellCharacters.Length ? FormCellCharacters : AuditCellCharacters;

        page.Text("Madison88 | Time and Motion Study", Margin, y, 16, true);
        y -= 18;
        page.Text(title, Margin, y, 13, true);
        y -= 14;
        page.Text(subtitle, Margin, y, 9.5f, false);
        y -= 12;
        page.Text($"Generated {DateTimeOffset.Now:MMM d, yyyy, hh:mm tt}", Margin, y, 8.5f, false);
        y -= 6;
        page.Line(Margin, y, PageWidth - Margin, y);
        y -= 12;

        void WriteHeader()
        {
            var x = Margin;
            for (var index = 0; index < columns.Count; index++)
            {
                page.Text(columns[index], x, y, 8.4f, true);
                x += columnWidths[index];
            }
            y -= 10;
            page.Line(Margin, y + 4, PageWidth - Margin, y + 4);
            y -= 6;
        }

        WriteHeader();

        if (rows.Count == 0)
        {
            page.Text("No entries match this report.", Margin, y, 9, false);
            y -= 12;
        }

        foreach (var row in rows)
        {
            var wrapped = new List<IReadOnlyList<string>>();
            var lines = 1;
            for (var index = 0; index < columns.Count; index++)
            {
                var value = index < row.Count ? row[index] : string.Empty;
                var cell = Wrap(value, cellCharacters[index]);
                wrapped.Add(cell);
                lines = Math.Max(lines, cell.Count);
            }

            var height = lines * 10f + 12;
            if (y - height < FooterY + 14)
            {
                page = document.AddPage();
                y = PageHeight - Margin;
                page.Text($"Madison88 | {title} (continued)", Margin, y, 9, true);
                y -= 14;
                WriteHeader();
            }

            var x = Margin;
            for (var index = 0; index < wrapped.Count; index++)
            {
                for (var line = 0; line < wrapped[index].Count; line++)
                    page.Text(wrapped[index][line], x, y - line * 10f, 8.2f, false);
                x += columnWidths[index];
            }
            y -= height;
            page.Line(Margin, y + 6, PageWidth - Margin, y + 6);
        }

        document.AddFooters(FooterY);
        return document.Build();
    }

    private static IReadOnlyList<string> Wrap(string? value, int maxCharacters)
    {
        var text = string.IsNullOrWhiteSpace(value) ? "—" : value.Trim().Replace("\r", " ").Replace("\n", " ");
        if (text.Length <= maxCharacters) return [text];

        var lines = new List<string>();
        var remaining = text;
        while (remaining.Length > 0 && lines.Count < 3)
        {
            if (remaining.Length <= maxCharacters)
            {
                lines.Add(remaining);
                remaining = string.Empty;
                break;
            }

            var cut = remaining.LastIndexOf(' ', Math.Min(maxCharacters, remaining.Length - 1));
            if (cut <= 0) cut = maxCharacters;
            lines.Add(remaining[..cut].TrimEnd());
            remaining = remaining[cut..].TrimStart();
        }

        if (remaining.Length > 0) lines[^1] = lines[^1][..Math.Min(lines[^1].Length, maxCharacters - 1)] + "…";
        return lines.Count == 0 ? ["—"] : lines;
    }

    private sealed class TablePdfDocument
    {
        private readonly List<TablePdfPage> _pages = [];

        public TablePdfPage AddPage()
        {
            var page = new TablePdfPage();
            _pages.Add(page);
            return page;
        }

        public void AddFooters(float y)
        {
            for (var index = 0; index < _pages.Count; index++)
                _pages[index].Text($"Page {index + 1} of {_pages.Count}", PageWidth - Margin - 90, y, 8.5f, false);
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
                objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {PageWidth:0} {PageHeight:0}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentId} 0 R >>");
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

    private sealed class TablePdfPage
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
            _content.Append("0.6 w 0.55 0.6 0.65 RG ").Append(x1.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
                .Append(y1.ToString("0.##", CultureInfo.InvariantCulture)).Append(" m ")
                .Append(x2.ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
                .Append(y2.ToString("0.##", CultureInfo.InvariantCulture)).Append(" l S\n");
        }
    }
}

/// <summary>Creates the CSV downloaded from the audit log report cards.</summary>
public static class AdminAuditCsvBuilder
{
    public static string Create(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string?>> rows)
    {
        var lines = new List<string> { string.Join(",", columns.Select(CsvCell)) };
        lines.AddRange(rows.Select(row =>
            string.Join(",", columns.Select((_, index) => CsvCell(index < row.Count ? row[index] : string.Empty)))));
        return string.Join(Environment.NewLine, lines);
    }

    private static string CsvCell(string? value)
    {
        var text = value ?? string.Empty;
        return text.Contains('"') || text.Contains(',') || text.Contains('\n') || text.Contains('\r')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}
