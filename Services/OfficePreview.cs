using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileMaster.Services;

/// <summary>
/// Dependency-free text previews for Office Open XML (docx/xlsx/pptx) and OpenDocument (odt/ods/odp) files.
/// Reads the zip package directly, so it is fast and works without Office installed.
/// Legacy binary formats (.doc/.xls/.ppt) are not parsed and return null.
/// </summary>
public static class OfficePreview
{
    public sealed record Result(string Text, string Caption);

    private const int MaxCols = 14;
    private const int MaxCellWidth = 28;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    public static Task<Result?> ExtractAsync(string path, int maxLines, CancellationToken ct) =>
        Task.Run(() => Extract(path, maxLines, ct), ct);

    private static Result? Extract(string path, int maxLines, CancellationToken ct)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            return ext switch
            {
                ".docx" or ".docm" or ".dotx" => Docx(zip, maxLines, ct),
                ".xlsx" or ".xlsm" or ".xltx" => Xlsx(zip, maxLines, ct),
                ".pptx" or ".pptm" or ".potx" or ".ppsx" => Pptx(zip, maxLines, ct),
                ".odt" or ".ods" or ".odp" => Odf(zip, ext, maxLines, ct),
                _ => null,
            };
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    // ---------------------------------------------------------------- Word

    private static Result? Docx(ZipArchive zip, int maxLines, CancellationToken ct)
    {
        var entry = zip.GetEntry("word/document.xml");
        if (entry is null) return null;

        using var stream = entry.Open();
        using var xr = XmlReader.Create(stream, Settings);

        var sb = new StringBuilder();
        int paragraphs = 0, cellDepth = 0;
        bool read = true, truncated = false;

        while (read ? xr.Read() : !xr.EOF)
        {
            read = true;
            ct.ThrowIfCancellationRequested();

            if (xr.NodeType == XmlNodeType.Element)
            {
                switch (xr.LocalName)
                {
                    case "t": sb.Append(xr.ReadElementContentAsString()); read = false; break;
                    case "tab": sb.Append('\t'); break;
                    case "br" or "cr": sb.Append('\n'); break;
                    case "tc" when !xr.IsEmptyElement: cellDepth++; break;
                }
            }
            else if (xr.NodeType == XmlNodeType.EndElement)
            {
                switch (xr.LocalName)
                {
                    case "p":
                        sb.Append(cellDepth > 0 ? ' ' : '\n');
                        if (++paragraphs >= maxLines) truncated = true;
                        break;
                    case "tc": cellDepth--; sb.Append(" │ "); break;
                    case "tr": sb.Append('\n'); break;
                }

                if (truncated) break;
            }
        }

        return new Result(Tidy(sb.ToString(), truncated), $"Word · {paragraphs}{(truncated ? "+" : "")} paragraph(s) · Space to open");
    }

    // ---------------------------------------------------------------- Excel

