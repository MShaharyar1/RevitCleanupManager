using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Reports
{
    internal static class HtmlReportWriter
    {
        private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

        public static void Write(ScanResult s, string path)
        {
            var h = s.Health;
            int pass = ReportData.Count(s, CheckStatus.Pass);
            int fail = ReportData.Count(s, CheckStatus.Fail);
            int skip = ReportData.Count(s, CheckStatus.Skipped);
            string color = h.Score >= 90 ? "#2e7d32" : h.Score >= 75 ? "#7cb342" : h.Score >= 60 ? "#f9a825" : h.Score >= 40 ? "#ef6c00" : "#c62828";

            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Model Health Report - ")
              .Append(E(s.ModelName)).Append("</title><style>")
              .Append(@"
body{font-family:Segoe UI,Arial,sans-serif;margin:0;background:#f4f6f8;color:#1c2733}
header{background:#1f3a5f;color:#fff;padding:22px 36px}
header h1{margin:0;font-size:26px} header div{opacity:.8;margin-top:4px}
main{padding:24px 36px;max-width:1280px;margin:auto}
.top{display:flex;gap:24px;align-items:center;flex-wrap:wrap}
.ring{width:140px;height:140px;border-radius:50%;display:flex;align-items:center;justify-content:center;
  background:conic-gradient(var(--c) calc(var(--p)*1%),#dfe4ea 0)}
.ring span{background:#fff;width:108px;height:108px;border-radius:50%;display:flex;flex-direction:column;align-items:center;justify-content:center}
.ring b{font-size:34px} .ring i{font-style:normal;color:#6b7785}
.meta td{padding:2px 14px 2px 0} .meta td:first-child{color:#6b7785}
.cards{display:flex;gap:12px;margin:20px 0;flex-wrap:wrap}
.card{background:#fff;border-radius:8px;padding:12px 20px;box-shadow:0 1px 3px rgba(0,0,0,.1);min-width:110px}
.card b{display:block;font-size:26px}
h2{margin:30px 0 10px;border-bottom:2px solid #1f3a5f;padding-bottom:4px}
table{border-collapse:collapse;width:100%;background:#fff;box-shadow:0 1px 3px rgba(0,0,0,.1)}
th{background:#1f3a5f;color:#fff;text-align:left;padding:8px 10px;font-size:13px}
td{padding:7px 10px;border-bottom:1px solid #e1e5ea;font-size:13px;vertical-align:top}
tr.grp td{background:#e8eef5;font-weight:bold}
.pill{display:inline-block;padding:2px 9px;border-radius:4px;color:#fff;font-weight:bold;font-size:11px}
.PASS{background:#2e7d32}.FAIL{background:#b3261e}.SKIPPED{background:#6b7785}
details{background:#fff;margin:8px 0;padding:8px 14px;border-radius:6px;box-shadow:0 1px 3px rgba(0,0,0,.1)}
summary{cursor:pointer;font-weight:bold}
.note{color:#6b7785;font-size:12px}
footer{text-align:center;color:#6b7785;padding:24px;font-size:12px}
@media print{body{background:#fff}details{box-shadow:none}details[open] summary~*{display:block}}
")
              .Append("</style></head><body>");

            sb.Append("<header><h1>Model Health Report</h1><div>Revit Cleanup Manager &middot; check set: ")
              .Append(E(s.CheckSetName)).Append("</div></header><main>");

            sb.Append("<div class=\"top\"><div class=\"ring\" style=\"--p:").Append(h.Score).Append(";--c:").Append(color)
              .Append("\"><span><b>").Append(h.Score).Append("</b><i>Grade ").Append(h.Grade).Append("</i></span></div>")
              .Append("<table class=\"meta\" style=\"width:auto;box-shadow:none;background:none\">")
              .Append("<tr><td>Model</td><td><b>").Append(E(s.ModelName)).Append("</b></td></tr>")
              .Append("<tr><td>Path</td><td>").Append(E(string.IsNullOrEmpty(s.ModelPath) ? "(not saved / cloud model)" : s.ModelPath)).Append("</td></tr>")
              .Append("<tr><td>Revit</td><td>").Append(E(s.RevitVersion)).Append("</td></tr>")
              .Append("<tr><td>Checked</td><td>").Append(s.ScannedAt.ToString("yyyy-MM-dd HH:mm")).Append("</td></tr>")
              .Append("<tr><td>Checked by</td><td>").Append(E(s.ScannedBy)).Append("</td></tr></table></div>");

            sb.Append("<div class=\"cards\">")
              .Append($"<div class=\"card\"><b>{s.Checks.Count}</b>Checks</div>")
              .Append($"<div class=\"card\"><b style=\"color:#2e7d32\">{pass}</b>Passed</div>")
              .Append($"<div class=\"card\"><b style=\"color:#b3261e\">{fail}</b>Failed</div>")
              .Append($"<div class=\"card\"><b style=\"color:#6b7785\">{skip}</b>Skipped</div>")
              .Append($"<div class=\"card\"><b>{h.WarningCount}</b>Revit warnings</div>")
              .Append($"<div class=\"card\"><b>{h.TotalElementCount:N0}</b>Elements</div></div>");

            // Results table
            sb.Append("<h2>Check results</h2><table><tr><th>Status</th><th>Check</th><th>Result</th><th>Limit</th><th>Severity</th><th>What to do</th></tr>");
            foreach (var g in s.Checks.GroupBy(c => c.Category))
            {
                sb.Append("<tr class=\"grp\"><td colspan=\"6\">").Append(E(g.Key.Substring(g.Key.IndexOf(' ') + 1))).Append("</td></tr>");
                foreach (var c in g)
                    sb.Append("<tr><td><span class=\"pill ").Append(c.StatusText).Append("\">").Append(c.StatusText).Append("</span></td><td>")
                      .Append(E(c.Name)).Append("</td><td>").Append(E(c.ResultText)).Append("</td><td>").Append(E(c.LimitText))
                      .Append("</td><td>").Append(c.SeverityText).Append("</td><td>").Append(E(c.Info)).Append("</td></tr>");
            }
            sb.Append("</table>");

            // Failed checks with elements
            var failed = s.Checks.Where(c => c.Status == CheckStatus.Fail).ToList();
            sb.Append("<h2>Failed checks - elements to fix</h2>");
            if (failed.Count == 0) sb.Append("<p>All checks passed.</p>");
            foreach (var c in failed)
            {
                sb.Append("<details><summary>").Append(E(c.Name)).Append(" &mdash; ").Append(E(c.ResultText))
                  .Append(" (").Append(E(c.LimitText)).Append(", ").Append(c.SeverityText).Append(")</summary>");
                if (c.Elements.Count == 0) sb.Append("<p class=\"note\">No individual elements to list for this check.</p>");
                else
                {
                    sb.Append("<table><tr><th>Element Id</th><th>Category</th><th>Name / type</th><th>Level</th><th>Role</th></tr>");
                    foreach (var el in c.Elements.Take(ReportData.MaxElementsPerCheck))
                        sb.Append("<tr><td>").Append(E(el.IdText)).Append("</td><td>").Append(E(el.Category)).Append("</td><td>")
                          .Append(E(el.Name)).Append("</td><td>").Append(E(el.Level)).Append("</td><td>").Append(E(el.Role)).Append("</td></tr>");
                    sb.Append("</table>");
                    if (c.Elements.Count > ReportData.MaxElementsPerCheck)
                        sb.Append("<p class=\"note\">Showing first ").Append(ReportData.MaxElementsPerCheck).Append(" of ").Append(c.Elements.Count).Append(" elements.</p>");
                }
                sb.Append("</details>");
            }

            // Warnings
            var warns = ReportData.Warnings(s).ToList();
            sb.Append("<h2>Revit warnings (").Append(warns.Count).Append(")</h2>");
            if (warns.Count > 0)
            {
                sb.Append("<table><tr><th>Severity</th><th>Description</th><th>Element Ids</th></tr>");
                foreach (var w in warns)
                    sb.Append("<tr><td>").Append(E(w.TypeOrCategory)).Append("</td><td>").Append(E(w.Reason)).Append("</td><td>")
                      .Append(E(ReportData.ElementIds(w))).Append("</td></tr>");
                sb.Append("</table>");
            }

            // Inventory
            sb.Append("<h2>Model inventory</h2><table><tr><th>Item</th><th>Count</th></tr>");
            foreach (var kv in ReportData.Inventory(s))
                sb.Append("<tr><td>").Append(E(kv.Key)).Append("</td><td>").Append(E(kv.Value)).Append("</td></tr>");
            sb.Append("</table></main><footer>Generated by Revit Cleanup Manager &middot; ENGR.M.SHAHARYAR</footer></body></html>");

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }
    }
}
