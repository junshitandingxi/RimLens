using RimLens.Core.Analysis;
using RimLens.Core.Discovery;
using RimLens.Core.Models;
using RimLens.Core.Xml;
using Xunit;
using Xunit.Abstractions;

namespace RimLens.Tests;

public sealed class CoreEngineTests(ITestOutputHelper output)
{
    private sealed class StubMetricsReader(Func<string, TextureMetrics?> handler) : IImageMetricsReader
    {
        public TextureMetrics? ReadMetrics(string pngFilePath) => handler(pngFilePath);
    }

    [Fact]
    public void XmlValueParser_ParsesScalarAndTupleDrawSize_And3DDrawOffset()
    {
        Assert.True(XmlValueParser.TryParseVec2("0.70", out var scalar));
        Assert.Equal(new Vec2(0.70, 0.70), scalar);

        Assert.True(XmlValueParser.TryParseVec2("(1.2, 0.8)", out var tuple));
        Assert.Equal(new Vec2(1.2, 0.8), tuple);

        Assert.True(XmlValueParser.TryParseVec3("(0.15, 0, -0.25)", out var vec3));
        Assert.Equal(new Vec3(0.15, 0, -0.25), vec3);
    }

    [Fact]
    public void LanguageLoader_NormalizesChineseSimplifiedVariants()
    {
        Assert.Equal("ChineseSimplified", LanguageLoader.NormalizeLanguageName("ChineseSimplified (简体中文)"));
        Assert.Equal("ChineseSimplified", LanguageLoader.NormalizeLanguageName("ChineseSimplified"));
        Assert.Equal("English", LanguageLoader.NormalizeLanguageName("English"));
    }

    [Fact]
    public void XmlSnippetGenerator_EmitsValidContextAwareRimWorldXml()
    {
        var ground = XmlSnippetGenerator.GenerateGroundGraphicSnippet(new Vec2(0.85, 0.85), new Vec3(0.1, 0, -0.05), 1.25);
        Assert.Contains("<drawSize>0.85</drawSize>", ground);
        Assert.Contains("<drawOffset>(0.1, 0, -0.05)</drawOffset>", ground);
        Assert.Contains("<uiIconScale>1.25</uiIconScale>", ground);

        var worn = XmlSnippetGenerator.GenerateWornApparelDrawDataSnippet("east", 1.1, new Vec3(0.05, 0, 0.02));
        Assert.Contains("<drawData>", worn);
        Assert.Contains("<dataEast>", worn);
        Assert.Contains("<scale>1.1</scale>", worn);
        Assert.Contains("<offset>(0.05, 0, 0.02)</offset>", worn);

        var weapon = XmlSnippetGenerator.GenerateHeldWeaponSnippet(new Vec2(1.1, 1.1), 45, 0.08);
        Assert.Contains("<equippedAngleOffset>45</equippedAngleOffset>", weapon);
        Assert.Contains("<equippedDistanceOffset>0.08</equippedDistanceOffset>", weapon);
    }

    [Fact]
    public void Scanner_HandlesMalformedXml_ParentCycles_InheritFalse_AndScaleWarnings()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "RimLens_Test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "About"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "Defs"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "Textures", "Things"));
            Directory.CreateDirectory(Path.Combine(tempRoot, "Languages", "ChineseSimplified (简体中文)", "DefInjected", "ThingDef"));

            File.WriteAllText(Path.Combine(tempRoot, "About", "About.xml"), """
                <ModMetaData>
                  <name>TestMod</name>
                  <packageId>Test.Mod</packageId>
                  <supportedVersions><li>1.7</li></supportedVersions>
                </ModMetaData>
                """);

            // Malformed XML should not crash scan
            File.WriteAllText(Path.Combine(tempRoot, "Defs", "Broken.xml"), "<Defs><ThingDef><defName>Bad</Defs>");

