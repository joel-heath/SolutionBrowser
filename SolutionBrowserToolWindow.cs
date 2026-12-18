using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using SolutionBrowser.UI;

namespace SolutionBrowser
{
    [Guid("6D8F4D21-7B7F-4166-9C8A-9B27CF64CE13")]
    public sealed class SolutionBrowserToolWindow : ToolWindowPane
    {
        public SolutionBrowserToolWindow() : base(null)
        {
            Caption = "Solution Browser";
            Content = new SolutionBrowserControl();
        }
    }
}
