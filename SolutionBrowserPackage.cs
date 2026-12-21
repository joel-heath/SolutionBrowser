using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
        /// Reads Visual Studio's recent project/solution entries from this instance's
        /// user registry hive. The Projects MRU category is the list used by the
        /// Recent Projects experience; values may contain metadata after a '|'.
        /// </summary>
        public IReadOnlyList<string> GetRecentProjectMruEntries()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var entries = new List<string>();
            var categories = new[]
            {
                VSConstants.MruList.Projects,
                VSConstants.MruList.SolutionFiles
            };

            foreach (var category in categories)
            {
                var keyPath = @"MRUItems\" + category.ToString("B") + @"\Items";
                using (var itemsKey = UserRegistryRoot.OpenSubKey(keyPath))
                {
                    if (itemsKey == null)
                    {
                        continue;
                    }

                    var valueNames = itemsKey.GetValueNames()
                        .OrderBy(GetMruPosition)
                        .ThenBy(name => name, StringComparer.OrdinalIgnoreCase);

                    foreach (var valueName in valueNames)
                    {
                        var rawValue = Convert.ToString(itemsKey.GetValue(valueName), CultureInfo.InvariantCulture);
                        if (string.IsNullOrWhiteSpace(rawValue))
                        {
                            continue;
                        }

                        var separator = rawValue.IndexOf('|');
                        var path = separator >= 0 ? rawValue.Substring(0, separator) : rawValue;
                        path = path.Trim().Trim('"');
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            entries.Add(path);
                        }
                    }
                }
            }

            return entries;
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
