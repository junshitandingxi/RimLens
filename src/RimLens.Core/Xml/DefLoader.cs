using System.Xml;
using System.Xml.Linq;
using RimLens.Core.Discovery;
using RimLens.Core.Models;

namespace RimLens.Core.Xml;

public sealed class RawXmlDocumentEntry
{
    public string FilePath { get; set; } = string.Empty;
    public string LayerLabel { get; set; } = string.Empty;
    public bool IsExternal { get; set; }
    public bool IsFromUnresolvedCondition { get; set; }
    public XDocument Document { get; set; } = new();
}

public sealed class DefLoadOutput
{
    public List<RawXmlDocumentEntry> RawDocuments { get; } = new();
    public List<DefRecord> ModDefs { get; } = new();
    public List<DefRecord> ExternalDefs { get; } = new();
    public HashSet<string> ExternalDeclaredTexPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HashSet<string>> KnownDefNamesByType { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> AllKnownDefNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ApparelLayerInfo> ApparelLayers { get; } = CreateDefaultApparelLayers();
    public Dictionary<string, ThingCategoryInfo> ThingCategories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> KnownBodyTypes { get; } = new();
    public List<DiagnosticItem> Diagnostics { get; } = new();

    private static Dictionary<string, ApparelLayerInfo> CreateDefaultApparelLayers() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["OnSkin"] = new("OnSkin", "skin (内衬)", 0),
            ["Middle"] = new("Middle", "middle (中层)", 100),
            ["Shell"] = new("Shell", "outer (外套/盔甲)", 200),
            ["Belt"] = new("Belt", "utility (腰带/挂件)", 300),
            ["Overhead"] = new("Overhead", "headgear (头饰)", 400),
            ["EyeCover"] = new("EyeCover", "eyes (眼罩/面罩)", 500)
        };
}

