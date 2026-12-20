using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.Revit.UI;
using Microsoft.Win32;
using RevitCleanupManager.Core;
using RevitCleanupManager.Models;
using RevitCleanupManager.Reports;

namespace RevitCleanupManager.UI
{
    public partial class DashboardWindow : Window
    {
        private readonly UIApplication _uiApp;

        private readonly ScanEventHandler _scanHandler = new();
        private readonly CleanEventHandler _cleanHandler = new();
        private readonly NativePurgeEventHandler _nativePurgeHandler = new();
        private readonly ShowEventHandler _showHandler = new();
        private readonly RevitCleanupManager.Core.ResolveEventHandler _resolveHandler = new();
        private readonly ReviewWarningsEventHandler _reviewHandler = new();

        private readonly ExternalEvent _scanEvent;
        private readonly ExternalEvent _cleanEvent;
        private readonly ExternalEvent _nativePurgeEvent;
        private readonly ExternalEvent _showEvent;
        private readonly ExternalEvent _resolveEvent;
        private readonly ExternalEvent _reviewEvent;

        private ScanResult? _lastScan;
        private string _lastMessage = "";
        private List<CheckSettingRow> _configRows = new();
        private HealthCheckSet _configSet = new();
        private bool _detailIsWarning;
        private bool _loadingDetail;
        private List<ElementRef> _detailRefs = new();

        // Left list: 0 = Model health, 1 = Configure checks, 2.. = cleanup categories.
        private const int TabOffset = 2;
        private static readonly int WarningsTab = TabOffset + (int)CleanupCategory.ElementsWithWarnings;
        private static readonly int CadTab = TabOffset + (int)CleanupCategory.CadImportsAndLinks;

        private static readonly string[] Labels =
        {
            "Unused families", "Views not on sheets", "Unused filters", "Unused templates",
            "Unplaced schedules", "Unplaced legends", "Revit links", "CAD imports and links",
            "Unused groups", "Warnings (review & fix)"
        }; // same order as CleanupCategory

        public DashboardWindow(UIApplication uiApp)
        {
            InitializeComponent();
            _uiApp = uiApp;

            // Must be created in a valid API context (we're called from IExternalCommand.Execute).
            _scanEvent = ExternalEvent.Create(_scanHandler);
            _cleanEvent = ExternalEvent.Create(_cleanHandler);
            _nativePurgeEvent = ExternalEvent.Create(_nativePurgeHandler);
            _showEvent = ExternalEvent.Create(_showHandler);
            _resolveEvent = ExternalEvent.Create(_resolveHandler);
            _reviewEvent = ExternalEvent.Create(_reviewHandler);

            _scanHandler.OnScanComplete += r => Dispatcher.Invoke(() => PopulateUi(r));
            _scanHandler.OnError += m => Dispatcher.Invoke(() => Fail($"Scan failed: {m}"));
            _cleanHandler.OnCleanComplete += r => Dispatcher.Invoke(() => OnCleanComplete(r));
            _cleanHandler.OnError += m => Dispatcher.Invoke(() => Fail($"Cleanup failed: {m}"));
            _showHandler.OnMessage += m => Dispatcher.Invoke(() => { StatusText.Text = m; DetailStatus.Text = m; });
            _resolveHandler.OnDone += r => Dispatcher.Invoke(() => OnResolveComplete(r));
            _resolveHandler.OnError += m => Dispatcher.Invoke(() => Fail($"Fix failed: {m}"));

            SeverityColumn.ItemsSource = Enum.GetValues(typeof(CheckSeverity));
            LoadConfig(HealthCheckConfig.Load());
            FillCategories();
        }

        // ------------------------------------------------------------------ list / refresh
        private void FillCategories()
        {
            int keep = Math.Max(0, Categories.SelectedIndex);
            var names = new List<string> { "Model health check", "Configure checks" };
            for (int i = 0; i < Labels.Length; i++)
                names.Add(_lastScan == null ? Labels[i] : $"{Labels[i]}  ({_lastScan.Items[(CleanupCategory)i].Count})");
            Categories.ItemsSource = names;
            Categories.SelectedIndex = keep;
        }

