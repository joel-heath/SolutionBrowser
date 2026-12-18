using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using DTE = EnvDTE.DTE;
using DiagnosticsProcess = System.Diagnostics.Process;
using DiagnosticsProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SolutionBrowser.Models;
using SolutionBrowser.Services;

namespace SolutionBrowser.UI
{
    public partial class SolutionBrowserControl : UserControl
    {
        private readonly ObservableCollection<SolutionEntry> _solutions = new ObservableCollection<SolutionEntry>();
        private readonly ICollectionView _solutionsView;
        private CancellationTokenSource? _scanCancellation;

        public ObservableCollection<string> RootPaths { get; } = new ObservableCollection<string>();

        /// <summary>Raised after a solution has successfully opened in this Visual Studio instance.</summary>
        public event EventHandler? CloseRequested;

        public SolutionBrowserControl()
        {
            InitializeComponent();
            DataContext = this;

            _solutionsView = CollectionViewSource.GetDefaultView(_solutions);
            _solutionsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SolutionEntry.GroupLabel)));
            SolutionsList.ItemsSource = _solutionsView;

            var settings = SettingsStore.Load();
            foreach (var root in settings.Roots.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                if (!RootPaths.Contains(root, StringComparer.OrdinalIgnoreCase))
                {
                    RootPaths.Add(root);
                }
            }

            ShowOnStartupCheckBox.IsChecked = settings.ShowOnStartup;

            Loaded += Control_Loaded;
            Unloaded += Control_Unloaded;
            UpdateEmptyState();
        }

        private void Control_Loaded(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (RootPaths.Count > 0 && _solutions.Count == 0)
            {
                // Let Visual Studio render and activate the tool window before the
                // background directory enumeration begins.
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    if (IsLoaded && RootPaths.Count > 0 && _solutions.Count == 0)
                    {
                        StartScan();
                    }
                }));
            }
        }

        private void Control_Unloaded(object sender, RoutedEventArgs e)
        {
            _scanCancellation?.Cancel();
        }

        private void ShowOnStartupCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (IsLoaded)
            {
                SaveSettings();

                if (ShowOnStartupCheckBox.IsChecked == true)
                {
                    MessageBox.Show(
                        "Solution Browser will open automatically after Visual Studio has finished starting. " +
                        "For the cleanest startup experience, set Tools > Options > Environment > General > " +
                        "On startup, open to Empty environment. Solution Browser does not change this Visual Studio setting automatically.",
                        "Solution Browser startup",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
            }
        }

        private void ScanButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            StartScan();
        }

        private void AddRootButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            AddRoot(RootPathTextBox.Text);
            StartScan();
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var uiShell = Package.GetGlobalService(typeof(SVsUIShell)) as IVsUIShell2;
            if (uiShell == null)
            {
                MessageBox.Show("Visual Studio's folder selection service is unavailable.",
                    "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var initialDirectory = Directory.Exists(RootPathTextBox.Text)
                ? RootPathTextBox.Text
                : string.Empty;
            var selectedPath = VsShellUtilities.SelectDirectory(
                uiShell,
                IntPtr.Zero,
                "Select a source folder",
                initialDirectory);

            if (!string.IsNullOrWhiteSpace(selectedPath))
            {
                RootPathTextBox.Text = selectedPath;
                AddRoot(selectedPath);
                StartScan();
            }
        }

        private void RemoveRootButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (sender is Button button && button.Tag is string root)
            {
                var existing = RootPaths.FirstOrDefault(path => path.Equals(root, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    RootPaths.Remove(existing);
                    SaveSettings();
                    StartScan();
                }
            }
        }

        private void AddRoot(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            try
            {
                var fullPath = NormalizePath(path!.Trim());
                if (!Directory.Exists(fullPath))
                {
                    MessageBox.Show("That folder does not exist:\n\n" + fullPath,
                        "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (RootPaths.Any(existing => existing.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    RootPathTextBox.Text = fullPath;
                    return;
                }

                RootPaths.Add(fullPath);
                RootPathTextBox.Clear();
                SaveSettings();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't add that folder.\n\n" + ex.Message,
                    "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void StartScan()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ScanAsync().FileAndForget("vs/SolutionBrowser/Scan");
        }

        private async Task ScanAsync()
        {
            _scanCancellation?.Cancel();
            _scanCancellation?.Dispose();

            var cancellation = new CancellationTokenSource();
            _scanCancellation = cancellation;
            var roots = RootPaths.ToArray();

            ScanButton.IsEnabled = false;
            StatusText.Text = "Scanning folders…";
            EmptyStateText.Visibility = Visibility.Visible;
            EmptyStateText.Text = "Scanning configured folders…";

            try
            {
                var results = await Task.Run(
                    () => SolutionScanner.Scan(roots, cancellation.Token),
                    cancellation.Token);

                if (cancellation.IsCancellationRequested || !ReferenceEquals(_scanCancellation, cancellation))
                {
                    return;
                }

                _solutions.Clear();
                foreach (var result in results)
                {
                    _solutions.Add(result);
                }

                ApplySearchFilter();
                StatusText.Text = results.Count + (results.Count == 1 ? " solution found" : " solutions found");
                UpdateEmptyState();
            }
            catch (OperationCanceledException)
            {
                // A newer scan has replaced this one, or the window has been unloaded.
            }
            catch (Exception ex)
            {
                StatusText.Text = "Scan failed";
                MessageBox.Show("An error occurred while scanning the configured folders.\n\n" + ex.Message,
                    "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (ReferenceEquals(_scanCancellation, cancellation))
                {
                    ScanButton.IsEnabled = true;
                    cancellation.Dispose();
                    _scanCancellation = null;
                }
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplySearchFilter();
        }

        private void ApplySearchFilter()
        {
            var query = SearchBox.Text?.Trim() ?? string.Empty;
            _solutionsView.Filter = item =>
            {
                if (!(item is SolutionEntry entry))
                {
                    return false;
                }

                return query.Length == 0 || entry.SearchText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            };
            _solutionsView.Refresh();
            UpdateEmptyState();
        }

        private void UpdateEmptyState()
        {
            var visibleCount = _solutionsView.Cast<object>().Count();
            if (RootPaths.Count == 0)
            {
                EmptyStateText.Text = "Add a source root folder to start indexing solutions.";
                EmptyStateText.Visibility = Visibility.Visible;
            }
            else if (visibleCount == 0)
            {
                EmptyStateText.Text = string.IsNullOrWhiteSpace(SearchBox.Text)
                    ? "No .sln or .slnx files were found. Check the configured roots and rescan."
                    : "No solutions match your search.";
                EmptyStateText.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyStateText.Visibility = Visibility.Collapsed;
            }
        }

        private void SolutionsList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (e.ChangedButton != MouseButton.Middle)
            {
                return;
            }

            var item = ItemsControl.ContainerFromElement(SolutionsList, e.OriginalSource as DependencyObject) as ListViewItem;
            if (item?.DataContext is SolutionEntry entry)
            {
                SolutionsList.SelectedItem = entry;
                OpenSolution(entry, true);
                e.Handled = true;
            }
        }

        private void SolutionsList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SolutionsList, e.OriginalSource as DependencyObject) as ListViewItem;
            if (item?.DataContext is SolutionEntry entry)
            {
                SolutionsList.SelectedItem = entry;
            }
        }

        private void SolutionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var hasSelection = SolutionsList.SelectedItem is SolutionEntry;
            OpenCurrentButton.IsEnabled = hasSelection;
            OpenNewButton.IsEnabled = hasSelection;
        }

        private void SolutionItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (e.ChangedButton != MouseButton.Left || !(sender is ListViewItem item) ||
                !(item.DataContext is SolutionEntry entry))
            {
                return;
            }

            SolutionsList.SelectedItem = entry;
            OpenSolution(entry, false);
            e.Handled = true;
        }

        private void SolutionsList_KeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (e.Key == Key.Enter && SolutionsList.SelectedItem is SolutionEntry entry)
            {
                var openInNewWindow = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                OpenSolution(entry, openInNewWindow);
                e.Handled = true;
            }
        }

        private void OpenCurrentButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenSelected(false);
        }

        private void OpenNewButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenSelected(true);
        }

        private void OpenCurrentMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenSelected(false);
        }

        private void OpenNewMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OpenSelected(true);
        }

        private void CopyPathMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (SolutionsList.SelectedItem is SolutionEntry entry)
            {
                Clipboard.SetText(entry.FullPath);
            }
        }

        private void OpenSelected(bool inNewWindow)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (SolutionsList.SelectedItem is SolutionEntry entry)
            {
                OpenSolution(entry, inNewWindow);
            }
        }

        private void OpenSolution(SolutionEntry entry, bool inNewWindow)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (!File.Exists(entry.FullPath))
                {
                    MessageBox.Show("The solution file no longer exists:\n\n" + entry.FullPath,
                        "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (inNewWindow)
                {
                    // Keep this browser open so the user can launch additional instances.
                    OpenInNewVisualStudioInstance(entry.FullPath);
                    return;
                }

                var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
                if (dte == null)
                {
                    throw new InvalidOperationException("Visual Studio's automation service is unavailable.");
                }

                dte.Solution.Open(entry.FullPath);

                // Hide only after DTE has successfully opened the solution in this instance.
                // The tool window remains registered, so the keyboard shortcut can reopen it.
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't open the solution.\n\n" + ex.Message,
                    "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void OpenInNewVisualStudioInstance(string solutionPath)
        {
            var process = DiagnosticsProcess.GetCurrentProcess();
            var devenvPath = process.MainModule?.FileName;
            if (string.IsNullOrWhiteSpace(devenvPath) || !File.Exists(devenvPath))
            {
                throw new InvalidOperationException("Couldn't locate the running Visual Studio executable.");
            }

            var startInfo = new DiagnosticsProcessStartInfo
            {
                FileName = devenvPath,
                Arguments = QuoteCommandLineArgument(solutionPath),
                WorkingDirectory = Path.GetDirectoryName(solutionPath) ?? Environment.CurrentDirectory,
                UseShellExecute = false
            };

            DiagnosticsProcess.Start(startInfo);
        }

        private static string QuoteCommandLineArgument(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static string NormalizePath(string path)
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full) ?? string.Empty;
            return full.Length > root.Length
                ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : full;
        }

        private void SaveSettings()
        {
            SettingsStore.Save(new BrowserSettings
            {
                Roots = RootPaths.ToList(),
                ShowOnStartup = ShowOnStartupCheckBox.IsChecked == true
            });
        }

    }
}
