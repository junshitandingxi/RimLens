namespace RimLens.Core.Models;

public sealed record ModDependency(string PackageId, string DisplayName);

public sealed record LoadFolderEntry(
    string VersionKey,
    string RelativePath,
    IReadOnlyList<string> IfModActive,
    IReadOnlyList<string> IfModNotActive)
{
    public bool IsConditional => IfModActive.Count > 0 || IfModNotActive.Count > 0;
}

public sealed class ModInfo
{
    public string RootPath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PackageId { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceKind { get; set; } = "开发"; // 开发 / 本地 / 工坊
    public string? WorkshopId { get; set; }
    public List<string> SupportedVersions { get; set; } = new();
    public List<ModDependency> Dependencies { get; set; } = new();
    public Dictionary<string, List<LoadFolderEntry>> LoadFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool HasLoadFoldersXml { get; set; }

    public string DisplayWithSource => string.IsNullOrEmpty(WorkshopId)
        ? $"[{SourceKind}] {Name}"
        : $"[{SourceKind} {WorkshopId}] {Name}";

    public override string ToString() => DisplayWithSource;
}

public sealed class RimWorldInstallation
{
    public string RootPath { get; set; } = string.Empty;
    public string? VersionText { get; set; }
    public string? CorePath { get; set; }
    public Dictionary<string, string> DlcPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? ModsPath { get; set; }
    public string? WorkshopPath { get; set; }
    public bool IsValid => !string.IsNullOrWhiteSpace(CorePath) && Directory.Exists(CorePath);
}

public sealed class ScaleAuditSettings
{
    public byte AlphaThreshold { get; set; } = 10;
    public double MinEffectiveWorldTile { get; set; } = 0.35;
    public double MaxEffectiveWorldTile { get; set; } = 1.15;
    public double MaxAspectDistortionRatio { get; set; } = 0.12;
    public double MaxCenterOffsetRatio { get; set; } = 0.15;
    public double MaxWornHeightVariance { get; set; } = 0.20;
}

public sealed class ScanOptions
{
    public string ModRootPath { get; set; } = string.Empty;
    public string? SelectedVersion { get; set; }
    public HashSet<string> ActiveConditionModIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? RimWorldInstallPath { get; set; }
    public string? ExtractedVanillaTexturesPath { get; set; }
    public string? WorkspaceModsParentPath { get; set; }
    public string TargetLanguageKey { get; set; } = "ChineseSimplified";
    public ScaleAuditSettings ScaleSettings { get; set; } = new();
}
