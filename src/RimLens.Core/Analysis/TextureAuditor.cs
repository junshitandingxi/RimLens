using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.Core.Analysis;

public sealed class TextureIndex
{
    // Normalized relative path without extension (e.g. "Things/Item/PS/PS_Peat") -> Full file path
    public Dictionary<string, string> ModTextures { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ExternalTextures { get; } = new(StringComparer.OrdinalIgnoreCase);

    // Folder path (e.g. "Things/Item/Resource/Gold") -> list of full png paths inside that folder
    public Dictionary<string, List<string>> ModFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> ExternalFolders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> ReferencedModFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static TextureIndex Build(
        IReadOnlyList<ResolvedModLayer> modLayers,
        IReadOnlyList<ResolvedModLayer> externalLayers,
        string? extractedVanillaTexturesPath)
    {
        var idx = new TextureIndex();

        void ScanTexturesRoot(string texturesDir, bool isMod)
        {
            if (!Directory.Exists(texturesDir))
                return;

            var fileMap = isMod ? idx.ModTextures : idx.ExternalTextures;
            var folderMap = isMod ? idx.ModFolders : idx.ExternalFolders;

            foreach (var png in Directory.EnumerateFiles(texturesDir, "*.png", SearchOption.AllDirectories))
            {
                var relWithExt = Path.GetRelativePath(texturesDir, png).Replace('\\', '/');
                var relNoExt = relWithExt[..^4]; // strip ".png"
                fileMap[relNoExt] = png; // later layer overrides earlier

                var slash = relNoExt.LastIndexOf('/');
                var folder = slash > 0 ? relNoExt[..slash] : string.Empty;
                if (!folderMap.TryGetValue(folder, out var list))
                {
                    list = new List<string>();
                    folderMap[folder] = list;
                }
                if (!list.Contains(png, StringComparer.OrdinalIgnoreCase))
                    list.Add(png);
            }
        }

        if (!string.IsNullOrWhiteSpace(extractedVanillaTexturesPath) && Directory.Exists(extractedVanillaTexturesPath))
        {
            var texSub = Path.Combine(extractedVanillaTexturesPath, "Textures");
            ScanTexturesRoot(Directory.Exists(texSub) ? texSub : extractedVanillaTexturesPath, isMod: false);
        }

        foreach (var layer in externalLayers)
            ScanTexturesRoot(Path.Combine(layer.FullPath, "Textures"), isMod: false);

        foreach (var layer in modLayers)
            ScanTexturesRoot(Path.Combine(layer.FullPath, "Textures"), isMod: true);

        return idx;
    }

    public bool TryResolveFile(string relNoExt, out string? fullPath, out bool isExternal)
    {
        var norm = NormalizeTexPath(relNoExt);
        if (ModTextures.TryGetValue(norm, out var modFile))
        {
            ReferencedModFiles.Add(modFile);
            fullPath = modFile;
            isExternal = false;
            return true;
        }
        if (ExternalTextures.TryGetValue(norm, out var extFile))
        {
            fullPath = extFile;
            isExternal = true;
            return true;
        }
        fullPath = null;
        isExternal = false;
        return false;
    }

    public List<(string FullPath, bool IsExternal)> ResolveFolder(string relFolder)
    {
        var norm = NormalizeTexPath(relFolder);
        var list = new List<(string, bool)>();
        if (ModFolders.TryGetValue(norm, out var modFiles))
        {
            foreach (var f in modFiles)
            {
                ReferencedModFiles.Add(f);
                list.Add((f, false));
            }
        }
        if (list.Count == 0 && ExternalFolders.TryGetValue(norm, out var extFiles))
        {
            foreach (var f in extFiles)
                list.Add((f, true));
        }
        return list;
    }

    public static string NormalizeTexPath(string path) =>
        path.Trim().Replace('\\', '/').TrimStart('/').TrimEnd('/');
}

public static class TextureAuditor
{
    public static readonly string[] Directions = ["south", "north", "east"];
    public static readonly string[] BodyTypes = ["Male", "Female", "Thin", "Hulk", "Fat"];

