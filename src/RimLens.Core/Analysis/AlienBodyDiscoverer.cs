using System.Xml.Linq;
using RimLens.Core.Models;
using RimLens.Core.Xml;

namespace RimLens.Core.Analysis;

public static class AlienBodyDiscoverer
{
    private static readonly string[] DirectionSuffixes = ["_south", "_north", "_east", "_west"];

    // Filenames containing these keywords are body/head ATTACHMENTS (ears, tails, horns, etc.), NEVER the torso Body!
    private static readonly string[] AttachmentKeywords =
    [
        "ear", "tail", "horn", "wing", "nose", "mouth", "eye", "brow",
        "cheek", "face", "beard", "hair", "antenna", "halo", "scar", "tattoo", "blush"
    ];

    public static (List<string> BodyTypes, List<AlienBackdropPreset> Backdrops) Discover(
        IReadOnlyList<DefRecord> modDefs,
        TextureIndex texIndex,
        IReadOnlyList<string>? knownXmlBodyTypes = null)
    {
        var bodyTypes = new List<string>();
        var bodyTypeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddBodyType(string? bt)
        {
            if (string.IsNullOrWhiteSpace(bt)) return;
            bt = bt.Trim();
            if (bodyTypeSet.Add(bt))
                bodyTypes.Add(bt);
        }

        if (knownXmlBodyTypes != null)
        {
            foreach (var bt in knownXmlBodyTypes)
                AddBodyType(bt);
        }
        foreach (var bt in TextureAuditor.BodyTypes)
            AddBodyType(bt);

        var backdrops = new List<AlienBackdropPreset>();
        var headStems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bodyStems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Collect all renderNodeProperties attachments from GeneDefs & Race defs
        var modRenderAttachments = new List<PawnAttachmentNode>();
        foreach (var def in modDefs)
        {
            if (def.MergedElement == null) continue;
            if (def.DefType.Equals("GeneDef", StringComparison.OrdinalIgnoreCase) ||
                def.DefType.Contains("AlienRace", StringComparison.OrdinalIgnoreCase))
            {
                CollectRenderNodeProperties(def.MergedElement.Element("renderNodeProperties"), texIndex, modRenderAttachments);
            }
        }

        // Collect HeadTypeDefs first so races can resolve head stems cleanly
        foreach (var def in modDefs)
        {
            if (def.DefType.Equals("HeadTypeDef", StringComparison.OrdinalIgnoreCase))
            {
                var gp = def.MergedElement?.Element("graphicPath")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(gp) && TryResolveDirectionalStem(texIndex, gp, out var fullStem))
                {
                    var name = !string.IsNullOrWhiteSpace(def.DefName) ? def.DefName : Path.GetFileName(gp);
                    headStems[name] = fullStem;
                }
            }
        }