public static class DefLoader
{
    public static DefLoadOutput Load(
        IReadOnlyList<ResolvedModLayer> modLayers,
        IReadOnlyList<ResolvedModLayer> externalLayers,
        bool isRimWorldLinked)
    {
        var output = new DefLoadOutput();
        var rawEntries = new List<(DefRecord Record, XElement RawElement)>();
        var templatesByName = new Dictionary<string, (DefRecord Record, XElement RawElement)>(StringComparer.OrdinalIgnoreCase);
        var raceHintsByDefName = new Dictionary<string, (PawnKindCategory Kind, double BodySize)>(StringComparer.OrdinalIgnoreCase);

        void LoadLayerDefs(ResolvedModLayer layer, bool isExternal)
        {
            var defsDir = Path.Combine(layer.FullPath, "Defs");
            if (!Directory.Exists(defsDir))
                return;

            foreach (var xmlFile in Directory.EnumerateFiles(defsDir, "*.xml", SearchOption.AllDirectories))
            {
                XDocument doc;
                try
                {
                    doc = XDocument.Load(xmlFile, LoadOptions.SetLineInfo);
                }
                catch (XmlException ex)
                {
                    if (!isExternal)
                    {
                        output.Diagnostics.Add(new DiagnosticItem(
                            DiagnosticSeverity.Error,
                            "XML",
                            "XML_SYNTAX",
                            $"XML 语法错误: {ex.Message}",
                            FilePath: xmlFile,
                            LineNumber: ex.LineNumber));
                    }
                    continue;
                }
                catch (Exception ex)
                {
                    if (!isExternal)
                    {
                        output.Diagnostics.Add(new DiagnosticItem(
                            DiagnosticSeverity.Error,
                            "XML",
                            "XML_READ_FAIL",
                            $"无法读取 XML 文件: {ex.Message}",
                            FilePath: xmlFile));
                    }
                    continue;
                }

                output.RawDocuments.Add(new RawXmlDocumentEntry
                {
                    FilePath = xmlFile,
                    LayerLabel = layer.DisplayLabel,
                    IsExternal = isExternal,
                    IsFromUnresolvedCondition = layer.IsFromUnresolvedCondition,
                    Document = doc
                });

                var root = doc.Root;
                if (root == null || !root.Name.LocalName.Equals("Defs", StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var elem in root.Elements())
                {
                    var line = (elem as IXmlLineInfo)?.HasLineInfo() == true ? ((IXmlLineInfo)elem).LineNumber : 0;
                    var rec = new DefRecord
                    {
                        DefType = elem.Name.LocalName,
                        DefName = elem.Element("defName")?.Value?.Trim(),
                        TemplateName = elem.Attribute("Name")?.Value?.Trim(),
                        ParentName = elem.Attribute("ParentName")?.Value?.Trim(),
                        IsAbstract = string.Equals(elem.Attribute("Abstract")?.Value?.Trim(), "True", StringComparison.OrdinalIgnoreCase),
                        SourceFile = xmlFile,
                        SourceLine = line,
                        SourceLayer = layer.DisplayLabel,
                        IsFromExternalContext = isExternal,
                        IsFromUnresolvedConditionalFolder = layer.IsFromUnresolvedCondition,
                        RawXml = isExternal ? string.Empty : elem.ToString()
                    };

                    if (!string.IsNullOrWhiteSpace(rec.TemplateName))
                    {
                        templatesByName[rec.TemplateName] = (rec, elem);
                    }

                    if (isExternal)
                    {
                        CollectExternalTexPaths(elem, output.ExternalDeclaredTexPaths);
                        CollectCatalogMetadata(rec, elem, output);
                        CollectRaceHint(rec, elem, raceHintsByDefName);
                        if (!rec.IsAbstract && !string.IsNullOrWhiteSpace(rec.DefName))
                        {
                            RegisterKnownDef(output, rec.DefType, rec.DefName);
                            output.ExternalDefs.Add(rec);
                        }
                    }
                    else
                    {
                        CollectCatalogMetadata(rec, elem, output);
                        CollectRaceHint(rec, elem, raceHintsByDefName);
                        rawEntries.Add((rec, elem));
                    }
                }
            }
        }

        // Load external first so mod templates with same Name can shadow if needed
        foreach (var layer in externalLayers)
            LoadLayerDefs(layer, isExternal: true);

        foreach (var layer in modLayers)
            LoadLayerDefs(layer, isExternal: false);

        // Duplicate defName check within Mod
        var seenModDefKeys = new Dictionary<string, DefRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rec, rawElem) in rawEntries)
        {
            if (!rec.IsAbstract && !string.IsNullOrWhiteSpace(rec.DefName))
            {
                var key = $"{rec.DefType}:{rec.DefName}";
                if (seenModDefKeys.TryGetValue(key, out var existing))
                {
                    var diag = new DiagnosticItem(
                        DiagnosticSeverity.Error,
                        "XML",
                        "DUP_DEFNAME",
                        $"重复的 defName '{rec.DefName}'（与 {Path.GetFileName(existing.SourceFile)}:{existing.SourceLine} 冲突）",
                        rec.DefName,
                        rec.SourceFile,
                        rec.SourceLine);
                    rec.Diagnostics.Add(diag);
                    output.Diagnostics.Add(diag);
                }
                else
                {
                    seenModDefKeys[key] = rec;
                }

                RegisterKnownDef(output, rec.DefType, rec.DefName);
            }

            // Resolve inheritance chain
            var merged = ResolveInheritance(rec, rawElem, templatesByName, isRimWorldLinked, output.Diagnostics, out var texInheritedExt, out var wornInheritedExt);
            rec.MergedElement = merged;
            PopulateFieldsFromMerged(rec, merged, texInheritedExt, wornInheritedExt, output.ApparelLayers, raceHintsByDefName);

            if (!rec.IsAbstract)
            {
                output.ModDefs.Add(rec);
            }
        }

