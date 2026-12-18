using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SolutionBrowser.UI;

namespace SolutionBrowser
{
    [System.Runtime.InteropServices.Guid("6D8F4D21-7B7F-4166-9C8A-9B27CF64CE13")]
    public sealed class SolutionBrowserToolWindow : ToolWindowPane
    {
        public SolutionBrowserToolWindow() : base(null)
        {
            Caption = "Solution Browser";
            var browser = new SolutionBrowserControl();
            browser.CloseRequested += Browser_CloseRequested;
            Content = browser;
        }

        // Visual Studio passes the state returned by InitializeToolWindowAsync to this
        // overload when it uses the asynchronous tool-window factory.
        public SolutionBrowserToolWindow(string toolWindowState) : this()
        {
        }

        private void Browser_CloseRequested(object? sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (Frame is IVsWindowFrame frame)
            {
                // Hide rather than destroy the pane: its state and docking position are retained.
                Marshal.ThrowExceptionForHR(frame.Hide());
            }
        }
    }
}
