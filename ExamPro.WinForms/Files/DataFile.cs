using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace ExamPro.WinForms.Files;

public enum FileFormat { Excel, Csv, Json, Pdf }

/// <summary>Rows read from an import file. Row numbers are what the user sees in Excel / a text editor.</summary>
public sealed class TabularData
{
    public required string FileName { get; init; }
    public required string FileType { get; init; }
    public required string FileHash { get; init; }
    public List<string> Headers { get; } = new();
    public List<(int RowNumber, string[] Cells)> Rows { get; } = new();

    public string Get(int rowIndex, string header)
    {
        int c = Headers.FindIndex(h => h.Equals(header, StringComparison.OrdinalIgnoreCase));
        var cells = Rows[rowIndex].Cells;
        return c >= 0 && c < cells.Length ? cells[c] : "";
    }
}

/// <summary>Reads import files (.xlsx, .csv, .json) and writes exports (.xlsx, .csv, .json, .pdf).</summary>
public static class DataFile
{
    public const string ImportFilter =
        "Supported files (*.xlsx;*.csv;*.json)|*.xlsx;*.csv;*.json|Excel workbook (*.xlsx)|*.xlsx|CSV file (*.csv)|*.csv|JSON file (*.json)|*.json|All files (*.*)|*.*";

    public static string Extension(FileFormat format) => format switch
    {
        FileFormat.Excel => ".xlsx",
        FileFormat.Csv => ".csv",
        FileFormat.Json => ".json",
        _ => ".pdf"
    };

    public static string Filter(FileFormat format) => format switch
    {
        FileFormat.Excel => "Excel workbook (*.xlsx)|*.xlsx",
        FileFormat.Csv => "CSV file (*.csv)|*.csv",
        FileFormat.Json => "JSON file (*.json)|*.json",
        _ => "PDF document (*.pdf)|*.pdf"
    };

    // ------------------------------------------------------------------ reading

    /// <summary>Reads an import file. Throws <see cref="InvalidDataException"/> with a message for the user.</summary>
    public static TabularData Read(string path, IProgress<string>? progress = null)
    {
        var bytes = File.ReadAllBytes(path);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var name = Path.GetFileName(path);

        if (bytes.Length == 0) throw new InvalidDataException("The file is empty.");
        if (ext == ".xls" || Xlsx.IsLegacyXls(bytes))
            throw new InvalidDataException(
                "This is an old Excel 97–2003 (.xls) workbook, which ExamCore cannot read.\n\n" +
                "Open it in Excel and use File → Save As → \"Excel Workbook (*.xlsx)\", then import the .xlsx file.");

        bool isZip = bytes.Length > 4 && bytes[0] == 0x50 && bytes[1] == 0x4B;
        if (ext == ".xlsx" || ext == ".xlsm" || isZip)
        {
            progress?.Report("Reading Excel workbook…");
            List<(int, string[])> rows;
            try
            {
                using var ms = new MemoryStream(bytes);
                rows = Xlsx.Read(ms, n => progress?.Report($"Reading Excel workbook… {n:N0} rows"));
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Xml.XmlException)
            {
                throw new InvalidDataException("The Excel file could not be read. Make sure it is a valid .xlsx workbook and is not password protected.\n\n" + ex.Message);
            }
            return FromRows(name, "xlsx", hash, rows);
        }

        var text = Decode(bytes);
        if (ext == ".json" || text.TrimStart().StartsWith('[') || text.TrimStart().StartsWith('{'))
        {
            progress?.Report("Reading JSON…");
            return ReadJson(name, hash, text);
        }

        progress?.Report("Reading CSV…");
        return FromRows(name, "csv", hash, Csv.ParseWithLines(text));
    }

    private static TabularData FromRows(string name, string type, string hash, List<(int, string[])> rows)
    {
        if (rows.Count == 0) throw new InvalidDataException("The file does not contain any rows.");
        var data = new TabularData { FileName = name, FileType = type, FileHash = hash };
        var header = rows[0].Item2;
        foreach (var h in header) data.Headers.Add(h.Trim());
        // Blank header cells get a placeholder so their values are still visible in the preview.
        for (int i = 0; i < data.Headers.Count; i++)
            if (data.Headers[i].Length == 0) data.Headers[i] = $"Column{i + 1}";
        for (int i = 1; i < rows.Count; i++) data.Rows.Add(rows[i]);
        if (data.Rows.Count == 0) throw new InvalidDataException("The file has a header row but no data rows.");
        return data;
    }

