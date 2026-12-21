using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SolutionBrowser.Models;
using SolutionBrowser.Services;

namespace SolutionBrowser.UI
{
    public partial class SolutionBrowserControl : UserControl
    {
        private enum PageKind
        {
            RecentSolutions,
            SolutionBrowser,
            Settings
        }

        private readonly ObservableCollection<SolutionEntry> _solutions = new ObservableCollection<SolutionEntry>();
        private readonly ObservableCollection<SolutionEntry> _recentSolutions = new ObservableCollection<SolutionEntry>();
        private readonly ObservableCollection<string> _shortcutBindings = new ObservableCollection<string>();
        private string _capturedShortcut = string.Empty;
        private IntPtr _shortcutCaptureHook = IntPtr.Zero;
        // A real native module handle is required for a desktop-wide low-level hook.
        // Do not use Marshal.GetHINSTANCE on this managed assembly: it can return -1.
        private IntPtr _shortcutCaptureModuleHandle = IntPtr.Zero;
        private LowLevelKeyboardProc? _shortcutCaptureHookProc;
        private readonly HashSet<int> _shortcutCapturePressedKeys = new HashSet<int>();
        private bool _shortcutCaptureActive;
        private static readonly uint CurrentProcessId = (uint)DiagnosticsProcess.GetCurrentProcess().Id;
        private readonly ICollectionView _solutionsView;
        private CancellationTokenSource? _scanCancellation;
        private SolutionEntry? _selectedSolution;
        private PageKind _currentPage = PageKind.RecentSolutions;

        public ObservableCollection<string> RootPaths { get; } = new ObservableCollection<string>();
        public ObservableCollection<SolutionTreeNode> FolderRoots { get; } = new ObservableCollection<SolutionTreeNode>();

        /// <summary>Raised after a solution has successfully opened in this Visual Studio instance.</summary>
        public event EventHandler? CloseRequested;

