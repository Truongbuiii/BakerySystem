using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Components.Forms;

namespace BakerySystem.WebAdmin.Services;

/// <summary>
/// Tiện ích đọc dữ liệu dạng bảng từ file Excel (.xlsx) và CSV/TXT không cần thư viện ngoài.
/// </summary>
public static class ExcelSheetReader
{
    public static async Task<List<string[]>> ReadRowsAsync(IBrowserFile file, long maxAllowedSize = 5 * 1024 * 1024)
    {
        var ext = Path.GetExtension(file.Name)?.ToLowerInvariant() ?? string.Empty;
        using var stream = file.OpenReadStream(maxAllowedSize);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        buffer.Position = 0;

        if (ext == ".xlsx")
            return ReadXlsxRows(buffer);

        return ReadDelimitedRows(buffer);
    }

    public static bool TryParseExcelDate(string? raw, out DateTime result)
    {
        result = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var text = raw.Trim();
        string[] formats =
        [
            "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "d-M-yyyy",
            "MM/dd/yyyy", "M/d/yyyy", "yyyy/MM/dd"
        ];
        if (DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
            return true;

        if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var oaDate) && oaDate > 20000 && oaDate < 90000)
        {
            result = DateTime.FromOADate(oaDate);
            return true;
        }

        return DateTime.TryParse(text, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out result)
            || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
    }

    private static List<string[]> ReadXlsxRows(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

        var sharedStrings = new List<string>();
        var sharedEntry = archive.GetEntry("xl/sharedStrings.xml");
        if (sharedEntry is not null)
        {
            using var ssStream = sharedEntry.Open();
            var ssDoc = XDocument.Load(ssStream);
            XNamespace ns = ssDoc.Root?.Name.Namespace ?? XNamespace.None;
            foreach (var si in ssDoc.Descendants(ns + "si"))
            {
                var sb = new StringBuilder();
                foreach (var t in si.Descendants(ns + "t"))
                    sb.Append(t.Value);
                sharedStrings.Add(sb.ToString());
            }
        }

        var sheetEntry = archive.GetEntry("xl/worksheets/sheet1.xml")
            ?? archive.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Không tìm thấy trang tính (worksheet) hợp lệ trong file Excel (.xlsx).");

        using var sheetStream = sheetEntry.Open();
        var doc = XDocument.Load(sheetStream);
        XNamespace sNs = doc.Root?.Name.Namespace ?? XNamespace.None;

        var rows = new List<string[]>();
        foreach (var rowEl in doc.Descendants(sNs + "row"))
        {
            var cellValues = new Dictionary<int, string>();
            var maxCol = -1;

            foreach (var cellEl in rowEl.Elements(sNs + "c"))
            {
                var cellRef = cellEl.Attribute("r")?.Value;
                var colIdx = string.IsNullOrEmpty(cellRef) ? maxCol + 1 : GetColumnIndex(cellRef);
                if (colIdx > maxCol) maxCol = colIdx;

                var cellType = cellEl.Attribute("t")?.Value;
                string value;

                if (cellType == "s")
                {
                    var rawIdx = cellEl.Element(sNs + "v")?.Value;
                    value = int.TryParse(rawIdx, out var idx) && idx >= 0 && idx < sharedStrings.Count
                        ? sharedStrings[idx]
                        : string.Empty;
                }
                else if (cellType == "inlineStr")
                {
                    var sb = new StringBuilder();
                    foreach (var t in cellEl.Descendants(sNs + "t"))
                        sb.Append(t.Value);
                    value = sb.ToString();
                }
                else
                {
                    value = cellEl.Element(sNs + "v")?.Value ?? string.Empty;
                }

                cellValues[colIdx] = value.Trim();
            }

            if (maxCol < 0) continue;

            var rowArr = new string[maxCol + 1];
            for (var i = 0; i <= maxCol; i++)
                rowArr[i] = cellValues.TryGetValue(i, out var val) ? val : string.Empty;

            if (rowArr.Any(c => !string.IsNullOrWhiteSpace(c)))
                rows.Add(rowArr);
        }

        return rows;
    }

    private static int GetColumnIndex(string cellRef)
    {
        var index = 0;
        foreach (var ch in cellRef)
        {
            if (char.IsLetter(ch))
                index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
            else
                break;
        }
        return Math.Max(0, index - 1);
    }

    private static List<string[]> ReadDelimitedRows(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var rows = new List<string[]>();
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = ParseCsvLine(line);
            if (cols.Any(c => !string.IsNullOrWhiteSpace(c)))
                rows.Add(cols);
        }
        return rows;
    }

    private static string[] ParseCsvLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == ',' && !inQuotes)
            {
                result.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        result.Add(current.ToString().Trim());
        return result.ToArray();
    }
}
