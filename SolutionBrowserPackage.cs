using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using DTE = EnvDTE.DTE;
using Microsoft.VisualStudio;
using System.Windows.Threading;
using SolutionBrowser.Services;

namespace SolutionBrowser
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(SolutionBrowserToolWindow))]
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageGuidString)]
    public sealed class SolutionBrowserPackage : AsyncPackage
    {
        public const string PackageGuidString = "5B492C42-2C3C-441F-BDCB-AD84A7806F4B";
        private static readonly Guid CommandSet = new Guid("B9C1C129-4C03-42AE-AE10-5E3B1CF68761");
        private const int OpenSolutionBrowserCommandId = 0x0100;

        public static SolutionBrowserPackage? Instance { get; private set; }

        // The modern ProjectMruList data source is cached by Visual Studio for the
        // lifetime of the IDE. Keep a session-level exclusion as a fallback in case
        // a particular VS build exposes the collection as read-only.
        private readonly HashSet<string> _suppressedRecentProjectPaths =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            // Keep package initialization minimal: register the command only.
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            Instance = this;

            var commandService = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            if (commandService != null)
            {
                var commandId = new CommandID(CommandSet, OpenSolutionBrowserCommandId);
                commandService.AddCommand(new MenuCommand(ShowSolutionBrowser, commandId));
            }
        }

        protected override async Task OnAfterPackageLoadedAsync(CancellationToken cancellationToken)
        {
            if (!SettingsStore.Load().ShowOnStartup)
            {
                return;
            }

            try
            {
                if (!await WaitForShellInitializationAsync(cancellationToken))
                {
                    return;
                }

                // Let Visual Studio finish processing its initial startup work,
                // including opening any solution passed to devenv.exe.
                await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

                var solution = await GetServiceAsync(typeof(SVsSolution)) as IVsSolution;
                if (solution == null)
                {
                    return;
                }

                // Never display the browser while a solution is opening,
                // or when a solution is already open.
                Marshal.ThrowExceptionForHR(solution.GetProperty(
                    (int)VsSolutionPropID.IsSolutionOpening,
                    out object isOpeningValue));

                Marshal.ThrowExceptionForHR(solution.GetProperty(
                    (int)VsSolutionPropID.IsSolutionOpen,
                    out object isOpenValue));

                var isSolutionOpening = isOpeningValue is bool opening && opening;
                var isSolutionOpen = isOpenValue is bool open && open;

                if (isSolutionOpening || isSolutionOpen)
                {
                    return;
                }

                await ShowSolutionBrowserWindowAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Visual Studio is shutting down.
            }
            catch (Exception ex)
            {
                await JoinableTaskFactory.SwitchToMainThreadAsync(CancellationToken.None);
                ActivityLog.LogError("Solution Browser", ex.ToString());
            }
        }

        public override IVsAsyncToolWindowFactory GetAsyncToolWindowFactory(Guid toolWindowType)
        {
            if (toolWindowType == typeof(SolutionBrowserToolWindow).GUID)
            {
                return this;
            }

            return base.GetAsyncToolWindowFactory(toolWindowType);
        }

        protected override string GetToolWindowTitle(Type toolWindowType, int id)
        {
            if (toolWindowType == typeof(SolutionBrowserToolWindow))
            {
                return "Solution Browser";
            }

            return base.GetToolWindowTitle(toolWindowType, id);
        }

        protected override Task<object> InitializeToolWindowAsync(Type toolWindowType, int id, CancellationToken cancellationToken)
        {
            // The tool window currently has no expensive state to prepare. Returning a
            // state object enables Visual Studio's asynchronous tool-window construction path.
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object>("Solution Browser");
        }

        /// <summary>
        /// Reads Visual Studio's recent project/solution entries in the same order used
        /// by its Recent Projects experience. Shell MRU and registry data are fallbacks.
        /// </summary>
        public IReadOnlyList<string> GetRecentProjectMruEntries()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var entries = new List<string>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Read the same ordered collection used by Visual Studio's Recent Projects
            // experience. This is more accurate than sorting registry value names, and
            // remains available even when IVsMRUItemsStore.GetMRUItems returns no items.
            if (TryAppendProjectMruListEntries(entries, seenPaths) && entries.Count > 0)
            {
                return FilterSuppressedRecentProjectPaths(entries);
            }

            var categories = new[]
            {
                // Projects is Visual Studio's primary Recent Projects and Solutions list.
                // SolutionFiles supplements it for solution entries tracked separately.
                VSConstants.MruList.Projects,
                VSConstants.MruList.SolutionFiles
            };

            var mruStore = Package.GetGlobalService(typeof(SVsMRUItemsStore)) as IVsMRUItemsStore;
            foreach (var category in categories)
            {
                var readFromService = false;
                if (mruStore != null)
                {
                    try
                    {
                        // GetMRUItems returns items in Visual Studio's own MRU order.
                        // Do not sort these by registry value name: those names are storage
                        // slots, not a reliable timestamp or recency rank.
                        const int maxItems = 2048;
                        var buffer = new string[maxItems];
                        var categoryForCall = category;
                        var fetched = mruStore.GetMRUItems(
                            ref categoryForCall,
                            string.Empty,
                            (uint)buffer.Length,
                            buffer);

                        var count = (int)Math.Min(fetched, (uint)buffer.Length);
                        for (var i = 0; i < count; i++)
                        {
                            AddRecentMruPath(entries, seenPaths, buffer[i]);
                        }

                        readFromService = fetched > 0;
                    }
                    catch (Exception)
                    {
                        // Fall back to the active instance's registry-backed MRU entries.
                    }
                }

                if (readFromService)
                {
                    continue;
                }

                AppendRegistryMruEntries(category, entries, seenPaths);
            }

            return FilterSuppressedRecentProjectPaths(entries);
        }

        private IReadOnlyList<string> FilterSuppressedRecentProjectPaths(List<string> entries)
        {
            return entries
                .Where(path => !_suppressedRecentProjectPaths.Contains(NormalizeMruPath(path)))
                .ToList();
        }

        private static readonly Guid ProjectMruListDataSourceId =
            new Guid("9099AD98-3136-4ACA-A9AC-7EEEAEE51DCA");

        private bool TryAppendProjectMruListEntries(List<string> entries, HashSet<string> seenPaths)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                var dataSourceFactory = Package.GetGlobalService(typeof(SVsDataSourceFactory)) as IVsDataSourceFactory;
                if (dataSourceFactory == null)
                {
                    return false;
                }

                IVsUIDataSource projectMruList;
                var hr = dataSourceFactory.GetDataSource(ProjectMruListDataSourceId, 1, out projectMruList);
                if (hr < 0 || projectMruList == null)
                {
                    return false;
                }

                // ProjectMruList is an internal Visual Studio type. Reflection keeps the
                // extension independent of a compile-time reference to Shell.UI.Internal.
                var projectMruListType = FindVisualStudioInternalType(
                    "Microsoft.VisualStudio.PlatformUI.ProjectMruList");
                var fileSystemMruItemType = FindVisualStudioInternalType(
                    "Microsoft.VisualStudio.PlatformUI.FileSystemMruItem");
                if (projectMruListType == null || fileSystemMruItemType == null)
                {
                    return false;
                }

                var itemsProperty = projectMruListType.GetProperty(
                    "Items", BindingFlags.Public | BindingFlags.Instance);
                var pathProperty = fileSystemMruItemType.GetProperty(
                    "Path", BindingFlags.Public | BindingFlags.Instance);
                if (itemsProperty == null || pathProperty == null)
                {
                    return false;
                }

                var items = itemsProperty.GetValue(projectMruList) as System.Collections.IEnumerable;
                if (items == null)
                {
                    return false;
                }

                // Stage the results so a reflection failure cannot leave a partial list
                // ahead of the fallback data.
                var orderedPaths = new List<string>();
                var orderedSeenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in items)
                {
                    if (item == null || !fileSystemMruItemType.IsInstanceOfType(item))
                    {
                        continue;
                    }

                    var path = Convert.ToString(pathProperty.GetValue(item), CultureInfo.InvariantCulture);
                    AddRecentMruPath(orderedPaths, orderedSeenPaths, path);
                }

                if (orderedPaths.Count == 0)
                {
                    return false;
                }

                foreach (var path in orderedPaths)
                {
                    AddRecentMruPath(entries, seenPaths, path);
                }

                return true;
            }
            catch (Exception)
            {
                // Internal shell implementation details can change between VS releases.
                // The supported MRU service and registry reader below are fallbacks.
                return false;
            }
        }

        /// <summary>
        /// Mutates Visual Studio's live Recent Projects collection. Editing only the
        /// registry is insufficient because ProjectMruList keeps an in-memory cache
        /// until the IDE is restarted.
        /// </summary>
        private bool TryMutateLiveProjectMruListEntry(string solutionPath, bool remove)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var targetPath = NormalizeMruPath(solutionPath);
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return false;
            }

            try
            {
                var dataSourceFactory = Package.GetGlobalService(typeof(SVsDataSourceFactory)) as IVsDataSourceFactory;
                if (dataSourceFactory == null)
                {
                    return false;
                }

                IVsUIDataSource projectMruList;
                var hr = dataSourceFactory.GetDataSource(ProjectMruListDataSourceId, 1, out projectMruList);
                if (hr < 0 || projectMruList == null)
                {
                    return false;
                }

                var projectMruListType = FindVisualStudioInternalType(
                    "Microsoft.VisualStudio.PlatformUI.ProjectMruList");
                var fileSystemMruItemType = FindVisualStudioInternalType(
                    "Microsoft.VisualStudio.PlatformUI.FileSystemMruItem");
                if (projectMruListType == null || fileSystemMruItemType == null)
                {
                    return false;
                }

                var itemsProperty = projectMruListType.GetProperty(
                    "Items", BindingFlags.Public | BindingFlags.Instance);
                var pathProperty = fileSystemMruItemType.GetProperty(
                    "Path", BindingFlags.Public | BindingFlags.Instance);
                if (itemsProperty == null || pathProperty == null)
                {
                    return false;
                }

                var itemsObject = itemsProperty.GetValue(projectMruList);
                var items = itemsObject as System.Collections.IEnumerable;
                var mutableItems = itemsObject as IVsUIDynamicCollection;
                var mutableList = itemsObject as System.Collections.IList;
                if (items == null || (mutableItems == null && mutableList == null))
                {
                    return false;
                }

                var matches = new List<Tuple<uint, object>>();
                uint index = 0;
                foreach (var item in items)
                {
                    var path = item == null || !fileSystemMruItemType.IsInstanceOfType(item)
                        ? string.Empty
                        : Convert.ToString(pathProperty.GetValue(item), CultureInfo.InvariantCulture) ?? string.Empty;
                    if (PathsEqual(NormalizeMruPath(path), targetPath))
                    {
                        matches.Add(Tuple.Create(index, item));
                    }

                    index++;
                }

                if (matches.Count == 0)
                {
                    return false;
                }

                if (remove)
                {
                    var removedAny = false;
                    // Remove from the end so earlier indices remain stable.
                    for (var i = matches.Count - 1; i >= 0; i--)
                    {
                        int removeHr;
                        if (mutableItems != null)
                        {
                            removeHr = mutableItems.RemoveItem(matches[i].Item1);
                        }
                        else
                        {
                            mutableList!.RemoveAt(checked((int)matches[i].Item1));
                            removeHr = 0;
                        }

                        if (removeHr >= 0)
                        {
                            removedAny = true;
                        }
                    }
                    return removedAny;
                }

                var firstMatch = matches[0];
                if (firstMatch.Item1 == 0)
                {
                    return true;
                }

                var originalIndex = firstMatch.Item1;
                if (mutableList != null && mutableItems == null)
                {
                    var item = firstMatch.Item2;
                    mutableList.RemoveAt(checked((int)originalIndex));
                    try
                    {
                        mutableList.Insert(0, item);
                        return true;
                    }
                    catch
                    {
                        // Restore the original position if insertion fails after removal.
                        mutableList.Insert(Math.Min(checked((int)originalIndex), mutableList.Count), item);
                        throw;
                    }
                }

                IVsUIDataSource itemDataSource = firstMatch.Item2 as IVsUIDataSource;
                if (itemDataSource == null)
                {
                    var getItemHr = mutableItems!.GetItem(originalIndex, out itemDataSource);
                    if (getItemHr < 0 || itemDataSource == null)
                    {
                        return false;
                    }
                }

                Marshal.ThrowExceptionForHR(mutableItems!.RemoveItem(originalIndex));
                try
                {
                    Marshal.ThrowExceptionForHR(mutableItems.InsertItem(0, itemDataSource));
                    return true;
                }
                catch
                {
                    // Restore the original position if insertion fails after removal.
                    try
                    {
                        uint currentCount;
                        if (mutableItems.get_Count(out currentCount) >= 0)
                        {
                            var restoreIndex = Math.Min(originalIndex, currentCount);
                            mutableItems.InsertItem(restoreIndex, itemDataSource);
                        }
                    }
                    catch
                    {
                        // Preserve the original insert failure.
                    }
                    throw;
                }
            }
            catch (Exception ex)
            {
                ActivityLog.LogWarning("Solution Browser", "Could not mutate Visual Studio's live ProjectMruList: " + ex);
                return false;
            }
        }

        /// <summary>
        /// Moves an existing solution to the top of the live Visual Studio recent list.
        /// </summary>
        public void PromoteRecentProjectMruEntry(string solutionPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var targetPath = NormalizeMruPath(solutionPath);
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return;
            }

            _suppressedRecentProjectPaths.Remove(targetPath);
            if (TryMutateLiveProjectMruListEntry(targetPath, remove: false))
            {
                return;
            }

            // Compatibility fallback for VS instances that do not expose the live
            // ProjectMruList collection as a mutable IVsUIDynamicCollection.
            var mruStore = Package.GetGlobalService(typeof(SVsMRUItemsStore)) as IVsMRUItemsStore;
            if (mruStore != null)
            {
                var category = VSConstants.MruList.Projects;
                try
                {
                    mruStore.AddMRUItem(ref category, targetPath);
                    category = VSConstants.MruList.Projects;
                    mruStore.SetMRUItem(ref category, targetPath);
                }
                catch (Exception ex)
                {
                    ActivityLog.LogWarning("Solution Browser", "Could not promote the solution in the legacy MRU store: " + ex);
                }
            }
        }

        private static Type? FindVisualStudioInternalType(string fullName)
        {
            var type = Type.GetType(
                fullName + ", Microsoft.VisualStudio.Shell.UI.Internal",
                throwOnError: false,
                ignoreCase: false);
            if (type != null)
            {
                return type;
            }

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = assembly.GetType(fullName, throwOnError: false, ignoreCase: false);
                if (type != null)
                {
                    return type;
                }
            }

            return null;
        }

        private void AppendRegistryMruEntries(Guid category, List<string> entries, HashSet<string> seenPaths)
        {
            var keyPath = @"MRUItems\" + category.ToString("B") + @"\Items";
            using (var itemsKey = UserRegistryRoot.OpenSubKey(keyPath))
            {
                if (itemsKey == null)
                {
                    return;
                }

                // Registry ordering is only a fallback. The shell MRU service above
                // supplies the authoritative recency order whenever it is available.
                var valueNames = itemsKey.GetValueNames()
                    .OrderBy(GetMruPosition)
                    .ThenBy(name => name, StringComparer.OrdinalIgnoreCase);

                foreach (var valueName in valueNames)
                {
                    var rawValue = Convert.ToString(itemsKey.GetValue(valueName), CultureInfo.InvariantCulture);
                    AddRecentMruPath(entries, seenPaths, rawValue);
                }
            }
        }

        private static void AddRecentMruPath(List<string> entries, HashSet<string> seenPaths, string? rawValue)
        {
            var path = ExtractMruPath(rawValue);
            if (!string.IsNullOrWhiteSpace(path) && seenPaths.Add(path))
            {
                entries.Add(path);
            }
        }

        /// <summary>
        /// Removes a solution from Visual Studio's Recent Projects and solution-file
        /// MRU categories. The shell MRU service is notified first, and the active
        /// instance's registry-backed items are cleaned up as a fallback.
        /// </summary>
        public int RemoveRecentProjectMruEntry(string solutionPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var targetPath = NormalizeMruPath(solutionPath);
            if (string.IsNullOrWhiteSpace(targetPath))
            {
                return 0;
            }

            var categories = new[]
            {
                VSConstants.MruList.Projects,
                VSConstants.MruList.SolutionFiles
            };

            var matchingItems = new List<Tuple<Guid, string>>();
            foreach (var category in categories)
            {
                var keyPath = @"MRUItems\" + category.ToString("B") + @"\Items";
                using (var itemsKey = UserRegistryRoot.OpenSubKey(keyPath, false))
                {
                    if (itemsKey == null)
                    {
                        continue;
                    }

                    foreach (var valueName in itemsKey.GetValueNames())
                    {
                        var rawValue = Convert.ToString(itemsKey.GetValue(valueName), CultureInfo.InvariantCulture);
                        var storedPath = ExtractMruPath(rawValue);
                        if (PathsEqual(storedPath, targetPath))
                        {
                            matchingItems.Add(Tuple.Create(category, rawValue ?? string.Empty));
                        }
                    }
                }
            }

            // Remove from the live ProjectMruList collection first. This is the
            // collection used by the modern Recent Projects UI and keeps Refresh from
            // bringing the entry straight back from Visual Studio's in-memory cache.
            var removedFromLiveList = TryMutateLiveProjectMruListEntry(targetPath, remove: true);
            _suppressedRecentProjectPaths.Add(targetPath);

            // Use the shell's MRU API so Visual Studio's older MRU state is also
            // updated as well as the registry-backed data read by this extension.
            var mruStore = Package.GetGlobalService(typeof(SVsMRUItemsStore)) as IVsMRUItemsStore;
            if (mruStore != null)
            {
                foreach (var item in matchingItems)
                {
                    var category = item.Item1;
                    var rawValue = item.Item2;
                    var storedPath = ExtractMruPath(rawValue);
                    try
                    {
                        mruStore.DeleteMRUItem(ref category, storedPath);
                    }
                    catch
                    {
                        // Some VS versions do not expose the same MRU backing store;
                        // the registry cleanup below remains the fallback.
                    }

                    if (!string.Equals(rawValue, storedPath, StringComparison.Ordinal))
                    {
                        try
                        {
                            category = item.Item1;
                            mruStore.DeleteMRUItem(ref category, rawValue);
                        }
                        catch
                        {
                            // Ignore an alternate stored representation not recognised by the shell.
                        }
                    }
                }
            }

            // The MRU API may not be available in every VS instance. Re-scan the
            // active hive and remove every matching occurrence in both categories.
            var removedCount = 0;
            foreach (var category in categories)
            {
                var keyPath = @"MRUItems\" + category.ToString("B") + @"\Items";
                using (var itemsKey = UserRegistryRoot.OpenSubKey(keyPath, true))
                {
                    if (itemsKey == null)
                    {
                        continue;
                    }

                    foreach (var valueName in itemsKey.GetValueNames())
                    {
                        var rawValue = Convert.ToString(itemsKey.GetValue(valueName), CultureInfo.InvariantCulture);
                        if (PathsEqual(ExtractMruPath(rawValue), targetPath))
                        {
                            itemsKey.DeleteValue(valueName, false);
                            removedCount++;
                        }
                    }
                }
            }

            return Math.Max(removedCount, Math.Max(matchingItems.Count, removedFromLiveList ? 1 : 0));
        }

        private static string ExtractMruPath(string? rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return string.Empty;
            }

            var separator = rawValue.IndexOf('|');
            var path = separator >= 0 ? rawValue.Substring(0, separator) : rawValue;
            return NormalizeMruPath(path);
        }

        private static string NormalizeMruPath(string? path)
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

                return System.IO.Path.GetFullPath(value);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool PathsEqual(string left, string right)
        {
            return !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
                string.Equals(NormalizeMruPath(left), NormalizeMruPath(right), StringComparison.OrdinalIgnoreCase);
        }

        private static long GetMruPosition(string valueName)
        {
            return long.TryParse(valueName, NumberStyles.Integer, CultureInfo.InvariantCulture, out var position)
                ? position
                : long.MaxValue;
        }

        /// <summary>Returns the active keyboard bindings for the Solution Browser command.</summary>
        public string GetOpenCommandBindingsText()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                var dte = Package.GetGlobalService(typeof(SDTE)) as DTE;
                if (dte?.Commands == null)
                {
                    return "Unavailable";
                }

                // Looking up by command-set GUID and ID avoids depending on a localised
                // command name or the display name shown in the Keyboard options page.
                var command = dte.Commands.Item(CommandSet.ToString("B"), OpenSolutionBrowserCommandId);
                var bindings = command?.Bindings as Array;
                if (bindings == null || bindings.Length == 0)
                {
                    return "Not assigned";
                }

                var displayBindings = new List<string>();
                foreach (var item in bindings)
                {
                    var binding = Convert.ToString(item, CultureInfo.InvariantCulture);
                    if (string.IsNullOrWhiteSpace(binding))
                    {
                        continue;
                    }

                    var separator = binding.IndexOf("::", StringComparison.Ordinal);
                    displayBindings.Add(separator >= 0
                        ? binding.Substring(0, separator) + ": " + binding.Substring(separator + 2)
                        : binding);
                }

                return displayBindings.Count == 0
                    ? "Not assigned"
                    : string.Join(Environment.NewLine, displayBindings);
            }
            catch (Exception)
            {
                return "Unavailable";
            }
        }


        public sealed class ShortcutConflict
        {
            public string CommandName { get; set; } = string.Empty;
            public string Binding { get; set; } = string.Empty;
            public string Reason { get; set; } = string.Empty;
        }

        private EnvDTE.Commands GetDteCommands()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var dte = Package.GetGlobalService(typeof(SDTE)) as DTE;
            return dte?.Commands ?? throw new InvalidOperationException("Visual Studio's command service is unavailable.");
        }

        private static string[] GetNormalizedShortcutStrokes(string value)
        {
            // EnvDTE represents a two-stroke Visual Studio shortcut as
            // "Ctrl+K, Ctrl+C". Normalise each stroke independently so spacing
            // around the chord separator does not affect collision detection.
            return (value ?? string.Empty).Split(',')
                .Select(stroke => string.Join("+", stroke.Split('+')
                    .Select(part => part.Trim().ToLowerInvariant())))
                .Where(stroke => !string.IsNullOrWhiteSpace(stroke))
                .ToArray();
        }

        /// <summary>
        /// Determines whether two Visual Studio bindings compete for the same
        /// key sequence. A single-stroke binding on a chord's first stroke fires
        /// immediately and prevents Visual Studio from waiting for the second
        /// stroke. Conversely, assigning a single stroke over an existing chord
        /// prefix breaks that chord. A standalone binding matching only the
        /// second stroke is not a conflict: while a chord is pending, that key
        /// is interpreted as the second stroke of the sequence.
        /// </summary>
        private static bool AreShortcutBindingsInConflict(
            string existingShortcut,
            string requestedShortcut,
            out string reason)
        {
            reason = string.Empty;
            var existing = GetNormalizedShortcutStrokes(existingShortcut);
            var requested = GetNormalizedShortcutStrokes(requestedShortcut);
            if (existing.Length == 0 || requested.Length == 0 ||
                !string.Equals(existing[0], requested[0], StringComparison.Ordinal))
            {
                return false;
            }

            if (requested.Length == 1)
            {
                if (existing.Length == 1)
                {
                    reason = "Same single-stroke shortcut";
                    return true;
                }

                reason = "Existing chord uses this shortcut as its first stroke";
                return true;
            }

            if (existing.Length == 1)
            {
                reason = "Existing single-stroke shortcut blocks the chord's first stroke";
                return true;
            }

            if (existing.Length == requested.Length &&
                string.Equals(existing[1], requested[1], StringComparison.Ordinal))
            {
                reason = "Same two-stroke chord";
                return true;
            }

            // Different chords may share the same first stroke, for example
            // Ctrl+K, Ctrl+C and Ctrl+K, Ctrl+U.
            return false;
        }

        public IReadOnlyList<string> GetKeyboardScopes()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var scopes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "Global" };
            try
            {
                foreach (EnvDTE.Command command in GetDteCommands())
                {
                    if (!(command.Bindings is Array bindings)) continue;
                    foreach (var item in bindings)
                    {
                        var text = Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty;
                        var split = text.IndexOf("::", StringComparison.Ordinal);
                        if (split > 0) scopes.Add(text.Substring(0, split));
                    }
                }
            }
            catch { }
            return scopes.ToList();
        }

        public IReadOnlyList<ShortcutConflict> FindShortcutConflicts(string scope, string shortcut)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var conflicts = new List<ShortcutConflict>();
            foreach (EnvDTE.Command command in GetDteCommands())
            {
                if (!(command.Bindings is Array bindings)) continue;
                foreach (var item in bindings)
                {
                    var binding = Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty;
                    var split = binding.IndexOf("::", StringComparison.Ordinal);
                    if (split < 0) continue;
                    var existingScope = binding.Substring(0, split);
                    var existingKeys = binding.Substring(split + 2);
                    var scopeMatches = scope.Equals("Global", StringComparison.OrdinalIgnoreCase)
                        || existingScope.Equals(scope, StringComparison.OrdinalIgnoreCase);
                    if (!scopeMatches)
                        continue;
                    if (!AreShortcutBindingsInConflict(existingKeys, shortcut, out var reason))
                        continue;

                    conflicts.Add(new ShortcutConflict
                    {
                        CommandName = command.Name ?? "Unknown command",
                        Binding = binding,
                        Reason = reason
                    });
                }
            }
            return conflicts;
        }

        private static List<string> ReadCommandBindings(EnvDTE.Command command)
        {
            var bindings = command.Bindings as Array;
            if (bindings == null)
            {
                return new List<string>();
            }

            return bindings.Cast<object>()
                .Select(item => Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty)
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .ToList();
        }

        private static bool BindingSetsEqual(IReadOnlyList<string> actual, IReadOnlyList<string> expected)
        {
            if (actual.Count != expected.Count)
            {
                return false;
            }

            // Compare as a multiset rather than by order. Visual Studio may
            // normalise/reorder a command's SAFEARRAY when it is written back.
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var binding in expected)
            {
                counts.TryGetValue(binding, out var count);
                counts[binding] = count + 1;
            }

            foreach (var binding in actual)
            {
                if (!counts.TryGetValue(binding, out var count) || count == 0)
                {
                    return false;
                }

                if (count == 1)
                {
                    counts.Remove(binding);
                }
                else
                {
                    counts[binding] = count - 1;
                }
            }

            return counts.Count == 0;
        }

        private static void WriteCommandBindingsAndVerify(EnvDTE.Command command, IReadOnlyList<string> desiredBindings)
        {
            // EnvDTE.Command.Bindings is a SAFEARRAY property. Some Visual Studio
            // commands retain stale entries after a write, particularly while
            // removing bindings. Read the property back and reapply the exact
            // desired array when Visual Studio has not accepted the first write.
            List<string> actual = new List<string>();

            for (var attempt = 0; attempt < 3; attempt++)
            {
                // Supply a fresh SAFEARRAY on every attempt in case COM has
                // modified the array passed to the previous setter call.
                command.Bindings = desiredBindings.Cast<object>().ToArray();
                actual = ReadCommandBindings(command);
                if (BindingSetsEqual(actual, desiredBindings))
                {
                    return;
                }
            }

            throw new InvalidOperationException(
                "Visual Studio did not apply the requested keyboard binding change. " +
                "The existing shortcuts have been left as reported by Visual Studio: " +
                string.Join(", ", actual));
        }

        public IReadOnlyList<string> GetOpenCommandBindings()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var command = GetDteCommands().Item(CommandSet.ToString("B"), OpenSolutionBrowserCommandId);
            return ReadCommandBindings(command);
        }

        public void AddOpenCommandBinding(string scope, string shortcut, bool removeConflicts)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var commands = GetDteCommands();
            if (removeConflicts)
            {
                foreach (EnvDTE.Command command in commands)
                {
                    if (!(command.Bindings is Array bindings)) continue;
                    var retained = new List<object>();
                    var changed = false;
                    foreach (var item in bindings)
                    {
                        var binding = Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty;
                        var split = binding.IndexOf("::", StringComparison.Ordinal);
                        if (split >= 0)
                        {
                            var existingScope = binding.Substring(0, split);
                            var existingKeys = binding.Substring(split + 2);
                            var scopeMatches = scope.Equals("Global", StringComparison.OrdinalIgnoreCase)
                                || existingScope.Equals(scope, StringComparison.OrdinalIgnoreCase);
                            if (scopeMatches && AreShortcutBindingsInConflict(existingKeys, shortcut, out _))
                            {
                                changed = true;
                                continue;
                            }
                        }
                        retained.Add(item);
                    }
                    if (changed)
                    {
                        var retainedBindings = retained
                            .Select(item => Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty)
                            .Where(item => !string.IsNullOrWhiteSpace(item))
                            .ToList();
                        WriteCommandBindingsAndVerify(command, retainedBindings);
                    }
                }
            }

            var target = commands.Item(CommandSet.ToString("B"), OpenSolutionBrowserCommandId);
            var current = target.Bindings as Array;
            var updated = current == null ? new List<object>() : current.Cast<object>().ToList();
            var newBinding = scope + "::" + shortcut;
            var currentBindings = updated
                .Select(item => Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty)
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .ToList();
            if (!currentBindings.Any(item => string.Equals(item, newBinding, StringComparison.OrdinalIgnoreCase)))
            {
                currentBindings.Add(newBinding);
            }
            WriteCommandBindingsAndVerify(target, currentBindings);
        }

        public void RemoveOpenCommandBinding(string bindingToRemove)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrWhiteSpace(bindingToRemove))
            {
                return;
            }

            var command = GetDteCommands().Item(CommandSet.ToString("B"), OpenSolutionBrowserCommandId);
            var current = ReadCommandBindings(command);
            var matchingIndex = current.FindIndex(item =>
                string.Equals(item, bindingToRemove, StringComparison.OrdinalIgnoreCase));

            if (matchingIndex < 0)
            {
                throw new InvalidOperationException(
                    "The selected shortcut is no longer assigned. Refresh the shortcut list and try again.");
            }

            // Remove exactly the selected binding, not every binding that may
            // happen to share a key sequence in another scope.
            current.RemoveAt(matchingIndex);
            WriteCommandBindingsAndVerify(command, current);

            // Verify the selected binding is genuinely gone before returning to
            // the UI. This avoids displaying a successful removal when EnvDTE
            // has only reordered or retained its previous SAFEARRAY contents.
            var remaining = ReadCommandBindings(command);
            if (!BindingSetsEqual(remaining, current))
            {
                throw new InvalidOperationException(
                    "Visual Studio's reported shortcuts changed unexpectedly during removal.");
            }
        }

        private void ShowSolutionBrowser(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            JoinableTaskFactory.RunAsync(async delegate
            {
                await ShowSolutionBrowserWindowAsync(DisposalToken);
            }).FileAndForget("vs/SolutionBrowser/ShowToolWindow");
        }

        private async Task<bool> WaitForShellInitializationAsync(CancellationToken cancellationToken)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (VsShellUtilities.ShellIsInitialized)
            {
                return true;
            }

            var shell = await GetServiceAsync(typeof(SVsShell)) as IVsShell;
            if (shell == null)
            {
                return false;
            }

            var initialized = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            // VSSPROPID_Zombie is true during shell startup and becomes false once the
            // main Visual Studio window and its services are ready.
            using (shell.WhenPropertyChanged((int)__VSSPROPID.VSSPROPID_Zombie, value =>
            {
                if (value is bool isZombie && !isZombie)
                {
                    initialized.TrySetResult(true);
                }
            }))
            {
                // Check again after subscribing to avoid missing the transition.
                if (VsShellUtilities.ShellIsInitialized)
                {
                    return true;
                }

                using (cancellationToken.Register(() => initialized.TrySetCanceled()))
                {
                    var timeout = Task.Delay(TimeSpan.FromSeconds(45), cancellationToken);
                    var completed = await Task.WhenAny(initialized.Task, timeout);
                    if (completed != initialized.Task)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return false;
                    }

                    await initialized.Task;
                    return true;
                }
            }
        }

        private async Task ShowSolutionBrowserWindowAsync(CancellationToken cancellationToken)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            var window = await ShowToolWindowAsync(
                typeof(SolutionBrowserToolWindow),
                0,
                true,
                cancellationToken);

            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            if (window?.Frame is not IVsWindowFrame frame)
            {
                throw new InvalidOperationException("The Solution Browser tool window could not be created.");
            }

            Marshal.ThrowExceptionForHR(frame.Show());
        }
    }
}
