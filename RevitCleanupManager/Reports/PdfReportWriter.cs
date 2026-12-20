using System.IO;
using System.Linq;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Reports
{
    internal static class PdfReportWriter
    {
        public static void Write(ScanResult s, string path)
        {
            var h = s.Health;
            int pass = ReportData.Count(s, CheckStatus.Pass);
            int fail = ReportData.Count(s, CheckStatus.Fail);
            int skip = ReportData.Count(s, CheckStatus.Skipped);

            var p = new PdfBuilder { FooterLeft = "Revit Cleanup Manager - Model Health Report - " + s.ModelName };
            p.NewPage();

            // ---- banner
            p.Rect(0, PdfBuilder.PageH - 78, PdfBuilder.PageW, 78, 0x1F3A5F);
            p.Text(PdfBuilder.Margin, PdfBuilder.PageH - 40, "Model Health Report", 24, true, 0xFFFFFF);
            p.Text(PdfBuilder.Margin, PdfBuilder.PageH - 62, "Revit Cleanup Manager  |  check set: " + s.CheckSetName, 10, false, 0xC8D4E3);

            // ---- score box
            int scoreColor = h.Score >= 90 ? 0x2E7D32 : h.Score >= 75 ? 0x689F38 : h.Score >= 60 ? 0xF9A825 : h.Score >= 40 ? 0xEF6C00 : 0xC62828;
            float bx = PdfBuilder.PageW - PdfBuilder.Margin - 130, by = PdfBuilder.PageH - 190;
            p.Rect(bx, by, 130, 95, scoreColor);
            p.Text(bx + 14, by + 48, h.Score.ToString(), 44, true, 0xFFFFFF);
            p.Text(bx + 14, by + 28, "of 100", 10, false, 0xFFFFFF);
            p.Text(bx + 14, by + 12, "Grade " + h.Grade, 14, true, 0xFFFFFF);

            // ---- model info
            float y = PdfBuilder.PageH - 106;
            void Info(string k, string v)
            {
                p.Text(PdfBuilder.Margin, y, k, 10, true, 0x6B7785);
                p.Text(PdfBuilder.Margin + 95, y, v, 10, false, 0x111111);
                y -= 16;
            }
            Info("Model", s.ModelName);
            Info("Path", string.IsNullOrEmpty(s.ModelPath) ? "(not saved / cloud model)" : s.ModelPath);
            Info("Revit version", s.RevitVersion);
            Info("Checked", s.ScannedAt.ToString("yyyy-MM-dd HH:mm") + "  by " + s.ScannedBy);
            Info("Result", $"{pass} passed, {fail} failed, {skip} skipped of {s.Checks.Count} checks");
            p.Y = y - 12;

            // ---- check results
            p.Heading("Check results");
            var rows = s.Checks.Select(c => new[]
            {
                c.StatusText, c.Category.Substring(c.Category.IndexOf(' ') + 1), c.Name, c.ResultText, c.LimitText, c.SeverityText, c.Info
            }).ToList();
            p.Table(new[] { 9f, 17f, 22f, 10f, 10f, 9f, 40f },
                new[] { "Status", "Category", "Check", "Result", "Limit", "Severity", "What to do" }, rows, statusCol: 0);

            // ---- failed checks: elements
            var failed = s.Checks.Where(c => c.Status == CheckStatus.Fail).ToList();
            if (failed.Count > 0)
            {
                p.Heading("Failed checks - elements to fix");
                foreach (var c in failed)
                {
                    p.Paragraph($"{c.Name}: {c.ResultText} ({c.LimitText}, {c.SeverityText})", 10, true, 0xB3261E);
                    if (c.Elements.Count == 0) { p.Paragraph("No individual elements to list for this check.", 8.5f); continue; }
                    const int cap = 40;
                    var er = c.Elements.Take(cap).Select(e => new[] { e.IdText, e.Category, e.Name, e.Level, e.Role }).ToList();
                    p.Table(new[] { 10f, 20f, 40f, 15f, 15f }, new[] { "Element Id", "Category", "Name / type", "Level", "Role" }, er, fs: 8f);
                    if (c.Elements.Count > cap)
                        p.Paragraph($"... and {c.Elements.Count - cap} more (see the Excel or HTML report for the full list).", 8.5f, false, 0x6B7785);
                }
            }

            // ---- warnings
            var warns = ReportData.Warnings(s).ToList();
            p.Heading($"Revit warnings ({warns.Count})");
            if (warns.Count == 0) p.Paragraph("No warnings in the model.");
            else
            {
                const int cap = 300;
                var wr = warns.Take(cap).Select(w => new[] { w.TypeOrCategory, w.Reason, ReportData.ElementIds(w, 8) }).ToList();
                p.Table(new[] { 9f, 61f, 30f }, new[] { "Severity", "Description", "Element Ids" }, wr, fs: 8f);
                if (warns.Count > cap) p.Paragraph($"... and {warns.Count - cap} more warnings.", 8.5f, false, 0x6B7785);
            }

            // ---- inventory
            p.Heading("Model inventory");
            p.Table(new[] { 60f, 20f }, new[] { "Item", "Count" },
                ReportData.Inventory(s).Select(kv => new[] { kv.Key, kv.Value }).ToList());

            File.WriteAllBytes(path, p.Build());
        }
    }
}
