using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Core
{
    public class CheckOutcome
    {
        public double Value;
        public List<ElementRef> Elements = new();
        public bool NotApplicable;
        public string Note = "";
    }

    public class CheckContext
    {
        public const int MaxRefs = 500;
        public Document Doc { get; }
        public ScanResult Scan { get; }
        public IList<FailureMessage> Warnings { get; }

        public CheckContext(Document doc, ScanResult scan, IList<FailureMessage> warnings)
        { Doc = doc; Scan = scan; Warnings = warnings; }

        public List<ElementRef> Refs(IEnumerable<ElementId> ids, string role = "")
        {
            var list = new List<ElementRef>();
            var seen = new HashSet<long>();
            foreach (var id in ids)
            {
                if (!seen.Add(id.Value)) continue;
                list.Add(ElementRefFactory.Create(Doc, id, role));
                if (list.Count >= MaxRefs) break;
            }
            return list;
        }
    }

    public class CheckDefinition
    {
        public string Key = "";
        public string Category = "";
        public string Name = "";
        public string Action = "";
        public string Unit = "";
        public double DefaultMax;
        public CheckSeverity DefaultSeverity;
        public Func<CheckContext, CheckOutcome> Evaluate = _ => new CheckOutcome();
    }

    /// <summary>
    /// Runs the configured checks and scores them. Each check is Pass/Fail against a limit,
    /// carries a severity, and lists the elements that caused a failure - the same workflow as
    /// Autodesk Model Checker (run checkset, review failures, fix, re-run, export report).
    /// </summary>
    public static class HealthCheckEngine
    {
        public static readonly List<CheckDefinition> Definitions = BuildDefinitions();

        // ------------------------------------------------------------------
        public static List<HealthCheckResult> Run(Document doc, ScanResult scan, HealthCheckSet set)
        {
            IList<FailureMessage> warnings;
            try { warnings = doc.GetWarnings(); } catch { warnings = new List<FailureMessage>(); }
            var ctx = new CheckContext(doc, scan, warnings);
            var results = new List<HealthCheckResult>();

            foreach (var d in Definitions)
            {
                var s = set.Find(d.Key);
                var r = new HealthCheckResult
                {
                    Key = d.Key, Category = d.Category, Name = d.Name, Action = d.Action, Unit = d.Unit,
                    Max = s?.Max ?? d.DefaultMax,
                    Severity = s?.Severity ?? d.DefaultSeverity
                };

                if (s != null && !s.Enabled)
                {
                    r.Status = CheckStatus.Skipped; r.Note = "Switched off in the check set.";
                    results.Add(r); continue;
                }

                try
                {
                    var o = d.Evaluate(ctx);
                    if (o.NotApplicable)
                    {
                        r.Status = CheckStatus.Skipped; r.Note = o.Note;
                    }
                    else
                    {
                        r.Value = o.Value;
                        r.Elements = o.Elements;
                        r.Note = o.Note;
                        r.Status = o.Value > r.Max ? CheckStatus.Fail : CheckStatus.Pass;
                    }
                }
                catch (Exception ex)
                {
                    r.Status = CheckStatus.Skipped; r.Note = "Could not run: " + ex.Message;
                }
                results.Add(r);
            }
            return results;
        }

        private static int Weight(CheckSeverity s) => s == CheckSeverity.Critical ? 3 : s == CheckSeverity.Major ? 2 : 1;

        /// <summary>Weighted pass rate, 0-100. Critical checks count 3x, Major 2x, Minor 1x.</summary>
        public static int Score(IEnumerable<HealthCheckResult> checks)
        {
            double total = 0, earned = 0;
            foreach (var c in checks)
            {
                if (c.Status == CheckStatus.Skipped) continue;
                int w = Weight(c.Severity);
                total += w;
                if (c.Status == CheckStatus.Pass) earned += w;
            }
            return total <= 0 ? 100 : (int)Math.Round(100.0 * earned / total);
        }

        public static void ApplyScore(ModelHealthReport report, IList<HealthCheckResult> checks)
        {
            report.Score = Score(checks);
            report.Notes.Clear();
            foreach (var c in checks.Where(c => c.Status == CheckStatus.Fail))
                report.Notes.Add($"[{c.Severity}] {c.Name}: {c.ResultText} ({c.LimitText}). {c.Action}");
            if (report.Notes.Count == 0)
                report.Notes.Add("All checks passed.");
        }

        // ------------------------------------------------------------------
        private static bool DescHas(FailureMessage w, string text) =>
            (w.GetDescriptionText() ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;

        private static CheckOutcome FromWarnings(CheckContext c, Func<FailureMessage, bool> match)
        {
            var hits = c.Warnings.Where(match).ToList();
            var failing = new List<ElementId>();
            var related = new List<ElementId>();
            foreach (var w in hits)
            {
                failing.AddRange(w.GetFailingElements());
                related.AddRange(w.GetAdditionalElements());
                if (failing.Count + related.Count > CheckContext.MaxRefs * 2) break;
            }
            var o = new CheckOutcome { Value = hits.Count };
            var seen = new HashSet<long>();
            foreach (var r in c.Refs(failing, "Failing")) { seen.Add(r.Id.Value); o.Elements.Add(r); }
            foreach (var r in c.Refs(related, "Related")) if (seen.Add(r.Id.Value)) o.Elements.Add(r);
            if (o.Elements.Count > CheckContext.MaxRefs) o.Elements = o.Elements.Take(CheckContext.MaxRefs).ToList();
            return o;
        }

        private static CheckOutcome FromScan(CheckContext c, CleanupCategory cat, Func<CleanupItem, bool>? filter = null)
        {
            var items = c.Scan.Items[cat].Where(i => filter == null || filter(i)).ToList();
            var o = new CheckOutcome { Value = items.Count };
            foreach (var i in items.Take(CheckContext.MaxRefs))
            {
                if (i.Elements.Count > 0) o.Elements.AddRange(i.Elements);
                else o.Elements.Add(new ElementRef { Id = i.Id, Category = i.TypeOrCategory, Name = i.Name, Role = i.Detail });
            }
            return o;
        }

        private static CheckOutcome FromIds(CheckContext c, double value, IEnumerable<ElementId> ids) =>
            new CheckOutcome { Value = value, Elements = c.Refs(ids.Take(CheckContext.MaxRefs)) };

        private static List<CheckDefinition> BuildDefinitions()
        {
            var l = new List<CheckDefinition>();
            void Add(string key, string cat, string name, double max, CheckSeverity sev, string action,
                     Func<CheckContext, CheckOutcome> eval, string unit = "")
                => l.Add(new CheckDefinition
                {
                    Key = key, Category = cat, Name = name, DefaultMax = max, DefaultSeverity = sev,
                    Action = action, Evaluate = eval, Unit = unit
                });

            const string MS = "1. Model size";
            const string WR = "2. Warnings";
            const string LK = "3. Links and imports";
            const string VW = "4. Views and sheets";
            const string FM = "5. Families and groups";
            const string MD = "6. Model setup";

            // ---- Model size -------------------------------------------------
            Add("file_size", MS, "File size", 300, CheckSeverity.Major,
                "Purge, audit, compact on save; remove CAD imports.",
                c =>
                {
                    double mb = c.Scan.Health.FileSizeMb;
                    if (mb <= 0) return new CheckOutcome { NotApplicable = true, Note = "File not saved locally (cloud/central model)." };
                    return new CheckOutcome { Value = mb };
                }, "MB");

            Add("purgeable", MS, "Purgeable elements", 199, CheckSeverity.Minor,
                "Run Revit Purge Unused.",
                c => new CheckOutcome { Value = c.Doc.GetUnusedElements(new HashSet<ElementId>()).Count });

            // ---- Warnings ---------------------------------------------------
            Add("warn_total", WR, "Total warnings", 500, CheckSeverity.Major,
                "Start with walls, floors and rooms.",
                c => FromWarnings(c, w => true));

            Add("warn_error", WR, "Warnings with Error severity", 0, CheckSeverity.Critical,
                "Resolve these first; they can corrupt the model.",
                c => FromWarnings(c, w => w.GetSeverity() == FailureSeverity.Error));

            Add("warn_dup", WR, "Duplicate instances", 0, CheckSeverity.Critical,
                "Select the elements and delete the duplicates.",
                c => FromWarnings(c, w => w.GetFailureDefinitionId() == BuiltInFailures.OverlapFailures.DuplicateInstances));

            Add("warn_overlap", WR, "Overlapping / identical elements", 0, CheckSeverity.Major,
                "Click the row, then delete or join the overlapping elements.",
                c => FromWarnings(c, w => DescHas(w, "overlap")
                    && w.GetFailureDefinitionId() != BuiltInFailures.OverlapFailures.DuplicateInstances));

            Add("warn_axis", WR, "Elements slightly off axis", 0, CheckSeverity.Minor,
                "Re-draw or align the element to the axis.",
                c => FromWarnings(c, w => DescHas(w, "off axis")));

            // ---- Links & imports -------------------------------------------
            Add("cad_import", LK, "CAD imports (embedded)", 0, CheckSeverity.Major,
                "Link instead of import, or delete.",
                c => FromScan(c, CleanupCategory.CadImportsAndLinks, i => i.TypeOrCategory.StartsWith("Imported")));

            Add("cad_link", LK, "CAD links", 19, CheckSeverity.Minor,
                "Remove links that are no longer needed.",
                c => FromScan(c, CleanupCategory.CadImportsAndLinks, i => i.TypeOrCategory.StartsWith("Linked")));

            Add("rvt_link", LK, "Revit links", 19, CheckSeverity.Minor,
                "Remove unused links.",
                c =>
                {
                    var types = new FilteredElementCollector(c.Doc).OfClass(typeof(RevitLinkType)).GetElementCount();
                    var inst = new FilteredElementCollector(c.Doc).OfClass(typeof(RevitLinkInstance)).ToElementIds();
                    return FromIds(c, types, inst);
                });

            Add("rvt_unloaded", LK, "Unloaded Revit links", 0, CheckSeverity.Minor,
                "Reload or remove them.",
                c =>
                {
                    var bad = new HashSet<long>();
                    foreach (RevitLinkType t in new FilteredElementCollector(c.Doc).OfClass(typeof(RevitLinkType)))
                        if (!RevitLinkType.IsLoaded(c.Doc, t.Id)) bad.Add(t.Id.Value);
                    var ids = new FilteredElementCollector(c.Doc).OfClass(typeof(RevitLinkInstance))
                        .Cast<RevitLinkInstance>().Where(i => bad.Contains(i.GetTypeId().Value)).Select(i => i.Id).ToList();
                    return FromIds(c, bad.Count, ids);
                });

            // ---- Views & sheets --------------------------------------------
            Add("views_unplaced", VW, "Views not on sheets", 199, CheckSeverity.Minor,
                "Delete views that are not needed.",
                c => FromScan(c, CleanupCategory.UnplacedViews));

            Add("templates_unused", VW, "Unused view templates", 20, CheckSeverity.Minor,
                "Delete or merge templates.",
                c => FromScan(c, CleanupCategory.UnusedViewTemplates));

            Add("filters_unused", VW, "Unused view filters", 9, CheckSeverity.Minor,
                "Delete filters not used by any view.",
                c => FromScan(c, CleanupCategory.UnusedFilters));

            // ---- Families & groups -----------------------------------------
            Add("fam_unused", FM, "Unused families", 49, CheckSeverity.Minor,
                "Delete families with no placed types.",
                c => FromScan(c, CleanupCategory.PurgeableFamilies));

            Add("fam_inplace", FM, "In-place families", 9, CheckSeverity.Major,
                "Convert to loadable families.",
                c =>
                {
                    var symIds = new HashSet<long>();
                    int fams = 0;
                    foreach (Family f in new FilteredElementCollector(c.Doc).OfClass(typeof(Family)))
                    {
                        if (!f.IsInPlace) continue;
                        fams++;
                        foreach (var sid in f.GetFamilySymbolIds()) symIds.Add(sid.Value);
                    }
                    var ids = fams == 0 ? new List<ElementId>() :
                        new FilteredElementCollector(c.Doc).OfClass(typeof(FamilyInstance))
                            .Where(e => symIds.Contains(e.GetTypeId().Value)).Select(e => e.Id).ToList();
                    return FromIds(c, fams, ids);
                });

            Add("groups_unused", FM, "Unused group types", 9, CheckSeverity.Minor,
                "Delete groups with no instances.",
                c => FromScan(c, CleanupCategory.UnusedGroups));

            Add("groups_detail", FM, "Detail group types", 99, CheckSeverity.Minor,
                "Use detail families instead.",
                c => new CheckOutcome
                {
                    Value = new FilteredElementCollector(c.Doc).OfClass(typeof(GroupType))
                        .OfCategory(BuiltInCategory.OST_IOSDetailGroups).GetElementCount()
                });

            // ---- Model setup -----------------------------------------------
            Add("design_opt", MD, "Design options", 19, CheckSeverity.Minor,
                "Archive options that are already decided.",
                c => new CheckOutcome { Value = new FilteredElementCollector(c.Doc).OfClass(typeof(DesignOption)).GetElementCount() });

            Add("ref_planes", MD, "Reference planes", 499, CheckSeverity.Minor,
                "Delete spent planes, name the rest.",
                c => new CheckOutcome { Value = new FilteredElementCollector(c.Doc).OfClass(typeof(ReferencePlane)).GetElementCount() });

            Add("worksets", MD, "User worksets", 39, CheckSeverity.Major,
                "Merge worksets or split the model.",
                c =>
                {
                    if (!c.Doc.IsWorkshared) return new CheckOutcome { NotApplicable = true, Note = "Model is not workshared." };
                    return new CheckOutcome { Value = new FilteredWorksetCollector(c.Doc).OfKind(WorksetKind.UserWorkset).ToWorksets().Count };
                });

            Add("rooms_unplaced", MD, "Rooms not placed", 0, CheckSeverity.Major,
                "Place the room or delete it.",
                c =>
                {
                    var ids = new FilteredElementCollector(c.Doc).OfCategory(BuiltInCategory.OST_Rooms)
                        .WhereElementIsNotElementType().OfType<Room>().Where(r => r.Location == null).Select(r => r.Id).ToList();
                    return FromIds(c, ids.Count, ids);
                });

            Add("rooms_unenclosed", MD, "Rooms not enclosed", 0, CheckSeverity.Major,
                "Close the room boundary or delete the room.",
                c =>
                {
                    var ids = new FilteredElementCollector(c.Doc).OfCategory(BuiltInCategory.OST_Rooms)
                        .WhereElementIsNotElementType().OfType<Room>()
                        .Where(r => r.Location != null && r.Area <= 0).Select(r => r.Id).ToList();
                    return FromIds(c, ids.Count, ids);
                });

            return l;
        }
    }
}