        // PRIORITY 1: Parse real HAR AlienRace.ThingDef_AlienRace XML (<alienRace><graphicPaths>, <headOffset>, <bodyAddons>)
        foreach (var def in modDefs)
        {
            var alienRace = def.MergedElement?.Element("alienRace");
            if (alienRace == null) continue;

            var apg = alienRace.Element("generalSettings")?.Element("alienPartGenerator");
            var gp = alienRace.Element("graphicPaths");

            foreach (var li in apg?.Element("bodyTypes")?.Elements("li") ?? Enumerable.Empty<XElement>())
                AddBodyType(li.Value);

            Vec2 customDrawSize = Vec2.One;
            if (XmlValueParser.TryParseVec2(apg?.Element("customDrawSize")?.Value, out var cds))
                customDrawSize = cds;

            Vec2 headOffsetDelta = Vec2.Zero;
            if (XmlValueParser.TryParseVec2(apg?.Element("headOffset")?.Value, out var ho))
                headOffsetDelta = ho;

            // Resolve real body path from <graphicPaths><body><path> or <bodytypeGraphics>
            string? resolvedBodyStem = null;
            var bodyElem = gp?.Element("body");
            if (bodyElem != null)
            {
                var directBodyPath = bodyElem.HasElements ? bodyElem.Element("path")?.Value?.Trim() : bodyElem.Value.Trim();
                if (!string.IsNullOrWhiteSpace(directBodyPath) && TryResolveDirectionalStem(texIndex, directBodyPath, out var bs))
                    resolvedBodyStem = bs;

                if (resolvedBodyStem == null)
                {
                    foreach (var btNode in bodyElem.Element("bodytypeGraphics")?.Elements() ?? Enumerable.Empty<XElement>())
                    {
                        if (IsChildOrBabyPath(btNode.Name.LocalName) || IsChildOrBabyPath(btNode.Value)) continue;
                        if (TryResolveDirectionalStem(texIndex, btNode.Value.Trim(), out var bts))
                        {
                            resolvedBodyStem = bts;
                            break;
                        }
                    }
                }
            }

            // Resolve real head path from <graphicPaths><head> or HeadTypeDef
            string? resolvedHeadStem = null;
            var headElem = gp?.Element("head");
            if (headElem != null)
            {
                var headRel = headElem.HasElements ? headElem.Element("path")?.Value?.Trim() : headElem.Value.Trim();
                if (!string.IsNullOrWhiteSpace(headRel))
                {
                    if (!TryResolveDirectionalStem(texIndex, headRel, out resolvedHeadStem))
                    {
                        // Folder path like "Things/Ratkin/Head/" -> pick first adult _south PNG in that folder
                        var normFolder = TextureIndex.NormalizeTexPath(headRel);
                        var firstInFolder = texIndex.ModTextures
                            .Where(kv => kv.Key.StartsWith(normFolder + "/", StringComparison.OrdinalIgnoreCase) &&
                                         kv.Key.EndsWith("_south", StringComparison.OrdinalIgnoreCase) &&
                                         !IsChildOrBabyPath(kv.Key) &&
                                         !IsAttachmentFileName(kv.Key))
                            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                            .Select(kv => StripDirectionSuffix(kv.Value[..^4]))
                            .FirstOrDefault();
                        resolvedHeadStem = firstInFolder;
                    }
                }
            }
            resolvedHeadStem ??= headStems.OrderBy(k => IsChildOrBabyPath(k.Key) ? 1 : 0).Select(k => k.Value).FirstOrDefault();

            // Collect HAR <bodyAddons> + native <renderNodeProperties>
            var addons = new List<PawnAttachmentNode>();
            CollectHarBodyAddons(apg?.Element("bodyAddons"), texIndex, addons);
            CollectRenderNodeProperties(def.MergedElement?.Element("renderNodeProperties"), texIndex, addons);
            foreach (var geneAddon in modRenderAttachments)
            {
                if (!addons.Any(a => a.TexPathOrFile.Equals(geneAddon.TexPathOrFile, StringComparison.OrdinalIgnoreCase)))
                    addons.Add(geneAddon);
            }

            if (resolvedBodyStem != null || resolvedHeadStem != null)
            {
                var raceLabel = !string.IsNullOrWhiteSpace(def.Label) ? def.Label : (def.DefName ?? "AlienRace");
                backdrops.Add(new AlienBackdropPreset
                {
                    Name = $"[种族] {raceLabel}",
                    BodyTexturePrefixOrFile = resolvedBodyStem,
                    HeadTexturePrefixOrFile = resolvedHeadStem,
                    BodyDrawSizeX = 1.5 * customDrawSize.X,
                    BodyDrawSizeY = 1.5 * customDrawSize.Y,
                    HeadDrawSizeX = 1.5 * customDrawSize.X,
                    HeadDrawSizeY = 1.5 * customDrawSize.Y,
                    HeadOffsetX = headOffsetDelta.X,
                    HeadOffsetY = 0.34 + headOffsetDelta.Y,
                    Attachments = addons
                });
            }
        }