            // Cycle + Inherit="False" + Scale anomaly item
            File.WriteAllText(Path.Combine(tempRoot, "Defs", "Items.xml"), """
                <Defs>
                  <ThingDef Name="CycleA" ParentName="CycleB" Abstract="True" />
                  <ThingDef Name="CycleB" ParentName="CycleA" Abstract="True" />
                  <ThingDef ParentName="CycleA">
                    <defName>Item_Cycle</defName>
                    <label>Cycle Item</label>
                  </ThingDef>

                  <ThingDef Name="BaseItem" Abstract="True">
                    <thingCategories><li>OldCat</li></thingCategories>
                    <graphicData>
                      <graphicClass>Graphic_Single</graphicClass>
                      <drawSize>1.0</drawSize>
                    </graphicData>
                  </ThingDef>

                  <ThingDef ParentName="BaseItem">
                    <defName>Item_TinyStretched</defName>
                    <label>Tiny Item</label>
                    <description>Tiny description.</description>
                    <thingCategories Inherit="False"><li>NewCat</li></thingCategories>
                    <graphicData>
                      <texPath>Things/Tiny</texPath>
                      <drawSize>1.0</drawSize>
                    </graphicData>
                  </ThingDef>
                </Defs>
                """);

            File.WriteAllBytes(Path.Combine(tempRoot, "Textures", "Things", "Tiny.png"), [137, 80, 78, 71]);
            File.WriteAllBytes(Path.Combine(tempRoot, "Textures", "Things", "Orphan.png"), [137, 80, 78, 71]);

            File.WriteAllText(
                Path.Combine(tempRoot, "Languages", "ChineseSimplified (简体中文)", "DefInjected", "ThingDef", "Items.xml"),
                "<LanguageData><Item_TinyStretched.label>小物品</Item_TinyStretched.label></LanguageData>");

            var reader = new StubMetricsReader(_ => new TextureMetrics
            {
                PixelWidth = 256,
                PixelHeight = 128, // 2:1 aspect vs 1:1 drawSize -> aspect distortion!
                ContentMinX = 110,
                ContentMaxX = 150, // ~16% width -> tiny!
                ContentMinY = 50,
                ContentMaxY = 75,
                HasVisiblePixels = true
            });

            var scanner = new ModScanner(reader);
            var result = scanner.Scan(new ScanOptions { ModRootPath = tempRoot });

            // Malformed XML captured as Error
            Assert.Contains(result.Diagnostics, d => d.Code == "XML_SYNTAX" && d.Severity == DiagnosticSeverity.Error);
            // Parent cycle captured without infinite loop
            Assert.Contains(result.Diagnostics, d => d.Code == "PARENT_CYCLE");
            // Standalone mode downgrades unresolved refs to Info (not Error)
            Assert.DoesNotContain(result.Diagnostics, d => d.Code == "BROKEN_REF" && d.Severity == DiagnosticSeverity.Error);
            // Inherit="False" replaced OldCat with NewCat
            var tinyDef = result.Defs.Single(d => d.DefName == "Item_TinyStretched");
            Assert.Contains(tinyDef.References, r => r.TargetDefName == "NewCat");
            Assert.DoesNotContain(tinyDef.References, r => r.TargetDefName == "OldCat");
            // Scale warnings triggered
            Assert.Contains(tinyDef.Diagnostics, d => d.Code == "ASPECT_DISTORTION");
            Assert.Contains(tinyDef.Diagnostics, d => d.Code == "TEX_TOO_SMALL");
            // Translation: label found, description missing
            Assert.True(tinyDef.Translations.ContainsKey("ChineseSimplified.label"));
            Assert.Contains(tinyDef.Diagnostics, d => d.Code == "MISSING_TRANS_DESC");
            // Orphan texture detected
            Assert.Contains("Things/Orphan.png", result.OrphanTexturePaths);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void RealWorkspaceMods_ScanCleanly_InStandaloneAndLinkedModes()
    {
        var psPath = @"g:\gemini\环世界 Mod\ProbablyStolen_Items";
        var telongPath = @"g:\gemini\环世界 Mod\Telong_SocialistLeague";
        if (!Directory.Exists(psPath) || !Directory.Exists(telongPath))
            return;

        var scanner = new ModScanner();

        // 1. Standalone scan of ProbablyStolen_Items
        var psStandalone = scanner.Scan(new ScanOptions { ModRootPath = psPath });
        Assert.NotEmpty(psStandalone.Defs);
        Assert.False(psStandalone.IsRimWorldLinked);

        // 2. Linked scan of Telong_SocialistLeague with LoadFolders + RimWorld install if present
        var rwInstall = SteamRimWorldLocator.AutoDetect();
        var telongLinked = scanner.Scan(new ScanOptions
        {
            ModRootPath = telongPath,
            RimWorldInstallPath = rwInstall?.RootPath,
            ActiveConditionModIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Ludeon.RimWorld.Biotech"
            }
        });
        Assert.NotEmpty(telongLinked.Defs);
        Assert.Contains(telongLinked.Defs, d => d.DefName == "Telong_SL_RedStarHelmet");

