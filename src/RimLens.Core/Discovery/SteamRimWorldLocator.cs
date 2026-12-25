using System.Text.RegularExpressions;
using RimLens.Core.Models;

namespace RimLens.Core.Discovery;

public static partial class SteamRimWorldLocator
{
    private static readonly string[] KnownDlcs =
    [
        "Royalty", "Ideology", "Biotech", "Anomaly", "Odyssey"
    ];

    public static RimWorldInstallation? AutoDetect()
    {
        foreach (var candidate in EnumerateCandidateRimWorldRoots())
        {
            var install = InspectInstallation(candidate);
            if (install != null && install.IsValid)
                return install;
        }
        return null;
    }

    public static RimWorldInstallation? InspectInstallation(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            return null;

        var full = Path.GetFullPath(rootPath);
        var corePath = Path.Combine(full, "Data", "Core");
        if (!Directory.Exists(corePath))
            return null;

        var install = new RimWorldInstallation
        {
            RootPath = full,
            CorePath = corePath
        };

        var versionFile = Path.Combine(full, "Version.txt");
        if (File.Exists(versionFile))
        {
            try
            {
                install.VersionText = File.ReadAllText(versionFile).Trim();
            }
            catch { }
        }

        foreach (var dlc in KnownDlcs)
        {
            var dlcPath = Path.Combine(full, "Data", dlc);
            if (Directory.Exists(dlcPath))
            {
                install.DlcPaths[dlc] = dlcPath;
            }
        }

        var modsPath = Path.Combine(full, "Mods");
        if (Directory.Exists(modsPath))
            install.ModsPath = modsPath;

        // Deduce Steam workshop 294100 folder relative to steamapps/common/RimWorld, with Steam library fallback
        try
        {
            var commonDir = Directory.GetParent(full);
            var steamappsDir = commonDir?.Parent;
            if (steamappsDir != null)
            {
                var workshop = Path.Combine(steamappsDir.FullName, "workshop", "content", "294100");
                if (Directory.Exists(workshop))
                    install.WorkshopPath = workshop;
            }

            if (string.IsNullOrWhiteSpace(install.WorkshopPath))
            {
                foreach (var candidateRoot in EnumerateCandidateRimWorldRoots())
                {
                    var candSteamapps = Directory.GetParent(candidateRoot)?.Parent;
                    if (candSteamapps == null) continue;
                    var w = Path.Combine(candSteamapps.FullName, "workshop", "content", "294100");
                    if (Directory.Exists(w))
                    {
                        install.WorkshopPath = w;
                        break;
                    }
                }
            }
        }
        catch { }

        return install;
    }

    public static Dictionary<string, string> BuildPackageIdIndex(
        string? workspaceParentPath,
        RimWorldInstallation? installation)
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void IndexParent(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var aboutPath = Path.Combine(sub, "About", "About.xml");
                if (!File.Exists(aboutPath))
                    continue;

                var pkg = TryReadPackageIdFast(aboutPath);
                if (!string.IsNullOrWhiteSpace(pkg) && !index.ContainsKey(pkg))
                {
                    index[pkg] = sub;
                }
            }
        }

        // Priority: workspace sibling mods -> RimWorld/Mods -> Steam Workshop 294100
        IndexParent(workspaceParentPath);
        IndexParent(installation?.ModsPath);
        IndexParent(installation?.WorkshopPath);

        if (installation != null)
        {
            if (installation.CorePath != null)
                index["Ludeon.RimWorld"] = installation.CorePath;
            foreach (var kv in installation.DlcPaths)
            {
                index[$"Ludeon.RimWorld.{kv.Key}"] = kv.Value;
            }
        }

        return index;
    }

    private static string? TryReadPackageIdFast(string aboutXmlPath)
    {
        try
        {
            var text = File.ReadAllText(aboutXmlPath);
            var match = PackageIdRegex().Match(text);
            if (match.Success)
                return match.Groups[1].Value.Trim();
        }
        catch { }
        return null;
    }

    private static IEnumerable<string> EnumerateCandidateRimWorldRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Parse Steam libraryfolders.vdf from common Steam install locations
        var steamRoots = new[]
        {
            @"C:\Program Files (x86)\Steam",
            @"C:\Program Files\Steam",
            @"D:\Steam",
            @"E:\Steam",
            @"F:\Steam",
            @"G:\Steam"
        };

        foreach (var steamRoot in steamRoots)
        {
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;

            string content;
            try { content = File.ReadAllText(vdf); }
            catch { continue; }

            foreach (Match m in VdfPathRegex().Matches(content))
            {
                var libPath = m.Groups[1].Value.Replace(@"\\", @"\");
                var rw = Path.Combine(libPath, "steamapps", "common", "RimWorld");
                if (seen.Add(rw))
                    yield return rw;
            }
        }

        // 2. Direct fallback drive scan
        foreach (var drive in new[] { "C", "D", "E", "F", "G", "H" })
        {
            foreach (var rel in new[]
            {
                @"Program Files (x86)\Steam\steamapps\common\RimWorld",
                @"SteamLibrary\steamapps\common\RimWorld",
                @"Steam\steamapps\common\RimWorld",
                @"Games\RimWorld"
            })
            {
                var path = Path.Combine($"{drive}:\\", rel);
                if (seen.Add(path))
                    yield return path;
            }
        }
    }

    [GeneratedRegex(@"<packageId>\s*([^<]+?)\s*</packageId>", RegexOptions.IgnoreCase)]
    private static partial Regex PackageIdRegex();

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();
}
