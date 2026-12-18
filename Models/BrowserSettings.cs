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

        // Startup display is opt-in. A fresh installation must never take over the IDE startup experience.
        [XmlElement("ShowOnStartup")]
        public bool ShowOnStartup { get; set; } = false;

        // Folder view is the more navigable layout for newly installed instances.
        [XmlElement("OrganiseIntoFolders")]
        public bool OrganiseIntoFolders { get; set; } = true;
    }
}
