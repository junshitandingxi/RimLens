using RimLens.Core.Discovery;
using RimLens.Core.Models;
using RimLens.Core.Xml;

namespace RimLens.Core.Analysis;

public sealed class ModScanner
{
    private readonly IImageMetricsReader? _imageMetricsReader;

    public ModScanner(IImageMetricsReader? imageMetricsReader = null)
    {
        _imageMetricsReader = imageMetricsReader;
    }

    public Task<ModScanResult> ScanAsync(ScanOptions options, CancellationToken ct = default) =>
        Task.Run(() => Scan(options, ct), ct);

    public ModScanResult Scan(ScanOptions options, CancellationToken ct = default)
    {
        var modInfo = ModMetadataReader.ReadModInfo(options.ModRootPath);
        var version = string.IsNullOrWhiteSpace(options.SelectedVersion)
            ? ModMetadataReader.PickDefaultVersion(modInfo)
            : ModMetadataReader.NormalizeVersionKey(options.SelectedVersion);

        var installation = SteamRimWorldLocator.InspectInstallation(options.RimWorldInstallPath);
        var workspaceParent = !string.IsNullOrWhiteSpace(options.WorkspaceModsParentPath)
            ? options.WorkspaceModsParentPath
            : Directory.GetParent(modInfo.RootPath)?.FullName;

        var packageIndex = SteamRimWorldLocator.BuildPackageIdIndex(workspaceParent, installation);

        // Build external layers: Core -> DLCs -> modDependencies -> enabled IfModActive mods
        var externalLayers = new List<ResolvedModLayer>();
        var resolvedExternalPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingDeps = new List<string>();
        int depModCount = 0;

        if (installation != null && installation.IsValid)
        {
            externalLayers.Add(new ResolvedModLayer(installation.CorePath!, "Core", false));
            resolvedExternalPackages.Add("Ludeon.RimWorld");
            foreach (var (dlcName, dlcPath) in installation.DlcPaths)
            {
                externalLayers.Add(new ResolvedModLayer(dlcPath, dlcName, false));
                resolvedExternalPackages.Add($"Ludeon.RimWorld.{dlcName}");
            }
        }

        // Index dependencies & enabled conditional mods
        var neededPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dep in modInfo.Dependencies)
            neededPackages.Add(dep.PackageId);
        foreach (var condPkg in options.ActiveConditionModIds)
            neededPackages.Add(condPkg);

        foreach (var pkg in neededPackages)
        {
            if (resolvedExternalPackages.Contains(pkg))
                continue;
            if (packageIndex.TryGetValue(pkg, out var depRoot))
            {
                var depInfo = ModMetadataReader.ReadModInfo(depRoot);
                var depLayers = ModMetadataReader.ResolveActiveLayers(depInfo, version, options.ActiveConditionModIds);
                externalLayers.AddRange(depLayers);
                resolvedExternalPackages.Add(pkg);
                depModCount++;
            }
            else if (modInfo.Dependencies.Any(d => d.PackageId.Equals(pkg, StringComparison.OrdinalIgnoreCase)))
            {
                missingDeps.Add(pkg);
            }
        }

        ct.ThrowIfCancellationRequested();

        // Resolve target Mod active layers
        var modLayers = ModMetadataReader.ResolveActiveLayers(
            modInfo,
            version,
            options.ActiveConditionModIds,
            resolvedExternalPackages);

        // Load XML Defs & resolve inheritance
        var defLoad = DefLoader.Load(modLayers, externalLayers, isRimWorldLinked: installation?.IsValid == true);
        var globalDiagnostics = new List<DiagnosticItem>(defLoad.Diagnostics);

        ct.ThrowIfCancellationRequested();

        // Build Texture Index & Audit Textures
        var texIndex = TextureIndex.Build(modLayers, externalLayers, options.ExtractedVanillaTexturesPath);
        TextureAuditor.Audit(defLoad.ModDefs, texIndex, defLoad.ExternalDeclaredTexPaths, globalDiagnostics);
        var orphans = TextureAuditor.FindOrphanTextures(texIndex);
        var (discoveredBodyTypes, discoveredBackdrops) = AlienBodyDiscoverer.Discover(defLoad.ModDefs, texIndex, defLoad.KnownBodyTypes);

        ct.ThrowIfCancellationRequested();

        // Scale & Alpha BBox analysis
        ScaleAnalyzer.Analyze(defLoad.ModDefs, _imageMetricsReader, globalDiagnostics, options.ScaleSettings);

        // References audit
        ReferenceAndTranslationAuditor.AuditReferences(
            defLoad.ModDefs,
            defLoad,
            isRimWorldLinked: installation?.IsValid == true,
            hasMissingDependencies: missingDeps.Count > 0,
            globalDiagnostics);

        // Languages & Translations audit
        var languages = LanguageLoader.LoadLanguages(modLayers, globalDiagnostics);
        ReferenceAndTranslationAuditor.AuditTranslations(
            defLoad.ModDefs,
            languages,
            options.TargetLanguageKey,
            globalDiagnostics);

        // Passive Patch validation on pre-inheritance raw XML documents
        PatchValidator.ValidatePatches(
            modLayers,
            defLoad.RawDocuments,
            isRimWorldLinked: installation?.IsValid == true,
            globalDiagnostics);

        string contextSummary = installation?.IsValid == true
            ? $"已关联 RimWorld {installation.VersionText ?? ""} (+{installation.DlcPaths.Count} DLC, +{depModCount} 依赖 Mod)".Trim()
            : depModCount > 0
                ? $"独立模式 (+{depModCount} 本地依赖 Mod)"
                : "独立模式（未关联游戏目录）";

        return new ModScanResult
        {
            ModInfo = modInfo,
            EffectiveVersion = version,
            ActiveLayerPaths = modLayers.Select(l => l.DisplayLabel).ToList(),
            IsRimWorldLinked = installation?.IsValid == true,
            ContextSummary = contextSummary,
            MissingDependencies = missingDeps,
            Defs = defLoad.ModDefs.OrderBy(d => d.Category).ThenBy(d => d.DefName, StringComparer.OrdinalIgnoreCase).ToList(),
            Diagnostics = globalDiagnostics,
            OrphanTexturePaths = orphans,
            DetectedLanguages = languages.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
            DiscoveredBodyTypes = discoveredBodyTypes,
            DiscoveredBackdrops = discoveredBackdrops,
            ApparelLayers = defLoad.ApparelLayers,
            ThingCategories = defLoad.ThingCategories,
            TotalModTextureFiles = texIndex.ModTextures.Count
        };
    }
}
