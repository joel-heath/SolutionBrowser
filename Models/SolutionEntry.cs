using System;
using System.IO;
using Microsoft.VisualStudio.Imaging.Interop;
using SolutionBrowser.Services;

namespace SolutionBrowser.Models
{
    public sealed class SolutionEntry
    {
        public SolutionEntry(string fullPath, string rootPath)
        {
            FullPath = fullPath;
            RootPath = rootPath;
            FileName = Path.GetFileName(fullPath);
            DisplayDirectory = Path.GetDirectoryName(fullPath) ?? rootPath;

            var relative = MakeRelativePath(rootPath, fullPath);
            var relativeDirectory = Path.GetDirectoryName(relative);
            RelativeDirectory = string.IsNullOrWhiteSpace(relativeDirectory) ? "(root)" : relativeDirectory;
            RootName = Path.GetFileName(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(RootName))
            {
                RootName = rootPath;
            }

            GroupLabel = RootName + "  ·  " + RelativeDirectory;
            IsMissing = !File.Exists(fullPath);
            LastWriteTime = IsMissing ? DateTime.MinValue : File.GetLastWriteTime(fullPath);
            IconMoniker = SolutionProjectClassifier.GetIconMoniker(fullPath);
        }

        public string FullPath { get; }
        public string RootPath { get; }
        public string RootName { get; }
        public string FileName { get; }
        public string DisplayDirectory { get; }
        public string RelativeDirectory { get; }
        public string GroupLabel { get; }
        public DateTime LastWriteTime { get; }
        public ImageMoniker IconMoniker { get; }
        public bool IsMissing { get; }

        public string SearchText => FullPath + " " + FileName + " " + RelativeDirectory + " " + RootName;

        private static string MakeRelativePath(string root, string path)
        {
            var prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return path.Substring(prefix.Length);
            }

            return path;
        }
    }
}