        private IEnumerable<CleanupItem> Shown() =>
            _lastScan == null || Categories.SelectedIndex < TabOffset
                ? Enumerable.Empty<CleanupItem>()
                : _lastScan.Items[(CleanupCategory)(Categories.SelectedIndex - TabOffset)]
                    .Where(i => i.Name.IndexOf(SearchBox.Text, StringComparison.OrdinalIgnoreCase) >= 0
                             || i.TypeOrCategory.IndexOf(SearchBox.Text, StringComparison.OrdinalIgnoreCase) >= 0
                             || i.Reason.IndexOf(SearchBox.Text, StringComparison.OrdinalIgnoreCase) >= 0);

        private List<CleanupItem> Selected() =>
            _lastScan?.Items.Values.SelectMany(l => l).Where(i => i.IsSelected).ToList() ?? new();

        private void Refresh()
        {
            int idx = Categories.SelectedIndex;
            bool health = idx <= 0;
            bool config = idx == 1;
            bool warnings = idx == WarningsTab;

            HealthPanel.Visibility = health ? Visibility.Visible : Visibility.Collapsed;
            ConfigPanel.Visibility = config ? Visibility.Visible : Visibility.Collapsed;
            ItemsPanel.Visibility = idx >= TabOffset ? Visibility.Visible : Visibility.Collapsed;

            CheckColumn.Visibility = warnings ? Visibility.Collapsed : Visibility.Visible;
            AllButton.Visibility = NoneButton.Visibility = HighlightedButton.Visibility =
                warnings ? Visibility.Collapsed : Visibility.Visible;

            HideDetail();
            ItemsGrid.ItemsSource = Shown().ToList();
            UpdateDeleteButton();
        }

        private void UpdateDeleteButton()
        {
            int n = Selected().Count;
            CleanButton.Content = n == 0 ? "Delete selected" : $"Delete selected ({n})";
            CleanButton.IsEnabled = n > 0 && Busy.Visibility != Visibility.Visible;
        }

        private void Category_Changed(object sender, SelectionChangedEventArgs e) => Refresh();
        private void Search_Changed(object sender, TextChangedEventArgs e) => Refresh();

