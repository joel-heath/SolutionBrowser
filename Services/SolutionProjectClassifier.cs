using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;

namespace SolutionBrowser.Services
{
    /// <summary>
    /// Chooses the Visual Studio project glyph for a solution. A language-specific
    /// icon is used only when every referenced project belongs to the same language.
    /// Mixed, unknown, empty, or unreadable solutions use the generic solution icon.
    /// </summary>
    internal static class SolutionProjectClassifier
    {
        private static readonly Regex ProjectExtensionPattern = new Regex(
            @"\.(?<extension>[A-Za-z0-9]+proj)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static ImageMoniker GetIconMoniker(string solutionPath)
        {
            try
            {
                var contents = File.ReadAllText(solutionPath);
                var languages = new HashSet<ProjectLanguage>();
                var foundProjectReference = false;
                var foundUnknownProjectType = false;

                foreach (Match match in ProjectExtensionPattern.Matches(contents))
                {
                    foundProjectReference = true;
                    var extension = match.Groups["extension"].Value;
                    var language = GetLanguage(extension);

                    if (language == ProjectLanguage.Unknown)
                    {
                        foundUnknownProjectType = true;
                    }
                    else
                    {
                        languages.Add(language);
                    }
                }

                if (!foundProjectReference || foundUnknownProjectType || languages.Count != 1)
                {
                    return KnownMonikers.Solution;
                }

                foreach (var language in languages)
                {
                    switch (language)
                    {
                        case ProjectLanguage.CSharp:
                            return KnownMonikers.CSProjectNode;
                        case ProjectLanguage.Cpp:
                            return KnownMonikers.CPPProjectNode;
                        case ProjectLanguage.VisualBasic:
                            return KnownMonikers.VBProjectNode;
                        case ProjectLanguage.FSharp:
                            return KnownMonikers.FSProjectNode;
                        default:
                            return KnownMonikers.Solution;
                    }
                }
            }
            catch (IOException)
            {
                // If the solution is temporarily unavailable, keep it visible with a generic icon.
            }
            catch (UnauthorizedAccessException)
            {
                // A solution the user cannot read still remains launchable if VS can access it.
            }
            catch (System.Security.SecurityException)
            {
                // Do not let icon discovery interrupt scanning.
            }

            return KnownMonikers.Solution;
        }

        private static ProjectLanguage GetLanguage(string extension)
        {
            switch (extension.ToLowerInvariant())
            {
                case "csproj":
                    return ProjectLanguage.CSharp;
                case "vcxproj":
                case "vcproj":
                    return ProjectLanguage.Cpp;
                case "vbproj":
                    return ProjectLanguage.VisualBasic;
                case "fsproj":
                    return ProjectLanguage.FSharp;
                default:
                    return ProjectLanguage.Unknown;
            }
        }

        private enum ProjectLanguage
        {
            Unknown,
            CSharp,
            Cpp,
            VisualBasic,
            FSharp
        }
    }
}