        // PRIORITY 2: Inspect BodyTypeDef & custom apparel body-type suffixes
        foreach (var def in modDefs)
        {
            if (def.DefType.Equals("BodyTypeDef", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(def.DefName))
            {
                AddBodyType(def.DefName);
                var nakedPath = def.MergedElement?.Element("bodyNakedGraphicPath")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(nakedPath) && TryResolveDirectionalStem(texIndex, nakedPath, out var fullStem))
                    bodyStems[$"[体型] {def.DefName}"] = fullStem;
            }

            if (def.Apparel != null && !string.IsNullOrWhiteSpace(def.Apparel.WornGraphicPath))
            {
                var wornPrefix = TextureIndex.NormalizeTexPath(def.Apparel.WornGraphicPath) + "_";
                foreach (var relNoExt in texIndex.ModTextures.Keys)
                {
                    if (!relNoExt.StartsWith(wornPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var rest = relNoExt[wornPrefix.Length..];
                    foreach (var dirSfx in DirectionSuffixes)
                    {
                        if (rest.EndsWith(dirSfx, StringComparison.OrdinalIgnoreCase))
                        {
                            var possibleBody = rest[..^dirSfx.Length];
                            if (!string.IsNullOrWhiteSpace(possibleBody) && !possibleBody.Contains('/'))
                                AddBodyType(possibleBody);
                        }
                    }
                }
            }
        }

        // PRIORITY 3: Fallback heuristic scan of Mod Textures/ — strictly EXCLUDING ears/tails/horns/eyes!
        foreach (var (relNoExt, fullPath) in texIndex.ModTextures)
        {
            if (relNoExt.EndsWith("_m", StringComparison.OrdinalIgnoreCase)) continue;
            if (IsAttachmentFileName(relNoExt)) continue;

            bool looksLikeBody =
                (relNoExt.Contains("/Body/", StringComparison.OrdinalIgnoreCase) ||
                 relNoExt.Contains("/Bodies/", StringComparison.OrdinalIgnoreCase) ||
                 Path.GetFileName(relNoExt).StartsWith("Naked_", StringComparison.OrdinalIgnoreCase))
                && !relNoExt.Contains("/Apparel/", StringComparison.OrdinalIgnoreCase)
                && !relNoExt.Contains("/Animal", StringComparison.OrdinalIgnoreCase);

            bool looksLikeHead =
                !looksLikeBody &&
                (relNoExt.Contains("/Head/", StringComparison.OrdinalIgnoreCase) ||
                 relNoExt.Contains("/Heads/", StringComparison.OrdinalIgnoreCase))
                && !relNoExt.Contains("/Apparel/", StringComparison.OrdinalIgnoreCase)
                && !relNoExt.Contains("/Animal", StringComparison.OrdinalIgnoreCase);

            if (!looksLikeBody && !looksLikeHead) continue;

            var stemFull = StripDirectionSuffix(fullPath[..^4]);
            var relStem = StripDirectionSuffix(relNoExt);
            var label = MakeReadableLabel(relStem);

            if (looksLikeBody && !bodyStems.Values.Contains(stemFull, StringComparer.OrdinalIgnoreCase))
                bodyStems[$"[Mod底图] {label}"] = stemFull;
            else if (looksLikeHead && !headStems.Values.Contains(stemFull, StringComparer.OrdinalIgnoreCase))
                headStems[label] = stemFull;
        }

        var defaultHead = headStems
            .OrderBy(k => IsChildOrBabyPath(k.Key) ? 1 : 0)
            .ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
            .Select(k => k.Value)
            .FirstOrDefault();

        foreach (var kv in bodyStems
            .OrderBy(k => IsChildOrBabyPath(k.Key) ? 1 : 0)
            .ThenBy(k => k.Key, StringComparer.OrdinalIgnoreCase)
            .Take(30))
        {
            if (backdrops.Any(b => string.Equals(b.BodyTexturePrefixOrFile, kv.Value, StringComparison.OrdinalIgnoreCase)))
                continue;

            backdrops.Add(new AlienBackdropPreset
            {
                Name = kv.Key,
                BodyTexturePrefixOrFile = kv.Value,
                HeadTexturePrefixOrFile = defaultHead,
                BodyDrawSizeX = 1.5,
                BodyDrawSizeY = 1.5,
                HeadDrawSizeX = 1.5,
                HeadDrawSizeY = 1.5,
                HeadOffsetX = 0.0,
                HeadOffsetY = 0.34,
                Attachments = new List<PawnAttachmentNode>(modRenderAttachments)
            });
        }

        return (bodyTypes, backdrops);
    }

    private static void CollectRenderNodeProperties(XElement? propsElem, TextureIndex texIndex, List<PawnAttachmentNode> sink)
    {
        if (propsElem == null) return;
        foreach (var li in propsElem.Elements("li"))
        {
            var texPath = li.Element("texPath")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(texPath)) continue;
            if (!TryResolveDirectionalStem(texIndex, texPath, out var resolvedStem)) continue;

            var parentTag = li.Element("parentTagDef")?.Value?.Trim() ?? "Head";
            var nodeClass = li.Element("nodeClass")?.Value?.Trim() ?? string.Empty;
            bool attachHead = parentTag.Equals("Head", StringComparison.OrdinalIgnoreCase) ||
                              nodeClass.Contains("Head", StringComparison.OrdinalIgnoreCase);

            Vec2 drawSize = Vec2.One;
            if (XmlValueParser.TryParseVec2(li.Element("drawSize")?.Value, out var ds))
                drawSize = ds;

            double baseLayer = 60;
            var dd = li.Element("drawData");
            if (XmlValueParser.TryParseDouble(dd?.Element("defaultData")?.Element("layer")?.Value, out var lyr))
                baseLayer = lyr;
            else if (XmlValueParser.TryParseDouble(li.Element("baseLayer")?.Value, out var bl))
                baseLayer = bl;

            Vec3 offS = Vec3.Zero, offN = Vec3.Zero, offE = Vec3.Zero, offW = Vec3.Zero;
            bool hasW = false;
            if (dd != null)
            {
                XmlValueParser.TryParseVec3(dd.Element("dataSouth")?.Element("offset")?.Value, out offS);
                XmlValueParser.TryParseVec3(dd.Element("dataNorth")?.Element("offset")?.Value, out offN);
                XmlValueParser.TryParseVec3(dd.Element("dataEast")?.Element("offset")?.Value, out offE);
                hasW = XmlValueParser.TryParseVec3(dd.Element("dataWest")?.Element("offset")?.Value, out offW);
            }

            sink.Add(new PawnAttachmentNode
            {
                Name = Path.GetFileName(texPath),
                TexPathOrFile = resolvedStem,
                AttachToHead = attachHead,
                BaseLayer = baseLayer,
                DrawSizeX = drawSize.X,
                DrawSizeY = drawSize.Y,
                OffsetSouth = offS,
                OffsetNorth = offN,
                OffsetEast = offE,
                OffsetWest = offW,
                HasWestOffset = hasW
            });
        }
    }

