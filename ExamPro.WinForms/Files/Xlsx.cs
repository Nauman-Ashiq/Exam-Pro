using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml;

namespace ExamPro.WinForms.Files;

/// <summary>
/// Minimal Office Open XML spreadsheet (.xlsx) reader and writer built on System.IO.Compression,
/// so no third-party package is needed. Reads the first worksheet (values only, formulas use their
/// cached result) and writes plain workbooks with a bold, frozen header row.
/// </summary>
public static class Xlsx
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public sealed record Sheet(string Name, IReadOnlyList<string> Headers, IEnumerable<object?[]> Rows, double[]? ColumnWidths = null);

    // ------------------------------------------------------------------ reading

    /// <summary>Reads the first worksheet. Each row keeps its real Excel row number (1-based).</summary>
    public static List<(int RowNumber, string[] Cells)> Read(Stream stream, Action<int>? progressRows = null)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var sheetPath = FirstSheetPath(zip) ?? throw new InvalidDataException("The workbook does not contain a worksheet.");
        var shared = ReadSharedStrings(zip);

        var entry = zip.GetEntry(sheetPath) ?? throw new InvalidDataException($"The workbook is missing {sheetPath}.");
        var rows = new List<(int, string[])>();

        using var s = entry.Open();
        using var reader = XmlReader.Create(s, new XmlReaderSettings { IgnoreWhitespace = false, DtdProcessing = DtdProcessing.Prohibit });

        int rowNumber = 0;
        var cells = new List<string>();
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != MainNs) continue;
            if (reader.LocalName == "row")
            {
                if (cells.Count > 0) AddRow(rows, rowNumber, cells);
                cells = new List<string>();
                rowNumber = int.TryParse(reader.GetAttribute("r"), out var r) ? r : rowNumber + 1;
                if (reader.IsEmptyElement) { cells.Clear(); continue; }
                if (rows.Count % 500 == 0) progressRows?.Invoke(rows.Count);
            }
            else if (reader.LocalName == "c")
            {
                var reference = reader.GetAttribute("r");
                var type = reader.GetAttribute("t");
                int column = reference != null ? ColumnIndex(reference) : cells.Count;
                string value = reader.IsEmptyElement ? "" : ReadCellValue(reader, type, shared);
                while (cells.Count < column) cells.Add("");
                if (cells.Count == column) cells.Add(value); else cells[column] = value;
            }
        }
        if (cells.Count > 0) AddRow(rows, rowNumber, cells);
        progressRows?.Invoke(rows.Count);
        return rows;
    }

    private static void AddRow(List<(int, string[])> rows, int rowNumber, List<string> cells)
    {
        if (cells.All(string.IsNullOrWhiteSpace)) return;
        rows.Add((rowNumber, cells.ToArray()));
    }

    private static string ReadCellValue(XmlReader reader, string? type, List<string> shared)
    {
        string? raw = null;
        var inline = new StringBuilder();
        int depth = reader.Depth;
        while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "v") raw = reader.ReadElementContentAsString();
            else if (reader.LocalName == "t" && type == "inlineStr") inline.Append(reader.ReadElementContentAsString());
            // ReadElementContentAsString leaves the reader on the next node; re-check the end condition.
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) break;
        }

        return type switch
        {
            "s" => int.TryParse(raw, out var i) && i >= 0 && i < shared.Count ? shared[i] : "",
            "inlineStr" => inline.ToString(),
            "b" => raw == "1" ? "TRUE" : "FALSE",
            "str" or "e" => raw ?? "",
            _ => FormatNumber(raw)
        };
    }

    // Excel stores 2 as "2" and 0.1+0.2 as "0.30000000000000004"; show what a person typed.
    private static string FormatNumber(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            if (Math.Abs(d % 1) < 1e-9 && Math.Abs(d) < 1e15) return ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture);
            return Math.Round(d, 10).ToString("0.##########", CultureInfo.InvariantCulture);
        }
        return raw;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry == null) return list;

        using var s = entry.Open();
        using var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        StringBuilder? current = null;
        bool inPhonetic = false;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "si" && reader.IsEmptyElement) { list.Add(""); continue; }
                if (reader.LocalName == "si") current = new StringBuilder();
                else if (reader.LocalName == "rPh") inPhonetic = !reader.IsEmptyElement;
                else if (reader.LocalName == "t" && current != null && !inPhonetic) current.Append(reader.ReadElementContentAsString());
                if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si" && current != null)
                { list.Add(current.ToString()); current = null; }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "rPh") inPhonetic = false;
                else if (reader.LocalName == "si" && current != null) { list.Add(current.ToString()); current = null; }
            }
        }
        return list;
    }

    private static string? FirstSheetPath(ZipArchive zip)
    {
        var workbook = zip.GetEntry("xl/workbook.xml");
        var rels = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (workbook == null) return zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase))?.FullName;

        string? relId = null;
        using (var s = workbook.Open())
        using (var reader = XmlReader.Create(s, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit }))
        {
            while (reader.Read())
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet")
                {
                    // Skip hidden sheets (e.g. lookup lists); fall back to the first sheet.
                    var id = reader.GetAttribute("id", RelNs);
                    relId ??= id;
                    if (reader.GetAttribute("state") is null or "visible") { relId = id; break; }
                }
        }
        if (relId == null || rels == null) return "xl/worksheets/sheet1.xml";

        using var rs = rels.Open();
        using var rr = XmlReader.Create(rs, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        while (rr.Read())
        {
            if (rr.NodeType == XmlNodeType.Element && rr.LocalName == "Relationship" && rr.GetAttribute("Id") == relId)
            {
                var target = rr.GetAttribute("Target") ?? "";
                return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            }
        }
        return "xl/worksheets/sheet1.xml";
    }

    /// <summary>"C12" → 2 (zero-based column).</summary>
    public static int ColumnIndex(string reference)
    {
        int index = 0;
        foreach (var ch in reference)
        {
            if (!char.IsLetter(ch)) break;
            index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return index - 1;
    }

    public static string ColumnName(int index)
    {
        var name = "";
        index++;
        while (index > 0)
        {
            int rem = (index - 1) % 26;
            name = (char)('A' + rem) + name;
            index = (index - 1) / 26;
        }
        return name;
    }

    // ------------------------------------------------------------------ writing

    public static void Write(Stream stream, params Sheet[] sheets)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

        WriteEntry(zip, "[Content_Types].xml", w =>
        {
            w.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            w.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            w.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            w.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            w.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            w.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 0; i < sheets.Length; i++)
                w.Append($"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            w.Append("</Types>");
        });

        WriteEntry(zip, "_rels/.rels", w => w.Append(
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>"));

        WriteEntry(zip, "xl/workbook.xml", w =>
        {
            w.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            w.Append($"<workbook xmlns=\"{MainNs}\" xmlns:r=\"{RelNs}\"><sheets>");
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < sheets.Length; i++)
                w.Append($"<sheet name=\"{Escape(SheetName(sheets[i].Name, i, used))}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            w.Append("</sheets></workbook>");
        });

        WriteEntry(zip, "xl/_rels/workbook.xml.rels", w =>
        {
            w.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            w.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 0; i < sheets.Length; i++)
                w.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
            w.Append($"<Relationship Id=\"rId{sheets.Length + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            w.Append("</Relationships>");
        });

        // Styles: 0 = normal, 1 = bold header with a light fill, 2 = wrapped text.
        WriteEntry(zip, "xl/styles.xml", w => w.Append(
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<styleSheet xmlns=\"{MainNs}\">" +
            "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF234B8C\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyAlignment=\"1\"><alignment wrapText=\"1\" vertical=\"top\"/></xf></cellXfs>" +
            "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
            "</styleSheet>"));

        for (int i = 0; i < sheets.Length; i++)
            WriteSheet(zip, $"xl/worksheets/sheet{i + 1}.xml", sheets[i]);
    }

    private static void WriteSheet(ZipArchive zip, string path, Sheet sheet)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var s = entry.Open();
        using var w = new StreamWriter(s, new UTF8Encoding(false), 1 << 16);

        int columns = sheet.Headers.Count;
        w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        w.Write($"<worksheet xmlns=\"{MainNs}\" xmlns:r=\"{RelNs}\">");
        w.Write("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
        if (columns > 0)
        {
            w.Write("<cols>");
            for (int c = 0; c < columns; c++)
            {
                double width = sheet.ColumnWidths != null && c < sheet.ColumnWidths.Length ? sheet.ColumnWidths[c] : Math.Clamp(sheet.Headers[c].Length + 6, 12, 60);
                w.Write($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{width.ToString(CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
            }
            w.Write("</cols>");
        }
        w.Write("<sheetData>");

        int rowIndex = 1;
        w.Write("<row r=\"1\">");
        for (int c = 0; c < columns; c++) WriteCell(w, c, 1, sheet.Headers[c], style: 1);
        w.Write("</row>");

        foreach (var row in sheet.Rows)
        {
            rowIndex++;
            w.Write($"<row r=\"{rowIndex}\">");
            for (int c = 0; c < row.Length; c++)
                if (row[c] is not null) WriteCell(w, c, rowIndex, row[c], style: 0);
            w.Write("</row>");
        }
        w.Write("</sheetData>");
        if (columns > 0 && rowIndex > 1)
            w.Write($"<autoFilter ref=\"A1:{ColumnName(columns - 1)}{rowIndex}\"/>");
        w.Write("</worksheet>");
    }

    private static void WriteCell(StreamWriter w, int column, int row, object? value, int style)
    {
        var reference = ColumnName(column) + row.ToString(CultureInfo.InvariantCulture);
        var s = style == 0 ? "" : $" s=\"{style}\"";
        switch (value)
        {
            case int or long or short or decimal or double or float when style == 0:
                var number = Convert.ToString(value, CultureInfo.InvariantCulture);
                w.Write($"<c r=\"{reference}\"{s}><v>{number}</v></c>");
                break;
            default:
                var text = value switch
                {
                    DateTime dt => dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    bool b => b ? "Yes" : "No",
                    _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
                };
                // Inline strings are never evaluated as formulas, so exported text is safe to open.
                w.Write($"<c r=\"{reference}\" t=\"inlineStr\"{s}><is><t xml:space=\"preserve\">{Escape(text)}</t></is></c>");
                break;
        }
    }

    private static void WriteEntry(ZipArchive zip, string path, Action<StringBuilder> build)
    {
        var sb = new StringBuilder();
        build(sb);
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var s = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(sb.ToString());
        s.Write(bytes, 0, bytes.Length);
    }

    private static string SheetName(string name, int index, HashSet<string> used)
    {
        var clean = new string((name ?? "").Where(c => !"[]:*?/\\".Contains(c)).ToArray()).Trim();
        if (clean.Length == 0) clean = $"Sheet{index + 1}";
        if (clean.Length > 31) clean = clean[..31];
        var candidate = clean;
        for (int n = 2; !used.Add(candidate); n++) candidate = clean[..Math.Min(clean.Length, 28)] + $" {n}";
        return candidate;
    }

    /// <summary>XML-escapes text and drops characters XML 1.0 cannot represent.</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD) || char.IsSurrogate(ch))
                sb.Append(ch);
        }
        return SecurityElement.Escape(sb.ToString()) ?? "";
    }

    /// <summary>True for the legacy binary .xls format (OLE compound file).</summary>
    public static bool IsLegacyXls(byte[] header) =>
        header.Length >= 8 && header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0 &&
        header[4] == 0xA1 && header[5] == 0xB1 && header[6] == 0x1A && header[7] == 0xE1;
}