        return output;
    }

    private static void RegisterKnownDef(DefLoadOutput output, string defType, string defName)
    {
        output.AllKnownDefNames.Add(defName);
        if (!output.KnownDefNamesByType.TryGetValue(defType, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            output.KnownDefNamesByType[defType] = set;
        }
        set.Add(defName);
    }

    private static void CollectExternalTexPaths(XElement elem, HashSet<string> sink)
    {
        var tex = elem.Element("graphicData")?.Element("texPath")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(tex)) sink.Add(tex);

        var worn = elem.Element("apparel")?.Element("wornGraphicPath")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(worn)) sink.Add(worn);

        var ui = elem.Element("uiIconPath")?.Value?.Trim();
        if (!string.IsNullOrWhiteSpace(ui)) sink.Add(ui);
    }

    private static XElement ResolveInheritance(
        DefRecord rec,
        XElement rawElem,
        Dictionary<string, (DefRecord Record, XElement RawElement)> templates,
        bool isRimWorldLinked,
        List<DiagnosticItem> globalDiagnostics,
        out bool texInheritedFromExternal,
        out bool wornInheritedFromExternal)
    {
        texInheritedFromExternal = false;
        wornInheritedFromExternal = false;

        var chainElements = new List<(DefRecord Record, XElement Element)>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var currentParent = rec.ParentName;

        while (!string.IsNullOrWhiteSpace(currentParent))
        {
            if (!visited.Add(currentParent))
            {
                var cycleDiag = new DiagnosticItem(
                    DiagnosticSeverity.Error,
                    "Inheritance",
                    "PARENT_CYCLE",
                    $"ParentName 继承链出现循环引用: '{currentParent}'",
                    rec.DefName ?? rec.TemplateName,
                    rec.SourceFile,
                    rec.SourceLine);
                rec.Diagnostics.Add(cycleDiag);
                globalDiagnostics.Add(cycleDiag);
                break;
            }

            if (templates.TryGetValue(currentParent, out var parentEntry))
            {
                chainElements.Add(parentEntry);
                rec.InheritanceChain.Add(currentParent);
                currentParent = parentEntry.Record.ParentName;
            }
            else
            {
                rec.InheritanceChain.Add($"{currentParent} (未找到)");
                var sev = isRimWorldLinked && !rec.IsFromUnresolvedConditionalFolder
                    ? DiagnosticSeverity.Error
                    : DiagnosticSeverity.Info;
                var msg = sev == DiagnosticSeverity.Error
                    ? $"找不到父模板 ParentName='{currentParent}'"
                    : $"未关联游戏或缺少依赖，无法解析父模板 ParentName='{currentParent}'";
                var diag = new DiagnosticItem(sev, "Inheritance", "MISSING_PARENT", msg, rec.DefName ?? rec.TemplateName, rec.SourceFile, rec.SourceLine);
                rec.Diagnostics.Add(diag);
                globalDiagnostics.Add(diag);
                break;
            }
        }

        // Reverse so oldest ancestor is merged first
        chainElements.Reverse();
        rec.InheritanceChain.Reverse();
        rec.InheritanceChain.Insert(0, rec.DefType);

        var merged = new XElement(rawElem.Name);
        foreach (var (ancestorRec, ancestorElem) in chainElements)
        {
            MergeElementInto(merged, ancestorElem);
            if (ancestorRec.IsFromExternalContext)
            {
                if (!string.IsNullOrWhiteSpace(ancestorElem.Element("graphicData")?.Element("texPath")?.Value))
                    texInheritedFromExternal = true;
                if (!string.IsNullOrWhiteSpace(ancestorElem.Element("apparel")?.Element("wornGraphicPath")?.Value))
                    wornInheritedFromExternal = true;
            }
        }

        // If the Mod's own element explicitly sets texPath / wornGraphicPath, it is NOT inherited from external
        if (!string.IsNullOrWhiteSpace(rawElem.Element("graphicData")?.Element("texPath")?.Value))
            texInheritedFromExternal = false;
        if (!string.IsNullOrWhiteSpace(rawElem.Element("apparel")?.Element("wornGraphicPath")?.Value))
            wornInheritedFromExternal = false;

        MergeElementInto(merged, rawElem);
        return merged;
    }

    private static void MergeElementInto(XElement target, XElement source)
    {
        foreach (var child in source.Elements())
        {
            var inheritAttr = child.Attribute("Inherit")?.Value;
            var inheritFalse = string.Equals(inheritAttr, "False", StringComparison.OrdinalIgnoreCase);
            var existing = target.Element(child.Name);

            if (existing == null || inheritFalse)
            {
                existing?.Remove();
                target.Add(new XElement(child));
                continue;
            }

            // If child is a list container (contains <li>), append items unless Inherit="False"
            if (child.Elements("li").Any())
            {
                foreach (var li in child.Elements("li"))
                {
                    existing.Add(new XElement(li));
                }
            }
            else if (child.HasElements && existing.HasElements)
            {
                MergeElementInto(existing, child);
            }
            else
            {
                existing.ReplaceWith(new XElement(child));
            }
        }
    }

    private static void CollectCatalogMetadata(DefRecord rec, XElement elem, DefLoadOutput output)
    {
        if (rec.IsAbstract || string.IsNullOrWhiteSpace(rec.DefName))
            return;

        if (rec.DefType.Equals("ApparelLayerDef", StringComparison.OrdinalIgnoreCase))
        {
            var label = elem.Element("label")?.Value?.Trim() ?? rec.DefName;
            int drawOrder = 200;
            if (int.TryParse(elem.Element("drawOrder")?.Value?.Trim(), out var parsed))
                drawOrder = parsed;
            output.ApparelLayers[rec.DefName] = new ApparelLayerInfo(rec.DefName, label, drawOrder);
        }
        else if (rec.DefType.Equals("ThingCategoryDef", StringComparison.OrdinalIgnoreCase))
        {
            var label = elem.Element("label")?.Value?.Trim() ?? rec.DefName;
            var parent = elem.Element("parent")?.Value?.Trim();
            output.ThingCategories[rec.DefName] = new ThingCategoryInfo(rec.DefName, label, parent);
        }
        else if (rec.DefType.Equals("BodyTypeDef", StringComparison.OrdinalIgnoreCase))
        {
            if (!output.KnownBodyTypes.Contains(rec.DefName, StringComparer.OrdinalIgnoreCase))
                output.KnownBodyTypes.Add(rec.DefName);
        }
    }

    private static void CollectRaceHint(DefRecord rec, XElement elem, Dictionary<string, (PawnKindCategory Kind, double BodySize)> raceHints)
    {
        if (rec.IsAbstract || string.IsNullOrWhiteSpace(rec.DefName)) return;
        var race = elem.Element("race");
        if (race == null && string.IsNullOrWhiteSpace(rec.ParentName)) return;

        var parent = rec.ParentName ?? string.Empty;
        var flesh = race?.Element("fleshType")?.Value?.Trim() ?? string.Empty;
        var intel = race?.Element("intelligence")?.Value?.Trim() ?? string.Empty;
        double bodySize = 1.0;
        XmlValueParser.TryParseDouble(race?.Element("baseBodySize")?.Value, out bodySize);
        if (bodySize <= 0) bodySize = 1.0;

        if (flesh.Equals("Mechanoid", StringComparison.OrdinalIgnoreCase) ||
            parent.Contains("Mechanoid", StringComparison.OrdinalIgnoreCase) ||
            parent.Contains("Mech", StringComparison.OrdinalIgnoreCase))
        {
            raceHints[rec.DefName] = (PawnKindCategory.Mechanoid, bodySize);
        }
        else if (intel.Equals("Animal", StringComparison.OrdinalIgnoreCase) ||
                 race?.Element("herdAnimal") != null ||
                 race?.Element("wildness") != null ||
                 parent.Contains("Animal", StringComparison.OrdinalIgnoreCase))
        {
            raceHints[rec.DefName] = (PawnKindCategory.Animal, bodySize);
        }
        else if (race != null)
        {
            raceHints[rec.DefName] = (PawnKindCategory.Humanlike, bodySize);
        }
    }

    private static void PopulateFieldsFromMerged(
        DefRecord rec,
        XElement merged,
        bool texInheritedExt,
        bool wornInheritedExt,
        Dictionary<string, ApparelLayerInfo> apparelLayers,
        Dictionary<string, (PawnKindCategory Kind, double BodySize)> raceHints)
    {
        rec.Label = merged.Element("label")?.Value?.Trim() ?? string.Empty;
        rec.Description = merged.Element("description")?.Value?.Trim() ?? string.Empty;
        rec.UiIconPath = merged.Element("uiIconPath")?.Value?.Trim();

        if (XmlValueParser.TryParseDouble(merged.Element("uiIconScale")?.Value, out var uiScale))
            rec.UiIconScale = uiScale;

        if (XmlValueParser.TryParseVec2(merged.Element("size")?.Value, out var bSize))
            rec.BuildingSize = bSize;

        if (XmlValueParser.TryParseDouble(merged.Element("equippedAngleOffset")?.Value, out var eqAngle))
            rec.EquippedAngleOffset = eqAngle;

        if (XmlValueParser.TryParseDouble(merged.Element("equippedDistanceOffset")?.Value, out var eqDist))
            rec.EquippedDistanceOffset = eqDist;

        foreach (var li in merged.Element("thingCategories")?.Elements("li") ?? Enumerable.Empty<XElement>())
        {
            var cat = li.Value.Trim();
            if (!string.IsNullOrWhiteSpace(cat) && !rec.ThingCategories.Contains(cat, StringComparer.OrdinalIgnoreCase))
                rec.ThingCategories.Add(cat);
        }

        // GraphicData
        var gd = merged.Element("graphicData");
        if (gd != null)
        {
            var g = new GraphicInfo
            {
                TexPath = gd.Element("texPath")?.Value?.Trim(),
                GraphicClass = gd.Element("graphicClass")?.Value?.Trim() ?? "Graphic_Single",
                ColorText = gd.Element("color")?.Value?.Trim(),
                TexPathInheritedFromExternal = texInheritedExt
            };

            if (XmlValueParser.TryParseVec2(gd.Element("drawSize")?.Value, out var ds))
            {
                g.DrawSize = ds;
                g.HasExplicitDrawSize = true;
            }
            else if (rec.BuildingSize != Vec2.One)
            {
                g.DrawSize = rec.BuildingSize;
            }

            if (XmlValueParser.TryParseVec3(gd.Element("drawOffset")?.Value, out var dOff))
            {
                g.DrawOffset = dOff;
                g.HasExplicitDrawOffset = true;
            }

            rec.Graphic = g;
        }
        else if (rec.DefType.Equals("HairDef", StringComparison.OrdinalIgnoreCase) ||
                 rec.DefType.Equals("BeardDef", StringComparison.OrdinalIgnoreCase))
        {
            var rootTex = merged.Element("texPath")?.Value?.Trim();
            if (!string.IsNullOrWhiteSpace(rootTex))
            {
                rec.Graphic = new GraphicInfo
                {
                    TexPath = rootTex,
                    GraphicClass = "Graphic_Multi",
                    DrawSize = new Vec2(1.5, 1.5),
                    TexPathInheritedFromExternal = texInheritedExt
                };
            }
        }

        // Apparel
        var ap = merged.Element("apparel");
        if (ap != null)
        {
            var appInfo = new ApparelInfo
            {
                WornGraphicPath = ap.Element("wornGraphicPath")?.Value?.Trim(),
                WornGraphicPathInheritedFromExternal = wornInheritedExt
            };

            foreach (var li in ap.Element("layers")?.Elements("li") ?? Enumerable.Empty<XElement>())
                appInfo.Layers.Add(li.Value.Trim());
            foreach (var li in ap.Element("bodyPartGroups")?.Elements("li") ?? Enumerable.Empty<XElement>())
                appInfo.BodyPartGroups.Add(li.Value.Trim());
            foreach (var li in ap.Element("tags")?.Elements("li") ?? Enumerable.Empty<XElement>())
                appInfo.Tags.Add(li.Value.Trim());

            appInfo.ShellRenderedBehindHead = string.Equals(
                ap.Element("shellRenderedBehindHead")?.Value?.Trim(),
                "true",
                StringComparison.OrdinalIgnoreCase);

            var renderPackElem = ap.Element("wornGraphicData")?.Element("renderUtilityAsPack");
            if (renderPackElem != null)
            {
                appInfo.RenderUtilityAsPack = !string.Equals(renderPackElem.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            }

            // Compute exact drawOrder from Core/DLC/Mod ApparelLayerDefs
            int bestOrder = int.MinValue;
            string bestLayer = "Shell";
            foreach (var layerName in appInfo.Layers)
            {
                if (apparelLayers.TryGetValue(layerName, out var layerInfo))
                {
                    if (layerInfo.DrawOrder >= bestOrder)
                    {
                        bestOrder = layerInfo.DrawOrder;
                        bestLayer = layerInfo.DefName;
                    }
                }
                else if (bestOrder == int.MinValue)
                {
                    bestOrder = 250; // Unknown custom layer defaults between Shell and Belt
                    bestLayer = layerName;
                }
            }
            appInfo.ResolvedDrawOrder = bestOrder == int.MinValue ? 200 : bestOrder;
            appInfo.PrimaryLayerDefName = bestLayer;

            var drawDataElem = ap.Element("drawData");
            if (drawDataElem != null)
            {
                var dd = new ApparelDrawDataInfo();
                if (XmlValueParser.TryParseDouble(drawDataElem.Element("scaleOffsetByBodySize")?.Value, out _)) { }
                if (XmlValueParser.TryParseDouble(drawDataElem.Element("defaultData")?.Element("scale")?.Value, out var defScale))
                    dd.DefaultScale = defScale;

                dd.DataNorth = ParseDirectionalData(drawDataElem.Element("dataNorth"));
                dd.DataSouth = ParseDirectionalData(drawDataElem.Element("dataSouth"));
                dd.DataEast = ParseDirectionalData(drawDataElem.Element("dataEast"));
                dd.DataWest = ParseDirectionalData(drawDataElem.Element("dataWest"));
                appInfo.DrawData = dd;
            }

            rec.Apparel = appInfo;
        }

        // PawnKindDef <lifeStages> (Animals & Mechanoids)
        if (rec.DefType.Equals("PawnKindDef", StringComparison.OrdinalIgnoreCase))
        {
            var lifeStagesElem = merged.Element("lifeStages");
            if (lifeStagesElem != null && lifeStagesElem.Elements("li").Any())
            {
                var raceName = merged.Element("race")?.Value?.Trim();
                var pk = new PawnKindInfo { RaceDefName = raceName };

                if (!string.IsNullOrWhiteSpace(raceName) && raceHints.TryGetValue(raceName, out var hint))
                {
                    pk.KindCategory = hint.Kind;
                    pk.BaseBodySize = hint.BodySize;
                }
                else
                {
                    var parent = rec.ParentName ?? string.Empty;
                    var defN = rec.DefName ?? string.Empty;
                    if (parent.Contains("Mech", StringComparison.OrdinalIgnoreCase) ||
                        defN.StartsWith("Mech_", StringComparison.OrdinalIgnoreCase) ||
                        (raceName?.Contains("Mech", StringComparison.OrdinalIgnoreCase) ?? false))
                    {
                        pk.KindCategory = PawnKindCategory.Mechanoid;
                    }
                    else
                    {
                        pk.KindCategory = PawnKindCategory.Animal;
                    }
                }

                int stageIdx = 0;
                foreach (var li in lifeStagesElem.Elements("li"))
                {
                    var bgd = li.Element("bodyGraphicData");
                    var fgd = li.Element("femaleGraphicData");
                    var dgd = li.Element("dessicatedBodyGraphicData");

                    var stage = new LifeStageGraphicInfo
                    {
                        StageIndex = stageIdx,
                        Label = li.Element("label")?.Value?.Trim() ?? (stageIdx switch { 0 => "阶段 1", 1 => "阶段 2", _ => $"阶段 {stageIdx + 1}" }),
                        BodyTexPath = bgd?.Element("texPath")?.Value?.Trim(),
                        FemaleTexPath = fgd?.Element("texPath")?.Value?.Trim(),
                        DessicatedTexPath = dgd?.Element("texPath")?.Value?.Trim()
                    };

                    if (XmlValueParser.TryParseVec2(bgd?.Element("drawSize")?.Value, out var bds))
                        stage.BodyDrawSize = bds;
                    if (XmlValueParser.TryParseVec2(fgd?.Element("drawSize")?.Value, out var fds))
                        stage.FemaleDrawSize = fds;
                    if (XmlValueParser.TryParseVec2(dgd?.Element("drawSize")?.Value, out var dds))
                        stage.DessicatedDrawSize = dds;

                    pk.LifeStages.Add(stage);
                    stageIdx++;
                }

                rec.PawnKind = pk;

                // Mirror adult stage drawSize into Graphic fallback so ComparisonWall & metrics work seamlessly
                var adult = pk.LifeStages.LastOrDefault();
                if (adult != null && !string.IsNullOrWhiteSpace(adult.BodyTexPath) && rec.Graphic == null)
                {
                    rec.Graphic = new GraphicInfo
                    {
                        TexPath = adult.BodyTexPath,
                        GraphicClass = "Graphic_Multi",
                        DrawSize = adult.BodyDrawSize,
                        HasExplicitDrawSize = true
                    };
                }
            }
        }

        rec.Category = ClassifyDef(rec, merged);
    }

    private static DirectionalDrawData? ParseDirectionalData(XElement? elem)
    {
        if (elem == null) return null;
        var d = new DirectionalDrawData();
        if (XmlValueParser.TryParseVec3(elem.Element("offset")?.Value, out var off))
            d.Offset = off;
        if (XmlValueParser.TryParseDouble(elem.Element("scale")?.Value, out var sc))
            d.Scale = sc;
        return d;
    }

    private static DefCategory ClassifyDef(DefRecord rec, XElement merged)
    {
        if (rec.DefType.Equals("HairDef", StringComparison.OrdinalIgnoreCase) ||
            rec.DefType.Equals("BeardDef", StringComparison.OrdinalIgnoreCase))
            return DefCategory.Hair;
        if (rec.DefType.Equals("RecipeDef", StringComparison.OrdinalIgnoreCase))
            return DefCategory.Recipe;
        if (rec.DefType.Equals("HediffDef", StringComparison.OrdinalIgnoreCase))
            return DefCategory.Hediff;
        if (rec.DefType.Equals("PawnKindDef", StringComparison.OrdinalIgnoreCase))
            return DefCategory.PawnKind;

        if (!rec.DefType.Equals("ThingDef", StringComparison.OrdinalIgnoreCase))
            return DefCategory.Other;

        if (rec.Apparel != null)
            return DefCategory.Apparel;

        if (merged.Element("plant") != null)
            return DefCategory.Plant;

        if (merged.Element("building") != null ||
            string.Equals(merged.Element("category")?.Value?.Trim(), "Building", StringComparison.OrdinalIgnoreCase))
            return DefCategory.Building;

        if (merged.Element("weaponClasses") != null ||
            merged.Element("weaponTags") != null ||
            merged.Element("verbs") != null ||
            string.Equals(merged.Element("equipmentType")?.Value?.Trim(), "Primary", StringComparison.OrdinalIgnoreCase))
            return DefCategory.Weapon;

        return DefCategory.Item;
    }
}
