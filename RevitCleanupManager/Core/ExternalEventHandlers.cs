using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Core
{
    /// <summary>
    /// IMPORTANT: The dashboard is a modeless WPF window, so its button click handlers run
    /// OUTSIDE Revit's API execution context. Calling doc.Delete(), starting a Transaction,
    /// etc. directly from a WPF event handler throws an invalid-context exception.
    /// The fix is Revit's ExternalEvent pattern: the WPF window raises an ExternalEvent,
    /// Revit calls back into these handlers on its own thread when it's safe to do so,
    /// and results are marshaled back to the UI thread via Dispatcher.Invoke.
    /// </summary>
    public class ScanEventHandler : IExternalEventHandler
    {
        public Action<ScanResult>? OnScanComplete;
        public Action<string>? OnError;

        public void Execute(UIApplication app)
        {
            try
            {
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null)
                {
                    OnError?.Invoke("No active document.");
                    return;
                }
                var scanner = new ModelScanner(doc);
                var result = scanner.ScanAll();
                OnScanComplete?.Invoke(result);
            }
            catch (Exception ex)
            {
                OnError?.Invoke(ex.Message);
            }
        }

        public string GetName() => "Revit Cleanup Manager - Scan";
    }

    public class CleanEventHandler : IExternalEventHandler
    {
        /// <summary>Set by the dashboard immediately before Raise() is called.</summary>
        public List<CleanupItem> ItemsToClean { get; set; } = new();
        public Document? Source { get; set; }
        public Action<PurgeResult>? OnCleanComplete;
        public Action<string>? OnError;

        public void Execute(UIApplication app)
        {
            try
            {
                // Element ids from one model must never be applied to another.
                if (Source == null || !Source.IsValidObject || !Source.Equals(app.ActiveUIDocument?.Document))
                {
                    OnError?.Invoke("The active model changed since the scan. Scan again.");
                    return;
                }
                var service = new PurgeService(app);
                var result = service.DeleteSelected(ItemsToClean);
                OnCleanComplete?.Invoke(result);
            }
            catch (Exception ex)
            {
                OnError?.Invoke(ex.Message);
            }
        }

        public string GetName() => "Revit Cleanup Manager - Clean Selected";
    }

    public class NativePurgeEventHandler : IExternalEventHandler
    {
        public void Execute(UIApplication app)
        {
            new PurgeService(app).RunNativePurgeUnused();
        }

        public string GetName() => "Revit Cleanup Manager - Native Purge";
    }

    // -------------------------------------------------------------------
    // Show / isolate elements in the model (click a warning -> see it)
    // -------------------------------------------------------------------
    public enum ShowMode { Select, Isolate3D, ResetIsolation }

    public class ShowEventHandler : IExternalEventHandler
    {
        public List<ElementId> Ids { get; set; } = new();
        public ShowMode Mode { get; set; } = ShowMode.Select;
        public Document? Source { get; set; }
        public Action<string>? OnMessage;

        public void Execute(UIApplication app)
        {
            try
            {
                var uidoc = app.ActiveUIDocument;
                var doc = uidoc?.Document;
                if (uidoc == null || doc == null || Source == null || !Source.IsValidObject || !doc.Equals(Source))
                {
                    OnMessage?.Invoke("The active model changed since the scan. Scan again.");
                    return;
                }

                if (Mode == ShowMode.ResetIsolation)
                {
                    var v = doc.ActiveView;
                    if (v != null && v.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
                    {
                        using (var t = new Transaction(doc, "Cleanup Manager - reset isolation"))
                        {
                            t.Start();
                            v.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                            t.Commit();
                        }
                        OnMessage?.Invoke("Isolation reset.");
                    }
                    else OnMessage?.Invoke("Nothing is isolated in the active view.");
                    return;
                }

                var all = Ids.Distinct().Select(id => doc.GetElement(id)).Where(e => e != null).ToList();

                // A single view (e.g. "views not on sheets"): just open it.
                if (all.Count == 1 && all[0] is View onlyView && !onlyView.IsTemplate)
                {
                    uidoc.RequestViewChange(onlyView);
                    return;
                }

                // Warnings such as "duplicate Type Mark" point at TYPES. Types can't be selected in the
                // model, so show the placed instances of those types instead.
                var typeIds = new HashSet<long>(all.OfType<ElementType>().Select(t => t.Id.Value));
                int expanded = 0;
                if (typeIds.Count > 0)
                {
                    foreach (var inst in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        var tid = inst.GetTypeId();
                        if (tid != null && typeIds.Contains(tid.Value))
                        {
                            all.Add(inst);
                            if (++expanded >= 1000) break;
                        }
                    }
                }

                var elems = all.Where(e => e.Category != null && !(e is ElementType) && !(e is View))
                               .GroupBy(e => e.Id.Value).Select(g => g.First()).ToList();
                if (elems.Count == 0)
                {
                    OnMessage?.Invoke(typeIds.Count > 0
                        ? "These are types with no placed instances, so there is nothing to show in the model. Use 'Make Type Mark unique' to fix them."
                        : "This item has no model element that can be shown.");
                    return;
                }
                var ids = elems.Select(e => e.Id).ToList();

                if (Mode == ShowMode.Select)
                {
                    var av = doc.ActiveView;
                    bool visibleHere = false;
                    foreach (var e in elems)
                    {
                        try
                        {
                            if (av != null && !e.IsHidden(av) && e.get_BoundingBox(av) != null) { visibleHere = true; break; }
                        }
                        catch { }
                    }
                    if (visibleHere)
                    {
                        uidoc.Selection.SetElementIds(ids);
                        uidoc.ShowElements(ids);
                        OnMessage?.Invoke($"{ids.Count} element(s) selected in the active view.");
                        return;
                    }
                    // not visible in the current view -> fall through to the 3D view
                }

                var v3 = FindOrCreate3D(doc, uidoc);
                if (v3 == null) { OnMessage?.Invoke("No 3D view available."); return; }

                if (doc.ActiveView == null || doc.ActiveView.Id != v3.Id) uidoc.ActiveView = v3;

                var hideable = elems.Where(e => e.CanBeHidden(v3)).Select(e => e.Id).ToList();
                if (hideable.Count > 0)
                {
                    using (var t = new Transaction(doc, "Cleanup Manager - isolate"))
                    {
                        t.Start();
                        if (v3.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate))
                            v3.DisableTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
                        v3.IsolateElementsTemporary(hideable);
                        t.Commit();
                    }
                }
                uidoc.Selection.SetElementIds(ids);
                uidoc.ShowElements(ids);
                OnMessage?.Invoke($"{ids.Count} element(s) isolated in 3D. Use 'Reset isolation' when finished.");
            }
            catch (Exception ex)
            {
                OnMessage?.Invoke("Could not show elements: " + ex.Message);
            }
        }

        private static View3D? FindOrCreate3D(Document doc, UIDocument uidoc)
        {
            if (doc.ActiveView is View3D cur && !cur.IsTemplate && !cur.IsPerspective) return cur;

            var v3 = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective)
                .OrderBy(v => v.Name == "{3D}" ? 0 : 1)
                .FirstOrDefault();
            if (v3 != null) return v3;

            var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) return null;
            using (var t = new Transaction(doc, "Cleanup Manager - create 3D view"))
            {
                t.Start();
                v3 = View3D.CreateIsometric(doc, vft.Id);
                t.Commit();
            }
            return v3;
        }

        public string GetName() => "Revit Cleanup Manager - Show Elements";
    }

    // -------------------------------------------------------------------
    // Fix warnings in place: delete or join the chosen elements
    // -------------------------------------------------------------------
    public enum ResolveAction { Delete, Join, FixTypeMark }

    public class ResolveEventHandler : IExternalEventHandler
    {
        public List<ElementId> Ids { get; set; } = new();
        public ResolveAction Operation { get; set; }
        public Document? Source { get; set; }
        public Action<PurgeResult>? OnDone;
        public Action<string>? OnError;

        public void Execute(UIApplication app)
        {
            try
            {
                var doc = app.ActiveUIDocument?.Document;
                if (doc == null || Source == null || !Source.IsValidObject || !doc.Equals(Source))
                {
                    OnError?.Invoke("The active model changed since the scan. Scan again.");
                    return;
                }

                var result = new PurgeResult();
                string title = Operation == ResolveAction.Delete ? "Cleanup Manager - delete warning elements"
                    : Operation == ResolveAction.Join ? "Cleanup Manager - join geometry"
                    : "Cleanup Manager - make Type Marks unique";

                using (var t = new Transaction(doc, title))
                {
                    t.Start();
                    if (Operation == ResolveAction.Delete) DeleteAll(doc, result);
                    else if (Operation == ResolveAction.Join) JoinAll(doc, result);
                    else FixTypeMarks(doc, result);

                    if (t.Commit() != TransactionStatus.Committed)
                        throw new InvalidOperationException("Revit rolled the change back. Nothing was modified.");
                }
                OnDone?.Invoke(result);
            }
            catch (Exception ex)
            {
                OnError?.Invoke(ex.Message);
            }
        }

        private void DeleteAll(Document doc, PurgeResult result)
        {
            foreach (var id in Ids.Distinct())
            {
                var e = doc.GetElement(id);
                if (e == null) continue; // already removed by an earlier delete
                string label = $"{e.Category?.Name ?? e.GetType().Name} {id.Value}";
                if (e is ElementType || e is View || e is Level || e is Grid)
                {
                    result.Skip(label, "not deleted here (type, view, level or grid)");
                    continue;
                }
                using var st = new SubTransaction(doc);
                try
                {
                    st.Start();
                    doc.Delete(id);
                    st.Commit();
                    result.Deleted++;
                }
                catch (Exception ex)
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    result.Skip(label, ex.Message);
                }
            }
        }

        private void FixTypeMarks(Document doc, PurgeResult result)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in new FilteredElementCollector(doc).WhereElementIsElementType())
            {
                var v = t.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK)?.AsString();
                if (!string.IsNullOrEmpty(v)) used.Add(v!);
            }

            foreach (var id in Ids.Distinct())
            {
                var e = doc.GetElement(id);
                if (e == null) continue;
                string label = $"{e.Name} ({id.Value})";
                var param = e.get_Parameter(BuiltInParameter.ALL_MODEL_TYPE_MARK);
                if (!(e is ElementType) || param == null || param.IsReadOnly)
                {
                    result.Skip(label, "not a type with an editable Type Mark");
                    continue;
                }
                string old = param.AsString() ?? "";
                int n = 2;
                string candidate;
                do { candidate = old + "-" + n; n++; } while (used.Contains(candidate));

                using var st = new SubTransaction(doc);
                try
                {
                    st.Start();
                    param.Set(candidate);
                    st.Commit();
                    used.Add(candidate);
                    result.Deleted++;
                }
                catch (Exception ex)
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    result.Skip(label, ex.Message);
                }
            }
        }

        private void JoinAll(Document doc, PurgeResult result)
        {
            var ids = Ids.Distinct().ToList();
            if (ids.Count < 2) { result.Skip("Join", "tick at least two elements"); return; }
            var baseEl = doc.GetElement(ids[0]);
            if (baseEl == null) { result.Skip("Join", "first element no longer exists"); return; }
            if (baseEl is ElementType) { result.Skip("Join", "these are types, not placed elements; geometry can only be joined between placed elements"); return; }

            foreach (var id in ids.Skip(1))
            {
                var other = doc.GetElement(id);
                if (other == null) continue;
                string label = $"{other.Category?.Name ?? other.GetType().Name} {id.Value}";
                using var st = new SubTransaction(doc);
                try
                {
                    st.Start();
                    if (!JoinGeometryUtils.AreElementsJoined(doc, baseEl, other))
                        JoinGeometryUtils.JoinGeometry(doc, baseEl, other);
                    st.Commit();
                    result.Deleted++; // counted as "changed"
                }
                catch (Exception ex)
                {
                    if (st.HasStarted() && !st.HasEnded()) st.RollBack();
                    result.Skip(label, ex.Message);
                }
            }
        }

        public string GetName() => "Revit Cleanup Manager - Resolve";
    }

    public class ReviewWarningsEventHandler : IExternalEventHandler
    {
        public void Execute(UIApplication app)
        {
            var id = RevitCommandId.LookupPostableCommandId(PostableCommand.ReviewWarnings);
            if (app.CanPostCommand(id)) app.PostCommand(id);
        }
        public string GetName() => "Revit Cleanup Manager - Review Warnings";
    }
}
