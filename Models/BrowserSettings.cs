using System.Collections.Generic;
using System.Xml.Serialization;

namespace SolutionBrowser.Models
{
    [XmlRoot("SolutionBrowserSettings")]
    public sealed class BrowserSettings
    {
        [XmlArray("Roots")]
        [XmlArrayItem("Root")]
        public List<string> Roots { get; set; } = new List<string>();

        // Default true so existing settings files gain the new startup behaviour
        // without requiring users to delete or migrate their configuration.
        [XmlElement("ShowOnStartup")]
        public bool ShowOnStartup { get; set; } = true;
    }
}
