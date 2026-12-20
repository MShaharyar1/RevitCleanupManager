using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Reports
{
    /// <summary>
    /// Minimal, dependency-free .xlsx writer (OOXML in a zip). No extra DLLs are shipped,
    /// so nothing can clash with the assemblies Revit already loads.
    /// </summary>
    internal static class XlsxReportWriter
    {
        // style ids (see styles.xml below)
        private const int Normal = 0, HeadS = 1, Wrap = 2, Pass = 3, Fail = 4, Title = 5, Bold = 6, Skip = 7, Label = 8;

        private sealed class Cell { public object? V; public int S; public Cell(object? v, int s = Wrap) { V = v; S = s; } }
        private sealed class Sheet
        {
            public string Name = "";
            public List<List<Cell>> Rows = new();
            public double[] Widths = Array.Empty<double>();
            public int HeaderRow;      // 1-based; 0 = none (freeze pane + filter)
            public bool Grid = true;
        }

        public static void Write(ScanResult s, string path)
        {
            var sheets = new List<Sheet> { Summary(s), Checks(s), Failing(s), Warnings(s), Inventory(s) };
            if (File.Exists(path)) File.Delete(path);

            using var fs = File.Create(path);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

            Put(zip, "[Content_Types].xml", ContentTypes(sheets.Count));
            Put(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            Put(zip, "xl/workbook.xml", Workbook(sheets));
            Put(zip, "xl/_rels/workbook.xml.rels", WorkbookRels(sheets.Count));
            Put(zip, "xl/styles.xml", Styles);
            for (int i = 0; i < sheets.Count; i++)
                Put(zip, $"xl/worksheets/sheet{i + 1}.xml", SheetXml(sheets[i]));
        }

        // ------------------------------------------------------------ sheets
        private static Sheet Summary(ScanResult s)
        {
            var h = s.Health;
            var sh = new Sheet { Name = "Summary", Grid = false, Widths = new[] { 26.0, 70.0 } };
            sh.Rows.Add(new() { new Cell("Model Health Report", Title) });
            sh.Rows.Add(new() { new Cell("") });
            void Row(string k, object? v, int st = Wrap) => sh.Rows.Add(new() { new Cell(k, Label), new Cell(v, st) });
            Row("Model", s.ModelName, Bold);
            Row("Path", string.IsNullOrEmpty(s.ModelPath) ? "(not saved / cloud model)" : s.ModelPath);
            Row("Revit version", s.RevitVersion);
            Row("Checked", s.ScannedAt.ToString("yyyy-MM-dd HH:mm"));
            Row("Checked by", s.ScannedBy);
            Row("Check set", s.CheckSetName);
            Row("Health score", h.Score, Bold);
            Row("Grade", h.Grade, Bold);
            Row("Checks run", s.Checks.Count);
            Row("Passed", ReportData.Count(s, CheckStatus.Pass), Pass);
            Row("Failed", ReportData.Count(s, CheckStatus.Fail), Fail);
            Row("Skipped", ReportData.Count(s, CheckStatus.Skipped), Skip);
            return sh;
        }

        private static Sheet Checks(ScanResult s)
        {
            var sh = new Sheet { Name = "Health Checks", HeaderRow = 1, Widths = new[] { 11.0, 28.0, 34.0, 12.0, 12.0, 11.0, 10.0, 60.0 } };
            sh.Rows.Add(Head("Status", "Category", "Check", "Result", "Limit", "Severity", "Failing", "What to do"));
            foreach (var c in s.Checks)
                sh.Rows.Add(new()
                {
                    new Cell(c.StatusText, c.Status == CheckStatus.Pass ? Pass : c.Status == CheckStatus.Fail ? Fail : Skip),
                    new Cell(c.Category.Substring(c.Category.IndexOf(' ') + 1)),
                    new Cell(c.Name), new Cell(c.ResultText), new Cell(c.LimitText), new Cell(c.SeverityText),
                    new Cell(c.FailingCount), new Cell(c.Info)
                });
            return sh;
        }

        private static Sheet Failing(ScanResult s)
        {
            var sh = new Sheet { Name = "Failing Elements", HeaderRow = 1, Widths = new[] { 34.0, 11.0, 12.0, 24.0, 44.0, 18.0, 10.0 } };
            sh.Rows.Add(Head("Check", "Severity", "Element Id", "Category", "Name / type", "Level", "Role"));
            foreach (var c in s.Checks.Where(c => c.Status == CheckStatus.Fail))
                foreach (var e in c.Elements)
                    sh.Rows.Add(new()
                    {
                        new Cell(c.Name), new Cell(c.SeverityText), new Cell(e.IdText), new Cell(e.Category),
                        new Cell(e.Name), new Cell(e.Level), new Cell(e.Role)
                    });
            return sh;
        }

        private static Sheet Warnings(ScanResult s)
        {
            var sh = new Sheet { Name = "Revit Warnings", HeaderRow = 1, Widths = new[] { 10.0, 80.0, 12.0, 60.0 } };
            sh.Rows.Add(Head("Severity", "Description", "Elements", "Element Ids"));
            foreach (var w in ReportData.Warnings(s))
                sh.Rows.Add(new() { new Cell(w.TypeOrCategory), new Cell(w.Reason), new Cell(w.Elements.Count), new Cell(ReportData.ElementIds(w, 25)) });
            return sh;
        }

        private static Sheet Inventory(ScanResult s)
        {
            var sh = new Sheet { Name = "Inventory", HeaderRow = 1, Widths = new[] { 34.0, 16.0 } };
            sh.Rows.Add(Head("Item", "Count"));
            foreach (var kv in ReportData.Inventory(s)) sh.Rows.Add(new() { new Cell(kv.Key), new Cell(kv.Value) });
            return sh;
        }

        private static List<Cell> Head(params string[] t) => t.Select(x => new Cell(x, HeadS)).ToList();

        // ------------------------------------------------------------ xml
        private static string SheetXml(Sheet sh)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\"");
            if (!sh.Grid) sb.Append(" showGridLines=\"0\"");
            sb.Append(">");
            if (sh.HeaderRow > 0)
                sb.Append("<pane ySplit=\"").Append(sh.HeaderRow).Append("\" topLeftCell=\"A").Append(sh.HeaderRow + 1).Append("\" activePane=\"bottomLeft\" state=\"frozen\"/>");
            sb.Append("</sheetView></sheetViews><cols>");
            for (int i = 0; i < sh.Widths.Length; i++)
                sb.Append("<col min=\"").Append(i + 1).Append("\" max=\"").Append(i + 1).Append("\" width=\"")
                  .Append(sh.Widths[i].ToString(CultureInfo.InvariantCulture)).Append("\" customWidth=\"1\"/>");
            sb.Append("</cols><sheetData>");

            int maxCol = 1;
            for (int r = 0; r < sh.Rows.Count; r++)
            {
                sb.Append("<row r=\"").Append(r + 1).Append("\">");
                var row = sh.Rows[r];
                maxCol = Math.Max(maxCol, row.Count);
                for (int c = 0; c < row.Count; c++)
                {
                    var cell = row[c];
                    string refAddr = Col(c) + (r + 1);
                    if (cell.V is int || cell.V is double || cell.V is long)
                        sb.Append("<c r=\"").Append(refAddr).Append("\" s=\"").Append(cell.S).Append("\"><v>")
                          .Append(Convert.ToString(cell.V, CultureInfo.InvariantCulture)).Append("</v></c>");
                    else
                        sb.Append("<c r=\"").Append(refAddr).Append("\" s=\"").Append(cell.S).Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                          .Append(Esc(Convert.ToString(cell.V, CultureInfo.InvariantCulture) ?? "")).Append("</t></is></c>");
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData>");
            if (sh.HeaderRow > 0 && sh.Rows.Count > sh.HeaderRow)
                sb.Append("<autoFilter ref=\"A").Append(sh.HeaderRow).Append(":").Append(Col(sh.Widths.Length - 1)).Append(sh.Rows.Count).Append("\"/>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        private static string Col(int i)
        {
            string s = "";
            for (i++; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s;
            return s;
        }

        private static string Esc(string t)
        {
            var sb = new StringBuilder(t.Length);
            foreach (char ch in t)
            {
                if (ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r') continue;
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }

        private static string ContentTypes(int n)
        {
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= n; i++)
                sb.Append("<Override PartName=\"/xl/worksheets/sheet").Append(i).Append(".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            return sb.Append("</Types>").ToString();
        }

        private static string Workbook(List<Sheet> sheets)
        {
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
            for (int i = 0; i < sheets.Count; i++)
                sb.Append("<sheet name=\"").Append(Esc(sheets[i].Name)).Append("\" sheetId=\"").Append(i + 1).Append("\" r:id=\"rId").Append(i + 1).Append("\"/>");
            return sb.Append("</sheets></workbook>").ToString();
        }

        private static string WorkbookRels(int n)
        {
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= n; i++)
                sb.Append("<Relationship Id=\"rId").Append(i).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet").Append(i).Append(".xml\"/>");
            sb.Append("<Relationship Id=\"rId").Append(n + 1).Append("\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            return sb.Append("</Relationships>").ToString();
        }

        private static void Put(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name);
            using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            w.Write(content);
        }

        // fonts: 0 normal, 1 bold white, 2 bold 16, 3 bold
        // fills: 0 none, 1 gray125, 2 navy, 3 green, 4 red, 5 (unused), 6 light grey
        private const string Styles =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"4\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"16\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"7\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F3A5F\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFC6EFCE\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFFC7CE\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFFEB9C\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE7EAEE\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
            "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>" +
            "<border><left style=\"thin\"><color rgb=\"FFBFC5CC\"/></left><right style=\"thin\"><color rgb=\"FFBFC5CC\"/></right><top style=\"thin\"><color rgb=\"FFBFC5CC\"/></top><bottom style=\"thin\"><color rgb=\"FFBFC5CC\"/></bottom><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"9\">" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +                                                                                          // 0 normal
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\" wrapText=\"1\"/></xf>" + // 1 head
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" +    // 2 wrap
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"top\"/></xf>" + // 3 pass
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"top\"/></xf>" + // 4 fail
            "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +                                                                            // 5 title
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" horizontal=\"left\"/></xf>" + // 6 bold
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"6\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"top\"/></xf>" + // 7 skip
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"6\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +                                           // 8 label
            "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
    }
}
