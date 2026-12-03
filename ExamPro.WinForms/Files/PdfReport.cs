using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ExamPro.WinForms.Files;

/// <summary>
/// Small PDF writer for tabular reports (A4 landscape, Helvetica), with no third-party package.
/// Long cell text is shortened with "…"; text outside Latin-1 is replaced with "?".
/// </summary>
public static class PdfReport
{
    private const float PageWidth = 842f, PageHeight = 595f, Margin = 36f;
    private const float FontSize = 8f, HeaderSize = 8f, RowHeight = 14f;

    public static void Write(Stream output, string title, IEnumerable<string> subtitleLines,
        IReadOnlyList<string> headers, IReadOnlyList<string?[]> rows)
    {
        var widths = ColumnWidths(headers, rows);
        var subtitle = subtitleLines.ToList();

        // Lay out pages first so every page can say "Page n of N".
        var pages = new List<List<string?[]>>();
        float firstPageTop = PageHeight - Margin - 22 - subtitle.Count * 12 - 10;
        float otherPageTop = PageHeight - Margin - 16;
        int firstCapacity = Math.Max(1, (int)((firstPageTop - Margin - 24) / RowHeight) - 1);
        int otherCapacity = Math.Max(1, (int)((otherPageTop - Margin - 24) / RowHeight) - 1);
        int index = 0;
        do
        {
            int capacity = pages.Count == 0 ? firstCapacity : otherCapacity;
            pages.Add(rows.Skip(index).Take(capacity).ToList());
            index += capacity;
        } while (index < rows.Count);

        var contents = new List<string>();
        for (int p = 0; p < pages.Count; p++)
        {
            var sb = new StringBuilder();
            float y;
            if (p == 0)
            {
                Text(sb, "F2", 16, Margin, PageHeight - Margin - 14, title, 0.137f, 0.294f, 0.549f);
                y = PageHeight - Margin - 30;
                foreach (var line in subtitle) { Text(sb, "F1", 9, Margin, y, line, 0.39f, 0.45f, 0.55f); y -= 12; }
                y -= 8;
            }
            else
            {
                Text(sb, "F2", 10, Margin, PageHeight - Margin - 8, title, 0.137f, 0.294f, 0.549f);
                y = PageHeight - Margin - 22;
            }

            // Header band
            sb.Append($"0.137 0.294 0.549 rg {F(Margin)} {F(y - 4)} {F(PageWidth - 2 * Margin)} {F(RowHeight)} re f\n");
            float x = Margin + 3;
            for (int c = 0; c < headers.Count; c++)
            {
                Text(sb, "F2", HeaderSize, x, y, Fit(headers[c], widths[c] - 6, HeaderSize, bold: true), 1, 1, 1);
                x += widths[c];
            }
            y -= RowHeight;

            for (int r = 0; r < pages[p].Count; r++)
            {
                if (r % 2 == 1)
                    sb.Append($"0.965 0.973 0.984 rg {F(Margin)} {F(y - 4)} {F(PageWidth - 2 * Margin)} {F(RowHeight)} re f\n");
                x = Margin + 3;
                var row = pages[p][r];
                for (int c = 0; c < headers.Count; c++)
                {
                    var value = c < row.Length ? row[c] ?? "" : "";
                    Text(sb, "F1", FontSize, x, y, Fit(value, widths[c] - 6, FontSize, bold: false), 0.06f, 0.09f, 0.16f);
                    x += widths[c];
                }
                y -= RowHeight;
            }

            // Footer
            sb.Append($"0.886 0.910 0.941 RG 0.5 w {F(Margin)} {F(Margin - 6)} m {F(PageWidth - Margin)} {F(Margin - 6)} l S\n");
            Text(sb, "F1", 8, Margin, Margin - 18, $"ExamCore · generated {DateTime.Now:dd MMM yyyy HH:mm}", 0.39f, 0.45f, 0.55f);
            var pageLabel = $"Page {p + 1} of {pages.Count}";
            Text(sb, "F1", 8, PageWidth - Margin - Measure(pageLabel, 8, false), Margin - 18, pageLabel, 0.39f, 0.45f, 0.55f);
            contents.Add(sb.ToString());
        }

        WriteDocument(output, title, contents);
    }