    private static void CollectHarBodyAddons(XElement? addonsElem, TextureIndex texIndex, List<PawnAttachmentNode> sink)
    {
        if (addonsElem == null) return;
        foreach (var li in addonsElem.Elements("li"))
        {
            var path = li.Element("path")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!TryResolveDirectionalStem(texIndex, path, out var resolvedStem)) continue;

            bool alignHead = string.Equals(li.Element("alignWithHead")?.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            bool inFront = !string.Equals(li.Element("inFrontOfBody")?.Value?.Trim(), "false", StringComparison.OrdinalIgnoreCase);

            Vec2 drawSize = Vec2.One;
            if (XmlValueParser.TryParseVec2(li.Element("drawSize")?.Value, out var ds))
                drawSize = ds;

            Vec3 ParseHarOffset(XElement? dirElem)
            {
                if (dirElem == null) return Vec3.Zero;
                var offStr = dirElem.Element("offset")?.Value ?? dirElem.Element("bodyTypes")?.Elements().FirstOrDefault()?.Value;
                if (XmlValueParser.TryParseVec2(offStr, out var v2))
                    return new Vec3(v2.X, 0, v2.Y);
                return Vec3.Zero;
            }

            var offsets = li.Element("offsets");
            sink.Add(new PawnAttachmentNode
            {
                Name = li.Element("name")?.Value?.Trim() ?? Path.GetFileName(path),
                TexPathOrFile = resolvedStem,
                AttachToHead = alignHead,
                BaseLayer = inFront ? 65 : -10,
                DrawSizeX = drawSize.X,
                DrawSizeY = drawSize.Y,
                OffsetSouth = ParseHarOffset(offsets?.Element("south")),
                OffsetNorth = ParseHarOffset(offsets?.Element("north")),
                OffsetEast = ParseHarOffset(offsets?.Element("east"))
            });
        }
    }