        // ------------------------------------------------------------------ ticking rows
        /// <summary>
        /// Clicking one tick box while several rows are highlighted ticks / unticks ALL highlighted rows.
        /// </summary>
        private void Check_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb && cb.DataContext is CleanupItem clicked)
            {
                bool state = cb.IsChecked == true;
                var highlighted = ItemsGrid.SelectedItems.OfType<CleanupItem>().ToList();
                if (highlighted.Count > 1 && highlighted.Contains(clicked))
                    foreach (var item in highlighted) item.IsSelected = state;
            }
            UpdateDeleteButton();
        }

        private void HeaderCheck_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb) SetShown(cb.IsChecked == true);
        }

        private void TickHighlightedButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in ItemsGrid.SelectedItems.OfType<CleanupItem>().ToList()) item.IsSelected = true;
            UpdateDeleteButton();
        }

        private void ItemsGrid_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Space || Categories.SelectedIndex == WarningsTab) return;
            var rows = ItemsGrid.SelectedItems.OfType<CleanupItem>().ToList();
            if (rows.Count == 0) return;
            bool newState = !rows.All(r => r.IsSelected);
            foreach (var r in rows) r.IsSelected = newState;
            UpdateDeleteButton();
            e.Handled = true;
        }

        private void SelectAllButton_Click(object sender, RoutedEventArgs e) => SetShown(true);
        private void SelectNoneButton_Click(object sender, RoutedEventArgs e) => SetShown(false);

        private void SetShown(bool selected)
        {
            foreach (var item in Shown()) item.IsSelected = selected;
            UpdateDeleteButton();
        }

        // ------------------------------------------------------------------ busy / scan
        private void SetBusy(bool busy, string? message = null)
        {
            Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            ScanButton.IsEnabled = !busy;
            if (message != null) StatusText.Text = message;
            UpdateDeleteButton();
        }

        private void Fail(string message) { _lastMessage = ""; SetBusy(false, message); }

        private void ScanButton_Click(object sender, RoutedEventArgs e)
        {
            SetBusy(true, "Scanning…");
            _scanEvent.Raise();
        }

        private void PopulateUi(ScanResult result)
        {
            _lastScan = result;
            var h = result.Health;
            int pass = result.Checks.Count(c => c.Status == CheckStatus.Pass);
            int fail = result.Checks.Count(c => c.Status == CheckStatus.Fail);
            HealthText.Text = $"Model health {h.Score}/100 (grade {h.Grade})";

            var view = new ListCollectionView(result.Checks);
            view.GroupDescriptions.Add(new PropertyGroupDescription("Category"));
            HealthGrid.ItemsSource = view;

            FillCategories();
            SetBusy(false, _lastMessage + $"{pass} of {pass + fail} checks passed, {fail} failed. Nothing is ticked until you tick it.");
            _lastMessage = "";
            Refresh();
        }

        // ------------------------------------------------------------------ delete selected (cleanup tabs)
        private void CleanSelectedButton_Click(object sender, RoutedEventArgs e)
        {
            var selected = Selected();
            if (selected.Count == 0) return;

            var summary = string.Join("\n", selected.GroupBy(i => i.Category)
                .Select(g => $"{Labels[(int)g.Key]}: {g.Count()}"));
            if (MessageBox.Show($"Delete these items?\n\n{summary}\n\nYou can undo this in Revit with Ctrl+Z.",
                    "Confirm cleanup", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                != MessageBoxResult.Yes) return;

            SetBusy(true, "Deleting…");
            _cleanHandler.ItemsToClean = selected;
            _cleanHandler.Source = _lastScan!.Source;
            _cleanEvent.Raise();
        }

        private void OnCleanComplete(PurgeResult result)
        {
            _lastMessage = $"{result.Deleted} deleted, {result.Failed} skipped. ";
            if (result.Errors.Count > 0)
                MessageBox.Show(string.Join("\n", result.Errors.Take(20)), "Skipped items");
            _scanEvent.Raise();
        }

        private void RunNativePurgeButton_Click(object sender, RoutedEventArgs e) => _nativePurgeEvent.Raise();

        // ------------------------------------------------------------------ element / fix panel
        private void HideDetail()
        {
            DetailPane.Visibility = Visibility.Collapsed;
            Splitter.Visibility = Visibility.Collapsed;
            DetailRow.Height = new GridLength(0);
            ElementsGrid.ItemsSource = null;
        }

        private void ShowDetail(string title, List<ElementRef> refs, bool isWarning)
        {
            _loadingDetail = true;
            _detailIsWarning = isWarning;
            _detailRefs = refs;
            DetailStatus.Text = "";
            DetailTitle.Text = title + $"   ({refs.Count} element{(refs.Count == 1 ? "" : "s")})";
            ElementsGrid.ItemsSource = refs;

            OthersButton.Visibility = DeleteElementsButton.Visibility = JoinButton.Visibility = ReviewButton.Visibility = TypeMarkButton.Visibility =
                isWarning ? Visibility.Visible : Visibility.Collapsed;

            DetailPane.Visibility = Visibility.Visible;
            Splitter.Visibility = Visibility.Visible;
            if (DetailRow.Height.Value < 10) DetailRow.Height = new GridLength(270);
            _loadingDetail = false;
        }

        private void ItemsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int idx = Categories.SelectedIndex;
            if (idx != WarningsTab && idx != CadTab) { HideDetail(); return; }

            var rows = ItemsGrid.SelectedItems.OfType<CleanupItem>().ToList();
            if (rows.Count == 0) { HideDetail(); return; }

            var refs = rows.SelectMany(r => r.Elements).GroupBy(x => x.Id.Value).Select(g => g.First()).ToList();
            string title = rows.Count == 1 ? rows[0].Reason : $"{rows.Count} items selected";
            ShowDetail(title, refs, idx == WarningsTab);
            RaiseShow(refs, ShowMode.Select);   // click a warning -> it is selected / zoomed in the model
        }

        private void HealthGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (HealthGrid.SelectedItem is not HealthCheckResult c) { HideDetail(); return; }
            if (c.Elements.Count == 0) { HideDetail(); StatusText.Text = c.Status == CheckStatus.Skipped ? c.Note : "No individual elements for this check."; return; }
            ShowDetail($"{c.Name}: {c.ResultText} ({c.LimitText}) - {c.Action}", c.Elements, false);
            if (c.Status == CheckStatus.Fail) RaiseShow(c.Elements, ShowMode.Select);
        }

        private void ElementsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingDetail) return;
            var sel = ElementsGrid.SelectedItems.OfType<ElementRef>().ToList();
            if (sel.Count > 0) RaiseShow(sel, ShowMode.Select);
        }

        private void ElementCheck_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox cb && cb.DataContext is ElementRef clicked)
            {
                bool state = cb.IsChecked == true;
                var highlighted = ElementsGrid.SelectedItems.OfType<ElementRef>().ToList();
                if (highlighted.Count > 1 && highlighted.Contains(clicked))
                    foreach (var r in highlighted) r.IsSelected = state;
            }
        }

        private List<ElementRef> DetailRefs() => _detailRefs;

        private void RaiseShow(IEnumerable<ElementRef> refs, ShowMode mode)
        {
            if (_lastScan?.Source == null) return;
            _showHandler.Ids = refs.Select(r => r.Id).Where(id => id != null && id.Value > 0).Distinct().Take(1000).ToList();
            _showHandler.Mode = mode;
            _showHandler.Source = _lastScan.Source;
            _showEvent.Raise();
        }

        private IEnumerable<ElementRef> HighlightedOrAll()
        {
            var sel = ElementsGrid.SelectedItems.OfType<ElementRef>().ToList();
            return sel.Count > 0 ? sel : DetailRefs();
        }

        private void ShowInModel_Click(object sender, RoutedEventArgs e) => RaiseShow(HighlightedOrAll(), ShowMode.Select);
        private void Isolate3D_Click(object sender, RoutedEventArgs e) => RaiseShow(HighlightedOrAll(), ShowMode.Isolate3D);
        private void ResetIsolation_Click(object sender, RoutedEventArgs e) => RaiseShow(new List<ElementRef>(), ShowMode.ResetIsolation);
        private void ReviewWarnings_Click(object sender, RoutedEventArgs e) => _reviewEvent.Raise();

        private void TickAllButFirst_Click(object sender, RoutedEventArgs e)
        {
            var refs = DetailRefs();
            if (refs.Count < 2) { DetailStatus.Text = "Only one element here, nothing to tick."; return; }
            for (int i = 0; i < refs.Count; i++) refs[i].IsSelected = i > 0;
            ElementsGrid.Items.Refresh();
            DetailStatus.Text = $"{refs.Count - 1} element(s) ticked; the first one is kept.";
        }

        private void DeleteElements_Click(object sender, RoutedEventArgs e)
        {
            var ids = DetailRefs().Where(r => r.IsSelected).Select(r => r.Id).ToList();
            if (ids.Count == 0) { DetailStatus.Text = "Tick the elements to delete first (or use 'Tick all but first')."; return; }
            if (MessageBox.Show($"Delete {ids.Count} element(s) from the model?\n\nYou can undo this in Revit with Ctrl+Z.",
                    "Fix warning", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            RunResolve(ResolveAction.Delete, ids, "Deleting…");
        }

        private void JoinElements_Click(object sender, RoutedEventArgs e)
        {
            var refs = DetailRefs();
            if (refs.Count < 2) { DetailStatus.Text = "Join needs at least two elements."; return; }
            var others = refs.Skip(1).Where(r => r.IsSelected).ToList();
            if (others.Count == 0) others = refs.Skip(1).ToList();   // nothing ticked: join everything to the first
            var ids = new List<Autodesk.Revit.DB.ElementId> { refs[0].Id };
            ids.AddRange(others.Select(r => r.Id));
            RunResolve(ResolveAction.Join, ids, "Joining geometry…");
        }

        private void FixTypeMark_Click(object sender, RoutedEventArgs e)
        {
            var refs = DetailRefs();
            var pick = refs.Where(r => r.IsSelected).ToList();
            if (pick.Count == 0) pick = refs.Skip(1).ToList();       // keep the first, renumber the rest
            if (pick.Count == 0) { DetailStatus.Text = "Nothing to change."; return; }
            RunResolve(ResolveAction.FixTypeMark, pick.Select(r => r.Id).ToList(), "Updating Type Marks…");
        }

        private void RunResolve(ResolveAction action, List<Autodesk.Revit.DB.ElementId> ids, string message)
        {
            if (_lastScan?.Source == null) return;
            SetBusy(true, message);
            _resolveHandler.Ids = ids;
            _resolveHandler.Operation = action;
            _resolveHandler.Source = _lastScan.Source;
            _resolveEvent.Raise();
        }

        private void OnResolveComplete(PurgeResult r)
        {
            _lastMessage = $"{r.Deleted} done, {r.Failed} skipped. ";
            if (r.Errors.Count > 0) MessageBox.Show(string.Join("\n", r.Errors.Take(20)), "Skipped elements");
            _scanEvent.Raise();   // re-scan so the warning list and health score update immediately
        }

        // ------------------------------------------------------------------ configure checks
        private void LoadConfig(HealthCheckSet set)
        {
            _configSet = set;
            _configRows = HealthCheckEngine.Definitions.Select(d =>
            {
                var s = set.Find(d.Key);
                return new CheckSettingRow
                {
                    Key = d.Key, Category = d.Category.Substring(d.Category.IndexOf(' ') + 1), Name = d.Name, Unit = d.Unit,
                    Enabled = s?.Enabled ?? true, Max = s?.Max ?? d.DefaultMax, Severity = s?.Severity ?? d.DefaultSeverity
                };
            }).ToList();
            ConfigGrid.ItemsSource = _configRows;
        }

        private HealthCheckSet CurrentConfig()
        {
            ConfigGrid.CommitEdit(DataGridEditingUnit.Row, true);
            _configSet.Checks = _configRows.Select(r => new CheckSetting
            { Key = r.Key, Enabled = r.Enabled, Max = r.Max, Severity = r.Severity }).ToList();
            return _configSet;
        }

        private void ConfigSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                HealthCheckConfig.Save(CurrentConfig());
                StatusText.Text = "Check set saved. Click 'Scan model' to apply it.";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Could not save check set"); }
        }

        private void ConfigReset_Click(object sender, RoutedEventArgs e)
        {
            LoadConfig(HealthCheckConfig.Defaults());
            StatusText.Text = "Defaults loaded. Click 'Save check set', then scan again.";
        }

        private void ConfigImport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "Check set (*.xml)|*.xml", Title = "Import check set" };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                LoadConfig(HealthCheckConfig.Import(dlg.FileName));
                StatusText.Text = "Check set imported. Click 'Save check set', then scan again.";
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Could not import check set"); }
        }

        private void ConfigExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog { Filter = "Check set (*.xml)|*.xml", FileName = "HealthCheckSet.xml", Title = "Export check set" };
            if (dlg.ShowDialog(this) != true) return;
            try { HealthCheckConfig.Export(CurrentConfig(), dlg.FileName); StatusText.Text = "Check set exported."; }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Could not export check set"); }
        }

        // ------------------------------------------------------------------ export reports
        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            if (ExportButton.ContextMenu == null) return;
            ExportButton.ContextMenu.PlacementTarget = ExportButton;
            ExportButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            ExportButton.ContextMenu.IsOpen = true;
        }

        private void ExportPdf_Click(object sender, RoutedEventArgs e) => Export("pdf");
        private void ExportExcel_Click(object sender, RoutedEventArgs e) => Export("xlsx");
        private void ExportHtml_Click(object sender, RoutedEventArgs e) => Export("html");
        private void ExportAll_Click(object sender, RoutedEventArgs e) => Export("all");

        private void Export(string format)
        {
            if (_lastScan == null) { StatusText.Text = "Scan the model first, then export the report."; return; }

            string safe = string.Concat((_lastScan.ModelName ?? "Model").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmm");
            var dlg = new SaveFileDialog { FileName = $"ModelHealth_{safe}_{stamp}", Title = "Export model health report" };
            switch (format)
            {
                case "pdf": dlg.Filter = "PDF report (*.pdf)|*.pdf"; break;
                case "xlsx": dlg.Filter = "Excel report (*.xlsx)|*.xlsx"; break;
                case "html": dlg.Filter = "HTML report (*.html)|*.html"; break;
                default: dlg.Filter = "Report name (PDF, Excel and HTML are all saved)|*.pdf"; break;
            }
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                string basePath = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", Path.GetFileNameWithoutExtension(dlg.FileName));
                var written = new List<string>();
                if (format == "pdf" || format == "all") { PdfReportWriter.Write(_lastScan, basePath + ".pdf"); written.Add(basePath + ".pdf"); }
                if (format == "xlsx" || format == "all") { XlsxReportWriter.Write(_lastScan, basePath + ".xlsx"); written.Add(basePath + ".xlsx"); }
                if (format == "html" || format == "all") { HtmlReportWriter.Write(_lastScan, basePath + ".html"); written.Add(basePath + ".html"); }

                StatusText.Text = "Report saved: " + string.Join(", ", written.Select(Path.GetFileName));
                if (MessageBox.Show("Report saved:\n" + string.Join("\n", written) + "\n\nOpen it now?", "Export complete",
                        MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(written[0]) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message + "\n\nIf the file is open in another program, close it and try again.", "Export failed");
            }
        }

        // ---------------------------------------------------------------
        // Developer Signature Easter Egg
        // ---------------------------------------------------------------
        private void Signature_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            MessageBox.Show(
                "Developed with 🚀 by ENGR.M.SHAHARYAR.\nKeeping Revit models clean and healthy!",
                "About the Developer",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }
}