        public SolutionBrowserControl()
        {
            _shortcutCaptureHookProc = ShortcutCaptureKeyboardHook;
            InitializeComponent();
            DataContext = this;

            _solutionsView = CollectionViewSource.GetDefaultView(_solutions);
            _solutionsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SolutionEntry.GroupLabel)));
            SolutionsList.ItemsSource = _solutionsView;
            RecentSolutionsList.ItemsSource = _recentSolutions;
            ShortcutBindingsList.ItemsSource = _shortcutBindings;

            var settings = SettingsStore.Load();
            foreach (var root in settings.Roots.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                if (!RootPaths.Contains(root, StringComparer.OrdinalIgnoreCase))
                {
                    RootPaths.Add(root);
                }
            }

            ShowOnStartupCheckBox.IsChecked = settings.ShowOnStartup;
            OrganiseIntoFoldersCheckBox.IsChecked = settings.OrganiseIntoFolders;

            Loaded += Control_Loaded;
            Unloaded += Control_Unloaded;
            IsVisibleChanged += Control_IsVisibleChanged;

            UpdatePlaceholderVisibility();
            ApplyDisplayMode();
            UpdateEmptyState(0, string.Empty);
            UpdateTabAppearance();
        }

        private void Control_Loaded(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            RefreshRecentSolutions();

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
            StopShortcutCapture();
            _scanCancellation?.Cancel();
        }

        private void Control_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(e.NewValue is bool isVisible) || !isVisible)
            {
                StopShortcutCapture();
                return;
            }

            // A hidden tool window keeps its WPF control alive. Reset transient picker
            // state when it is shown again, so each invocation starts with a fresh search.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!IsVisible)
                {
                    return;
                }

                SearchBox.Clear();
                ClearCurrentSelection();
                UpdatePlaceholderVisibility();
                ApplySearchFilter(false);
                RefreshRecentSolutions();
                if (_currentPage == PageKind.Settings)
                {
                    RefreshShortcutDisplay();
                }
            }));
        }

        private void RecentTabButton_Click(object sender, RoutedEventArgs e)
        {
            ShowPage(PageKind.RecentSolutions);
        }

        private void BrowserTabButton_Click(object sender, RoutedEventArgs e)
        {
            ShowPage(PageKind.SolutionBrowser);
        }

        private void SettingsTabButton_Click(object sender, RoutedEventArgs e)
        {
            ShowPage(PageKind.Settings);
        }

        private void ShowPage(PageKind page)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _currentPage = page;

            RecentPage.Visibility = page == PageKind.RecentSolutions ? Visibility.Visible : Visibility.Collapsed;
            BrowserPage.Visibility = page == PageKind.SolutionBrowser ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == PageKind.Settings ? Visibility.Visible : Visibility.Collapsed;
            FooterActions.Visibility = page == PageKind.Settings ? Visibility.Collapsed : Visibility.Visible;

            ClearCurrentSelection();
            UpdateTabAppearance();

            if (page == PageKind.RecentSolutions)
            {
                RefreshRecentSolutions();
            }
            else if (page == PageKind.SolutionBrowser && RootPaths.Count > 0 && _solutions.Count == 0)
            {
                StartScan();
            }
            else if (page == PageKind.SolutionBrowser)
            {
                ApplySearchFilter(false);
            }
            else if (page == PageKind.Settings)
            {
                StatusText.Text = "Settings are saved automatically";
                RefreshShortcutDisplay();
            }
        }

        private void UpdateTabAppearance()
        {
            SetTabAppearance(RecentTabButton, _currentPage == PageKind.RecentSolutions);
            SetTabAppearance(BrowserTabButton, _currentPage == PageKind.SolutionBrowser);
            SetTabAppearance(SettingsTabButton, _currentPage == PageKind.Settings);
        }

        private static void SetTabAppearance(Button button, bool isSelected)
        {
            button.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal;
            button.BorderThickness = isSelected ? new Thickness(0, 0, 0, 2) : new Thickness(0);
        }

        private void RefreshShortcutDisplay()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var package = SolutionBrowserPackage.Instance;
                if (package == null) return;
                _shortcutBindings.Clear();
                foreach (var binding in package.GetOpenCommandBindings())
                    _shortcutBindings.Add(binding);
                ShortcutEmptyText.Visibility = _shortcutBindings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                var selectedScope = ShortcutScopeComboBox.SelectedItem as string;
                ShortcutScopeComboBox.ItemsSource = package.GetKeyboardScopes();
                ShortcutScopeComboBox.SelectedItem = selectedScope != null &&
                    ((IEnumerable<string>)ShortcutScopeComboBox.ItemsSource).Contains(selectedScope, StringComparer.OrdinalIgnoreCase)
                    ? selectedScope : "Global";
            }
            catch (Exception ex)
            {
                StatusText.Text = "Unable to read keyboard bindings: " + ex.Message;
            }
        }

        // A tool-window WndProc hook is too late for Visual Studio accelerators:
        // the shell can consume a mapped shortcut during PreTranslateMessage before
        // the message reaches this HWND. A WH_KEYBOARD_LL hook sees the physical
        // input before it enters the application's message/accelerator pipeline.
        private const int WhKeyboardLl = 13;
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmSysKeyDown = 0x0104;
        private const int WmSysKeyUp = 0x0105;
        private const int VkShift = 0x10;
        private const int VkControl = 0x11;
        private const int VkMenu = 0x12;
        private const int VkLShift = 0xA0;
        private const int VkRShift = 0xA1;
        private const int VkLControl = 0xA2;
        private const int VkRControl = 0xA3;
        private const int VkLMenu = 0xA4;
        private const int VkRMenu = 0xA5;
        private const int VkLWin = 0x5B;
        private const int VkRWin = 0x5C;

        [StructLayout(LayoutKind.Sequential)]
        private struct LowLevelKeyboardData
        {
            public uint VirtualKey;
            public uint ScanCode;
            public uint Flags;
            public uint Time;
            public UIntPtr ExtraInfo;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string fileName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(
            int idHook, LowLevelKeyboardProc callback, IntPtr moduleHandle, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hookHandle);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(
            IntPtr hookHandle, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        private void ShortcutCaptureTextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            StartShortcutCapture();
        }

        private void ShortcutCaptureTextBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            StopShortcutCapture();
        }

        private void StartShortcutCapture()
        {
            if (_shortcutCaptureActive)
                return;

            _shortcutCapturePressedKeys.Clear();
            _capturedShortcut = string.Empty;
            _shortcutCaptureActive = true;

            // The callback is deliberately retained in a field for the entire hook
            // lifetime so the CLR cannot collect the delegate while Windows holds it.
            // Marshal.GetHINSTANCE(managedAssembly.Module) is not a usable native
            // HINSTANCE on modern .NET and can return -1 (causing error 126).
            // WH_KEYBOARD_LL callbacks run back on the installing thread; Windows
            // does not inject this callback into other processes. Load a genuine
            // native module handle for the desktop-wide hook registration and keep
            // its reference alive for the lifetime of this Visual Studio process.
            if (_shortcutCaptureModuleHandle == IntPtr.Zero)
            {
                _shortcutCaptureModuleHandle = LoadLibrary("user32.dll");
                if (_shortcutCaptureModuleHandle == IntPtr.Zero)
                {
                    var loadError = Marshal.GetLastWin32Error();
                    _shortcutCaptureActive = false;
                    StatusText.Text = "Unable to load the native keyboard hook module (Windows error " +
                        loadError + ": " + new System.ComponentModel.Win32Exception(loadError).Message + ").";
                    ShortcutCaptureTextBox.Text = "Click to capture a shortcut...";
                    return;
                }
            }

            _shortcutCaptureHook = SetWindowsHookEx(
                WhKeyboardLl, _shortcutCaptureHookProc!, _shortcutCaptureModuleHandle, 0);

            if (_shortcutCaptureHook == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                _shortcutCaptureActive = false;
                StatusText.Text = "Unable to intercept keyboard input (Windows error " + error + ": " +
                    new System.ComponentModel.Win32Exception(error).Message + ").";
                ShortcutCaptureTextBox.Text = "Click to capture a shortcut...";
                return;
            }

            ShortcutCaptureTextBox.Text = "Press the first shortcut stroke...";
            StatusText.Text = "Keyboard shortcuts are suspended while this field has focus.";
        }

        private void StopShortcutCapture()
        {
            var wasActive = _shortcutCaptureActive;
            _shortcutCaptureActive = false;
            _shortcutCapturePressedKeys.Clear();

            if (_shortcutCaptureHook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_shortcutCaptureHook);
                _shortcutCaptureHook = IntPtr.Zero;
            }

            if (ShortcutCaptureTextBox != null && string.IsNullOrEmpty(_capturedShortcut))
                ShortcutCaptureTextBox.Text = "Click to capture a shortcut...";

            if (wasActive && IsVisible && _currentPage == PageKind.Settings)
                StatusText.Text = "Shortcut capture ended.";
        }

        private IntPtr ShortcutCaptureKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || !_shortcutCaptureActive || !IsShortcutCaptureTargetActive())
                return CallNextHookEx(_shortcutCaptureHook, nCode, wParam, lParam);

            var message = wParam.ToInt32();
            if (message != WmKeyDown && message != WmKeyUp &&
                message != WmSysKeyDown && message != WmSysKeyUp)
            {
                return CallNextHookEx(_shortcutCaptureHook, nCode, wParam, lParam);
            }

            var data = Marshal.PtrToStructure<LowLevelKeyboardData>(lParam);
            var virtualKey = unchecked((int)data.VirtualKey);

            if (message == WmKeyDown || message == WmSysKeyDown)
            {
                var isFirstKeyDown = _shortcutCapturePressedKeys.Add(virtualKey);
                if (isFirstKeyDown && !IsShortcutModifier(virtualKey))
                    CaptureShortcutKey(virtualKey);
            }
            else
            {
                _shortcutCapturePressedKeys.Remove(virtualKey);
            }

            // Returning non-zero prevents this key event reaching Visual Studio,
            // Windows accelerators, menu handling, or the focused WPF control.
            return new IntPtr(1);
        }

        private bool IsShortcutCaptureTargetActive()
        {
            if (!IsLoaded || !IsVisible || ShortcutCaptureTextBox == null ||
                !ShortcutCaptureTextBox.IsKeyboardFocused)
            {
                return false;
            }

            var foregroundWindow = GetForegroundWindow();
            if (foregroundWindow == IntPtr.Zero)
                return false;

            GetWindowThreadProcessId(foregroundWindow, out var foregroundProcessId);
            return foregroundProcessId == CurrentProcessId;
        }

        private static bool IsShortcutModifier(int virtualKey)
        {
            return virtualKey == VkShift || virtualKey == VkControl || virtualKey == VkMenu ||
                   virtualKey == VkLShift || virtualKey == VkRShift ||
                   virtualKey == VkLControl || virtualKey == VkRControl ||
                   virtualKey == VkLMenu || virtualKey == VkRMenu ||
                   virtualKey == VkLWin || virtualKey == VkRWin;
        }

        private void CaptureShortcutKey(int virtualKey)
        {
            var parts = new List<string>();
            if (IsAnyKeyDown(VkControl, VkLControl, VkRControl)) parts.Add("Ctrl");
            if (IsAnyKeyDown(VkMenu, VkLMenu, VkRMenu)) parts.Add("Alt");
            if (IsAnyKeyDown(VkShift, VkLShift, VkRShift)) parts.Add("Shift");
            if (IsAnyKeyDown(VkLWin, VkRWin)) parts.Add("Win");

            var isFirstStroke = string.IsNullOrEmpty(_capturedShortcut);
            if (parts.Count == 0 && isFirstStroke)
            {
                // Keep the existing protection against accidentally assigning a
                // plain character as a one-stroke shortcut. Visual Studio does
                // allow the second stroke of a chord to be an unmodified key.
                ShortcutCaptureTextBox.Text = "Hold Ctrl, Alt or Shift with a key";
                return;
            }

            var key = KeyInterop.KeyFromVirtualKey(virtualKey);
            var keyName = (int)key >= (int)Key.D0 && (int)key <= (int)Key.D9
                ? ((int)key - (int)Key.D0).ToString()
                : key.ToString();
            if (string.IsNullOrWhiteSpace(keyName) || key == Key.None)
                keyName = "VK_" + virtualKey.ToString("X2");
            if (keyName.Length == 1)
                keyName = keyName.ToUpperInvariant();

            parts.Add(keyName);
            var stroke = string.Join("+", parts);

            if (string.IsNullOrEmpty(_capturedShortcut))
            {
                // Keep the first stroke as a valid single-key shortcut. If another
                // stroke is entered before focus leaves the capture box, it becomes
                // a Visual Studio two-stroke chord. Clicking Add immediately after
                // this point still registers an ordinary one-stroke shortcut.
                _capturedShortcut = stroke;
                ShortcutCaptureTextBox.Text = stroke + ", …";
                StatusText.Text = "First stroke captured. Press a second stroke for a chord, or click Add shortcut for a single-stroke binding.";
                return;
            }

            // Visual Studio supports one- and two-stroke shortcuts. Once the second
            // stroke has been captured, continue swallowing keyboard input until
            // focus leaves the field, but do not append a third stroke.
            if (_capturedShortcut.IndexOf(',') >= 0)
                return;

            _capturedShortcut += ", " + stroke;
            ShortcutCaptureTextBox.Text = _capturedShortcut;
            StatusText.Text = "Two-stroke chord captured.";
        }

        private bool IsAnyKeyDown(params int[] virtualKeys)
        {
            return virtualKeys.Any(_shortcutCapturePressedKeys.Contains);
        }

        private void AddShortcutButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(_capturedShortcut))
            {
                StatusText.Text = "Press a key combination first.";
                ShortcutCaptureTextBox.Focus();
                return;
            }

            var scope = ShortcutScopeComboBox.SelectedItem as string ?? "Global";
            var package = SolutionBrowserPackage.Instance;
            if (package == null) return;

            try
            {
                var conflicts = package.FindShortcutConflicts(scope, _capturedShortcut);
                var removeConflicts = false;
                if (conflicts.Count > 0)
                {
                    var details = string.Join(Environment.NewLine, conflicts.Select(conflict =>
                        conflict.CommandName + " (" + conflict.Binding + ")" +
                        (string.IsNullOrWhiteSpace(conflict.Reason) ? string.Empty : " — " + conflict.Reason)));
                    var uiShell = Package.GetGlobalService(typeof(SVsUIShell)) as IVsUIShell;
                    if (uiShell == null)
                    {
                        throw new InvalidOperationException("Visual Studio's themed dialog service is unavailable.");
                    }

                    var bindAnyway = VsShellUtilities.PromptYesNo(
                        "This shortcut is already assigned to:" + Environment.NewLine + Environment.NewLine +
                        details + Environment.NewLine + Environment.NewLine +
                        "Bind anyway? The conflicting shortcuts will be removed.",
                        "Keyboard shortcut conflict",
                        OLEMSGICON.OLEMSGICON_WARNING,
                        uiShell);
                    if (!bindAnyway) return;
                    removeConflicts = true;
                }

                package.AddOpenCommandBinding(scope, _capturedShortcut, removeConflicts);
                _capturedShortcut = string.Empty;
                StopShortcutCapture();
                ShortcutCaptureTextBox.Text = "Click to capture a shortcut...";
                RefreshShortcutDisplay();
                StatusText.Text = "Shortcut added.";
            }
            catch (Exception ex)
            {
                MessageBox.Show("Visual Studio could not update the keyboard shortcut." +
                    Environment.NewLine + Environment.NewLine + ex.Message,
                    "Unable to assign shortcut", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RemoveShortcutButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(sender is Button button)) return;

            // Each row's string is immutable and is also its DataContext. Read
            // the row identity from the data context rather than relying on a
            // Tag value that can become stale when the ItemsControl is rebuilt.
            var binding = button.DataContext as string ?? button.Tag as string;
            if (string.IsNullOrWhiteSpace(binding)) return;

            try
            {
                var package = SolutionBrowserPackage.Instance ??
                    throw new InvalidOperationException("The Solution Browser package is unavailable.");
                package.RemoveOpenCommandBinding(binding);
                RefreshShortcutDisplay();
                StatusText.Text = "Shortcut removed.";
            }
            catch (Exception ex)
            {
                RefreshShortcutDisplay();
                MessageBox.Show("Visual Studio could not remove the keyboard shortcut." +
                    Environment.NewLine + Environment.NewLine + ex.Message,
                    "Unable to remove shortcut", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RefreshRecentButton_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            RefreshRecentSolutions();
        }

        private void RefreshRecentSolutions()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (RecentSolutionsList.SelectedItem is SolutionEntry selected && ReferenceEquals(selected, _selectedSolution))
            {
                _selectedSolution = null;
                RecentSolutionsList.SelectedItem = null;
                UpdateActionButtons();
            }
            _recentSolutions.Clear();

            try
            {
                // Read the active Visual Studio instance's recent project history.
                // The Projects category contains solution paths as well as project files;
                // only .sln and .slnx entries are shown here.
                var package = SolutionBrowserPackage.Instance;
                if (package == null)
                {
                    RecentEmptyStateText.Text = "Visual Studio's recent solution history is not available right now.";
                    RecentEmptyStateText.Visibility = Visibility.Visible;
                    if (_currentPage == PageKind.RecentSolutions)
                    {
                        StatusText.Text = "Recent solutions unavailable";
                    }
                    return;
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var storedPath in package.GetRecentProjectMruEntries())
                {
                    var fullPath = NormalizeRecentSolutionPath(storedPath);
                    if (string.IsNullOrWhiteSpace(fullPath) || !seen.Add(fullPath))
                    {
                        continue;
                    }

                    var extension = Path.GetExtension(fullPath);
                    if (!extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) &&
                        !extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var directory = Path.GetDirectoryName(fullPath);
                    if (string.IsNullOrWhiteSpace(directory))
                    {
                        continue;
                    }

                    _recentSolutions.Add(new SolutionEntry(fullPath, directory));
                }

                RecentEmptyStateText.Text = "No recent solutions were found in Visual Studio's recent project history. Open a solution to see it here.";
                RecentEmptyStateText.Visibility = _recentSolutions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_currentPage == PageKind.RecentSolutions)
                {
                    var missingCount = _recentSolutions.Count(entry => entry.IsMissing);
                    StatusText.Text = _recentSolutions.Count == 1
                        ? "1 recent solution"
                        : _recentSolutions.Count + " recent solutions";
                    if (missingCount > 0)
                    {
                        StatusText.Text += " · " + missingCount + " missing";
                    }
                }
            }
            catch (Exception)
            {
                RecentEmptyStateText.Text = "Couldn't read Visual Studio's recent solution history.";
                RecentEmptyStateText.Visibility = Visibility.Visible;
                if (_currentPage == PageKind.RecentSolutions)
                {
                    StatusText.Text = "Recent solutions unavailable";
                }
            }
        }

        private static string NormalizeRecentSolutionPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            try
            {
                var value = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                    Uri.TryCreate(value, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
                {
                    value = fileUri.LocalPath;
                }

                return Path.GetFullPath(value);
            }
            catch
            {
                return string.Empty;
            }
        }

        private void RecentSolutionsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedSolution = RecentSolutionsList.SelectedItem as SolutionEntry;
            UpdateActionButtons();
        }

        private void RecentSolutionsList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (e.ChangedButton != MouseButton.Middle)
            {
                return;
            }

            var item = ItemsControl.ContainerFromElement(RecentSolutionsList, e.OriginalSource as DependencyObject) as ListViewItem;
            if (item?.DataContext is SolutionEntry entry)
            {
                RecentSolutionsList.SelectedItem = entry;
                OpenSolution(entry, true);
                e.Handled = true;
            }
        }

        private void RecentSolutionsList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(RecentSolutionsList, e.OriginalSource as DependencyObject) as ListViewItem;
            if (item?.DataContext is SolutionEntry entry)
            {
                RecentSolutionsList.SelectedItem = entry;
            }
        }

        private void RecentSolutionsList_KeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (e.Key == Key.Enter && RecentSolutionsList.SelectedItem is SolutionEntry entry)
            {
                var openInNewWindow = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                OpenSolution(entry, openInNewWindow);
                e.Handled = true;
            }
        }

        private void RemoveFromRecentMenuItem_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var entry = RecentSolutionsList.SelectedItem as SolutionEntry ?? _selectedSolution;
            if (entry == null)
            {
                return;
            }

            try
            {
                var package = SolutionBrowserPackage.Instance;
                if (package == null)
                {
                    throw new InvalidOperationException("Visual Studio's recent-solution history is unavailable.");
                }

                package.RemoveRecentProjectMruEntry(entry.FullPath);
                _selectedSolution = null;
                RecentSolutionsList.SelectedItem = null;
                RefreshRecentSolutions();
                StatusText.Text = "Removed from recent solutions";
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Visual Studio could not remove this solution from its recent history." +
                    Environment.NewLine + Environment.NewLine + ex.Message,
                    "Unable to remove recent solution",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ShowOnStartupCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded)
            {
                return;
            }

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

        private void OrganiseIntoFoldersCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded)
            {
                return;
            }

            SaveSettings();
            ApplyDisplayMode();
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

        private void RootPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdatePlaceholderVisibility();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdatePlaceholderVisibility();
            ApplySearchFilter(true);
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

            RescanButton.IsEnabled = false;
            if (_currentPage == PageKind.SolutionBrowser)
            {
                StatusText.Text = "Scanning folders…";
            }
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

                ApplySearchFilter(true);
            }
            catch (OperationCanceledException)
            {
                // A newer scan has replaced this one, or the window has been unloaded.
            }
            catch (Exception ex)
            {
                if (_currentPage == PageKind.SolutionBrowser)
                {
                    StatusText.Text = "Scan failed";
                }
                MessageBox.Show("An error occurred while scanning the configured folders.\n\n" + ex.Message,
                    "Solution Browser", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (ReferenceEquals(_scanCancellation, cancellation))
                {
                    RescanButton.IsEnabled = true;
                    cancellation.Dispose();
                    _scanCancellation = null;
                }
            }
        }

        private void ApplySearchFilter(bool clearSelection)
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

            if (clearSelection)
            {
                ClearCurrentSelection();
            }

            var matching = _solutions
                .Where(entry => query.Length == 0 || entry.SearchText.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            RebuildFolderTree(matching, query.Length > 0);

            if (_currentPage == PageKind.SolutionBrowser)
            {
                if (query.Length == 0)
                {
                    StatusText.Text = _solutions.Count + (_solutions.Count == 1 ? " solution found" : " solutions found");
                }
                else
                {
                    StatusText.Text = matching.Count + " of " + _solutions.Count + " solutions match";
                }
            }

            UpdateEmptyState(matching.Count, query);
        }

        private void RebuildFolderTree(IReadOnlyCollection<SolutionEntry> entries, bool expandMatches)
        {
            FolderRoots.Clear();
            var roots = new Dictionary<string, SolutionTreeNode>(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in entries)
            {
                if (!roots.TryGetValue(entry.RootPath, out var rootNode))
                {
                    var rootName = Path.GetFileName(entry.RootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrWhiteSpace(rootName))
                    {
                        rootName = entry.RootPath;
                    }

                    rootNode = new SolutionTreeNode(rootName, entry.RootPath) { IsExpanded = true };
                    roots.Add(entry.RootPath, rootNode);
                }

                var current = rootNode;
                var relativeDirectory = entry.RelativeDirectory;
                if (!string.IsNullOrWhiteSpace(relativeDirectory) && relativeDirectory != "(root)")
                {
                    var segments = relativeDirectory.Split(
                        new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '/', '\\' },
                        StringSplitOptions.RemoveEmptyEntries);

                    foreach (var segment in segments)
                    {
                        var next = current.Children.FirstOrDefault(node =>
                            !node.IsSolution && node.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));
                        if (next == null)
                        {
                            var path = Path.Combine(current.FullPath, segment);
                            next = new SolutionTreeNode(segment, path);
                            current.Children.Add(next);
                        }

                        current = next;
                    }
                }

                var displayName = GetSolutionDisplayName(entry, entries);
                current.Children.Add(new SolutionTreeNode(displayName, entry.FullPath, entry));
            }

            foreach (var root in roots.Values.OrderBy(node => node.Name, StringComparer.OrdinalIgnoreCase))
            {
                var normalized = new List<SolutionTreeNode>();
                foreach (var child in root.Children)
                {
                    normalized.Add(child.IsSolution ? child : NormalizeFolderNode(child, expandMatches));
                }

                var sorted = normalized
                    .OrderBy(node => node.IsSolution ? 1 : 0)
                    .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                root.ReplaceChildren(sorted);
                root.IsExpanded = true;
                FolderRoots.Add(root);
            }
        }

        private static string GetSolutionDisplayName(SolutionEntry entry, IReadOnlyCollection<SolutionEntry> entries)
        {
            var baseName = Path.GetFileNameWithoutExtension(entry.FileName);
            var duplicateBaseName = entries.Count(other =>
                other.RootPath.Equals(entry.RootPath, StringComparison.OrdinalIgnoreCase) &&
                other.RelativeDirectory.Equals(entry.RelativeDirectory, StringComparison.OrdinalIgnoreCase) &&
                Path.GetFileNameWithoutExtension(other.FileName).Equals(baseName, StringComparison.OrdinalIgnoreCase)) > 1;

            return duplicateBaseName ? entry.FileName : baseName;
        }

        private static SolutionTreeNode NormalizeFolderNode(SolutionTreeNode folder, bool expandMatches)
        {
            var normalizedChildren = new List<SolutionTreeNode>();
            foreach (var child in folder.Children)
            {
                normalizedChildren.Add(child.IsSolution ? child : NormalizeFolderNode(child, expandMatches));
            }
            folder.ReplaceChildren(normalizedChildren
                .OrderBy(node => node.IsSolution ? 1 : 0)
                .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
                .ToList());

            // A directory containing only its matching solution file is redundant:
            // show the solution at the parent level, not as a file nested in its own folder.
            if (folder.Children.Count == 1 && folder.Children[0].IsSolution)
            {
                var solutionName = Path.GetFileNameWithoutExtension(folder.Children[0].Solution!.FileName);
                if (folder.Name.Equals(solutionName, StringComparison.OrdinalIgnoreCase))
                {
                    return folder.Children[0];
                }
            }

            // Compact folder chains (VS Code-style): if a folder contains only one
            // child folder, combine their names until a branch or solution is reached.
            while (folder.Children.Count == 1 && !folder.Children[0].IsSolution)
            {
                var onlyChild = folder.Children[0];
                folder.Name = folder.Name + "\\" + onlyChild.Name;
                folder.FullPath = onlyChild.FullPath;
                folder.ReplaceChildren(onlyChild.Children.ToList());
            }

            folder.IsExpanded = expandMatches;
            return folder;
        }

        private void ApplyDisplayMode()
        {
            var folderMode = OrganiseIntoFoldersCheckBox.IsChecked == true;
            FolderTree.Visibility = folderMode ? Visibility.Visible : Visibility.Collapsed;
            SolutionsList.Visibility = folderMode ? Visibility.Collapsed : Visibility.Visible;
            ClearCurrentSelection();
            ApplySearchFilter(false);
        }

        private void UpdateEmptyState(int visibleCount, string query)
        {
            if (RootPaths.Count == 0)
            {
                EmptyStateText.Text = "Add a source root folder to start indexing solutions.";
                EmptyStateText.Visibility = Visibility.Visible;
            }
            else if (_solutions.Count == 0)
            {
                EmptyStateText.Text = "No .sln or .slnx files were found. Check the configured roots and rescan.";
                EmptyStateText.Visibility = Visibility.Visible;
            }
            else if (visibleCount == 0)
            {
                EmptyStateText.Text = string.IsNullOrWhiteSpace(query)
                    ? "No .sln or .slnx files were found. Check the configured roots and rescan."
                    : "No solutions match your search.";
                EmptyStateText.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyStateText.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdatePlaceholderVisibility()
        {
            if (RootPathHint != null && RootPathTextBox != null)
            {
                RootPathHint.Visibility = string.IsNullOrEmpty(RootPathTextBox.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (SearchHint != null && SearchBox != null)
            {
                SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void ClearCurrentSelection()
        {
            _selectedSolution = null;
            if (SolutionsList != null)
            {
                SolutionsList.SelectedItem = null;
            }
            if (RecentSolutionsList != null)
            {
                RecentSolutionsList.SelectedItem = null;
            }
            UpdateActionButtons();
        }

        private void UpdateActionButtons()
        {
            var hasSelection = _selectedSolution != null;
            OpenCurrentButton.IsEnabled = hasSelection;
            OpenNewButton.IsEnabled = hasSelection;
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
            _selectedSolution = SolutionsList.SelectedItem as SolutionEntry;
            UpdateActionButtons();
        }

        private void SolutionItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (e.ChangedButton != MouseButton.Left || !(sender is ListViewItem item) ||
                !(item.DataContext is SolutionEntry entry))
            {
                return;
            }

            var ownerList = ItemsControl.ItemsControlFromItemContainer(item) as ListView;
            if (ownerList != null)
            {
                ownerList.SelectedItem = entry;
            }
            OpenSolution(entry, false);
            e.Handled = true;
        }

        private void SolutionsList_KeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (e.Key == Key.Enter && _selectedSolution != null)
            {
                var openInNewWindow = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                OpenSolution(_selectedSolution, openInNewWindow);
                e.Handled = true;
            }
        }

        private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            _selectedSolution = (e.NewValue as SolutionTreeNode)?.Solution;
            UpdateActionButtons();
        }

        private void FolderTree_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var item = ItemsControl.ContainerFromElement(null, e.OriginalSource as DependencyObject) as TreeViewItem;
            if (item?.DataContext is SolutionTreeNode node && node.Solution != null && e.ChangedButton == MouseButton.Middle)
            {
                item.IsSelected = true;
                OpenSolution(node.Solution, true);
                e.Handled = true;
            }
        }

        private void FolderTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(null, e.OriginalSource as DependencyObject) as TreeViewItem;
            if (item != null)
            {
                item.IsSelected = true;
            }
        }

        private void FolderTreeItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (e.ChangedButton == MouseButton.Left && sender is TreeViewItem item &&
                item.DataContext is SolutionTreeNode node && node.Solution != null)
            {
                OpenSolution(node.Solution, false);
                e.Handled = true;
            }
        }

        private void FolderTree_KeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (e.Key == Key.Enter && _selectedSolution != null)
            {
                var openInNewWindow = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                OpenSolution(_selectedSolution, openInNewWindow);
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
            if (_selectedSolution != null)
            {
                Clipboard.SetText(_selectedSolution.FullPath);
            }
        }

        private void OpenSelected(bool inNewWindow)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_selectedSolution != null)
            {
                OpenSolution(_selectedSolution, inNewWindow);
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
                    SolutionBrowserPackage.Instance?.PromoteRecentProjectMruEntry(entry.FullPath);
                    if (_currentPage == PageKind.RecentSolutions)
                    {
                        RefreshRecentSolutions();
                    }
                    return;
                }

                var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
                if (dte == null)
                {
                    throw new InvalidOperationException("Visual Studio's automation service is unavailable.");
                }

                dte.Solution.Open(entry.FullPath);
                SolutionBrowserPackage.Instance?.PromoteRecentProjectMruEntry(entry.FullPath);

                // Hide only after DTE has successfully opened the solution in this instance.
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
                ShowOnStartup = ShowOnStartupCheckBox.IsChecked == true,
                OrganiseIntoFolders = OrganiseIntoFoldersCheckBox.IsChecked == true
            });
        }
    }
}
