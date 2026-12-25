namespace RimLens.Core.Models;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record DiagnosticItem(
    DiagnosticSeverity Severity,
    string Category,
    string Code,
    string Message,
    string? DefName = null,
    string? FilePath = null,
    int? LineNumber = null);

public sealed class TextureMetrics
{
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
    public int ContentMinX { get; set; }
    public int ContentMinY { get; set; }
    public int ContentMaxX { get; set; }
    public int ContentMaxY { get; set; }
    public bool HasVisiblePixels { get; set; }

    public double AspectRatio => PixelHeight > 0 ? (double)PixelWidth / PixelHeight : 1.0;
    public double FillW => HasVisiblePixels && PixelWidth > 0
        ? (double)(ContentMaxX - ContentMinX + 1) / PixelWidth
        : 0.0;
    public double FillH => HasVisiblePixels && PixelHeight > 0
        ? (double)(ContentMaxY - ContentMinY + 1) / PixelHeight
        : 0.0;

    /// <summary>Horizontal offset of content bbox center from image center, normalized by image width (-0.5..+0.5).</summary>
    public double CenterOffsetX => HasVisiblePixels && PixelWidth > 0
        ? (((ContentMinX + ContentMaxX + 1) / 2.0) / PixelWidth) - 0.5
        : 0.0;

    /// <summary>Vertical offset of content bbox center from image center, normalized by image height (-0.5..+0.5).</summary>
    public double CenterOffsetY => HasVisiblePixels && PixelHeight > 0
        ? (((ContentMinY + ContentMaxY + 1) / 2.0) / PixelHeight) - 0.5
        : 0.0;
}

public interface IImageMetricsReader
{
    TextureMetrics? ReadMetrics(string pngFilePath);
}

public sealed class PawnAttachmentNode
{
    public string Name { get; set; } = string.Empty;
    public string TexPathOrFile { get; set; } = string.Empty;
    public bool AttachToHead { get; set; } = true;
    public double BaseLayer { get; set; } = 60; // <0 behind body, 0..49 body front, 50..120 head/front
    public double DrawSizeX { get; set; } = 1.0;
    public double DrawSizeY { get; set; } = 1.0;
    public Vec3 OffsetSouth { get; set; } = Vec3.Zero;
    public Vec3 OffsetNorth { get; set; } = Vec3.Zero;
    public Vec3 OffsetEast { get; set; } = Vec3.Zero;
    public Vec3 OffsetWest { get; set; } = Vec3.Zero;
    public bool HasWestOffset { get; set; }
}

public sealed class AlienBackdropPreset
{
    public string Name { get; set; } = "Custom Alien";
    public string? BodyTexturePrefixOrFile { get; set; }
    public string? HeadTexturePrefixOrFile { get; set; }
    public double BodyDrawSizeX { get; set; } = 1.5;
    public double BodyDrawSizeY { get; set; } = 1.5;
    public double HeadDrawSizeX { get; set; } = 1.5;
    public double HeadDrawSizeY { get; set; } = 1.5;
    public double HeadOffsetX { get; set; } = 0.0;
    public double HeadOffsetY { get; set; } = 0.34;
    public List<PawnAttachmentNode> Attachments { get; set; } = new();
    public override string ToString() => Name;
}

public sealed class ModScanResult
{
    public ModInfo ModInfo { get; set; } = new();
    public string EffectiveVersion { get; set; } = string.Empty;
    public List<string> ActiveLayerPaths { get; set; } = new();
    public bool IsRimWorldLinked { get; set; }
    public string ContextSummary { get; set; } = "独立模式";
    public List<string> MissingDependencies { get; set; } = new();
    public List<DefRecord> Defs { get; set; } = new();
    public List<DiagnosticItem> Diagnostics { get; set; } = new();
    public List<string> OrphanTexturePaths { get; set; } = new();
    public List<string> DetectedLanguages { get; set; } = new();
    public List<string> DiscoveredBodyTypes { get; set; } = new();
    public List<AlienBackdropPreset> DiscoveredBackdrops { get; set; } = new();
    public Dictionary<string, ApparelLayerInfo> ApparelLayers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ThingCategoryInfo> ThingCategories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int TotalModTextureFiles { get; set; }

    public int ErrorCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
    public int InfoCount => Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Info);
}
