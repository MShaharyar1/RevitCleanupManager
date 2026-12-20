using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Autodesk.Revit.DB;

namespace RevitCleanupManager.Models
{
    /// <summary>The category of item found by the scanner. Maps 1:1 to a dashboard tab.</summary>
    public enum CleanupCategory
    {
        PurgeableFamilies,
        UnplacedViews,
        UnusedFilters,
        UnusedViewTemplates,
        UnplacedSchedules,
        UnplacedLegends,
        RevitLinks,
        CadImportsAndLinks,
        UnusedGroups,
        ElementsWithWarnings
    }

    /// <summary>One row in a dashboard grid - a single Revit element flagged for possible cleanup.</summary>
    public class CleanupItem : INotifyPropertyChanged
    {
        private bool _isSelected = false;

        public ElementId Id { get; set; } = ElementId.InvalidElementId;
        public string Name { get; set; } = string.Empty;
        public string TypeOrCategory { get; set; } = string.Empty;
        public string Detail { get; set; } = string.Empty;
        public CleanupCategory Category { get; set; }

        /// <summary>Human-readable reason this item is listed.</summary>
        public string Reason { get; set; } = string.Empty;

        /// <summary>
        /// Model elements behind this row. For a Revit warning these are the failing elements
        /// plus the related (overlapping) ones, so the dashboard can select / isolate / fix them.
        /// </summary>
        public List<ElementRef> Elements { get; set; } = new();

        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; OnPropertyChanged(nameof(IsSelected)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Full result of one scan pass, grouped by category, plus the health report.</summary>
    public class ScanResult
    {
        public Dictionary<CleanupCategory, ObservableCollection<CleanupItem>> Items { get; } = new();
        public ModelHealthReport Health { get; set; } = new();
        public Document? Source { get; set; }

        /// <summary>Model-Checker style results, one per configured check.</summary>
        public List<HealthCheckResult> Checks { get; set; } = new();

        // Report context (captured at scan time so exports never touch the Revit API)
        public string ModelName { get; set; } = "";
        public string ModelPath { get; set; } = "";
        public string RevitVersion { get; set; } = "";
        public string ScannedBy { get; set; } = "";
        public string CheckSetName { get; set; } = "";
        public DateTime ScannedAt { get; set; } = DateTime.Now;

        public ScanResult()
        {
            foreach (CleanupCategory cat in System.Enum.GetValues(typeof(CleanupCategory)))
                Items[cat] = new ObservableCollection<CleanupItem>();
        }

        public int TotalCount()
        {
            int total = 0;
            foreach (var kv in Items) total += kv.Value.Count;
            return total;
        }
    }

    /// <summary>Aggregate model-health metrics + a 0-100 score used for the dashboard's health gauge.</summary>
    public class ModelHealthReport
    {
        public int WarningCount { get; set; }
        public int CriticalWarningCount { get; set; }
        public int PurgeableFamilyCount { get; set; }
        public int UnplacedViewCount { get; set; }
        public int UnusedFilterCount { get; set; }
        public int UnusedViewTemplateCount { get; set; }
        public int CadImportCount { get; set; }
        public int LinkedCadCount { get; set; }
        public int RevitLinkCount { get; set; }
        public int UnusedGroupCount { get; set; }
        public int TotalElementCount { get; set; }
        public double FileSizeMb { get; set; }

        public int Score { get; set; } = 100;
        public List<string> Notes { get; } = new();

        public string Grade =>
            Score >= 90 ? "A" :
            Score >= 75 ? "B" :
            Score >= 60 ? "C" :
            Score >= 40 ? "D" : "F";
    }
}
