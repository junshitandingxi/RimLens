using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RimLens.Core.Models;

namespace RimLens.Core.Discovery;

public sealed record ResolvedModLayer(string FullPath, string DisplayLabel, bool IsFromUnresolvedCondition);

public static partial class ModMetadataReader
{
    public static bool IsModDirectory(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        File.Exists(Path.Combine(path, "About", "About.xml"));

    public static List<ModInfo> DiscoverModsInParentDirectory(string parentDirectory, string sourceKind = "开发")
    {
        var list = new List<ModInfo>();
        if (string.IsNullOrWhiteSpace(parentDirectory) || !Directory.Exists(parentDirectory))
            return list;

        if (IsModDirectory(parentDirectory))
        {
            var single = ReadModInfoFast(parentDirectory, sourceKind);
            if (single != null) list.Add(single);
            return list;
        }

        var dirs = Directory.EnumerateDirectories(parentDirectory).ToList();
        var bag = new ConcurrentBag<ModInfo>();
        Parallel.ForEach(dirs, dir =>
        {
            var info = ReadModInfoFast(dir, sourceKind);
            if (info != null)
                bag.Add(info);
        });

        return bag.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Ultra-fast lightweight reader for cataloguing 1,000+ Steam Workshop mods without full XML DOM parsing.
    /// </summary>
    public static ModInfo? ReadModInfoFast(string modRootPath, string sourceKind = "开发")
    {
        var aboutPath = Path.Combine(modRootPath, "About", "About.xml");
        if (!File.Exists(aboutPath))
            return null;

        var full = Path.GetFullPath(modRootPath);
        var folderName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var info = new ModInfo
        {
            RootPath = full,
            Name = folderName,
            SourceKind = sourceKind,
            WorkshopId = sourceKind == "工坊" && folderName.All(char.IsDigit) ? folderName : null
        };

        try
        {
            var text = File.ReadAllText(aboutPath);
            var nameMatch = FastNameRegex().Match(text);
            if (nameMatch.Success && !string.IsNullOrWhiteSpace(nameMatch.Groups[1].Value))
                info.Name = System.Net.WebUtility.HtmlDecode(nameMatch.Groups[1].Value.Trim());

            var pkgMatch = FastPkgRegex().Match(text);
            if (pkgMatch.Success)
                info.PackageId = pkgMatch.Groups[1].Value.Trim();

            var authorMatch = FastAuthorRegex().Match(text);
            if (authorMatch.Success)
                info.Author = System.Net.WebUtility.HtmlDecode(authorMatch.Groups[1].Value.Trim());
        }
        catch { }

        return info;
    }

    [GeneratedRegex(@"<name>\s*([^<]+?)\s*</name>", RegexOptions.IgnoreCase)]
    private static partial Regex FastNameRegex();

    [GeneratedRegex(@"<packageId>\s*([^<]+?)\s*</packageId>", RegexOptions.IgnoreCase)]
    private static partial Regex FastPkgRegex();

    [GeneratedRegex(@"<author>\s*([^<]+?)\s*</author>", RegexOptions.IgnoreCase)]
    private static partial Regex FastAuthorRegex();

    public static ModInfo ReadModInfo(string modRootPath)
    {
        var info = new ModInfo
        {
            RootPath = Path.GetFullPath(modRootPath),
            Name = Path.GetFileName(modRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        };

        var aboutPath = Path.Combine(info.RootPath, "About", "About.xml");
        if (File.Exists(aboutPath))
        {
            try
            {
                var doc = XDocument.Load(aboutPath);
                var root = doc.Root;
                if (root != null)
                {
                    var name = root.Element("name")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(name))
                        info.Name = name;

                    info.PackageId = root.Element("packageId")?.Value?.Trim() ?? string.Empty;
                    info.Author = root.Element("author")?.Value?.Trim() ?? string.Empty;
                    info.Description = root.Element("description")?.Value?.Trim() ?? string.Empty;

                    var versions = root.Element("supportedVersions");
                    if (versions != null)
                    {
                        foreach (var li in versions.Elements("li"))
                        {
                            var v = li.Value.Trim();
                            if (!string.IsNullOrWhiteSpace(v))
                                info.SupportedVersions.Add(v);
                        }
                    }

                    var deps = root.Element("modDependencies");
                    if (deps != null)
                    {
                        foreach (var li in deps.Elements("li"))
                        {
                            var pkg = li.Element("packageId")?.Value?.Trim();
                            if (!string.IsNullOrWhiteSpace(pkg))
                            {
                                var display = li.Element("displayName")?.Value?.Trim() ?? pkg;
                                info.Dependencies.Add(new ModDependency(pkg, display));
                            }
                        }
                    }
                }
            }
            catch
            {
                // Malformed About.xml will be surfaced during full scan diagnostics.
            }
        }

        var loadFoldersPath = Path.Combine(info.RootPath, "LoadFolders.xml");
        if (File.Exists(loadFoldersPath))
        {
            info.HasLoadFoldersXml = true;
            try
            {
                var doc = XDocument.Load(loadFoldersPath);
                var root = doc.Root;
                if (root != null)
                {
                    foreach (var versionElem in root.Elements())
                    {
                        var versionKey = NormalizeVersionKey(versionElem.Name.LocalName);
                        var entries = new List<LoadFolderEntry>();
                        foreach (var li in versionElem.Elements("li"))
                        {
                            var rel = li.Value.Trim();
                            var ifActive = SplitPackageIds(li.Attribute("IfModActive")?.Value);
                            var ifNotActive = SplitPackageIds(li.Attribute("IfModNotActive")?.Value);
                            entries.Add(new LoadFolderEntry(versionKey, rel, ifActive, ifNotActive));
                        }
                        info.LoadFolders[versionKey] = entries;
                    }
                }
            }
            catch
            {
                // Malformed LoadFolders.xml will be surfaced during scan.
            }
        }

        return info;
    }

    public static string PickDefaultVersion(ModInfo info)
    {
        var candidates = new List<string>();
        candidates.AddRange(info.LoadFolders.Keys);
        candidates.AddRange(info.SupportedVersions.Select(NormalizeVersionKey));

        var best = candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ParseSortableVersion)
            .FirstOrDefault();

        return best ?? "1.7";
    }

    public static List<string> GetAvailableConditionalModIds(ModInfo info, string version)
    {
        var key = NormalizeVersionKey(version);
        if (!info.LoadFolders.TryGetValue(key, out var entries))
            return new List<string>();

        return entries
            .SelectMany(e => e.IfModActive)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<ResolvedModLayer> ResolveActiveLayers(
        ModInfo info,
        string version,
        ISet<string> activeConditionModIds,
        ISet<string>? knownResolvedExternalPackageIds = null)
    {
        var layers = new List<ResolvedModLayer>();
        var key = NormalizeVersionKey(version);

        if (info.HasLoadFoldersXml && info.LoadFolders.TryGetValue(key, out var entries))
        {
            foreach (var entry in entries)
            {
                if (entry.IfModActive.Count > 0 &&
                    !entry.IfModActive.Any(id => activeConditionModIds.Contains(id)))
                {
                    continue;
                }

                if (entry.IfModNotActive.Count > 0 &&
                    entry.IfModNotActive.Any(id => activeConditionModIds.Contains(id)))
                {
                    continue;
                }

                var rel = entry.RelativePath.Trim();
                var full = (rel == "/" || rel == "\\" || string.IsNullOrEmpty(rel))
                    ? info.RootPath
                    : Path.GetFullPath(Path.Combine(info.RootPath, rel.TrimStart('/', '\\')));

                if (!Directory.Exists(full))
                    continue;

                bool unresolvedCond = entry.IfModActive.Count > 0 &&
                    knownResolvedExternalPackageIds != null &&
                    !entry.IfModActive.Any(id => knownResolvedExternalPackageIds.Contains(id));

                var label = string.IsNullOrEmpty(rel) || rel == "/" ? "(root)" : rel;
                if (!layers.Any(l => l.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase)))
                {
                    layers.Add(new ResolvedModLayer(full, label, unresolvedCond));
                }
            }
            return layers;
        }

        // Default RimWorld folder layering when LoadFolders.xml is absent
        layers.Add(new ResolvedModLayer(info.RootPath, "(root)", false));

        var commonDir = Path.Combine(info.RootPath, "Common");
        if (Directory.Exists(commonDir))
            layers.Add(new ResolvedModLayer(commonDir, "Common", false));

        var verDir = Path.Combine(info.RootPath, key);
        if (Directory.Exists(verDir))
            layers.Add(new ResolvedModLayer(verDir, key, false));

        return layers;
    }

    public static string NormalizeVersionKey(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase) && s.Length > 1 && char.IsDigit(s[1]))
            s = s[1..];
        return s;
    }

    private static List<string> SplitPackageIds(string? attr)
    {
        if (string.IsNullOrWhiteSpace(attr))
            return new List<string>();

        return attr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
    }

    private static Version ParseSortableVersion(string v)
    {
        if (Version.TryParse(v, out var parsed))
            return parsed;
        return new Version(0, 0);
    }
}