    /// <summary>
    /// Fast parallel scan across all installed Mods (Steam Workshop + Local + Workspace) to collect
    /// one representative adult body+head backdrop per alien/custom race Mod for the global Race Library.
    /// Strictly excludes ears/tails/horns/eyes from being mistaken for bodies!
    /// </summary>
    public static List<AlienBackdropPreset> ScanGlobalRaceLibrary(IEnumerable<ModInfo> allMods)
    {
        var results = new System.Collections.Concurrent.ConcurrentBag<AlienBackdropPreset>();

        Parallel.ForEach(allMods, mod =>
        {
            try
            {
                if (!Directory.Exists(mod.RootPath)) return;

                var texRoots = new[]
                {
                    Path.Combine(mod.RootPath, "1.7", "Textures"),
                    Path.Combine(mod.RootPath, "1.6", "Textures"),
                    Path.Combine(mod.RootPath, "1.5", "Textures"),
                    Path.Combine(mod.RootPath, "Common", "Textures"),
                    Path.Combine(mod.RootPath, "Textures")
                }.Where(Directory.Exists).ToList();

                if (texRoots.Count == 0)
                {
                    foreach (var d in Directory.EnumerateDirectories(mod.RootPath, "Textures", SearchOption.AllDirectories).Take(2))
                        texRoots.Add(d);
                }

                string? bestBodyStem = null;
                string? bestHeadStem = null;

                foreach (var texRoot in texRoots)
                {
                    var pngs = Directory.EnumerateFiles(texRoot, "*_south.png", SearchOption.AllDirectories);
                    foreach (var png in pngs)
                    {
                        var rel = Path.GetRelativePath(texRoot, png).Replace('\\', '/');
                        if (rel.EndsWith("_m_south.png", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsChildOrBabyPath(rel) || IsAttachmentFileName(rel)) continue;

                        bool isBody = (Path.GetFileName(rel).StartsWith("Naked_", StringComparison.OrdinalIgnoreCase) ||
                                       rel.Contains("/Body/", StringComparison.OrdinalIgnoreCase) ||
                                       rel.Contains("/Bodies/", StringComparison.OrdinalIgnoreCase))
                                      && !rel.Contains("/Apparel/", StringComparison.OrdinalIgnoreCase)
                                      && !rel.Contains("/Animal", StringComparison.OrdinalIgnoreCase);

                        bool isHead = !isBody &&
                                      (rel.Contains("/Head/", StringComparison.OrdinalIgnoreCase) ||
                                       rel.Contains("/Heads/", StringComparison.OrdinalIgnoreCase))
                                      && !rel.Contains("/Apparel/", StringComparison.OrdinalIgnoreCase)
                                      && !rel.Contains("/Animal", StringComparison.OrdinalIgnoreCase);

                        if (isBody && bestBodyStem == null)
                            bestBodyStem = StripDirectionSuffix(png[..^4]);
                        else if (isHead && bestHeadStem == null)
                            bestHeadStem = StripDirectionSuffix(png[..^4]);

                        if (bestBodyStem != null && bestHeadStem != null)
                            break;
                    }
                    if (bestBodyStem != null) break;
                }

                if (bestBodyStem != null)
                {
                    results.Add(new AlienBackdropPreset
                    {
                        Name = $"[种族库] {mod.Name}",
                        BodyTexturePrefixOrFile = bestBodyStem,
                        HeadTexturePrefixOrFile = bestHeadStem,
                        BodyDrawSizeX = 1.5,
                        BodyDrawSizeY = 1.5,
                        HeadDrawSizeX = 1.5,
                        HeadDrawSizeY = 1.5,
                        HeadOffsetX = 0.0,
                        HeadOffsetY = 0.34
                    });
                }
            }
            catch { }
        });

        return results.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsAttachmentFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return AttachmentKeywords.Any(kw => name.Contains(kw, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsChildOrBabyPath(string path) =>
        path.Contains("Baby", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("Child", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("Newborn", StringComparison.OrdinalIgnoreCase);

    private static bool TryResolveDirectionalStem(TextureIndex texIndex, string relTexPath, out string fullStem)
    {
        var norm = TextureIndex.NormalizeTexPath(relTexPath);
        foreach (var dir in DirectionSuffixes)
        {
            if (texIndex.TryResolveFile(norm + dir, out var full, out _) && full != null)
            {
                fullStem = StripDirectionSuffix(full[..^4]);
                return true;
            }
        }
        if (texIndex.TryResolveFile(norm, out var direct, out _) && direct != null)
        {
            fullStem = direct;
            return true;
        }
        fullStem = string.Empty;
        return false;
    }

    private static string StripDirectionSuffix(string pathNoExt)
    {
        foreach (var sfx in DirectionSuffixes)
        {
            if (pathNoExt.EndsWith(sfx, StringComparison.OrdinalIgnoreCase))
                return pathNoExt[..^sfx.Length];
        }
        return pathNoExt;
    }

    private static string MakeReadableLabel(string relStem)
    {
        var parts = relStem.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[^2]}/{parts[^1]}" : relStem;
    }
}