    private static Result? Xlsx(ZipArchive zip, int maxLines, CancellationToken ct)
    {
        var sheetNames = new List<string>();
        if (zip.GetEntry("xl/workbook.xml") is { } wb)
        {
            using var s = wb.Open();
            sheetNames = XDocument.Load(s).Descendants()
                .Where(e => e.Name.LocalName == "sheet")
                .Select(e => (string?)e.Attribute("name") ?? "")
                .ToList();
        }

        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            using var s = ss.Open();
            using var xr = XmlReader.Create(s, Settings);
            while (xr.Read() && shared.Count < 200_000)
            {
                ct.ThrowIfCancellationRequested();
                if (xr.NodeType != XmlNodeType.Element || xr.LocalName != "si") continue;
                using var sub = xr.ReadSubtree();
                var sb = new StringBuilder();
                bool read = true;
                while (read ? sub.Read() : !sub.EOF)
                {
                    read = true;
                    if (sub.NodeType == XmlNodeType.Element && sub.LocalName == "t")
                    {
                        sb.Append(sub.ReadElementContentAsString());
                        read = false;
                    }
                }

                shared.Add(sb.ToString());
            }
        }

        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal))
                          .OrderBy(e => e.FullName, StringComparer.Ordinal).FirstOrDefault();
        if (sheetEntry is null) return null;

        var rows = new SortedDictionary<int, SortedDictionary<int, string>>();
        int maxCol = 0;
        bool truncated = false;

        using (var stream = sheetEntry.Open())
        using (var xr = XmlReader.Create(stream, Settings))
        {
            while (xr.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (xr.NodeType != XmlNodeType.Element || xr.LocalName != "c") continue;

                var reference = xr.GetAttribute("r") ?? "";
                var type = xr.GetAttribute("t");
                if (!TryParseRef(reference, out int row, out int col)) continue;
                if (row > maxLines) { truncated = true; break; }

                string? v = null, inline = null;
                if (!xr.IsEmptyElement)
                {
                    using var sub = xr.ReadSubtree();
                    var inl = new StringBuilder();
                    bool read = true;
                    while (read ? sub.Read() : !sub.EOF)
                    {
                        read = true;
                        if (sub.NodeType != XmlNodeType.Element) continue;
                        if (sub.LocalName == "v") { v = sub.ReadElementContentAsString(); read = false; }
                        else if (sub.LocalName == "t") { inl.Append(sub.ReadElementContentAsString()); read = false; }
                    }

                    if (inl.Length > 0) inline = inl.ToString();
                }

                var text = type switch
                {
                    "s" when int.TryParse(v, out int idx) && idx >= 0 && idx < shared.Count => shared[idx],
                    "inlineStr" => inline ?? "",
                    "b" => v == "1" ? "TRUE" : "FALSE",
                    _ => v is not null && double.TryParse(v, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double d)
                        ? d.ToString("G10", System.Globalization.CultureInfo.InvariantCulture)
                        : v ?? inline ?? "",
                };

                if (text.Length == 0 || col > MaxCols) continue;
                text = text.Replace('\n', ' ').Replace('\r', ' ');
                if (!rows.TryGetValue(row, out var cells)) rows[row] = cells = new SortedDictionary<int, string>();
                cells[col] = text;
                if (col > maxCol) maxCol = col;
            }
        }

        if (rows.Count == 0)
            return new Result("(empty sheet)", $"Excel · {sheetNames.FirstOrDefault() ?? "Sheet1"}");

        var widths = new int[maxCol + 1];
        foreach (var cells in rows.Values)
            foreach (var (c, t) in cells)
                widths[c] = Math.Min(MaxCellWidth, Math.Max(widths[c], t.Length));

        var outp = new StringBuilder();
        outp.Append("     ");
        for (int c = 1; c <= maxCol; c++)
            outp.Append(' ').Append(ColumnName(c).PadRight(Math.Max(1, widths[c]))).Append("  ");
        outp.Append('\n');

        foreach (var (rowNum, cells) in rows)
        {
            outp.Append(rowNum.ToString().PadLeft(4)).Append(' ');
            for (int c = 1; c <= maxCol; c++)
            {
                cells.TryGetValue(c, out var t);
                t ??= "";
                if (t.Length > widths[c]) t = t[..Math.Max(0, widths[c] - 1)] + "…";
                outp.Append(' ').Append(t.PadRight(Math.Max(1, widths[c]))).Append("  ");
            }

            outp.Append('\n');
        }

        if (truncated) outp.Append("…\n");
        var name = sheetNames.FirstOrDefault() ?? "Sheet1";
        return new Result(outp.ToString(), $"Excel · {name}{(sheetNames.Count > 1 ? $" (+{sheetNames.Count - 1} more sheets)" : "")} · Space to open");
    }

    private static bool TryParseRef(string reference, out int row, out int col)
    {
        row = 0; col = 0;
        int i = 0;
        for (; i < reference.Length && char.IsLetter(reference[i]); i++)
            col = col * 26 + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
        return i > 0 && i < reference.Length && int.TryParse(reference.AsSpan(i), out row);
    }

    private static string ColumnName(int col)
    {
        var sb = new StringBuilder();
        for (; col > 0; col = (col - 1) / 26) sb.Insert(0, (char)('A' + (col - 1) % 26));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- PowerPoint

    private static Result? Pptx(ZipArchive zip, int maxLines, CancellationToken ct)
    {
        var slides = zip.Entries
            .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.Ordinal) && e.FullName.EndsWith(".xml"))
            .Select(e => (Entry: e, N: int.TryParse(Path.GetFileNameWithoutExtension(e.Name)["slide".Length..], out int n) ? n : int.MaxValue))
            .OrderBy(x => x.N)
            .ToList();
        if (slides.Count == 0) return null;

        var sb = new StringBuilder();
        int lines = 0, shown = 0;
        foreach (var (entry, n) in slides)
        {
            ct.ThrowIfCancellationRequested();
            if (lines >= maxLines) break;
            sb.Append("── Slide ").Append(n).Append(" ──\n");
            using var s = entry.Open();
            using var xr = XmlReader.Create(s, Settings);
            bool read = true;
            while (read ? xr.Read() : !xr.EOF)
            {
                read = true;
                if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "t") { sb.Append(xr.ReadElementContentAsString()); read = false; }
                else if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "br") sb.Append('\n');
                else if (xr.NodeType == XmlNodeType.EndElement && xr.LocalName == "p") { sb.Append('\n'); lines++; }
            }

            sb.Append('\n');
            shown++;
        }

        return new Result(Tidy(sb.ToString(), shown < slides.Count),
            $"PowerPoint · {slides.Count} slide(s) · Space to open");
    }

    // ---------------------------------------------------------------- OpenDocument

    private static Result? Odf(ZipArchive zip, string ext, int maxLines, CancellationToken ct)
    {
        var entry = zip.GetEntry("content.xml");
        if (entry is null) return null;

        using var stream = entry.Open();
        using var xr = XmlReader.Create(stream, Settings);
        var sb = new StringBuilder();
        int lines = 0;
        bool truncated = false;

        while (xr.Read() && !truncated)
        {
            ct.ThrowIfCancellationRequested();
            switch (xr.NodeType)
            {
                case XmlNodeType.Text or XmlNodeType.SignificantWhitespace:
                    sb.Append(xr.Value);
                    break;
                case XmlNodeType.Element:
                    if (xr.LocalName == "tab") sb.Append('\t');
                    else if (xr.LocalName == "line-break") sb.Append('\n');
                    else if (xr.LocalName == "s") sb.Append(' ');
                    else if (xr.LocalName == "page" && ext == ".odp") sb.Append("── Slide ──\n");
                    break;
                case XmlNodeType.EndElement:
                    if (xr.LocalName is "p" or "h" or "table-row") { sb.Append('\n'); truncated = ++lines >= maxLines; }
                    else if (xr.LocalName == "table-cell") sb.Append('\t');
                    break;
            }
        }

        var kind = ext switch { ".odt" => "Writer", ".ods" => "Calc", _ => "Impress" };
        return new Result(Tidy(sb.ToString(), truncated), $"OpenDocument {kind} · Space to open");
    }

    private static string Tidy(string text, bool truncated)
    {
        text = text.Replace("\r", "").TrimEnd();
        while (text.Contains("\n\n\n")) text = text.Replace("\n\n\n", "\n\n");
        return truncated ? text + "\n…" : text;
    }
}
