using System.IO;
using System.Text.RegularExpressions;
using QuickStart.Models;
using QuickStart.Views;

namespace QuickStart.Services;

/// <summary>A launchable shortcut found in the Start menu.</summary>
/// <param name="Group">Start menu subfolder it lives in ("" when it's at the top level).</param>
public sealed record StartMenuApp(string Name, string ShortcutPath, string Group, MenuItemEntry Entry);

/// <summary>Lists the shortcuts in the all-users and current-user Start menu "Programs" folders.</summary>
public static partial class StartMenuScanner
{
    private static readonly string[] Extensions = [".lnk", ".url", ".appref-ms"];

    // Links that are rarely what anyone wants on a launcher.
    [GeneratedRegex(@"\b(uninstall|uninstaller|remove|readme|read me|help|documentation|manual|license|release notes|what'?s new|website|web site|support|faq)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoiseName();

    public static IReadOnlyList<StartMenuApp> Scan()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<StartMenuApp>();

        foreach (var root in roots.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                }).ToList();
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Start menu scan failed for '{root}': {ex.Message}");
                continue;
            }

            foreach (var file in files)
            {
                if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    continue;

                var name = Path.GetFileNameWithoutExtension(file);
                if (NoiseName().IsMatch(name))
                    continue;

                var entry = ShortcutEntries.FromPath(file);
                if (entry is null)
                    continue;

                // The same app is often linked from both Start menus; keep the first one.
                var key = entry.Path + "|" + entry.Arguments;
                if (!seen.Add(key))
                    continue;

                var relDir = Path.GetDirectoryName(Path.GetRelativePath(root, file)) ?? "";
                results.Add(new StartMenuApp(name, file, relDir, entry));
            }
        }

        return results
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