    public static void Audit(
        IReadOnlyList<DefRecord> modDefs,
        TextureIndex texIndex,
        HashSet<string> externalDeclaredTexPaths,
        List<DiagnosticItem> globalDiagnostics)
    {
        foreach (var def in modDefs)
        {
            // 1. graphicData.texPath
            if (def.Graphic != null && !string.IsNullOrWhiteSpace(def.Graphic.TexPath))
            {
                AuditGraphicTexPath(def, def.Graphic, texIndex, externalDeclaredTexPaths, globalDiagnostics);
            }

            // 2. apparel.wornGraphicPath
            if (def.Apparel != null && !string.IsNullOrWhiteSpace(def.Apparel.WornGraphicPath))
            {
                AuditApparelWornPath(def, def.Apparel, texIndex, externalDeclaredTexPaths, globalDiagnostics);
            }

            // 3. uiIconPath
            if (!string.IsNullOrWhiteSpace(def.UiIconPath))
            {
                var norm = TextureIndex.NormalizeTexPath(def.UiIconPath);
                if (texIndex.TryResolveFile(norm, out var full, out var isExt))
                {
                    def.ResolvedTextures.Add(new ResolvedTextureFile
                    {
                        LogicalKey = "uiIcon",
                        RelativeTexPath = norm,
                        FullFilePath = full,
                        IsVanillaOrExternal = isExt
                    });
                }
                else if (!externalDeclaredTexPaths.Contains(norm))
                {
                    AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_UI_ICON",
                        $"找不到 uiIconPath 贴图: '{norm}.png'");
                }
            }

            // 4. PawnKindDef <lifeStages> (Animals & Mechanoids)
            if (def.PawnKind != null && def.PawnKind.LifeStages.Count > 0)
            {
                AuditPawnKindLifeStages(def, def.PawnKind, texIndex, externalDeclaredTexPaths, globalDiagnostics);
            }
        }
    }

    private static void AuditPawnKindLifeStages(
        DefRecord def,
        PawnKindInfo pk,
        TextureIndex texIndex,
        HashSet<string> externalDeclaredTexPaths,
        List<DiagnosticItem> globalDiagnostics)
    {
        void ResolveMulti(string keyPrefix, string? texPath, bool reportMissing)
        {
            if (string.IsNullOrWhiteSpace(texPath)) return;
            var norm = TextureIndex.NormalizeTexPath(texPath);
            bool isKnownExt = externalDeclaredTexPaths.Contains(norm);
            var missing = new List<string>();
            foreach (var dir in Directions)
            {
                var sub = $"{norm}_{dir}";
                if (texIndex.TryResolveFile(sub, out var full, out var isExt))
                {
                    def.ResolvedTextures.Add(new ResolvedTextureFile
                    {
                        LogicalKey = $"{keyPrefix}_{dir}",
                        RelativeTexPath = sub,
                        FullFilePath = full,
                        IsVanillaOrExternal = isExt
                    });
                }
                else
                {
                    missing.Add($"_{dir}");
                }
            }
            if (texIndex.TryResolveFile($"{norm}_west", out var wf, out var we))
            {
                def.ResolvedTextures.Add(new ResolvedTextureFile
                {
                    LogicalKey = $"{keyPrefix}_west",
                    RelativeTexPath = $"{norm}_west",
                    FullFilePath = wf,
                    IsVanillaOrExternal = we
                });
            }
            if (reportMissing && missing.Count > 0 && !isKnownExt)
            {
                AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_PAWNKIND_TEX",
                    $"PawnKind 贴图 '{norm}' 缺失方向: {string.Join(", ", missing)}");
            }
        }