    private static TabularData ReadJson(string name, string hash, string text)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex) { throw new InvalidDataException($"The JSON file is not valid: {ex.Message}"); }

        using (doc)
        {
            var root = doc.RootElement;
            JsonElement array = root;
            if (root.ValueKind == JsonValueKind.Object)
            {
                // Accept { "questions": [...] }, { "students": [...] }, { "data": [...] } etc.
                var arrayProperty = root.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Array);
                if (arrayProperty.Value.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("The JSON file must contain an array of records, for example [ { \"QuestionText\": \"…\" } ].");
                array = arrayProperty.Value;
            }
            if (array.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The JSON file must contain an array of records.");

            var data = new TabularData { FileName = name, FileType = "json", FileHash = hash };
            var records = new List<Dictionary<string, string>>();
            foreach (var item in array.EnumerateArray())
            {
                var record = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (item.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in item.EnumerateObject())
                    {
                        if (!data.Headers.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) data.Headers.Add(p.Name);
                        record[p.Name] = p.Value.ValueKind switch
                        {
                            JsonValueKind.String => p.Value.GetString() ?? "",
                            JsonValueKind.Null or JsonValueKind.Undefined => "",
                            JsonValueKind.True => "true",
                            JsonValueKind.False => "false",
                            JsonValueKind.Array => string.Join(", ", p.Value.EnumerateArray().Select(v => v.ToString())),
                            _ => p.Value.ToString()
                        };
                    }
                }
                records.Add(record);
            }

            // JSON "row numbers" are the item's position in the array (1 = first record).
            for (int i = 0; i < records.Count; i++)
            {
                var cells = data.Headers.Select(h => records[i].TryGetValue(h, out var v) ? v : "").ToArray();
                if (cells.All(string.IsNullOrWhiteSpace)) continue;
                data.Rows.Add((i + 1, cells));
            }
            if (data.Rows.Count == 0) throw new InvalidDataException("The JSON file does not contain any records.");
            return data;
        }
    }

    /// <summary>UTF-8 (with or without BOM) or UTF-16; files saved by older Excel as ANSI fall back to Latin-1.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    // ------------------------------------------------------------------ writing

    public sealed record Table(string Title, IReadOnlyList<string> Headers, IReadOnlyList<object?[]> Rows, IReadOnlyList<string>? Notes = null);

    /// <summary>Writes one or more tables. CSV, JSON and PDF use the first table; Excel writes one sheet per table.</summary>
    public static void Write(string path, FileFormat format, params Table[] tables)
    {
        if (tables.Length == 0) throw new ArgumentException("Nothing to write.", nameof(tables));
        var table = tables[0];
        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
        {
            switch (format)
            {
                case FileFormat.Excel:
                    Xlsx.Write(stream, tables.Select(t => new Xlsx.Sheet(t.Title, t.Headers, t.Rows, Widths(t))).ToArray());
                    break;
                case FileFormat.Csv:
                    using (var w = new StreamWriter(stream, new UTF8Encoding(true)))
                    {
                        w.WriteLine(Csv.Line(table.Headers));
                        foreach (var row in table.Rows) w.WriteLine(Csv.Line(row.Select(CellText)));
                    }
                    break;
                case FileFormat.Json:
                    WriteJson(stream, table);
                    break;
                default:
                    PdfReport.Write(stream, table.Title, table.Notes ?? Array.Empty<string>(), table.Headers,
                        table.Rows.Select(r => r.Select(c => (string?)CellText(c)).ToArray()).ToList());
                    break;
            }
        }
        // Write to a temporary file first so a failed export never leaves a half-written file.
        File.Move(tmp, path, overwrite: true);
    }

    private static void WriteJson(Stream stream, Table table)
    {
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        });
        w.WriteStartArray();
        foreach (var row in table.Rows)
        {
            w.WriteStartObject();
            for (int c = 0; c < table.Headers.Count; c++)
            {
                var name = JsonName(table.Headers[c]);
                var value = c < row.Length ? row[c] : null;
                switch (value)
                {
                    case null: w.WriteNull(name); break;
                    case bool b: w.WriteBoolean(name, b); break;
                    case int i: w.WriteNumber(name, i); break;
                    case long l: w.WriteNumber(name, l); break;
                    case decimal d: w.WriteNumber(name, d); break;
                    case double d: w.WriteNumber(name, d); break;
                    case DateTime dt: w.WriteString(name, dt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)); break;
                    default: w.WriteString(name, Convert.ToString(value, CultureInfo.InvariantCulture)); break;
                }
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>"Roll number" → "RollNumber" so JSON exports can be re-imported.</summary>
    public static string JsonName(string header)
    {
        var parts = header.Split(new[] { ' ', '/', '-', '(', ')', '%', '.' }, StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    public static string CellText(object? value) => value switch
    {
        null => "",
        DateTime dt => dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        bool b => b ? "Yes" : "No",
        decimal d => d.ToString("0.##", CultureInfo.InvariantCulture),
        double d => d.ToString("0.##", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };

    private static double[] Widths(Table t)
    {
        var widths = new double[t.Headers.Count];
        for (int c = 0; c < widths.Length; c++)
        {
            int longest = t.Headers[c].Length;
            foreach (var row in t.Rows.Take(200))
                if (c < row.Length) longest = Math.Max(longest, CellText(row[c]).Length);
            widths[c] = Math.Clamp(longest + 3, 10, 70);
        }
        return widths;
    }
}
