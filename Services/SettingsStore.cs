using System;
using System.IO;
using System.Xml.Serialization;
using SolutionBrowser.Models;

namespace SolutionBrowser.Services
{
    internal static class SettingsStore
    {
        private static readonly string SettingsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SolutionBrowser");

        private static readonly string SettingsPath = Path.Combine(SettingsDirectory, "settings.xml");

        public static BrowserSettings Load()
        {
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    return new BrowserSettings();
                }

                var serializer = new XmlSerializer(typeof(BrowserSettings));
                using (var stream = File.OpenRead(SettingsPath))
                {
                    return serializer.Deserialize(stream) as BrowserSettings ?? new BrowserSettings();
                }
            }
            catch
            {
                return new BrowserSettings();
            }
        }

        public static void Save(BrowserSettings settings)
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);
                var tempPath = SettingsPath + ".tmp";
                var serializer = new XmlSerializer(typeof(BrowserSettings));
                using (var stream = File.Create(tempPath))
                {
                    serializer.Serialize(stream, settings);
                }

                if (File.Exists(SettingsPath))
                {
                    File.Delete(SettingsPath);
                }

                File.Move(tempPath, SettingsPath);
            }
            catch
            {
                // A settings write failure should not prevent the tool window from working.
            }
        }
    }
}
