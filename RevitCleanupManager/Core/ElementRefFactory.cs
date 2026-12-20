using System;
using Autodesk.Revit.DB;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Core
{
    /// <summary>Turns an ElementId into a plain, display-ready ElementRef (must run on the Revit thread).</summary>
    public static class ElementRefFactory
    {
        public static ElementRef Create(Document doc, ElementId id, string role = "")
        {
            var r = new ElementRef { Id = id, Role = role };
            Element? e = null;
            try { e = doc.GetElement(id); } catch { }
            if (e == null) { r.Category = "(removed)"; return r; }

            try
            {
                r.Category = e.Category?.Name ?? (e is View ? "View" : e.GetType().Name);

                string name = e.Name;
                if (e is FamilyInstance fi && fi.Symbol != null)
                {
                    name = fi.Symbol.FamilyName + ": " + fi.Symbol.Name;
                }
                else if (!(e is ElementType) && !(e is View))
                {
                    var typeId = e.GetTypeId();
                    if (typeId != null && typeId != ElementId.InvalidElementId
                        && doc.GetElement(typeId) is ElementType t && !string.IsNullOrEmpty(t.Name))
                        name = t.Name;
                }
                r.Name = name ?? "";
            }
            catch { }

            try { r.Level = FindLevel(doc, e); } catch { }
            return r;
        }

        private static string FindLevel(Document doc, Element e)
        {
            if (e.LevelId != null && e.LevelId != ElementId.InvalidElementId
                && doc.GetElement(e.LevelId) is Level lv) return lv.Name;

            BuiltInParameter[] candidates =
            {
                BuiltInParameter.SCHEDULE_LEVEL_PARAM,
                BuiltInParameter.LEVEL_PARAM,
                BuiltInParameter.WALL_BASE_CONSTRAINT,
                BuiltInParameter.FAMILY_LEVEL_PARAM
            };
            foreach (var bip in candidates)
            {
                var p = e.get_Parameter(bip);
                if (p == null) continue;
                string? s = p.AsValueString();
                if (!string.IsNullOrWhiteSpace(s)) return s!;
            }
            return "";
        }
    }
}
