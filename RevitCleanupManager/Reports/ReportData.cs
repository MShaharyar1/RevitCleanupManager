using System.Collections.Generic;
using System.Linq;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Reports
{
    internal static class ReportData
    {
        public const int MaxElementsPerCheck = 100;

        public static IEnumerable<CleanupItem> Warnings(ScanResult s) =>
            s.Items[CleanupCategory.ElementsWithWarnings];

        public static string ElementIds(CleanupItem w, int max = 12)
        {
            var ids = w.Elements.Select(e => e.IdText).ToList();
            string txt = string.Join(", ", ids.Take(max));
            return ids.Count > max ? txt + $" (+{ids.Count - max} more)" : txt;
        }

        public static List<KeyValuePair<string, string>> Inventory(ScanResult s)
        {
            var h = s.Health;
            string N(CleanupCategory c) => s.Items[c].Count.ToString();
            return new List<KeyValuePair<string, string>>
            {
                new("Total model elements", h.TotalElementCount.ToString()),
                new("File size (MB)", h.FileSizeMb > 0 ? h.FileSizeMb.ToString("0.#") : "n/a"),
                new("Warnings", h.WarningCount.ToString()),
                new("Unused families", N(CleanupCategory.PurgeableFamilies)),
                new("Views not on sheets", N(CleanupCategory.UnplacedViews)),
                new("Unused filters", N(CleanupCategory.UnusedFilters)),
                new("Unused view templates", N(CleanupCategory.UnusedViewTemplates)),
                new("Unplaced schedules", N(CleanupCategory.UnplacedSchedules)),
                new("Unplaced legends", N(CleanupCategory.UnplacedLegends)),
                new("Revit links", N(CleanupCategory.RevitLinks)),
                new("CAD imports and links", N(CleanupCategory.CadImportsAndLinks)),
                new("Unused groups", N(CleanupCategory.UnusedGroups)),
            };
        }

        public static int Count(ScanResult s, CheckStatus st) => s.Checks.Count(c => c.Status == st);
    }
}
