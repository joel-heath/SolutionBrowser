using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SolutionBrowser.Models;

namespace SolutionBrowser.Services
{
    internal static class SolutionScanner
    {
        private static readonly HashSet<string> IgnoredDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", ".idea", "bin", "obj", "node_modules"
        };

        public static IReadOnlyList<SolutionEntry> Scan(IEnumerable<string> roots, CancellationToken cancellationToken)
        {
            var results = new List<SolutionEntry>();
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var rootValue in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(rootValue) || !Directory.Exists(rootValue))
                {
                    continue;
                }

                string root;
                try
                {
                    root = NormalizePath(rootValue);
                }
                catch
                {
                    continue;
                }

                var pending = new Stack<string>();
                pending.Push(root);

                while (pending.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var current = pending.Pop();

                    string[] files;
                    try
                    {
                        files = Directory.GetFiles(current, "*", SearchOption.TopDirectoryOnly);
                    }
                    catch (UnauthorizedAccessException) { continue; }
                    catch (IOException) { continue; }
                    catch (System.Security.SecurityException) { continue; }

                    foreach (var file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var extension = Path.GetExtension(file);
                        if (!extension.Equals(".sln", StringComparison.OrdinalIgnoreCase)
                            && !extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var normalFile = NormalizePath(file);
                        if (seenFiles.Add(normalFile))
                        {
                            try
                            {
                                results.Add(new SolutionEntry(normalFile, root));
                            }
                            catch (IOException)
                            {
                                // The file may have been removed while the index was being built.
                            }
                            catch (UnauthorizedAccessException)
                            {
                                // Ignore a file that cannot be read.
                            }
                        }
                    }

                    string[] directories;
                    try
                    {
                        directories = Directory.GetDirectories(current, "*", SearchOption.TopDirectoryOnly);
                    }
                    catch (UnauthorizedAccessException) { continue; }
                    catch (IOException) { continue; }
                    catch (System.Security.SecurityException) { continue; }

                    foreach (var directory in directories)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (IgnoredDirectoryNames.Contains(name))
                        {
                            continue;
                        }

                        try
                        {
                            // Avoid following junctions/symlinks, which can create loops or escape the selected root.
                            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                            {
                                continue;
                            }
                        }
                        catch (IOException) { continue; }
                        catch (UnauthorizedAccessException) { continue; }
                        catch (System.Security.SecurityException) { continue; }

                        pending.Push(directory);
                    }
                }
            }

            return results
                .OrderBy(item => item.RootPath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.DisplayDirectory, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string NormalizePath(string path)
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full) ?? string.Empty;
            return full.Length > root.Length
                ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : full;
        }
    }
}