    private static float[] ColumnWidths(IReadOnlyList<string> headers, IReadOnlyList<string?[]> rows)
    {
        float available = PageWidth - 2 * Margin;
        var natural = new float[headers.Count];
        for (int c = 0; c < headers.Count; c++)
        {
            float w = Measure(headers[c], HeaderSize, true) + 10;
            foreach (var row in rows.Take(300))
                if (c < row.Length && row[c] != null) w = Math.Max(w, Measure(row[c]!, FontSize, false) + 10);
            natural[c] = Math.Min(w, 260);
        }
        float total = natural.Sum();
        if (total <= available)
        {
            // Spread the spare width over the columns.
            float extra = (available - total) / Math.Max(1, headers.Count);
            return natural.Select(w => w + extra).ToArray();
        }
        // Shrink wide columns first, but keep every column readable.
        float min = Math.Min(40, available / Math.Max(1, headers.Count));
        var widths = natural.ToArray();
        for (int pass = 0; pass < 20 && widths.Sum() > available; pass++)
        {
            float excess = widths.Sum() - available;
            float shrinkable = widths.Sum(w => Math.Max(0, w - min));
            if (shrinkable <= 0) break;
            for (int c = 0; c < widths.Length; c++)
                widths[c] -= excess * Math.Max(0, widths[c] - min) / shrinkable;
        }
        return widths;
    }

    private static void Text(StringBuilder sb, string font, float size, float x, float y, string text, float r, float g, float b) =>
        sb.Append($"BT {F(r)} {F(g)} {F(b)} rg /{font} {F(size)} Tf {F(x)} {F(y)} Td ({EscapeText(text)}) Tj ET\n");

    private static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Fit(string text, float width, float size, bool bold)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        if (Measure(text, size, bold) <= width) return text;
        const string ellipsis = "...";
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Measure(text[..mid] + ellipsis, size, bold) <= width) lo = mid; else hi = mid - 1;
        }
        return text[..lo].TrimEnd() + ellipsis;
    }

    /// <summary>Approximate Helvetica advance widths (per 1000 em) for layout.</summary>
    private static float Measure(string text, float size, bool bold)
    {
        float units = 0;
        foreach (var ch in text)
        {
            units += ch switch
            {
                'i' or 'j' or 'l' or '\'' or '|' or '.' or ',' or ':' or ';' or '!' => 260,
                'f' or 't' or 'r' or 'I' or ' ' or '(' or ')' or '[' or ']' or '-' or '/' => 320,
                'm' or 'w' or 'M' or 'W' => 840,
                >= 'A' and <= 'Z' => 680,
                >= '0' and <= '9' => 556,
                _ => 540
            };
        }
        return units * size / 1000f * (bold ? 1.06f : 1f);
    }

    private static string EscapeText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            char c = ch switch { '…' => '.', '–' or '—' => '-', '‘' or '’' => '\'', '“' or '”' => '"', '·' => '·', _ => ch };
            if (c == '\\' || c == '(' || c == ')') sb.Append('\\').Append(c);
            else if (c < 32) sb.Append(' ');
            else if (c > 255) sb.Append('?');
            else if (c > 126) sb.Append('\\').Append(Convert.ToString(c, 8).PadLeft(3, '0'));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static void WriteDocument(Stream output, string title, List<string> pageContents)
    {
        var latin1 = Encoding.Latin1;
        var offsets = new List<long>();
        long position = 0;

        void Raw(string s)
        {
            var bytes = latin1.GetBytes(s);
            output.Write(bytes, 0, bytes.Length);
            position += bytes.Length;
        }

        void Obj(string body)
        {
            offsets.Add(position);
            Raw($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }

        Raw("%PDF-1.4\n%âãÏÓ\n");
        int pageCount = pageContents.Count;
        // 1 catalog, 2 pages, 3 Helvetica, 4 Helvetica-Bold, 5 info, then (page, content) pairs.
        var kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{6 + i * 2} 0 R"));
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj($"<< /Type /Pages /Count {pageCount} /Kids [{kids}] >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        Obj($"<< /Title ({EscapeText(title)}) /Producer (ExamCore) /CreationDate (D:{DateTime.Now:yyyyMMddHHmmss}) >>");
        for (int i = 0; i < pageCount; i++)
        {
            int contentId = 7 + i * 2;
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(PageWidth)} {F(PageHeight)}] " +
                $"/Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentId} 0 R >>");
            var content = pageContents[i];
            Obj($"<< /Length {latin1.GetByteCount(content)} >>\nstream\n{content}endstream");
        }

        long xref = position;
        var sbx = new StringBuilder();
        sbx.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sbx.Append($"{o:0000000000} 00000 n \n");
        sbx.Append($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /Info 5 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        Raw(sbx.ToString());
    }
}
