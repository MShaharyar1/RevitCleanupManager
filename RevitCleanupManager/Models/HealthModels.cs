using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Autodesk.Revit.DB;

namespace RevitCleanupManager.Models
{
    public enum CheckSeverity { Minor, Major, Critical }
    public enum CheckStatus { Pass, Fail, Skipped }

    /// <summary>A model element listed under a warning or a failed health check.</summary>
    public class ElementRef : INotifyPropertyChanged
    {
        private bool _isSelected;

        public ElementId Id { get; set; } = ElementId.InvalidElementId;
        public string IdText => Id == null ? "" : Id.Value.ToString(CultureInfo.InvariantCulture);
        public string Category { get; set; } = "";
        public string Name { get; set; } = "";
        public string Level { get; set; } = "";
        /// <summary>"Failing" / "Related" for warnings, free text otherwise.</summary>
        public string Role { get; set; } = "";

        public bool IsSelected
        {
            get => _isSelected;
            set { _isSelected = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected))); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    /// <summary>Outcome of one configurable health check (like one row of Autodesk Model Checker results).</summary>
    public class HealthCheckResult
    {
        public string Key { get; set; } = "";
        public string Category { get; set; } = "";
        public string Name { get; set; } = "";
        public string Action { get; set; } = "";
        public string Unit { get; set; } = "";
        public double Value { get; set; }
        public double Max { get; set; }
        public CheckSeverity Severity { get; set; }
        public CheckStatus Status { get; set; }
        public string Note { get; set; } = "";
        public List<ElementRef> Elements { get; set; } = new();

        public static string Fmt(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        public string StatusText => Status == CheckStatus.Pass ? "PASS" : Status == CheckStatus.Fail ? "FAIL" : "SKIPPED";
        public string SeverityText => Severity.ToString();
        public string ResultText => Status == CheckStatus.Skipped ? "-" : Fmt(Value) + (Unit.Length > 0 ? " " + Unit : "");
        public string LimitText => "max " + Fmt(Max) + (Unit.Length > 0 ? " " + Unit : "");
        public int FailingCount => Status == CheckStatus.Fail ? (int)Math.Round(Value) : 0;
        public string Info => Status == CheckStatus.Skipped && Note.Length > 0 ? Note : Action;
    }

    /// <summary>Editable row in the "Configure checks" tab.</summary>
    public class CheckSettingRow
    {
        public string Key { get; set; } = "";
        public string Category { get; set; } = "";
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        public bool Enabled { get; set; } = true;
        public double Max { get; set; }
        public CheckSeverity Severity { get; set; }
    }
}
