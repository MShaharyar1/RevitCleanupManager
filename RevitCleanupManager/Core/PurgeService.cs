using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Core
{
    public class PurgeResult
    {
        public int Deleted { get; set; }
        public int Failed { get; set; }
        public List<string> Errors { get; } = new();
        public void Skip(string name, string why) { Failed++; Errors.Add($"{name}: {why}"); }
    }

    /// <summary>
    /// Performs the actual deletions. Every call runs inside its own Transaction so a
    /// partial failure never leaves the model half-modified, and each element is deleted
    /// individually with try/catch so one problem element doesn't abort the whole batch.
    /// </summary>
    public class PurgeService
    {
        private readonly Document _doc;
        private readonly UIApplication _uiApp;

        public PurgeService(UIApplication uiApp)
        {
            _uiApp = uiApp;
            _doc = uiApp.ActiveUIDocument.Document;
        }

        /// <summary>
        /// Deletes checked items in one transaction. Each delete is tried in a
        /// SubTransaction and undone if it would take other families or instances with it.
        /// </summary>
        public PurgeResult DeleteSelected(IEnumerable<CleanupItem> items)
        {
            var result = new PurgeResult();
            var toDelete = items.Where(i => i.IsSelected
                && i.Category != CleanupCategory.ElementsWithWarnings // these are real model elements
                && i.Id != ElementId.InvalidElementId).ToList();
            if (toDelete.Count == 0) return result;

            var unused = _doc.GetUnusedElements(new HashSet<ElementId>()); // re-check: model may have changed
            var guarded = new HashSet<ElementId>(new FilteredElementCollector(_doc)
                .OfClass(typeof(FamilyInstance)).ToElementIds());
            guarded.UnionWith(new FilteredElementCollector(_doc).OfClass(typeof(IndependentTag)).ToElementIds());
            guarded.UnionWith(new FilteredElementCollector(_doc).OfClass(typeof(Family)).ToElementIds());
            guarded.UnionWith(new FilteredElementCollector(_doc).OfClass(typeof(FamilySymbol)).ToElementIds());

            using var t = new Transaction(_doc, "Cleanup Manager - Remove Selected Items");
            t.Start();

            foreach (var item in toDelete)
            {
                using var st = new SubTransaction(_doc);
                try
                {
                    var element = _doc.GetElement(item.Id);
                    if (element == null) continue;

                    var own = new HashSet<ElementId> { item.Id };
                    if (element is Family family)
                    {
                        var symbols = family.GetFamilySymbolIds();
                        if (!symbols.All(unused.Contains))
                        {
                            result.Skip(item.Name, "now in use");
                            continue;
                        }
                        own.UnionWith(symbols);
                    }

                    st.Start();
                    var removed = _doc.Delete(item.Id);
                    bool isFamilyOrGroup = item.Category is CleanupCategory.PurgeableFamilies
                        or CleanupCategory.UnusedGroups;

                    if (isFamilyOrGroup && removed.Any(id => !own.Contains(id) && guarded.Contains(id)))
                    {
                        st.RollBack();
                        result.Skip(item.Name, "other families or placed elements depend on it");
                        continue;
                    }

                    st.Commit();
                    result.Deleted++;
                }
                catch (Exception ex)
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    result.Skip(item.Name, ex.Message);
                }
            }

            if (t.Commit() != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit rolled the cleanup back. Nothing was deleted.");
            return result;
        }

        /// <summary>
        /// Triggers Revit's native "Purge Unused" command for full coverage of system
        /// families, materials, line patterns, etc. that aren't reachable through the
        /// public API. This opens Revit's own dialog (PostCommand cannot bypass the UI) -
        /// wire this to a "Run Full Native Purge" button as a complement to the
        /// one-click category deletes above.
        /// </summary>
        public void RunNativePurgeUnused()
        {
            RevitCommandId cmdId = RevitCommandId.LookupPostableCommandId(PostableCommand.PurgeUnused);
            if (_uiApp.CanPostCommand(cmdId))
                _uiApp.PostCommand(cmdId);
        }
    }
}