        // 3. Auto-detect Steam Workshop 294100 and fast-discover mods
        if (rwInstall?.WorkshopPath != null && Directory.Exists(rwInstall.WorkshopPath))
        {
            var workshopMods = ModMetadataReader.DiscoverModsInParentDirectory(rwInstall.WorkshopPath, "工坊");
            Assert.NotEmpty(workshopMods);
            Assert.All(workshopMods.Take(10), m => Assert.Equal("工坊", m.SourceKind));
        }
    }

    [Fact]
    public void RealSteamWorkshopMods_ResolveDefsAndTexturesProperly()
    {
        var rw = SteamRimWorldLocator.AutoDetect();
        if (rw?.WorkshopPath == null) return;

        var scanner = new ModScanner();
        var ids = new[] { "1578693166", "1127530465", "1123043922" }; // NewRatkinPlus, Dubs Rimatomics, Sparkling Worlds
        foreach (var id in ids)
        {
            var path = Path.Combine(rw.WorkshopPath, id);
            if (!Directory.Exists(path)) continue;

            var res = scanner.Scan(new ScanOptions
            {
                ModRootPath = path,
                RimWorldInstallPath = rw.RootPath
            });
            int withTex = res.Defs.Count(d => d.ResolvedTextures.Any(t => t.Exists));
            int texErrs = res.Diagnostics.Count(d => d.Category == "Texture" && d.Severity == DiagnosticSeverity.Error);
            output.WriteLine($"[{id}] {res.ModInfo.Name} | ver={res.EffectiveVersion} | layers={string.Join(",", res.ActiveLayerPaths)} | defs={res.Defs.Count} | defsWithTex={withTex} | totalPng={res.TotalModTextureFiles} | texErr={texErrs} | bodyTypes={res.DiscoveredBodyTypes.Count} | alienBackdrops={res.DiscoveredBackdrops.Count}");
            Assert.NotEmpty(res.Defs);
            Assert.True(withTex > 0, $"Expected resolved textures for {res.ModInfo.Name}");
            if (id == "1578693166") // NewRatkinPlus should auto-discover real adult Ratkin body (NEVER Ear/Tail!), HairDefs & ApparelLayerDefs
            {
                Assert.NotEmpty(res.DiscoveredBackdrops);
                Assert.All(res.DiscoveredBackdrops, b =>
                {
                    if (!string.IsNullOrEmpty(b.BodyTexturePrefixOrFile))
                        Assert.False(AlienBodyDiscoverer.IsAttachmentFileName(b.BodyTexturePrefixOrFile),
                            $"Attachment file '{b.BodyTexturePrefixOrFile}' must NEVER be treated as a Body texture!");
                });
                Assert.Contains("Naked_Thin", res.DiscoveredBackdrops[0].BodyTexturePrefixOrFile ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.True(res.ApparelLayers.Count >= 6);
                Assert.NotEmpty(res.ThingCategories);
                Assert.Contains(res.Defs, d => d.Category == DefCategory.Hair && d.ResolvedTextures.Any(t => t.Exists));
                Assert.Contains(res.Defs, d => d.PawnKind?.KindCategory == PawnKindCategory.Animal && d.PawnKind.LifeStages.Count >= 3 && d.ResolvedTextures.Any(t => t.Exists));
            }
        }
    }

    [Fact]
    public void RpgSlotMatcher_BuildsDynamicExtensibleSlots_WithMultiSlotCoverage()
    {
        var hair = new DefRecord { DefType = "HairDef", Category = DefCategory.Hair };
        var helmet = new DefRecord { Category = DefCategory.Apparel, Apparel = new ApparelInfo { WornGraphicPath = "H", Layers = ["Overhead"], BodyPartGroups = ["UpperHead"] } };
        var backpack = new DefRecord { Category = DefCategory.Apparel, Apparel = new ApparelInfo { WornGraphicPath = "B", Layers = ["BackPack"], BodyPartGroups = ["Torso", "Shoulders"] } };
        var battlesuit = new DefRecord { Category = DefCategory.Apparel, Apparel = new ApparelInfo { WornGraphicPath = "S", Layers = ["OuterClothing"], BodyPartGroups = ["Torso", "Legs"] } };
        var customWing = new DefRecord { Category = DefCategory.Apparel, Apparel = new ApparelInfo { WornGraphicPath = "W", Layers = ["MyMod_Wings"], BodyPartGroups = ["Torso"] } };
        var weapon = new DefRecord { Category = DefCategory.Weapon };

        var scan = new ModScanResult { Defs = [hair, helmet, backpack, battlesuit, customWing, weapon] };
        var layout = RpgSlotMatcher.BuildDynamicLayout(scan);

        // Every custom modded layer automatically gets its own independent slot!
        Assert.Equal("Hair", layout.GetPrimarySlotId(hair));
        Assert.Equal("Head_Overhead", layout.GetPrimarySlotId(helmet));
        Assert.Equal("Layer_BackPack", layout.GetPrimarySlotId(backpack));
        Assert.Equal("Layer_MyMod_Wings", layout.GetPrimarySlotId(customWing));
        Assert.Equal("Weapon", layout.GetPrimarySlotId(weapon));

        // Multi-body-part armor covers BOTH Torso and Legs slots (primary + ghost coverage)
        var suitSlots = layout.GetAllCoveredSlotIds(battlesuit);
        Assert.Contains("Torso_OuterClothing", suitSlots);
        Assert.Contains("Legs_OuterClothing", suitSlots);
        Assert.False(backpack.Apparel.ConflictsWith(battlesuit.Apparel));
        Assert.True(backpack.Apparel.IsRenderAsPack);
    }

    [Fact]
    public void DefXmlWriter_UpdatesApparelDrawDataInPlace_PreservingCommentsAndCreatingBackup()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"RimLens_WriteTest_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tmpFile, """
                <?xml version="1.0" encoding="utf-8"?>
                <Defs>
                  <!-- Keep this comment -->
                  <ThingDef>
                    <defName>Test_Helmet</defName>
                    <label>Test Helmet</label>
                    <apparel>
                      <wornGraphicPath>Things/Helmet</wornGraphicPath>
                    </apparel>
                  </ThingDef>
                </Defs>
                """);

            var def = new DefRecord { DefType = "ThingDef", DefName = "Test_Helmet", SourceFile = tmpFile };
            var res = DefXmlWriter.SaveWornApparelDrawData(def, "south", 1.15, new Vec3(0.05, 0, -0.02));
            Assert.True(res.Success);
            Assert.True(File.Exists(tmpFile + ".rimlens.bak"));

            var updated = File.ReadAllText(tmpFile);
            Assert.Contains("<!-- Keep this comment -->", updated);
            Assert.Contains("<drawData>", updated);
            Assert.Contains("<dataSouth>", updated);
            Assert.Contains("<scale>1.15</scale>", updated);
            Assert.Contains("<offset>(0.05, 0, -0.02)</offset>", updated);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
            if (File.Exists(tmpFile + ".rimlens.bak")) File.Delete(tmpFile + ".rimlens.bak");
        }
    }
}
