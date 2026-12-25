using System.Xml.Linq;

namespace RimLens.Core.Models;

public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 One => new(1.0, 1.0);
    public static Vec2 Zero => new(0.0, 0.0);
}

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 Zero => new(0.0, 0.0, 0.0);
}

public enum DefCategory
{
    Item,
    Weapon,
    Apparel,
    Hair,
    Building,
    Plant,
    Recipe,
    Hediff,
    PawnKind,
    Other
}

public sealed class GraphicInfo
{
    public string? TexPath { get; set; }
    public string GraphicClass { get; set; } = "Graphic_Single";
    public Vec2 DrawSize { get; set; } = Vec2.One;
    public bool HasExplicitDrawSize { get; set; }
    public Vec3 DrawOffset { get; set; } = Vec3.Zero;
    public bool HasExplicitDrawOffset { get; set; }
    public string? ColorText { get; set; }
    public bool TexPathInheritedFromExternal { get; set; }
}

public sealed class DirectionalDrawData
{
    public Vec3 Offset { get; set; } = Vec3.Zero;
    public double? Scale { get; set; }
}

public sealed class ApparelDrawDataInfo
{
    public double? DefaultScale { get; set; }
    public DirectionalDrawData? DataNorth { get; set; }
    public DirectionalDrawData? DataSouth { get; set; }
    public DirectionalDrawData? DataEast { get; set; }
    public DirectionalDrawData? DataWest { get; set; }
}

public sealed record ApparelLayerInfo(string DefName, string Label, int DrawOrder);

public sealed record ThingCategoryInfo(string DefName, string Label, string? Parent);

public sealed class ApparelInfo
{
    public string? WornGraphicPath { get; set; }
    public List<string> Layers { get; set; } = new();
    public List<string> BodyPartGroups { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public bool ShellRenderedBehindHead { get; set; }
    public bool RenderUtilityAsPack { get; set; } = true;
    public int ResolvedDrawOrder { get; set; } = 200;
    public string PrimaryLayerDefName { get; set; } = "Shell";
    public bool IsRenderAsPack =>
        RenderUtilityAsPack &&
        Layers.Any(l =>
            l.Equals("Belt", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("Pack", StringComparison.OrdinalIgnoreCase) ||
            l.Contains("Backpack", StringComparison.OrdinalIgnoreCase));

    /// <summary>Matches RimWorld / Character Editor conflict logic: overlapping layer AND overlapping bodyPartGroup.</summary>
    public bool ConflictsWith(ApparelInfo other)
    {
        if (Layers.Count == 0 || other.Layers.Count == 0 ||
            BodyPartGroups.Count == 0 || other.BodyPartGroups.Count == 0)
            return false;

        bool sameLayer = Layers.Any(l => other.Layers.Contains(l, StringComparer.OrdinalIgnoreCase));
        if (!sameLayer) return false;

        return BodyPartGroups.Any(bp => other.BodyPartGroups.Contains(bp, StringComparer.OrdinalIgnoreCase));
    }
    public bool IsHeadgear =>
        Layers.Any(l => l.Equals("Overhead", StringComparison.OrdinalIgnoreCase) ||
                        l.Equals("EyeCover", StringComparison.OrdinalIgnoreCase)) ||
        BodyPartGroups.Any(b => b.Equals("UpperHead", StringComparison.OrdinalIgnoreCase) ||
                                b.Equals("FullHead", StringComparison.OrdinalIgnoreCase) ||
                                b.Equals("Eyes", StringComparison.OrdinalIgnoreCase) ||
                                b.Equals("Teeth", StringComparison.OrdinalIgnoreCase));
    public ApparelDrawDataInfo? DrawData { get; set; }
    public bool WornGraphicPathInheritedFromExternal { get; set; }
}

public sealed class ResolvedTextureFile
{
    public string LogicalKey { get; set; } = string.Empty;
    public string RelativeTexPath { get; set; } = string.Empty;
    public string? FullFilePath { get; set; }
    public bool Exists => !string.IsNullOrEmpty(FullFilePath) && File.Exists(FullFilePath);
    public bool IsVanillaOrExternal { get; set; }
    public TextureMetrics? Metrics { get; set; }
}

public enum PawnKindCategory
{
    Humanlike,
    Animal,
    Mechanoid
}

public sealed class LifeStageGraphicInfo
{
    public int StageIndex { get; set; }
    public string Label { get; set; } = string.Empty;
    public string? BodyTexPath { get; set; }
    public Vec2 BodyDrawSize { get; set; } = Vec2.One;
    public string? FemaleTexPath { get; set; }
    public Vec2? FemaleDrawSize { get; set; }
    public string? DessicatedTexPath { get; set; }
    public Vec2? DessicatedDrawSize { get; set; }
}

public sealed class PawnKindInfo
{
    public string? RaceDefName { get; set; }
    public PawnKindCategory KindCategory { get; set; } = PawnKindCategory.Humanlike;
    public double BaseBodySize { get; set; } = 1.0;
    public List<LifeStageGraphicInfo> LifeStages { get; set; } = new();
}

public sealed class DefRecord
{
    public string DefType { get; set; } = string.Empty;
    public string? DefName { get; set; }
    public string? TemplateName { get; set; }
    public string? ParentName { get; set; }
    public bool IsAbstract { get; set; }
    public string Label { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public int SourceLine { get; set; }
    public string SourceLayer { get; set; } = string.Empty;
    public bool IsFromExternalContext { get; set; }
    public bool IsFromUnresolvedConditionalFolder { get; set; }
    public List<string> InheritanceChain { get; set; } = new();
    public DefCategory Category { get; set; } = DefCategory.Other;

    public GraphicInfo? Graphic { get; set; }
    public ApparelInfo? Apparel { get; set; }
    public PawnKindInfo? PawnKind { get; set; }
    public string? UiIconPath { get; set; }
    public double UiIconScale { get; set; } = 1.0;
    public Vec2 BuildingSize { get; set; } = Vec2.One;
    public double EquippedAngleOffset { get; set; }
    public double EquippedDistanceOffset { get; set; }

    public List<string> ThingCategories { get; set; } = new();
    public List<DefReference> References { get; set; } = new();
    public List<ResolvedTextureFile> ResolvedTextures { get; set; } = new();
    public Dictionary<string, string> Translations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string RawXml { get; set; } = string.Empty;
    public XElement? MergedElement { get; set; }
    public List<DiagnosticItem> Diagnostics { get; set; } = new();

    public string DisplayName => !string.IsNullOrWhiteSpace(Label)
        ? $"{Label} ({DefName ?? TemplateName})"
        : (DefName ?? TemplateName ?? "(unnamed)");

    public int ErrorCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
}

public sealed record DefReference(
    string FieldName,
    string TargetDefName,
    string? ExpectedDefType,
    bool IsResolved,
    string ResolutionSource);
