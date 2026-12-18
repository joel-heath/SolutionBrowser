using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SolutionBrowser.Services;

namespace SolutionBrowser
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(SolutionBrowserToolWindow))]
    [ProvideAutoLoad(UIContextGuids80.NoSolution, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageGuidString)]
    public sealed class SolutionBrowserPackage : AsyncPackage
    {
        public const string PackageGuidString = "5B492C42-2C3C-441F-BDCB-AD84A7806F4B";
        private static readonly Guid CommandSet = new Guid("B9C1C129-4C03-42AE-AE10-5E3B1CF68761");
        private const int OpenSolutionBrowserCommandId = 0x0100;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            var commandService = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            if (commandService != null)
            {
                var commandId = new CommandID(CommandSet, OpenSolutionBrowserCommandId);
                commandService.AddCommand(new MenuCommand(ShowSolutionBrowser, commandId));
            }

            if (SettingsStore.Load().ShowOnStartup)
            {
                ShowSolutionBrowserWindow();
            }
        }

        private void ShowSolutionBrowser(object? sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ShowSolutionBrowserWindow();
        }

        private void ShowSolutionBrowserWindow()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var window = FindToolWindow(typeof(SolutionBrowserToolWindow), 0, true);
            if (window?.Frame is not IVsWindowFrame frame)
            {
                throw new InvalidOperationException("The Solution Browser tool window could not be created.");
            }

            Marshal.ThrowExceptionForHR(frame.Show());
        }
    }
}
