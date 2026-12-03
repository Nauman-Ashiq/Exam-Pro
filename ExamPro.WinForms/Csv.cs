using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ExamPro.WinForms;

/// <summary>Minimal RFC 4180 CSV reader/writer (quoted fields, embedded commas, quotes and newlines).</summary>
public static class Csv
{
    public static List<string[]> Parse(string text) => ParseWithLines(text).Select(r => r.Cells).ToList();

    /// <summary>Parses CSV and keeps the line number each record starts on (1-based), for error messages.</summary>
    public static List<(int Line, string[] Cells)> ParseWithLines(string text)
    {
        var rows = new List<(int, string[])>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        int line = 1, recordStart = 1;

        if (text.Length > 0 && text[0] == '﻿') text = text[1..];

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else
                {
                    if (c == '\n') line++;
                    if (c != '\r') field.Append(c);
                }
                continue;
            }

            switch (c)
            {
                case '"':
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    AddRow(rows, recordStart, row);
                    row = new List<string>();
                    line++;
                    recordStart = line;
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            AddRow(rows, recordStart, row);
        }

        return rows;
    }

    private static void AddRow(List<(int, string[])> rows, int line, List<string> row)
    {
        // Skip completely empty lines.
        if (row.All(string.IsNullOrWhiteSpace)) return;
        rows.Add((line, row.ToArray()));
    }

    public static string Escape(string? value)
    {
        value ??= "";
        // Guard against spreadsheet formula injection when the file is opened in Excel.
        if (value.Length > 0 && "=+-@".Contains(value[0])) value = "'" + value;
        return value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    public static string Line(IEnumerable<string?> values) => string.Join(",", values.Select(Escape));
}