        foreach (var stage in pk.LifeStages)
        {
            ResolveMulti($"stage{stage.StageIndex}_body", stage.BodyTexPath, reportMissing: true);
            ResolveMulti($"stage{stage.StageIndex}_female", stage.FemaleTexPath, reportMissing: false);
            ResolveMulti($"stage{stage.StageIndex}_dessicated", stage.DessicatedTexPath, reportMissing: false);
        }
    }

    public static List<string> FindOrphanTextures(TextureIndex texIndex)
    {
        var orphans = new List<string>();
        foreach (var kv in texIndex.ModTextures)
        {
            if (kv.Key.StartsWith("UI/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (kv.Key.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
                continue; // Mask texture companion

            if (!texIndex.ReferencedModFiles.Contains(kv.Value))
            {
                orphans.Add(kv.Key + ".png");
            }
        }
        return orphans.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AuditGraphicTexPath(
        DefRecord def,
        GraphicInfo g,
        TextureIndex texIndex,
        HashSet<string> externalDeclaredTexPaths,
        List<DiagnosticItem> globalDiagnostics)
    {
        var norm = TextureIndex.NormalizeTexPath(g.TexPath!);
        bool isKnownVanilla = g.TexPathInheritedFromExternal || externalDeclaredTexPaths.Contains(norm);
        var cls = g.GraphicClass;

        if (cls.Contains("StackCount", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("Random", StringComparison.OrdinalIgnoreCase))
        {
            var files = texIndex.ResolveFolder(norm);
            if (files.Count == 0)
            {
                if (!isKnownVanilla)
                {
                    AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_TEX_FOLDER",
                        $"找不到 {cls} 贴图目录或目录为空: '{norm}'");
                }
                return;
            }

            foreach (var (full, isExt) in files)
            {
                def.ResolvedTextures.Add(new ResolvedTextureFile
                {
                    LogicalKey = $"stack:{Path.GetFileNameWithoutExtension(full)}",
                    RelativeTexPath = norm,
                    FullFilePath = full,
                    IsVanillaOrExternal = isExt
                });
            }

            if (cls.Contains("StackCount", StringComparison.OrdinalIgnoreCase) && files.Count < 3)
            {
                AddDiag(def, globalDiagnostics, DiagnosticSeverity.Warning, "Texture", "STACKCOUNT_FEW_TEXTURES",
                    $"Graphic_StackCount 目录 '{norm}' 只有 {files.Count} 张贴图（通常建议 3 张对应少/中/满堆叠）");
            }
            return;
        }

        if (cls.Contains("Multi", StringComparison.OrdinalIgnoreCase))
        {
            var missingDirs = new List<string>();
            foreach (var dir in Directions)
            {
                var subPath = $"{norm}_{dir}";
                if (texIndex.TryResolveFile(subPath, out var full, out var isExt))
                {
                    def.ResolvedTextures.Add(new ResolvedTextureFile
                    {
                        LogicalKey = $"graphic_{dir}",
                        RelativeTexPath = subPath,
                        FullFilePath = full,
                        IsVanillaOrExternal = isExt
                    });
                }
                else
                {
                    missingDirs.Add($"_{dir}");
                }
            }

            if (texIndex.TryResolveFile($"{norm}_west", out var westFull, out var westExt))
            {
                def.ResolvedTextures.Add(new ResolvedTextureFile
                {
                    LogicalKey = "graphic_west",
                    RelativeTexPath = $"{norm}_west",
                    FullFilePath = westFull,
                    IsVanillaOrExternal = westExt
                });
            }

            if (missingDirs.Count > 0 && !isKnownVanilla)
            {
                AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_MULTI_TEX",
                    $"Graphic_Multi 贴图 '{norm}' 缺失方向: {string.Join(", ", missingDirs)}");
            }
            return;
        }

        // Default: Graphic_Single (or Single-fallback)
        if (texIndex.TryResolveFile(norm, out var singleFull, out var singleExt))
        {
            def.ResolvedTextures.Add(new ResolvedTextureFile
            {
                LogicalKey = "graphic_single",
                RelativeTexPath = norm,
                FullFilePath = singleFull,
                IsVanillaOrExternal = singleExt
            });
        }
        else if (texIndex.TryResolveFile($"{norm}_south", out var fallbackSouth, out var fallbackExt))
        {
            def.ResolvedTextures.Add(new ResolvedTextureFile
            {
                LogicalKey = "graphic_south",
                RelativeTexPath = $"{norm}_south",
                FullFilePath = fallbackSouth,
                IsVanillaOrExternal = fallbackExt
            });
        }
        else if (!isKnownVanilla)
        {
            AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_TEX",
                $"找不到贴图文件: '{norm}.png'");
        }
    }

    private static void AuditApparelWornPath(
        DefRecord def,
        ApparelInfo app,
        TextureIndex texIndex,
        HashSet<string> externalDeclaredTexPaths,
        List<DiagnosticItem> globalDiagnostics)
    {
        var norm = TextureIndex.NormalizeTexPath(app.WornGraphicPath!);
        bool isKnownVanilla = app.WornGraphicPathInheritedFromExternal || externalDeclaredTexPaths.Contains(norm);

        if (app.IsHeadgear)
        {
            var missing = new List<string>();
            foreach (var dir in Directions)
            {
                var p = $"{norm}_{dir}";
                if (texIndex.TryResolveFile(p, out var full, out var isExt))
                {
                    def.ResolvedTextures.Add(new ResolvedTextureFile
                    {
                        LogicalKey = $"worn_{dir}",
                        RelativeTexPath = p,
                        FullFilePath = full,
                        IsVanillaOrExternal = isExt
                    });
                }
                else
                {
                    missing.Add($"_{dir}");
                }
            }

            if (texIndex.TryResolveFile($"{norm}_west", out var wFull, out var wExt))
            {
                def.ResolvedTextures.Add(new ResolvedTextureFile
                {
                    LogicalKey = "worn_west",
                    RelativeTexPath = $"{norm}_west",
                    FullFilePath = wFull,
                    IsVanillaOrExternal = wExt
                });
            }

            if (missing.Count > 0 && !isKnownVanilla)
            {
                AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_HEADGEAR_WORN",
                    $"头饰穿戴贴图 '{norm}' 缺失方向: {string.Join(", ", missing)}");
            }
            return;
        }

        // Body apparel: check 5 body types x 3 directions (also accept non-body-typed fallback if present)
        bool hasAnyBodyTyped = false;
        var missingCombos = new List<string>();

        foreach (var body in BodyTypes)
        {
            foreach (var dir in Directions)
            {
                var p = $"{norm}_{body}_{dir}";
                if (texIndex.TryResolveFile(p, out var full, out var isExt))
                {
                    hasAnyBodyTyped = true;
                    def.ResolvedTextures.Add(new ResolvedTextureFile
                    {
                        LogicalKey = $"worn_{body}_{dir}",
                        RelativeTexPath = p,
                        FullFilePath = full,
                        IsVanillaOrExternal = isExt
                    });
                }
                else
                {
                    missingCombos.Add($"{body}_{dir}");
                }
            }
        }

        if (!hasAnyBodyTyped)
        {
            // Some utility packs/belts use non-body-typed wornGraphicPath (_south/_north/_east)
            int dirFound = 0;
            foreach (var dir in Directions)
            {
                var p = $"{norm}_{dir}";
                if (texIndex.TryResolveFile(p, out var full, out var isExt))
                {
                    dirFound++;
                    def.ResolvedTextures.Add(new ResolvedTextureFile
                    {
                        LogicalKey = $"worn_{dir}",
                        RelativeTexPath = p,
                        FullFilePath = full,
                        IsVanillaOrExternal = isExt
                    });
                }
            }

            if (dirFound == 3)
                return;
        }

        // Also index any custom alien body-type variants (e.g. {norm}_Ratkin_south.png)
        var customPrefix = norm + "_";
        bool hasCustomBodyTyped = false;
        foreach (var (relNoExt, fullPath) in texIndex.ModTextures)
        {
            if (!relNoExt.StartsWith(customPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var rest = relNoExt[customPrefix.Length..];
            foreach (var dir in Directions)
            {
                var suffix = "_" + dir;
                if (rest.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    var customBody = rest[..^suffix.Length];
                    if (!string.IsNullOrWhiteSpace(customBody) &&
                        !customBody.Contains('/') &&
                        !BodyTypes.Contains(customBody, StringComparer.OrdinalIgnoreCase))
                    {
                        hasCustomBodyTyped = true;
                        texIndex.ReferencedModFiles.Add(fullPath);
                        def.ResolvedTextures.Add(new ResolvedTextureFile
                        {
                            LogicalKey = $"worn_{customBody}_{dir}",
                            RelativeTexPath = relNoExt,
                            FullFilePath = fullPath,
                            IsVanillaOrExternal = false
                        });
                    }
                }
            }
        }

        if (hasCustomBodyTyped && !hasAnyBodyTyped)
            return;

        if (missingCombos.Count > 0 && !isKnownVanilla)
        {
            var preview = missingCombos.Count <= 6
                ? string.Join(", ", missingCombos)
                : $"{string.Join(", ", missingCombos.Take(6))} 等共 {missingCombos.Count} 张";
            AddDiag(def, globalDiagnostics, DiagnosticSeverity.Error, "Texture", "MISSING_APPAREL_WORN",
                $"服装穿戴贴图 '{norm}' 缺失体型/方向组合: {preview}");
        }
    }

    private static void AddDiag(
        DefRecord def,
        List<DiagnosticItem> global,
        DiagnosticSeverity sev,
        string cat,
        string code,
        string msg)
    {
        var d = new DiagnosticItem(sev, cat, code, msg, def.DefName, def.SourceFile, def.SourceLine);
        def.Diagnostics.Add(d);
        global.Add(d);
    }
}
